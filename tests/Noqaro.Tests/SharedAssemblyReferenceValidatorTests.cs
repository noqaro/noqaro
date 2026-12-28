using System.Collections;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Noqaro.Packaging.Tasks;
using Noqaro.Workbench.Runtime;
using Xunit;

namespace Noqaro.Tests;

public sealed partial class SharedAssemblyReferenceValidatorTests
{
    private static readonly Dictionary<string, Version> s_hostVersions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Avalonia"] = new Version(12, 2, 1, 0),
        ["R3"] = new Version(1, 3, 1, 0),
        ["Noqaro.Extensibility"] = new Version(0, 1, 0, 0),
    };

    private static Version? ResolveHost(string name) =>
        s_hostVersions.TryGetValue(name, out var v) ? v : null;

    [GeneratedRegex(@"^##\s+(NQSDK\d{4})\s*$", RegexOptions.Multiline)]
    private static partial Regex DiagnosticHeadingRegex();

    [Fact]
    public void ExactMatchAndPrivateAssemblies_ProduceNoDiagnostics()
    {
        var refs = new[]
        {
            new ResolvedAssemblyReference("Avalonia", new Version(12, 2, 1, 0), "Avalonia", "12.2.1"),
            new ResolvedAssemblyReference("Newtonsoft.Json", new Version(13, 0, 0, 0), "Newtonsoft.Json", "13.0.4"),
            new ResolvedAssemblyReference("Microsoft.Extensions.Http", new Version(11, 0, 0, 0), "Microsoft.Extensions.Http", "11.0.1"),
        };

        var diagnostics = SharedAssemblyReferenceValidator.Validate(
            refs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Avalonia", "Newtonsoft.Json", "Microsoft.Extensions.Http" },
            ResolveHost,
            "0.1.0");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void HigherMinorThanHost_ProducesNqsdk1001Error()
    {
        var refs = new[]
        {
            new ResolvedAssemblyReference("Avalonia", new Version(12, 3, 0, 0), "Avalonia", "12.3.0"),
        };

        var diagnostics = SharedAssemblyReferenceValidator.Validate(
            refs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Avalonia" },
            ResolveHost,
            "0.1.0");

        var diag = Assert.Single(diagnostics);
        Assert.Equal("NQSDK1001", diag.Code);
        Assert.Equal(SharedAssemblyReferenceValidator.IncompatibleVersionCode, diag.Code);
        Assert.Equal(SharedAssemblyDiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Avalonia", diag.Message);
        Assert.Contains("12.3.0.0", diag.Message);
        Assert.Contains("12.2.1.0", diag.Message);
    }

    [Fact]
    public void DifferentMajorThanHost_ProducesNqsdk1001Error()
    {
        var refs = new[]
        {
            new ResolvedAssemblyReference("Avalonia", new Version(11, 3, 0, 0), "Avalonia", "11.3.0"),
            new ResolvedAssemblyReference("R3", new Version(2, 0, 0, 0), "R3", "2.0.0"),
        };

        var diagnostics = SharedAssemblyReferenceValidator.Validate(
            refs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            ResolveHost,
            "0.1.0");

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("NQSDK1001", d.Code);
            Assert.Equal(SharedAssemblyDiagnosticSeverity.Error, d.Severity);
        });
    }

    [Fact]
    public void OlderSameMajorExplicitPin_ProducesNqsdk1002Warning()
    {
        var refs = new[]
        {
            new ResolvedAssemblyReference("Avalonia", new Version(12, 1, 0, 0), "Avalonia", "12.1.0"),
        };

        var diagnostics = SharedAssemblyReferenceValidator.Validate(
            refs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Avalonia" },
            ResolveHost,
            "0.1.0");

        var diag = Assert.Single(diagnostics);
        Assert.Equal("NQSDK1002", diag.Code);
        Assert.Equal(SharedAssemblyReferenceValidator.OlderExplicitPinCode, diag.Code);
        Assert.Equal(SharedAssemblyDiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("12.1.0.0", diag.Message);
        Assert.Contains("12.2.1.0", diag.Message);
    }

    [Fact]
    public void OlderSameMajorTransitiveReference_ProducesNoWarning()
    {
        var refs = new[]
        {
            new ResolvedAssemblyReference("Avalonia", new Version(12, 1, 0, 0), "Avalonia", "12.1.0"),
        };

        var diagnostics = SharedAssemblyReferenceValidator.Validate(
            refs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            ResolveHost,
            "0.1.0");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AllSdkDiagnosticCodes_HaveMatchingAnchorsInDiagnosticsDocAndMatchDocfxBaseUrl()
    {
        var repoRoot = FindRepoRoot();
        var docfxJsonPath = Path.Combine(repoRoot, "docs", "sdk", "docfx.json");
        using var docfxJson = JsonDocument.Parse(File.ReadAllText(docfxJsonPath));
        var baseUrl = docfxJson.RootElement
            .GetProperty("build")
            .GetProperty("sitemap")
            .GetProperty("baseUrl")
            .GetString();

        Assert.False(string.IsNullOrWhiteSpace(baseUrl));
        Assert.Equal(NoqaroSdkDiagnostics.DocsPageUrl, $"{baseUrl!.TrimEnd('/')}/reference/diagnostics.html");

        var diagnosticsMdPath = Path.Combine(repoRoot, "docs", "sdk", "reference", "diagnostics.md");
        Assert.True(File.Exists(diagnosticsMdPath), $"Missing diagnostics doc: {diagnosticsMdPath}");

        var markdown = File.ReadAllText(diagnosticsMdPath);
        var documentedCodes = DiagnosticHeadingRegex()
            .Matches(markdown)
            .Select(static m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        var declaredCodes = NoqaroSdkDiagnostics.AllCodes.ToArray();
        Assert.NotEmpty(declaredCodes);

        foreach (var code in declaredCodes)
        {
            Assert.Matches(@"^NQSDK\d{4}$", code);
            Assert.Contains(code, documentedCodes);
            Assert.Equal(
                $"{NoqaroSdkDiagnostics.DocsPageUrl}#{code.ToLowerInvariant()}",
                NoqaroSdkDiagnostics.GetHelpLink(code));
        }

        Assert.Equal(declaredCodes.Length, documentedCodes.Count);
    }

    [Fact]
    public void MsBuildTasks_PopulateHelpLinkForErrorsAndWarnings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"noqaro-msbuild-helplink-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var packEngine = new RecordingBuildEngine();
            var packTask = new PackNoqaroExtensionTask
            {
                BuildEngine = packEngine,
                BuildOutputDirectory = Path.Combine(tempDir, "missing-output")
            };

            Assert.False(packTask.Execute());
            var packErr = Assert.Single(packEngine.Errors);
            Assert.Equal("NQSDK2001", packErr.Code);
            Assert.Equal("https://docs.noqaro.com/sdk/reference/diagnostics.html#nqsdk2001", packErr.HelpLink);

            var higherDll = Path.Combine(tempDir, "Avalonia.Higher.dll");
            var olderDll = Path.Combine(tempDir, "Avalonia.Older.dll");
            WriteStubAssembly(higherDll, "Avalonia", new Version(99, 0, 0, 0));
            WriteStubAssembly(olderDll, "Avalonia", new Version(12, 0, 0, 0));

            var errorEngine = new RecordingBuildEngine();
            var errorValidateTask = new ValidateNoqaroSharedAssembliesTask
            {
                BuildEngine = errorEngine,
                ProjectFilePath = Path.Combine(tempDir, "Sample.csproj"),
                ReferencePaths = [CreateReferenceItem(higherDll, "Avalonia", "99.0.0")],
                ExplicitPackageReferences = [new TaskItem("Avalonia")]
            };

            Assert.False(errorValidateTask.Execute());
            var sharedErr = Assert.Single(errorEngine.Errors);
            Assert.Equal("NQSDK1001", sharedErr.Code);
            Assert.Equal("https://docs.noqaro.com/sdk/reference/diagnostics.html#nqsdk1001", sharedErr.HelpLink);

            var warnEngine = new RecordingBuildEngine();
            var warnValidateTask = new ValidateNoqaroSharedAssembliesTask
            {
                BuildEngine = warnEngine,
                ProjectFilePath = Path.Combine(tempDir, "Sample.csproj"),
                ReferencePaths = [CreateReferenceItem(olderDll, "Avalonia", "12.0.0")],
                ExplicitPackageReferences = [new TaskItem("Avalonia")]
            };

            Assert.True(warnValidateTask.Execute());
            Assert.Empty(warnEngine.Errors);
            var sharedWarn = Assert.Single(warnEngine.Warnings);
            Assert.Equal("NQSDK1002", sharedWarn.Code);
            Assert.Equal("https://docs.noqaro.com/sdk/reference/diagnostics.html#nqsdk1002", sharedWarn.HelpLink);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static TaskItem CreateReferenceItem(string path, string packageId, string packageVersion)
    {
        var item = new TaskItem(path);
        item.SetMetadata("NuGetPackageId", packageId);
        item.SetMetadata("NuGetPackageVersion", packageVersion);
        return item;
    }

    private static void WriteStubAssembly(string filePath, string assemblyName, Version version)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(
            0,
            metadata.GetOrAddString(assemblyName + ".dll"),
            metadata.GetOrAddGuid(Guid.NewGuid()),
            default,
            default);
        metadata.AddAssembly(
            metadata.GetOrAddString(assemblyName),
            version,
            default,
            default,
            0,
            AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(
            default,
            default,
            metadata.GetOrAddString("<Module>"),
            default,
            MetadataTokens.FieldDefinitionHandle(1),
            MetadataTokens.MethodDefinitionHandle(1));

        var peBuilder = new ManagedPEBuilder(
            PEHeaderBuilder.CreateLibraryHeader(),
            new MetadataRootBuilder(metadata),
            new BlobBuilder());
        var peBlob = new BlobBuilder();
        peBuilder.Serialize(peBlob);

        using var fs = File.Create(filePath);
        peBlob.WriteContentTo(fs);
    }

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

    private sealed class RecordingBuildEngine : IBuildEngine
    {
        public List<BuildErrorEventArgs> Errors { get; } = [];
        public List<BuildWarningEventArgs> Warnings { get; } = [];

        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => string.Empty;

        public void LogErrorEvent(BuildErrorEventArgs e) => Errors.Add(e);
        public void LogWarningEvent(BuildWarningEventArgs e) => Warnings.Add(e);
        public void LogMessageEvent(BuildMessageEventArgs e) { }
        public void LogCustomEvent(CustomBuildEventArgs e) { }

        public bool BuildProjectFile(
            string projectFileName,
            string[] targetNames,
            IDictionary globalProperties,
            IDictionary targetOutputs) => true;
    }
}
