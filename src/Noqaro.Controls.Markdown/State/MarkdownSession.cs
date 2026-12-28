using System.Collections.Immutable;

namespace Noqaro.Controls.Markdown.State;

public enum MarkdownInvalidationKind : byte
{
    None,
    VisualOnly,
    RelayoutBlock,
    RelayoutAll,
}

public readonly record struct MarkdownInvalidation(MarkdownInvalidationKind Kind, int BlockId = 0)
{
    public static MarkdownInvalidation None { get; } = new(MarkdownInvalidationKind.None);
    public static MarkdownInvalidation VisualOnly { get; } = new(MarkdownInvalidationKind.VisualOnly);
    public static MarkdownInvalidation RelayoutAll { get; } = new(MarkdownInvalidationKind.RelayoutAll);
    public static MarkdownInvalidation RelayoutBlock(int blockId) => new(MarkdownInvalidationKind.RelayoutBlock, blockId);
}

public sealed record MarkdownState
{
    public static MarkdownState Empty { get; } = new();

    public MdDocument Document { get; init; } = MdDocument.Empty;
    public ImmutableDictionary<int, bool> AdmonitionExpanded { get; init; } = ImmutableDictionary<int, bool>.Empty;
    public ImmutableDictionary<int, int> TabSelectedIndex { get; init; } = ImmutableDictionary<int, int>.Empty;
    public ImmutableDictionary<string, string> LinkedTabSelection { get; init; } = ImmutableDictionary<string, string>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);
    public ImmutableDictionary<int, double> HorizontalOffsets { get; init; } = ImmutableDictionary<int, double>.Empty;
    public int? CopiedCodeBlockId { get; init; }
    public (int BlockId, int AnnotationNumber)? ActiveAnnotation { get; init; }
    public DocumentSelection? Selection { get; init; }
    public ImmutableArray<FindMatch> FindMatches { get; init; } = [];
    public int ActiveFindIndex { get; init; } = -1;
    public (int BlockIndex, int RegionIndex, int LinkIndex)? HoveredLink { get; init; }
    public int? HoveredHeadingBlockId { get; init; }

    public bool IsAdmonitionExpanded(MdAdmonitionBlock block) =>
        AdmonitionExpanded.TryGetValue(block.BlockId, out bool expanded) ? expanded : block.IsExpandedByDefault;

    public int GetSelectedTabIndex(MdTabGroupBlock block)
    {
        if (TabSelectedIndex.TryGetValue(block.BlockId, out int idx) && (uint)idx < (uint)block.Tabs.Length)
            return idx;

        for (int i = 0; i < block.Tabs.Length; i++)
        {
            if (LinkedTabSelection.ContainsKey(block.Tabs[i].Title))
                return i;
        }

        return 0;
    }

    public double GetHorizontalOffset(int blockId) =>
        HorizontalOffsets.TryGetValue(blockId, out double v) ? v : 0;

    public int ComputeBlockLayoutStateHash(MdBlock block)
    {
        var hc = new HashCode();
        switch (block)
        {
            case MdAdmonitionBlock adm:
                hc.Add(IsAdmonitionExpanded(adm));
                foreach (var child in adm.Children)
                    hc.Add(ComputeBlockLayoutStateHash(child));
                break;
            case MdTabGroupBlock tg:
                int sel = GetSelectedTabIndex(tg);
                hc.Add(sel);
                if ((uint)sel < (uint)tg.Tabs.Length)
                {
                    foreach (var child in tg.Tabs[sel].Children)
                        hc.Add(ComputeBlockLayoutStateHash(child));
                }
                break;
            case MdCodeBlock cb:
                hc.Add(CopiedCodeBlockId == cb.BlockId);
                hc.Add(ActiveAnnotation?.BlockId == cb.BlockId ? ActiveAnnotation.Value.AnnotationNumber : 0);
                break;
            case MdQuoteBlock q:
                foreach (var child in q.Children)
                    hc.Add(ComputeBlockLayoutStateHash(child));
                break;
            case MdListBlock list:
                foreach (var item in list.Items)
                {
                    foreach (var child in item.Children)
                        hc.Add(ComputeBlockLayoutStateHash(child));
                }
                break;
        }
        return hc.ToHashCode();
    }
}

public closed record MarkdownIntent;

public sealed record SetDocumentIntent(MdDocument Document) : MarkdownIntent;
public sealed record ToggleAdmonitionIntent(int BlockId, bool DefaultExpanded) : MarkdownIntent;
public sealed record SelectTabIntent(int BlockId, int TabIndex, string Title) : MarkdownIntent;
public sealed record SetHorizontalOffsetIntent(int BlockId, double Offset, double MaxOffset) : MarkdownIntent;
public sealed record ScrollHorizontalByIntent(int BlockId, double Delta, double MaxOffset) : MarkdownIntent;
public sealed record SetCopiedCodeIntent(int? BlockId) : MarkdownIntent;
public sealed record ToggleAnnotationIntent(int BlockId, int AnnotationNumber) : MarkdownIntent;
public sealed record SetSelectionIntent(DocumentSelection? Selection) : MarkdownIntent;
public sealed record SetHoverIntent((int BlockIndex, int RegionIndex, int LinkIndex)? HoveredLink, int? HoveredHeadingBlockId) : MarkdownIntent;
public sealed record SetFindMatchesIntent(ImmutableArray<FindMatch> Matches) : MarkdownIntent;
public sealed record StepFindIntent(int Delta) : MarkdownIntent;

public sealed class MarkdownSession
{
    public MarkdownState State { get; private set; } = MarkdownState.Empty;

    public MarkdownInvalidation Dispatch(MarkdownIntent intent)
    {
        var (next, invalidation) = Reduce(State, intent);
        State = next;
        return invalidation;
    }

    public static (MarkdownState State, MarkdownInvalidation Invalidation) Reduce(MarkdownState state, MarkdownIntent intent)
    {
        switch (intent)
        {
            case SetDocumentIntent setDoc:
                return (state with
                {
                    Document = setDoc.Document,
                    Selection = null,
                    HoveredLink = null,
                    HoveredHeadingBlockId = null,
                }, MarkdownInvalidation.RelayoutAll);

            case ToggleAdmonitionIntent toggle:
            {
                bool current = state.AdmonitionExpanded.TryGetValue(toggle.BlockId, out bool e) ? e : toggle.DefaultExpanded;
                return (state with
                {
                    AdmonitionExpanded = state.AdmonitionExpanded.SetItem(toggle.BlockId, !current),
                }, MarkdownInvalidation.RelayoutBlock(toggle.BlockId));
            }

            case SelectTabIntent selectTab:
            {
                var nextTabs = state.TabSelectedIndex.SetItem(selectTab.BlockId, selectTab.TabIndex);
                bool touchedOthers = false;
                foreach (var b in state.Document.Blocks)
                {
                    if (b is MdTabGroupBlock tg && tg.BlockId != selectTab.BlockId)
                    {
                        for (int i = 0; i < tg.Tabs.Length; i++)
                        {
                            if (string.Equals(tg.Tabs[i].Title, selectTab.Title, StringComparison.OrdinalIgnoreCase))
                            {
                                nextTabs = nextTabs.SetItem(tg.BlockId, i);
                                touchedOthers = true;
                                break;
                            }
                        }
                    }
                }

                var nextState = state with
                {
                    TabSelectedIndex = nextTabs,
                    LinkedTabSelection = state.LinkedTabSelection.SetItem(selectTab.Title, selectTab.Title),
                };
                return (nextState, touchedOthers ? MarkdownInvalidation.RelayoutAll : MarkdownInvalidation.RelayoutBlock(selectTab.BlockId));
            }

            case SetHorizontalOffsetIntent setH:
            {
                double current = state.GetHorizontalOffset(setH.BlockId);
                double clamped = Math.Clamp(setH.Offset, 0, Math.Max(0, setH.MaxOffset));
                if (Math.Abs(clamped - current) < 0.5)
                    return (state, MarkdownInvalidation.None);

                return (state with
                {
                    HorizontalOffsets = state.HorizontalOffsets.SetItem(setH.BlockId, clamped),
                }, MarkdownInvalidation.VisualOnly);
            }

            case ScrollHorizontalByIntent scrollH:
            {
                double current = state.GetHorizontalOffset(scrollH.BlockId);
                double clamped = Math.Clamp(current + scrollH.Delta, 0, Math.Max(0, scrollH.MaxOffset));
                if (Math.Abs(clamped - current) < 0.5)
                    return (state, MarkdownInvalidation.None);

                return (state with
                {
                    HorizontalOffsets = state.HorizontalOffsets.SetItem(scrollH.BlockId, clamped),
                }, MarkdownInvalidation.VisualOnly);
            }

            case SetCopiedCodeIntent copied:
            {
                if (state.CopiedCodeBlockId == copied.BlockId)
                    return (state, MarkdownInvalidation.None);

                int targetBlock = copied.BlockId ?? state.CopiedCodeBlockId ?? 0;
                return (state with { CopiedCodeBlockId = copied.BlockId },
                    targetBlock > 0 ? MarkdownInvalidation.RelayoutBlock(targetBlock) : MarkdownInvalidation.VisualOnly);
            }

            case ToggleAnnotationIntent ann:
            {
                var target = (ann.BlockId, ann.AnnotationNumber);
                var nextAnn = state.ActiveAnnotation == target ? null : ((int, int)?)target;
                return (state with { ActiveAnnotation = nextAnn }, MarkdownInvalidation.RelayoutBlock(ann.BlockId));
            }

            case SetSelectionIntent sel:
                if (state.Selection == sel.Selection)
                    return (state, MarkdownInvalidation.None);
                return (state with { Selection = sel.Selection }, MarkdownInvalidation.VisualOnly);

            case SetHoverIntent hover:
                if (state.HoveredLink == hover.HoveredLink && state.HoveredHeadingBlockId == hover.HoveredHeadingBlockId)
                    return (state, MarkdownInvalidation.None);
                return (state with
                {
                    HoveredLink = hover.HoveredLink,
                    HoveredHeadingBlockId = hover.HoveredHeadingBlockId,
                }, MarkdownInvalidation.VisualOnly);

            case SetFindMatchesIntent find:
                return (state with
                {
                    FindMatches = find.Matches,
                    ActiveFindIndex = find.Matches.IsEmpty ? -1 : 0,
                }, MarkdownInvalidation.VisualOnly);

            case StepFindIntent step:
            {
                if (state.FindMatches.IsEmpty)
                    return (state, MarkdownInvalidation.None);
                int count = state.FindMatches.Length;
                int nextIdx = ((state.ActiveFindIndex + step.Delta) % count + count) % count;
                return (state with { ActiveFindIndex = nextIdx }, MarkdownInvalidation.VisualOnly);
            }

            default:
                return (state, MarkdownInvalidation.None);
        }
    }
}
