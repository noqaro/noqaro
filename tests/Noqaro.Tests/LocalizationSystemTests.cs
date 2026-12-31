using System.Globalization;
using Linguini.Syntax.Ast;
using Linguini.Syntax.Parser;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Localization;
using Noqaro.Workbench.Shell.Chrome;
using R3;
using Xunit;
using Zio;

namespace Noqaro.Tests;

public sealed class LocalizationSystemTests
{
    [Fact]
    public void LocalePreference_Equality_IsCaseInsensitive_And_UnknownFallsBackToEn()
    {
        Assert.Equal(new LocalePreference("zh-hans"), new LocalePreference("ZH-HANS"));
        Assert.Equal(new LocalePreference("zh-hans").GetHashCode(), new LocalePreference("ZH-HANS").GetHashCode());

        Assert.Equal(["en", "en-US"], SupportedLanguages.ResolveRequestedChain("en-GB"));
        Assert.Equal(["en", "en-US"], SupportedLanguages.ResolveRequestedChain("fr-FR"));
        Assert.Equal(["zh-Hant", "zh-TW", "zh-HK", "zh-Hans", "zh-CN", "en", "en-US"], SupportedLanguages.ResolveRequestedChain("zh-TW"));
        Assert.Equal(["zh-Hans", "zh-CN", "en", "en-US"], SupportedLanguages.ResolveRequestedChain("zh-CN"));
    }

    [Fact]
    public async Task LocalizationService_Batching_EmitCurrent_ExceptionIsolation_ZeroBoxingFluentArg_And_AttributeFallback()
    {
        var settings = new InMemoryLanguageSettings(new LocalePreference("en"));
        using var l10n = new LocalizationService(NullLogger<LocalizationService>.Instance);
        using var prefSub = l10n.BindPreference(settings.Observe(AppearanceSettings.Language));

        var immediateCalls = 0;
        using var subImmediate = l10n.Subscribe(_ => immediateCalls++, emitCurrent: true);
        Assert.Equal(1, immediateCalls);

        var notifications = 0;
        using var throwingSub = l10n.Subscribe(_ => throw new InvalidOperationException("boom"), emitCurrent: false);
        using var healthySub = l10n.Subscribe(_ => notifications++, emitCurrent: false);

        var extId = new ExtensionId("acme.ext");
        using (l10n.BeginBatchUpdate())
        {
            l10n.MountResources(extId, new Dictionary<string, string>
            {
                ["en"] = """
                    item = Item { $count } at { $path }
                        .hint = English hint
                    """,
                ["zh-Hans"] = """
                    item = 项目 { $count } 位于 { $path }
                    """
            });
            await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"), TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, notifications);

        var scoped = l10n.CreateScoped(extId);
        var itemKey = new LocalizationKey("item");
        var itemHintKey = new LocalizationKey("item.hint");
        Assert.Equal("项目 3 位于 /docs/readme.md", scoped.Format(itemKey, ("count", 3), ("path", (UPath)"/docs/readme.md")));
        Assert.Equal("English hint", scoped[itemHintKey]);

        Assert.Equal("English hint", l10n[new ScopedLocalizationKey(extId, itemHintKey)]);
        Assert.False(l10n.TryFormat(itemHintKey, [], out _));
    }

    [Fact]
    public void FluentArg_DateTimeExtremes_And_LocalizationKeyValueSemantics_AreSafe()
    {
        FluentArg minUnspecified = default(DateTime);
        FluentArg minUtc = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        FluentArg maxUnspecified = DateTime.MaxValue;
        Assert.Equal(FluentArg.ArgKind.DateTimeOffset, minUnspecified.Kind);
        Assert.Equal(FluentArg.ArgKind.DateTimeOffset, minUtc.Kind);
        Assert.Equal(FluentArg.ArgKind.DateTimeOffset, maxUnspecified.Kind);

        Assert.False(default(LocalizationKey).IsInitialized);
        Assert.True(LocalizationKey.TryCreate("menu-file", out var validKey));
        Assert.True(validKey.IsInitialized);
        Assert.Equal("menu-file", validKey.Value);
        Assert.False(LocalizationKey.TryCreate("noqaro.workbench/menu-file", out _));
    }

    [Fact]
    public async Task LocalizationService_EmitsActiveLocaleFeed_And_NotifiesLocaleSubscribers()
    {
        var settings = new InMemoryLanguageSettings(new LocalePreference("en"));
        using var l10n = new LocalizationService(NullLogger<LocalizationService>.Instance);
        using var prefSub = l10n.BindPreference(settings.Observe(AppearanceSettings.Language));

        var observedLocales = new List<string>();
        using var sub = l10n.Subscribe(observedLocales.Add, emitCurrent: false);

        var notifications = 0;
        using var localeSub = l10n.Locale.Skip(1).Subscribe(_ => notifications++);

        l10n.MountResources(new ExtensionId("acme.ext"), new Dictionary<string, string>
        {
            ["en"] = "title = Hello",
            ["zh-Hans"] = "title = 你好"
        });

        Assert.Equal(["en"], observedLocales);
        Assert.Equal("en", l10n.Current);

        observedLocales.Clear();
        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"), TestContext.Current.CancellationToken);

        Assert.Equal(["zh-Hans"], observedLocales);
        Assert.Equal("zh-Hans", l10n.Current);
        Assert.True(notifications >= 1);
    }

    [Fact]
    public async Task LocalizationService_FormatsDateTimeOffsetUsingActiveLocaleCulture()
    {
        var settings = new InMemoryLanguageSettings(new LocalePreference("en"));
        using var l10n = new LocalizationService(NullLogger<LocalizationService>.Instance);
        using var prefSub = l10n.BindPreference(settings.Observe(AppearanceSettings.Language));

        var extId = new ExtensionId("acme.time");
        l10n.MountResources(extId, new Dictionary<string, string>
        {
            ["en"] = "updated = Updated { $ts }",
            ["zh-Hans"] = "updated = 更新于 { $ts }"
        });

        var instant = new DateTimeOffset(2026, 12, 24, 15, 45, 0, TimeSpan.Zero);
        var expectedEn = $"Updated {instant.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("en-US"))}";
        var scoped = l10n.CreateScoped(extId);
        var updatedKey = new LocalizationKey("updated");
        var cultureChanges = new List<string>();
        using var cultureSub = scoped.Culture.Skip(1).Subscribe(c => cultureChanges.Add(c.Name));
        Assert.Equal(expectedEn, scoped.Format(updatedKey, ("ts", instant)));
        Assert.Equal("en-US", scoped.Culture.CurrentValue.Name);

        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"), TestContext.Current.CancellationToken);
        var expectedZh = $"更新于 {instant.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("zh-CN"))}";
        Assert.Equal(expectedZh, scoped.Format(updatedKey, ("ts", instant)));
        Assert.Equal("zh-CN", scoped.Culture.CurrentValue.Name);
        Assert.Contains("zh-CN", cultureChanges);
    }

    [Fact]
    public void WorkbenchLocales_AllThreeLocales_HaveZeroParseErrors_ShortKeysOnly_And_ExactKeyParity()
    {
        var map = WorkbenchLocales.LoadEmbeddedFtlMap(Noqaro.Tests.Common.TestProduct.Default);
        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey("en"));
        Assert.True(map.ContainsKey("zh-Hans"));
        Assert.True(map.ContainsKey("zh-Hant"));

        var keysByLocale = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (locale, ftl) in map)
        {
            var resource = LinguiniParser.FromFragment(ftl, $"{locale}.ftl", enableExperimental: false).Parse();
            Assert.Empty(resource.Errors);

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in resource.Entries)
            {
                if (entry is AstMessage message)
                {
                    var id = message.GetId();
                    Assert.True(LocalizationKeyGrammar.ValidateEntryId(id, out var reason), $"{locale}: {reason}");
                    keys.Add(id);
                    foreach (var attr in message.Attributes)
                        keys.Add($"{id}.{attr.Id.Name}");
                }
                else if (entry is AstTerm term)
                {
                    var id = term.GetId();
                    Assert.True(LocalizationKeyGrammar.ValidateEntryId(id, out var reason), $"{locale}: {reason}");
                    keys.Add($"-{id}");
                }
            }

            keysByLocale[locale] = keys;
        }

        var baseline = keysByLocale["en"];
        foreach (var locale in new[] { "zh-Hans", "zh-Hant" })
        {
            var missing = baseline.Except(keysByLocale[locale]).ToArray();
            var extra = keysByLocale[locale].Except(baseline).ToArray();
            Assert.True(missing.Length == 0, $"{locale} is missing keys: {string.Join(", ", missing)}");
            Assert.True(extra.Length == 0, $"{locale} has extra keys: {string.Join(", ", extra)}");
        }
    }

    private sealed class InMemoryLanguageSettings(LocalePreference initial) : ISettings
    {
        private readonly ReactiveProperty<LocalePreference> _language = new(initial);

        public T Get<T>(Setting<T> setting) where T : notnull =>
            Equals(setting, AppearanceSettings.Language)
                ? (T)(object)_language.CurrentValue
                : setting.DefaultValue;

        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull
        {
            if (Equals(setting, AppearanceSettings.Language) && value is LocalePreference pref)
                _language.Value = pref;

            return Task.CompletedTask;
        }

        public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull =>
            SetAsync(setting, setting.DefaultValue, cancellationToken);

        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull =>
            Equals(setting, AppearanceSettings.Language)
                ? (ReadOnlyReactiveProperty<T>)(object)_language
                : new ReactiveProperty<T>(setting.DefaultValue);
    }
}
