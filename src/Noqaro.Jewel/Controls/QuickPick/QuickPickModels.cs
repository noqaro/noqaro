using Avalonia.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

public enum QuickPickFilterMode
{
    /// <summary>Automatically hides the filter bar for compact lists (6 or fewer items) and shows it for larger lists.</summary>
    Auto,
    /// <summary>Always displays the top search filter bar.</summary>
    Always,
    /// <summary>Never displays the search filter bar.</summary>
    Never
}

/// <summary>Non-generic base record for <see cref="QuickPickItem{T}"/> used by XAML templates.</summary>
public abstract record QuickPickItemBase(
    string Title,
    IconKey? Icon = null,
    string? Detail = null,
    string? Group = null,
    bool IsEnabled = true,
    string? Tooltip = null,
    Control? IconContent = null)
{
    public bool HasIconKey => Icon is not null && IconContent is null;
    public bool HasIconContent => IconContent is not null;
    public bool HasAnyIcon => Icon is not null || IconContent is not null;
}

/// <summary>
/// Strongly typed selectable entry displayed in a <see cref="QuickPick"/>.
/// </summary>
public sealed record QuickPickItem<T>(
    T Value,
    string Title,
    IconKey? Icon = null,
    string? Detail = null,
    string? Group = null,
    bool IsEnabled = true,
    string? Tooltip = null,
    Control? IconContent = null)
    : QuickPickItemBase(Title, Icon, Detail, Group, IsEnabled, Tooltip, IconContent);

/// <summary>
/// In-place validation or rejection feedback displayed by <see cref="QuickPick"/> without closing the popup.
/// </summary>
public sealed record QuickPickFeedback(
    string Message,
    BannerSeverity Severity = BannerSeverity.Warning,
    bool RemoveSelectedItem = false)
{
    public static QuickPickFeedback Warning(string message, bool removeSelectedItem = false) =>
        new(message, BannerSeverity.Warning, removeSelectedItem);

    public static QuickPickFeedback Error(string message, bool removeSelectedItem = false) =>
        new(message, BannerSeverity.Error, removeSelectedItem);

    public static QuickPickFeedback Info(string message, bool removeSelectedItem = false) =>
        new(message, BannerSeverity.Information, removeSelectedItem);
}

/// <summary>
/// Configuration options for <see cref="QuickPick.ShowAsync{T}"/> and <see cref="QuickPick"/>.
/// </summary>
public sealed class QuickPickOptions<T>
{
    public string? Title { get; init; }
    public string? Subtitle { get; init; }
    public string? SearchPlaceholder { get; init; }
    public string? AdText { get; init; }
    public QuickPickFilterMode FilterMode { get; init; } = QuickPickFilterMode.Auto;
    public QuickPickItem<T>? InitialSelection { get; init; }
    public QuickPickFeedback? InitialFeedback { get; init; }
    public double Width { get; init; } = 320.0;

    /// <summary>
    /// Optional async selection validator/executor.
    /// Return <see langword="null"/> to accept and close the quick pick with the selected item;
    /// return a <see cref="QuickPickFeedback"/> to keep the quick pick open and display feedback in place.
    /// </summary>
    public Func<QuickPickItem<T>, CancellationToken, ValueTask<QuickPickFeedback?>>? OnSelectAsync { get; init; }
}

/// <summary>Internal display row model for <see cref="QuickPick"/> supporting flat items and group headers.</summary>
public abstract record QuickPickDisplayEntry(bool IsSelectable, string? Tooltip);

public sealed record QuickPickGroupHeaderEntry(string Title, bool ShowTopSeparator)
    : QuickPickDisplayEntry(IsSelectable: false, Tooltip: null);

public sealed record QuickPickItemEntry(QuickPickItemBase Item, bool ReserveIconSlot)
    : QuickPickDisplayEntry(IsSelectable: Item.IsEnabled, Tooltip: Item.Tooltip);
