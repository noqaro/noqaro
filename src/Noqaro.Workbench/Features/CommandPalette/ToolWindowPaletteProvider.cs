using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Chrome;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.ToolWindows;
using R3;

namespace Noqaro.Workbench.Features.CommandPalette;

internal sealed class ToolWindowPaletteProvider : IPaletteProvider
{
    private readonly ContributionRegistry _contributions;
    private readonly ToolWindowHost _toolWindows;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly Subject<Unit> _entriesChanged = new();
    private readonly IDisposable _contributionSubscription;
    private readonly IDisposable _localeSubscription;

    public ToolWindowPaletteProvider(
        ContributionRegistry contributions,
        ToolWindowHost toolWindows,
        ILocalization localization,
        IUiDispatcher ui)
    {
        _contributions = contributions;
        _toolWindows = toolWindows;
        _localization = localization;
        _ui = ui;
        _contributionSubscription = contributions.Subscribe(
            _ => _ui.Post(() => _entriesChanged.OnNext(Unit.Default)),
            emitCurrent: false);
        _localeSubscription = _localization.Culture.Skip(1).Subscribe(
            _ => _ui.Post(() => _entriesChanged.OnNext(Unit.Default)));
    }

    public CommandPaletteScope Scope => CommandPaletteScope.Tools;
    public string ScopeLabel => _localization[L10n.PaletteScopeToolWindows];
    public string PlaceholderText => _localization[L10n.PalettePlaceholderToolWindows];

    public Observable<Unit> EntriesChanged => _entriesChanged;

    public string GetEmptyText() => _localization[L10n.CommonNoMatchingResults];

    public IEnumerable<PaletteEntry> GetEntries()
    {
        var kindLabel = _localization[L10n.PaletteKindToolWindow];
        foreach (var tw in _contributions.Current.ToolWindows)
        {
            var tool = tw.Entry;
            var paneLabel = tool.Location switch
            {
                ToolWindowLocation.Left => _localization[L10n.PalettePaneLeft],
                ToolWindowLocation.Right => _localization[L10n.PalettePaneRight],
                ToolWindowLocation.Bottom => _localization[L10n.PalettePaneBottom],
                _ => tool.Location.ToString()
            };
            var subtitle = string.IsNullOrWhiteSpace(tool.Description)
                ? null
                : _localization[tool.Description];
            yield return new PaletteEntry(
                Key: $"tool:{tool.Id.Value}",
                Scope: CommandPaletteScope.Tools,
                KindLabel: kindLabel,
                Title: _localization[tool.Title],
                Subtitle: subtitle,
                ShortcutGesture: null,
                Icon: tool.Icon.Or(IntellijIcons.General.Layout),
                ExecuteAsync: () =>
                {
                    _toolWindows.Show(tool.Id);
                    return Task.CompletedTask;
                },
                MetaBadgeText: paneLabel);
        }
    }

    public void Dispose()
    {
        _contributionSubscription.Dispose();
        _localeSubscription.Dispose();
        _entriesChanged.OnCompleted();
        _entriesChanged.Dispose();
    }
}
