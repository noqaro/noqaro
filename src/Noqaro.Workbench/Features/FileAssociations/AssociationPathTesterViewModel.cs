using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Shell;

namespace Noqaro.Workbench.Features.FileAssociations;

internal sealed partial class AssociationPathTesterViewModel(
    EditorResolver resolver,
    ILocalization localization,
    Action<string> locatePattern,
    Action<string> quickCreateFromPattern) : ObservableObject
{
    [ObservableProperty]
    public partial string TestPathText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(ShowHint),
        nameof(ShowMatched),
        nameof(ShowConflict),
        nameof(ShowUnmatched))]
    public partial SamplePathResolution? Resolution { get; private set; }

    [ObservableProperty]
    public partial IconSource MatchedIcon { get; private set; }

    [ObservableProperty]
    public partial string MatchedEditorName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MatchedPattern { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConflictSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SuggestedPattern { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string QuickCreateLabel { get; private set; } = string.Empty;

    public bool ShowHint => Resolution is null;
    public bool ShowMatched => Resolution?.Value is SamplePathMatched;
    public bool ShowConflict => Resolution?.Value is SamplePathConflict;
    public bool ShowUnmatched => Resolution?.Value is SamplePathUnmatched;

    partial void OnTestPathTextChanged(string value) => Refresh();

    [RelayCommand]
    private void LocateRule()
    {
        if (!string.IsNullOrEmpty(MatchedPattern))
            locatePattern(MatchedPattern);
    }

    [RelayCommand]
    private void QuickCreate()
    {
        if (!string.IsNullOrEmpty(SuggestedPattern))
            quickCreateFromPattern(SuggestedPattern);
    }

    public void Refresh()
    {
        var trimmed = TestPathText.Trim();
        if (trimmed.Length == 0)
        {
            Resolution = null;
            MatchedPattern = string.Empty;
            SuggestedPattern = string.Empty;
            return;
        }

        var res = resolver.ResolveSamplePath(trimmed);
        Resolution = res;

        switch (res.Value)
        {
            case SamplePathMatched(var editor, var pattern, _):
                MatchedIcon = ResourceIcons.OrDefaultFile(editor.Icon);
                MatchedEditorName = localization[editor.EditorName];
                MatchedPattern = pattern;
                SuggestedPattern = string.Empty;
                break;

            case SamplePathConflict(var pattern, var conflicting):
                var names = string.Join(" / ", conflicting.Select(e => localization[e.EditorName]));
                ConflictSummary = localization.Format(L10n.FileAssocTestConflict, ("editors", names));
                MatchedPattern = pattern ?? string.Empty;
                SuggestedPattern = string.Empty;
                break;

            case SamplePathUnmatched:
                MatchedPattern = string.Empty;
                SuggestedPattern = SuggestPatternFromSamplePath(trimmed);
                QuickCreateLabel = localization.Format(L10n.FileAssocTestCreate, ("pattern", SuggestedPattern));
                break;
        }
    }

    internal static string SuggestPatternFromSamplePath(string rawPath)
    {
        var normalized = rawPath.Trim().Replace('\\', '/').Trim('/');
        var lastSlash = normalized.LastIndexOf('/');
        var fileName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
        if (string.IsNullOrEmpty(fileName))
            return "*.ext";

        var dotIndex = fileName.LastIndexOf('.');
        return dotIndex > 0 && dotIndex < fileName.Length - 1
            ? $"*{fileName[dotIndex..]}"
            : fileName;
    }
}
