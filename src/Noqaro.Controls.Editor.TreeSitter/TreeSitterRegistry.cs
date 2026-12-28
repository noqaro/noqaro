using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.TreeSitter;

/// <summary>
/// Descriptor for a lazily-loaded Tree-sitter grammar.
/// </summary>
public sealed record TreeSitterGrammarDescriptor(
    string LanguageId,
    ImmutableArray<string> FileExtensions,
    ImmutableArray<string> Aliases,
    string LibraryName,
    string EntrySymbol,
    Func<string> LoadHighlightQuery,
    Func<string>? LoadFoldQuery = null,
    Func<string>? LoadOutlineQuery = null,
    TextEditingOptions? EditingOptions = null);

/// <summary>
/// Thread-safe registry resolving <see cref="TreeSitterGrammar"/> instances by language ID, alias, or file extension.
/// </summary>
public sealed class TreeSitterRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, TreeSitterGrammarDescriptor> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliasToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _extToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TreeSitterGrammar> _loadedCache = new(StringComparer.OrdinalIgnoreCase);

    public static TreeSitterRegistry Default { get; } = CreateDefault();

    public static TreeSitterRegistry CreateDefault()
    {
        var registry = new TreeSitterRegistry();

        RegisterBuiltIn(registry, "csharp", [".cs", ".csx"], ["cs", "c#"], "tree-sitter-c-sharp", "tree_sitter_c_sharp");
        RegisterBuiltIn(registry, "json", [".json", ".jsonc", ".slnf"], ["jsonc"], "tree-sitter-json", "tree_sitter_json");
        RegisterBuiltIn(registry, "toml", [".toml"], [], "tree-sitter-toml", "tree_sitter_toml");
        RegisterBuiltIn(registry, "javascript", [".js", ".mjs", ".cjs", ".jsx"], ["js", "jsx"], "tree-sitter-javascript", "tree_sitter_javascript");
        RegisterBuiltIn(registry, "typescript", [".ts", ".mts", ".cts"], ["ts"], "tree-sitter-typescript", "tree_sitter_typescript");
        RegisterBuiltIn(registry, "tsx", [".tsx"], [], "tree-sitter-tsx", "tree_sitter_tsx");
        RegisterBuiltIn(registry, "html", [".html", ".htm"], ["htm"], "tree-sitter-html", "tree_sitter_html");
        RegisterBuiltIn(registry, "css", [".css"], [], "tree-sitter-css", "tree_sitter_css");
        RegisterBuiltIn(registry, "python", [".py", ".pyi", ".pyw"], ["py"], "tree-sitter-python", "tree_sitter_python");
        RegisterBuiltIn(registry, "rust", [".rs"], ["rs"], "tree-sitter-rust", "tree_sitter_rust");
        RegisterBuiltIn(registry, "go", [".go"], ["golang"], "tree-sitter-go", "tree_sitter_go");
        RegisterBuiltIn(registry, "c", [".c", ".h"], [], "tree-sitter-c", "tree_sitter_c");
        RegisterBuiltIn(registry, "cpp", [".cpp", ".hpp", ".cc", ".cxx", ".hxx"], ["c++"], "tree-sitter-cpp", "tree_sitter_cpp");
        RegisterBuiltIn(registry, "bash", [".sh", ".bash", ".zsh"], ["sh", "shell", "zsh"], "tree-sitter-bash", "tree_sitter_bash");

        return registry;
    }

    private static void RegisterBuiltIn(
        TreeSitterRegistry registry,
        string languageId,
        ImmutableArray<string> extensions,
        ImmutableArray<string> aliases,
        string libraryName,
        string entrySymbol)
    {
        registry.Register(new TreeSitterGrammarDescriptor(
            LanguageId: languageId,
            FileExtensions: extensions,
            Aliases: aliases,
            LibraryName: libraryName,
            EntrySymbol: entrySymbol,
            LoadHighlightQuery: () => LoadEmbeddedQuery($"{languageId}.highlights.scm"),
            LoadFoldQuery: () => LoadEmbeddedQuery($"{languageId}.folds.scm"),
            LoadOutlineQuery: () => LoadEmbeddedQuery($"{languageId}.outline.scm")));
    }

    public ImmutableArray<TreeSitterGrammarDescriptor> GetDescriptors()
    {
        lock (_gate)
        {
            return [.. _byId.Values];
        }
    }

    public void Register(TreeSitterGrammarDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (string.IsNullOrWhiteSpace(descriptor.LanguageId))
            throw new ArgumentException("LanguageId is required.", nameof(descriptor));

        lock (_gate)
        {
            _byId[descriptor.LanguageId] = descriptor;
            _loadedCache.Remove(descriptor.LanguageId);

            foreach (string alias in descriptor.Aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                    _aliasToId[alias.Trim()] = descriptor.LanguageId;
            }

            foreach (string ext in descriptor.FileExtensions)
            {
                if (!string.IsNullOrWhiteSpace(ext))
                {
                    string normalized = ext.StartsWith('.') ? ext : "." + ext;
                    _extToId[normalized] = descriptor.LanguageId;
                }
            }
        }
    }

    public int RegisterDirectory(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
            return 0;

        int registered = 0;
        foreach (string manifestPath in Directory.EnumerateFiles(rootDirectory, "grammar.json", SearchOption.AllDirectories))
        {
            if (TryParseManifest(manifestPath, out TreeSitterGrammarDescriptor? desc) && desc is not null)
            {
                Register(desc);
                registered++;
            }
        }

        return registered;
    }

    public bool TryGetByLanguageId(string? languageId, out TreeSitterGrammar? grammar)
    {
        if (string.IsNullOrWhiteSpace(languageId))
        {
            grammar = null;
            return false;
        }

        string key = languageId.Trim();
        TreeSitterGrammarDescriptor? descriptor;

        lock (_gate)
        {
            if (_aliasToId.TryGetValue(key, out string? canonical))
                key = canonical;

            if (_loadedCache.TryGetValue(key, out grammar))
                return true;

            if (!_byId.TryGetValue(key, out descriptor))
            {
                grammar = null;
                return false;
            }
        }

        if (TreeSitterGrammar.TryLoadFromLibrary(
                descriptor.LanguageId,
                descriptor.LibraryName,
                descriptor.EntrySymbol,
                descriptor.LoadHighlightQuery(),
                descriptor.LoadFoldQuery?.Invoke() ?? string.Empty,
                out grammar,
                descriptor.LoadOutlineQuery?.Invoke() ?? string.Empty,
                descriptor.EditingOptions) && grammar is not null)
        {
            lock (_gate)
            {
                _loadedCache[descriptor.LanguageId] = grammar;
            }
            return true;
        }

        grammar = null;
        return false;
    }

    public bool TryGetByFilePath(string? filePath, out TreeSitterGrammar? grammar)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            grammar = null;
            return false;
        }

        string ext = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(ext))
        {
            grammar = null;
            return false;
        }

        string? langId;
        lock (_gate)
        {
            _extToId.TryGetValue(ext, out langId);
        }

        return TryGetByLanguageId(langId, out grammar);
    }

    private static bool TryParseManifest(string manifestPath, out TreeSitterGrammarDescriptor? descriptor)
    {
        descriptor = null;
        string? dir = Path.GetDirectoryName(manifestPath);
        if (dir is null)
            return false;

        try
        {
            using FileStream stream = File.OpenRead(manifestPath);
            using JsonDocument doc = JsonDocument.Parse(stream);
            JsonElement root = doc.RootElement;

            if (!root.TryGetProperty("languageId", out JsonElement idEl) || idEl.GetString() is not { Length: > 0 } langId ||
                !root.TryGetProperty("library", out JsonElement libEl) || libEl.GetString() is not { Length: > 0 } library ||
                !root.TryGetProperty("symbol", out JsonElement symEl) || symEl.GetString() is not { Length: > 0 } symbol)
            {
                return false;
            }

            ImmutableArray<string> extensions = ReadStringArray(root, "extensions");
            ImmutableArray<string> aliases = ReadStringArray(root, "aliases");

            string resolvedLib = Path.IsPathRooted(library) ? library : Path.Combine(dir, library);
            string libArg = File.Exists(resolvedLib) ? resolvedLib : library;

            string hlPath = Path.Combine(dir, "highlights.scm");
            string foldPath = Path.Combine(dir, "folds.scm");
            string outlinePath = Path.Combine(dir, "outline.scm");

            descriptor = new TreeSitterGrammarDescriptor(
                LanguageId: langId,
                FileExtensions: extensions,
                Aliases: aliases,
                LibraryName: libArg,
                EntrySymbol: symbol,
                LoadHighlightQuery: () => File.Exists(hlPath) ? File.ReadAllText(hlPath) : string.Empty,
                LoadFoldQuery: () => File.Exists(foldPath) ? File.ReadAllText(foldPath) : string.Empty,
                LoadOutlineQuery: () => File.Exists(outlinePath) ? File.ReadAllText(outlinePath) : string.Empty);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static ImmutableArray<string> ReadStringArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return [];

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.GetString() is { Length: > 0 } s)
                builder.Add(s);
        }
        return builder.ToImmutable();
    }

    private static string LoadEmbeddedQuery(string relativeDotPath)
    {
        Assembly asm = typeof(TreeSitterRegistry).Assembly;
        string fullName = $"Noqaro.Controls.Editor.TreeSitter.Queries.{relativeDotPath}";
        using Stream? stream = asm.GetManifestResourceStream(fullName);
        if (stream is null)
            return string.Empty;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
