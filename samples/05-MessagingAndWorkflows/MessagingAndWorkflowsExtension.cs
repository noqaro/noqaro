using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;

namespace Noqaro.Samples.MessagingAndWorkflows;

[Extension(
    SyncMessaging.ExtensionId,
    L10n.Keys.ExtName,
    Description = L10n.Keys.ExtDescription,
    Publisher = "Noqaro Samples",
    License = "MIT",
    HomepageUrl = "https://noqaro.com/docs/sdk",
    Support = "https://github.com/noqaro/noqaro/issues",
    ReadmePath = "README.md")]
public sealed class MessagingAndWorkflowsExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder)
    {
        builder.Services.AddSingleton<SyncWorkflowActor>();
        builder.Services.AddHostedService<SyncEventObserver>();

        builder
            .AddBrokeredService<ISyncWorkflowRpc, SyncWorkflowActor>(
                SyncMessaging.ServiceLocalName,
                new BrokeredServiceOptions
                {
                    Version = SyncMessaging.ServiceVersion,
                    Description = "Background sync workflow status and event stream."
                })
            .AddBrokeredClient<ISyncWorkflowRpc>(SyncMessaging.ServiceMoniker)
            .AddUriHandler<SyncCallbackUriHandler>();

        builder.Commands.Add<SyncCommands>(commands => commands
            .Add("start-sync", c => c.StartSyncCommand, new CommandOptions
            {
                Title = L10n.CmdStartSync,
                Description = L10n.CmdStartSyncDescription,
                Icon = IntellijIcons.General.Refresh
            })
            .Add("inspect-status", c => c.InspectStatusCommand, new CommandOptions
            {
                Title = L10n.CmdInspectStatus,
                Description = L10n.CmdInspectStatusDescription,
                Icon = IntellijIcons.Actions.Preview
            }));
    }
}

public sealed partial class SyncEventObserver(
    ISyncWorkflowRpc sync,
    ILogger<SyncEventObserver> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var ev in sync.WatchEventsAsync(stoppingToken))
                LogStreamEvent(logger, ev.RunId, ev.Kind, ev.Detail);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Observed sync event run={RunId} kind={Kind} detail={Detail}")]
    private static partial void LogStreamEvent(ILogger logger, int runId, string kind, string detail);
}

public sealed partial class SyncCommands(
    SyncWorkflowActor actor,
    ISyncWorkflowRpc sync,
    ILocalization loc,
    INotifications notifications)
{
    [RelayCommand]
    public Task StartSyncAsync(CancellationToken ct) => actor.StartAsync(ct);

    [RelayCommand]
    public async Task InspectStatusAsync(CancellationToken ct)
    {
        var snapshot = await sync.GetStatusAsync(ct);
        var message = snapshot is not null
            ? loc.StatusEntry(snapshot.RunId, snapshot.Phase, snapshot.Detail)
            : loc.StatusEmpty;

        notifications.Post(loc.StatusTitle, message, NotificationSeverity.Information);
    }
}

public sealed class SyncCallbackUriHandler(SyncWorkflowActor actor) : IUriHandler
{
    public Task HandleUriAsync(UriCallbackContext context, CancellationToken ct = default) =>
        actor.PostCallbackAsync(context, ct);
}
