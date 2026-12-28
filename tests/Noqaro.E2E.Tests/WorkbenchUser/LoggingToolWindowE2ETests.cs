using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Logging;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Logging;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.ToolWindows;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class LoggingToolWindowE2ETests
{
    [AvaloniaFact]
    public async Task LogsToolWindow_StreamsLiveLogs_FiltersByLevelAndRespectsLiveSettings()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var settings = wb.Get<SettingsService>();
        var logService = wb.Get<WorkbenchLogService>();
        var redactorProvider = wb.Get<IRedactorProvider>();
        var logger = wb.Get<ILoggerFactory>().CreateLogger("E2E.Logging");

        // Open built-in Logs tool window
        var toolWindows = wb.Get<IToolWindows>();
        toolWindows.Show(Noqaro.Workbench.Shell.Windowing.KnownWorkbenchIds.ToolWindows.Logs);
        wb.RunJobs();

        var toolHost = wb.Get<ToolWindowHost>();
        var logsItem = toolHost.Items.First(i => i.Id == Noqaro.Workbench.Shell.Windowing.KnownWorkbenchIds.ToolWindows.Logs);
        var logsVm = Assert.IsType<LogsViewModel>(logsItem.View!.DataContext);

        // Default minimum level is Information: Debug is suppressed, Info/Error are captured
        logger.LogDebug("hidden-debug-marker");
        var redacted = redactorProvider.GetRedactor(new DataClassificationSet(NoqaroDataTaxonomy.Sensitive)).Redact("top-secret");
        logger.LogInformation("visible-info-marker token={Token}", redacted);
        logger.LogError("visible-error-marker");
        wb.RunJobs();

        await NoqaroTestWorkbench.WaitUntilAsync(() =>
            logsVm.EditorSession.State.CurrentValue.Text.ToString().Contains("visible-error-marker", StringComparison.Ordinal), ct);

        var text = logsVm.EditorSession.State.CurrentValue.Text.ToString();
        Assert.DoesNotContain("hidden-debug-marker", text);
        Assert.Contains("visible-info-marker", text);
        Assert.Contains("[REDACTED]", text);
        Assert.DoesNotContain("top-secret", text);

        // Raise minimum level dynamically via Settings -> Debug now streams live
        await settings.SetAsync(LoggingSettings.MinimumLevel, LogLevel.Debug, ct);
        await settings.SetAsync(LoggingSettings.EnableRedaction, false, ct);
        wb.RunJobs();

        var passThrough = redactorProvider.GetRedactor(new DataClassificationSet(NoqaroDataTaxonomy.Sensitive)).Redact("plain-when-disabled");
        logger.LogDebug("now-visible-debug-marker val={Val}", passThrough);
        wb.RunJobs();

        await NoqaroTestWorkbench.WaitUntilAsync(() =>
            logsVm.EditorSession.State.CurrentValue.Text.ToString().Contains("now-visible-debug-marker", StringComparison.Ordinal), ct);

        var updatedText = logsVm.EditorSession.State.CurrentValue.Text.ToString();
        Assert.Contains("plain-when-disabled", updatedText);

        // Filter out Info & Debug -> only Error remains
        logsVm.ShowDebug = false;
        logsVm.ShowInfo = false;
        logsVm.ShowWarning = false;
        wb.RunJobs();

        var errorsOnly = logsVm.EditorSession.State.CurrentValue.Text.ToString();
        Assert.Contains("visible-error-marker", errorsOnly);
        Assert.DoesNotContain("visible-info-marker", errorsOnly);

        await logService.FlushAsync(ct);
        var archives = await wb.Get<LogArchiveReader>().ListArchivesAsync(ct);
        Assert.NotEmpty(archives);

        await wb.CloseWindowAsync(ct);
    }
}
