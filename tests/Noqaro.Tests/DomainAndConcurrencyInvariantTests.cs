using System.Collections.Immutable;
using System.Text.Json;
using CsCheck;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Chrome;
using R3;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class DomainAndConcurrencyInvariantTests
{
    private closed record DocStep
    {
        public sealed record Reserve(int Slot, bool Concurrent) : DocStep;
        public sealed record Commit(int Slot) : DocStep;
        public sealed record Release(int Slot) : DocStep;
        public sealed record Edit(int Delta) : DocStep;
        public sealed record Undo : DocStep;
        public sealed record Redo : DocStep;
        public sealed record Save : DocStep;
        public sealed record ToggleMountReadOnly(bool ReadOnly) : DocStep;
        public sealed record CloseIfUnviewed : DocStep;
    }

    [Fact]
    public void DocumentSession_ArbitraryCommandSequence_MaintainsLifecycleHistoryAndDirtyInvariants()
    {
        var stepGen = Gen.OneOf<DocStep>(
            Gen.Int[0, 2].Select(Gen.Bool, static (s, c) => (DocStep)new DocStep.Reserve(s, c)),
            Gen.Int[0, 2].Select(static DocStep (s) => new DocStep.Commit(s)),
            Gen.Int[0, 2].Select(static DocStep (s) => new DocStep.Release(s)),
            Gen.Int[1, 9].Select(static n => (DocStep)new DocStep.Edit(n)),
            Gen.Const<DocStep>(new DocStep.Undo()),
            Gen.Const<DocStep>(new DocStep.Redo()),
            Gen.Const<DocStep>(new DocStep.Save()),
            Gen.Bool.Select(static ro => (DocStep)new DocStep.ToggleMountReadOnly(ro)),
            Gen.Const<DocStep>(new DocStep.CloseIfUnviewed()));

        EditorId[] editors =
        [
            EditorId.Parse("demo.ext/ed-a"),
            EditorId.Parse("demo.ext/ed-b"),
            EditorId.Parse("demo.ext/ed-c")
        ];

        var builder = new ExtensionBuilder(new ExtensionId("demo.ext"));
        builder.AddDocument<CounterDocument, CounterFormat, int>("counter", new DocumentOptions
        {
            DisplayName = new LocalizationKey("doc-counter")
        });
        var adapter = builder.RegisteredDocuments[0].Adapter;
        var sp = builder.Services.BuildServiceProvider();

        stepGen.Array[1, 40].Sample(steps =>
        {
            var memFs = new MemoryFileSystemAsync();
            memFs.WriteAllBytesAsync("/doc.bin", [0]).GetAwaiter().GetResult();
            var fsRegistry = new FileSystemRegistry();
            fsRegistry.Register(ResourceScheme.File, memFs);
            using var storage = new VfsResourceStorage(fsRegistry, NullLogger<VfsResourceStorage>.Instance);
            var uri = ResourceUri.File("/doc.bin");

            var demoOwner = new ExtensionId("demo.ext");
            var actor = DocumentSession.CreateInitial(
                adapter,
                sp,
                storage,
                new NoopSessionHost(),
                ImmediateUiDispatcher.Instance,
                new DocumentModelId("demo.ext/counter"),
                new ScopedLocalizationKey(demoOwner, "counter"),
                uri,
                ContentFingerprint.Empty,
                isFileReadOnly: false,
                isMountReadOnly: false,
                initialContent: 0,
                accessPolicy: null);

            var activeLeases = new Dictionary<int, (Guid LeaseId, bool Concurrent)>();
            var savedVersion = actor.Document.Version.CurrentValue;

            try
            {
                foreach (var step in steps)
                {
                    var wasClosed = actor.IsClosed;

                    switch (step)
                    {
                        case DocStep.Reserve(var s, var conc):
                            if (!activeLeases.ContainsKey(s))
                            {
                                var res = actor.ReserveViewAsync(editors[s], new ScopedLocalizationKey(demoOwner, $"ed-{s}"), conc).GetAwaiter().GetResult();
                                if (res.Value is ViewReservationGranted(var leaseId))
                                    activeLeases[s] = (leaseId, conc);
                            }
                            break;

                        case DocStep.Commit(var s):
                            if (!actor.IsClosed && activeLeases.TryGetValue(s, out var toCommit))
                                _ = actor.CommitViewAsync(toCommit.LeaseId, null).GetAwaiter().GetResult();
                            break;

                        case DocStep.Release(var s):
                            if (activeLeases.Remove(s, out var toRelease))
                                actor.ReleaseViewAsync(toRelease.LeaseId).GetAwaiter().GetResult();
                            break;

                        case DocStep.Edit(var delta):
                            if (!actor.IsClosed && !actor.Info.IsReadOnly)
                                ((CounterDocument)actor.Document).Add(delta);
                            break;

                        case DocStep.Undo:
                            if (!actor.IsClosed && !actor.Info.IsReadOnly)
                                ((CounterDocument)actor.Document).Undo();
                            break;

                        case DocStep.Redo:
                            if (!actor.IsClosed && !actor.Info.IsReadOnly)
                                ((CounterDocument)actor.Document).Redo();
                            break;

                        case DocStep.Save:
                            var saved = actor.SaveAsync(SaveConflictPolicy.Overwrite, CancellationToken.None).GetAwaiter().GetResult();
                            if (saved.Value is DocumentSaved(var info))
                                savedVersion = info.Version;
                            break;

                        case DocStep.ToggleMountReadOnly(var ro):
                            actor.UpdateMountPolicyAsync(ro, CancellationToken.None).GetAwaiter().GetResult();
                            break;

                        case DocStep.CloseIfUnviewed:
                            _ = actor.CloseWithoutViewsAsync().GetAwaiter().GetResult();
                            break;
                    }

                    if (wasClosed)
                        Assert.True(actor.IsClosed);

                    if (actor.IsClosed)
                    {
                        Assert.Empty(actor.GetOpenEditorIds());
                    }
                    else
                    {
                        var info = actor.Info;
                        var doc = (CounterDocument)actor.Document;
                        Assert.True(info.Version.IsValid);
                        Assert.Equal(doc.Version.CurrentValue != savedVersion, info.IsDirty);

                        if (activeLeases.Values.Any(static l => !l.Concurrent))
                            Assert.Single(activeLeases);
                    }
                }
            }
            finally
            {
                actor.DisposeSessionAsync().GetAwaiter().GetResult();
                fsRegistry.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }, iter: 150);
    }

    [Fact]
    public void WorkbenchStore_ArbitraryOperationSequence_MaintainsPaneAndOverlayInvariants()
    {
        ToolWindowId[] tools = [ToolWindowId.Parse("demo.ext/explorer"), ToolWindowId.Parse("demo.ext/logs")];
        ContextualToolWindowId[] ctxTools = [ContextualToolWindowId.Parse("demo.ext/ctx-a"), ContextualToolWindowId.Parse("demo.ext/ctx-b")];
        ToolWindowLocation[] locations = [ToolWindowLocation.Left, ToolWindowLocation.Right, ToolWindowLocation.Bottom];

        var opGen = Gen.OneOf<Action<WorkbenchStore>>(
            Gen.Select(Gen.Int[0, 2], Gen.Int[0, 1], (loc, t) => (Action<WorkbenchStore>)(s => s.ShowToolWindow(locations[loc], tools[t]))),
            Gen.Select(Gen.Int[0, 2], Gen.Int[0, 1], (loc, t) => (Action<WorkbenchStore>)(s => s.HideToolWindow(locations[loc], tools[t]))),
            Gen.Select(Gen.Int[0, 2], Gen.Int[0, 1], (loc, t) => (Action<WorkbenchStore>)(s => s.RemoveToolWindow(locations[loc], tools[t]))),
            Gen.Select(Gen.Int[0, 1], t => (Action<WorkbenchStore>)(s => s.ShowContextualToolWindow(ctxTools[t], [ctxTools[t]]))),
            Gen.Select(Gen.Int[0, 1], t => (Action<WorkbenchStore>)(s => s.HideContextualToolWindow(ctxTools[t]))),
            Gen.Select(Gen.Int[0, 1], t => (Action<WorkbenchStore>)(s => s.RemoveContextualToolWindow(ctxTools[t]))),
            Gen.Select(Gen.Int[0, 2], loc => (Action<WorkbenchStore>)(s => s.ClosePane(locations[loc]))),
            Gen.OneOf(
                Gen.Const(CommandPaletteScope.All),
                Gen.Const(CommandPaletteScope.Commands),
                Gen.Const(CommandPaletteScope.Files),
                Gen.Const(CommandPaletteScope.Tools)).Select(static scope => (Action<WorkbenchStore>)(s => s.OpenCommandPalette(scope))),
            Gen.Const<Action<WorkbenchStore>>(static s => s.OpenEditorSwitcher()),
            Gen.Const<Action<WorkbenchStore>>(static s => s.CloseOverlay()));

        opGen.Array[1, 50].Sample(ops =>
        {
            using var store = new WorkbenchStore();

            foreach (var op in ops)
            {
                op(store);
                var state = store.Current;

                if (state.LeftPane.IsVisible)
                    Assert.NotNull(state.LeftPane.ActiveTool);
                if (state.BottomPane.IsVisible)
                    Assert.NotNull(state.BottomPane.ActiveTool);
                if (state.RightPane.IsVisible)
                {
                    Assert.NotNull(state.RightPane.ActiveTool);
                    Assert.True(state.RightPane.ActiveRegularTool is not null ^ state.RightPane.ActiveContextualTool is not null);
                }
            }
        }, iter: 250);
    }

    [Fact]
    public void CommandPaletteReducer_PropertyInvariants_HoldUnderArbitrarySequences()
    {
        var scopeGen = Gen.OneOf(
            Gen.Const(CommandPaletteScope.All),
            Gen.Const(CommandPaletteScope.Commands),
            Gen.Const(CommandPaletteScope.Files),
            Gen.Const(CommandPaletteScope.Tools));

        var inputGen = Gen.OneOf(
            Gen.Const(""),
            Gen.Const("> save"),
            Gen.Const("@ MainWindow"),
            Gen.Const(": explorer"),
            Gen.Const("settings"),
            Gen.Const("  palette  "));

        var keyGen = Gen.OneOf(Gen.Const("cmd:a"), Gen.Const("file:b"), Gen.Const("tool:c"));

        var intentGen = Gen.OneOf(
            scopeGen.Select(static s => (CommandPaletteIntent)new CommandPaletteIntent.Open(s)),
            Gen.Const<CommandPaletteIntent>(new CommandPaletteIntent.Close()),
            inputGen.Select(static text => (CommandPaletteIntent)new CommandPaletteIntent.UpdateInput(text)),
            Gen.Const<CommandPaletteIntent>(new CommandPaletteIntent.ClearPrefixLock()),
            scopeGen.Select(static s => (CommandPaletteIntent)new CommandPaletteIntent.SelectScope(s)),
            Gen.OneOf(Gen.Const(-1), Gen.Const(1)).Select(static d => (CommandPaletteIntent)new CommandPaletteIntent.CycleScope(d)),
            Gen.Bool.Select(static b => (CommandPaletteIntent)new CommandPaletteIntent.SetShowDisabled(b)),
            Gen.Const<CommandPaletteIntent>(new CommandPaletteIntent.ResetFilters()),
            inputGen.Select(static h => (CommandPaletteIntent)new CommandPaletteIntent.ApplyHistory(h)),
            Gen.Const<CommandPaletteIntent>(new CommandPaletteIntent.ClearHistory()),
            Gen.Const<CommandPaletteIntent>(new CommandPaletteIntent.CommitExecution()),
            keyGen.Select(static k => (CommandPaletteIntent)new CommandPaletteIntent.TogglePin(k)));

        intentGen.Array[1, 40].Sample(intents =>
        {
            var state = CommandPaletteState.Initial;
            foreach (var intent in intents)
            {
                state = CommandPaletteReducer.Reduce(state, intent).State;

                Assert.Equal(state.PrefixLock ?? state.Scope, state.EffectiveScope);
                Assert.True(state.RecentQueries.Length <= CommandPaletteState.MaxHistoryCount);
                Assert.Equal(state.RecentQueries.Length, state.RecentQueries.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.True(state.PinnedKeys.Length <= CommandPaletteState.MaxPinnedCount);
                Assert.Equal(state.PinnedKeys.Length, state.PinnedKeys.Distinct(StringComparer.Ordinal).Count());
            }

            // 4-step CycleScope returns to starting effective scope
            var startScope = state.EffectiveScope;
            var cycled = state;
            for (var i = 0; i < 4; i++)
                cycled = CommandPaletteReducer.Reduce(cycled, new CommandPaletteIntent.CycleScope(1)).State;
            Assert.Equal(startScope, cycled.EffectiveScope);
            Assert.Null(cycled.PrefixLock);
        }, iter: 150);
    }

    [Fact]
    public void Identifiers_SpanUtf8_RoundTripLosslessly()
    {
        var segGen = Gen.OneOf(Gen.Const("alpha"), Gen.Const("beta2"), Gen.Const("core"), Gen.Const("ui9"));
        var extGen = Gen.Select(segGen, segGen, static (a, b) => $"{a}.{b}");
        var localGen = Gen.OneOf(Gen.Const("open"), Gen.Const("save-all"), Gen.Const("panel.left"));

        Gen.Select(extGen, localGen, static (owner, local) => (owner, local)).Sample(pair =>
        {
            var extId = ExtensionId.Parse(pair.owner.AsSpan(), null);
            var idText = $"{pair.owner}/{pair.local}";
            var cmdId = CommandId.Parse(idText.AsSpan(), null);
            var docId = DocumentId.New();

            AssertSpanAndUtf8RoundTrip(extId);
            AssertSpanAndUtf8RoundTrip(cmdId);
            AssertSpanAndUtf8RoundTrip(docId);
        }, iter: 100);

        Assert.False(ExtensionId.TryParse("Bad_Upper"u8, null, out _));
        Assert.False(CommandId.TryParse("missing-slash"u8, null, out _));
    }

    private static void AssertSpanAndUtf8RoundTrip<T>(T value)
        where T : struct, IIdentifier<T>
    {
        Span<char> charBuf = stackalloc char[128];
        Assert.True(value.TryFormat(charBuf, out int charsWritten, default, null));
        var parsedFromChars = T.Parse(charBuf[..charsWritten], null);
        Assert.Equal(value, parsedFromChars);
        Assert.Equal(value.GetHashCode(), parsedFromChars.GetHashCode());

        Span<byte> utf8Buf = stackalloc byte[128];
        Assert.True(value.TryFormat(utf8Buf, out int bytesWritten, default, null));
        var parsedFromUtf8 = T.Parse(utf8Buf[..bytesWritten], null);
        Assert.Equal(value, parsedFromUtf8);

        var json = JsonSerializer.SerializeToUtf8Bytes(value);
        var fromJson = JsonSerializer.Deserialize<T>(json);
        Assert.Equal(value, fromJson);
    }

    [Fact]
    public async Task DocumentSession_ConcurrentUndoRedoAndSave_SerializeLinearlyOnSerializedDispatcher()
    {
        var ct = TestContext.Current.CancellationToken;
        var testScheme = new ResourceScheme("test");
        var uri = new ResourceUri(testScheme, "/concurrent.bin");
        var memFs = new MemoryFileSystemAsync();
        await memFs.WriteAllBytesAsync("/concurrent.bin", [0], ct);

        await using var fsRegistry = new FileSystemRegistry();
        fsRegistry.Register(testScheme, memFs);
        using var storage = new VfsResourceStorage(fsRegistry, NullLogger<VfsResourceStorage>.Instance);

        var builder = new ExtensionBuilder(new ExtensionId("demo.ext"));
        builder.AddDocument<CounterDocument, CounterFormat, int>("counter", new DocumentOptions
        {
            DisplayName = new LocalizationKey("doc-counter")
        });
        var adapter = builder.RegisteredDocuments[0].Adapter;
        var sp = builder.Services.BuildServiceProvider();
        await using var serializedUi = new QueuedTestUiDispatcher();

        var actor = await serializedUi.InvokeAsync(() => DocumentSession.CreateInitial(
            adapter,
            sp,
            storage,
            new NoopSessionHost(),
            serializedUi,
            new DocumentModelId("demo.ext/counter"),
            new ScopedLocalizationKey(new ExtensionId("demo.ext"), "counter"),
            uri,
            ContentFingerprint.Empty,
            isFileReadOnly: false,
            isMountReadOnly: false,
            initialContent: 0,
            accessPolicy: null));

        try
        {
            var tasks = Enumerable.Range(0, 48).Select(i => Task.Run(async () =>
            {
                switch (i % 6)
                {
                    case 4:
                        await serializedUi.InvokeAsync(() => ((CounterDocument)actor.Document).Undo());
                        break;
                    case 5:
                        await serializedUi.InvokeAsync(() => ((CounterDocument)actor.Document).Redo());
                        break;
                    default:
                        await serializedUi.InvokeAsync(() => ((CounterDocument)actor.Document).Add(1));
                        break;
                }
            }, ct));

            await Task.WhenAll(tasks);

            var saveRes = await actor.SaveAsync(SaveConflictPolicy.Overwrite, ct);
            var savedInfo = Assert.IsType<DocumentSaved>(saveRes.Value).Info;
            Assert.False(savedInfo.IsDirty);
            Assert.Equal(((CounterDocument)actor.Document).CurrentValue, (await memFs.ReadAllBytesAsync("/concurrent.bin", ct))[0]);
        }
        finally
        {
            await actor.DisposeSessionAsync();
        }
    }

    private sealed class QueuedTestUiDispatcher : IUiDispatcher, IAsyncDisposable
    {
        private readonly Noqaro.Workbench.Runtime.SerialQueue _queue = new();
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        public void Post(Action action) => _ = _queue.EnqueueAsync(_ => { action(); return Task.CompletedTask; });
        public Task InvokeAsync(Action action) => _queue.EnqueueAsync(_ => { action(); return Task.CompletedTask; });
        public Task<T> InvokeAsync<T>(Func<T> func) => _queue.EnqueueAsync(_ => Task.FromResult(func()));
        public Task InvokeAsync(Func<Task> func) => _queue.EnqueueAsync(_ => func());
        public Task<T> InvokeAsync<T>(Func<Task<T>> func) => _queue.EnqueueAsync(_ => func());
        public ValueTask DisposeAsync()
        {
            _queue.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CounterFormat : IDocumentFormat<int>
    {
        public Task<DocumentReadResult<int>> ReadAsync(ResourceUri resource, Stream input, CancellationToken cancellationToken = default)
        {
            int b = input.ReadByte();
            return Task.FromResult<DocumentReadResult<int>>(new DocumentRead<int>(b < 0 ? 0 : b));
        }

        public Task WriteAsync(int content, ResourceUri destination, Stream output, CancellationToken cancellationToken = default)
        {
            output.WriteByte((byte)Math.Clamp(content, 0, 255));
            return Task.CompletedTask;
        }
    }

    private sealed class CounterDocument : IDocument<int>
    {
        private readonly ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());
        private readonly ReactiveProperty<bool> _canUndo = new(false);
        private readonly ReactiveProperty<bool> _canRedo = new(false);
        private readonly Stack<(int Value, ContentVersion Version)> _undo = [];
        private readonly Stack<(int Value, ContentVersion Version)> _redo = [];

        public CounterDocument(IDocumentContext<int> context) => CurrentValue = context.InitialContent;

        public int CurrentValue { get; private set; }
        public ReadOnlyReactiveProperty<ContentVersion> Version => _version;
        public ReadOnlyReactiveProperty<bool> CanUndo => _canUndo;
        public ReadOnlyReactiveProperty<bool> CanRedo => _canRedo;

        public void Add(int delta)
        {
            _undo.Push((CurrentValue, _version.Value));
            _redo.Clear();
            CurrentValue += delta;
            _version.Value = ContentVersion.Next();
            SyncFlags();
        }

        public void Undo()
        {
            if (!_undo.TryPop(out var prev))
                return;

            _redo.Push((CurrentValue, _version.Value));
            CurrentValue = prev.Value;
            _version.Value = prev.Version;
            SyncFlags();
        }

        public void Redo()
        {
            if (!_redo.TryPop(out var next))
                return;

            _undo.Push((CurrentValue, _version.Value));
            CurrentValue = next.Value;
            _version.Value = next.Version;
            SyncFlags();
        }

        public int ExportContent() => CurrentValue;

        public ValueTask DisposeAsync()
        {
            _canUndo.Dispose();
            _canRedo.Dispose();
            _version.Dispose();
            return ValueTask.CompletedTask;
        }

        private void SyncFlags()
        {
            _canUndo.Value = _undo.Count > 0;
            _canRedo.Value = _redo.Count > 0;
        }
    }

    private sealed class NoopSessionHost : IDocumentSessionHost
    {
        public bool TryReserveSaveDestination(DocumentSession actor, ResourceUri destination, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IDisposable? reservation, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? conflictReason)
        {
            reservation = Disposable.Empty;
            conflictReason = null;
            return true;
        }

        public void OnDestinationSaved(ResourceUri destination) { }
        public void OnSessionInfoChanged(DocumentSession actor) { }
        public void OnSessionClosed(DocumentSession actor) { }
        public void OnCleanSessionDeletedExternally(DocumentId documentId) { }
    }

    private sealed record SampleContributionItem(string Key, int Order);

    [Fact]
    public void ContributionIndex_Build_OrdersItemsAndRejectsDuplicates()
    {
        var index = Noqaro.Workbench.Extensibility.ContributionIndex<string, SampleContributionItem>.Build(
            [new SampleContributionItem("b", 2), new SampleContributionItem("a", 1)],
            static x => x.Key,
            static (existing, _) => $"Duplicate {existing.Key}",
            static items => [.. items.OrderBy(x => x.Order)]);

        Assert.Equal(["a", "b"], index.Items.Select(x => x.Key));
        Assert.True(index.TryGet("a", out var item));
        Assert.Equal(1, item.Order);
        Assert.False(index.TryGet("missing", out _));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            Noqaro.Workbench.Extensibility.ContributionIndex<string, SampleContributionItem>.Build(
                [new SampleContributionItem("dup", 1), new SampleContributionItem("dup", 2)],
                static x => x.Key,
                static (existing, _) => $"Duplicate '{existing.Key}'."));
        Assert.Equal("Duplicate 'dup'.", ex.Message);
    }
}
