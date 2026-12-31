using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Noqaro.Workbench.Extensibility;
using Xunit;

namespace Noqaro.Tests;

public sealed class ArchitectureGuardTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Noqaro.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing Noqaro.slnx.");
    }

    [Fact]
    public void ProductionProjects_NeverExposeInternalsVisibleToAnotherProductionProject()
    {
        var repoRoot = FindRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var prodProjects = Directory.GetFiles(srcDir, "*.csproj", SearchOption.AllDirectories)
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var violations = new List<string>();
        foreach (var csproj in Directory.GetFiles(srcDir, "*.csproj", SearchOption.AllDirectories))
        {
            var projectName = Path.GetFileNameWithoutExtension(csproj);
            var doc = XDocument.Load(csproj);
            foreach (var ivt in doc.Descendants("InternalsVisibleTo"))
            {
                var target = ivt.Attribute("Include")?.Value;
                if (!string.IsNullOrWhiteSpace(target) && prodProjects.Contains(target))
                    violations.Add($"{projectName} -> {target}");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void StandaloneLibraries_HaveZeroHostOrWorkbenchDependencies()
    {
        var repoRoot = FindRepoRoot();
        string[] standaloneProjects =
        [
            "Noqaro.Text",
            "Noqaro.Controls.Editor",
            "Noqaro.Controls.Editor.TreeSitter",
            "Noqaro.Controls.Markdown",
            "Noqaro.Jewel",
            "Noqaro.Jewel.TreeDataGrid",
            "Noqaro.Jewel.Fonts",
            "Noqaro.Resvg",
            "Noqaro.Resvg.Avalonia"
        ];

        string[] forbiddenRefs =
        [
            "Noqaro.Workbench",
            "Noqaro.App",
            "Noqaro.Extensibility"
        ];

        var violations = new List<string>();
        foreach (var project in standaloneProjects)
        {
            var csproj = Path.Combine(repoRoot, "src", project, $"{project}.csproj");
            Assert.True(File.Exists(csproj), $"Missing expected standalone project: {csproj}");

            var doc = XDocument.Load(csproj);
            foreach (var projRef in doc.Descendants("ProjectReference"))
            {
                var include = projRef.Attribute("Include")?.Value;
                if (string.IsNullOrWhiteSpace(include))
                    continue;

                var targetName = Path.GetFileNameWithoutExtension(include);
                if (forbiddenRefs.Contains(targetName, StringComparer.OrdinalIgnoreCase))
                    violations.Add($"{project} references forbidden project {targetName}");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void WorkbenchAssembly_TypesUseUnifiedNoqaroWorkbenchNamespace()
    {
        var workbenchAssembly = typeof(ExtensionManager).Assembly;
        var violations = new List<string>();

        foreach (var type in workbenchAssembly.GetTypes())
        {
            if (type.IsNested || type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                continue;

            var ns = type.Namespace;
            if (string.IsNullOrEmpty(ns))
                continue;

            // Generated build/interop types allowed outside Noqaro.Workbench.*
            if ((ns == "Noqaro.Extensibility" && type.Name == "HostContractVersion") ||
                (ns == "Noqaro" && type.Name == "HostSharedAssemblies") ||
                ns == "Windows.Win32" ||
                ns.StartsWith("Windows.Win32.", StringComparison.Ordinal) ||
                ns.StartsWith("CommunityToolkit.Mvvm.", StringComparison.Ordinal))
            {
                continue;
            }

            if (ns != "Noqaro.Workbench" && !ns.StartsWith("Noqaro.Workbench.", StringComparison.Ordinal))
                violations.Add($"{type.FullName}");
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void SolutionFilters_ReferenceExistingProjectsInMainSolution()
    {
        var repoRoot = FindRepoRoot();
        var slnx = XDocument.Load(Path.Combine(repoRoot, "Noqaro.slnx"));
        var slnxProjects = slnx.Descendants("Project")
            .Select(e => e.Attribute("Path")?.Value?.Replace('\\', '/'))
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var slnfFiles = Directory.GetFiles(repoRoot, "*.slnf", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(slnfFiles);

        var violations = new List<string>();
        foreach (var slnf in slnfFiles)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(slnf));
            var projects = json.RootElement.GetProperty("solution").GetProperty("projects");
            foreach (var proj in projects.EnumerateArray())
            {
                var rel = proj.GetString()!.Replace('\\', '/');
                if (!File.Exists(Path.Combine(repoRoot, rel)))
                    violations.Add($"{Path.GetFileName(slnf)}: missing file {rel}");
                if (!slnxProjects.Contains(rel))
                    violations.Add($"{Path.GetFileName(slnf)}: {rel} is not in Noqaro.slnx");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void HostSharedAssemblies_UseExactNamesAndExistInHostRuntimeClosure()
    {
        var repoRoot = FindRepoRoot();
        var propsPath = Path.Combine(repoRoot, "src", "Shared", "HostSharedAssemblies.props");
        var doc = XDocument.Load(propsPath);

        Assert.Empty(doc.Descendants("NoqaroHostSharedAssemblyPrefix"));

        var declaredItems = doc.Descendants("NoqaroHostSharedAssembly")
            .Select(e => (
                Name: e.Attribute("Include")?.Value,
                RawVersion: e.Attribute("AssemblyVersion")?.Value))
            .ToList();
        var declared = declaredItems.Select(static x => x.Name).ToList();

        Assert.NotEmpty(declared);
        Assert.DoesNotContain(declared, static name => string.IsNullOrWhiteSpace(name));

        var duplicates = declared
            .GroupBy(static name => name!, StringComparer.OrdinalIgnoreCase)
            .Where(static g => g.Count() > 1)
            .Select(static g => g.Key)
            .ToList();
        Assert.Empty(duplicates);

        var depsPath = Path.Combine(AppContext.BaseDirectory, "Noqaro.Tests.deps.json");
        Assert.True(File.Exists(depsPath), $"Missing runtime deps file: {depsPath}");

        var runtimeAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var json = JsonDocument.Parse(File.ReadAllText(depsPath)))
        {
            foreach (var target in json.RootElement.GetProperty("targets").EnumerateObject())
            {
                foreach (var library in target.Value.EnumerateObject())
                {
                    if (!library.Value.TryGetProperty("runtime", out var runtime))
                        continue;

                    foreach (var asset in runtime.EnumerateObject())
                    {
                        var simpleName = Path.GetFileNameWithoutExtension(asset.Name);
                        if (!string.IsNullOrWhiteSpace(simpleName))
                            runtimeAssemblies.Add(simpleName);
                    }
                }
            }
        }

        var missing = declared
            .Where(name => !runtimeAssemblies.Contains(name!))
            .ToList();

        Assert.Empty(missing);

        var versionMismatches = new List<string>();
        foreach (var name in declared)
        {
            if (!HostSharedAssemblies.TryGetHostAssemblyVersion(name, out var declaredVersion))
            {
                versionMismatches.Add($"{name}: missing generated host AssemblyVersion");
                continue;
            }

            var dllPath = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            if (!File.Exists(dllPath))
            {
                versionMismatches.Add($"{name}: expected runtime file '{dllPath}' not found");
                continue;
            }

            var actualVersion = AssemblyName.GetAssemblyName(dllPath).Version;
            if (actualVersion != declaredVersion)
                versionMismatches.Add($"{name}: declared {declaredVersion}, actual {actualVersion}");
        }

        Assert.Empty(versionMismatches);

        var refDocPath = Path.Combine(repoRoot, "docs", "sdk", "reference", "host-shared-assemblies.md");
        Assert.True(File.Exists(refDocPath), $"Missing reference doc: {refDocPath}");

        var docEntries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadAllLines(refDocPath))
        {
            if (!line.StartsWith("| `", StringComparison.Ordinal))
                continue;

            var parts = line.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[0].StartsWith('`') && parts[1].StartsWith('`'))
            {
                var asm = parts[0].Trim('`');
                var ver = parts[1].Trim('`');
                if (ver == "<NoqaroVersion>.0" || Version.TryParse(ver, out _))
                    docEntries[asm] = ver;
            }
        }

        var docDrift = new List<string>();
        foreach (var (name, rawVersion) in declaredItems)
        {
            HostSharedAssemblies.TryGetHostAssemblyVersion(name, out var expectedVersion);
            var expectedDocToken = string.Equals(rawVersion, "$(NoqaroVersion).0", StringComparison.Ordinal)
                ? "<NoqaroVersion>.0"
                : expectedVersion!.ToString();

            if (!docEntries.TryGetValue(name!, out var docVersion))
                docDrift.Add($"{name}: missing from host-shared-assemblies.md");
            else if (!string.Equals(docVersion, expectedDocToken, StringComparison.Ordinal))
                docDrift.Add($"{name}: doc has {docVersion}, expected {expectedDocToken}");
        }

        foreach (var extra in docEntries.Keys.Where(k => !declared.Contains(k, StringComparer.OrdinalIgnoreCase)))
            docDrift.Add($"{extra}: stale entry in host-shared-assemblies.md");

        Assert.Empty(docDrift);
    }

    [Fact]
    public void WorkbenchViewModels_NeverDependOnAvaloniaControlsOrVisualTree()
    {
        var repoRoot = FindRepoRoot();
        var workbenchSrc = Path.Combine(repoRoot, "src", "Noqaro.Workbench");
        string[] forbiddenUsings =
        [
            "using Avalonia.Controls",
            "using Avalonia.Media",
            "using Avalonia.VisualTree",
            "using Avalonia.Input",
            "using Avalonia.Interactivity"
        ];

        var sourceViolations = new List<string>();
        foreach (var file in Directory.GetFiles(workbenchSrc, "*ViewModel*.cs", SearchOption.AllDirectories))
        {
            foreach (var line in File.ReadLines(file))
            {
                var trimmed = line.Trim();
                if (forbiddenUsings.Any(u => trimmed.StartsWith(u, StringComparison.Ordinal)))
                    sourceViolations.Add($"{Path.GetRelativePath(repoRoot, file)}: {trimmed}");
            }
        }

        Assert.Empty(sourceViolations);

        var visualType = typeof(Avalonia.Visual);
        var reflectionViolations = new List<string>();
        foreach (var type in typeof(ExtensionManager).Assembly.GetTypes())
        {
            if (type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) ||
                !type.Name.EndsWith("ViewModel", StringComparison.Ordinal) ||
                type.Name is "ToolWindowItemViewModel" or "KnowledgeImageLightboxViewModel")
            {
                continue;
            }

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var prop in type.GetProperties(flags))
            {
                if (visualType.IsAssignableFrom(prop.PropertyType))
                    reflectionViolations.Add($"{type.FullName}.{prop.Name} exposes {prop.PropertyType.FullName}");
            }

            foreach (var field in type.GetFields(flags))
            {
                if (visualType.IsAssignableFrom(field.FieldType))
                    reflectionViolations.Add($"{type.FullName}.{field.Name} holds {field.FieldType.FullName}");
            }
        }

        Assert.Empty(reflectionViolations);
    }

    [Fact]
    public void WorkbenchHost_HasZeroTreeSitterDependencyAndClaimsOnlyTxt()
    {
        var repoRoot = FindRepoRoot();
        var wbCsproj = XDocument.Load(Path.Combine(repoRoot, "src", "Noqaro.Workbench", "Noqaro.Workbench.csproj"));

        var refs = wbCsproj.Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")?.Value ?? string.Empty))
            .Concat(wbCsproj.Descendants("PackageReference").Select(e => e.Attribute("Include")?.Value ?? string.Empty))
            .ToArray();

        Assert.DoesNotContain(refs, static r => r.Contains("TreeSitter", StringComparison.OrdinalIgnoreCase));

        var hostBuilder = new Noqaro.Extensibility.ExtensionBuilder(HostContract.WorkbenchOwner);
        new Noqaro.Workbench.Hosting.WorkbenchExtension().Configure(hostBuilder);
        var textEditorReg = Assert.Single(hostBuilder.RegisteredEditors, static e => e.Id.Value == "noqaro.workbench/text");
        Assert.Equal(["*.txt"], textEditorReg.FileAssociations);
    }

    [Fact]
    public void KnownWorkbenchIds_AllExistInBuiltInRegistrations()
    {
        var builder = new Noqaro.Extensibility.ExtensionBuilder(HostContract.WorkbenchOwner);
        new Noqaro.Workbench.Hosting.WorkbenchExtension().Configure(builder);

        static string[] ReadStaticIds(Type group) =>
            group.GetProperties(BindingFlags.Public | BindingFlags.Static)
                .Select(static p => p.GetValue(null)!)
                .Select(static id => (string)id.GetType().GetProperty("Value")!.GetValue(id)!)
                .ToArray();

        var registeredToolWindows = builder.RegisteredToolWindows.Select(static r => r.Id.Value).ToHashSet(StringComparer.Ordinal);
        var toolWindowIds = ReadStaticIds(typeof(Noqaro.Workbench.Shell.Windowing.KnownWorkbenchIds.ToolWindows));
        Assert.NotEmpty(toolWindowIds);
        Assert.All(toolWindowIds, id => Assert.Contains(id, registeredToolWindows));
        Assert.Equal(registeredToolWindows.Count, toolWindowIds.Length);

        var registeredViewTabs = builder.RegisteredViewTabs.Select(static r => r.Id.Value).ToHashSet(StringComparer.Ordinal);
        var viewTabIds = ReadStaticIds(typeof(Noqaro.Workbench.Shell.Windowing.KnownWorkbenchIds.ViewTabs));
        Assert.NotEmpty(viewTabIds);
        Assert.All(viewTabIds, id => Assert.Contains(id, registeredViewTabs));
        Assert.Equal(registeredViewTabs.Count, viewTabIds.Length);

        var registeredCommands = builder.RegisteredCommands.Select(static r => r.Id.Value).ToHashSet(StringComparer.Ordinal);
        var commandIds = ReadStaticIds(typeof(Noqaro.Workbench.Shell.Windowing.KnownWorkbenchIds.Commands));
        Assert.NotEmpty(commandIds);
        Assert.All(commandIds, id => Assert.Contains(id, registeredCommands));
    }
}
