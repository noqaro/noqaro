using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Samples.MessagingAndWorkflows;

public sealed partial class SyncWorkflowActor : ISyncWorkflowRpc, IAsyncDisposable
{
    private readonly ActivitySource _activitySource = new(SyncMessaging.ExtensionId);
    private readonly Meter _meter = new(SyncMessaging.ExtensionId);
    private readonly Counter<long> _completedCounter;
    private readonly Counter<long> _canceledCounter;

    private readonly ReactiveProperty<SyncStatusSnapshot?> _status = new(null);
    private readonly Subject<SyncEvent> _events = new();
    private readonly IUriCallbacks _uriCallbacks;
    private readonly INotifications _notifications;
    private readonly ILocalization _loc;
    private readonly ILogger<SyncWorkflowActor> _logger;

    private readonly Channel<SyncWorkflowIntent> _inbox = Channel.CreateUnbounded<SyncWorkflowIntent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _loopTask;

    private SyncWorkflowState _state = new SyncWorkflowState.Idle(LastRunId: 0);
    private ILiveNotification? _activeLive;
    private CancellationTokenSource? _activeRunCts;
    private CancellationTokenRegistration _liveCancelRegistration;
    private Activity? _activeActivity;

    public SyncWorkflowActor(
        IUriCallbacks uriCallbacks,
        INotifications notifications,
        ILocalization loc,
        ILogger<SyncWorkflowActor> logger)
    {
        _uriCallbacks = uriCallbacks;
        _notifications = notifications;
        _loc = loc;
        _logger = logger;
        _completedCounter = _meter.CreateCounter<long>("sync.completed");
        _canceledCounter = _meter.CreateCounter<long>("sync.canceled");
        _loopTask = RunLoopAsync(_shutdown.Token);
    }

    public Task<SyncStatusSnapshot?> GetStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(_status.Value);

    public IAsyncEnumerable<SyncEvent> WatchEventsAsync(CancellationToken ct = default) =>
        _events.ToAsyncEnumerable(ct);

    public Task StartAsync(CancellationToken ct = default)
    {
        var registration = _uriCallbacks.Create(new UriCallbackOptions
        {
            RelativePath = "sync-complete",
            TimeToLive = TimeSpan.FromMinutes(2),
            SingleUse = true
        });

        return _inbox.Writer.WriteAsync(new SyncWorkflowIntent.Start(registration), ct).AsTask();
    }

    public Task PostCallbackAsync(UriCallbackContext context, CancellationToken ct = default)
    {
        var detail = string.IsNullOrEmpty(context.Query) ? context.RelativePath : $"{context.RelativePath}{context.Query}";
        return _inbox.Writer.WriteAsync(new SyncWorkflowIntent.CallbackReceived(context.Token, detail), ct).AsTask();
    }

    public async ValueTask DisposeAsync()
    {
        _inbox.Writer.TryComplete();
        await _shutdown.CancelAsync();
        try
        {
            await _loopTask;
        }
        catch (OperationCanceledException)
        {
        }

        CleanupActiveRun();
        _events.OnCompleted();
        _events.Dispose();
        _status.Dispose();
        _shutdown.Dispose();
        _activitySource.Dispose();
        _meter.Dispose();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        await foreach (var intent in _inbox.Reader.ReadAllAsync(ct))
        {
            var (next, effects) = SyncWorkflowDecider.Decide(_state, intent);
            _state = next;

            foreach (var effect in effects)
                ExecuteEffect(effect);
        }
    }

    private void ExecuteEffect(SyncWorkflowEffect effect)
    {
        switch (effect)
        {
            case SyncWorkflowEffect.BeginTracking(var runId, var callbackUri):
                BeginTracking(runId, callbackUri);
                break;

            case SyncWorkflowEffect.PublishStatus(var snapshot):
                PublishSlot(snapshot);
                break;

            case SyncWorkflowEffect.PublishEvent(var ev):
                EmitStream(ev);
                break;

            case SyncWorkflowEffect.RevokeCallback(var token):
                _uriCallbacks.Revoke(token);
                break;

            case SyncWorkflowEffect.CompleteTracking(var runId, var detail):
                _completedCounter.Add(1);
                LogCompleted(_logger, runId, detail);
                _activeLive?.Complete(_loc.WorkflowCompleted(runId, detail));
                CleanupActiveRun();
                break;

            case SyncWorkflowEffect.FailTracking(var runId, _):
                _canceledCounter.Add(1);
                LogCanceled(_logger, runId);
                _activeLive?.Fail(_loc.WorkflowCanceled(runId));
                CleanupActiveRun();
                break;

            case SyncWorkflowEffect.NotifyAlreadyRunning:
                _notifications.Post(
                    _loc.WorkflowTitle,
                    _loc.WorkflowAlreadyRunning,
                    NotificationSeverity.Information);
                break;
        }
    }

    private void BeginTracking(int runId, Uri callbackUri)
    {
        CleanupActiveRun();

        _activeActivity = _activitySource.StartActivity("SyncWorkflow");
        _activeActivity?.SetTag("sync.run_id", runId);

        var live = _notifications.Track(
            _loc.WorkflowTitle,
            new LiveNotificationOptions
            {
                Message = _loc.WorkflowPreparing,
                IsCancellable = true
            });
        live.Report(1, 2, _loc.WorkflowWaiting(callbackUri.ToString()));

        _activeLive = live;
        var runCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, live.CancellationToken);
        _activeRunCts = runCts;

        _liveCancelRegistration = live.CancellationToken.Register(() => _inbox.Writer.TryWrite(new SyncWorkflowIntent.Cancel(runId)));
        _ = ScheduleAutoCompleteAsync(runId, runCts.Token);
    }

    private async Task ScheduleAutoCompleteAsync(int runId, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
            _inbox.Writer.TryWrite(new SyncWorkflowIntent.CompleteTimedOut(runId));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void PublishSlot(SyncStatusSnapshot snapshot)
    {
        _status.Value = snapshot;
        LogSlotUpdated(_logger, snapshot.RunId, snapshot.Phase);
    }

    private void EmitStream(SyncEvent ev) =>
        _events.OnNext(ev);

    private void CleanupActiveRun()
    {
        _liveCancelRegistration.Dispose();
        _liveCancelRegistration = default;

        _activeRunCts?.Cancel();
        _activeRunCts?.Dispose();
        _activeRunCts = null;

        _activeLive?.Dispose();
        _activeLive = null;

        _activeActivity?.Dispose();
        _activeActivity = null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync run #{RunId} completed ({Detail})")]
    private static partial void LogCompleted(ILogger logger, int runId, string detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync run #{RunId} canceled")]
    private static partial void LogCanceled(ILogger logger, int runId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Status updated for run #{RunId} ({Phase})")]
    private static partial void LogSlotUpdated(ILogger logger, int runId, string phase);
}
