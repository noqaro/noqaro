using System.Windows.Input;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using R3;

namespace Noqaro.Workbench.Features.CommandPalette;

internal sealed record PaletteNotice(
    string Message,
    string? Tooltip = null,
    string? ActionLabel = null,
    ICommand? ActionCommand = null);

internal sealed record PaletteEntry(
    string Key,
    CommandPaletteScope Scope,
    string KindLabel,
    string Title,
    string? Subtitle,
    string? ShortcutGesture,
    IconSource Icon,
    Func<Task> ExecuteAsync,
    bool IsEnabled = true,
    bool IsPinned = false,
    string HighlightQuery = "",
    string DisabledBadgeText = "",
    string PinTooltip = "",
    string? MetaBadgeText = null,
    bool IsActiveViewScoped = false)
{
    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);
    public bool HasShortcut => !string.IsNullOrWhiteSpace(ShortcutGesture);
    public bool HasMetaBadge => !string.IsNullOrWhiteSpace(MetaBadgeText);
    public bool IsCommandKind => Scope == CommandPaletteScope.Commands;
    public bool IsFileKind => Scope == CommandPaletteScope.Files;
    public bool IsToolKind => Scope == CommandPaletteScope.Tools;
    public double RowOpacity => IsEnabled ? 1.0 : 0.48;
    public IconKey PinIcon => IsPinned ? AllIconsKeys.General.PinSelected : AllIconsKeys.General.Pin;
    public string TooltipText => string.IsNullOrWhiteSpace(Subtitle) ? Title : $"{Title}\n{Subtitle}";
}

internal interface IPaletteProvider : IDisposable
{
    CommandPaletteScope Scope { get; }
    string ScopeLabel { get; }
    string PlaceholderText { get; }
    bool IsLoading => false;
    PaletteNotice? Notice => null;

    Observable<Unit> EntriesChanged { get; }

    void UpdateQuery(string query) { }

    string GetEmptyText();

    IEnumerable<PaletteEntry> GetEntries();
}
