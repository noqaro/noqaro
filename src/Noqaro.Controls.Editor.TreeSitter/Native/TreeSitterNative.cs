using System.Runtime.InteropServices;

namespace Noqaro.Controls.Editor.TreeSitter;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct TSPoint(uint Row, uint Column);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct TSRange(
    TSPoint StartPoint,
    TSPoint EndPoint,
    uint StartByte,
    uint EndByte);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct TSInputEdit(
    uint StartByte,
    uint OldEndByte,
    uint NewEndByte,
    TSPoint StartPoint,
    TSPoint OldEndPoint,
    TSPoint NewEndPoint);

[StructLayout(LayoutKind.Sequential)]
internal struct TSInput
{
    public void* Payload;
    public delegate* unmanaged[Cdecl]<void*, uint, TSPoint, uint*, byte*> Read;
    public int Encoding; // 0 = TSInputEncodingUTF8
    public IntPtr Decode;
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct TSNode
{
    public readonly uint Context0;
    public readonly uint Context1;
    public readonly uint Context2;
    public readonly uint Context3;
    public readonly IntPtr Id;
    public readonly IntPtr Tree;
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct TSQueryCapture
{
    public readonly TSNode Node;
    public readonly uint Index;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TSQueryMatch
{
    public uint Id;
    public ushort PatternIndex;
    public ushort CaptureCount;
    public TSQueryCapture* Captures;
}

internal enum TSQueryError
{
    None = 0,
    Syntax = 1,
    NodeType = 2,
    Field = 3,
    Capture = 4,
    Structure = 5,
    Language = 6
}

internal static partial class TreeSitterNative
{
    public const string CoreLibrary = "tree-sitter";
    public const int EncodingUtf8 = 0;

    [LibraryImport(CoreLibrary)]
    public static partial IntPtr ts_parser_new();

    [LibraryImport(CoreLibrary)]
    public static partial void ts_parser_delete(IntPtr parser);

    [LibraryImport(CoreLibrary)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static partial bool ts_parser_set_language(IntPtr parser, IntPtr language);

    [LibraryImport(CoreLibrary)]
    public static partial IntPtr ts_parser_parse(IntPtr parser, IntPtr oldTree, TSInput input);

    [LibraryImport(CoreLibrary)]
    public static partial IntPtr ts_tree_copy(IntPtr tree);

    [LibraryImport(CoreLibrary)]
    public static partial void ts_tree_delete(IntPtr tree);

    [LibraryImport(CoreLibrary)]
    public static partial TSNode ts_tree_root_node(IntPtr tree);

    [LibraryImport(CoreLibrary)]
    public static partial void ts_tree_edit(IntPtr tree, in TSInputEdit edit);

    [LibraryImport(CoreLibrary)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static partial bool ts_node_is_null(TSNode node);

    [LibraryImport(CoreLibrary)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static partial bool ts_node_is_named(TSNode node);

    [LibraryImport(CoreLibrary)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static partial bool ts_node_has_error(TSNode node);

    [LibraryImport(CoreLibrary)]
    public static partial IntPtr ts_node_type(TSNode node);

    [LibraryImport(CoreLibrary)]
    public static partial uint ts_node_start_byte(TSNode node);

    [LibraryImport(CoreLibrary)]
    public static partial uint ts_node_end_byte(TSNode node);

    [LibraryImport(CoreLibrary)]
    public static partial TSPoint ts_node_start_point(TSNode node);

    [LibraryImport(CoreLibrary)]
    public static partial TSPoint ts_node_end_point(TSNode node);

    [LibraryImport(CoreLibrary)]
    public static partial TSNode ts_node_parent(TSNode node);

    [LibraryImport(CoreLibrary)]
    public static partial TSNode ts_node_descendant_for_byte_range(TSNode self, uint start, uint end);

    [LibraryImport(CoreLibrary)]
    public static partial TSNode ts_node_named_descendant_for_byte_range(TSNode self, uint start, uint end);

    [LibraryImport(CoreLibrary)]
    public static unsafe partial IntPtr ts_query_new(
        IntPtr language,
        byte* source,
        uint sourceLen,
        out uint errorOffset,
        out TSQueryError errorType);

    [LibraryImport(CoreLibrary)]
    public static partial void ts_query_delete(IntPtr query);

    [LibraryImport(CoreLibrary)]
    public static partial uint ts_query_capture_count(IntPtr query);

    [LibraryImport(CoreLibrary)]
    public static partial IntPtr ts_query_capture_name_for_id(IntPtr query, uint index, out uint length);

    [LibraryImport(CoreLibrary)]
    public static partial IntPtr ts_query_cursor_new();

    [LibraryImport(CoreLibrary)]
    public static partial void ts_query_cursor_delete(IntPtr cursor);

    [LibraryImport(CoreLibrary)]
    public static partial void ts_query_cursor_exec(IntPtr cursor, IntPtr query, TSNode node);

    [LibraryImport(CoreLibrary)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static partial bool ts_query_cursor_set_byte_range(IntPtr cursor, uint startByte, uint endByte);

    [LibraryImport(CoreLibrary)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static partial bool ts_query_cursor_next_match(
        IntPtr cursor,
        out TSQueryMatch match);

    [LibraryImport(CoreLibrary)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static partial bool ts_query_cursor_next_capture(
        IntPtr cursor,
        out TSQueryMatch match,
        out uint captureIndex);

    public static unsafe bool TryLoadLanguageHandle(
        string libraryName,
        string symbolName,
        out IntPtr languageHandle)
    {
        languageHandle = IntPtr.Zero;

        if (!TryLoadGrammarLibrary(libraryName, out IntPtr libHandle))
            return false;

        if (!NativeLibrary.TryGetExport(libHandle, symbolName, out IntPtr fnPtr) || fnPtr == IntPtr.Zero)
            return false;

        var factory = (delegate* unmanaged[Cdecl]<IntPtr>)fnPtr;
        languageHandle = factory();
        return languageHandle != IntPtr.Zero;
    }

    private static bool TryLoadGrammarLibrary(string libraryName, out IntPtr libHandle)
    {
        if (NativeLibrary.TryLoad(libraryName, typeof(TreeSitterNative).Assembly, null, out libHandle))
            return true;

        string baseDir = AppContext.BaseDirectory;
        string fileName = OperatingSystem.IsWindows()
            ? $"{libraryName}.dll"
            : OperatingSystem.IsMacOS()
                ? $"lib{libraryName}.dylib"
                : $"lib{libraryName}.so";

        string rid = RuntimeInformation.RuntimeIdentifier;
        string candidate = Path.Combine(baseDir, "runtimes", rid, "native", fileName);
        if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out libHandle))
            return true;

        string? portableRid = GetPortableRid();
        if (portableRid is not null && !string.Equals(portableRid, rid, StringComparison.Ordinal))
        {
            string portableCandidate = Path.Combine(baseDir, "runtimes", portableRid, "native", fileName);
            if (File.Exists(portableCandidate) && NativeLibrary.TryLoad(portableCandidate, out libHandle))
                return true;
        }

        string flatCandidate = Path.Combine(baseDir, fileName);
        if (File.Exists(flatCandidate) && NativeLibrary.TryLoad(flatCandidate, out libHandle))
            return true;

        libHandle = IntPtr.Zero;
        return false;
    }

    private static string? GetPortableRid()
    {
        string? arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null
        };

        if (arch is null)
            return null;

        if (OperatingSystem.IsWindows())
            return $"win-{arch}";
        if (OperatingSystem.IsLinux())
            return $"linux-{arch}";
        if (OperatingSystem.IsMacOS())
            return $"osx-{arch}";

        return null;
    }
}
