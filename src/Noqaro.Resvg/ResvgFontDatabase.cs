namespace Noqaro.Resvg;

public static unsafe class ResvgFontDatabase
{
    private static readonly Lock Gate = new();
    private static nint _options;

    internal static nint GetOrCreateOptions()
    {
        lock (Gate)
        {
            if (_options != 0)
                return _options;

            var opt = NativeMethods.OptionsCreate();
            NativeMethods.OptionsLoadSystemFonts(opt);
            _options = opt;
            return opt;
        }
    }

    public static void LoadFontData(ReadOnlySpan<byte> fontBytes)
    {
        if (fontBytes.IsEmpty)
            return;

        lock (Gate)
        {
            var opt = GetOrCreateOptions();
            fixed (byte* ptr = fontBytes)
                NativeMethods.OptionsLoadFontData(opt, ptr, (nuint)fontBytes.Length);
        }
    }
}
