using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.Activation;
using Noqaro.Extensibility;
using Xunit;

namespace Noqaro.Tests;

public sealed class KnowledgeKernelTests
{
    private static readonly ExtensionId WorkbenchOwner = new("noqaro.workbench");
    private static readonly ExtensionId GitExtOwner = new("acme.git");
    private static readonly ExtensionId DockerExtOwner = new("acme.docker");

    [Theory]
    [InlineData("index.md", "index")]
    [InlineData("getting-started.md", "getting-started")]
    [InlineData("editor/index.md", "editor")]
    [InlineData("editor/shortcuts.md", "editor.shortcuts")]
    [InlineData("editor-shortcuts.md", "editor-shortcuts")]
    public void PathMapper_MapsLosslesslyWithoutCollision(string path, string expectedLocal)
    {
        Assert.True(KnowledgeTopicPathMapper.TryMapRelativeMarkdownPath(path, out string localName, out string? error), error);
        Assert.Equal(expectedLocal, localName);
    }

    [Theory]
    [InlineData("a.b.md")]
    [InlineData("editor/a.b.md")]
    [InlineData("readme.txt")]
    [InlineData("")]
    public void PathMapper_RejectsInvalidOrAmbiguousPaths(string path)
    {
        Assert.False(KnowledgeTopicPathMapper.TryMapRelativeMarkdownPath(path, out _, out _));
    }

    [Fact]
    public void FrontMatterParser_ExtractsMetadataAndIgnoresCodeBlockHeadings()
    {
        const string md = """
            ---
            title: 编辑器快捷键
            summary: 掌握多光标与折叠
            order: 20
            keywords: [editor, shortcuts, multi-cursor]
            hidden: false
            ---
            # 备用标题

            ## 多光标 {#multi-cursor}

            ```markdown
            # Not A Heading
            ```

            ### 折叠代码
            """;

        KnowledgeParsedMarkdownMeta meta = KnowledgeFrontMatterParser.Parse(md, "fallback");
        Assert.Equal("编辑器快捷键", meta.DerivedTitle);
        Assert.Equal("掌握多光标与折叠", meta.FrontMatter.Summary);
        Assert.Equal(20, meta.FrontMatter.Order);
        Assert.Equal(["editor", "shortcuts", "multi-cursor"], meta.FrontMatter.Keywords);
        Assert.False(meta.FrontMatter.Hidden);
        Assert.Equal(["备用标题", "多光标", "折叠代码"], meta.Headings);
    }

    [Fact]
    public void LinkParser_ParsesAllFourChannelsAndRejectsUnsafeSchemes()
    {
        var source = new KnowledgeTopicId(GitExtOwner, "editor.shortcuts");

        Assert.Equal(
            new KnowledgeAnchorLink("multi-cursor"),
            KnowledgeLinkParser.Parse("#multi-cursor", source, "editor/shortcuts.md", "noqaro"));

        Assert.Equal(
            new KnowledgeTopicLink(new KnowledgeTopicId(GitExtOwner, "getting-started"), "intro"),
            KnowledgeLinkParser.Parse("../getting-started.md#intro", source, "editor/shortcuts.md", "noqaro"));

        Assert.Equal(
            new KnowledgeTopicLink(new KnowledgeTopicId(WorkbenchOwner, "index"), "start"),
            KnowledgeLinkParser.Parse("noqaro://kb/noqaro.workbench/index#start", source, "editor/shortcuts.md", "noqaro"));

        Assert.Equal(
            new KnowledgeSettingsLink(new SettingsPageId(WorkbenchOwner, "appearance"), new SettingId(WorkbenchOwner, "theme")),
            KnowledgeLinkParser.Parse("noqaro://settings/noqaro.workbench/appearance#theme", source, "editor/shortcuts.md", "noqaro"));

        Assert.Equal(
            new KnowledgeToolWindowLink(new ToolWindowId(GitExtOwner, "changes")),
            KnowledgeLinkParser.Parse("noqaro://toolwindow/acme.git/changes", source, "editor/shortcuts.md", "noqaro"));

        Assert.Equal(
            new KnowledgeCommandLink(new CommandId(GitExtOwner, "rebase")),
            KnowledgeLinkParser.Parse("noqaro://command/acme.git/rebase", source, "editor/shortcuts.md", "noqaro"));

        var extLink = Assert.IsType<KnowledgeExternalLink>(
            KnowledgeLinkParser.Parse("https://Docs.Example.ORG/guide", source, "editor/shortcuts.md", "noqaro"));
        Assert.Equal("docs.example.org", extLink.DisplayHost);
        Assert.True(extLink.IsHttps);

        Assert.IsType<KnowledgeRejectedLink>(KnowledgeLinkParser.Parse("file:///C:/Windows/win.ini", source, "editor/shortcuts.md", "noqaro"));
        Assert.IsType<KnowledgeRejectedLink>(KnowledgeLinkParser.Parse("javascript:alert(1)", source, "editor/shortcuts.md", "noqaro"));
        Assert.IsType<KnowledgeRejectedLink>(KnowledgeLinkParser.Parse("../../../secret.md", source, "editor/shortcuts.md", "noqaro"));
    }

    [Fact]
    public void CommandPolicy_EnforcesExactTrustMatrix()
    {
        var hostCmd = new CommandId(WorkbenchOwner, "palette");
        var gitCmd = new CommandId(GitExtOwner, "rebase");
        var dockerCmd = new CommandId(DockerExtOwner, "up");

        Assert.Same(AllowKnowledgeCommandSilently.Instance, KnowledgeCommandPolicy.Evaluate(WorkbenchOwner, hostCmd, WorkbenchOwner));
        Assert.Equal(new RequireKnowledgeCommandConfirmation(false), KnowledgeCommandPolicy.Evaluate(GitExtOwner, gitCmd, WorkbenchOwner));
        Assert.Equal(new RequireKnowledgeCommandConfirmation(true), KnowledgeCommandPolicy.Evaluate(GitExtOwner, hostCmd, WorkbenchOwner));
        Assert.Equal(new RequireKnowledgeCommandConfirmation(true), KnowledgeCommandPolicy.Evaluate(GitExtOwner, dockerCmd, WorkbenchOwner));
        Assert.Equal(new RequireKnowledgeCommandConfirmation(true), KnowledgeCommandPolicy.Evaluate(WorkbenchOwner, gitCmd, WorkbenchOwner));
    }

    [Fact]
    public void NavigationHistory_TracksBackForwardAndCapsDepth()
    {
        var t1 = new KnowledgeTopicId(WorkbenchOwner, "index");
        var t2 = new KnowledgeTopicId(WorkbenchOwner, "getting-started");
        var history = new KnowledgeNavigationHistory();

        history.NavigateTopic(t1);
        history.NavigateTopic(t2, "vfs");
        Assert.Equal(t2, history.Snapshot.CurrentTopicId);
        Assert.Equal("vfs", history.Snapshot.CurrentAnchor);
        Assert.True(history.Snapshot.CanGoBack);

        Assert.True(history.GoBack());
        Assert.Equal(t1, history.Snapshot.CurrentTopicId);
        Assert.True(history.Snapshot.CanGoForward);

        Assert.True(history.GoForward());
        Assert.Equal(t2, history.Snapshot.CurrentTopicId);

        var capped = new KnowledgeNavigationHistory();
        for (int i = 0; i < 80; i++)
            capped.NavigateTopic(new KnowledgeTopicId(WorkbenchOwner, $"t{i}"));

        Assert.Equal(KnowledgeNavigationHistory.MaxHistoryDepth, capped.BackCount);
    }

    [Fact]
    public void AppUriParser_AllowsReadOnlyKnowledgeRouteAndRejectsCommandRoute()
    {
        UriParseResult ok = AppUriParser.Parse("noqaro://kb/noqaro.workbench/editor.shortcuts#find", "noqaro");
        var parsed = Assert.IsType<UriParsed>(ok.Value);
        var kbIntent = Assert.IsType<OpenKnowledgeIntent>(parsed.Intent);
        Assert.Equal(new KnowledgeTopicId(WorkbenchOwner, "editor.shortcuts"), kbIntent.TopicId);
        Assert.Equal("find", kbIntent.Anchor);

        UriParseResult rejected = AppUriParser.Parse("noqaro://command/noqaro.workbench/reset", "noqaro");
        Assert.IsType<UriParseRejected>(rejected.Value);
    }

    [Fact]
    public void CatalogAndSearch_SupportsLocaleFallbackTreeAdjacentAndCleanup()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "noqaro-kb-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "en", "editor"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "zh-Hans", "editor"));

            File.WriteAllText(Path.Combine(tempRoot, "en", "index.md"), "---\ntitle: Welcome\norder: 0\n---\n# Welcome");
            File.WriteAllText(Path.Combine(tempRoot, "en", "editor", "index.md"), "---\ntitle: Editor\norder: 10\n---\n# Editor");
            File.WriteAllText(Path.Combine(tempRoot, "en", "editor", "shortcuts.md"), "---\ntitle: Shortcuts\nkeywords: [keymap]\norder: 1\n---\nPress Ctrl+P.");
            File.WriteAllText(Path.Combine(tempRoot, "zh-Hans", "editor", "index.md"), "---\ntitle: 编辑器\norder: 10\n---\n# 编辑器");

            using var catalog = new KnowledgeCatalog();
            catalog.RegisterSource(new DirectoryKnowledgeContentSource(GitExtOwner, "Acme Git", "1.0.0", false, tempRoot));

            var toc = catalog.Current.BuildTocGroups("zh-Hans");
            Assert.Single(toc);
            Assert.Equal("Acme Git", toc[0].DisplayName);
            Assert.Equal(2, toc[0].Nodes.Length);
            Assert.Equal("Welcome", toc[0].Nodes[0].Title);
            Assert.Equal("编辑器", toc[0].Nodes[1].Title);
            Assert.Single(toc[0].Nodes[1].Children);
            Assert.Equal("Shortcuts", toc[0].Nodes[1].Children[0].Title);

            var (prev, next) = catalog.Current.FindAdjacentTopics(new KnowledgeTopicId(GitExtOwner, "editor"), "zh-Hans");
            Assert.Equal(new KnowledgeTopicId(GitExtOwner, "index"), prev?.Id);
            Assert.Equal(new KnowledgeTopicId(GitExtOwner, "editor.shortcuts"), next?.Id);

            var hits = KnowledgeSearchEngine.Search(catalog.Current, "zh-Hans", "keymap");
            Assert.Single(hits);
            Assert.Equal(new KnowledgeTopicId(GitExtOwner, "editor.shortcuts"), hits[0].TopicId);

            catalog.UnregisterOwner(GitExtOwner);
            Assert.Empty(catalog.Current.Topics);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ResolveVariant_AppliesPreferredSecondaryAndDeterministicFallback()
    {
        KnowledgeTopicRecord MakeTopic(params string[] locales)
        {
            var dict = locales.ToDictionary(
                static l => l,
                static l => new KnowledgeTopicVariant(l, "guide.md", KnowledgeFrontMatterParser.Parse($"# Guide ({l})\n\nBody", "guide")),
                StringComparer.OrdinalIgnoreCase);
            return new KnowledgeTopicRecord(
                new KnowledgeTopicId(GitExtOwner, "guide"),
                GitExtOwner,
                "Git",
                "1.0.0",
                IsHostOwner: false,
                System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(dict, StringComparer.OrdinalIgnoreCase));
        }

        var zhOnly = MakeTopic("zh-Hans").ResolveVariant("en", out var fb1);
        Assert.Equal("zh-Hans", zhOnly?.Locale);
        Assert.True(fb1);

        var zhHant = MakeTopic("en", "zh-Hans").ResolveVariant("zh-Hant", out var fb2);
        Assert.Equal("zh-Hans", zhHant?.Locale);
        Assert.True(fb2);

        var secondary = MakeTopic("ja", "zh-Hans").ResolveVariant("en", out var fb3, secondaryLocale: "zh-Hans");
        Assert.Equal("zh-Hans", secondary?.Locale);
        Assert.True(fb3);

        var unknown = MakeTopic("ja", "fr", "de").ResolveVariant("en", out var fb4);
        Assert.Equal("de", unknown?.Locale);
        Assert.True(fb4);
    }

    [Fact]
    public void KnowledgeCatalog_DefersScanUntilAccessed_AndScansEachSourceAtMostOnce()
    {
        using var catalog = new KnowledgeCatalog();
        var hostSource = new CountingKnowledgeSource(HostContract.WorkbenchOwner, "Noqaro", isHost: true);
        var extSource = new CountingKnowledgeSource(GitExtOwner, "Git", isHost: false);

        catalog.RegisterSource(hostSource);
        catalog.RegisterSource(extSource);

        Assert.Equal(0, hostSource.ScanCount);
        Assert.Equal(0, extSource.ScanCount);

        var snapshot = catalog.Current;
        Assert.Equal(2, snapshot.Topics.Count);
        Assert.Equal(1, hostSource.ScanCount);
        Assert.Equal(1, extSource.ScanCount);

        var secondExt = new ExtensionId("demo.extra");
        var extraSource = new CountingKnowledgeSource(secondExt, "Extra", isHost: false);
        catalog.RegisterSource(extraSource);

        Assert.Equal(3, catalog.Current.Topics.Count);
        Assert.Equal(1, hostSource.ScanCount);
        Assert.Equal(1, extSource.ScanCount);
        Assert.Equal(1, extraSource.ScanCount);
    }

    private sealed class CountingKnowledgeSource(ExtensionId owner, string displayName, bool isHost) : IKnowledgeContentSource
    {
        public int ScanCount { get; private set; }
        public ExtensionId Owner => owner;
        public string OwnerDisplayName => displayName;
        public string? OwnerVersion => "1.0.0";
        public bool IsHostOwner => isHost;

        public IReadOnlyList<KnowledgeTopicRecord> ScanTopics()
        {
            ScanCount++;
            var variants = new Dictionary<string, KnowledgeTopicVariant>(StringComparer.OrdinalIgnoreCase)
            {
                ["en"] = new("en", "index.md", KnowledgeFrontMatterParser.Parse($"# {displayName}\n\nBody", "index")),
            };
            return
            [
                new KnowledgeTopicRecord(
                    new KnowledgeTopicId(owner, "index"),
                    owner,
                    displayName,
                    OwnerVersion,
                    isHost,
                    System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(variants, StringComparer.OrdinalIgnoreCase)),
            ];
        }

        public Stream? TryOpenAsset(string relativeAssetPath) => null;
    }
}
