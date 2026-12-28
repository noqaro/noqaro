using Avalonia;
using Avalonia.Media;

namespace Noqaro.Jewel.Fonts;

public static class JewelAppBuilderExtensions
{
    public const string DefaultFontFamilyName = $"{JewelFontCollection.CollectionKey}#Inter, {JewelFontCollection.CollectionKey}#Noto Sans SC";
    public const string EditorFontFamilyName = $"{JewelFontCollection.CollectionKey}#JetBrains Mono, {JewelFontCollection.CollectionKey}#Noto Sans SC";

    /// <summary>
    /// Registers Noqaro.Jewel.Fonts embedded fonts (Inter, JetBrains Mono, Noto Sans SC).
    /// </summary>
    public static AppBuilder WithJewelFonts(this AppBuilder builder) =>
        builder
            .AfterPlatformServicesSetup(_ => FontManager.Current.AddFontCollection(new JewelFontCollection()))
            .With(new FontManagerOptions
            {
                DefaultFamilyName = DefaultFontFamilyName,
                FontFallbacks =
                [
                    new FontFallback
                    {
                        FontFamily = new FontFamily($"{JewelFontCollection.CollectionKey}#Noto Sans SC"),
                    },
                ],
            });
}
