using System.Collections.Immutable;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;

namespace Noqaro.Workbench.Extensibility;

public sealed class LoadedExtensionModule(
    ExtensionManifest manifest,
    ExtensionContributions contributions,
    IReadOnlyList<SettingDefinition> settings,
    IReadOnlyList<CommandRegistration> commands,
    IReadOnlyList<ToolWindowRegistration> toolWindows,
    IReadOnlyList<ViewTabRegistration> viewTabs,
    IReadOnlyList<ContextualToolWindowRegistration> contextualToolWindows,
    IReadOnlyList<SettingsPageRegistration> settingsPages,
    IReadOnlyList<DocumentRegistration> documents,
    IReadOnlyList<EditorRegistration> editors,
    IReadOnlyList<FileSystemRegistration> fileSystems,
    IReadOnlyList<UriHandlerRegistration> uriHandlers,
    IReadOnlyList<AccountProviderRegistration> accountProviders,
    IReadOnlyList<ProfferedRpcRegistration> profferedRpcServices,
    Action<IServiceCollection> configureServices)
{
    public ExtensionManifest Manifest => manifest;
    public ExtensionContributions Contributions => contributions;
    public IReadOnlyList<SettingDefinition> Settings => settings;
    public IReadOnlyList<CommandRegistration> Commands => commands;
    public IReadOnlyList<ToolWindowRegistration> ToolWindows => toolWindows;
    public IReadOnlyList<ViewTabRegistration> ViewTabs => viewTabs;
    public IReadOnlyList<ContextualToolWindowRegistration> ContextualToolWindows => contextualToolWindows;
    public IReadOnlyList<SettingsPageRegistration> SettingsPages => settingsPages;
    public IReadOnlyList<DocumentRegistration> Documents => documents;
    public IReadOnlyList<EditorRegistration> Editors => editors;
    public IReadOnlyList<FileSystemRegistration> FileSystems => fileSystems;
    public IReadOnlyList<UriHandlerRegistration> UriHandlers => uriHandlers;
    public IReadOnlyList<AccountProviderRegistration> AccountProviders => accountProviders;
    public IReadOnlyList<ProfferedRpcRegistration> ProfferedRpcServices => profferedRpcServices;

    public void Configure(IServiceCollection services) => configureServices(services);
}

internal static class ExtensionModuleLoader
{
    public static LoadedExtensionModule? TryBuild(Assembly assembly)
    {
        Type? extensionType = null;
        ExtensionAttribute? extAttr = null;

        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface || !typeof(NoqaroExtension).IsAssignableFrom(type))
                continue;

            var attr = type.GetCustomAttribute<ExtensionAttribute>();
            if (attr is null)
                continue;

            extensionType = type;
            extAttr = attr;
            break;
        }

        if (extensionType is null || extAttr is null)
            return null;

        return BuildModule(assembly, extensionType, extAttr);
    }

    private static LoadedExtensionModule BuildModule(Assembly assembly, Type extensionType, ExtensionAttribute attr)
    {
        if (!ContributionValidation.TryNormalizeSingleLineText(attr.Publisher, ContributionValidation.MaxShortMetadataLength, out var cleanPublisher))
            throw new InvalidDataException($"Extension '{attr.Id}' must declare a non-empty Publisher.");
        if (!ContributionValidation.TryNormalizeSingleLineText(attr.License, ContributionValidation.MaxShortMetadataLength, out var cleanLicense))
            throw new InvalidDataException($"Extension '{attr.Id}' must declare a non-empty License.");
        if (!ContributionValidation.TryNormalizeSingleLineText(attr.Support, ContributionValidation.MaxSupportLength, out var cleanSupport))
            throw new InvalidDataException($"Extension '{attr.Id}' must declare a non-empty Support contact.");

        var extension = (NoqaroExtension)Activator.CreateInstance(extensionType)!;
        var builder = new ExtensionBuilder(attr.Id);
        extension.Configure(builder);

        var version = ExtractRuntimeAssemblyVersion(assembly);
        var qualifiedDisplayName = new ScopedLocalizationKey(attr.Id, attr.DisplayName);
        ScopedLocalizationKey? qualifiedDescription = attr.Description is not null
            ? new ScopedLocalizationKey(attr.Id, attr.Description)
            : null;

        var seenRelated = new HashSet<ExtensionId>();
        var dependencies = ImmutableArray.CreateBuilder<ExtensionDependency>();
        foreach (var depAttr in extensionType.GetCustomAttributes<ExtensionDependencyAttribute>(inherit: false))
        {
            if (depAttr.Id == attr.Id)
                throw new InvalidDataException($"Extension '{attr.Id}' cannot depend on itself.");
            if (!seenRelated.Add(depAttr.Id))
                throw new InvalidDataException($"Extension '{attr.Id}' declares duplicate dependency or recommendation '{depAttr.Id}'.");
            dependencies.Add(new ExtensionDependency(depAttr.Id, new ScopedLocalizationKey(attr.Id, depAttr.Reason)));
        }

        var recommendations = ImmutableArray.CreateBuilder<ExtensionRecommendation>();
        foreach (var recAttr in extensionType.GetCustomAttributes<ExtensionRecommendationAttribute>(inherit: false))
        {
            if (recAttr.Id == attr.Id)
                throw new InvalidDataException($"Extension '{attr.Id}' cannot recommend itself.");
            if (!seenRelated.Add(recAttr.Id))
                throw new InvalidDataException($"Extension '{attr.Id}' declares duplicate dependency or recommendation '{recAttr.Id}'.");
            recommendations.Add(new ExtensionRecommendation(recAttr.Id, new ScopedLocalizationKey(attr.Id, recAttr.Reason)));
        }

        var manifest = new ExtensionManifest(
            SchemaVersion: ExtensionManifest.CurrentSchemaVersion,
            Id: attr.Id,
            Version: version,
            DisplayName: qualifiedDisplayName,
            Publisher: cleanPublisher,
            License: cleanLicense,
            Support: cleanSupport,
            SdkRange: HostContract.DefaultSdkRange,
            EntryAssembly: $"{assembly.GetName().Name}.dll",
            EntryPointType: extensionType.FullName!,
            Description: qualifiedDescription,
            HomepageUrl: attr.HomepageUrl,
            ReadmeRelativePath: attr.ReadmePath,
            TermsRelativePath: attr.TermsPath,
            IconRelativePath: attr.IconPath,
            ChangelogRelativePath: attr.ChangelogPath,
            Dependencies: dependencies.ToImmutable(),
            Recommendations: recommendations.ToImmutable());

        var contributions = BuildContributions(builder);

        return new LoadedExtensionModule(
            manifest,
            contributions,
            [.. builder.RegisteredSettings],
            [.. builder.RegisteredCommands],
            [.. builder.RegisteredToolWindows],
            [.. builder.RegisteredViewTabs],
            [.. builder.RegisteredContextualToolWindows],
            [.. builder.RegisteredSettingsPages],
            [.. builder.RegisteredDocuments],
            [.. builder.RegisteredEditors],
            [.. builder.RegisteredFileSystems],
            [.. builder.RegisteredUriHandlers],
            [.. builder.RegisteredAccountProviders],
            [.. builder.RegisteredProfferedRpcServices],
            builder.CopyServicesTo);
    }

    private static string ExtractRuntimeAssemblyVersion(Assembly assembly)
    {
        var infoVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var trimmed = infoVer.Trim();
            var plus = trimmed.IndexOf('+');
            if (plus > 0)
                trimmed = trimmed[..plus];
            if (trimmed.Length > 0)
                return trimmed;
        }

        var asmVer = assembly.GetName().Version;
        return asmVer is not null
            ? $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}"
            : "0.1.0";
    }

    private static ExtensionContributions BuildContributions(ExtensionBuilder builder)
    {
        var owner = builder.ExtensionId;

        var commands = builder.RegisteredCommands.Select(c => new CommandDescriptor(
            c.Id,
            new ScopedLocalizationKey(owner, c.Title),
            c.Description is { } desc ? new ScopedLocalizationKey(owner, desc) : null,
            c.Icon,
            c.Order,
            c.KeyBindings,
            c.Scope)).ToImmutableArray();

        var toolWindows = builder.RegisteredToolWindows.Select(tw => new ToolWindowEntry(
            tw.Id,
            new ScopedLocalizationKey(owner, tw.Title),
            tw.Location,
            tw.Icon,
            tw.Order,
            tw.IsVisibleByDefault,
            tw.Description is { } desc ? new ScopedLocalizationKey(owner, desc) : null)).ToImmutableArray();

        var viewTabs = builder.RegisteredViewTabs.Select(vt => new ViewTabEntry(
            vt.Id,
            new ScopedLocalizationKey(owner, vt.Title),
            vt.Icon)).ToImmutableArray();

        var contextualToolWindows = builder.RegisteredContextualToolWindows.Select(ct => new ContextualToolWindowEntry(
            ct.Id,
            new ScopedLocalizationKey(owner, ct.Title),
            ct.Icon,
            ct.Order)).ToImmutableArray();

        var documents = builder.RegisteredDocuments.Select(d => new DocumentEntry(
            d.Id,
            new ScopedLocalizationKey(owner, d.DisplayName))).ToImmutableArray();

        var editors = builder.RegisteredEditors.Select(e => new EditorEntry(
            e.Id,
            e.ModelId,
            new ScopedLocalizationKey(owner, e.DisplayName),
            e.SupportsConcurrentEditors,
            e.Icon)).ToImmutableArray();

        var associations = builder.RegisteredEditors
            .SelectMany(static e => e.FileAssociations.Select(p => new DocumentAssociationEntry(e.Id, p)))
            .ToImmutableArray();

        var fileSystems = builder.RegisteredFileSystems.Select(fs => new FileSystemEntry(
            fs.Scheme,
            new ScopedLocalizationKey(owner, fs.DisplayName),
            fs.Icon)).ToImmutableArray();

        var settings = builder.RegisteredSettings.Select(static s => new SettingDeclaration(s.Id)).ToImmutableArray();

        var settingsPages = builder.RegisteredSettingsPages.Select(p => new SettingsPageEntry(
            p.Id,
            new ScopedLocalizationKey(owner, p.Title),
            new ScopedLocalizationKey(owner, p.Description),
            p.Layout,
            p.Order)).ToImmutableArray();

        var accountProviders = builder.RegisteredAccountProviders.Select(a => new AccountProviderEntry(
            a.Id,
            new ScopedLocalizationKey(owner, a.DisplayName),
            a.SupportsMultipleAccounts,
            a.Icon)).ToImmutableArray();

        var brokeredServices = builder.RegisteredProfferedRpcServices.Select(static s => new BrokeredServiceEntry(
            s.Moniker.Id, s.Moniker.Version ?? new Version(1, 0), s.Description)).ToImmutableArray();

        return new ExtensionContributions(
            commands,
            toolWindows,
            editors,
            documents,
            associations,
            fileSystems,
            settings,
            settingsPages,
            HasUriHandler: builder.RegisteredUriHandlers.Count > 0,
            ViewTabs: viewTabs,
            AccountProviders: accountProviders,
            ContextualToolWindows: contextualToolWindows,
            BrokeredServices: brokeredServices);
    }
}
