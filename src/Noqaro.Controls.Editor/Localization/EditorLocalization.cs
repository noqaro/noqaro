using System.Globalization;
using System.Resources;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Localization culture for <c>Noqaro.Controls.Editor</c>.
/// Falls back to <see cref="CultureInfo.CurrentUICulture"/> when <see cref="Culture"/> is <see langword="null"/>.
/// </summary>
public static class EditorLocalization
{
    private static readonly ResourceManager ResourceManager = new(
        "Noqaro.Controls.Editor.Resources.EditorStrings",
        typeof(EditorLocalization).Assembly);

    private static readonly ReactiveProperty<CultureInfo?> _culture = new(null);

    public static CultureInfo? Culture
    {
        get => _culture.Value;
        set => _culture.Value = value;
    }

    public static ReadOnlyReactiveProperty<CultureInfo?> CultureChanges => _culture;

    public static string GetString(string key, CultureInfo? culture = null) =>
        ResourceManager.GetString(key, culture ?? _culture.CurrentValue) ?? key;

    public static string Format(string key, params object[] args)
    {
        var culture = _culture.CurrentValue ?? CultureInfo.CurrentUICulture;
        return string.Format(culture, GetString(key, culture), args);
    }

    internal static string SearchToggleReplaceTooltip => GetString(nameof(SearchToggleReplaceTooltip));
    internal static string SearchPlaceholder => GetString(nameof(SearchPlaceholder));
    internal static string SearchMatchCaseTooltip => GetString(nameof(SearchMatchCaseTooltip));
    internal static string SearchWholeWordTooltip => GetString(nameof(SearchWholeWordTooltip));
    internal static string SearchRegexTooltip => GetString(nameof(SearchRegexTooltip));
    internal static string SearchInSelectionTooltip => GetString(nameof(SearchInSelectionTooltip));
    internal static string SearchPreviousTooltip => GetString(nameof(SearchPreviousTooltip));
    internal static string SearchNextTooltip => GetString(nameof(SearchNextTooltip));
    internal static string SearchCloseTooltip => GetString(nameof(SearchCloseTooltip));
    internal static string ReplacePlaceholder => GetString(nameof(ReplacePlaceholder));
    internal static string ReplacePreserveCaseTooltip => GetString(nameof(ReplacePreserveCaseTooltip));
    internal static string ReplaceOneButton => GetString(nameof(ReplaceOneButton));
    internal static string ReplaceOneTooltip => GetString(nameof(ReplaceOneTooltip));
    internal static string ReplaceAllButton => GetString(nameof(ReplaceAllButton));
    internal static string ReplaceAllTooltip => GetString(nameof(ReplaceAllTooltip));
    internal static string SearchInvalidRegex => GetString(nameof(SearchInvalidRegex));
    internal static string SearchNoResults => GetString(nameof(SearchNoResults));
    internal static string SearchRegexTimeout => GetString(nameof(SearchRegexTimeout));
    internal static string CompletionQuickDocTooltip => GetString(nameof(CompletionQuickDocTooltip));
    internal static string RenameConfirmTooltip => GetString(nameof(RenameConfirmTooltip));
    internal static string RenameCancelTooltip => GetString(nameof(RenameCancelTooltip));
    internal static string ContextMenuCut => GetString(nameof(ContextMenuCut));
    internal static string ContextMenuCopy => GetString(nameof(ContextMenuCopy));
    internal static string ContextMenuPaste => GetString(nameof(ContextMenuPaste));
    internal static string ContextMenuSelectAll => GetString(nameof(ContextMenuSelectAll));
    internal static string DiffNextHunkTooltip => GetString(nameof(DiffNextHunkTooltip));
    internal static string DiffPrevHunkTooltip => GetString(nameof(DiffPrevHunkTooltip));
    internal static string DiffRevertHunkTooltip => GetString(nameof(DiffRevertHunkTooltip));
    internal static string DiffAcceptHunkTooltip => GetString(nameof(DiffAcceptHunkTooltip));
    internal static string DiffSideBySideTooltip => GetString(nameof(DiffSideBySideTooltip));
    internal static string DiffInlineTooltip => GetString(nameof(DiffInlineTooltip));
    internal static string DiffIgnoreWhitespaceTooltip => GetString(nameof(DiffIgnoreWhitespaceTooltip));

    internal static string FormatSearchMatchCount(int activeOneBased, int total) =>
        Format("SearchMatchCount", activeOneBased, total);

    internal static string FormatCompletionOverloads(int count) =>
        Format("CompletionOverloadCount", count);

    internal static string FormatCompletionFilterKind(string kindName) =>
        Format("CompletionFilterKind", kindName);

    internal static string FormatDiffHunkSummary(int changedHunkCount, int addedLines, int deletedLines) =>
        Format("DiffHunkSummary", changedHunkCount, addedLines, deletedLines);
}
