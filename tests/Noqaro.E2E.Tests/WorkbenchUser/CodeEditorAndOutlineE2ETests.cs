using System.Text;
using Avalonia.Headless.XUnit;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.Windowing;
using Noqaro.Workbench.Workspace;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class CodeEditorAndOutlineE2ETests
{
    [AvaloniaFact]
    public async Task TextEditor_OpensTxtFiles_SupportsGoToLineIndentationConversion_AndLiveSettings()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var wsDir = wb.CreateWorkspaceDir("text-project");
        var txtPath = Path.Combine(wsDir, "notes.txt");
        var unknownPath = Path.Combine(wsDir, "model.step");

        await File.WriteAllTextAsync(txtPath, "Line 1\n    Indented line 2\nLine 3\nLine 4\n", Encoding.UTF8, ct);
        await File.WriteAllTextAsync(unknownPath, "ISO-10303-21;\n", Encoding.UTF8, ct);

        var workspace = wb.Get<WorkspaceService>();
        var fileSystems = wb.Get<FileSystemRegistry>();
        await workspace.CreateWorkspaceAsync("TextProject", activate: true, ct);
        await workspace.MountUriAsync(fileSystems.FromLocalPath(wsDir), ct: ct);

        var editors = wb.Get<IEditors>();
        var resolver = wb.Get<EditorResolver>();
        var tabsVm = wb.Get<DocumentTabsViewModel>();
        var globalStatusBar = wb.Get<StatusBarViewModel>();
        var localization = wb.Get<ILocalization>();
        var commands = wb.Get<CommandService>();
        var settings = wb.Get<SettingsService>();

        var txtUri = fileSystems.FromLocalPath(txtPath);
        var unknownUri = fileSystems.FromLocalPath(unknownPath);

        // 1. Unknown extensions are not claimed by built-in TextEditor; *.txt opens directly.
        var unmatched = Assert.IsType<ResourceResolution.RequiresSelection>(resolver.Resolve(unknownUri));
        Assert.IsType<ResourceResolutionReason.NoPatternMatched>(unmatched.Reason);

        Assert.IsType<ResourceOpened>((await editors.OpenAsync(txtUri, cancellationToken: ct)).Value);
        wb.RunJobs();

        var txtTab = Assert.Single(tabsVm.Documents.OfType<DocumentTab>());
        var txtView = Assert.IsType<TextEditorView>(txtTab.View);
        var txtSession = Assert.IsType<TextEditorSession>(txtView.DataContext);
        Assert.Equal(localization[Noqaro.Workbench.L10n.EditorText], globalStatusBar.EditorStatusLabel);

        // 2. Go to Line 3:4
        await commands.ExecuteAsync(KnownWorkbenchIds.Commands.GoToLine, ct);
        wb.RunJobs();
        Assert.True(txtSession.IsGoToLineOpen);

        txtSession.GoToLineText = "99";
        Assert.NotNull(txtSession.GoToLineError);
        txtSession.CommitGoToLineCommand.Execute(null);
        Assert.True(txtSession.IsGoToLineOpen);

        txtSession.GoToLineText = "3:4";
        Assert.Null(txtSession.GoToLineError);
        txtSession.CommitGoToLineCommand.Execute(null);
        wb.RunJobs();
        Assert.False(txtSession.IsGoToLineOpen);
        Assert.Contains("3", txtSession.CaretPositionText, StringComparison.Ordinal);

        // 3. Convert indentation to tabs
        txtSession.ConvertIndentationToTabs();
        wb.RunJobs();
        Assert.Contains("\tIndented line 2", txtSession.Document.GetText(), StringComparison.Ordinal);

        // 3b. Toggle line comment via workbench command (Ctrl+/ -> editor.toggle-line-comment)
        await commands.ExecuteAsync(KnownWorkbenchIds.Commands.ToggleLineComment, ct);
        wb.RunJobs();
        Assert.Contains("// Line 3", txtSession.Document.GetText(), StringComparison.Ordinal);
        await commands.ExecuteAsync(KnownWorkbenchIds.Commands.ToggleLineComment, ct);
        wb.RunJobs();
        Assert.DoesNotContain("// Line 3", txtSession.Document.GetText(), StringComparison.Ordinal);

        // 4. Live settings update propagates immediately to EditorView.Options
        await settings.SetAsync(TextEditorSettings.FontSize, 16.0, ct);
        await settings.SetAsync(TextEditorSettings.LineNumbers, TextLineNumberMode.Relative, ct);
        wb.RunJobs();

        Assert.Equal(16.0, txtView.Editor.Options.FontSize);
        Assert.True(txtView.Editor.Options.ShowLineNumbers);
        Assert.True(txtView.Editor.Options.RelativeLineNumbers);

        // 4b. Per-tab soft-wrap toggle (Alt+Z / editor.toggle-word-wrap) does not mutate global setting,
        // while updating global WordWrap propagates live and resets the transient override.
        Assert.Equal(Noqaro.Controls.Editor.EditorWrapMode.Off, txtView.Editor.Options.WrapMode);
        await commands.ExecuteAsync(KnownWorkbenchIds.Commands.ToggleWordWrap, ct);
        wb.RunJobs();
        Assert.Equal(Noqaro.Controls.Editor.EditorWrapMode.Viewport, txtView.Editor.Options.WrapMode);
        Assert.True(txtSession.IsWordWrapEnabled);
        Assert.Equal(Noqaro.Controls.Editor.EditorWrapMode.Off, settings.Get(TextEditorSettings.WordWrap));

        await settings.SetAsync(TextEditorSettings.WordWrapColumn, 88, ct);
        await settings.SetAsync(TextEditorSettings.WordWrap, Noqaro.Controls.Editor.EditorWrapMode.Bounded, ct);
        wb.RunJobs();
        Assert.Equal(Noqaro.Controls.Editor.EditorWrapMode.Bounded, txtView.Editor.Options.WrapMode);
        Assert.Equal(88, txtView.Editor.Options.WrapColumn);

        // 5. Verify IDocuments lifecycle events, IDiagnostics -> Problems tool window
        var diagnostics = wb.Get<IDiagnostics>();
        var toolWindows = wb.Get<IToolWindows>();
        diagnostics.Publish(
            new DiagnosticSourceId("ext.check/rules"),
            txtUri,
            [new Diagnostic("CHK01", DiagnosticSeverity.Warning, "Sample issue", txtUri, LocationDetail: "Line 2")]);

        Assert.True(toolWindows.Show(KnownWorkbenchIds.ToolWindows.Problems));
        wb.RunJobs();
        var problemsVm = wb.Get<Noqaro.Workbench.Features.Diagnostics.ProblemsViewModel>();
        var item = Assert.Single(problemsVm.Items);
        Assert.Equal("CHK01", item.Code);
        Assert.Equal("notes.txt (Line 2)", item.ResourceLabel);
    }
}
