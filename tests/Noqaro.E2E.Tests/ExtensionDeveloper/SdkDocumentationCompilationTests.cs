using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Noqaro.E2E.Tests.Harness;
using Xunit;

namespace Noqaro.E2E.Tests.ExtensionDeveloper;

public sealed partial class SdkDocumentationCompilationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"noqaro-doc-snippets-{Guid.NewGuid():N}");

    [GeneratedRegex(@"```csharp\r?\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex CSharpBlockRegex();

    [Fact]
    public async Task AllSdkMarkdownCSharpSnippets_CompileAgainstCurrentExtensibilityContracts()
    {
        var ct = TestContext.Current.CancellationToken;
        var repoRoot = FindRepoRoot();
        var sdkDocsRoot = Path.Combine(repoRoot, "docs", "sdk");

        var mdFiles = Directory.EnumerateFiles(sdkDocsRoot, "*.md", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}_site{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}api{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.NotEmpty(mdFiles);

        var sharedFtl = """
            ext-name = Sample Extension
            ext-description = Sample Description
            cmd-greet = Say Hello
            cmd-greet-description = Greeting command
            greet-user = Hello, { $user }! Count: { $count }
            account-cloud = Cloud Account
            tw-inspector = Inspector
            tw-contextual = Contextual Tools
            tw-action-filter = Filter
            tw-action-clear = Clear
            fs-cloud = Cloud FS
            settings-page-title = General
            settings-page-description = General settings
            doc-todo = Todo Document
            editor-board = Todo Board
            cmd-undo = Undo
            cmd-redo = Redo
            dep-core-reason = Requires core Git repository services
            rec-mermaid-reason = Unlocks Mermaid diagram rendering
            """;

        var failures = new List<string>();
        var compiledFileCount = 0;

        foreach (var mdFile in mdFiles)
        {
            var markdown = await File.ReadAllTextAsync(mdFile, ct);
            var matches = CSharpBlockRegex().Matches(markdown);
            if (matches.Count == 0)
                continue;

            compiledFileCount++;
            var relPath = Path.GetRelativePath(repoRoot, mdFile).Replace('\\', '/');
            var asmName = markdown.Contains("namespace Acme.Hello;", StringComparison.Ordinal)
                ? "Acme.Hello"
                : "DocSnippet_" + compiledFileCount;
            var source = BuildHarnessSource(relPath, asmName, matches.Select(static m => m.Groups[1].Value).ToArray());

            var result = await ExtensionTestCompiler.CompileAsync(
                asmName,
                source,
                Path.Combine(_tempDir, asmName),
                extraFiles: new Dictionary<string, string>
                {
                    ["locales/en.ftl"] = sharedFtl
                },
                ct: ct);

            if (!result.Succeeded)
            {
                var errors = result.CompilationDiagnostics
                    .Concat(result.AnalyzerDiagnostics)
                    .Where(static d => d.Severity == DiagnosticSeverity.Error)
                    .Select(static d => $"  - {d.Id}: {d.GetMessage()} (line {d.Location.GetLineSpan().StartLinePosition.Line + 1})");
                failures.Add($"{relPath}:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
            }
        }

        Assert.True(compiledFileCount >= 10, $"Expected at least 10 SDK markdown files with C# blocks, found {compiledFileCount}.");
        Assert.True(failures.Count == 0, $"SDK documentation C# snippet compilation failed:{Environment.NewLine}{string.Join(Environment.NewLine + Environment.NewLine, failures)}");
    }

    private static string BuildHarnessSource(string relPath, string asmName, IReadOnlyList<string> blocks)
    {
        var usings = new HashSet<string>(StringComparer.Ordinal)
        {
            "using System;",
            "using System.Collections.Frozen;",
            "using System.Collections.Generic;",
            "using System.Collections.Immutable;",
            "using System.IO;",
            "using System.Text;",
            "using System.Threading;",
            "using System.Threading.Tasks;",
            "using Avalonia.Controls;",
            "using CommunityToolkit.Mvvm.ComponentModel;",
            "using CommunityToolkit.Mvvm.Input;",
            "using Microsoft.Extensions.DependencyInjection;",
            "using Microsoft.Extensions.Hosting;",
            "using Microsoft.Extensions.Options;",
            "using Noqaro.Extensibility;",
            "using PolyType;",
            "using R3;",
            "using StreamJsonRpc;",
            "using Zio;",
            "using Zio.FileSystems;"
        };

        var typeDecls = new StringBuilder();
        var fieldDecls = new StringBuilder();
        var methods = new StringBuilder();
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var hasMyOptions = blocks.Any(static b => b.Contains("class MyOptions", StringComparison.Ordinal));
        var optionsParamType = hasMyOptions ? "IWritableOptions<MyOptions>" : "IWritableOptions<DocStubOptions>";

        for (var i = 0; i < blocks.Count; i++)
        {
            var tree = CSharpSyntaxTree.ParseText(blocks[i], parseOptions);
            var root = tree.GetCompilationUnitRoot();

            foreach (var u in root.Usings)
                usings.Add(u.ToFullString().Trim());

            var blockStatements = new StringBuilder();
            foreach (var member in root.Members)
            {
                if (member is GlobalStatementSyntax gs)
                {
                    blockStatements.AppendLine(gs.Statement.ToFullString());
                }
                else if (member is FileScopedNamespaceDeclarationSyntax fileNs)
                {
                    foreach (var inner in fileNs.Members)
                        typeDecls.AppendLine(inner.ToFullString());
                }
                else if (member is FieldDeclarationSyntax field)
                {
                    fieldDecls.AppendLine(field.ToFullString());
                }
                else if (member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax or NamespaceDeclarationSyntax)
                {
                    typeDecls.AppendLine(member.ToFullString());
                }
                else
                {
                    // Standalone method/property member snippet inside a class
                    typeDecls.AppendLine($"public sealed class MemberHolder_{i} : IAsyncDisposable {{ {member.ToFullString()} public CompositeDisposable _disposables = new(); public ValueTask DisposeAsync() => ValueTask.CompletedTask; }}");
                }
            }

            if (blockStatements.Length > 0)
            {
                methods.AppendLine($$"""
                        public static async Task Snippet_{{i}}(
                            IExtensionApplicationBuilder builder,
                            ISecrets secrets,
                            IWorkspace workspace,
                            INotifications notifications,
                            IDialogs dialogs,
                            IAccounts accounts,
                            IUriCallbacks uriCallbacks,
                            IServiceBroker serviceBroker,
                            ISettings settings,
                            ILocalization localization,
                            ILocalization loc,
                            IExtensionInfo extensionInfo,
                            IEditors editors,
                            IViewTabs viewTabs,
                            IToolWindows toolWindows,
                            {{optionsParamType}} options,
                            string instanceKey,
                            CancellationToken ct)
                        {
                            await Task.CompletedTask;
                    {{blockStatements}}
                        }
                    """);
            }
        }

        var hasExtensionAttr = blocks.Any(static b => b.Contains("[Extension(", StringComparison.Ordinal));
        var stubExtensionClass = hasExtensionAttr
            ? string.Empty
            : """
              [Extension("doc.harness", "ext-name", Publisher = "Noqaro Docs", License = "MIT", Support = "https://noqaro.dev/support")]
              public sealed class DocHarnessExtension : NoqaroExtension
              {
                  public override void Configure(IExtensionApplicationBuilder builder) { }
              }
              """;

        return $$"""
            // Source: {{relPath}}
            {{string.Join(Environment.NewLine, usings)}}

            namespace {{asmName}};

            {{typeDecls}}

            public sealed class DocStubOptions
            {
                public bool ShowTimestamps { get; set; }
            }

            public sealed class SyncService : BackgroundService
            {
                protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
            }

            public sealed class InspectorViewModel : IToolWindow;
            public sealed class InspectorView : UserControl;
            public sealed class MySettingsViewModel : ISettingsPage;
            public sealed class MySettingsView : UserControl;

            public sealed class TodoContextualViewModel : IContextualToolWindow
            {
                public ReadOnlyReactiveProperty<bool> IsAvailable { get; } = new ReactiveProperty<bool>(true);
            }
            public sealed class TodoContextualView : UserControl;

            public sealed class CloudAccountProvider : IAccountProvider
            {
                public Task<ImmutableArray<AccountInfo>> GetAccountsAsync(CancellationToken ct = default) =>
                    Task.FromResult<ImmutableArray<AccountInfo>>([]);
                public Task<AccountSessionResult> GetSessionAsync(AccountSessionOptions options, CancellationToken ct = default) =>
                    Task.FromResult<AccountSessionResult>(new AccountProviderUnavailable(new AccountProviderId("acme.auth/cloud")));
                public Task<AccountSignOutResult> SignOutAsync(string accountId, CancellationToken ct = default) =>
                    Task.FromResult<AccountSignOutResult>(new AccountNotFound(new AccountProviderId("acme.auth/cloud"), accountId));
            }

            public sealed class CloudFileSystem() : ComposeFileSystemAsync(new MemoryFileSystemAsync())
            {
                protected override UPath ConvertPathToDelegate(UPath path) => path;
                protected override UPath ConvertPathFromDelegate(UPath path) => path;
            }

            {{stubExtensionClass}}

            public static partial class DocSnippetHarness
            {
                public static readonly SecretKey ApiTokenKey = new("api-token");
                {{fieldDecls}}
            {{methods}}
            }
            """;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Noqaro.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, "docs")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }
}
