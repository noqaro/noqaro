using System.Collections.Immutable;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using R3;
using Xunit;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class CommandExecutionTests
{
    private static KeyMap BuildDefaultKeyMap(ContributionRegistry registry)
    {
        var memFs = new MemoryFileSystemAsync();
        using var store = new SettingsFileStore(memFs, ResourceUri.File("/settings.json"), watch: false);
        using var settings = new SettingsService(store, NullLogger<SettingsService>.Instance, [KernelSettings.KeyboardBindings]);
        using var keyBindings = new KeyBindingService(settings, registry);
        return keyBindings.BuildMap(1, ImmutableDictionary<CommandId, KeySequence?>.Empty);
    }
    private sealed class ToggleableCommandHolder
    {
        private bool _enabled;

        public ToggleableCommandHolder()
        {
            Command = new RelayCommand(() => ExecutedCount++, () => _enabled);
        }

        public RelayCommand Command { get; }
        public int ExecutedCount { get; private set; }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                Command.NotifyCanExecuteChanged();
            }
        }
    }

    private sealed class ThrowingCanExecuteCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => throw new InvalidOperationException("boom");
        public void Execute(object? parameter) { }
    }

    private sealed class StubTargetProvider : ICommandTargetProvider
    {
        private readonly Subject<Unit> _changed = new();
        private CommandScope _activeScope = CommandScope.Workbench;
        private object? _activeTarget;

        public CommandScope ActiveScope => _activeScope;
        public Observable<Unit> ActiveTargetChanged => _changed;

        public void SetActive(CommandScope scope, object? target)
        {
            _activeScope = scope;
            _activeTarget = target;
            _changed.OnNext(Unit.Default);
        }

        public bool TryGetActiveTarget(CommandScope scope, out object target)
        {
            if (_activeTarget is not null && _activeScope == scope)
            {
                target = _activeTarget;
                return true;
            }

            target = null!;
            return false;
        }
    }

    private sealed class FakeEditorTarget
    {
        private bool _canRun = true;

        public FakeEditorTarget()
        {
            ActionCommand = new RelayCommand(() => RunCount++, () => _canRun);
        }

        public RelayCommand ActionCommand { get; }
        public int RunCount { get; private set; }

        public bool CanRun
        {
            get => _canRun;
            set
            {
                _canRun = value;
                ActionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    [Fact]
    public async Task CommandService_CanExecute_ControlsExecutionAndShortcutRouting()
    {
        var ct = TestContext.Current.CancellationToken;
        var cmdId = new CommandId("acme.test/toggle");
        var throwingId = new CommandId("acme.test/throwing");
        var holder = new ToggleableCommandHolder { Enabled = false };
        var shortcut = KeySequence.Parse("Ctrl+Alt+T");

        using var registry = new ContributionRegistry();
        registry.Mount(new ExtensionId("acme.test"), new ExtensionContributionSet(
            new ExtensionId("acme.test"),
            [
                new CommandContributionItem(
                    new CommandDescriptor(cmdId, Title: new ScopedLocalizationKey(cmdId.Owner, "toggle"), KeyBindings: ["Ctrl+Alt+T"]),
                    Accessor: new GlobalCommandAccessor(_ => holder.Command),
                    DefaultKeyBinding: shortcut),
                new CommandContributionItem(
                    new CommandDescriptor(throwingId, Title: new ScopedLocalizationKey(throwingId.Owner, "throw")),
                    Accessor: new GlobalCommandAccessor(_ => new ThrowingCanExecuteCommand()))
            ],
            [], [], [], [], [], [], []));

        using var commands = new CommandService(registry, NullLogger<CommandService>.Instance);
        var router = new ShortcutRouter(commands);
        var map = BuildDefaultKeyMap(registry);

        var observedChanges = new List<CommandId>();
        using var sub = commands.CanExecuteChanged.Subscribe(observedChanges.Add);

        // Disabled command: CanExecute == false, ExecuteAsync == CommandUnavailable, shortcut ignored.
        Assert.False(commands.CanExecute(cmdId));
        Assert.IsType<CommandUnavailable>((await commands.ExecuteAsync(cmdId, ct)).Value);
        var (handledWhenDisabled, _) = router.ProcessKeyDown(map, shortcut.First);
        Assert.False(handledWhenDisabled);
        Assert.Equal(0, holder.ExecutedCount);

        // Throwing CanExecute is treated safely as disabled.
        Assert.False(commands.CanExecute(throwingId));
        Assert.IsType<CommandUnavailable>((await commands.ExecuteAsync(throwingId, ct)).Value);

        // Enable command: NotifyCanExecuteChanged propagates through CommandService.CanExecuteChanged and shortcut dispatches.
        holder.Enabled = true;
        Assert.Contains(cmdId, observedChanges);
        Assert.True(commands.CanExecute(cmdId));
        var (handledWhenEnabled, exec) = router.ProcessKeyDown(map, shortcut.First);
        Assert.True(handledWhenEnabled);
        Assert.NotNull(exec);
        Assert.IsType<CommandSucceeded>((await exec).Value);
        Assert.Equal(1, holder.ExecutedCount);
    }

    [Fact]
    public async Task CommandService_SupportsActiveTargetLifecycle_AndCancelsAsyncRelayCommand()
    {
        var ct = TestContext.Current.CancellationToken;
        var editorScope = new EditorCommandScope(new EditorId("acme.test/editor"));
        var targetCmdId = new CommandId("acme.test/editor-action");
        var asyncCmdId = new CommandId("acme.test/async-op");

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asyncCmd = new AsyncRelayCommand(async innerCt =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, innerCt);
        });

        using var registry = new ContributionRegistry();
        registry.Mount(new ExtensionId("acme.test"), new ExtensionContributionSet(
            new ExtensionId("acme.test"),
            [
                new CommandContributionItem(
                    new CommandDescriptor(targetCmdId, Title: new ScopedLocalizationKey(targetCmdId.Owner, "editor-action"), Scope: editorScope),
                    Accessor: new TargetCommandAccessor(static t => ((FakeEditorTarget)t).ActionCommand)),
                new CommandContributionItem(
                    new CommandDescriptor(asyncCmdId, Title: new ScopedLocalizationKey(asyncCmdId.Owner, "async-op")),
                    Accessor: new GlobalCommandAccessor(_ => asyncCmd))
            ],
            [], [], [], [], [], [], []));

        var targets = new StubTargetProvider();
        using var commands = new CommandService(registry, NullLogger<CommandService>.Instance, targets);

        var observed = new List<CommandId>();
        using var sub = commands.CanExecuteChanged.Subscribe(observed.Add);

        // Inactive scope -> command unavailable
        Assert.False(commands.CanExecute(targetCmdId));
        Assert.IsType<CommandUnavailable>((await commands.ExecuteAsync(targetCmdId, ct)).Value);

        // Activate target 1 -> becomes executable & emits CanExecuteChanged
        var target1 = new FakeEditorTarget();
        targets.SetActive(editorScope, target1);
        Assert.Contains(targetCmdId, observed);
        Assert.True(commands.CanExecute(targetCmdId));
        Assert.IsType<CommandSucceeded>((await commands.ExecuteAsync(targetCmdId, ct)).Value);
        Assert.Equal(1, target1.RunCount);

        // Toggling target1.CanRun propagates CanExecuteChanged; after switching away, old target1 no longer fires notifications
        observed.Clear();
        target1.CanRun = false;
        Assert.Contains(targetCmdId, observed);
        Assert.False(commands.CanExecute(targetCmdId));

        targets.SetActive(CommandScope.Workbench, null);
        observed.Clear();
        target1.CanRun = true;
        Assert.Empty(observed);

        // AsyncRelayCommand bridges external CancellationToken to IAsyncRelayCommand.Cancel() -> CommandCanceled
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var execTask = commands.ExecuteAsync(asyncCmdId, cts.Token);
        await started.Task.WaitAsync(ct);
        cts.Cancel();
        var canceledResult = await execTask;
        Assert.IsType<CommandCanceled>(canceledResult.Value);
    }

    [Fact]
    public async Task ScopedKeyMapAndRouter_IsolateSiblingViews_AllowChildOverrideOfWorkbench_AndMergeCrossLevelTwoChords()
    {
        var ct = TestContext.Current.CancellationToken;
        var editorAScope = new EditorCommandScope(new EditorId("acme.alpha/editor"));
        var editorBScope = new EditorCommandScope(new EditorId("acme.beta/editor"));

        var wbFindId = new CommandId("noqaro.workbench/find");
        var wbChordId = new CommandId("noqaro.workbench/chord-global");
        var edAFindId = new CommandId("acme.alpha/find");
        var edADupId = new CommandId("acme.alpha/dup");
        var edAChordId = new CommandId("acme.alpha/chord-comment");
        var edBDupId = new CommandId("acme.beta/dup");

        var log = new List<string>();
        var edAFindHolder = new ToggleableCommandHolder { Enabled = true };
        var edAFindCmd = new RelayCommand(() => log.Add("edA:find"), () => edAFindHolder.Enabled);

        using var registry = new ContributionRegistry();
        registry.MountAll([
            new ExtensionContributionSet(
                HostContract.WorkbenchOwner,
                [
                    new CommandContributionItem(
                        new CommandDescriptor(wbFindId, new ScopedLocalizationKey(wbFindId.Owner, "global-find")),
                        Accessor: new GlobalCommandAccessor(_ => new RelayCommand(() => log.Add("wb:find"))),
                        DefaultKeyBinding: KeySequence.Parse("Ctrl+F")),
                    new CommandContributionItem(
                        new CommandDescriptor(wbChordId, new ScopedLocalizationKey(wbChordId.Owner, "global-chord")),
                        Accessor: new GlobalCommandAccessor(_ => new RelayCommand(() => log.Add("wb:k-z"))),
                        DefaultKeyBinding: KeySequence.Parse("Ctrl+K, Ctrl+Z"))
                ],
                [], [], [], [], [], [], []),
            new ExtensionContributionSet(
                new ExtensionId("acme.alpha"),
                [
                    new CommandContributionItem(
                        new CommandDescriptor(edAFindId, new ScopedLocalizationKey(edAFindId.Owner, "editor-a-find"), Scope: editorAScope),
                        Accessor: new TargetCommandAccessor(_ => edAFindCmd),
                        DefaultKeyBinding: KeySequence.Parse("Ctrl+F")),
                    new CommandContributionItem(
                        new CommandDescriptor(edADupId, new ScopedLocalizationKey(edADupId.Owner, "editor-a-dup"), Scope: editorAScope),
                        Accessor: new TargetCommandAccessor(_ => new RelayCommand(() => log.Add("edA:dup"))),
                        DefaultKeyBinding: KeySequence.Parse("Ctrl+D")),
                    new CommandContributionItem(
                        new CommandDescriptor(edAChordId, new ScopedLocalizationKey(edAChordId.Owner, "editor-a-chord"), Scope: editorAScope),
                        Accessor: new TargetCommandAccessor(_ => new RelayCommand(() => log.Add("edA:k-c"))),
                        DefaultKeyBinding: KeySequence.Parse("Ctrl+K, Ctrl+C"))
                ],
                [], [], [], [], [], [], []),
            new ExtensionContributionSet(
                new ExtensionId("acme.beta"),
                [
                    new CommandContributionItem(
                        new CommandDescriptor(edBDupId, new ScopedLocalizationKey(edBDupId.Owner, "editor-b-dup"), Scope: editorBScope),
                        Accessor: new TargetCommandAccessor(_ => new RelayCommand(() => log.Add("edB:dup"))),
                        DefaultKeyBinding: KeySequence.Parse("Ctrl+D"))
                ],
                [], [], [], [], [], [], [])
        ]);

        var targets = new StubTargetProvider();
        using var commands = new CommandService(registry, NullLogger<CommandService>.Instance, targets);
        var router = new ShortcutRouter(commands);
        var map = BuildDefaultKeyMap(registry);

        // Both sibling editors claim Ctrl+D without conflict.
        Assert.Equal(edADupId, map.GetScope(editorAScope).BySequence[KeySequence.Parse("Ctrl+D")]);
        Assert.Equal(edBDupId, map.GetScope(editorBScope).BySequence[KeySequence.Parse("Ctrl+D")]);

        // Focus Editor A -> Ctrl+D runs Editor A, Ctrl+F overrides Workbench Find.
        targets.SetActive(editorAScope, new object());
        var (_, t1) = router.ProcessKeyDown(map, KeySequence.Parse("Ctrl+D").First, editorAScope);
        await t1!.WaitAsync(ct);
        var (_, t2) = router.ProcessKeyDown(map, KeySequence.Parse("Ctrl+F").First, editorAScope);
        await t2!.WaitAsync(ct);
        Assert.Equal(["edA:dup", "edA:find"], log);

        // When Editor A stays active in center tab, but keyboard focus is inside a Tool Window (focusedScope: Workbench),
        // Ctrl+D is NOT intercepted by Editor A, and Ctrl+F routes to Workbench!
        log.Clear();
        var (toolHandledDup, _) = router.ProcessKeyDown(map, KeySequence.Parse("Ctrl+D").First, CommandScope.Workbench);
        Assert.False(toolHandledDup);
        var (_, t3) = router.ProcessKeyDown(map, KeySequence.Parse("Ctrl+F").First, CommandScope.Workbench);
        await t3!.WaitAsync(ct);
        Assert.Equal(["wb:find"], log);

        // Cross-level 2-chord prefixes merge cleanly: inside Editor A, both Ctrl+K,Ctrl+C (Editor A) and Ctrl+K,Ctrl+Z (Workbench) work!
        log.Clear();
        var (p1, e1) = router.ProcessKeyDown(map, new KeyChord(InputModifiers.Control, InputKey.K), editorAScope);
        Assert.True(p1);
        Assert.Null(e1);
        Assert.True(router.HasPendingChord);
        var (p2, e2) = router.ProcessKeyDown(map, new KeyChord(InputModifiers.Control, InputKey.Z), editorAScope);
        Assert.True(p2);
        await e2!.WaitAsync(ct);

        var (p3, _) = router.ProcessKeyDown(map, new KeyChord(InputModifiers.Control, InputKey.K), editorAScope);
        Assert.True(p3);
        var (p4, e4) = router.ProcessKeyDown(map, new KeyChord(InputModifiers.Control, InputKey.C), editorAScope);
        Assert.True(p4);
        await e4!.WaitAsync(ct);
        Assert.Equal(["wb:k-z", "edA:k-c"], log);

        // Switch active tab to Editor B -> Ctrl+D routes to Editor B.
        log.Clear();
        targets.SetActive(editorBScope, new object());
        var (_, t4) = router.ProcessKeyDown(map, KeySequence.Parse("Ctrl+D").First, editorBScope);
        await t4!.WaitAsync(ct);
        Assert.Equal(["edB:dup"], log);
    }

    [Fact]
    public void DefaultKeyBindings_FirstComeFirstServed_BuiltInAndEarlierExtensionWin()
    {
        var sharedSeq = KeySequence.Parse("Ctrl+S");
        var builtInCmd = new CommandId("noqaro.workbench/save");
        var extACmd = new CommandId("acme.alpha/save");
        var extBCmd = new CommandId("acme.beta/save");
        var uniqueSeq = KeySequence.Parse("Ctrl+Alt+B");
        var extBUniqueCmd = new CommandId("acme.beta/unique");

        using var registry = new ContributionRegistry();
        registry.MountAll([
            new ExtensionContributionSet(
                new ExtensionId("acme.beta"),
                [
                    new CommandContributionItem(new CommandDescriptor(extBCmd, new ScopedLocalizationKey(extBCmd.Owner, "beta-save")), DefaultKeyBinding: sharedSeq),
                    new CommandContributionItem(new CommandDescriptor(extBUniqueCmd, new ScopedLocalizationKey(extBUniqueCmd.Owner, "beta-unique")), DefaultKeyBinding: uniqueSeq)
                ],
                [], [], [], [], [], [], []),
            new ExtensionContributionSet(
                new ExtensionId("acme.alpha"),
                [new CommandContributionItem(new CommandDescriptor(extACmd, new ScopedLocalizationKey(extACmd.Owner, "alpha-save")), DefaultKeyBinding: sharedSeq)],
                [], [], [], [], [], [], []),
            new ExtensionContributionSet(
                HostContract.WorkbenchOwner,
                [new CommandContributionItem(new CommandDescriptor(builtInCmd, new ScopedLocalizationKey(builtInCmd.Owner, "save")), DefaultKeyBinding: sharedSeq)],
                [], [], [], [], [], [], [])
        ]);

        var map = BuildDefaultKeyMap(registry);

        Assert.Equal(builtInCmd, map.BySequence[sharedSeq]);
        Assert.False(map.ByCommand.ContainsKey(extACmd));
        Assert.False(map.ByCommand.ContainsKey(extBCmd));
        Assert.Equal(extBUniqueCmd, map.BySequence[uniqueSeq]);
    }
}
