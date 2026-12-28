using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Noqaro.Controls.Markdown;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Extensions;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Hosting;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Windowing;
using Noqaro.Workbench.Chrome;
using Xunit;
using Zio;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class WorkbenchExtensionLifecycleE2ETests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-ext-life-{Guid.NewGuid():N}");

    [AvaloniaFact]
    public async Task Workbench_PackInstallAndActivateNoqaroExt_OpensInExtensionsViewTab_RendersReadmeAndTerms_AndTogglesAcrossRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home");
        var wsDir = Path.Combine(_sandboxRoot, "workspace");
        Directory.CreateDirectory(wsDir);
        await File.WriteAllTextAsync(Path.Combine(wsDir, "hello.noqnote"), "Custom note payload", ct);

        var packedPath = await BuildPackedNoteExtensionAsync(Path.Combine(_sandboxRoot, "build-example"), version: "1.0.0", ct);

        Assert.IsType<ExtensionStaged>((await NoqaroTestWorkbench.InstallPackageAsync(homeDir, packedPath, ct)).Value);

        await using var wb = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, ct: ct);

        Assert.True(File.Exists(Path.Combine(homeDir, "data", "extensions", "noqaro.example", "activated.txt")));

        Assert.IsType<CommandSucceeded>((await wb.Get<CommandService>().ExecuteAsync(KnownWorkbenchIds.Commands.OpenExtensions, ct)).Value);
        wb.RunJobs();

        var mainVm = wb.Get<MainViewModel>();
        var extTab = Assert.Single(mainVm.Documents.OfType<ViewTabItem>(), d => d.Id == KnownWorkbenchIds.ViewTabs.Extensions);
        var extVm = Assert.IsType<ExtensionsViewModel>(extTab.ViewModel);
        var extItem = Assert.Single(extVm.Items);
        Assert.Equal(new ExtensionId("noqaro.example"), extItem.Id);
        Assert.Equal("Noqaro Team", extItem.Publisher);
        Assert.Equal("MIT", extItem.License);
        Assert.True(extItem.IsSupportHttpsUrl);
        Assert.True(extItem.HasHomepageUrl);
        Assert.Equal(ExtensionRowBadgeKind.None, extItem.RowBadgeKind);

        Assert.True(extVm.Overview.HasSelectedReadme);
        Assert.True(extVm.Overview.HasSelectedTerms);
        Assert.Contains(
            extVm.Overview.ActiveDocument.Blocks.OfType<MdHeadingBlock>(),
            h => h.Text.PlainText.Contains("Example Notes & Diagnostics", StringComparison.Ordinal));

        extVm.Overview.SelectTermsTabCommand.Execute(null);
        Assert.True(extVm.Overview.IsTermsTabSelected);
        Assert.Contains(
            extVm.Overview.ActiveDocument.Blocks.OfType<MdHeadingBlock>(),
            h => h.Text.PlainText.Contains("Terms of Use", StringComparison.Ordinal));

        var noteUri = wb.Get<FileSystemRegistry>().FromLocalPath(Path.Combine(wsDir, "hello.noqnote"));
        await wb.Get<IEditors>().OpenAsync(noteUri, cancellationToken: ct);
        wb.RunJobs();

        var noteTab = Assert.Single(mainVm.Documents.OfType<DocumentTab>());
        Assert.Equal("hello.noqnote", noteTab.Title);
        Assert.Equal(new EditorId("noqaro.example/note-view"), noteTab.EditorId);

        wb.Window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Control);
        wb.Window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.Control);
        wb.RunJobs();

        Assert.Contains("Example Extension", wb.Dialogs.Messages);

        // Disabling an active extension keeps RuntimeActive in current session and marks RequiresRestart
        await extVm.Overview.ToggleEnabledAsync(extItem);
        wb.RunJobs();
        var manager = wb.Get<ExtensionManager>();
        var recordAfterDisable = manager.TryGetRecord(extItem.Id)!;
        Assert.IsType<RuntimeActive>(recordAfterDisable.RuntimeState.Value);
        Assert.True(recordAfterDisable.BootEnabled);
        Assert.False(recordAfterDisable.IsEnabled);
        Assert.True(recordAfterDisable.RequiresRestart);
        Assert.True(extVm.HasPendingRestart);
        Assert.True(mainVm.HasPendingExtensionRestart);

        // Re-enabling before restart clears RequiresRestart
        var updatedItem = Assert.Single(extVm.Items, i => i.Id == extItem.Id);
        await extVm.Overview.ToggleEnabledAsync(updatedItem);
        wb.RunJobs();
        Assert.False(manager.TryGetRecord(extItem.Id)!.RequiresRestart);
        Assert.False(extVm.HasPendingRestart);
        Assert.False(mainVm.HasPendingExtensionRestart);

        // Disable again and verify a fresh workbench session (restart) boots with it RuntimeInactive
        updatedItem = Assert.Single(extVm.Items, i => i.Id == extItem.Id);
        await extVm.Overview.ToggleEnabledAsync(updatedItem);
        wb.RunJobs();
        await wb.CloseWindowAsync(ct);

        await using var wbAfterRestart = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: false, ct: ct);
        var restartedRecord = wbAfterRestart.Get<ExtensionManager>().TryGetRecord(extItem.Id)!;
        Assert.False(restartedRecord.IsEnabled);
        Assert.False(restartedRecord.BootEnabled);
        Assert.False(restartedRecord.RequiresRestart);
        Assert.IsType<RuntimeInactive>(restartedRecord.RuntimeState.Value);
    }

    [AvaloniaFact]
    public async Task ExtensionsRuntime_SupportsOverwriteConfirmation_RevertStagedChanges_AndStartupGcAndDataPurge()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home-overwrite-gc");
        var v1Package = await BuildPackedNoteExtensionAsync(Path.Combine(_sandboxRoot, "build-v1"), version: "1.0.0", ct);
        var v2Package = await BuildPackedNoteExtensionAsync(Path.Combine(_sandboxRoot, "build-v2"), version: "2.0.0", ct);
        var extId = new ExtensionId("noqaro.example");

        Assert.IsType<ExtensionStaged>((await NoqaroTestWorkbench.InstallPackageAsync(homeDir, v1Package, ct)).Value);

        string v1SlotPhysical;
        await using (var wb1 = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: false, ct: ct))
        {
            var manager = wb1.Get<ExtensionManager>();
            var v1Rec = manager.TryGetRecord(extId)!;
            Assert.Equal("1.0.0", v1Rec.Version);
            Assert.IsType<RuntimeActive>(v1Rec.RuntimeState.Value);
            v1SlotPhysical = Path.Combine(homeDir, "extensions", ((PackagedExtensionOrigin)v1Rec.Origin).StoreRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(Directory.Exists(v1SlotPhysical));

            // 1. Installing duplicate with overwrite: false returns ExtensionAlreadyExists without mutating catalog
            var duplicate = await manager.InstallPackageAsync(v2Package, overwrite: false, ct);
            var exists = Assert.IsType<ExtensionAlreadyExists>(duplicate.Value);
            Assert.Equal("1.0.0", exists.Existing.Version);
            Assert.Equal("2.0.0", exists.Incoming.Version);
            Assert.IsType<PackageUnchanged>(manager.TryGetRecord(extId)!.PackageChange.Value);

            // 2. Retrying with overwrite: true stages v2 into a distinct store slot while v1 stays active
            var staged = Assert.IsType<ExtensionStaged>((await manager.InstallPackageAsync(v2Package, overwrite: true, ct)).Value);
            Assert.True(staged.OverwroteExisting);
            var replacedRec = manager.TryGetRecord(extId)!;
            Assert.Equal("2.0.0", replacedRec.Version);
            Assert.IsType<RuntimeActive>(replacedRec.RuntimeState.Value);
            var stagedReplace = Assert.IsType<PackageStagedReplace>(replacedRec.PackageChange.Value);
            Assert.Equal("1.0.0", stagedReplace.PreviousVersion);
            var v2FirstSlotPhysical = Path.Combine(homeDir, "extensions", ((PackagedExtensionOrigin)replacedRec.Origin).StoreRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.NotEqual(v1SlotPhysical, v2FirstSlotPhysical);
            Assert.True(Directory.Exists(v1SlotPhysical));
            Assert.True(Directory.Exists(v2FirstSlotPhysical));

            // 3. Reverting staged replace deletes the unused v2 slot and restores v1 cleanly
            Assert.IsType<ExtensionReverted>((await manager.RevertPackageChangeAsync(extId, ct)).Value);
            Assert.False(Directory.Exists(v2FirstSlotPhysical));
            var restoredRec = manager.TryGetRecord(extId)!;
            Assert.Equal("1.0.0", restoredRec.Version);
            Assert.IsType<PackageUnchanged>(restoredRec.PackageChange.Value);
            Assert.False(restoredRec.RequiresRestart);

            // 4. Stage v2 replace again and plant an unmapped old slot (simulating previous OS process slot) so startup GC sweeps it
            Assert.IsType<ExtensionStaged>((await manager.InstallPackageAsync(v2Package, overwrite: true, ct)).Value);
        }

        var unmappedOldSlot = Path.Combine(homeDir, "extensions", "store", "noqaro.example", "0.9.0-previous-process");
        Directory.CreateDirectory(unmappedOldSlot);
        await File.WriteAllTextAsync(Path.Combine(unmappedOldSlot, "old.dll"), "stale", ct);

        await using (var wb2 = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: false, ct: ct))
        {
            // Unlocked old slot is swept, and even if the in-process xUnit runner still holds a CLR handle on v1SlotPhysical's DLL,
            // startup GC tolerates the Windows handle without failing and activates v2.0.0 from its immutable slot!
            Assert.False(Directory.Exists(unmappedOldSlot));
            var manager2 = wb2.Get<ExtensionManager>();
            var v2Rec = manager2.TryGetRecord(extId)!;
            Assert.Equal("2.0.0", v2Rec.Version);
            Assert.IsType<RuntimeActive>(v2Rec.RuntimeState.Value);
            Assert.IsType<PackageUnchanged>(v2Rec.PackageChange.Value);

            // 5. Stage uninstall with purgeData: true, revert it, then stage uninstall with purgeData: true again
            var uninst1 = Assert.IsType<ExtensionUninstalled>((await manager2.UninstallAsync(extId, purgeData: true, ct)).Value);
            Assert.False(uninst1.RemovedImmediately);
            var pendingUninst = Assert.IsType<PackageStagedUninstall>(manager2.TryGetRecord(extId)!.PackageChange.Value);
            Assert.True(pendingUninst.PurgeData);

            Assert.IsType<ExtensionReverted>((await manager2.RevertPackageChangeAsync(extId, ct)).Value);
            Assert.IsType<PackageUnchanged>(manager2.TryGetRecord(extId)!.PackageChange.Value);
            Assert.DoesNotContain(extId, manager2.Current.Catalog.PendingPurgeDataExtensions);

            Assert.IsType<ExtensionUninstalled>((await manager2.UninstallAsync(extId, purgeData: true, ct)).Value);
            Assert.True(Directory.Exists(Path.Combine(homeDir, "data", "extensions", extId.Value)));
        }

        // 6. Next startup removes uninstalled record and purges data directory
        await using (var wb3 = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: false, ct: ct))
        {
            Assert.Null(wb3.Get<ExtensionManager>().TryGetRecord(extId));
            Assert.False(Directory.Exists(Path.Combine(homeDir, "data", "extensions", extId.Value)));
        }
    }

    [AvaloniaFact]
    public async Task ExtensionsPanel_AsksBeforeUninstalling_AndCancelsStagedInstallImmediately()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = new AppHome(Path.Combine(_sandboxRoot, "home-uninstall"));
        var hostIds = ContributionRegistration.ExtractContributedIds(WorkbenchCompositionRoot.HostContributionAssemblies);
        using var manager = ExtensionManager.CreateOffline(
            home, WorkbenchExtension.Assembly, hostIds, Noqaro.Tests.Common.TestProduct.Default);
        var package = await BuildPackedNoteExtensionAsync(Path.Combine(_sandboxRoot, "build-uninstall"), version: "1.0.0", ct);
        Assert.IsType<ExtensionStaged>((await manager.InstallPackageAsync(package, cancellationToken: ct)).Value);

        using var l10n = new Workbench.Localization.LocalizationService(
            new EnUsSettings(),
            AppearanceSettings.Language,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Workbench.Localization.LocalizationService>.Instance);
        l10n.Initialize();
        l10n.MountResources(new ExtensionId("noqaro.workbench"), Workbench.Shell.Localization.WorkbenchLocales.LoadEmbeddedFtlMap(Noqaro.Tests.Common.TestProduct.Default));

        using var declining = new ExtensionsViewModel(manager, new AnsweringDialogs(answer: false), l10n);
        await declining.Overview.UninstallCommand.ExecuteAsync(declining.SelectedItem);
        Assert.Single(manager.Current.OrderedRecords);

        using var accepting = new ExtensionsViewModel(manager, new AnsweringDialogs(answer: true), l10n);
        await accepting.Overview.UninstallCommand.ExecuteAsync(accepting.SelectedItem);
        Assert.Empty(manager.Current.OrderedRecords);
    }

    [AvaloniaFact]
    public async Task DevLink_ShadowsBuildDirectory_AllowsInPlaceRebuild_AndAppliesOnRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home-devlink");
        var wsDir = Path.Combine(_sandboxRoot, "ws-devlink");
        var linkDir = Path.Combine(_sandboxRoot, "linked-ext-out");
        Directory.CreateDirectory(wsDir);
        await File.WriteAllTextAsync(Path.Combine(wsDir, "hello.noqnote"), "DevLink note", ct);

        await CompileDevLinkNoteExtensionAsync(linkDir, version: "1.0.0", ct);
        var extId = new ExtensionId("noqaro.devlink");
        var toolId = new ToolWindowId("noqaro.devlink/inspector");
        var cmdId = new CommandId("noqaro.devlink/report-version");

        // 1. Linking while running stages PackageStagedInstall without dynamic ALC load
        await using (var wb0 = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: false, ct: ct))
        {
            var manager0 = wb0.Get<ExtensionManager>();
            Assert.IsType<ExtensionStaged>((await manager0.LinkDirectoryAsync(linkDir, cancellationToken: ct)).Value);
            var stagedRec = manager0.TryGetRecord(extId)!;
            Assert.True(stagedRec.IsDevelopmentLink);
            Assert.IsType<RuntimeInactive>(stagedRec.RuntimeState.Value);
            Assert.IsType<PackageStagedInstall>(stagedRec.PackageChange.Value);
            Assert.True(stagedRec.RequiresRestart);
        }

        // 2. Restart activates v1.0.0 from shadow directory, leaving linkDir unlocked for in-place rebuild!
        await using (var wb1 = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, ct: ct))
        {
            var manager1 = wb1.Get<ExtensionManager>();
            var v1Record = manager1.TryGetRecord(extId)!;
            Assert.Equal("1.0.0", v1Record.Manifest.Version);
            Assert.IsType<RuntimeActive>(v1Record.RuntimeState.Value);

            var noteUri = wb1.Get<FileSystemRegistry>().FromLocalPath(Path.Combine(wsDir, "hello.noqnote"));
            await wb1.Get<IEditors>().OpenAsync(noteUri, cancellationToken: ct);
            wb1.Get<IToolWindows>().Show(toolId);
            wb1.RunJobs();

            Assert.Single(wb1.Get<MainViewModel>().Documents);
            Assert.Equal(toolId, wb1.Get<WorkbenchStore>().Current.RightPane.ActiveRegularTool);
            Assert.IsType<CommandSucceeded>((await wb1.Get<CommandService>().ExecuteAsync(cmdId, ct)).Value);
            Assert.Contains("v1.0.0", wb1.Dialogs.Messages);

            // Overwrite DLL & manifest IN-PLACE while v1.0.0 is actively running (zero Windows file lock!)
            await CompileDevLinkNoteExtensionAsync(linkDir, version: "1.1.0", ct);
            await wb1.CloseWindowAsync(ct);
        }

        // 3. Next startup automatically syncs linked directory snapshot to v1.1.0
        await using (var wb2 = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, ct: ct))
        {
            var manager2 = wb2.Get<ExtensionManager>();
            var v2Record = manager2.TryGetRecord(extId)!;
            Assert.Equal("1.1.0", v2Record.Manifest.Version);
            Assert.IsType<RuntimeActive>(v2Record.RuntimeState.Value);

            Assert.IsType<CommandSucceeded>((await wb2.Get<CommandService>().ExecuteAsync(cmdId, ct)).Value);
            Assert.Contains("v1.1.0", wb2.Dialogs.Messages);

            // Unlinking stages removal for next restart and preserves source build directory
            var unlinked = Assert.IsType<ExtensionUninstalled>((await manager2.UnlinkAsync(extId, ct)).Value);
            Assert.False(unlinked.RemovedImmediately);
            Assert.IsType<PackageStagedUninstall>(manager2.TryGetRecord(extId)!.PackageChange.Value);
            Assert.True(File.Exists(Path.Combine(linkDir, "Noqaro.DevLinkExtension.dll")));

            await wb2.CloseWindowAsync(ct);
        }

        await using (var wb3 = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: false, ct: ct))
        {
            Assert.Null(wb3.Get<ExtensionManager>().TryGetRecord(extId));
            Assert.True(File.Exists(Path.Combine(linkDir, "Noqaro.DevLinkExtension.dll")));
        }
    }

    [AvaloniaFact]
    public async Task WorkbenchLifetime_RequestRestart_CancelsRestartSignalWhenUnsavedCloseIsCanceled()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home-restart-cancel");
        var restartSignal = new WorkbenchRestartSignal();
        var prompts = new CancelDirtyClosePrompts { Choice = UnsavedCloseChoice.Cancel };

        await using var wb = await NoqaroTestWorkbench.StartAsync(
            _sandboxRoot,
            homeDir,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton(restartSignal));
                services.Replace(ServiceDescriptor.Singleton<IWorkbenchPrompts>(prompts));
            },
            ct: ct);

        // Create a dirty untitled text document
        Assert.IsType<CommandSucceeded>((await wb.Get<CommandService>().ExecuteAsync(new CommandId("noqaro.workbench/document.new-untitled"), ct)).Value);
        wb.RunJobs();
        var untitledUri = wb.Get<WorkbenchTabHost>().DocumentTabs[0].Resource;
        var doc = Assert.IsType<DocumentOpened<TextDocument>>(
            (await wb.Get<IDocuments>().OpenAsync<TextDocument>(untitledUri, ct)).Value).Document;
        doc.ReplaceAll("unsaved text");
        wb.RunJobs();
        Assert.True(wb.Get<MainViewModel>().Documents[0].IsDirty);

        // 1. RequestRestart triggers close -> user cancels unsaved prompt -> restartSignal is automatically cleared!
        wb.Get<WorkbenchLifetime>().RequestRestart();
        await NoqaroTestWorkbench.WaitUntilAsync(() => prompts.PromptCount == 1, ct);
        wb.RunJobs();
        Assert.False(restartSignal.IsRequested);
        Assert.True(wb.Window.IsVisible);

        // 2. User chooses Discard on second restart request -> window closes and restartSignal remains armed
        prompts.Choice = UnsavedCloseChoice.Discard;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wb.Window.Closed += (_, _) => closed.TrySetResult();
        wb.Get<WorkbenchLifetime>().RequestRestart();
        while (!closed.Task.IsCompleted)
        {
            ct.ThrowIfCancellationRequested();
            wb.RunJobs();
            await Task.Delay(15, ct);
        }

        Assert.True(restartSignal.IsRequested);
    }

    private sealed class CancelDirtyClosePrompts : IWorkbenchPrompts
    {
        public UnsavedCloseChoice Choice { get; set; } = UnsavedCloseChoice.Cancel;
        public int PromptCount { get; private set; }

        public Task<UnsavedCloseChoice> ConfirmUnsavedCloseAsync(string documentTitle)
        {
            PromptCount++;
            return Task.FromResult(Choice);
        }

        public Task<SaveConflictChoice> ConfirmSaveConflictAsync(string documentTitle, DocumentExternalStatus externalStatus) =>
            Task.FromResult(SaveConflictChoice.Overwrite);

        public Task<string?> PromptAsync(string title, string? placeholder = null, string? initialValue = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task ShowMessageAsync(string message, string? title = null, MessageKind kind = MessageKind.Information, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> ConfirmAsync(string message, string title, string? confirmText = null, string? cancelText = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task ShowContentAsync(string title, Avalonia.Controls.Control content, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<QuickPickResult<T>> PickAsync<T>(
            IReadOnlyList<Noqaro.Jewel.Controls.QuickPickItem<T>> items,
            Noqaro.Jewel.Controls.QuickPickOptions<T>? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<QuickPickResult<T>>(items.FirstOrDefault(static i => i.IsEnabled) is { } first
                ? new QuickPickSelected<T>(first)
                : PickCanceled.Instance);
    }

    private static async Task CompileDevLinkNoteExtensionAsync(string outputDir, string version, CancellationToken ct)
    {
        var source = $$"""
            using System;
            using System.Collections.Immutable;
            using System.Text;
            using System.Threading;
            using System.Threading.Tasks;
            using Avalonia.Controls;
            using CommunityToolkit.Mvvm.Input;
            using Noqaro.Extensibility;
            using Zio;

            namespace Noqaro.DevLinkExtension;

            [Extension(
                "noqaro.devlink",
                L10n.Keys.ExtName,
                Publisher = "Noqaro Team",
                License = "MIT",
                Support = "https://noqaro.dev/support")]
            public sealed class DevLinkExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder
                        .AddDocument<DevLinkNoteDocument, DevLinkNoteFormat, string>("note", new() { DisplayName = L10n.DocNote })
                        .AddEditor<DevLinkNoteSession, DevLinkNoteView>("note-view", new()
                        {
                            DisplayName = L10n.EditorNoteView,
                            FilePatterns = ["*.noqnote"]
                        });
                    builder
                        .AddToolWindow<DevLinkInspectorViewModel, DevLinkInspectorView>("inspector", new()
                        {
                            Title = L10n.ToolInspector,
                            Location = ToolWindowLocation.Right
                        });
                    builder.Commands.Add<ReportVersionCommands>(commands =>
                    {
                        commands.Add("report-version", static c => c.ReportVersionCommand, new() { Title = L10n.CmdReportVersion });
                    });
                }
            }

            public sealed class DevLinkNoteFormat : IDocumentFormat<string>
            {
                public async Task<DocumentReadResult<string>> ReadAsync(
                    ResourceUri resource,
                    System.IO.Stream input,
                    CancellationToken ct = default)
                {
                    using var reader = new System.IO.StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                    var text = await reader.ReadToEndAsync(ct);
                    return new DocumentRead<string>(text);
                }

                public async Task WriteAsync(
                    string content,
                    ResourceUri destination,
                    System.IO.Stream output,
                    CancellationToken ct = default)
                {
                    var bytes = Encoding.UTF8.GetBytes(content);
                    await output.WriteAsync(bytes, ct);
                }
            }

            public sealed class DevLinkNoteDocument(IDocumentContext<string> context) : IDocument<string>
            {
                private readonly R3.ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());
                public string Text { get; } = context.InitialContent;
                public R3.ReadOnlyReactiveProperty<ContentVersion> Version => _version;
                public string ExportContent() => Text;
                public ValueTask DisposeAsync()
                {
                    _version.Dispose();
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class DevLinkNoteSession(DevLinkNoteDocument document) : IEditorSession
            {
                public string Text { get; } = document.Text;
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public sealed class DevLinkNoteView : TextBox
            {
                protected override void OnDataContextChanged(EventArgs e)
                {
                    base.OnDataContextChanged(e);
                    if (DataContext is DevLinkNoteSession session)
                        Text = session.Text;
                }
            }

            public sealed class DevLinkInspectorViewModel : IToolWindow;
            public sealed class DevLinkInspectorView : TextBlock
            {
                public DevLinkInspectorView() => Text = "Inspector v{{version}}";
            }

            public sealed partial class ReportVersionCommands(IDialogs dialogs)
            {
                [RelayCommand]
                private Task ReportVersionAsync() =>
                    dialogs.ShowMessageAsync("Running v{{version}}", "v{{version}}", MessageKind.Information);
            }
            """;

        var extra = new Dictionary<string, string>
        {
            ["locales/en-US.ftl"] = """
                ext-name = DevLink Extension
                doc-note = DevLink Note
                editor-note-view = DevLink Note Editor
                tool-inspector = DevLink Inspector
                cmd-report-version = Report Version
                """
        };

        var compiled = await ExtensionTestCompiler.CompileAsync(
            "Noqaro.DevLinkExtension",
            source,
            outputDir,
            pack: false,
            extraFiles: extra,
            version: version,
            ct: ct);

        Assert.True(compiled.Succeeded, string.Join(Environment.NewLine, compiled.CompilationDiagnostics));
    }

    private sealed class AnsweringDialogs(bool answer) : IDialogs
    {
        public List<string> Questions { get; } = [];
        public Task ShowMessageAsync(string message, string? title = null, MessageKind kind = MessageKind.Information, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> ConfirmAsync(string message, string title, string? confirmText = null, string? cancelText = null, CancellationToken cancellationToken = default)
        {
            Questions.Add(title);
            return Task.FromResult(answer);
        }

        public Task<string?> PromptAsync(string title, string? placeholder = null, string? initialValue = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task ShowContentAsync(string title, Avalonia.Controls.Control content, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<QuickPickResult<T>> PickAsync<T>(
            IReadOnlyList<Noqaro.Jewel.Controls.QuickPickItem<T>> items,
            Noqaro.Jewel.Controls.QuickPickOptions<T>? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<QuickPickResult<T>>(items.FirstOrDefault(static i => i.IsEnabled) is { } first
                ? new QuickPickSelected<T>(first)
                : PickCanceled.Instance);
    }

    private static async Task<string> BuildPackedNoteExtensionAsync(string buildDir, string version, CancellationToken ct)
    {
        const string source = """
            using System;
            using System.Collections.Immutable;
            using System.Text;
            using System.Threading;
            using System.Threading.Tasks;
            using Avalonia.Controls;
            using CommunityToolkit.Mvvm.Input;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Noqaro.Extensibility;
            using Zio;

            namespace Noqaro.ExampleExtension;

            [Extension(
                "noqaro.example",
                L10n.Keys.ExtName,
                Publisher = "Noqaro Team",
                License = "MIT",
                Support = "https://noqaro.dev/issues",
                HomepageUrl = "https://noqaro.dev",
                ReadmePath = "README.md",
                TermsPath = "TERMS.md")]
            public sealed class ExampleExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.Services.AddHostedService<ActivationMarkerService>();
                    builder
                        .AddDocument<NoteDocument, NoteDocumentFormat, string>("note", new() { DisplayName = L10n.DocNote })
                        .AddEditor<NoteSession, NoteView>("note-view", new()
                        {
                            DisplayName = L10n.EditorNoteView,
                            FilePatterns = ["*.noqnote"]
                        });
                    builder.Commands.Add<ShowPackageInfoCommands>(commands =>
                    {
                        commands.Add("show-info", static c => c.ShowPackageInfoCommand, new()
                        {
                            Title = L10n.CmdShowInfo,
                            KeyBindings = ["Ctrl+M, Ctrl+I"]
                        });
                    });
                }
            }

            public sealed class ActivationMarkerService(IExtensionInfo info) : IHostedService
            {
                public async Task StartAsync(CancellationToken cancellationToken)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Zio.FileSystemAsyncExtensions.WriteAllTextAsync(
                        info.Storage.Data,
                        "/activated.txt",
                        $"Activated {info.Id} {info.Version}",
                        cancellationToken);
                }

                public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            }

            public sealed class NoteDocumentFormat : IDocumentFormat<string>
            {
                public async Task<DocumentReadResult<string>> ReadAsync(
                    ResourceUri resource,
                    System.IO.Stream input,
                    CancellationToken ct = default)
                {
                    using var reader = new System.IO.StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                    var text = await reader.ReadToEndAsync(ct);
                    return new DocumentRead<string>(text);
                }

                public async Task WriteAsync(
                    string content,
                    ResourceUri destination,
                    System.IO.Stream output,
                    CancellationToken ct = default)
                {
                    var bytes = Encoding.UTF8.GetBytes(content);
                    await output.WriteAsync(bytes, ct);
                }
            }

            public sealed class NoteDocument(IDocumentContext<string> context) : IDocument<string>
            {
                private readonly R3.ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());
                public string Text { get; } = context.InitialContent;
                public R3.ReadOnlyReactiveProperty<ContentVersion> Version => _version;
                public string ExportContent() => Text;
                public ValueTask DisposeAsync()
                {
                    _version.Dispose();
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class NoteSession(NoteDocument document) : IEditorSession
            {
                public string Text { get; } = document.Text;
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public sealed class NoteView : TextBox
            {
                public NoteView()
                {
                    IsReadOnly = true;
                    AcceptsReturn = true;
                }

                protected override void OnDataContextChanged(EventArgs e)
                {
                    base.OnDataContextChanged(e);
                    if (DataContext is NoteSession session)
                        Text = session.Text;
                }
            }

            public sealed partial class ShowPackageInfoCommands(IDialogs dialogs)
            {
                [RelayCommand]
                private Task ShowPackageInfoAsync() =>
                    dialogs.ShowMessageAsync("Example extension active.", "Example Extension", MessageKind.Information);
            }
            """;

        var extra = new Dictionary<string, string>
        {
            ["README.md"] = "# Example Notes & Diagnostics\n\nSelf-contained E2E fixture.",
            ["TERMS.md"] = "# Terms of Use\n\nLocal-only processing.",
            ["locales/en-US.ftl"] = """
                ext-name = Example Notes & Diagnostics
                doc-note = Example Note
                editor-note-view = Example Note Viewer
                cmd-show-info = Show Package Info
                """
        };

        var compiled = await ExtensionTestCompiler.CompileAsync(
            "Noqaro.ExampleExtension",
            source,
            buildDir,
            pack: true,
            extraFiles: extra,
            version: version,
            ct: ct);

        Assert.True(compiled.Succeeded, string.Join(Environment.NewLine, compiled.CompilationDiagnostics));
        return compiled.PackagePath!;
    }

    [AvaloniaFact]
    public async Task Workbench_Dispose_DeactivatesExtensionsInReverseDependencyOrder_AndBoundsHungDeactivate()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home-reverse-deactivate");
        var orderLogPath = Path.Combine(_sandboxRoot, "deactivate-order.txt");

        var baseSource = $$"""
            using System;
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Noqaro.Extensibility;

            namespace Acme.BaseDep;

            [Extension("ext.base", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
            public sealed class BaseDepExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.Services.AddHostedService<BaseDepService>();
                }
            }

            public sealed class BaseDepService : IHostedService
            {
                public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
                public Task StopAsync(CancellationToken cancellationToken)
                {
                    File.AppendAllLines(@"{{orderLogPath}}", ["ext.base"]);
                    return Task.CompletedTask;
                }
            }
            """;

        var consumerSource = $$"""
            using System;
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Noqaro.Extensibility;

            namespace Acme.ConsumerDep;

            [Extension("ext.consumer", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
            public sealed class ConsumerDepExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.Services.AddHostedService<ConsumerDepService>();
                }
            }

            public sealed class ConsumerDepService : IHostedService
            {
                public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
                public async Task StopAsync(CancellationToken cancellationToken)
                {
                    File.AppendAllLines(@"{{orderLogPath}}", ["ext.consumer"]);
                    await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                }
            }
            """;

        var baseCompiled = await ExtensionTestCompiler.CompileAsync(
            "Acme.BaseDep",
            baseSource,
            Path.Combine(_sandboxRoot, "build-base"),
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Base Dep"
            },
            ct: ct);
        Assert.True(baseCompiled.Succeeded, string.Join(Environment.NewLine, baseCompiled.CompilationDiagnostics));

        var consumerCompiled = await ExtensionTestCompiler.CompileAsync(
            "Acme.ConsumerDep",
            consumerSource,
            Path.Combine(_sandboxRoot, "build-consumer"),
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Consumer Dep"
            },
            ct: ct);
        Assert.True(consumerCompiled.Succeeded, string.Join(Environment.NewLine, consumerCompiled.CompilationDiagnostics));

        Assert.IsType<ExtensionStaged>((await NoqaroTestWorkbench.InstallPackageAsync(homeDir, baseCompiled.PackagePath!, ct)).Value);
        Assert.IsType<ExtensionStaged>((await NoqaroTestWorkbench.InstallPackageAsync(homeDir, consumerCompiled.PackagePath!, ct)).Value);

        var wb = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, ct: ct);
        await wb.CloseWindowAsync(ct);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await wb.DisposeAsync();
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"Host disposal took too long: {sw.Elapsed}");
        var order = await File.ReadAllLinesAsync(orderLogPath, ct);
        Assert.Equal(["ext.consumer", "ext.base"], order);
    }

    [AvaloniaFact]
    public async Task MarketplaceEcosystem_TopologicalBoot_Blocking_CascadeDisable_IconChangelog_AndMultiProviderSchemeLock()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home-ecosystem");
        var bootLogPath = Path.Combine(_sandboxRoot, "boot-order.txt");

        // 1. 'zeta.base' (sorts alphabetically AFTER 'alpha.consumer', provides 's3' FS, custom SVG icon, and CHANGELOG.md)
        var zetaSource = $$"""
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Noqaro.Extensibility;
            using Zio.FileSystems;

            namespace Zeta.Base;

            [Extension(
                "zeta.base",
                L10n.Keys.ExtName,
                Publisher = "Zeta Labs",
                License = "MIT",
                Support = "https://zeta.example/support",
                IconPath = "icon.svg",
                ReadmePath = "README.md",
                ChangelogPath = "CHANGELOG.md")]
            public sealed class ZetaBaseExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.Services.AddHostedService<ZetaBootLogger>();
                    builder.AddFileSystem("s3", new() { DisplayName = L10n.FsName }, async (_, token) =>
                    {
                        var fs = new MemoryFileSystemAsync();
                        await Zio.FileSystemAsyncExtensions.WriteAllTextAsync(fs, "/provider.txt", "zeta", cancellationToken: token);
                        return fs;
                    });
                    builder.AddFileSystem("webdav", new() { DisplayName = L10n.FsWebdav }, (_, _) =>
                        Task.FromResult<Zio.IFileSystemAsync>(new MemoryFileSystemAsync()));
                }
            }

            public sealed class ZetaBootLogger : IHostedService
            {
                public Task StartAsync(CancellationToken cancellationToken)
                {
                    File.AppendAllLines(@"{{bootLogPath}}", ["start:zeta.base"]);
                    return Task.CompletedTask;
                }

                public Task StopAsync(CancellationToken cancellationToken)
                {
                    File.AppendAllLines(@"{{bootLogPath}}", ["stop:zeta.base"]);
                    return Task.CompletedTask;
                }
            }
            """;

        // 2. 'alpha.consumer' (depends on 'zeta.base', recommends 'acme.optional', ALSO provides 's3' FS!)
        var alphaSource = $$"""
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Noqaro.Extensibility;
            using Zio.FileSystems;

            namespace Alpha.Consumer;

            [Extension(
                "alpha.consumer",
                L10n.Keys.ExtName,
                Publisher = "Alpha Team",
                License = "MIT",
                Support = "https://alpha.example/support")]
            [ExtensionDependency("zeta.base", L10n.Keys.DepZeta)]
            [ExtensionRecommendation("acme.optional", L10n.Keys.RecOpt)]
            public sealed class AlphaConsumerExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.Services.AddHostedService<AlphaBootLogger>();
                    builder.AddFileSystem("s3", new() { DisplayName = L10n.FsName }, async (_, token) =>
                    {
                        var fs = new MemoryFileSystemAsync();
                        await Zio.FileSystemAsyncExtensions.WriteAllTextAsync(fs, "/provider.txt", "alpha", cancellationToken: token);
                        return fs;
                    });
                }
            }

            public sealed class AlphaBootLogger : IHostedService
            {
                public Task StartAsync(CancellationToken cancellationToken)
                {
                    File.AppendAllLines(@"{{bootLogPath}}", ["start:alpha.consumer"]);
                    return Task.CompletedTask;
                }

                public Task StopAsync(CancellationToken cancellationToken)
                {
                    File.AppendAllLines(@"{{bootLogPath}}", ["stop:alpha.consumer"]);
                    return Task.CompletedTask;
                }
            }
            """;

        // 3. 'orphan.ext' (depends on uninstalled 'missing.core' -> installs fine, blocked at startup)
        const string orphanSource = """
            using Noqaro.Extensibility;

            namespace Orphan.Ext;

            [Extension("orphan.ext", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "https://acme.example/support")]
            [ExtensionDependency("missing.core", L10n.Keys.DepMissing)]
            public sealed class OrphanExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder) { }
            }
            """;

        // 4. 'cycle.one' <-> 'cycle.two' (circular required dependencies -> both blocked at startup)
        const string cycleOneSource = """
            using Noqaro.Extensibility;
            namespace Cycle.One;
            [Extension("cycle.one", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "https://acme.example/support")]
            [ExtensionDependency("cycle.two", L10n.Keys.DepTwo)]
            public sealed class CycleOneExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder) { }
            }
            """;

        const string cycleTwoSource = """
            using Noqaro.Extensibility;
            namespace Cycle.Two;
            [Extension("cycle.two", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "https://acme.example/support")]
            [ExtensionDependency("cycle.one", L10n.Keys.DepOne)]
            public sealed class CycleTwoExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder) { }
            }
            """;

        var zetaPkg = (await ExtensionTestCompiler.CompileAsync(
            "Zeta.Base",
            zetaSource,
            Path.Combine(_sandboxRoot, "eco-zeta"),
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["icon.svg"] = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16"><rect width="16" height="16" rx="3" fill="#36B37E"/><path d="M4 11L12 5M4 5h8M4 11h8" stroke="#FFFFFF" stroke-width="1.8" stroke-linecap="round"/></svg>""",
                ["README.md"] = "# Zeta Base\n\nCore S3 & WebDAV virtual file system driver.",
                ["CHANGELOG.md"] = "# Zeta Changelog\n\n## 1.0.0\n\n- Added `s3://` and `webdav://` virtual file system providers.\n- Added multi-provider scheme routing support.",
                ["locales/en-US.ftl"] = "ext-name = Zeta Base\nfs-name = Zeta S3\nfs-webdav = Zeta WebDAV"
            },
            ct: ct)).PackagePath!;

        var alphaPkg = (await ExtensionTestCompiler.CompileAsync(
            "Alpha.Consumer",
            alphaSource,
            Path.Combine(_sandboxRoot, "eco-alpha"),
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Alpha Consumer\nfs-name = Alpha S3\ndep-zeta = Uses Zeta Base core\nrec-opt = Pairs with Optional Tools"
            },
            ct: ct)).PackagePath!;

        var orphanPkg = (await ExtensionTestCompiler.CompileAsync(
            "Orphan.Ext",
            orphanSource,
            Path.Combine(_sandboxRoot, "eco-orphan"),
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Orphan Ext\ndep-missing = Requires missing core"
            },
            ct: ct)).PackagePath!;

        var cycle1Pkg = (await ExtensionTestCompiler.CompileAsync(
            "Cycle.One",
            cycleOneSource,
            Path.Combine(_sandboxRoot, "eco-c1"),
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Cycle One\ndep-two = Needs Cycle Two"
            },
            ct: ct)).PackagePath!;

        var cycle2Pkg = (await ExtensionTestCompiler.CompileAsync(
            "Cycle.Two",
            cycleTwoSource,
            Path.Combine(_sandboxRoot, "eco-c2"),
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Cycle Two\ndep-one = Needs Cycle One"
            },
            ct: ct)).PackagePath!;

        // Install consumer BEFORE base, plus orphan and cycle packages — all install cleanly!
        foreach (var pkg in new[] { alphaPkg, zetaPkg, orphanPkg, cycle1Pkg, cycle2Pkg })
            Assert.IsType<ExtensionStaged>((await NoqaroTestWorkbench.InstallPackageAsync(homeDir, pkg, ct)).Value);

        await using (var wb = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, ct: ct))
        {
            var manager = wb.Get<ExtensionManager>();
            Assert.IsType<RuntimeActive>(manager.TryGetRecord(new ExtensionId("zeta.base"))!.RuntimeState.Value);
            Assert.IsType<RuntimeActive>(manager.TryGetRecord(new ExtensionId("alpha.consumer"))!.RuntimeState.Value);
            Assert.IsType<RuntimeBlocked>(manager.TryGetRecord(new ExtensionId("orphan.ext"))!.RuntimeState.Value);
            Assert.IsType<RuntimeBlocked>(manager.TryGetRecord(new ExtensionId("cycle.one"))!.RuntimeState.Value);
            Assert.IsType<RuntimeBlocked>(manager.TryGetRecord(new ExtensionId("cycle.two"))!.RuntimeState.Value);

            // Both 's3' providers are active extensions, and 's3://' waits in ambiguous state until user locks a provider
            var fsRegistry = wb.Get<FileSystemRegistry>();
            var s3 = new ResourceScheme("s3");
            Assert.True(fsRegistry.IsAmbiguous(s3));

            var previewDir = Environment.GetEnvironmentVariable("NOQARO_PREVIEW_OUT_DIR");
            var canCaptureFrames = !string.IsNullOrWhiteSpace(previewDir) &&
                                   string.Equals(Environment.GetEnvironmentVariable("NOQARO_HEADLESS_SKIA"), "1", StringComparison.Ordinal);
            if (canCaptureFrames)
            {
                Directory.CreateDirectory(previewDir!);
                await wb.Get<SettingsService>().SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"), ct);
                wb.Window.Width = 1160;
                wb.Window.Height = 720;
                PumpSkiaFrames(wb, 6);

                // Capture Settings -> Workspace BEFORE resolving 's3://' so the ambiguous badge + dropdown are visible!
                var settingsLauncher = wb.Get<Noqaro.Workbench.Features.Settings.SettingsDialogLauncher>();
                await settingsLauncher.ShowOrActivateAsync("noqaro.workbench/workspace", ct);
                PumpSkiaFrames(wb, 10);
                CaptureSkiaWindow(settingsLauncher.OpenWindow!, Path.Combine(previewDir!, "settings-fs-providers-ambiguous.png"));
                settingsLauncher.OpenWindow!.Close();
                PumpSkiaFrames(wb, 4);
            }

            // Verify Settings -> Workspace ViewModel exposes both 's3://' (multi-provider) and 'webdav://' (single-provider)
            using (var wsSettingsVm = new Noqaro.Workbench.Features.Settings.WorkspaceSettingsViewModel(
                wb.Get<SettingsService>(),
                wb.Get<Noqaro.Workbench.Workspace.WorkspaceService>(),
                wb.Get<ILocalization>(),
                wb.Get<Noqaro.Workbench.Shell.Threading.IUiDispatcher>(),
                fsRegistry))
            {
                Assert.True(wsSettingsVm.HasSchemeProviders);
                var s3Row = Assert.Single(wsSettingsVm.SchemeProviders, r => r.Scheme == s3);
                Assert.True(s3Row.HasMultipleProviders);
                Assert.True(s3Row.IsAmbiguous);
                var webdavRow = Assert.Single(wsSettingsVm.SchemeProviders, r => r.Scheme == new ResourceScheme("webdav"));
                Assert.True(webdavRow.IsSingleProvider);
            }

            Assert.True(await FileSystemProviderPrompt.EnsureProviderSelectedAsync(
                fsRegistry,
                s3,
                wb.Get<IWorkbenchPrompts>(),
                wb.Get<ILocalization>(),
                ct));
            Assert.False(fsRegistry.IsAmbiguous(s3));
            Assert.True(wb.Get<ISettings>().Get(WorkbenchSettings.FileSystemProviders).ContainsKey(s3));

            if (canCaptureFrames)
            {
                var settingsLauncher = wb.Get<Noqaro.Workbench.Features.Settings.SettingsDialogLauncher>();
                await settingsLauncher.ShowOrActivateAsync("noqaro.workbench/workspace", ct);
                PumpSkiaFrames(wb, 10);
                CaptureSkiaWindow(settingsLauncher.OpenWindow!, Path.Combine(previewDir!, "settings-fs-providers-locked.png"));
                settingsLauncher.OpenWindow!.Close();
                PumpSkiaFrames(wb, 4);
            }

            // Verify Extensions UI renders SVG icon, Changelog tab, and Dependency/Recommendation items
            Assert.IsType<CommandSucceeded>((await wb.Get<CommandService>().ExecuteAsync(KnownWorkbenchIds.Commands.OpenExtensions, ct)).Value);
            wb.RunJobs();

            var extTab = Assert.Single(wb.Get<MainViewModel>().Documents.OfType<ViewTabItem>(), d => d.Id == KnownWorkbenchIds.ViewTabs.Extensions);
            var extVm = Assert.IsType<ExtensionsViewModel>(extTab.ViewModel);

            extVm.FocusExtension(new ExtensionId("zeta.base"));
            wb.RunJobs();
            Assert.IsType<SvgIcon>(extVm.SelectedItem!.Icon.Value);
            Assert.True(extVm.Overview.HasSelectedChangelog);
            extVm.Overview.SelectChangelogTabCommand.Execute(null);
            Assert.True(extVm.Overview.IsChangelogTabSelected);
            Assert.Contains(
                extVm.Overview.ActiveDocument.Blocks.OfType<MdHeadingBlock>(),
                h => h.Text.PlainText.Contains("Zeta Changelog", StringComparison.Ordinal));

            if (canCaptureFrames)
            {
                PumpSkiaFrames(wb, 10);
                CaptureSkiaWindow(wb.Window, Path.Combine(previewDir!, "extensions-changelog-and-svg-icon.png"));
            }

            extVm.FocusExtension(new ExtensionId("alpha.consumer"));
            wb.RunJobs();
            Assert.Equal(IntellijIcons.Nodes.Plugin, extVm.SelectedItem!.Icon);
            Assert.Single(extVm.SelectedItem.Dependencies);
            Assert.Single(extVm.SelectedItem.Recommendations);

            if (canCaptureFrames)
            {
                PumpSkiaFrames(wb, 10);
                CaptureSkiaWindow(wb.Window, Path.Combine(previewDir!, "extensions-dependencies-and-recommendations.png"));

                extVm.FocusExtension(new ExtensionId("orphan.ext"));
                PumpSkiaFrames(wb, 10);
                CaptureSkiaWindow(wb.Window, Path.Combine(previewDir!, "extensions-blocked-dependency.png"));
            }

            // Reverse-dependency protection blocks non-cascade disable, and cascade disables both atomically
            var blockedToggle = await manager.SetEnabledAsync(new ExtensionId("zeta.base"), enabled: false, cascade: false, ct);
            var blocked = Assert.IsType<ExtensionBlockedByDependents>(blockedToggle.Value);
            Assert.Equal([new ExtensionId("alpha.consumer")], blocked.Dependents);

            Assert.IsType<ExtensionToggled>((await manager.SetEnabledAsync(new ExtensionId("zeta.base"), enabled: false, cascade: true, ct)).Value);
            Assert.False(manager.TryGetRecord(new ExtensionId("zeta.base"))!.IsEnabled);
            Assert.False(manager.TryGetRecord(new ExtensionId("alpha.consumer"))!.IsEnabled);

            await wb.CloseWindowAsync(ct);
        }

        // Verify topological activation ('zeta.base' before 'alpha.consumer') and reverse shutdown ('alpha.consumer' before 'zeta.base')
        var bootEvents = await File.ReadAllLinesAsync(bootLogPath, ct);
        Assert.Equal(
            ["start:zeta.base", "start:alpha.consumer", "stop:alpha.consumer", "stop:zeta.base"],
            bootEvents);
    }

    private static void PumpSkiaFrames(NoqaroTestWorkbench wb, int count)
    {
        for (var i = 0; i < count; i++)
        {
            wb.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            wb.RunJobs();
        }
    }

    private static void CaptureSkiaWindow(Avalonia.Controls.Window window, string outputPath)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(outputPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private sealed class EnUsSettings : ISettings
    {
        public T Get<T>(Setting<T> setting) where T : notnull =>
            Equals(setting, AppearanceSettings.Language)
                ? (T)(object)new LocalePreference("en-US")
                : setting.DefaultValue;

        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull => Task.CompletedTask;
        public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull => Task.CompletedTask;
        public R3.ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull =>
            new R3.ReactiveProperty<T>(Get(setting));
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            try { Directory.Delete(_sandboxRoot, recursive: true); } catch { }
        }
    }
}
