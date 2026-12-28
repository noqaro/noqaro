using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed unsafe class UnixPtyTerminalProcess : ITerminalProcess
{
    private const int O_RDWR = 0x0002;
    private const int O_NOCTTY_Linux = 0x0100;
    private const int O_NOCTTY_MacOS = 0x20000;
    private const int F_SETFD = 2;
    private const int FD_CLOEXEC = 1;
    private const int EINTR = 4;
    private const int SIGHUP = 1;
    private const int SIGKILL = 9;
    private const int SIGTERM = 15;

    private const nuint TIOCSWINSZ_Linux = 0x5414;
    private const nuint TIOCSWINSZ_MacOS = 0x80087467;
    private const nuint TIOCSCTTY_Linux = 0x540E;
    private const nuint TIOCSCTTY_MacOS = 0x20007461;

    private readonly Channel<TerminalProcessEvent> _events = Channel.CreateUnbounded<TerminalProcessEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();
    private readonly Lock _writeGate = new();

    private SafeFileHandle? _masterHandle;
    private FileStream? _stream;
    private int _childPid;
    private int _childReaped;
    private Task? _lifecycleTask;
    private (int Cols, int Rows) _lastSize;
    private bool _disposed;

    static UnixPtyTerminalProcess()
    {
        // Pre-JIT the post-fork child routine so no JIT/CLR lock can be entered after fork().
        RuntimeHelpers.PrepareMethod(typeof(UnixPtyTerminalProcess)
            .GetMethod(nameof(ExecChildInFork), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MethodHandle);
    }

    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    public UnixPtyTerminalProcess(TerminalStartOptions options)
    {
        var cols = Math.Clamp(options.InitialCols, 2, ushort.MaxValue);
        var rows = Math.Clamp(options.InitialRows, 1, ushort.MaxValue);
        _lastSize = (cols, rows);

        var executablePath = ResolveExecutablePath(options.Profile.Executable)
            ?? throw new FileNotFoundException($"Terminal executable '{options.Profile.Executable}' was not found.", options.Profile.Executable);

        int openFlags = O_RDWR | (OperatingSystem.IsMacOS() ? O_NOCTTY_MacOS : O_NOCTTY_Linux);
        int masterFd = posix_openpt(openFlags);
        if (masterFd < 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "posix_openpt failed.");

        var allocated = new List<nint>(32);
        try
        {
            _ = SetCloseOnExec(masterFd);

            if (grantpt(masterFd) != 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "grantpt failed.");
            if (unlockpt(masterFd) != 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "unlockpt failed.");

            nint slaveNameRaw = ptsname(masterFd);
            if (slaveNameRaw == nint.Zero)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "ptsname failed.");

            string slavePath = Marshal.PtrToStringUTF8(slaveNameRaw)
                ?? throw new IOException("ptsname returned an empty path.");

            var initialWinSize = new WinSize((ushort)rows, (ushort)cols, 0, 0);
            _ = IoctlSetWinSize(masterFd, ref initialWinSize);

            var argvList = new List<string>(1 + options.Profile.EffectiveArguments.Length) { executablePath };
            foreach (var arg in options.Profile.EffectiveArguments)
                argvList.Add(arg);

            var envList = BuildMergedEnvironment(options.Profile.EffectiveEnvironment);
            var workingDir = Directory.Exists(options.WorkingDirectory)
                ? options.WorkingDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            byte* execPathPtr = AllocUtf8(executablePath, allocated);
            byte* slavePathPtr = AllocUtf8(slavePath, allocated);
            byte* workingDirPtr = string.IsNullOrEmpty(workingDir) ? null : AllocUtf8(workingDir, allocated);
            byte** argvPtr = AllocUtf8Array(argvList, allocated);
            byte** envpPtr = AllocUtf8Array(envList, allocated);

            nuint tiocsctty = OperatingSystem.IsMacOS() ? TIOCSCTTY_MacOS : TIOCSCTTY_Linux;
            bool isDarwinArm64 = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

            int pid = fork();
            if (pid < 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "fork failed.");

            if (pid == 0)
            {
                ExecChildInFork(slavePathPtr, workingDirPtr, execPathPtr, argvPtr, envpPtr, tiocsctty, isDarwinArm64);
            }

            _childPid = pid;
            _masterHandle = new SafeFileHandle((nint)masterFd, ownsHandle: true);
            masterFd = -1;
            _stream = new FileStream(_masterHandle, FileAccess.ReadWrite, 4096, isAsync: false);
            _lifecycleTask = RunLifecycleAsync(_stream, pid, _cts.Token);
        }
        catch
        {
            if (masterFd >= 0)
                _ = close(masterFd);
            CleanupSync();
            throw;
        }
        finally
        {
            for (int i = allocated.Count - 1; i >= 0; i--)
                NativeMemory.Free((void*)allocated[i]);
        }
    }

    public ChannelReader<TerminalProcessEvent> Events => _events.Reader;

    public ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct = default)
    {
        if (input.IsEmpty)
            return ValueTask.CompletedTask;

        FileStream? stream;
        lock (_gate)
        {
            if (_disposed)
                return ValueTask.CompletedTask;
            stream = _stream;
        }

        if (stream is null || !stream.CanWrite)
            return ValueTask.CompletedTask;

        lock (_writeGate)
        {
            try
            {
                stream.Write(input.Span);
                stream.Flush();
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        return ValueTask.CompletedTask;
    }

    public void Resize(int cols, int rows)
    {
        cols = Math.Clamp(cols, 2, ushort.MaxValue);
        rows = Math.Clamp(rows, 1, ushort.MaxValue);

        SafeFileHandle? handle;
        lock (_gate)
        {
            if (_disposed || _masterHandle is null || _masterHandle.IsInvalid || _lastSize == (cols, rows))
                return;
            _lastSize = (cols, rows);
            handle = _masterHandle;
        }

        bool addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            var ws = new WinSize((ushort)rows, (ushort)cols, 0, 0);
            _ = IoctlSetWinSize((int)handle.DangerousGetHandle(), ref ws);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (addedRef)
                handle.DangerousRelease();
        }
    }

    private async Task RunLifecycleAsync(FileStream stream, int childPid, CancellationToken ct)
    {
        var exitTask = Task.Run(() => WaitAndReapChild(childPid), CancellationToken.None);
        var buffer = new byte[4096];

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                    break;

                var copy = new byte[read];
                Buffer.BlockCopy(buffer, 0, copy, 0, read);
                _events.Writer.TryWrite(new TerminalOutputReceived(copy));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }

        var exitCode = await exitTask.ConfigureAwait(false);
        if (exitCode is { } code)
            _events.Writer.TryWrite(new TerminalProcessExited(code));

        _events.Writer.TryComplete();
    }

    private int? WaitAndReapChild(int pid)
    {
        while (true)
        {
            int waited = waitpid(pid, out int status, 0);
            if (waited == pid)
            {
                Interlocked.Exchange(ref _childReaped, 1);
                return DecodeWaitStatus(status);
            }

            if (waited < 0)
            {
                int err = Marshal.GetLastPInvokeError();
                if (err == EINTR)
                    continue;
                Interlocked.Exchange(ref _childReaped, 1);
                return null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? lifecycle;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            lifecycle = _lifecycleTask;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        CleanupSync();

        if (lifecycle is not null)
        {
            try
            {
                await lifecycle.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                int pid = _childPid;
                if (pid > 0 && Volatile.Read(ref _childReaped) == 0)
                    _ = kill(-pid, SIGKILL);
            }
            catch (OperationCanceledException) { }
        }

        _cts.Dispose();
    }

    private void CleanupSync()
    {
        int pid = _childPid;
        if (pid > 0 && Volatile.Read(ref _childReaped) == 0)
        {
            _ = kill(-pid, SIGHUP);
            _ = kill(-pid, SIGTERM);
        }

        try { _stream?.Dispose(); } catch (IOException) { }
        _stream = null;

        _masterHandle?.Dispose();
        _masterHandle = null;
    }

    private static void ExecChildInFork(
        byte* slavePathPtr,
        byte* workingDirPtr,
        byte* execPathPtr,
        byte** argvPtr,
        byte** envpPtr,
        nuint tiocsctty,
        bool isDarwinArm64)
    {
        _ = setsid();

        int slaveFd = open(slavePathPtr, O_RDWR);
        if (slaveFd < 0)
            _exit(126);

        if (isDarwinArm64)
            _ = ioctl_darwin_arm64(slaveFd, tiocsctty, 0, 0, 0, 0, 0, 0, nint.Zero);
        else
            _ = ioctl(slaveFd, tiocsctty, nint.Zero);

        _ = dup2(slaveFd, 0);
        _ = dup2(slaveFd, 1);
        _ = dup2(slaveFd, 2);
        if (slaveFd > 2)
            _ = close(slaveFd);

        if (workingDirPtr != null)
            _ = chdir(workingDirPtr);

        _ = execve(execPathPtr, argvPtr, envpPtr);
        _exit(127);
    }

    private static int SetCloseOnExec(int fd) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? fcntl_darwin_arm64(fd, F_SETFD, 0, 0, 0, 0, 0, 0, FD_CLOEXEC)
            : fcntl(fd, F_SETFD, FD_CLOEXEC);

    private static int IoctlSetWinSize(int fd, ref WinSize ws)
    {
        nuint request = OperatingSystem.IsMacOS() ? TIOCSWINSZ_MacOS : TIOCSWINSZ_Linux;
        fixed (WinSize* ptr = &ws)
        {
            return OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? ioctl_darwin_arm64(fd, request, 0, 0, 0, 0, 0, 0, (nint)ptr)
                : ioctl(fd, request, (nint)ptr);
        }
    }

    private static byte* AllocUtf8(string value, List<nint> allocations)
    {
        int byteCount = Encoding.UTF8.GetByteCount(value);
        byte* ptr = (byte*)NativeMemory.AllocZeroed((nuint)(byteCount + 1));
        allocations.Add((nint)ptr);
        Encoding.UTF8.GetBytes(value, new Span<byte>(ptr, byteCount));
        ptr[byteCount] = 0;
        return ptr;
    }

    private static byte** AllocUtf8Array(IReadOnlyList<string> items, List<nint> allocations)
    {
        byte** array = (byte**)NativeMemory.AllocZeroed((nuint)(items.Count + 1), (nuint)sizeof(byte*));
        allocations.Add((nint)array);
        for (int i = 0; i < items.Count; i++)
            array[i] = AllocUtf8(items[i], allocations);
        array[items.Count] = null;
        return array;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct WinSize(ushort rows, ushort cols, ushort xPixel, ushort yPixel)
    {
        public readonly ushort Rows = rows;
        public readonly ushort Cols = cols;
        public readonly ushort XPixel = xPixel;
        public readonly ushort YPixel = yPixel;
    }

    [DllImport("libc", ExactSpelling = true, SetLastError = true)]
    private static extern int posix_openpt(int flags);

    [DllImport("libc", ExactSpelling = true, SetLastError = true)]
    private static extern int grantpt(int fd);

    [DllImport("libc", ExactSpelling = true, SetLastError = true)]
    private static extern int unlockpt(int fd);

    [DllImport("libc", ExactSpelling = true, SetLastError = true)]
    private static extern nint ptsname(int fd);

    [DllImport("libc", ExactSpelling = true, SetLastError = true)]
    private static extern int fork();

    [DllImport("libc", ExactSpelling = true, SetLastError = true)]
    private static extern int waitpid(int pid, out int status, int options);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int kill(int pid, int sig);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int setsid();

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int open(byte* pathname, int flags);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int dup2(int oldfd, int newfd);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int close(int fd);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int chdir(byte* path);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int execve(byte* pathname, byte** argv, byte** envp);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern void _exit(int status);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int fcntl(int fd, int cmd, int arg);

    [DllImport("libc", EntryPoint = "fcntl", ExactSpelling = true, SetLastError = false)]
    private static extern int fcntl_darwin_arm64(int fd, int cmd, nint p1, nint p2, nint p3, nint p4, nint p5, nint p6, int arg);

    [DllImport("libc", ExactSpelling = true, SetLastError = false)]
    private static extern int ioctl(int fd, nuint request, nint arg);

    [DllImport("libc", EntryPoint = "ioctl", ExactSpelling = true, SetLastError = false)]
    private static extern int ioctl_darwin_arm64(int fd, nuint request, nint p1, nint p2, nint p3, nint p4, nint p5, nint p6, nint arg);

    internal static List<string> BuildMergedEnvironment(
        IReadOnlyDictionary<string, string> overrides,
        IReadOnlyDictionary<string, string>? baseEnvironment = null)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (baseEnvironment is not null)
        {
            foreach (var (key, value) in baseEnvironment)
            {
                if (!string.IsNullOrWhiteSpace(key))
                    merged[key] = value;
            }
        }
        else
        {
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string key && !string.IsNullOrWhiteSpace(key))
                    merged[key] = entry.Value?.ToString() ?? string.Empty;
            }
        }

        merged["TERM"] = "xterm-256color";
        merged["COLORTERM"] = "truecolor";

        foreach (var (key, value) in overrides)
        {
            if (!string.IsNullOrWhiteSpace(key))
                merged[key] = value;
        }

        var result = new List<string>(merged.Count);
        foreach (var (key, value) in merged)
            result.Add($"{key}={value}");
        return result;
    }

    internal static int DecodeWaitStatus(int status)
    {
        int signal = status & 0x7F;
        return signal == 0
            ? (status >> 8) & 0xFF
            : 128 + signal;
    }

    internal static string? ResolveExecutablePath(string executable, string? pathEnvOverride = null)
    {
        if (string.IsNullOrWhiteSpace(executable))
            return null;

        if (Path.IsPathRooted(executable) || executable.Contains('/'))
            return File.Exists(executable) ? executable : null;

        string? pathEnv = pathEnvOverride ?? Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
            return null;

        foreach (var dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(dir, executable);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
