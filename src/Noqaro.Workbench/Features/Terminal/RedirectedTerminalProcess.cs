using System.Diagnostics;
using System.Threading.Channels;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed class RedirectedTerminalProcess : ITerminalProcess
{
    private readonly Process _process;
    private readonly Channel<TerminalProcessEvent> _events = Channel.CreateUnbounded<TerminalProcessEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();
    private readonly Task _pumpTask;
    private bool _disposed;

    public RedirectedTerminalProcess(TerminalStartOptions options)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = options.Profile.Executable,
            WorkingDirectory = Directory.Exists(options.WorkingDirectory)
                ? options.WorkingDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        foreach (var arg in options.Profile.EffectiveArguments)
            startInfo.ArgumentList.Add(arg);

        startInfo.Environment["TERM"] = "xterm-256color";
        startInfo.Environment["COLORTERM"] = "truecolor";
        foreach (var (key, value) in options.Profile.EffectiveEnvironment)
        {
            if (!string.IsNullOrWhiteSpace(key))
                startInfo.Environment[key] = value;
        }

        _process = new Process { StartInfo = startInfo };
        _process.Start();
        _pumpTask = RunLifecycleAsync(_cts.Token);
    }

    public ChannelReader<TerminalProcessEvent> Events => _events.Reader;

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct = default)
    {
        if (input.IsEmpty)
            return;

        lock (_gate)
        {
            if (_disposed)
                return;
        }

        try
        {
            var stream = _process.StandardInput.BaseStream;
            await stream.WriteAsync(input, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    public void Resize(int cols, int rows)
    {
        // Redirected pipes have no PTY dimensions to resize.
    }

    private async Task RunLifecycleAsync(CancellationToken ct)
    {
        var stdoutTask = PumpStreamAsync(_process.StandardOutput.BaseStream, ct);
        var stderrTask = PumpStreamAsync(_process.StandardError.BaseStream, ct);

        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            await _process.WaitForExitAsync(ct).ConfigureAwait(false);
            _events.Writer.TryWrite(new TerminalProcessExited(_process.ExitCode));
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
        finally
        {
            _events.Writer.TryComplete();
        }
    }

    private async Task PumpStreamAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        try
        {
            while (true)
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
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        await _cts.CancelAsync().ConfigureAwait(false);

        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }

        try
        {
            await _pumpTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException) { }
        catch (OperationCanceledException) { }

        _process.Dispose();
        _cts.Dispose();
    }
}
