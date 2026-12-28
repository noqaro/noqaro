using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Samples.HelloWorkbench;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.CommandPalette;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Features.Workspace;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Windowing;
using Noqaro.Workbench.Workspace;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.E2E.Tests.Tools;

public sealed class KnowledgeScreenshotRefreshTests
{
    [AvaloniaFact]
    public async Task RefreshAllKnowledgeScreenshots()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("NOQARO_HEADLESS_SKIA"), "1", StringComparison.Ordinal))
            return;

        var ct = TestContext.Current.CancellationToken;
        var repoRoot = FindRepoRoot();
        var assetsRoot = Path.Combine(repoRoot, "src", "Noqaro.App", "Knowledge", "assets");

        foreach (var locale in new[] { "zh-Hans", "en" })
        {
            var outDir = Path.Combine(assetsRoot, locale);
            Directory.CreateDirectory(outDir);
            await CaptureForLocaleAsync(locale, outDir, ct);
        }
    }

    private static async Task CaptureForLocaleAsync(string locale, string outDir, CancellationToken ct)
    {
        await using var wb = await NoqaroTestWorkbench.StartAsync(
            bundledExtensions: [typeof(HelloWorkbenchExtension).Assembly],
            ct: ct);

        var settings = wb.Get<SettingsService>();
        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference(locale));
        wb.Window.Width = 1280;
        wb.Window.Height = 800;
        PumpFrames(wb, 6);

        var memFs = new MemoryFileSystemAsync();
        await memFs.CreateDirectoryAsync("/projects/demo/app/configs", ct);
        await memFs.CreateDirectoryAsync("/projects/demo/docs", ct);

        await memFs.WriteAllTextAsync(
            "/projects/demo/app/readme.txt",
            locale == "zh-Hans"
                ? """
                  示例项目说明

                  - 将不同磁盘上的目录作为挂载点组合到同一个工作区
                  - 使用路径变量 ${RepoRoot} 在多台电脑之间快速迁移
                  - 内置纯文本编辑器支持多标签、编码切换与草稿恢复
                  """
                : """
                  Demo Project Overview

                  - Combine folders from different locations into one workspace
                  - Use path variables like ${RepoRoot} to move across machines
                  - Built-in text editor supports tabs, encoding conversion, and draft recovery
                  """,
            ct);

        await memFs.WriteAllTextAsync(
            "/projects/demo/docs/notes.txt",
            """
            Release Notes

            - Added multi-folder workspace mounts with path variables.
            - Improved external file change conflict recovery.
            """,
            ct);

        var fileSystems = wb.Get<FileSystemRegistry>();
        fileSystems.Unregister(ResourceScheme.File);
        fileSystems.Register(ResourceScheme.File, memFs);

        var rootUri = new ResourceUri(ResourceScheme.File, "/projects/demo");
        var appUri = new ResourceUri(ResourceScheme.File, "/projects/demo/app");
        var docsUri = new ResourceUri(ResourceScheme.File, "/projects/demo/docs");

        var wsService = wb.Get<WorkspaceService>();
        var wsName = locale == "zh-Hans" ? "示例项目" : "DemoProject";
        var activeWs = await wsService.CreateWorkspaceAsync(wsName, activate: true, ct);
        await wsService.SetLocalVariableAsync(activeWs.Id, "RepoRoot", rootUri.ToString(), ct);
        await wsService.MountUriAsync(appUri, new UPath("/app"), MountMode.ReadWrite, ct);
        await wsService.MountUriAsync(docsUri, new UPath("/docs"), MountMode.ReadOnly, ct);
        await wsService.UpdateWorkspaceMountSourceAsync(activeWs.Id, new UPath("/app"), ResourceLocation.Parse("${RepoRoot}/app"), ct);
        await wsService.UpdateWorkspaceMountSourceAsync(activeWs.Id, new UPath("/docs"), ResourceLocation.Parse("${RepoRoot}/docs"), ct);

        // Create an archived workspace so Workspaces view shows both active and archived tabs
        var archivedName = locale == "zh-Hans" ? "旧版归档" : "LegacyArchive";
        var archivedWs = await wsService.CreateWorkspaceAsync(archivedName, activate: false, ct);
        await wsService.ArchiveWorkspaceAsync(archivedWs.Id, ct);

        var explorer = wb.Get<FileExplorerViewModel>();
        await NoqaroTestWorkbench.WaitUntilAsync(() => explorer.Roots.Count == 2, ct);
        explorer.Roots[0].IsExpanded = true;
        explorer.Roots[1].IsExpanded = true;
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => explorer.Roots[0].Children.Any(c => c.Name == "readme.txt") &&
                  explorer.Roots[1].Children.Any(c => c.Name == "notes.txt"),
            ct);

        var readmeNode = explorer.Roots[0].Children.First(c => c.Name == "readme.txt");
        var notesNode = explorer.Roots[1].Children.First(c => c.Name == "notes.txt");
        await wb.Get<IEditors>().OpenAsync(notesNode.SourceUri!.Value, chooseEditor: false, ct);
        await wb.Get<IEditors>().OpenAsync(readmeNode.SourceUri!.Value, chooseEditor: false, ct);
        PumpFrames(wb, 8);

        foreach (var (theme, suffix) in new[] { (ThemeMode.Light, ""), (ThemeMode.Dark, "-dark") })
        {
            await settings.SetAsync(AppearanceSettings.Theme, theme);
            Avalonia.Application.Current!.RequestedThemeVariant = theme == ThemeMode.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
            PumpFrames(wb, 8);

            // 0. workbench-overview{,-dark}.png
            SaveFrame(wb.Window, Path.Combine(outDir, $"workbench-overview{suffix}.png"));

            // 1. terminal-and-tools{,-dark}.png
            wb.Get<IToolWindows>().Show(KnownWorkbenchIds.ToolWindows.Terminal);
            PumpFrames(wb, 12);
            SaveFrame(wb.Window, Path.Combine(outDir, $"terminal-and-tools{suffix}.png"));
            wb.Get<IToolWindows>().Hide(KnownWorkbenchIds.ToolWindows.Terminal);
            PumpFrames(wb, 6);

            // 2. command-palette{,-dark}.png
            await wb.Get<CommandService>().ExecuteAsync(KnownWorkbenchIds.Commands.OpenCommandPalette, ct);
            PumpFrames(wb, 6);
            var paletteVm = wb.Get<CommandPaletteViewModel>();
            paletteVm.SearchText = locale == "zh-Hans" ? ">工作区" : ">workspace";
            PumpFrames(wb, 8);

            var paletteWindow = wb.Window.ActiveCommandPalette is { } activePalette
                ? TopLevel.GetTopLevel(activePalette) as Window
                : null;
            SaveFrame(paletteWindow ?? wb.Window, Path.Combine(outDir, $"command-palette{suffix}.png"));

            wb.Get<WorkbenchStore>().CloseOverlay();
            PumpFrames(wb, 6);

            // 3. extensions{,-dark}.png
            await wb.Get<CommandService>().ExecuteAsync(KnownWorkbenchIds.Commands.OpenExtensions, ct);
            PumpFrames(wb, 6);
            var extTab = wb.Get<MainViewModel>().Documents.OfType<ViewTabItem>().FirstOrDefault(d => d.Id == KnownWorkbenchIds.ViewTabs.Extensions);
            if (extTab?.ViewModel is Noqaro.Workbench.Features.Extensions.ExtensionsViewModel extVm &&
                extVm.SelectedItem is null &&
                extVm.Items.Count > 0)
            {
                extVm.SelectedItem = extVm.Items[0];
            }
            PumpFrames(wb, 10);
            SaveFrame(wb.Window, Path.Combine(outDir, $"extensions{suffix}.png"));

            await wb.Get<IViewTabs>().CloseAsync(KnownWorkbenchIds.ViewTabs.Extensions);
            wb.Get<IToolWindows>().Show(KnownWorkbenchIds.ToolWindows.Explorer);
            PumpFrames(wb, 4);

            // 4. workspaces{,-dark}.png
            await wb.Get<CommandService>().ExecuteAsync(KnownWorkbenchIds.Commands.ManageWorkspaces, ct);
            PumpFrames(wb, 10);
            SaveFrame(wb.Window, Path.Combine(outDir, $"workspaces{suffix}.png"));
            await wb.Get<IViewTabs>().CloseAsync(KnownWorkbenchIds.ViewTabs.Workspaces);
            PumpFrames(wb, 4);

            // 5. mount-editor{,-dark}.png
            var record = wsService.FindWorkspace(activeWs.Id)!;
            var loc = wb.Get<ILocalization>();
            var mountVm = new MountEditorDialogViewModel(
                record,
                isWorkspaceActive: true,
                editingMountIndex: 1,
                wb.Get<PathVariableService>(),
                fileSystems,
                wb.Get<IPathPickerService>(),
                loc);
            mountVm.SourceText = docsUri.ToString();
            var mountView = new MountEditorDialog();
            var mountDialog = wb.Get<IDialogHost>().ShowStandard(
                mountView,
                mountVm,
                new DialogOptions
                {
                    Title = $"{loc[new LocalizationKey("mount-dialog-edit-title")]} — {record.Name}",
                    InitialFocusTarget = mountView.InitialFocusTarget,
                    Buttons = DialogButton.OKCancel
                });
            PumpFrames(wb, 10);
            SaveFrame(mountDialog, Path.Combine(outDir, $"mount-editor{suffix}.png"));
            mountDialog.Close();
            PumpFrames(wb, 4);

            // 6. appearance-settings{,-dark}.png
            var settingsLauncher = wb.Get<SettingsDialogLauncher>();
            await settingsLauncher.ShowOrActivateAsync(null, ct);
            PumpFrames(wb, 10);
            SaveFrame(settingsLauncher.OpenWindow!, Path.Combine(outDir, $"appearance-settings{suffix}.png"));
            settingsLauncher.OpenWindow!.Close();
            PumpFrames(wb, 4);
        }

        await wb.CloseWindowAsync(ct);
    }

    private static void PumpFrames(NoqaroTestWorkbench wb, int count)
    {
        for (var i = 0; i < count; i++)
        {
            wb.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            wb.RunJobs();
        }
    }

    private static void SaveFrame(Window window, string outputPath)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(outputPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Noqaro.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Noqaro.slnx.");
    }
}
