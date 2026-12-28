using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Chrome;
using R3;

namespace Noqaro.Workbench.Features.CommandPalette;

internal sealed class CommandPaletteProvider : IPaletteProvider
{
    private readonly CommandService _commands;
    private readonly KeyBindingService _keyBindings;
    private readonly ContributionRegistry _contributions;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly Subject<Unit> _entriesChanged = new();
    private readonly IDisposable _bindingsSubscription;
    private readonly IDisposable _contributionSubscription;
    private readonly IDisposable _localeSubscription;
    private readonly IDisposable _canExecuteSubscription;
    private readonly IDisposable? _targetSubscription;

    public CommandPaletteProvider(
        CommandService commands,
        KeyBindingService keyBindings,
        ContributionRegistry contributions,
        ILocalization localization,
        IUiDispatcher ui,
        ICommandTargetProvider? targetProvider = null)
    {
        _commands = commands;
        _keyBindings = keyBindings;
        _contributions = contributions;
        _localization = localization;
        _ui = ui;

        _bindingsSubscription = _keyBindings.Subscribe(
            _ => _ui.Post(() => _entriesChanged.OnNext(Unit.Default)),
            emitCurrent: false);
        _contributionSubscription = contributions.Subscribe(
            _ => _ui.Post(() => _entriesChanged.OnNext(Unit.Default)),
            emitCurrent: false);
        _localeSubscription = _localization.Culture.Skip(1).Subscribe(
            _ => _ui.Post(() => _entriesChanged.OnNext(Unit.Default)));
        _canExecuteSubscription = _commands.CanExecuteChanged.Subscribe(
            _ => _ui.Post(() => _entriesChanged.OnNext(Unit.Default)));
        _targetSubscription = targetProvider?.ActiveTargetChanged.Subscribe(
            _ => _ui.Post(() => _entriesChanged.OnNext(Unit.Default)));
    }

    public CommandPaletteScope Scope => CommandPaletteScope.Commands;
    public string ScopeLabel => _localization[L10n.PaletteScopeCommands];
    public string PlaceholderText => _localization[L10n.PalettePlaceholderCommands];

    public Observable<Unit> EntriesChanged => _entriesChanged;

    public string GetEmptyText() => _localization[L10n.CommonNoMatchingResults];

    public IEnumerable<PaletteEntry> GetEntries()
    {
        var snapshot = _contributions.Current;
        var defaultKindLabel = _localization[L10n.PaletteKindCommand];

        foreach (var command in _commands.All)
        {
            if (!_commands.IsInActiveScopePath(command.Scope))
                continue;

            var isViewScoped = command.Scope != CommandScope.Workbench;
            var scopeBadgeLabel = ResolveScopeBadgeLabel(snapshot, command.Scope, defaultKindLabel);
            var isEnabled = _commands.CanExecute(command.Id);

            yield return new PaletteEntry(
                Key: $"cmd:{command.Id.Value}",
                Scope: CommandPaletteScope.Commands,
                KindLabel: scopeBadgeLabel,
                Title: _localization[command.Title],
                Subtitle: command.Description is null ? null : _localization[command.Description],
                ShortcutGesture: _keyBindings.GetGestureText(command.Id),
                Icon: command.Icon.Or(IntellijIcons.General.RunAnything),
                ExecuteAsync: () => _commands.ExecuteAsync(command.Id),
                IsEnabled: isEnabled,
                IsActiveViewScoped: isViewScoped);
        }
    }

    private string ResolveScopeBadgeLabel(ContributionSnapshot snapshot, CommandScope scope, string fallback) =>
        scope.Value switch
        {
            EditorCommandScope(var editorId) when snapshot.TryGetEditor(editorId, out var editor) =>
                _localization[editor.Descriptor.EditorName],
            ViewTabCommandScope(var viewTabId) when snapshot.TryGetViewTab(viewTabId, out var viewTab) =>
                _localization[viewTab.Entry.Title],
            ToolWindowCommandScope(var twId) when snapshot.TryGetToolWindow(twId, out var tw) =>
                _localization[tw.Entry.Title],
            ContextualToolWindowCommandScope(var ctxId) when snapshot.TryGetContextualToolWindow(ctxId, out var ctx) =>
                _localization[ctx.Entry.Title],
            _ => fallback
        };

    public void Dispose()
    {
        _targetSubscription?.Dispose();
        _canExecuteSubscription.Dispose();
        _bindingsSubscription.Dispose();
        _contributionSubscription.Dispose();
        _localeSubscription.Dispose();
        _entriesChanged.OnCompleted();
        _entriesChanged.Dispose();
    }
}
