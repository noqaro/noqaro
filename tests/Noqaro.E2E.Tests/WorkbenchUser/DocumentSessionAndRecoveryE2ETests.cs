using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Workspace;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class DocumentSessionAndRecoveryE2ETests
{
    [AvaloniaFact]
    public async Task NormalShutdownRestoresOpenTabs_WhileSimulatedCrashRestoresDirtyDraftsWithOfflineConflictBanner()
    {
        var ct = TestContext.Current.CancellationToken;
        var sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-recovery-e2e-{Guid.NewGuid():N}");
        var homeDir = Path.Combine(sandboxRoot, "home");
        var wsDir = Path.Combine(sandboxRoot, "project");
        Directory.CreateDirectory(wsDir);

        var fileA = Path.Combine(wsDir, "alpha.txt");
        var fileB = Path.Combine(wsDir, "beta.txt");
        await File.WriteAllTextAsync(fileA, "alpha-v1", Encoding.UTF8, ct);
        await File.WriteAllTextAsync(fileB, "beta-v1", Encoding.UTF8, ct);

        try
        {
            // Phase 1: Create workspace, open alpha.txt and beta.txt, then shut down cleanly
            await using (var wb1 = await NoqaroTestWorkbench.StartAsync(sandboxRoot, homeDir, ct: ct))
            {
                var workspace = wb1.Get<WorkspaceService>();
                var fileSystems = wb1.Get<FileSystemRegistry>();
                await workspace.CreateWorkspaceAsync("Project", activate: true, ct);
                await workspace.MountUriAsync(fileSystems.FromLocalPath(wsDir), ct: ct);

                var editors = wb1.Get<IEditors>();
                var uriA = fileSystems.FromLocalPath(fileA);
                var uriB = fileSystems.FromLocalPath(fileB);
                Assert.IsType<ResourceOpened>((await editors.OpenAsync(uriA, cancellationToken: ct)).Value);
                Assert.IsType<ResourceOpened>((await editors.OpenAsync(uriB, cancellationToken: ct)).Value);
                wb1.RunJobs();

                await wb1.CloseWindowAsync(ct);
            }

            // Clean shutdown must leave zero crash-recovery artifacts
            var recoveryDir = Path.Combine(homeDir, "state", "recovery");
            Assert.False(Directory.Exists(recoveryDir));

            // Offline before Phase 2: delete beta.txt and modify alpha.txt
            File.Delete(fileB);
            await File.WriteAllTextAsync(fileA, "alpha-v2-offline", Encoding.UTF8, ct);

            // Phase 2: Startup restores alpha.txt with fresh content, skips deleted beta.txt;
            // then make dirty edits to alpha.txt and an Untitled tab, flush recovery drafts, and simulate crash (no CloseWindowAsync)
            await using (var wb2 = await NoqaroTestWorkbench.StartAsync(sandboxRoot, homeDir, ct: ct))
            {
                var tabsVm = wb2.Get<DocumentTabsViewModel>();
                await NoqaroTestWorkbench.WaitUntilAsync(() => tabsVm.Documents.Count == 1, ct);

                var alphaTab = Assert.Single(tabsVm.Documents.OfType<DocumentTab>());
                Assert.Equal("alpha.txt", alphaTab.Title);
                Assert.False(alphaTab.IsDirty);

                var documents = wb2.Get<IDocuments>();
                var alphaDoc = Assert.IsType<DocumentOpened<TextDocument>>(
                    (await documents.OpenAsync<TextDocument>(alphaTab.Resource, ct)).Value).Document;
                alphaDoc.ReplaceAll("alpha-crashed-draft");

                await wb2.Get<CommandService>().ExecuteAsync(new CommandId("noqaro.workbench/document.new-untitled"), ct);
                wb2.RunJobs();
                Assert.Equal(2, tabsVm.Documents.Count);

                var untitledTab = tabsVm.Documents.OfType<DocumentTab>().First(t => t.Resource.Scheme == ResourceScheme.Untitled);
                var untitledDoc = Assert.IsType<DocumentOpened<TextDocument>>(
                    (await documents.OpenAsync<TextDocument>(untitledTab.Resource, ct)).Value).Document;
                untitledDoc.ReplaceAll("untitled-crashed-draft");
                wb2.RunJobs();

                var tracker = wb2.Get<DocumentRecoveryTracker>();
                await tracker.FlushDirtyDraftsAsync(ct);
                Assert.True(File.Exists(Path.Combine(recoveryDir, "index.json")));
                // Dispose wb2 WITHOUT CloseWindowAsync -> simulates unexpected process termination!
            }

            // Offline while crashed: external tool modifies alpha.txt on disk
            await File.WriteAllTextAsync(fileA, "alpha-v3-external-while-crashed", Encoding.UTF8, ct);

            // Phase 3: Restart after crash -> recovers both dirty drafts, flags alpha.txt as ModifiedExternally, and Overwrite resolves it
            await using (var wb3 = await NoqaroTestWorkbench.StartAsync(sandboxRoot, homeDir, ct: ct))
            {
                var tabsVm = wb3.Get<DocumentTabsViewModel>();
                await NoqaroTestWorkbench.WaitUntilAsync(() => tabsVm.Documents.Count == 2, ct);

                var recoveredAlpha = tabsVm.Documents.OfType<DocumentTab>().First(t => t.Title == "alpha.txt");
                var recoveredUntitled = tabsVm.Documents.OfType<DocumentTab>().First(t => t.Resource.Scheme == ResourceScheme.Untitled);

                Assert.True(recoveredAlpha.IsDirty);
                Assert.True(recoveredAlpha.IsModifiedExternally);
                Assert.True(recoveredUntitled.IsDirty);

                tabsVm.SelectDocument(recoveredAlpha);
                wb3.RunJobs();
                await tabsVm.OverwriteSelectedCommand.ExecuteAsync(null);
                wb3.RunJobs();

                Assert.False(recoveredAlpha.IsDirty);
                Assert.False(recoveredAlpha.IsModifiedExternally);
                Assert.Equal(DocumentExternalStatus.InSync, recoveredAlpha.ExternalStatus);
                Assert.Equal("alpha-crashed-draft", await File.ReadAllTextAsync(fileA, Encoding.UTF8, ct));

                // Verify TextEditorView encoding flyout renders declarative MVVM MenuItems with encoding options
                var textView = Assert.IsType<TextEditorView>(recoveredAlpha.View);
                var flyout = Assert.IsType<MenuFlyout>(textView.EncodingStatusButton.Flyout);
                flyout.ShowAt(textView.EncodingStatusButton);
                wb3.RunJobs();

                Assert.True(flyout.IsOpen);
                var menuItems = flyout.Items.OfType<MenuItem>().ToArray();
                Assert.Equal(2, menuItems.Length);
                Assert.All(menuItems, item =>
                {
                    Assert.True(item.IsVisible);
                    Assert.False(string.IsNullOrWhiteSpace(item.Header?.ToString()));
                    Assert.NotEmpty(Assert.IsAssignableFrom<IEnumerable<TextEncodingMenuItem>>(item.ItemsSource));
                });
                flyout.Hide();
                wb3.RunJobs();
            }
        }
        finally
        {
            if (Directory.Exists(sandboxRoot))
            {
                try { Directory.Delete(sandboxRoot, recursive: true); } catch { }
            }
        }
    }
}
