using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CsCheck;
using Noqaro.Extensibility;
using Noqaro.Jewel;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.FileAssociations;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Workspace;
using R3;
using Xunit;
using Zio;

namespace Noqaro.Tests;

public sealed class FileAssociationsAndGlobTests
{
    private static readonly Setting<ImmutableArray<EditorAssociationRule>> RulesSetting =
        new(HostContract.WorkbenchOwner, "document.associations", []);

    [Fact]
    public void DocumentGlob_PropertyBased_SpecificityHierarchy_RootFallback_AndValidationInvariants()
    {
        var identGen = Gen.Char['a', 'z'].Array[2, 6].Select(static chars => new string(chars));

        identGen.Select(identGen, identGen, static (dir, stem, ext) => (dir, stem, ext)).Sample(t =>
        {
            var exactPath = $"{t.dir}/{t.stem}.{t.ext}";
            var exactFile = $"{t.stem}.{t.ext}";
            var scopedGlob = $"{t.dir}/**/*.{t.ext}";
            var extGlob = $"*.{t.ext}";
            var nameGlob = $"*{t.stem}*";
            var catchAll = "**/*";

            var sExactPath = new DocumentGlob(exactPath).Specificity;
            var sExactFile = new DocumentGlob(exactFile).Specificity;
            var sScopedGlob = new DocumentGlob(scopedGlob).Specificity;
            var sExtGlob = new DocumentGlob(extGlob).Specificity;
            var sNameGlob = new DocumentGlob(nameGlob).Specificity;
            var sCatchAll = new DocumentGlob(catchAll).Specificity;

            Assert.True(sExactPath > sExactFile);
            Assert.True(sExactFile > sScopedGlob);
            Assert.True(sScopedGlob > sExtGlob);
            Assert.True(sExtGlob > sNameGlob);
            Assert.True(sNameGlob > sCatchAll);

            // Leading **/ glob matches both root-level files and arbitrarily nested workspace paths without re-parsing
            var recursiveExtGlob = new DocumentGlob($"**/*.{t.ext}");
            Assert.True(recursiveExtGlob.Matches(new UPath($"/{t.stem}.{t.ext}"), new UPath($"{t.stem}.{t.ext}")));
            Assert.True(recursiveExtGlob.Matches(new UPath($"/a/{t.dir}/{t.stem}.{t.ext}"), new UPath($"a/{t.dir}/{t.stem}.{t.ext}")));
            Assert.True(recursiveExtGlob.MatchesSamplePath($"{t.stem}.{t.ext}"));
            Assert.True(recursiveExtGlob.MatchesSamplePath($"{t.dir}/sub/{t.stem}.{t.ext}"));

            // Invalid segment/character patterns always reject cleanly
            string[] invalidPatterns =
            [
                "",
                "   ",
                $@"{t.dir}\{t.stem}.{t.ext}",
                $"C:/{t.stem}.{t.ext}",
                $"/{t.stem}.{t.ext}",
                $"{t.dir}//*.{t.ext}",
                $"../{t.stem}.{t.ext}",
                $"./{t.stem}.{t.ext}",
                $"{t.dir}/../{t.stem}.{t.ext}",
                $"{t.stem}\0.{t.ext}"
            ];

            foreach (var bad in invalidPatterns)
            {
                Assert.False(DocumentGlob.IsValid(bad));
                Assert.False(DocumentGlob.TryCreate(bad, out _));
                Assert.Throws<ArgumentException>(() => new DocumentGlob(bad));
                Assert.Throws<ArgumentException>(() =>
                    new EditorAssociationDescriptor(new EditorId("acme.ext/ed"), bad, ContributionOrigin.BuiltIn()));
            }
        });
    }

    private closed record RuleEditOp
    {
        public sealed record Set(string Pattern, int EditorSlot) : RuleEditOp;
        public sealed record Rename(string FromPattern, string ToPattern, int EditorSlot) : RuleEditOp;
        public sealed record Remove(string Pattern) : RuleEditOp;
        public sealed record InjectDirtyRaw(string PatternA, string PatternB, int EditorSlot) : RuleEditOp;
        public sealed record ResetAll : RuleEditOp;
    }

    [Fact]
    public void EditorAssociations_PropertyBased_EditSequencesPreserveUniquenessTrimmingAndSpecificityOrder()
    {
        string[] candidatePatterns =
        [
            "*.md",
            " *.md ",
            "*.MD",
            "docs/**/*.md",
            " docs/**/*.md ",
            "README.md",
            "*.json",
            "config/*.json"
        ];

        EditorId[] editors =
        [
            new("acme.alpha/ed"),
            new("acme.beta/ed"),
            new("noqaro.workbench/text")
        ];

        var patGen = Gen.Int[0, candidatePatterns.Length - 1].Select(i => candidatePatterns[i]);
        var slotGen = Gen.Int[0, editors.Length - 1];

        var opGen = Gen.OneOf<RuleEditOp>(
            patGen.Select(slotGen, static (p, s) => (RuleEditOp)new RuleEditOp.Set(p, s)),
            patGen.Select(patGen, slotGen, static (from, to, s) => (RuleEditOp)new RuleEditOp.Rename(from, to, s)),
            patGen.Select(static p => (RuleEditOp)new RuleEditOp.Remove(p)),
            patGen.Select(patGen, slotGen, static (a, b, s) => (RuleEditOp)new RuleEditOp.InjectDirtyRaw(a, b, s)),
            Gen.Const<RuleEditOp>(new RuleEditOp.ResetAll()));

        var comparer = StringComparer.FromComparison(DocumentGlob.PathComparison);

        opGen.Array[1, 35].Sample(ops =>
        {
            var settings = new InMemorySettings();
            var associations = new EditorAssociations(settings, RulesSetting);

            foreach (var op in ops)
            {
                switch (op)
                {
                    case RuleEditOp.Set(var pat, var slot):
                        associations.ApplyAsync(new SetEditorAssociation(new EditorAssociationRule(pat, editors[slot])))
                            .GetAwaiter().GetResult();
                        break;

                    case RuleEditOp.Rename(var from, var to, var slot):
                        associations.ApplyAsync(new RenameEditorAssociation(from, new EditorAssociationRule(to, editors[slot])))
                            .GetAwaiter().GetResult();
                        break;

                    case RuleEditOp.Remove(var pat):
                        associations.ApplyAsync(new RemoveEditorAssociation(pat))
                            .GetAwaiter().GetResult();
                        break;

                    case RuleEditOp.InjectDirtyRaw(var a, var b, var slot):
                        var current = settings.Get(RulesSetting);
                        var dirty = current
                            .Add(new EditorAssociationRule(a, editors[slot]))
                            .Add(new EditorAssociationRule(b, editors[(slot + 1) % editors.Length]));
                        settings.SetAsync(RulesSetting, dirty).GetAwaiter().GetResult();
                        break;

                    case RuleEditOp.ResetAll:
                        associations.ApplyAsync(ResetAllEditorAssociations.Instance)
                            .GetAwaiter().GetResult();
                        break;
                }

                var rules = associations.Rules;
                var seen = new HashSet<string>(comparer);
                foreach (var rule in rules)
                {
                    Assert.Equal(rule.Pattern.Trim(), rule.Pattern);
                    Assert.True(seen.Add(rule.Pattern), $"Duplicate pattern '{rule.Pattern}' found in deduplicated rules.");
                }

                var sampleMatches = associations.MatchSamplePath("docs/README.md").ToArray();
                for (var i = 1; i < sampleMatches.Length; i++)
                {
                    var prevSpec = DocumentGlob.GetSpecificity(sampleMatches[i - 1].Pattern);
                    var currSpec = DocumentGlob.GetSpecificity(sampleMatches[i].Pattern);
                    Assert.True(prevSpec >= currSpec);
                }
            }
        });
    }

    [Fact]
    public void ContributionOrigin_NeverLeaksHostSentinel_AndFormatsExtensionSubtitlesCleanly()
    {
        var loc = PassThroughLocalization.Instance;
        var builtIn = ContributionOrigin.BuiltIn();
        Assert.True(builtIn.IsBuiltIn);
        Assert.Null(builtIn.FormatProviderSubtitle(loc));
        Assert.Equal("builtin-label", builtIn.FormatDisplayName(loc, new LocalizationKey("builtin-label")));

        var extOwner = new ExtensionId("acme.markdown");
        var ext = ContributionOrigin.Extension(extOwner, new LocalizationKey("acme-markdown"));
        Assert.False(ext.IsBuiltIn);
        Assert.Equal("acme-markdown", ext.FormatProviderSubtitle(loc));
        Assert.Equal("acme-markdown", ext.FormatDisplayName(loc, new LocalizationKey("builtin-label")));
    }

    [Fact]
    public async Task FileAssociationsViewModel_RedundantOverrideReduction_UnavailableCleanup_ReferenceStability_AndFilters()
    {
        var builtInOwner = HostContract.WorkbenchOwner;
        var builtInModel = new DocumentModelId("noqaro.workbench/text");
        var builtInEditor = new EditorId("noqaro.workbench/text");

        var extAOwner = new ExtensionId("acme.md");
        var extAModel = new DocumentModelId("acme.md/doc");
        var extAEditor = new EditorId("acme.md/preview");

        var extBOwner = new ExtensionId("beta.mind");
        var extBModel = new DocumentModelId("beta.mind/doc");
        var extBEditor = new EditorId("beta.mind/canvas");

        using var registry = new ContributionRegistry();
        registry.MountAll(
        [
            CreateContributionSet(builtInOwner, builtInModel, builtInEditor, "editor-text", ContributionOrigin.BuiltIn(builtInOwner), ["*.txt", "*.md"]),
            CreateContributionSet(extAOwner, extAModel, extAEditor, "markdown-preview", ContributionOrigin.Extension(extAOwner, new LocalizationKey("acme-markdown")), ["*.md"]),
            CreateContributionSet(extBOwner, extBModel, extBEditor, "mindmap-canvas", ContributionOrigin.Extension(extBOwner, new LocalizationKey("beta-mindmap")), ["*.md", "*.mind"])
        ]);

        var settings = new InMemorySettings();
        var associations = new EditorAssociations(settings, RulesSetting);
        var resolver = new EditorResolver(registry, associations, new WorkspaceAccessPolicy());

        using var vm = new FileAssociationsViewModel(
            associations,
            resolver,
            PassThroughLocalization.Instance,
            registry,
            ImmediateUiDispatcher.Instance);

        // Built-in *.txt row preserves reference across unrelated edits (CollectionSync.Reconcile + row cache)
        var txtRowBefore = vm.FlatRows.Single(static r => r.Pattern == "*.txt");
        Assert.IsType<DefaultPatternAssociation>(txtRowBefore.Entry.State.Value);
        Assert.Equal("—", txtRowBefore.SourceSummary);

        // Overriding *.txt to Markdown Preview creates Modified rule; switching back to sole default Text Editor removes redundant rule!
        vm.SelectedFlatRow = txtRowBefore;
        vm.Inspector.SelectedAssignedEditor = vm.Inspector.FilteredEditorPickerItems.Single(i => i.EditorId == extAEditor);
        Assert.Single(associations.Rules, r => r.Pattern == "*.txt" && r.EditorId == extAEditor);
        Assert.IsType<ModifiedPatternAssociation>(txtRowBefore.Entry.State.Value);

        vm.Inspector.SelectedAssignedEditor = vm.Inspector.FilteredEditorPickerItems.Single(i => i.EditorId == builtInEditor);
        Assert.Empty(associations.Rules);
        Assert.Same(txtRowBefore, vm.FlatRows.Single(static r => r.Pattern == "*.txt"));
        Assert.IsType<DefaultPatternAssociation>(txtRowBefore.Entry.State.Value);

        // User creates custom rule *.custom -> Beta MindMap, then Beta MindMap extension is unmounted -> Unavailable state!
        vm.StartCreateCommand.Execute(null);
        vm.Inspector.NewPatternText = "*.custom";
        vm.Inspector.NewSelectedEditor = vm.Inspector.FilteredEditorPickerItems.Single(i => i.EditorId == extBEditor);
        await vm.Inspector.CommitCreateCommand.ExecuteAsync(null);

        Assert.Contains(vm.FlatRows, static r => r.Pattern == "*.custom" && r.Entry.State.Value is CustomPatternAssociation);

        // Duplicate rename onto *.txt is blocked with Error outline
        vm.Inspector.EditCustomPatternText = "*.txt";
        Assert.Equal(OutlineKind.Error, vm.Inspector.EditPatternOutline);
        Assert.False(await vm.Inspector.CommitCustomPatternRenameAsync());
        vm.Inspector.RevertCustomPatternRename();

        // Unmount Beta MindMap: *.md is no longer tied (Acme Markdown becomes sole extension winner over built-in!),
        // and *.custom becomes Unavailable with CanRemove = true
        registry.Unmount(extBOwner);

        var mdAfterUnmount = vm.FlatRows.Single(static r => r.Pattern == "*.md");
        var mdDefault = Assert.IsType<DefaultPatternAssociation>(mdAfterUnmount.Entry.State.Value);
        Assert.Equal(extAEditor, mdDefault.Editor.EditorId);

        var customUnavailable = vm.FlatRows.Single(static r => r.Pattern == "*.custom");
        Assert.True(customUnavailable.Entry.IsUnavailable);
        Assert.True(customUnavailable.Entry.CanRemove);
        Assert.False(customUnavailable.Entry.CanReset);

        // Grouped view includes the Unavailable warning group
        vm.SetGroupedByEditorCommand.Execute(null);
        Assert.Contains(vm.GroupNodes, static g => g.IsWarningTitle && g.Children.Any(c => c.Title == "*.custom"));

        // Removing unavailable custom rule cleans it up completely
        vm.SetFlatModeCommand.Execute(null);
        vm.SelectedFlatRow = customUnavailable;
        await vm.Inspector.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.DoesNotContain(vm.FlatRows, static r => r.Pattern == "*.custom");
        Assert.Empty(associations.Rules);

        // Source filter isolates Acme Markdown patterns; PathTester LocateRule auto-clears filter to reveal *.txt
        vm.SelectedSourceFilter = vm.SourceFilterOptions.Single(o => o.Value == AssociationSourceFilter.Extension(extAOwner));
        Assert.DoesNotContain(vm.FlatRows, static r => r.Pattern == "*.txt");

        vm.PathTester.TestPathText = "notes/todo.txt";
        Assert.True(vm.PathTester.ShowMatched);
        Assert.Equal("*.txt", vm.PathTester.MatchedPattern);
        vm.PathTester.LocateRuleCommand.Execute(null);
        Assert.False(vm.HasActiveFilters);
        Assert.Equal("*.txt", vm.SelectedFlatRow?.Pattern);

        // Unmatched path suggests *.toml and QuickCreate enters creation mode pre-populated with *.toml
        vm.PathTester.TestPathText = "config/settings.toml";
        Assert.True(vm.PathTester.ShowUnmatched);
        Assert.Equal("*.toml", vm.PathTester.SuggestedPattern);
        vm.PathTester.QuickCreateCommand.Execute(null);
        Assert.True(vm.Inspector.IsCreatingNew);
        Assert.Equal("*.toml", vm.Inspector.NewPatternText);
    }

    private static ExtensionContributionSet CreateContributionSet(
        ExtensionId owner,
        DocumentModelId modelId,
        EditorId editorId,
        string editorName,
        ContributionOrigin origin,
        string[] patterns) =>
        new(
            owner,
            Commands: [],
            ToolWindows: [],
            Settings: [],
            SettingsPages: [],
            Documents: [],
            Associations: [.. patterns.Select(p => new EditorAssociationDescriptor(editorId, p, origin))],
            Editors:
            [
                new EditorContributionItem(
                    new EditorDescriptor(modelId, editorId, new ScopedLocalizationKey(owner, "doc"), new ScopedLocalizationKey(owner, editorName), origin, CanCreateNew: true),
                    typeof(object))
            ],
            Diagnostics: []);

    private sealed class InMemorySettings : ISettings
    {
        private readonly Dictionary<SettingId, object?> _values = [];
        private readonly Dictionary<SettingId, object> _properties = [];

        public T Get<T>(Setting<T> setting) where T : notnull =>
            _values.TryGetValue(setting.Id, out var val) ? (T)val! : setting.DefaultValue;

        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull
        {
            _values[setting.Id] = value;
            if (_properties.TryGetValue(setting.Id, out var prop) && prop is ReactiveProperty<T> typed)
                typed.Value = value;
            return Task.CompletedTask;
        }

        public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull =>
            SetAsync(setting, setting.DefaultValue);

        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull
        {
            if (_properties.TryGetValue(setting.Id, out var existing) && existing is ReactiveProperty<T> typed)
                return typed;

            var prop = new ReactiveProperty<T>(Get(setting));
            _properties[setting.Id] = prop;
            return prop;
        }
    }

    private sealed class PassThroughLocalization : ILocalization
    {
        private readonly ReactiveProperty<CultureInfo> _culture = new(CultureInfo.GetCultureInfo("en-US"));
        public static PassThroughLocalization Instance { get; } = new();
        public ReadOnlyReactiveProperty<CultureInfo> Culture => _culture;
        public string this[LocalizationKey key] => key.Value;
        public string Format(LocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) => key.Value;

        public bool TryFormat(
            LocalizationKey key,
            ReadOnlySpan<(string Name, FluentArg Value)> args,
            [NotNullWhen(true)] out string? result)
        {
            result = key.Value;
            return true;
        }
    }
}
