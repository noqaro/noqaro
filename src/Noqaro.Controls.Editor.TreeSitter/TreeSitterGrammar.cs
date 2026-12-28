using System.Collections.Frozen;
using System.Text;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.TreeSitter;

internal sealed class CompiledTreeSitterQuery : IDisposable
{
    private IntPtr _queryPtr;

    public IntPtr Handle => _queryPtr;
    public StyleClassId?[] CaptureStyles { get; }
    public SyntaxSymbolKind?[] CaptureSymbolKinds { get; }
    public int NameCaptureIndex { get; }

    private CompiledTreeSitterQuery(
        IntPtr queryPtr,
        StyleClassId?[] captureStyles,
        SyntaxSymbolKind?[] captureSymbolKinds,
        int nameCaptureIndex)
    {
        _queryPtr = queryPtr;
        CaptureStyles = captureStyles;
        CaptureSymbolKinds = captureSymbolKinds;
        NameCaptureIndex = nameCaptureIndex;
    }

    public static unsafe CompiledTreeSitterQuery Compile(
        IntPtr languageHandle,
        string querySource,
        bool mapStyleClasses,
        bool mapSymbolKinds = false)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(querySource);
        IntPtr queryPtr;
        uint errOffset;
        TSQueryError errType;

        fixed (byte* pSrc = utf8)
        {
            queryPtr = TreeSitterNative.ts_query_new(
                languageHandle,
                pSrc,
                (uint)utf8.Length,
                out errOffset,
                out errType);
        }

        if (queryPtr == IntPtr.Zero)
        {
            string snippet = errOffset < utf8.Length
                ? Encoding.UTF8.GetString(utf8.AsSpan((int)errOffset, Math.Min(48, utf8.Length - (int)errOffset)))
                : "<eof>";
            throw new InvalidOperationException(
                $"Failed to compile Tree-sitter query ({errType}) at byte {errOffset} near '{snippet}'.");
        }

        uint count = TreeSitterNative.ts_query_capture_count(queryPtr);
        StyleClassId?[] styles = mapStyleClasses ? new StyleClassId?[count] : [];
        SyntaxSymbolKind?[] symbolKinds = mapSymbolKinds ? new SyntaxSymbolKind?[count] : [];
        int nameCaptureIndex = -1;

        for (uint i = 0; i < count; i++)
        {
            IntPtr namePtr = TreeSitterNative.ts_query_capture_name_for_id(queryPtr, i, out uint len);
            if (namePtr == IntPtr.Zero || len == 0)
                continue;

            string name = Encoding.UTF8.GetString((byte*)namePtr, (int)len);

            if (mapStyleClasses && TreeSitterGrammar.TryResolveStyleClass(name, out StyleClassId resolved))
                styles[i] = resolved;

            if (mapSymbolKinds)
            {
                if (string.Equals(name, "name", StringComparison.Ordinal))
                    nameCaptureIndex = (int)i;
                else if (SyntaxSymbolNode.TryParseCaptureKind(name, out SyntaxSymbolKind symKind))
                    symbolKinds[i] = symKind;
            }
        }

        return new CompiledTreeSitterQuery(queryPtr, styles, symbolKinds, nameCaptureIndex);
    }

    public void Dispose()
    {
        IntPtr ptr = Interlocked.Exchange(ref _queryPtr, IntPtr.Zero);
        if (ptr != IntPtr.Zero)
            TreeSitterNative.ts_query_delete(ptr);
        GC.SuppressFinalize(this);
    }

    ~CompiledTreeSitterQuery()
    {
        IntPtr ptr = Interlocked.Exchange(ref _queryPtr, IntPtr.Zero);
        if (ptr != IntPtr.Zero)
            TreeSitterNative.ts_query_delete(ptr);
    }
}

/// <summary>
/// Immutable language grammar and query definition for <see cref="TreeSitterParser"/>.
/// </summary>
public sealed class TreeSitterGrammar
{
    private static readonly FrozenDictionary<string, StyleClassId> DefaultCaptureMap =
        new Dictionary<string, StyleClassId>(StringComparer.Ordinal)
        {
            ["keyword"] = StyleClassId.Keyword,
            ["keyword.control"] = StyleClassId.ControlKeyword,
            ["keyword.return"] = StyleClassId.ControlKeyword,
            ["keyword.conditional"] = StyleClassId.ControlKeyword,
            ["keyword.repeat"] = StyleClassId.ControlKeyword,
            ["keyword.modifier"] = StyleClassId.Keyword,
            ["keyword.operator"] = StyleClassId.Keyword,
            ["keyword.type"] = StyleClassId.Keyword,
            ["type"] = StyleClassId.Type,
            ["type.builtin"] = StyleClassId.Type,
            ["constructor"] = StyleClassId.Type,
            ["function"] = StyleClassId.Function,
            ["function.method"] = StyleClassId.Function,
            ["function.builtin"] = StyleClassId.Function,
            ["method"] = StyleClassId.Function,
            ["variable"] = StyleClassId.Variable,
            ["variable.builtin"] = StyleClassId.Keyword,
            ["variable.parameter"] = StyleClassId.Parameter,
            ["parameter"] = StyleClassId.Parameter,
            ["property"] = StyleClassId.Property,
            ["field"] = StyleClassId.Property,
            ["tag"] = StyleClassId.Keyword,
            ["label"] = StyleClassId.Property,
            ["namespace"] = StyleClassId.Type,
            ["module"] = StyleClassId.Type,
            ["string"] = StyleClassId.String,
            ["string.special"] = StyleClassId.String,
            ["character"] = StyleClassId.String,
            ["string.escape"] = StyleClassId.ControlKeyword,
            ["number"] = StyleClassId.Number,
            ["float"] = StyleClassId.Number,
            ["boolean"] = StyleClassId.Keyword,
            ["constant"] = StyleClassId.Number,
            ["constant.builtin"] = StyleClassId.Keyword,
            ["comment"] = StyleClassId.Comment,
            ["operator"] = StyleClassId.Operator,
            ["punctuation"] = StyleClassId.Punctuation,
            ["punctuation.bracket"] = StyleClassId.Punctuation,
            ["punctuation.delimiter"] = StyleClassId.Punctuation,
            ["attribute"] = StyleClassId.Attribute
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private readonly Lock _compileGate = new();
    private CompiledTreeSitterQuery? _compiledHighlightQuery;
    private CompiledTreeSitterQuery? _compiledFoldQuery;
    private CompiledTreeSitterQuery? _compiledOutlineQuery;
    private bool _highlightCompiled;
    private bool _foldCompiled;
    private bool _outlineCompiled;

    public string LanguageId { get; }
    public IntPtr LanguageHandle { get; }
    public string HighlightQuery { get; }
    public string FoldQuery { get; }
    public string OutlineQuery { get; }
    public TextEditingOptions EditingOptions { get; }
    public bool HasOutlineQuery => !string.IsNullOrWhiteSpace(OutlineQuery);

    public TreeSitterGrammar(
        string languageId,
        IntPtr languageHandle,
        string highlightQuery,
        string foldQuery = "",
        string outlineQuery = "",
        TextEditingOptions? editingOptions = null)
    {
        if (string.IsNullOrWhiteSpace(languageId))
            throw new ArgumentException("Language ID is required.", nameof(languageId));
        if (languageHandle == IntPtr.Zero)
            throw new ArgumentException("Native TSLanguage handle cannot be zero.", nameof(languageHandle));

        LanguageId = languageId;
        LanguageHandle = languageHandle;
        HighlightQuery = highlightQuery;
        FoldQuery = foldQuery;
        OutlineQuery = outlineQuery;
        EditingOptions = editingOptions ?? ResolveDefaultEditingOptions(languageId);
    }

    public static TextEditingOptions ResolveDefaultEditingOptions(string languageId) =>
        languageId.ToLowerInvariant() switch
        {
            "python" => TextEditingOptions.Default with
            {
                LineCommentPrefix = "#",
                IndentBlockPairs = "{}[]()"
            },
            "toml" or "bash" or "sh" => TextEditingOptions.Default with
            {
                LineCommentPrefix = "#"
            },
            "rust" => TextEditingOptions.Default with
            {
                AutoClosingPairs = "()[]{}\"\"``"
            },
            "go" => TextEditingOptions.Default with
            {
                InsertSpaces = false,
                TabSize = 4
            },
            "javascript" or "typescript" or "tsx" or "json" or "css" => TextEditingOptions.Default with
            {
                TabSize = 2
            },
            "html" => TextEditingOptions.Default with
            {
                TabSize = 2,
                LineCommentPrefix = string.Empty
            },
            _ => TextEditingOptions.Default
        };

    internal CompiledTreeSitterQuery? GetCompiledHighlightQuery()
    {
        if (_highlightCompiled)
            return _compiledHighlightQuery;

        lock (_compileGate)
        {
            if (!_highlightCompiled)
            {
                if (!string.IsNullOrWhiteSpace(HighlightQuery))
                    _compiledHighlightQuery = CompiledTreeSitterQuery.Compile(LanguageHandle, HighlightQuery, mapStyleClasses: true);
                _highlightCompiled = true;
            }
            return _compiledHighlightQuery;
        }
    }

    internal CompiledTreeSitterQuery? GetCompiledFoldQuery()
    {
        if (_foldCompiled)
            return _compiledFoldQuery;

        lock (_compileGate)
        {
            if (!_foldCompiled)
            {
                if (!string.IsNullOrWhiteSpace(FoldQuery))
                    _compiledFoldQuery = CompiledTreeSitterQuery.Compile(LanguageHandle, FoldQuery, mapStyleClasses: false);
                _foldCompiled = true;
            }
            return _compiledFoldQuery;
        }
    }

    internal CompiledTreeSitterQuery? GetCompiledOutlineQuery()
    {
        if (_outlineCompiled)
            return _compiledOutlineQuery;

        lock (_compileGate)
        {
            if (!_outlineCompiled)
            {
                if (!string.IsNullOrWhiteSpace(OutlineQuery))
                {
                    _compiledOutlineQuery = CompiledTreeSitterQuery.Compile(
                        LanguageHandle,
                        OutlineQuery,
                        mapStyleClasses: false,
                        mapSymbolKinds: true);
                }
                _outlineCompiled = true;
            }
            return _compiledOutlineQuery;
        }
    }

    public static bool TryResolveStyleClass(string captureName, out StyleClassId styleClass)
    {
        if (DefaultCaptureMap.TryGetValue(captureName, out styleClass))
            return true;

        int dot = captureName.IndexOf('.');
        if (dot > 0 && DefaultCaptureMap.TryGetValue(captureName[..dot], out styleClass))
            return true;

        styleClass = default;
        return false;
    }

    public static bool TryLoadFromLibrary(
        string languageId,
        string libraryName,
        string entrySymbol,
        string highlightQuery,
        string foldQuery,
        out TreeSitterGrammar? grammar,
        string outlineQuery = "",
        TextEditingOptions? editingOptions = null)
    {
        if (TreeSitterNative.TryLoadLanguageHandle(libraryName, entrySymbol, out IntPtr handle))
        {
            grammar = new TreeSitterGrammar(languageId, handle, highlightQuery, foldQuery, outlineQuery, editingOptions);
            return true;
        }

        grammar = null;
        return false;
    }
}
