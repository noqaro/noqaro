using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Chrome;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Shell.Localization;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.ToolWindows;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class WorkbenchLocalizationE2ETests
{
    [Fact]
    public void LocalizationKeyGrammar_EnforcesPureModuleLocalShortKeys()
    {
        Assert.True(LocalizationKeyGrammar.ValidateEntryId("hello-xxx", out _));
        Assert.True(LocalizationKeyGrammar.ValidateEntryId("greeting2", out _));
        Assert.True(LocalizationKeyGrammar.ValidateEntryId("brand", out _));

        Assert.False(LocalizationKeyGrammar.ValidateEntryId("acme-host_hello-xxx", out _));
        Assert.False(LocalizationKeyGrammar.ValidateEntryId("hello_xxx", out _));
        Assert.False(LocalizationKeyGrammar.ValidateEntryId("acme.host/hello", out _));
        Assert.False(LocalizationKeyGrammar.ValidateEntryId("-bad", out _));
        Assert.False(LocalizationKeyGrammar.ValidateEntryId("bad-", out _));
        Assert.False(LocalizationKeyGrammar.ValidateEntryId("BadCase", out _));

        Assert.True(LocalizationKeyGrammar.IsValidLookupKey("hello-xxx"));
        Assert.True(LocalizationKeyGrammar.IsValidLookupKey("menu-file"));
        Assert.True(LocalizationKeyGrammar.IsValidLookupKey("cmd-open.description"));

        Assert.False(LocalizationKeyGrammar.IsValidLookupKey("Open Folder"));
        Assert.False(LocalizationKeyGrammar.IsValidLookupKey("foo_bar"));
        Assert.False(LocalizationKeyGrammar.IsValidLookupKey("noqaro-workbench_menu-file"));
        Assert.False(LocalizationKeyGrammar.IsValidLookupKey("noqaro.workbench/menu-file"));
        Assert.False(LocalizationKeyGrammar.IsValidLookupKey("cmd."));
    }

    [Fact]
    public async Task L10nGenerator_EmitsStronglyTypedKeysAndFormatters_AndFailsOnDesync()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"noqaro-l10n-gen-{Guid.NewGuid():N}");
        try
        {
            const string typedL10nSource = """
                using CommunityToolkit.Mvvm.Input;
                using Noqaro.Extensibility;

                namespace Acme.TypedL10n;

                [Extension("acme.typed", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
                public sealed class TypedExtension : NoqaroExtension
                {
                    public override void Configure(IExtensionApplicationBuilder builder)
                    {
                        builder.Commands.Add<GreetCommands>(commands =>
                        {
                            commands.Add("greet", static c => c.GreetCommand, new()
                            {
                                Title = L10n.CmdGreet,
                                Description = L10n.CmdGreetDescription
                            });
                        });
                    }
                }

                public sealed partial class GreetCommands(ILocalization localization)
                {
                    [RelayCommand]
                    private void Greet()
                    {
                        _ = localization.Greeting("Noqaro", 2);
                        _ = localization.AttrOnlyTooltip;
                    }
                }
                """;

            var validResult = await ExtensionTestCompiler.CompileAsync(
                "Acme.TypedL10n",
                typedL10nSource,
                Path.Combine(tempRoot, "valid"),
                extraFiles: new Dictionary<string, string>
                {
                    ["locales/en-US.ftl"] = """
                        ext-name = Acme Typed
                        cmd-greet = Greet
                            .description = Sends a greeting
                        greeting = Hello { $name } #{ $count }
                        attr-only =
                            .tooltip = Attribute-only tooltip
                        """,
                    ["locales/zh-CN.ftl"] = """
                        ext-name = Acme 类型化
                        cmd-greet = 问候
                            .description = 发送问候
                        greeting = 你好 { $name } #{ $count }
                        attr-only =
                            .tooltip = 纯属性提示
                        """
                },
                ct: ct);

            Assert.True(validResult.Succeeded, string.Join(Environment.NewLine, validResult.CompilationDiagnostics));

            // Pure attribute-only message must NOT emit a broken main key L10n.AttrOnly
            var brokenAttrMainSource = typedL10nSource.Replace("_ = localization.AttrOnlyTooltip;", "_ = L10n.AttrOnly;");
            var attrMainResult = await ExtensionTestCompiler.CompileAsync(
                "Acme.TypedL10n",
                brokenAttrMainSource,
                Path.Combine(tempRoot, "attr-main"),
                extraFiles: new Dictionary<string, string>
                {
                    ["locales/en-US.ftl"] = """
                        ext-name = Acme Typed
                        cmd-greet = Greet
                            .description = Sends a greeting
                        greeting = Hello { $name } #{ $count }
                        attr-only =
                            .tooltip = Attribute-only tooltip
                        """
                },
                ct: ct);
            Assert.False(attrMainResult.Succeeded);

            // Desync check: removing a variable from en-US.ftl breaks compilation immediately
            var desyncResult = await ExtensionTestCompiler.CompileAsync(
                "Acme.TypedL10n",
                typedL10nSource,
                Path.Combine(tempRoot, "desync"),
                extraFiles: new Dictionary<string, string>
                {
                    ["locales/en-US.ftl"] = """
                        ext-name = Acme Typed
                        cmd-greet = Greet
                            .description = Sends a greeting
                        greeting = Hello { $name }
                        """
                },
                ct: ct);

            Assert.False(desyncResult.Succeeded);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    [AvaloniaFact]
    public async Task Localization_ModuleIsolation_AssemblyScopedAxaml_FallbackChain_And_LiveSwitch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var settings = wb.Get<SettingsService>();
        var l10n = wb.Get<LocalizationService>();
        var app = Avalonia.Application.Current!;
        var provider = new FluentResourceProvider(l10n);
        app.Resources.MergedDictionaries.Add(provider);
        using var sub = l10n.Subscribe(_ => Dispatcher.UIThread.Post(() => provider.NotifyLocaleChanged()), emitCurrent: false);

        try
        {
            // Mount two independent extensions that define identically named short keys (-brand, common-cancel, hello-xxx)
            // without colliding with each other or with the host's own -brand / common-cancel!
            var alphaId = new ExtensionId("acme.alpha");
            l10n.MountResources(alphaId, new Dictionary<string, string>
            {
                ["en-US"] = """
                    -brand = Alpha Suite
                    common-cancel = Abort Alpha
                    hello-xxx = Hello from { -brand }
                        .cancel = { common-cancel }
                    only-en = English fallback only
                    illegal_underscore = REJECTED
                    """,
                ["zh-CN"] = """
                    -brand = Alpha 套件
                    common-cancel = 中止 Alpha
                    hello-xxx = 来自 { -brand } 的问候
                        .cancel = { common-cancel }
                    only-cn = 仅简体中文
                    """,
                ["zh-TW"] = """
                    only-tw = 僅台灣繁體
                    """
            }, assemblyName: "Acme.Alpha");

            var betaId = new ExtensionId("acme.beta");
            l10n.MountResources(betaId, new Dictionary<string, string>
            {
                ["en-US"] = """
                    -brand = Beta Tools
                    common-cancel = Dismiss Beta
                    """
            }, assemblyName: "Acme.Beta");

            var alphaL10n = l10n.CreateScoped(alphaId);
            var betaL10n = l10n.CreateScoped(betaId);

            // 1. Supported languages list & display names
            Assert.Collection(
                l10n.SupportedLanguages,
                l => { Assert.Equal("zh-Hans", l.Code); Assert.Equal("中文 (简体)", l.DisplayName); },
                l => { Assert.Equal("zh-Hant", l.Code); Assert.Equal("中文 (繁體)", l.DisplayName); },
                l => { Assert.Equal("en", l.Code); Assert.Equal("English", l.DisplayName); });

            var cancelKey = new LocalizationKey("common-cancel");
            var helloKey = new LocalizationKey("hello-xxx");
            var helloCancelKey = new LocalizationKey("hello-xxx.cancel");
            var menuFileKey = new LocalizationKey("menu-file");
            var onlyTwKey = new LocalizationKey("only-tw");
            var onlyCnKey = new LocalizationKey("only-cn");
            var onlyEnKey = new LocalizationKey("only-en");

            // 2. Switch to zh-Hant: verifies zh-Hant -> zh-TW -> zh-HK -> zh-Hans -> zh-CN -> en-US fallback chain and 100% module isolation
            await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hant"));
            wb.RunJobs();
            Assert.Equal("zh-Hant", l10n.Current);
            Assert.Equal("取消", l10n[cancelKey]);                        // Host bundle untouched by extensions
            Assert.Equal("中止 Alpha", alphaL10n[cancelKey]);             // Alpha bundle isolated
            Assert.Equal("Dismiss Beta", betaL10n[cancelKey]);            // Beta falls back to its own en-US
            Assert.False(alphaL10n.TryFormat(menuFileKey, [], out _));    // Scoped extension cannot read host keys
            Assert.Equal("僅台灣繁體", alphaL10n[onlyTwKey]);              // zh-Hant -> zh-TW
            Assert.Equal("仅简体中文", alphaL10n[onlyCnKey]);              // -> zh-CN
            Assert.Equal("English fallback only", alphaL10n[onlyEnKey]);  // -> en-US

            // 3. Switch to zh-Hans: verify assembly-scoped AXAML resource resolution for both Host and Extensions (including plugin zh-CN fallback)
            await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"));
            wb.RunJobs();
            Assert.Equal("来自 Alpha 套件 的问候", alphaL10n[helloKey]);
            Assert.Equal("中止 Alpha", alphaL10n[helloCancelKey]);

            var hostAsm = typeof(WorkbenchLocales).Assembly.GetName().Name;
            Assert.True(provider.TryGetResource(new LocalizedResourceKey(hostAsm, "common-save"), null, out var resSave));
            Assert.Equal("保存", resSave);
            Assert.True(provider.TryGetResource(new LocalizedResourceKey("Acme.Alpha", "common-cancel"), null, out var resAlphaCancel));
            Assert.Equal("中止 Alpha", resAlphaCancel);
            Assert.True(provider.TryGetResource(new LocalizedResourceKey("Acme.Beta", "common-cancel"), null, out var resBetaCancel));
            Assert.Equal("Dismiss Beta", resBetaCancel);
            // Unknown assembly does not leak host keys; falls back to key name
            Assert.True(provider.TryGetResource(new LocalizedResourceKey("Unknown.Assembly", "common-save"), null, out var resUnknown));
            Assert.Equal("common-save", resUnknown);

            var toolWindowHost = wb.Get<ToolWindowHost>();
            Assert.Contains(toolWindowHost.Items, item => item.Title == "资源管理器");

            // 4. Switch to en and verify AppearanceSettingsViewModel reflects it
            await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("en"));
            wb.RunJobs();
            Assert.Equal("Hello from Alpha Suite", alphaL10n[helloKey]);
            Assert.Equal("Abort Alpha", alphaL10n[helloCancelKey]);
            Assert.Contains(toolWindowHost.Items, item => item.Title == "Explorer");

            using var vm = new AppearanceSettingsViewModel(settings, l10n, wb.Get<IUiDispatcher>(), Noqaro.Tests.Common.TestProduct.Default);
            Assert.Equal(4, vm.LanguageOptions.Length);
            Assert.Equal("en", vm.SelectedLanguage?.Preference.Value);
        }
        finally
        {
            app.Resources.MergedDictionaries.Remove(provider);
        }
    }

    [AvaloniaFact]
    public async Task SettingsDialog_UntitledTabs_And_LocalizedTextHeaders_LiveSwitchLanguages()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var settings = wb.Get<SettingsService>();
        var l10n = wb.Get<LocalizationService>();
        var settingsLauncher = wb.Get<SettingsDialogLauncher>();
        var commands = wb.Get<Noqaro.Workbench.Commands.CommandService>();
        var tabHost = wb.Get<Noqaro.Workbench.Editors.WorkbenchTabHost>();
        var contributions = wb.Get<Noqaro.Workbench.Extensibility.ContributionRegistry>();

        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("en"), ct);
        wb.RunJobs();

        // 1. Mount an extension settings page + ViewTab and verify scoped localization + live LocalizedText refresh
        var extId = new ExtensionId("acme.prefs");
        l10n.MountResources(extId, new Dictionary<string, string>
        {
            ["en"] = """
                ext-name = Acme Suite
                page-prefs = Preferences
                page-prefs-desc = Configure Acme preferences
                tab-overview = Overview
                tab-custom = Dynamic Mode
                tab-custom-tip = Mode Tooltip
                """,
            ["zh-Hans"] = """
                ext-name = Acme 套件
                page-prefs = 偏好设置
                page-prefs-desc = 配置 Acme 偏好项
                tab-overview = 概览
                tab-custom = 动态模式
                tab-custom-tip = 模式提示
                """
        });

        Noqaro.Extensibility.IViewTabContext? capturedTabContext = null;
        var viewTabId = new ViewTabId(extId, "overview");
        contributions.Mount(extId, Noqaro.Workbench.Extensibility.ExtensionContributionSet.Empty(extId) with
        {
            SettingsPages =
            [
                new Noqaro.Workbench.Extensibility.SettingsPageContributionItem(
                    new SettingsPageEntry(
                        new SettingsPageId(extId, "prefs"),
                        new ScopedLocalizationKey(extId, "page-prefs"),
                        new ScopedLocalizationKey(extId, "page-prefs-desc")),
                    typeof(DummySettingsPageVm),
                    (_, _) => new Noqaro.Extensibility.Modules.ViewActivation(new DummySettingsPageVm(), () => new Avalonia.Controls.Border()))
            ],
            ViewTabs =
            [
                new Noqaro.Workbench.Extensibility.ViewTabContributionItem(
                    new ViewTabEntry(viewTabId, new ScopedLocalizationKey(extId, "tab-overview")),
                    typeof(DummyViewTabVm),
                    (_, ctx) =>
                    {
                        capturedTabContext = ctx;
                        return new Noqaro.Extensibility.Modules.ViewActivation(new DummyViewTabVm(), () => new Avalonia.Controls.Border());
                    })
            ]
        });

        // 2. Open Settings window & New Untitled file & extension ViewTab in English
        await settingsLauncher.ShowOrActivateAsync($"section:{extId.Value}/prefs", ct);
        wb.RunJobs();
        Assert.NotNull(settingsLauncher.OpenWindow);
        Assert.Equal("Settings", settingsLauncher.OpenWindow!.Title);
        Assert.Equal("Close", settingsLauncher.OpenWindow.Footer.OkButtonText);

        var newFileResult = await commands.ExecuteAsync(new CommandId("noqaro.workbench/document.new-untitled"), ct);
        Assert.IsType<CommandSucceeded>(newFileResult.Value);
        wb.RunJobs();

        var untitledTab = Assert.Single(tabHost.DocumentTabs);
        Assert.Equal("Untitled-1", untitledTab.Title);

        Assert.True(await tabHost.ShowViewTabAsync(viewTabId, cancellationToken: ct));
        wb.RunJobs();
        var viewTab = Assert.Single(tabHost.Tabs.OfType<Noqaro.Workbench.Editors.ViewTabItem>());
        Assert.Equal("Overview", viewTab.Title);

        capturedTabContext!.SetHeader(new ViewTabHeader(
            new LocalizationKey("tab-custom"),
            Tooltip: new LocalizationKey("tab-custom-tip")));
        wb.RunJobs();
        Assert.Equal("Dynamic Mode", viewTab.Title);
        Assert.Equal("Mode Tooltip", viewTab.ResourceAddress);

        // 3. Switch UI language to zh-Hans WHILE Settings window, Untitled tab, and custom-header ViewTab are open!
        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"), ct);
        wb.RunJobs();

        Assert.Equal("设置", settingsLauncher.OpenWindow.Title);
        Assert.Equal("关闭", settingsLauncher.OpenWindow.Footer.OkButtonText);
        Assert.Equal("未命名-1", untitledTab.Title);
        Assert.Equal("动态模式", viewTab.Title);
        Assert.Equal("模式提示", viewTab.ResourceAddress);

        settingsLauncher.OpenWindow.Close();
        wb.RunJobs();
    }

    private sealed class DummySettingsPageVm : ISettingsPage;

    private sealed class DummyViewTabVm : IViewTab
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
