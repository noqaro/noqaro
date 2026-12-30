using System.Text;
using CsCheck;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using R3;
using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Text;
using Noqaro.Text.IO;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class DocumentExternalChangeAndRecoveryTests
{
    static DocumentExternalChangeAndRecoveryTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public async Task ExternalChangeMatrix_CleanAndDirtyModifyOrDelete_FollowsUnifiedStateMachine()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var memFs = new MemoryFileSystemAsync();
        await memFs.CreateDirectoryAsync("/proj", ct);
        await memFs.WriteAllTextAsync("/proj/clean.txt", "initial-clean", ct);
        await memFs.WriteAllTextAsync("/proj/to-delete-clean.txt", "bye-clean", ct);
        await memFs.WriteAllTextAsync("/proj/dirty-mod.txt", "base-mod", ct);
        await memFs.CreateDirectoryAsync("/proj/sub", ct);
        await memFs.WriteAllTextAsync("/proj/sub/dirty-del.txt", "base-del", ct);

        var (fileSystems, storage, watcher, contributions) = CreateTextHarness(memFs);
        using var _w = watcher;
        using var _s = storage;
        await using var documents = new DocumentRegistry(
            fileSystems,
            storage,
            watcher,
            NullLogger<DocumentRegistry>.Instance,
            contributions: contributions);

        // 1. Clean + External Modify -> silent in-place reload (TextDocument implements IReloadableDocument), Undo cleared, same instance kept
        var cleanOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(ResourceUri.File("/proj/clean.txt"), ct)).Value);
        var cleanId = cleanOpen.Id;
        var cleanDoc = cleanOpen.Document;

        cleanDoc.ReplaceAll("edited");
        await documents.SaveAsync(cleanId, cancellationToken: ct);
        Assert.True(cleanDoc.CanUndo.CurrentValue);

        await memFs.WriteAllTextAsync("/proj/clean.txt", "disk-v2", ct);
        await documents.CheckExternalChangesAsync(ct);

        Assert.Equal("disk-v2", cleanDoc.GetText());
        var cleanInfo = documents.Current.Single(i => i.Id == cleanId);
        Assert.False(cleanInfo.IsDirty);
        Assert.False(cleanDoc.CanUndo.CurrentValue);
        Assert.False(cleanInfo.IsReadOnly);
        Assert.Equal(DocumentExternalStatus.InSync, cleanInfo.ExternalStatus);

        var reopenedSame = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(ResourceUri.File("/proj/clean.txt"), ct)).Value);
        Assert.Equal(cleanId, reopenedSame.Id);
        Assert.Same(cleanDoc, reopenedSame.Document);

        // 2. Clean + External Delete -> automatically closes unviewed clean session
        var cleanDelOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(ResourceUri.File("/proj/to-delete-clean.txt"), ct)).Value);
        await memFs.DeleteFileAsync("/proj/to-delete-clean.txt", ct);
        await documents.CheckExternalChangesAsync(ct);
        Assert.DoesNotContain(documents.Current, i => i.Id == cleanDelOpen.Id);

        // 3. Dirty + External Modify -> ModifiedExternally, stays editable, Reject blocks, Revert on disk clears conflict, Overwrite/Reload resolve
        var dirtyModOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(ResourceUri.File("/proj/dirty-mod.txt"), ct)).Value);
        var dirtyModId = dirtyModOpen.Id;
        var dirtyModDoc = dirtyModOpen.Document;
        dirtyModDoc.ReplaceAll("local-v1");

        await memFs.WriteAllTextAsync("/proj/dirty-mod.txt", "external-v1", ct);
        await documents.CheckExternalChangesAsync(ct);

        var dirtyModInfo = documents.Current.Single(i => i.Id == dirtyModId);
        Assert.Equal(DocumentExternalStatus.ModifiedExternally, dirtyModInfo.ExternalStatus);
        Assert.False(dirtyModInfo.IsReadOnly);
        Assert.True(dirtyModInfo.IsDirty);
        Assert.True(dirtyModDoc.CanUndo.CurrentValue);

        // Still editable while in ModifiedExternally conflict state
        dirtyModDoc.ReplaceAll("local-v2");
        Assert.Equal("local-v2", dirtyModDoc.GetText());

        // Default SaveAsync(Reject) refuses to silently clobber external modification
        var rejectedSave = await documents.SaveAsync(dirtyModId, conflictPolicy: SaveConflictPolicy.Reject, cancellationToken: ct);
        Assert.IsType<DocumentSaveConflict>(rejectedSave.Value);

        // If external disk content is reverted back to baseline, conflict clears automatically back to InSync
        await memFs.WriteAllTextAsync("/proj/dirty-mod.txt", "base-mod", ct);
        await documents.CheckExternalChangesAsync(ct);
        dirtyModInfo = documents.Current.Single(i => i.Id == dirtyModId);
        Assert.Equal(DocumentExternalStatus.InSync, dirtyModInfo.ExternalStatus);
        Assert.True(dirtyModInfo.IsDirty);

        // Modify externally again, then resolve via Overwrite, then test ReloadAsync
        await memFs.WriteAllTextAsync("/proj/dirty-mod.txt", "external-v2", ct);
        await documents.CheckExternalChangesAsync(ct);
        Assert.Equal(DocumentExternalStatus.ModifiedExternally, documents.Current.Single(i => i.Id == dirtyModId).ExternalStatus);

        var overwritten = await documents.SaveAsync(dirtyModId, conflictPolicy: SaveConflictPolicy.Overwrite, cancellationToken: ct);
        var savedInfo = Assert.IsType<DocumentSaved>(overwritten.Value).Info;
        Assert.False(savedInfo.IsDirty);
        Assert.Equal(DocumentExternalStatus.InSync, savedInfo.ExternalStatus);
        Assert.Equal("local-v2", await memFs.ReadAllTextAsync("/proj/dirty-mod.txt", ct));

        dirtyModDoc.ReplaceAll("local-v3");
        await memFs.WriteAllTextAsync("/proj/dirty-mod.txt", "external-v3", ct);
        await documents.CheckExternalChangesAsync(ct);
        Assert.Equal(DocumentExternalStatus.ModifiedExternally, documents.Current.Single(i => i.Id == dirtyModId).ExternalStatus);

        var reloaded = await documents.ReloadAsync(dirtyModId, ct);
        var reloadedInfo = Assert.IsType<DocumentReloaded>(reloaded.Value).Info;
        Assert.Equal("external-v3", dirtyModDoc.GetText());
        Assert.False(reloadedInfo.IsDirty);
        Assert.False(dirtyModDoc.CanUndo.CurrentValue);
        Assert.Equal(DocumentExternalStatus.InSync, reloadedInfo.ExternalStatus);

        // 4. Dirty + External Delete (including parent directory removed) -> DeletedExternally, Overwrite recreates parent & file
        var dirtyDelOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(ResourceUri.File("/proj/sub/dirty-del.txt"), ct)).Value);
        var dirtyDelId = dirtyDelOpen.Id;
        var dirtyDelDoc = dirtyDelOpen.Document;
        dirtyDelDoc.ReplaceAll("rescued-draft");

        await memFs.DeleteDirectoryAsync("/proj/sub", isRecursive: true, ct);
        await documents.CheckExternalChangesAsync(ct);

        var dirtyDelInfo = documents.Current.Single(i => i.Id == dirtyDelId);
        Assert.Equal(DocumentExternalStatus.DeletedExternally, dirtyDelInfo.ExternalStatus);
        Assert.True(dirtyDelInfo.IsDirty);
        Assert.False(dirtyDelInfo.IsReadOnly);

        var delConflict = await documents.SaveAsync(dirtyDelId, conflictPolicy: SaveConflictPolicy.Reject, cancellationToken: ct);
        Assert.IsType<DocumentSaveConflict>(delConflict.Value);

        var recreated = await documents.SaveAsync(dirtyDelId, conflictPolicy: SaveConflictPolicy.Overwrite, cancellationToken: ct);
        var recreatedInfo = Assert.IsType<DocumentSaved>(recreated.Value).Info;
        Assert.Equal(DocumentExternalStatus.InSync, recreatedInfo.ExternalStatus);
        Assert.False(recreatedInfo.IsDirty);
        Assert.Equal("rescued-draft", await memFs.ReadAllTextAsync("/proj/sub/dirty-del.txt", ct));
    }

    [Fact]
    public async Task CrashRecovery_OfflineUnchangedModifiedDeletedAndUntitled_RestoresExactConflictStatesAndSelfErases()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var diskFs = new MemoryFileSystemAsync();
        await diskFs.CreateDirectoryAsync("/ws", ct);
        await diskFs.WriteAllTextAsync("/ws/unchanged.txt", "v0-unchanged", ct);
        await diskFs.WriteAllTextAsync("/ws/offline-mod.txt", "v0-mod", ct);
        await diskFs.WriteAllTextAsync("/ws/offline-del.txt", "v0-del", ct);

        await using var homeRootFs = new MemoryFileSystemAsync();
        await using var home = await AppHome.CreateAsync(homeRootFs, UPath.Root, ct: TestContext.Current.CancellationToken);
        using var recoveryStore = new DocumentRecoveryStore(home);

        var wsId = WorkspaceId.New();

        // Run 1: Open files + untitled, make dirty edits, stage recovery drafts, then simulate crash (dispose without ClearAll)
        {
            var (fs1, storage1, watcher1, contrib1) = CreateTextHarness(diskFs);
            using var _w1 = watcher1;
            using var _s1 = storage1;
            await using var docs1 = new DocumentRegistry(fs1, storage1, watcher1, NullLogger<DocumentRegistry>.Instance, contributions: contrib1);

            var dUnchanged = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs1.OpenAsync<TextDocument>(ResourceUri.File("/ws/unchanged.txt"), ct)).Value).Document;
            var dMod = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs1.OpenAsync<TextDocument>(ResourceUri.File("/ws/offline-mod.txt"), ct)).Value).Document;
            var dDel = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs1.OpenAsync<TextDocument>(ResourceUri.File("/ws/offline-del.txt"), ct)).Value).Document;
            var dUntitled = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs1.OpenAsync<TextDocument>(ResourceUri.Untitled("/Untitled-1"), ct)).Value).Document;

            dUnchanged.ReplaceAll("draft-unchanged");
            dMod.ReplaceAll("draft-mod");
            dDel.ReplaceAll("draft-del");
            dUntitled.ReplaceAll("draft-untitled");

            foreach (var actor in docs1.GetActiveSessionsSnapshot())
            {
                using var ms = new MemoryStream();
                await actor.EncodeCurrentSnapshotAsync(ms, ct);
                await recoveryStore.UpsertDraftAsync(
                    new RecoveryDraftEntry(
                        actor.Id,
                        wsId,
                        actor.Info.Resource,
                        actor.Info.ModelId,
                        [new EditorId("noqaro.workbench/text")],
                        actor.PersistedFingerprint),
                    ms.ToArray(),
                    ct);
            }

            Assert.True(await home.State.FileExistsAsync(UPath.Root / "recovery" / "index.json", TestContext.Current.CancellationToken));
        }

        // Offline mutations before Run 2 starts
        await diskFs.WriteAllTextAsync("/ws/offline-mod.txt", "disk-modified-while-offline", ct);
        await diskFs.DeleteFileAsync("/ws/offline-del.txt", ct);

        // Run 2: Restore pending crash drafts and verify exact state transitions
        {
            var (fs2, storage2, watcher2, contrib2) = CreateTextHarness(diskFs);
            using var _w2 = watcher2;
            using var _s2 = storage2;
            await using var docs2 = new DocumentRegistry(fs2, storage2, watcher2, NullLogger<DocumentRegistry>.Instance, contributions: contrib2);

            var pending = await recoveryStore.LoadPendingDraftsAsync(ct);
            Assert.Equal(4, pending.Length);

            foreach (var item in pending)
            {
                using var ms = new MemoryStream(item.DraftBytes, writable: false);
                var restoredId = await docs2.TryRestoreRecoveredDocumentAsync(
                    item.Entry.ModelId,
                    item.Entry.Resource,
                    ms,
                    item.Entry.BaseFingerprint,
                    ct);
                Assert.NotNull(restoredId);
            }

            // 1) Unchanged on disk -> InSync + IsDirty, direct SaveAsync(Reject) succeeds
            var rUnchanged = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs2.OpenAsync<TextDocument>(ResourceUri.File("/ws/unchanged.txt"), ct)).Value);
            Assert.Equal("draft-unchanged", rUnchanged.Document.GetText());
            var rUnchangedInfo = docs2.Current.Single(i => i.Id == rUnchanged.Id);
            Assert.True(rUnchangedInfo.IsDirty);
            Assert.Equal(DocumentExternalStatus.InSync, rUnchangedInfo.ExternalStatus);
            Assert.IsType<DocumentSaved>((await docs2.SaveAsync(rUnchanged.Id, cancellationToken: ct)).Value);
            Assert.Equal("draft-unchanged", await diskFs.ReadAllTextAsync("/ws/unchanged.txt", ct));

            // 2) Modified offline before startup -> ModifiedExternally + IsDirty, preserves draft
            var rMod = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs2.OpenAsync<TextDocument>(ResourceUri.File("/ws/offline-mod.txt"), ct)).Value);
            Assert.Equal("draft-mod", rMod.Document.GetText());
            var rModInfo = docs2.Current.Single(i => i.Id == rMod.Id);
            Assert.True(rModInfo.IsDirty);
            Assert.Equal(DocumentExternalStatus.ModifiedExternally, rModInfo.ExternalStatus);
            Assert.IsType<DocumentSaveConflict>((await docs2.SaveAsync(rMod.Id, conflictPolicy: SaveConflictPolicy.Reject, cancellationToken: ct)).Value);

            // 3) Deleted offline before startup -> DeletedExternally + IsDirty, preserves draft
            var rDel = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs2.OpenAsync<TextDocument>(ResourceUri.File("/ws/offline-del.txt"), ct)).Value);
            Assert.Equal("draft-del", rDel.Document.GetText());
            var rDelInfo = docs2.Current.Single(i => i.Id == rDel.Id);
            Assert.True(rDelInfo.IsDirty);
            Assert.Equal(DocumentExternalStatus.DeletedExternally, rDelInfo.ExternalStatus);

            // 4) Untitled draft -> InSync + IsDirty
            var rUntitled = Assert.IsType<DocumentOpened<TextDocument>>(
                (await docs2.OpenAsync<TextDocument>(ResourceUri.Untitled("/Untitled-1"), ct)).Value);
            Assert.Equal("draft-untitled", rUntitled.Document.GetText());
            Assert.True(docs2.Current.Single(i => i.Id == rUntitled.Id).IsDirty);

            // Self-erasure on clean shutdown
            await recoveryStore.ClearAllAsync(ct);
            Assert.False(await home.State.FileExistsAsync(UPath.Root / "recovery" / "index.json", TestContext.Current.CancellationToken));
            Assert.False(await home.State.DirectoryExistsAsync(UPath.Root / "recovery", TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void MinimalChangeSet_ArbitraryMultiByteUnicodeEdits_ProducesTargetRopeAndPreservesOuterCrdtAnchors()
    {
        var segmentGen = Gen.OneOf(
            Gen.Const(""),
            Gen.Const("alpha\nbeta\n"),
            Gen.Const("中文段落🚀\n"),
            Gen.Const("€£¥_é_😀👨‍👩‍👧‍👦"),
            Gen.String[0, 24]);

        Gen.Select(segmentGen, segmentGen, segmentGen, segmentGen)
            .Sample((prefix, middleA, middleB, suffix) =>
            {
                var textA = prefix + middleA + suffix;
                var textB = prefix + middleB + suffix;
                var ropeA = Rope.FromChars(textA);
                var ropeB = Rope.FromChars(textB);

                var changeSet = TextEditorSession.ComputeMinimalChangeSet(ropeA, ropeB);
                var buffer = CollaborativeBuffer.Create(new ReplicaId(1), ropeA);

                Anchor? prefixAnchor = ropeA.ByteLength.Value > 0 && prefix.Length > 0
                    ? buffer.CreateAnchor(new ByteOffset(Encoding.UTF8.GetByteCount(prefix) / 2 is var half ? ropeA.SnapToScalarBoundary(new ByteOffset(half), Affinity.Backward).Value : 0), Affinity.Forward)
                    : null;

                var outcome = buffer.Edit(changeSet);
                Assert.Equal(ropeB.ToString(), outcome.Buffer.Text.ToString());

                if (prefixAnchor is { } anchor)
                {
                    var expectedOffset = ropeA.SnapToScalarBoundary(new ByteOffset(Encoding.UTF8.GetByteCount(prefix) / 2), Affinity.Backward);
                    Assert.Equal(expectedOffset, outcome.Buffer.ResolveAnchor(anchor));
                }
            }, iter: 200);
    }

    [Fact]
    public async Task TextEditorSession_UnifiedUndoRedoAndReopenWithEncoding_ClearsDirtyFlagAndSupportsReadOnlyFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var memFs = new MemoryFileSystemAsync();
        var gbk = Encoding.GetEncoding("gb18030");
        await memFs.CreateDirectoryAsync("/docs", ct);
        await using (var s = await memFs.OpenFileAsync("/docs/readonly.txt", FileMode.Create, FileAccess.Write, FileShare.None, ct))
        {
            await s.WriteAsync(gbk.GetBytes("初始内容"), ct);
        }
        await memFs.SetAttributesAsync("/docs/readonly.txt", FileAttributes.ReadOnly, ct);
        await memFs.WriteAllTextAsync("/docs/editable.txt", "hello world", ct);

        var prefs = new TextEncodingPreferenceStore();
        var (fileSystems, storage, watcher, contributions) = CreateTextHarness(memFs, prefs);
        using var _w = watcher;
        using var _s = storage;
        await using var documents = new DocumentRegistry(fileSystems, storage, watcher, NullLogger<DocumentRegistry>.Instance, contributions: contributions);

        using var notifications = new Noqaro.Workbench.Notifications.NotificationService(
            NullLogger<Noqaro.Workbench.Notifications.NotificationService>.Instance);

        // 1. Typing in EditorSession then undoing on TextDocument clears IsDirty back to false and restores caret in 0ms
        var editableOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(ResourceUri.File("/docs/editable.txt"), ct)).Value);
        var editableDoc = editableOpen.Document;

        using var editableCtx = new StubEditorContext(documents, editableOpen.Id);
        await using var editorVm = new TextEditorSession(
            editableDoc,
            editableCtx,
            prefs,
            NoopDialogs.Instance,
            notifications,
            PassThroughLocalization.Instance);

        editorVm.EditorSession.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(new ByteOffset(5), new ByteOffset(5)))));
        editorVm.EditorSession.Execute(new InsertText(Rope.FromChars("!")));

        Assert.Equal("hello! world", editableDoc.GetText());
        Assert.True(documents.Current.Single(i => i.Id == editableOpen.Id).IsDirty);
        Assert.Equal(new ByteOffset(6), editorVm.EditorSession.State.CurrentValue.Selections.Primary.Head);

        editableDoc.Undo();
        Assert.Equal("hello world", editableDoc.GetText());
        Assert.Equal("hello world", editorVm.EditorSession.State.CurrentValue.Text.ToString());
        Assert.False(documents.Current.Single(i => i.Id == editableOpen.Id).IsDirty);
        Assert.Equal(new ByteOffset(5), editorVm.EditorSession.State.CurrentValue.Selections.Primary.Head);

        editableDoc.Redo();
        Assert.Equal("hello! world", editorVm.EditorSession.State.CurrentValue.Text.ToString());
        Assert.True(documents.Current.Single(i => i.Id == editableOpen.Id).IsDirty);
        Assert.Equal(new ByteOffset(6), editorVm.EditorSession.State.CurrentValue.Selections.Primary.Head);

        // 2. Reopen with encoding on a ReadOnly file reloads cleanly without marking the document dirty
        var roOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(ResourceUri.File("/docs/readonly.txt"), ct)).Value);
        var roDoc = roOpen.Document;
        Assert.True(roDoc.IsReadOnly.CurrentValue);

        using var roCtx = new StubEditorContext(documents, roOpen.Id);
        await using var roVm = new TextEditorSession(
            roDoc,
            roCtx,
            prefs,
            NoopDialogs.Instance,
            notifications,
            PassThroughLocalization.Instance);

        var gbOpt = TextEncodingCatalog.CommonOptions.First(o => o.WebName == "gb18030");
        await roVm.ReopenWithEncodingCommand.ExecuteAsync(gbOpt);

        var roInfo = documents.Current.Single(i => i.Id == roOpen.Id);
        Assert.False(roInfo.IsDirty);
        Assert.True(roInfo.IsReadOnly);
        Assert.Equal("初始内容", roVm.EditorSession.State.CurrentValue.Text.ToString());
    }

    private static (
        FileSystemRegistry FileSystems,
        VfsResourceStorage Storage,
        VfsResourceWatcher Watcher,
        ContributionRegistry Contributions) CreateTextHarness(
        MemoryFileSystemAsync memFs,
        TextEncodingPreferenceStore? encodingPreferences = null)
    {
        var fileSystems = new FileSystemRegistry();
        fileSystems.Register(ResourceScheme.File, memFs);
        var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);
        var watcher = new VfsResourceWatcher(fileSystems);

        var owner = new ExtensionId("noqaro.workbench");
        var extBuilder = new ExtensionBuilder(owner);
        if (encodingPreferences is not null)
            extBuilder.Services.AddSingleton(encodingPreferences);
        extBuilder.AddDocument<TextDocument, TextDocumentFormat, TextDocumentContent>("text", new DocumentOptions
        {
            DisplayName = new LocalizationKey("doc-text")
        });
        var adapter = extBuilder.RegisteredDocuments[0].Adapter;

        var services = new ServiceCollection();
        extBuilder.CopyServicesTo(services);
        var sp = services.BuildServiceProvider();

        var contributions = new ContributionRegistry(sp);
        contributions.Mount(
            owner,
            ExtensionContributionSet.Empty(owner) with
            {
                Documents =
                [
                    new DocumentContributionItem(
                        new DocumentModelDescriptor(TextDocument.Id, new ScopedLocalizationKey(owner, "doc-text"), ContributionOrigin.BuiltIn(owner), CanCreateNew: true),
                        typeof(TextDocument),
                        typeof(TextDocumentFormat),
                        typeof(TextDocumentContent),
                        adapter,
                        hostSp => new DocumentSessionFactory(adapter, hostSp, storage, new ScopedLocalizationKey(owner, "doc-text")))
                ]
            });
        return (fileSystems, storage, watcher, contributions);
    }

    private sealed class StubEditorContext : IEditorContext, IDisposable
    {
        private readonly IDocuments _documents;
        private readonly DocumentId _documentId;
        private readonly R3.ReactiveProperty<bool> _isActive = new(true);
        private readonly R3.ReadOnlyReactiveProperty<DocumentInfo> _document;

        public StubEditorContext(IDocuments documents, DocumentId documentId)
        {
            _documents = documents;
            _documentId = documentId;
            _document = documents.OpenDocuments
                .Select(list => list.FirstOrDefault(i => i.Id == documentId)
                    ?? new DocumentInfo(documentId, default, ResourceUri.Untitled("closed"), TextDocument.Id, "closed"))
                .ToReadOnlyReactiveProperty(documents.OpenDocuments.CurrentValue.First(i => i.Id == documentId));
        }

        public EditorId Id { get; } = new("noqaro.workbench/text");
        public R3.ReadOnlyReactiveProperty<bool> IsActive => _isActive;
        public R3.ReadOnlyReactiveProperty<DocumentInfo> Document => _document;
        public CancellationToken Closed => CancellationToken.None;

        public Task<DocumentSaveResult> SaveAsync(SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject, CancellationToken cancellationToken = default) =>
            _documents.SaveAsync(_documentId, conflictPolicy, cancellationToken);

        public Task<DocumentSaveResult> SaveAsAsync(ResourceUri destination, SaveAsMode mode = SaveAsMode.CreateNew, CancellationToken cancellationToken = default) =>
            _documents.SaveAsAsync(_documentId, destination, mode, cancellationToken);

        public Task<DocumentReloadResult> ReloadAsync(CancellationToken cancellationToken = default) =>
            _documents.ReloadAsync(_documentId, cancellationToken);

        public void Activate() { }
        public Task<bool> CloseAsync() => Task.FromResult(true);

        public void Dispose()
        {
            _document.Dispose();
            _isActive.Dispose();
        }
    }

    private sealed class NoopDialogs : IDialogs
    {
        public static NoopDialogs Instance { get; } = new();
        public Task ShowMessageAsync(string message, string? title = null, MessageKind kind = MessageKind.Information, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ConfirmAsync(string message, string title, string? confirmText = null, string? cancelText = null, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<string?> PromptAsync(string title, string? placeholder = null, string? initialValue = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task ShowContentAsync(string title, Avalonia.Controls.Control content, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<QuickPickResult<T>> PickAsync<T>(
            IReadOnlyList<Noqaro.Jewel.Controls.QuickPickItem<T>> items,
            Noqaro.Jewel.Controls.QuickPickOptions<T>? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<QuickPickResult<T>>(PickCanceled.Instance);
    }

    private sealed class PassThroughLocalization : ILocalization
    {
        private readonly R3.ReactiveProperty<System.Globalization.CultureInfo> _culture = new(System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        public static PassThroughLocalization Instance { get; } = new();
        public R3.ReadOnlyReactiveProperty<System.Globalization.CultureInfo> Culture => _culture;
        public string this[LocalizationKey key] => key.Value;
        public string Format(LocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) => key.Value;

        public bool TryFormat(
            LocalizationKey key,
            ReadOnlySpan<(string Name, FluentArg Value)> args,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? result)
        {
            result = key.Value;
            return true;
        }
    }
}
