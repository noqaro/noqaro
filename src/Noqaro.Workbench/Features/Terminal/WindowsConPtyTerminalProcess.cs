using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace Noqaro.Workbench.Features.Terminal;

[SupportedOSPlatform("windows10.0.17763")]
internal sealed class WindowsConPtyTerminalProcess : ITerminalProcess
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint HandleFlagInherit = 0x00000001;
    private const uint PseudoConsoleInheritCursor = 0x00000001;
    private const nint ProcThreadAttributePseudoConsole = 0x00020016;

    private readonly Channel<TerminalProcessEvent> _events = Channel.CreateUnbounded<TerminalProcessEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();

    private PseudoConsoleSafeHandle? _pseudoConsole;
    private SafeFileHandle? _inputWriteHandle;
    private SafeFileHandle? _outputReadHandle;
    private FileStream? _inputStream;
    private FileStream? _outputStream;
    private Process? _process;
    private Task? _lifecycleTask;
    private (int Cols, int Rows) _lastSize;
    private bool _disposed;

    public WindowsConPtyTerminalProcess(TerminalStartOptions options)
    {
        var cols = Math.Clamp(options.InitialCols, 2, short.MaxValue);
        var rows = Math.Clamp(options.InitialRows, 1, short.MaxValue);
        _lastSize = (cols, rows);

        if (!CreatePipePair(out var inputRead, out var inputWrite))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create ConPTY input pipe.");

        if (!CreatePipePair(out var outputRead, out var outputWrite))
        {
            inputRead.Dispose();
            inputWrite.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create ConPTY output pipe.");
        }

        try
        {
            SetHandleInformation(inputWrite, HandleFlagInherit, 0);
            SetHandleInformation(outputRead, HandleFlagInherit, 0);

            var hr = CreatePseudoConsole(
                new Coord((short)cols, (short)rows),
                inputRead.DangerousGetHandle(),
                outputWrite.DangerousGetHandle(),
                PseudoConsoleInheritCursor,
                out var ptyHandle);

            if (hr != 0)
            {
                hr = CreatePseudoConsole(
                    new Coord((short)cols, (short)rows),
                    inputRead.DangerousGetHandle(),
                    outputWrite.DangerousGetHandle(),
                    0,
                    out ptyHandle);
            }

            if (hr != 0)
                Marshal.ThrowExceptionForHR(hr);

            _pseudoConsole = new PseudoConsoleSafeHandle(ptyHandle);
            _inputWriteHandle = inputWrite;
            _outputReadHandle = outputRead;

            inputRead.Dispose();
            outputWrite.Dispose();

            _process = StartAttachedProcess(options, _pseudoConsole);
            _inputStream = new FileStream(_inputWriteHandle, FileAccess.Write, 4096, isAsync: false);
            _outputStream = new FileStream(_outputReadHandle, FileAccess.Read, 4096, isAsync: false);
            _lifecycleTask = RunLifecycleAsync(_outputStream, _process, _cts.Token);
        }
        catch
        {
            inputRead.Dispose();
            outputWrite.Dispose();
            CleanupSync();
            throw;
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
            stream = _inputStream;
        }

        if (stream is null || !stream.CanWrite)
            return ValueTask.CompletedTask;

        try
        {
            stream.Write(input.Span);
            stream.Flush();
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }

        return ValueTask.CompletedTask;
    }

    public void Resize(int cols, int rows)
    {
        cols = Math.Clamp(cols, 2, short.MaxValue);
        rows = Math.Clamp(rows, 1, short.MaxValue);

        PseudoConsoleSafeHandle? pseudoConsole;
        lock (_gate)
        {
            if (_disposed || _pseudoConsole is null || _pseudoConsole.IsInvalid || _lastSize == (cols, rows))
                return;
            _lastSize = (cols, rows);
            pseudoConsole = _pseudoConsole;
        }

        try
        {
            if (!pseudoConsole.IsClosed && !pseudoConsole.IsInvalid)
                _ = ResizePseudoConsole(pseudoConsole, new Coord((short)cols, (short)rows));
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunLifecycleAsync(FileStream outputStream, Process process, CancellationToken ct)
    {
        var exitTask = WaitForProcessExitAsync(process, ct);
        var buffer = new byte[4096];

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await outputStream.ReadAsync(buffer, ct).ConfigureAwait(false);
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

    private static async Task<int?> WaitForProcessExitAsync(Process process, CancellationToken ct)
    {
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException) { return null; }
        catch (InvalidOperationException) { return null; }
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
            catch (TimeoutException) { }
            catch (OperationCanceledException) { }
        }

        _cts.Dispose();
    }

    private void CleanupSync()
    {
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }

        _pseudoConsole?.Dispose();
        _pseudoConsole = null;

        try { _inputStream?.Dispose(); } catch (IOException) { }
        try { _outputStream?.Dispose(); } catch (IOException) { }
        _inputStream = null;
        _outputStream = null;

        _inputWriteHandle?.Dispose();
        _outputReadHandle?.Dispose();
        _inputWriteHandle = null;
        _outputReadHandle = null;

        _process?.Dispose();
        _process = null;
    }

    private static Process StartAttachedProcess(TerminalStartOptions options, PseudoConsoleSafeHandle pseudoConsole)
    {
        var attributeListSize = nint.Zero;
        InitializeProcThreadAttributeList(nint.Zero, 1, 0, ref attributeListSize);

        var attributeList = Marshal.AllocHGlobal(attributeListSize);
        var initialized = false;
        try
        {
            if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed.");
            initialized = true;

            if (!UpdateProcThreadAttribute(
                    attributeList,
                    0,
                    ProcThreadAttributePseudoConsole,
                    pseudoConsole.DangerousGetHandle(),
                    (nint)nint.Size,
                    nint.Zero,
                    nint.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute failed.");
            }

            var titlePtr = string.IsNullOrWhiteSpace(options.Profile.DisplayName)
                ? nint.Zero
                : Marshal.StringToHGlobalUni(options.Profile.DisplayName);

            var startupInfo = new StartupInfoEx
            {
                StartupInfo = new StartupInfo
                {
                    Cb = Marshal.SizeOf<StartupInfoEx>(),
                    Title = titlePtr,
                },
                AttributeList = attributeList,
            };

            var commandLine = BuildCommandLine(options.Profile.Executable, options.Profile.EffectiveArguments);
            var workingDir = Directory.Exists(options.WorkingDirectory)
                ? options.WorkingDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var customEnv = options.Profile.EffectiveEnvironment;
            var creationFlags = ExtendedStartupInfoPresent;
            var envPtr = nint.Zero;
            if (customEnv.Count > 0)
            {
                creationFlags |= CreateUnicodeEnvironment;
                envPtr = Marshal.StringToHGlobalUni(BuildUnicodeEnvironmentBlock(customEnv));
            }

            try
            {
                if (!CreateProcessW(
                        null,
                        commandLine,
                        nint.Zero,
                        nint.Zero,
                        inheritHandles: false,
                        creationFlags,
                        envPtr,
                        workingDir,
                        ref startupInfo,
                        out var processInfo))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to start '{options.Profile.Executable}'.");
                }

                CloseHandle(processInfo.ThreadHandle);
                try
                {
                    // Keep ProcessHandle open until Process.GetProcessById opens its own handle so the PID cannot be recycled.
                    return Process.GetProcessById(processInfo.ProcessId);
                }
                finally
                {
                    CloseHandle(processInfo.ProcessHandle);
                }
            }
            finally
            {
                if (titlePtr != nint.Zero)
                    Marshal.FreeHGlobal(titlePtr);
                if (envPtr != nint.Zero)
                    Marshal.FreeHGlobal(envPtr);
            }
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(attributeList);
            Marshal.FreeHGlobal(attributeList);
        }
    }

    internal static string BuildUnicodeEnvironmentBlock(
        IReadOnlyDictionary<string, string> overrides,
        IReadOnlyDictionary<string, string>? baseEnvironment = null)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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

        foreach (var (key, value) in overrides)
        {
            if (!string.IsNullOrWhiteSpace(key))
                merged[key] = value;
        }

        var sb = new StringBuilder();
        foreach (var (key, value) in merged)
        {
            sb.Append(key).Append('=').Append(value).Append('\0');
        }

        sb.Append('\0');
        return sb.ToString();
    }

    private static string BuildCommandLine(string executable, IReadOnlyList<string> arguments)
    {
        var sb = new StringBuilder();
        AppendQuoted(sb, executable);
        foreach (var arg in arguments)
        {
            sb.Append(' ');
            AppendQuoted(sb, arg);
        }
        return sb.ToString();
    }

    private static void AppendQuoted(StringBuilder sb, string value)
    {
        if (value.Length > 0 && value.IndexOfAny([' ', '\t', '"']) < 0)
        {
            sb.Append(value);
            return;
        }

        sb.Append('"');
        var backslashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                backslashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(ch);
            }
        }

        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);
        sb.Append('"');
    }

    private static bool CreatePipePair(out SafeFileHandle readHandle, out SafeFileHandle writeHandle)
    {
        var security = new SecurityAttributes
        {
            Length = Marshal.SizeOf<SecurityAttributes>(),
            InheritHandle = true,
        };
        return CreatePipe(out readHandle, out writeHandle, ref security, 0);
    }

    private sealed class PseudoConsoleSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public PseudoConsoleSafeHandle(nint value) : base(ownsHandle: true) => SetHandle(value);

        protected override bool ReleaseHandle()
        {
            ClosePseudoConsole(handle);
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Coord(short x, short y)
    {
        public readonly short X = x;
        public readonly short Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Cb;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short CbReserved2;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint ProcessHandle;
        public nint ThreadHandle;
        public int ProcessId;
        public int ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(
        out SafeFileHandle readPipe,
        out SafeFileHandle writePipe,
        ref SecurityAttributes pipeAttributes,
        int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(
        Coord size,
        nint inputHandle,
        nint outputHandle,
        uint flags,
        out nint pseudoConsoleHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(PseudoConsoleSafeHandle pseudoConsoleHandle, Coord size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(nint pseudoConsoleHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(
        nint attributeList,
        int attributeCount,
        int flags,
        ref nint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(
        nint attributeList,
        uint flags,
        nint attribute,
        nint value,
        nint size,
        nint previousValue,
        nint returnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(nint attributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? applicationName,
        string commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string? currentDirectory,
        ref StartupInfoEx startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
