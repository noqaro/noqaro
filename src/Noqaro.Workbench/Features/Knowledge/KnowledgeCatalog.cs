using System.Collections.Frozen;
using System.Collections.Immutable;
using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Workbench.Features.Knowledge;

public sealed record KnowledgeTopicVariant(
    string Locale,
    string RelativeMarkdownPath,
    KnowledgeParsedMarkdownMeta Meta);

public sealed record KnowledgeTopicRecord(
    KnowledgeTopicId Id,
    ExtensionId Owner,
    string OwnerDisplayName,
    string? OwnerVersion,
    bool IsHostOwner,
    FrozenDictionary<string, KnowledgeTopicVariant> Variants,
    ScopedLocalizationKey? OwnerDisplayNameKey = null)
{
    private static readonly ImmutableArray<string> DeterministicFallbackOrder = ["en", "zh-Hans", "zh-Hant"];

    public KnowledgeTopicVariant? ResolveVariant(
        string requestedLocale,
        out bool isFallback,
        string? secondaryLocale = null)
    {
        ImmutableArray<string> primaryChain = SupportedLanguages.ResolveRequestedChain(requestedLocale);
        for (int i = 0; i < primaryChain.Length; i++)
        {
            if (Variants.TryGetValue(primaryChain[i], out KnowledgeTopicVariant? variant))
            {
                isFallback = i > 0;
                return variant;
            }
        }

        if (!string.IsNullOrWhiteSpace(secondaryLocale) &&
            !string.Equals(secondaryLocale, requestedLocale, StringComparison.OrdinalIgnoreCase))
        {
            ImmutableArray<string> secondaryChain = SupportedLanguages.ResolveRequestedChain(secondaryLocale);
            for (int i = 0; i < secondaryChain.Length; i++)
            {
                if (Variants.TryGetValue(secondaryChain[i], out KnowledgeTopicVariant? variant))
                {
                    isFallback = true;
                    return variant;
                }
            }
        }

        foreach (string candidate in DeterministicFallbackOrder)
        {
            if (Variants.TryGetValue(candidate, out KnowledgeTopicVariant? variant))
            {
                isFallback = true;
                return variant;
            }
        }

        KnowledgeTopicVariant? firstOrdered = null;
        foreach (KnowledgeTopicVariant candidate in Variants.Values)
        {
            if (firstOrdered is null ||
                StringComparer.OrdinalIgnoreCase.Compare(candidate.Locale, firstOrdered.Locale) < 0)
            {
                firstOrdered = candidate;
            }
        }

        if (firstOrdered is not null)
        {
            isFallback = true;
            return firstOrdered;
        }

        isFallback = false;
        return null;
    }
}

public sealed record KnowledgeTocNode(
    KnowledgeTopicId Id,
    string Title,
    int Order,
    ImmutableArray<KnowledgeTocNode> Children);

public sealed record KnowledgeOwnerTocGroup(
    ExtensionId Owner,
    string DisplayName,
    string? Version,
    bool IsHostOwner,
    ImmutableArray<KnowledgeTocNode> Nodes,
    ScopedLocalizationKey? DisplayNameKey = null);

public sealed record KnowledgeSearchHit(
    KnowledgeTopicId TopicId,
    string Title,
    string Snippet,
    double Score);

public interface IKnowledgeContentSource
{
    ExtensionId Owner { get; }
    string OwnerDisplayName { get; }
    ScopedLocalizationKey? OwnerDisplayNameKey => null;
    string? OwnerVersion { get; }
    bool IsHostOwner { get; }

    IReadOnlyList<KnowledgeTopicRecord> ScanTopics();
    Stream? TryOpenAsset(string relativeAssetPath);
}

public sealed class DirectoryKnowledgeContentSource(
    ExtensionId owner,
    string ownerDisplayName,
    string? ownerVersion,
    bool isHostOwner,
    string knowledgeRootDirectory,
    ScopedLocalizationKey? ownerDisplayNameKey = null) : IKnowledgeContentSource
{
    public DirectoryKnowledgeContentSource(
        ExtensionId owner,
        ScopedLocalizationKey ownerDisplayNameKey,
        string? ownerVersion,
        bool isHostOwner,
        string knowledgeRootDirectory)
        : this(owner, ownerDisplayNameKey.ToString(), ownerVersion, isHostOwner, knowledgeRootDirectory, ownerDisplayNameKey)
    {
    }

    public ExtensionId Owner => owner;
    public string OwnerDisplayName => ownerDisplayName;
    public ScopedLocalizationKey? OwnerDisplayNameKey => ownerDisplayNameKey;
    public string? OwnerVersion => ownerVersion;
    public bool IsHostOwner => isHostOwner;

    public IReadOnlyList<KnowledgeTopicRecord> ScanTopics()
    {
        if (!Directory.Exists(knowledgeRootDirectory))
            return [];

        var byTopic = new Dictionary<string, Dictionary<string, KnowledgeTopicVariant>>(StringComparer.OrdinalIgnoreCase);

        foreach (string localeDir in Directory.EnumerateDirectories(knowledgeRootDirectory))
        {
            string dirName = Path.GetFileName(localeDir);
            if (string.Equals(dirName, "assets", StringComparison.OrdinalIgnoreCase) || dirName.StartsWith('.'))
                continue;

            foreach (string mdFile in Directory.EnumerateFiles(localeDir, "*.md", SearchOption.AllDirectories))
            {
                string relPath = Path.GetRelativePath(localeDir, mdFile).Replace('\\', '/');
                if (!KnowledgeTopicPathMapper.TryMapRelativeMarkdownPath(relPath, out string localName, out _))
                    continue;

                string rawMarkdown;
                try
                {
                    rawMarkdown = File.ReadAllText(mdFile);
                }
                catch (IOException)
                {
                    continue;
                }

                KnowledgeParsedMarkdownMeta meta = KnowledgeFrontMatterParser.Parse(rawMarkdown, localName);
                if (!byTopic.TryGetValue(localName, out Dictionary<string, KnowledgeTopicVariant>? variants))
                {
                    variants = new Dictionary<string, KnowledgeTopicVariant>(StringComparer.OrdinalIgnoreCase);
                    byTopic[localName] = variants;
                }

                variants[dirName] = new KnowledgeTopicVariant(dirName, relPath, meta);
            }
        }

        var results = new List<KnowledgeTopicRecord>(byTopic.Count);
        foreach ((string localName, Dictionary<string, KnowledgeTopicVariant> variants) in byTopic)
        {
            var id = new KnowledgeTopicId(owner, localName);
            results.Add(new KnowledgeTopicRecord(
                id,
                owner,
                ownerDisplayName,
                ownerVersion,
                isHostOwner,
                variants.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                ownerDisplayNameKey));
        }

        return results;
    }

    public Stream? TryOpenAsset(string relativeAssetPath)
    {
        if (string.IsNullOrWhiteSpace(relativeAssetPath) || !Directory.Exists(knowledgeRootDirectory))
            return null;

        string normalized = relativeAssetPath.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("..", StringComparison.Ordinal))
            return null;

        string fullRoot = Path.GetFullPath(knowledgeRootDirectory);
        string candidate = Path.GetFullPath(Path.Combine(fullRoot, normalized));
        if (!candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
            return null;

        return File.OpenRead(candidate);
    }
}

public sealed class KnowledgeCatalogSnapshot(
    FrozenDictionary<KnowledgeTopicId, KnowledgeTopicRecord> topics,
    FrozenDictionary<ExtensionId, IKnowledgeContentSource> sources)
{
    public static KnowledgeCatalogSnapshot Empty { get; } = new(
        FrozenDictionary<KnowledgeTopicId, KnowledgeTopicRecord>.Empty,
        FrozenDictionary<ExtensionId, IKnowledgeContentSource>.Empty);

    public FrozenDictionary<KnowledgeTopicId, KnowledgeTopicRecord> Topics => topics;
    public FrozenDictionary<ExtensionId, IKnowledgeContentSource> Sources => sources;

    public bool TryGetTopic(KnowledgeTopicId id, out KnowledgeTopicRecord? record) =>
        topics.TryGetValue(id, out record);

    public Stream? TryOpenAsset(ExtensionId owner, string relativeAssetPath) =>
        sources.TryGetValue(owner, out IKnowledgeContentSource? source)
            ? source.TryOpenAsset(relativeAssetPath)
            : null;

    public ImmutableArray<KnowledgeOwnerTocGroup> BuildTocGroups(string locale, string? secondaryLocale = null)
    {
        var byOwner = new Dictionary<ExtensionId, List<(KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)>>();
        foreach (KnowledgeTopicRecord record in topics.Values)
        {
            KnowledgeTopicVariant? variant = record.ResolveVariant(locale, out _, secondaryLocale);
            if (variant is null || variant.Meta.FrontMatter.Hidden)
                continue;

            if (!byOwner.TryGetValue(record.Owner, out List<(KnowledgeTopicRecord, KnowledgeTopicVariant)>? list))
            {
                list = [];
                byOwner[record.Owner] = list;
            }
            list.Add((record, variant));
        }

        var groups = new List<KnowledgeOwnerTocGroup>(byOwner.Count);
        foreach ((ExtensionId owner, List<(KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)> items) in byOwner)
        {
            KnowledgeTopicRecord sample = items[0].Record;
            ImmutableArray<KnowledgeTocNode> tree = BuildOwnerTree(items);
            groups.Add(new KnowledgeOwnerTocGroup(
                owner,
                sample.OwnerDisplayName,
                sample.OwnerVersion,
                sample.IsHostOwner,
                tree,
                sample.OwnerDisplayNameKey));
        }

        groups.Sort(static (a, b) =>
        {
            if (a.IsHostOwner != b.IsHostOwner)
                return a.IsHostOwner ? -1 : 1;
            return StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
        });

        return [.. groups];
    }

    public (KnowledgeTocNode? Previous, KnowledgeTocNode? Next) FindAdjacentTopics(
        KnowledgeTopicId topicId,
        string locale,
        string? secondaryLocale = null)
    {
        var groups = BuildTocGroups(locale, secondaryLocale);
        var flat = new List<KnowledgeTocNode>();
        foreach (KnowledgeOwnerTocGroup g in groups)
        {
            if (g.Owner == topicId.Owner)
                Flatten(g.Nodes, flat);
        }

        for (int i = 0; i < flat.Count; i++)
        {
            if (flat[i].Id == topicId)
            {
                KnowledgeTocNode? prev = i > 0 ? flat[i - 1] : null;
                KnowledgeTocNode? next = i + 1 < flat.Count ? flat[i + 1] : null;
                return (prev, next);
            }
        }

        return (null, null);
    }

    private static void Flatten(ImmutableArray<KnowledgeTocNode> nodes, List<KnowledgeTocNode> target)
    {
        foreach (KnowledgeTocNode n in nodes)
        {
            target.Add(n);
            if (!n.Children.IsEmpty)
                Flatten(n.Children, target);
        }
    }

    private static ImmutableArray<KnowledgeTocNode> BuildOwnerTree(
        List<(KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)> items)
    {
        var byLocal = new Dictionary<string, (KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
            byLocal[item.Record.Id.LocalName] = item;

        var childrenMap = new Dictionary<string, List<(KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)>>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<(KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)>();

        foreach (var item in items)
        {
            string local = item.Record.Id.LocalName;
            int lastDot = local.LastIndexOf('.');
            if (lastDot > 0)
            {
                string parentLocal = local[..lastDot];
                if (byLocal.ContainsKey(parentLocal))
                {
                    if (!childrenMap.TryGetValue(parentLocal, out var childList))
                    {
                        childList = [];
                        childrenMap[parentLocal] = childList;
                    }
                    childList.Add(item);
                    continue;
                }
            }

            roots.Add(item);
        }

        return BuildNodes(roots, childrenMap);
    }

    private static ImmutableArray<KnowledgeTocNode> BuildNodes(
        List<(KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)> entries,
        Dictionary<string, List<(KnowledgeTopicRecord Record, KnowledgeTopicVariant Variant)>> childrenMap)
    {
        entries.Sort(static (a, b) =>
        {
            bool aIndex = string.Equals(a.Record.Id.LocalName, "index", StringComparison.OrdinalIgnoreCase);
            bool bIndex = string.Equals(b.Record.Id.LocalName, "index", StringComparison.OrdinalIgnoreCase);
            if (aIndex != bIndex)
                return aIndex ? -1 : 1;

            int orderCmp = a.Variant.Meta.FrontMatter.Order.CompareTo(b.Variant.Meta.FrontMatter.Order);
            if (orderCmp != 0)
                return orderCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.Variant.Meta.DerivedTitle, b.Variant.Meta.DerivedTitle);
        });

        var builder = ImmutableArray.CreateBuilder<KnowledgeTocNode>(entries.Count);
        foreach (var (record, variant) in entries)
        {
            ImmutableArray<KnowledgeTocNode> children = childrenMap.TryGetValue(record.Id.LocalName, out var childEntries)
                ? BuildNodes(childEntries, childrenMap)
                : [];

            builder.Add(new KnowledgeTocNode(record.Id, variant.Meta.DerivedTitle, variant.Meta.FrontMatter.Order, children));
        }

        return builder.MoveToImmutable();
    }
}

public sealed class KnowledgeCatalog : IExtensionLifecycleParticipant, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ExtensionId, IKnowledgeContentSource> _sources = [];
    private readonly Dictionary<ExtensionId, IReadOnlyList<KnowledgeTopicRecord>> _scannedTopics = [];
    private readonly ReactiveProperty<KnowledgeCatalogSnapshot> _snapshot = new(KnowledgeCatalogSnapshot.Empty);
    private bool _materialized;
    private bool _dirty;

    public ReadOnlyReactiveProperty<KnowledgeCatalogSnapshot> Snapshot
    {
        get
        {
            EnsureMaterialized();
            return _snapshot;
        }
    }

    public KnowledgeCatalogSnapshot Current
    {
        get
        {
            EnsureMaterialized();
            return _snapshot.Value;
        }
    }

    public void RegisterSource(IKnowledgeContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            _sources[source.Owner] = source;
            _scannedTopics.Remove(source.Owner);
            _dirty = true;
            if (_materialized)
                RebuildLocked();
        }
    }

    public void UnregisterOwner(ExtensionId owner)
    {
        lock (_gate)
        {
            if (!_sources.Remove(owner))
                return;

            _scannedTopics.Remove(owner);
            _dirty = true;
            if (_materialized)
                RebuildLocked();
        }
    }

    public Task OnExtensionDisabledAsync(ExtensionId extensionId, CancellationToken cancellationToken = default)
    {
        UnregisterOwner(extensionId);
        return Task.CompletedTask;
    }

    public Task OnExtensionUninstalledAsync(ExtensionId extensionId, bool purgeData, CancellationToken cancellationToken = default)
    {
        UnregisterOwner(extensionId);
        return Task.CompletedTask;
    }

    private void EnsureMaterialized()
    {
        lock (_gate)
        {
            _materialized = true;
            if (_dirty)
                RebuildLocked();
        }
    }

    private void RebuildLocked()
    {
        var topics = new Dictionary<KnowledgeTopicId, KnowledgeTopicRecord>();
        foreach ((ExtensionId owner, IKnowledgeContentSource source) in _sources)
        {
            if (!_scannedTopics.TryGetValue(owner, out IReadOnlyList<KnowledgeTopicRecord>? ownerTopics))
            {
                ownerTopics = source.ScanTopics();
                _scannedTopics[owner] = ownerTopics;
            }

            foreach (KnowledgeTopicRecord record in ownerTopics)
                topics[record.Id] = record;
        }

        _dirty = false;
        _snapshot.Value = new KnowledgeCatalogSnapshot(
            topics.ToFrozenDictionary(),
            _sources.ToFrozenDictionary());
    }

    public void Dispose() => _snapshot.Dispose();
}

public static class KnowledgeSearchEngine
{
    public static ImmutableArray<KnowledgeSearchHit> Search(
        KnowledgeCatalogSnapshot snapshot,
        string locale,
        string? query,
        int maxResults = 20,
        string? secondaryLocale = null)
    {
        if (string.IsNullOrWhiteSpace(query) || maxResults <= 0)
            return [];

        string[] terms = query.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
            return [];

        var hits = new List<KnowledgeSearchHit>();
        foreach (KnowledgeTopicRecord record in snapshot.Topics.Values)
        {
            KnowledgeTopicVariant? variant = record.ResolveVariant(locale, out _, secondaryLocale);
            if (variant is null)
                continue;

            KnowledgeParsedMarkdownMeta meta = variant.Meta;
            double score = 0;

            foreach (string term in terms)
            {
                if (meta.DerivedTitle.Contains(term, StringComparison.OrdinalIgnoreCase))
                    score += meta.DerivedTitle.Equals(term, StringComparison.OrdinalIgnoreCase) ? 14 : 8;

                foreach (string kw in meta.FrontMatter.Keywords)
                {
                    if (kw.Contains(term, StringComparison.OrdinalIgnoreCase))
                        score += 6;
                }

                if (meta.FrontMatter.Summary is { } summary && summary.Contains(term, StringComparison.OrdinalIgnoreCase))
                    score += 4;

                foreach (string heading in meta.Headings)
                {
                    if (heading.Contains(term, StringComparison.OrdinalIgnoreCase))
                        score += 3;
                }

                if (meta.BodyWithoutFrontMatter.Contains(term, StringComparison.OrdinalIgnoreCase))
                    score += 1.5;

                if (record.Id.Value.Contains(term, StringComparison.OrdinalIgnoreCase))
                    score += 2;
            }

            if (score <= 0)
                continue;

            string snippet = !string.IsNullOrWhiteSpace(meta.FrontMatter.Summary)
                ? meta.FrontMatter.Summary
                : ExtractSnippet(meta.BodyWithoutFrontMatter, terms[0]);

            hits.Add(new KnowledgeSearchHit(record.Id, meta.DerivedTitle, snippet, score));
        }

        hits.Sort(static (a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
        });

        if (hits.Count > maxResults)
            hits.RemoveRange(maxResults, hits.Count - maxResults);

        return [.. hits];
    }

    private static string ExtractSnippet(string body, string firstTerm)
    {
        if (string.IsNullOrWhiteSpace(body))
            return string.Empty;

        int idx = body.IndexOf(firstTerm, StringComparison.OrdinalIgnoreCase);
        int start = idx < 0 ? 0 : Math.Max(0, idx - 32);
        int len = Math.Min(120, body.Length - start);
        string raw = body.Substring(start, len).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return start > 0 ? "…" + raw : raw;
    }
}
