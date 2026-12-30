using System.Collections.Immutable;
using System.Reflection;

namespace Noqaro.Workbench.Extensibility;

public sealed class ContributionCatalog
{
    private readonly ContributionRegistry _contributions;

    public ContributionCatalog(ContributionRegistry contributions)
    {
        _contributions = contributions;
    }

    public ImmutableArray<ContributionDiagnosticEntry> Entries => _contributions.Current.Diagnostics;
    public ImmutableArray<string> Sources => _contributions.Current.DiagnosticSources;

    public IDisposable Subscribe(Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        return _contributions.Subscribe(_ => onChanged(), emitCurrent: false);
    }

    public static string GetKindLabel(ContributionKind kind) => kind switch
    {
        ContributionKind.Command => "Commands",
        ContributionKind.ToolWindow => "Tool Windows",
        ContributionKind.ViewTab => "View Tabs",
        ContributionKind.ContextualToolWindow => "Contextual Tool Windows",
        ContributionKind.Document => "Documents",
        ContributionKind.Editor => "Editors",
        ContributionKind.DocumentAssociation => "Associations",
        ContributionKind.FileSystem => "File Systems",
        ContributionKind.SettingsPage => "Settings Pages",
        ContributionKind.Setting => "Settings",
        ContributionKind.UriHandler => "URI Handlers",
        ContributionKind.AccountProvider => "Account Providers",
        ContributionKind.BrokeredService => "Brokered Services",
        _ => kind.ToString()
    };

    private static bool IsBuiltInHostAssembly(Assembly assembly, Assembly builtInAssembly)
    {
        return assembly == builtInAssembly ||
               assembly == typeof(ContributionCatalog).Assembly ||
               assembly == typeof(HostContract).Assembly ||
               assembly == typeof(Noqaro.Extensibility.NoqaroExtension).Assembly;
    }

    public static ContributionDiagnosticEntry Create(
        ContributionKind kind,
        string id,
        ScopedLocalizationKey displayNameKey,
        IEnumerable<string> summarySegments,
        Assembly assembly,
        Assembly builtInAssembly,
        string implementationType,
        string contract,
        IEnumerable<ContributionDetailProperty> properties) =>
        Create(
            kind,
            id,
            displayNameKey.ToString(),
            summarySegments,
            assembly,
            builtInAssembly,
            implementationType,
            contract,
            properties,
            displayNameKey);

    public static ContributionDiagnosticEntry Create(
        ContributionKind kind,
        string id,
        string displayName,
        IEnumerable<string> summarySegments,
        Assembly assembly,
        Assembly builtInAssembly,
        string implementationType,
        string contract,
        IEnumerable<ContributionDetailProperty> properties,
        ScopedLocalizationKey? displayNameKey = null)
    {
        var assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "Unknown";
        var assemblyVersion = assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        var isHost = IsBuiltInHostAssembly(assembly, builtInAssembly);

        var detailList = ImmutableArray.CreateBuilder<ContributionDetailProperty>();
        detailList.AddRange(properties.Where(property => !string.IsNullOrWhiteSpace(property.Value)));
        detailList.Add(new ContributionDetailProperty("Contract", contract));
        detailList.Add(new ContributionDetailProperty("Implementation", implementationType));
        detailList.Add(new ContributionDetailProperty("Source", isHost ? $"Host ({assemblyName})" : assemblyName));
        detailList.Add(new ContributionDetailProperty("Version", assemblyVersion));

        return new ContributionDiagnosticEntry(
            kind,
            GetKindLabel(kind),
            id,
            displayName,
            [.. summarySegments.Where(segment => !string.IsNullOrWhiteSpace(segment))],
            assemblyName,
            assemblyVersion,
            isHost,
            implementationType,
            contract,
            detailList.ToImmutable(),
            displayNameKey);
    }

    public static string FormatTypeName(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;

        var backtick = type.Name.IndexOf('`');
        var name = backtick >= 0 ? type.Name[..backtick] : type.Name;
        var args = string.Join(", ", type.GetGenericArguments().Select(FormatTypeName));
        return $"{name}<{args}>";
    }
}
