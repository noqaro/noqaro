using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Reflection;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Nerdbank.MessagePack;
using Nerdbank.Streams;
using Noqaro.Extensibility.Generators;
using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;
using PolyType;
using StreamJsonRpc;
using Diagnostic = Microsoft.CodeAnalysis.Diagnostic;
using DiagnosticSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace Noqaro.E2E.Tests.Harness;

internal sealed record CompiledExtensionResult(
    string AssemblyName,
    string OutputDirectory,
    string AssemblyPath,
    string? PackagePath,
    ImmutableArray<Diagnostic> CompilationDiagnostics,
    ImmutableArray<Diagnostic> AnalyzerDiagnostics,
    ImmutableArray<string> GeneratedSources)
{
    public bool Succeeded =>
        !CompilationDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) &&
        !AnalyzerDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

internal static class ExtensionTestCompiler
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> BaseReferences = new(BuildBaseReferences);

    public static async Task<CompiledExtensionResult> CompileAsync(
        string assemblyName,
        string sourceCode,
        string outputDir,
        IEnumerable<string>? additionalReferencePaths = null,
        bool pack = false,
        IReadOnlyDictionary<string, string>? extraFiles = null,
        string version = "1.0.0",
        string? sdkRange = null,
        string? runtimeIdentifier = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDir);
        var assemblyPath = Path.Combine(outputDir, $"{assemblyName}.dll");

        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var syntaxTrees = new List<SyntaxTree>
        {
            CSharpSyntaxTree.ParseText(sourceCode, parseOptions, path: $"{assemblyName}.cs", cancellationToken: ct)
        };
        if (!sourceCode.Contains("AssemblyInformationalVersion", StringComparison.Ordinal))
        {
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(
                $"[assembly: System.Reflection.AssemblyInformationalVersion(\"{version}\")]",
                parseOptions,
                path: $"{assemblyName}.AssemblyInfo.cs",
                cancellationToken: ct));
        }

        var references = BaseReferences.Value;
        if (additionalReferencePaths is not null)
        {
            var extra = additionalReferencePaths
                .Where(File.Exists)
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
            references = [.. references, .. extra];
        }

        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            deterministic: true);

        var compilation = CSharpCompilation.Create(
            assemblyName,
            syntaxTrees,
            references,
            compilationOptions);

        ImmutableArray<AdditionalText> additionalTexts = extraFiles is null
            ? []
            : [.. extraFiles
                .Where(static kv => kv.Key.EndsWith(".ftl", StringComparison.OrdinalIgnoreCase))
                .Select(kv => (AdditionalText)new InMemoryAdditionalText(Path.Combine(outputDir, kv.Key), kv.Value))];

        ImmutableArray<ISourceGenerator> generators = LoadGenerators();

        var driver = CSharpGeneratorDriver.Create(generators, additionalTexts: additionalTexts, parseOptions: parseOptions);
        driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var updatedCompilation,
            out var generatorDiagnostics,
            ct);

        var generatedSources = driver.GetRunResult().Results
            .SelectMany(r => r.GeneratedSources)
            .Select(s => s.SourceText.ToString())
            .ToImmutableArray();

        ImmutableArray<Diagnostic> analyzerDiagnostics = [];
        var compDiagnostics = updatedCompilation.GetDiagnostics(ct)
            .AddRange(generatorDiagnostics);

        string? packagePath = null;
        if (!compDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            var emitResult = updatedCompilation.Emit(assemblyPath, cancellationToken: ct);
            compDiagnostics = compDiagnostics.AddRange(emitResult.Diagnostics);

            if (emitResult.Success && extraFiles is not null)
            {
                foreach (var (relativePath, content) in extraFiles)
                {
                    var dest = Path.Combine(outputDir, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    await File.WriteAllTextAsync(dest, content, ct).ConfigureAwait(false);
                }
            }

            if (emitResult.Success && pack)
            {
                var targetZip = runtimeIdentifier is null
                    ? Path.Combine(outputDir, $"{assemblyName}-{version}{HostContract.PackageFileExtension}")
                    : null;
                (packagePath, _) = ExtensionPackageBuilder.Pack(outputDir, targetZip, sdkRangeOverride: sdkRange, runtimeIdentifier: runtimeIdentifier);
            }
            else if (emitResult.Success && !analyzerDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                ExtensionPackageBuilder.WriteDirectoryManifest(outputDir, assemblyPath, sdkRangeOverride: sdkRange, runtimeIdentifier: runtimeIdentifier);
            }
        }

        return new CompiledExtensionResult(
            assemblyName,
            outputDir,
            assemblyPath,
            packagePath,
            compDiagnostics,
            analyzerDiagnostics,
            generatedSources);
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content);

        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    private static readonly Lazy<ImmutableArray<ISourceGenerator>> CachedGenerators = new(BuildGenerators);

    private static ImmutableArray<ISourceGenerator> LoadGenerators() => CachedGenerators.Value;

    private static ImmutableArray<ISourceGenerator> BuildGenerators()
    {
        var list = ImmutableArray.CreateBuilder<ISourceGenerator>();
        list.Add(new NoqaroL10nGenerator().AsSourceGenerator());

        foreach (var meta in typeof(ExtensionTestCompiler).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (meta.Key is not ("PolyTypeSourceGeneratorPath" or "StreamJsonRpcGeneratorPath" or "CommunityToolkitMvvmGeneratorPath") ||
                string.IsNullOrWhiteSpace(meta.Value) ||
                !File.Exists(meta.Value))
            {
                continue;
            }

            try
            {
                var asm = Assembly.LoadFrom(meta.Value);
                foreach (var type in asm.GetTypes())
                {
                    if (type.IsAbstract || type.IsInterface || type.GetConstructor(Type.EmptyTypes) is null)
                        continue;

                    if (typeof(IIncrementalGenerator).IsAssignableFrom(type))
                        list.Add(((IIncrementalGenerator)Activator.CreateInstance(type)!).AsSourceGenerator());
                    else if (typeof(ISourceGenerator).IsAssignableFrom(type))
                        list.Add((ISourceGenerator)Activator.CreateInstance(type)!);
                }
            }
            catch
            {
                // Best-effort optional generator discovery
            }
        }

        return list.ToImmutable();
    }

    private static ImmutableArray<MetadataReference> BuildBaseReferences()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var refs = ImmutableArray.CreateBuilder<MetadataReference>();

        HashSet<string> excludedHostAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "Noqaro.Workbench.dll",
            "Noqaro.dll",
            "Noqaro.E2E.Tests.dll"
        };

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var fileName = Path.GetFileName(path);
                if (File.Exists(path) && !excludedHostAssemblies.Contains(fileName) && seen.Add(fileName))
                    refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        Type[] anchorTypes =
        [
            typeof(ExtensionId),
            typeof(NoqaroExtension),
            typeof(IEditorSession),
            typeof(CommunityToolkit.Mvvm.Input.IRelayCommand),
            typeof(Noqaro.Jewel.Controls.IconActionButton),
            typeof(R3.Observable),
            typeof(Zio.IFileSystemAsync),
            typeof(Avalonia.Controls.Control),
            typeof(Avalonia.AvaloniaObject),
            typeof(Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions),
            typeof(Microsoft.Extensions.Hosting.IHostedService),
            typeof(Microsoft.Extensions.Options.IOptionsMonitor<>),
            typeof(Microsoft.Extensions.Logging.ILogger),
            typeof(JsonRpc),
            typeof(MessagePackSerializer),
            typeof(FullDuplexStream),
            typeof(IShapeable<>),
            typeof(IDuplexPipe)
        ];

        foreach (var type in anchorTypes)
        {
            var loc = type.Assembly.Location;
            if (!string.IsNullOrEmpty(loc) && File.Exists(loc) && seen.Add(Path.GetFileName(loc)))
                refs.Add(MetadataReference.CreateFromFile(loc));
        }

        return refs.ToImmutable();
    }
}
