using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Jewel.Controls;

namespace Noqaro.Workbench.Shell;

internal sealed class ViewSlot : IAsyncDisposable
{
    private readonly ViewActivation _activation;
    private readonly CancellationTokenSource? _ownedCts;
    private readonly CancellationToken _closedToken;
    private readonly IUiDispatcher _ui;
    private readonly Action<Control> _onViewChanged;
    private readonly ILogger? _logger;
    private readonly string _slotId;
    private readonly Thickness _spinnerMargin;
    private Task _initTask = Task.CompletedTask;
    private int _disposed;

    public ViewSlot(
        ViewActivation activation,
        CancellationTokenSource? ownedCts,
        CancellationToken closedToken,
        IUiDispatcher ui,
        Action<Control> onViewChanged,
        string slotId,
        ILogger? logger = null,
        Thickness spinnerMargin = default)
    {
        _activation = activation;
        _ownedCts = ownedCts;
        _closedToken = closedToken;
        _ui = ui;
        _onViewChanged = onViewChanged;
        _slotId = slotId;
        _logger = logger;
        _spinnerMargin = spinnerMargin;
        CurrentView = Start();
    }

    public object ViewModel => _activation.ViewModel;
    public Control CurrentView { get; private set; }

    public Task<bool> CanCloseAsync() =>
        _activation.ViewModel is IGuardClose guard
            ? guard.CanCloseAsync()
            : Task.FromResult(true);

    public void CancelClosedToken()
    {
        if (_ownedCts is { IsCancellationRequested: false })
        {
            try { _ownedCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        CancelClosedToken();

        try
        {
            await _initTask.ConfigureAwait(false);
        }
        catch
        {
        }

        try
        {
            await _ui.InvokeAsync(() =>
            {
                CurrentView.DataContext = null;
                if (_activation.CreatedView is { } createdView)
                    createdView.DataContext = null;
            }).ConfigureAwait(false);

            await _activation.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _ownedCts?.Dispose();
        }
    }

    private Control Start()
    {
        if (_activation.ViewModel is not IInitialize initializer)
            return CreateReadyOrFaultView();

        Task pending;
        try
        {
            pending = initializer.InitializeAsync(_closedToken);
        }
        catch (Exception ex)
        {
            pending = Task.FromException(ex);
        }

        if (pending.IsCompletedSuccessfully)
            return CreateReadyOrFaultView();

        if (pending.IsCanceled || _closedToken.IsCancellationRequested)
            return new Border();

        if (pending.IsFaulted)
        {
            var ex = pending.Exception!.GetBaseException();
            _logger?.LogError(ex, "View slot '{SlotId}' failed during InitializeAsync.", _slotId);
            return CreateFaultView(ex.Message);
        }

        _initTask = RunAsyncInitializationAsync(pending);
        return CreateSpinnerView(_spinnerMargin);
    }

    private async Task RunAsyncInitializationAsync(Task pending)
    {
        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_closedToken.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "View slot '{SlotId}' failed during InitializeAsync.", _slotId);
            await _ui.InvokeAsync(() =>
            {
                if (Volatile.Read(ref _disposed) == 0 && !_closedToken.IsCancellationRequested)
                {
                    CurrentView = CreateFaultView(ex.Message);
                    _onViewChanged(CurrentView);
                }
            }).ConfigureAwait(false);
            return;
        }

        await _ui.InvokeAsync(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || _closedToken.IsCancellationRequested)
                return;

            CurrentView = CreateReadyOrFaultView();
            _onViewChanged(CurrentView);
        }).ConfigureAwait(false);
    }

    private Control CreateReadyOrFaultView()
    {
        try
        {
            return _activation.CreateView();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "View slot '{SlotId}' failed to construct its View.", _slotId);
            return CreateFaultView(ex.Message);
        }
    }

    private static Control CreateSpinnerView(Thickness margin) =>
        new Border
        {
            Margin = margin,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = new CircularProgressSpinner
            {
                SizeVariant = SpinnerSize.Big,
                IsActive = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

    private static Control CreateFaultView(string message) =>
        new EmptyState
        {
            Description = message,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
}
