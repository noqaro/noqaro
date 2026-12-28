using System.Threading.Channels;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using SvcSystems.UI.Terminal;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed class TerminalSessionHost : IAsyncDisposable
{
    private readonly TerminalLauncher _launcher;
    private readonly IUiDispatcher _ui;
    private readonly Action<string, int> _onExited;
    private readonly Action<string, string> _onFaulted;
    private readonly Lock _gate = new();

    private ITerminalProcess? _process;
    private Channel<ReadOnlyMemory<byte>>? _inputChannel;
    private CancellationTokenSource? _runCts;
    private Task? _ioTask;
    private bool _disposed;

    public TerminalSessionHost(
        string id,
        TerminalProfile profile,
        string workingDirectory,
        TerminalLauncher launcher,
        IUiDispatcher ui,
        Action<string, int> onExited,
        Action<string, string> onFaulted,
        int scrollback = 5000)
    {
        Id = id;
        Profile = profile;
        WorkingDirectory = workingDirectory;
        _launcher = launcher;
        _ui = ui;
        _onExited = onExited;
        _onFaulted = onFaulted;

        Model = new TerminalControlModel(new TerminalOptions
        {
            Cols = 100,
            Rows = 24,
            Scrollback = Math.Clamp(scrollback, 500, 100_000),
        });

        Model.UserInput += OnUserInput;
        Model.SizeChanged += OnSizeChanged;
    }

    public string Id { get; }
    public TerminalProfile Profile { get; }
    public string WorkingDirectory { get; }
    public TerminalControlModel Model { get; }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
        }

        try
        {
            var cols = Math.Max(Model.Terminal.Cols, 20);
            var rows = Math.Max(Model.Terminal.Rows, 5);
            var process = _launcher.Launch(new TerminalStartOptions(Profile, WorkingDirectory, cols, rows));
            var inputChannel = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
            var runCts = new CancellationTokenSource();

            lock (_gate)
            {
                if (_disposed)
                {
                    process.DisposeAsync().AsTask().ObserveBackground();
                    runCts.Dispose();
                    return;
                }

                _process = process;
                _inputChannel = inputChannel;
                _runCts = runCts;
                _ioTask = RunIoLoopsAsync(process, inputChannel, runCts.Token);
            }
        }
        catch (Exception ex)
        {
            _ui.Post(() =>
            {
                Model.Feed($"\r\n\x1b[31m[Failed to start {Profile.DisplayName}: {ex.Message}]\x1b[0m\r\n");
                _onFaulted(Id, ex.Message);
            });
        }
    }

    public async Task RestartAsync()
    {
        await StopProcessAsync().ConfigureAwait(false);
        await _ui.InvokeAsync(() => Model.Feed("\r\n\x1b[36m--- Session restarted ---\x1b[0m\r\n")).ConfigureAwait(false);
        Start();
    }

    public void ClearBuffer()
    {
        // Clear scrollback + viewport and move cursor home.
        Model.Feed("\x1b[2J\x1b[3J\x1b[H");
    }

    private void OnUserInput(object? sender, TerminalUserInputEventArgs e)
    {
        if (e.Data.IsEmpty)
            return;

        Channel<ReadOnlyMemory<byte>>? channel;
        lock (_gate)
        {
            channel = _inputChannel;
        }

        channel?.Writer.TryWrite(e.Data.ToArray());
    }

    private void OnSizeChanged(object? sender, TerminalSizeChangedEventArgs e)
    {
        ITerminalProcess? process;
        lock (_gate)
        {
            process = _process;
        }

        process?.Resize(Model.Terminal.Cols, Model.Terminal.Rows);
    }

    private async Task RunIoLoopsAsync(
        ITerminalProcess process,
        Channel<ReadOnlyMemory<byte>> inputChannel,
        CancellationToken ct)
    {
        var inputTask = PumpInputAsync(process, inputChannel.Reader, ct);
        var outputTask = PumpEventsAsync(process, ct);
        await Task.WhenAll(inputTask, outputTask).ConfigureAwait(false);
    }

    private static async Task PumpInputAsync(
        ITerminalProcess process,
        ChannelReader<ReadOnlyMemory<byte>> reader,
        CancellationToken ct)
    {
        try
        {
            await foreach (var chunk in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await process.WriteAsync(chunk, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task PumpEventsAsync(ITerminalProcess process, CancellationToken ct)
    {
        try
        {
            await foreach (var ev in process.Events.ReadAllAsync(ct).ConfigureAwait(false))
            {
                switch (ev)
                {
                    case TerminalOutputReceived output:
                        var bytes = output.Payload.ToArray();
                        _ui.Post(() =>
                        {
                            if (!_disposed)
                                Model.Feed(bytes, bytes.Length);
                        });
                        break;

                    case TerminalProcessExited exited:
                        _ui.Post(() =>
                        {
                            if (!_disposed)
                                _onExited(Id, exited.ExitCode);
                        });
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task StopProcessAsync()
    {
        ITerminalProcess? process;
        Channel<ReadOnlyMemory<byte>>? inputChannel;
        CancellationTokenSource? runCts;
        Task? ioTask;

        lock (_gate)
        {
            process = _process;
            inputChannel = _inputChannel;
            runCts = _runCts;
            ioTask = _ioTask;
            _process = null;
            _inputChannel = null;
            _runCts = null;
            _ioTask = null;
        }

        inputChannel?.Writer.TryComplete();
        if (runCts is not null)
            await runCts.CancelAsync().ConfigureAwait(false);

        if (process is not null)
            await process.DisposeAsync().ConfigureAwait(false);

        if (ioTask is not null)
        {
            try
            {
                await ioTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { }
        }

        runCts?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        Model.UserInput -= OnUserInput;
        Model.SizeChanged -= OnSizeChanged;

        await StopProcessAsync().ConfigureAwait(false);
        _ui.Post(() => Model.Dispose());
    }
}
