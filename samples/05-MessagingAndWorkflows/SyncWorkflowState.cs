using System.Collections.Immutable;
using Noqaro.Extensibility;

namespace Noqaro.Samples.MessagingAndWorkflows;

internal closed record SyncWorkflowState
{
    public sealed record Idle(int LastRunId) : SyncWorkflowState;
    public sealed record WaitingCallback(int RunId, UriRouteToken Token, Uri CallbackUri) : SyncWorkflowState;
}

internal closed record SyncWorkflowIntent
{
    public sealed record Start(UriCallbackRegistration Registration) : SyncWorkflowIntent;
    public sealed record CallbackReceived(UriRouteToken Token, string Detail) : SyncWorkflowIntent;
    public sealed record CompleteTimedOut(int RunId) : SyncWorkflowIntent;
    public sealed record Cancel(int RunId) : SyncWorkflowIntent;
}

internal closed record SyncWorkflowEffect
{
    public sealed record BeginTracking(int RunId, Uri CallbackUri) : SyncWorkflowEffect;
    public sealed record PublishStatus(SyncStatusSnapshot Snapshot) : SyncWorkflowEffect;
    public sealed record PublishEvent(SyncEvent Event) : SyncWorkflowEffect;
    public sealed record RevokeCallback(UriRouteToken Token) : SyncWorkflowEffect;
    public sealed record CompleteTracking(int RunId, string Detail) : SyncWorkflowEffect;
    public sealed record FailTracking(int RunId, string Reason) : SyncWorkflowEffect;
    public sealed record NotifyAlreadyRunning : SyncWorkflowEffect;
}

internal static class SyncWorkflowDecider
{
    public static (SyncWorkflowState State, ImmutableArray<SyncWorkflowEffect> Effects) Decide(
        SyncWorkflowState state,
        SyncWorkflowIntent intent) => (state, intent) switch
    {
        (SyncWorkflowState.Idle(var lastRunId), SyncWorkflowIntent.Start(var reg)) =>
            CreateStarted(lastRunId + 1, reg),

        (SyncWorkflowState.WaitingCallback, SyncWorkflowIntent.Start(var reg)) =>
            (state, [new SyncWorkflowEffect.RevokeCallback(reg.Token), new SyncWorkflowEffect.NotifyAlreadyRunning()]),

        (SyncWorkflowState.WaitingCallback(var runId, var token, _), SyncWorkflowIntent.CallbackReceived(var incoming, var detail))
            when token == incoming =>
            (new SyncWorkflowState.Idle(runId),
            [
                new SyncWorkflowEffect.PublishStatus(new SyncStatusSnapshot(runId, "completed", detail)),
                new SyncWorkflowEffect.PublishEvent(new SyncEvent(runId, "callback-completed", detail)),
                new SyncWorkflowEffect.CompleteTracking(runId, detail)
            ]),

        (SyncWorkflowState.WaitingCallback(var runId, var token, _), SyncWorkflowIntent.CompleteTimedOut(var targetRunId))
            when runId == targetRunId =>
            (new SyncWorkflowState.Idle(runId),
            [
                new SyncWorkflowEffect.RevokeCallback(token),
                new SyncWorkflowEffect.PublishStatus(new SyncStatusSnapshot(runId, "completed", "auto")),
                new SyncWorkflowEffect.PublishEvent(new SyncEvent(runId, "auto-completed", "auto")),
                new SyncWorkflowEffect.CompleteTracking(runId, "auto")
            ]),

        (SyncWorkflowState.WaitingCallback(var runId, var token, _), SyncWorkflowIntent.Cancel(var targetRunId))
            when runId == targetRunId =>
            (new SyncWorkflowState.Idle(runId),
            [
                new SyncWorkflowEffect.RevokeCallback(token),
                new SyncWorkflowEffect.PublishStatus(new SyncStatusSnapshot(runId, "canceled", "user")),
                new SyncWorkflowEffect.PublishEvent(new SyncEvent(runId, "canceled", "user")),
                new SyncWorkflowEffect.FailTracking(runId, "canceled")
            ]),

        _ => (state, [])
    };

    private static (SyncWorkflowState, ImmutableArray<SyncWorkflowEffect>) CreateStarted(
        int runId,
        UriCallbackRegistration reg) =>
        (new SyncWorkflowState.WaitingCallback(runId, reg.Token, reg.CallbackUri),
        [
            new SyncWorkflowEffect.BeginTracking(runId, reg.CallbackUri),
            new SyncWorkflowEffect.PublishStatus(new SyncStatusSnapshot(runId, "running", reg.CallbackUri.ToString())),
            new SyncWorkflowEffect.PublishEvent(new SyncEvent(runId, "started", reg.CallbackUri.ToString()))
        ]);
}
