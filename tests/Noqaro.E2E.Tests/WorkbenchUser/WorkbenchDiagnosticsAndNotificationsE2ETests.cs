using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Notifications;
using Noqaro.Workbench.Settings;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using Xunit;
using Zio;
using Noqaro.Jewel.Controls;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class WorkbenchDiagnosticsAndNotificationsE2ETests
{
    [AvaloniaFact]
    public async Task UnifiedNotifications_SupportsSuggestions_TimelineRetention_BlueRedIndicators_AndScopedClearAll()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var notifications = wb.Get<NotificationService>().CreateScoped(new ExtensionId("noqaro.example"));
        var center = wb.Get<MainViewModel>().Notifications;

        // 1. Silent Timeline notification goes straight to TimelineItems and lights up the Normal (blue) indicator dot
        _ = notifications.Post(
            "Background Index Ready",
            new NotificationOptions
            {
                Message = "Indexed 128 workspace files.",
                Severity = NotificationSeverity.Information,
                Display = NotificationDisplay.Silent
            });
        wb.RunJobs();

        Assert.Empty(center.FloatingItems);
        Assert.Single(center.TimelineItems);
        Assert.True(center.HasNormalIndicator);
        Assert.False(center.HasImportantIndicator);

        // Opening the Drawer marks Timeline notifications as read and clears the indicator dot while keeping the item!
        center.IsPopoverOpen = true;
        wb.RunJobs();
        Assert.False(center.HasNormalIndicator);
        Assert.False(center.HasImportantIndicator);
        Assert.Single(center.TimelineItems);

        center.IsPopoverOpen = false;
        wb.RunJobs();
        Assert.False(center.HasNormalIndicator);
        Assert.Single(center.TimelineItems);

        // 2. Interactive AskAsync lands in SuggestionItems & FloatingItems, lights up Important (red) indicator dot,
        //    and is protected from ClearTimelineCommand!
        var askTask = notifications.AskAsync(
            "External Change",
            [
                new NotificationChoice("reload", "Reload", isPrimary: true),
                new NotificationChoice("keep", "Keep Mine", isPrimary: false)
            ],
            message: "Disk version changed.",
            severity: NotificationSeverity.Warning,
            cancellationToken: ct);

        wb.RunJobs();

        Assert.Empty(wb.Dialogs.Messages);
        Assert.True(center.HasImportantIndicator);
        var card = Assert.Single(center.FloatingItems);
        Assert.Single(center.SuggestionItems);
        Assert.Equal("External Change", card.Title);
        Assert.Equal("Disk version changed.", card.Message);
        Assert.Equal("noqaro.example", card.Source);
        Assert.Equal(BannerSeverity.Warning, card.Severity);
        Assert.Equal(2, card.Actions.Length);
        Assert.True(card.Actions[0].UsePrimaryButton);
        Assert.True(card.Actions[1].UseInlineLink);

        // ClearTimeline wipes TimelineItems without dismissing unhandled Suggestions!
        center.ClearTimelineCommand.Execute(null);
        wb.RunJobs();
        Assert.Empty(center.TimelineItems);
        Assert.Single(center.SuggestionItems);

        card.Actions[0].Command.Execute(null);
        var askResult = await askTask;
        var chosen = Assert.IsType<NotificationChosen>(askResult.Value);
        Assert.Equal("reload", chosen.ChoiceId);

        wb.RunJobs();
        Assert.Empty(center.FloatingItems);
        Assert.Empty(center.SuggestionItems);
        Assert.False(center.HasDrawerItems);
    }

    [AvaloniaFact]
    public async Task Diagnostics_WritesJsonlFileLogs_AndTogglesDeveloperMode()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(showWindow: false, ct: ct);

        var logger = wb.Get<ILogger<WorkbenchDiagnosticsAndNotificationsE2ETests>>();
        logger.LogInformation("Hello from MEL {Number}", 42);

        var appHome = wb.Get<AppHome>();
        await NoqaroTestWorkbench.WaitUntilAsync(
            async () => await appHome.Logs.EnumeratePathsAsync(UPath.Root, "noqaro-*.jsonl", SearchOption.TopDirectoryOnly, ct).AnyAsync(ct),
            ct);
        var logFiles = await appHome.Logs.EnumeratePathsAsync(UPath.Root, "noqaro-*.jsonl", SearchOption.TopDirectoryOnly, ct).ToArrayAsync(ct);
        Assert.NotEmpty(logFiles);
        var content = string.Empty;
        await NoqaroTestWorkbench.WaitUntilAsync(
            async () =>
            {
                await using var stream = await appHome.Logs.OpenFileAsync(logFiles[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ct);
                using var reader = new StreamReader(stream);
                content = await reader.ReadToEndAsync(ct);
                return content.Contains("Hello from MEL 42", StringComparison.Ordinal);
            },
            ct);
        Assert.Contains("Hello from MEL 42", content, StringComparison.Ordinal);

        using var systemVm = new SystemSettingsViewModel(
            wb.Get<SettingsService>(),
            wb.Get<Noqaro.Workbench.Activation.IUriProtocolRegistrar>(),
            wb.Get<Noqaro.Workbench.Activation.IShellContextMenuRegistrar>(),
            wb.Get<ILocalization>(),
            wb.Get<IUiDispatcher>());

        Assert.False(systemVm.IsDeveloperMode);
        await systemVm.ToggleDeveloperModeCommand.ExecuteAsync(null);
        wb.RunJobs();
        Assert.True(systemVm.IsDeveloperMode);

        using var loggingVm = new LoggingSettingsViewModel(
            wb.Get<SettingsService>(),
            wb.Get<ILocalization>(),
            wb.Get<IUiDispatcher>(),
            appHome);
        Assert.NotEmpty(loggingVm.LogsDirectoryPath);
    }
}
