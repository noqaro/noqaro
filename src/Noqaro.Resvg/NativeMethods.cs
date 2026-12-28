using System.Reflection;
using System.Runtime.InteropServices;

namespace Noqaro.Resvg;

[StructLayout(LayoutKind.Sequential)]
internal struct ResvgTransform(float a, float b, float c, float d, float e, float f)
{
    public float A = a;
    public float B = b;
    public float C = c;
    public float D = d;
    public float E = e;
    public float F = f;

    public static ResvgTransform Scale(float sx, float sy) => new(sx, 0, 0, sy, 0, 0);
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct ResvgSize(float width, float height)
{
    private readonly float _width = width;
    private readonly float _height = height;

    public float Width => _width;
    public float Height => _height;

    public bool IsValid => _width > 0 && _height > 0 && float.IsFinite(_width) && float.IsFinite(_height);
}

internal static unsafe partial class NativeMethods
{
    private const string LibraryName = "resvg";

    static NativeMethods()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, ResolveLibrary);
    }

    private static nint ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
            return 0;

        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out nint handle))
            return handle;

        if (GetPortableNativeRelativePath() is { } relativePath)
        {
            string baseCandidate = Path.Combine(AppContext.BaseDirectory, relativePath);
            if (File.Exists(baseCandidate) && NativeLibrary.TryLoad(baseCandidate, out handle))
                return handle;

            string? asmDir = Path.GetDirectoryName(assembly.Location);
            if (!string.IsNullOrEmpty(asmDir))
            {
                string asmCandidate = Path.Combine(asmDir, relativePath);
                if (File.Exists(asmCandidate) && NativeLibrary.TryLoad(asmCandidate, out handle))
                    return handle;
            }
        }

        return 0;
    }

    private static string? GetPortableNativeRelativePath()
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
            return Path.Combine("runtimes", $"win-{arch}", "native", "resvg.dll");
        if (OperatingSystem.IsLinux())
            return Path.Combine("runtimes", $"linux-{arch}", "native", "libresvg.so");
        if (OperatingSystem.IsMacOS())
            return Path.Combine("runtimes", $"osx-{arch}", "native", "libresvg.dylib");

        return null;
    }

    [LibraryImport(LibraryName, EntryPoint = "resvg_options_create")]
    internal static partial nint OptionsCreate();

    [LibraryImport(LibraryName, EntryPoint = "resvg_options_load_system_fonts")]
    internal static partial void OptionsLoadSystemFonts(nint opt);

    [LibraryImport(LibraryName, EntryPoint = "resvg_options_load_font_data")]
    internal static partial void OptionsLoadFontData(nint opt, byte* data, nuint len);

    [LibraryImport(LibraryName, EntryPoint = "resvg_options_set_font_family", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void OptionsSetFontFamily(nint opt, string family);

    [LibraryImport(LibraryName, EntryPoint = "resvg_options_set_sans_serif_family", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void OptionsSetSansSerifFamily(nint opt, string family);

    [LibraryImport(LibraryName, EntryPoint = "resvg_options_destroy")]
    internal static partial void OptionsDestroy(nint opt);

    [LibraryImport(LibraryName, EntryPoint = "resvg_parse_tree_from_data")]
    internal static partial int ParseTreeFromData(byte* data, nuint len, nint opt, out nint tree);

    [LibraryImport(LibraryName, EntryPoint = "resvg_get_image_size")]
    internal static partial ResvgSize GetImageSize(nint tree);

    [LibraryImport(LibraryName, EntryPoint = "resvg_render")]
    internal static partial void Render(nint tree, ResvgTransform transform, uint width, uint height, byte* pixmap);

    [LibraryImport(LibraryName, EntryPoint = "resvg_tree_destroy")]
    internal static partial void TreeDestroy(nint tree);
}
