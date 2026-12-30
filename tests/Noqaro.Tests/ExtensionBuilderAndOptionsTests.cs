using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Configuration;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Settings;
using Xunit;

namespace Noqaro.Tests;

public sealed class ExtensionBuilderAndOptionsTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"noqaro-opts-{Guid.NewGuid():N}");

    public sealed class DemoOptions
    {
        public string Greeting { get; set; } = "Hello";
        public bool Enabled { get; set; } = true;
    }

    private sealed class PingCommands
    {
        public ICommand PingCommand { get; } = new RelayCommand(static () => { });
    }

    [Extension("acme.builder-demo", "ext-name", Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
    private sealed class DemoExtension : NoqaroExtension
    {
        public override void Configure(IExtensionApplicationBuilder builder)
        {
            builder.AddSettingsOptions<DemoOptions>("prefs");
            builder.Commands.Add<PingCommands>(commands =>
            {
                commands.Add("ping", static c => c.PingCommand, new CommandOptions
                {
                    Title = new LocalizationKey("cmd-ping"),
                    Description = new LocalizationKey("cmd-ping-desc"),
                    KeyBindings = ["Ctrl+Alt+P"]
                });
            });
        }
    }

    [Fact]
    public async Task ExtensionBuilder_WiresOptionsMonitorAndWritableOptions_PersistsUpdatesAndNotifiesListeners()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempRoot);

        var extId = new ExtensionId("acme.builder-demo");
        var builder = new ExtensionBuilder(extId);
        new DemoExtension().Configure(builder);

        Assert.Single(builder.RegisteredCommands, c => c.Id == new CommandId("acme.builder-demo/ping"));
        Assert.Single(builder.RegisteredSettings, s => s.Id == new SettingId("acme.builder-demo/prefs"));

        using var registry = new ContributionRegistry();
        var catalog = new SettingsCatalog(registry);
        await using var home = new AppHome(_tempRoot);
        using var storage = new FileConfigurationStorage(home);
        using var settingsService = new SettingsService(catalog, storage, NullLogger<SettingsService>.Instance);
        await settingsService.InitializeAsync(ct);

        registry.Mount(extId, new ExtensionContributionSet(
            extId,
            [],
            [],
            [.. builder.RegisteredSettings.Select(s => new SettingContributionItem(s))],
            [],
            [],
            [],
            [],
            []));

        var services = new ServiceCollection();
        services.AddSingleton<ISettings>(_ => settingsService.CreateScoped(extId));
        builder.CopyServicesTo(services);

        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var monitor = sp.GetRequiredService<IOptionsMonitor<DemoOptions>>();
        var writable = sp.GetRequiredService<IWritableOptions<DemoOptions>>();

        Assert.Equal("Hello", monitor.CurrentValue.Greeting);
        Assert.True(monitor.CurrentValue.Enabled);

        DemoOptions? observed = null;
        using var sub = writable.OnChange(next => observed = next);

        await writable.UpdateAsync(o =>
        {
            o.Greeting = "Updated";
            o.Enabled = false;
        }, ct);

        Assert.Equal("Updated", monitor.CurrentValue.Greeting);
        Assert.False(monitor.CurrentValue.Enabled);
        Assert.NotNull(observed);
        Assert.Equal("Updated", observed!.Greeting);

        await writable.ResetAsync(ct);
        Assert.Equal("Hello", monitor.CurrentValue.Greeting);
        Assert.True(monitor.CurrentValue.Enabled);
    }

    [Fact]
    public void ExtensionBuilder_SupportsFactoryAndTypedRootCommands_AndRejectsParameterizedOrPerSlotTargets()
    {
        var invoked = 0;
        var builder = new ExtensionBuilder(new ExtensionId("acme.delegates"));
        builder.Commands.Add(
            "bump",
            _ => new RelayCommand(() => invoked++),
            new CommandOptions { Title = new LocalizationKey("cmd-bump") });

        var cmd = Assert.Single(builder.RegisteredCommands);
        Assert.Equal(new CommandId("acme.delegates/bump"), cmd.Id);
        Assert.Equal(new LocalizationKey("cmd-bump"), cmd.Title);
        Assert.Equal(CommandScope.Workbench, cmd.Scope);

        var globalAccessor = Assert.IsType<GlobalCommandAccessor>(cmd.Accessor.Value);
        var resolved = globalAccessor.Factory(new ServiceCollection().BuildServiceProvider());
        resolved.Execute(null);
        Assert.Equal(1, invoked);

        // Parameterized IRelayCommand<T> is rejected by contract validation.
        var badBuilder = new ExtensionBuilder(new ExtensionId("acme.bad-param"));
        badBuilder.Commands.Add(
            "param",
            _ => new RelayCommand<string>(static _ => { }),
            new CommandOptions { Title = new LocalizationKey("cmd-param") });
        var badAccessor = Assert.IsType<GlobalCommandAccessor>(Assert.Single(badBuilder.RegisteredCommands).Accessor.Value);
        Assert.Throws<InvalidOperationException>(() => badAccessor.Factory(new ServiceCollection().BuildServiceProvider()));

        // Per-slot presentation ViewModels and Documents cannot be registered on root builder.Commands.
        Assert.Throws<InvalidOperationException>(() =>
            builder.Commands.Add<ScopedViewTabVm>(static _ => { }));
        Assert.Throws<InvalidOperationException>(() =>
            builder.Commands.Add<DummyDoc>(static _ => { }));
    }

    private sealed class ScopedViewTabVm : IViewTab
    {
        public ICommand RefreshCommand { get; } = new RelayCommand(static () => { });
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ScopedEditorSession : IEditorSession
    {
        public ICommand FormatCommand { get; } = new RelayCommand(static () => { });
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ScopedToolWindowVm : IToolWindow
    {
        public ICommand FilterCommand { get; } = new RelayCommand(static () => { });
    }

    private sealed class ScopedContextualToolVm : IContextualToolWindow
    {
        public R3.ReadOnlyReactiveProperty<bool> IsAvailable { get; } = new R3.ReactiveProperty<bool>(true);
        public ICommand CollapseAllCommand { get; } = new RelayCommand(static () => { });
    }

    [Fact]
    public void ExtensionBuilder_ScopedEditorAndViewTabCommands_StampScopesWithoutRegisteringSlotsInDi()
    {
        var extId = new ExtensionId("acme.scoped");
        var builder = new ExtensionBuilder(extId);

        builder.AddViewTab<ScopedViewTabVm, Avalonia.Controls.Border>(
            "dash",
            new ViewTabOptions { Title = new LocalizationKey("tab-dash") },
            commands => commands.Add("refresh", static vm => vm.RefreshCommand, new CommandOptions
            {
                Title = new LocalizationKey("cmd-refresh"),
                KeyBindings = ["F5"]
            }));

        builder
            .AddDocument<DummyDoc, DummyDocFormat, string>("doc", new DocumentOptions { DisplayName = new LocalizationKey("doc") })
            .AddEditor<ScopedEditorSession, Avalonia.Controls.Border>(
                "ed",
                new EditorOptions { DisplayName = new LocalizationKey("ed") },
                commands => commands.Add("format", static s => s.FormatCommand, new CommandOptions
                {
                    Title = new LocalizationKey("cmd-format"),
                    KeyBindings = ["Ctrl+K, Ctrl+D"]
                }));

        builder
            .AddToolWindow<ScopedToolWindowVm, Avalonia.Controls.Border>(
                "tw",
                new ToolWindowOptions { Title = new LocalizationKey("tw"), Location = ToolWindowLocation.Left },
                commands => commands.Add("tw-filter", static vm => vm.FilterCommand, new CommandOptions
                {
                    Title = new LocalizationKey("cmd-filter"),
                    KeyBindings = ["Ctrl+F"]
                }))
            .AddContextualToolWindow<ScopedContextualToolVm, Avalonia.Controls.Border>(
                "ctx",
                new ContextualToolWindowOptions { Title = new LocalizationKey("ctx") },
                commands => commands.Add("ctx-collapse", static vm => vm.CollapseAllCommand, new CommandOptions
                {
                    Title = new LocalizationKey("cmd-collapse"),
                    KeyBindings = ["Ctrl+Shift+C"]
                }));

        var services = new ServiceCollection();
        builder.CopyServicesTo(services);
        Assert.DoesNotContain(services, static d => d.ServiceType == typeof(ScopedViewTabVm));
        Assert.DoesNotContain(services, static d => d.ServiceType == typeof(ScopedEditorSession));

        var refreshReg = Assert.Single(builder.RegisteredCommands, static c => c.Id == new CommandId("acme.scoped/refresh"));
        Assert.Equal(new ViewTabCommandScope(new ViewTabId("acme.scoped/dash")), refreshReg.Scope);
        Assert.IsType<TargetCommandAccessor>(refreshReg.Accessor.Value);

        var formatReg = Assert.Single(builder.RegisteredCommands, static c => c.Id == new CommandId("acme.scoped/format"));
        Assert.Equal(new EditorCommandScope(new EditorId("acme.scoped/ed")), formatReg.Scope);
        Assert.IsType<TargetCommandAccessor>(formatReg.Accessor.Value);

        var twReg = Assert.Single(builder.RegisteredCommands, static c => c.Id == new CommandId("acme.scoped/tw-filter"));
        Assert.Equal(new ToolWindowCommandScope(new ToolWindowId("acme.scoped/tw")), twReg.Scope);
        Assert.IsType<TargetCommandAccessor>(twReg.Accessor.Value);

        var ctxReg = Assert.Single(builder.RegisteredCommands, static c => c.Id == new CommandId("acme.scoped/ctx-collapse"));
        Assert.Equal(new ContextualToolWindowCommandScope(new ContextualToolWindowId("acme.scoped/ctx")), ctxReg.Scope);
        Assert.IsType<TargetCommandAccessor>(ctxReg.Accessor.Value);
    }

    private sealed class MisregisteredViewTabVm : IViewTab
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MisregisteredSettingsPageVm : ISettingsPage;

    private sealed class DummyDocFormat : IDocumentFormat<string>
    {
        public Task<DocumentReadResult<string>> ReadAsync(ResourceUri resource, Stream input, CancellationToken cancellationToken = default) =>
            Task.FromResult<DocumentReadResult<string>>(new DocumentRead<string>(string.Empty));

        public Task WriteAsync(string content, ResourceUri destination, Stream output, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class DummyDoc : IDocument<string>
    {
        private readonly R3.ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());
        public R3.ReadOnlyReactiveProperty<ContentVersion> Version => _version;
        public string ExportContent() => string.Empty;
        public ValueTask DisposeAsync()
        {
            _version.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MisregisteredEditorSession : IEditorSession
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void ExtensionBuilder_RejectsManualRegistrationOfPerSlotPresentationViewModelsAndDocumentsInServices()
    {
        var viewTabBuilder = new ExtensionBuilder(new ExtensionId("acme.bad-viewtab"));
        viewTabBuilder.Services.AddSingleton<MisregisteredViewTabVm>();
        viewTabBuilder.AddViewTab<MisregisteredViewTabVm, Avalonia.Controls.Border>(
            "dash",
            new ViewTabOptions { Title = new LocalizationKey("tab-dash") });

        var ex1 = Assert.Throws<InvalidOperationException>(() => viewTabBuilder.CopyServicesTo(new ServiceCollection()));
        Assert.Contains(nameof(MisregisteredViewTabVm), ex1.Message, StringComparison.Ordinal);

        var settingsBuilder = new ExtensionBuilder(new ExtensionId("acme.bad-settings"));
        settingsBuilder.Services.AddSingleton<MisregisteredSettingsPageVm>();
        settingsBuilder.AddSettingsPage<MisregisteredSettingsPageVm, Avalonia.Controls.Border>(
            "prefs",
            new SettingsPageOptions
            {
                Title = new LocalizationKey("page-prefs"),
                Description = new LocalizationKey("page-prefs-desc")
            });

        var ex2 = Assert.Throws<InvalidOperationException>(() => settingsBuilder.CopyServicesTo(new ServiceCollection()));
        Assert.Contains(nameof(MisregisteredSettingsPageVm), ex2.Message, StringComparison.Ordinal);

        var editorBuilder = new ExtensionBuilder(new ExtensionId("acme.bad-editor"));
        editorBuilder.Services.AddScoped<MisregisteredEditorSession>();
        var docReg = editorBuilder.AddDocument<DummyDoc, DummyDocFormat, string>(
            "doc",
            new DocumentOptions { DisplayName = new LocalizationKey("doc-name") });
        Assert.Equal(new DocumentModelId("acme.bad-editor/doc"), docReg.Id);
        docReg.AddEditor<MisregisteredEditorSession, Avalonia.Controls.Border>(
            "ed",
            new EditorOptions { DisplayName = new LocalizationKey("ed-name") });

        var ex3 = Assert.Throws<InvalidOperationException>(() => editorBuilder.CopyServicesTo(new ServiceCollection()));
        Assert.Contains(nameof(MisregisteredEditorSession), ex3.Message, StringComparison.Ordinal);

        var docBuilder = new ExtensionBuilder(new ExtensionId("acme.bad-doc"));
        docBuilder.Services.AddScoped<DummyDoc>();
        docBuilder.AddDocument<DummyDoc, DummyDocFormat, string>(
            "doc",
            new DocumentOptions { DisplayName = new LocalizationKey("doc-name") });

        var ex4 = Assert.Throws<InvalidOperationException>(() => docBuilder.CopyServicesTo(new ServiceCollection()));
        Assert.Contains(nameof(DummyDoc), ex4.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
