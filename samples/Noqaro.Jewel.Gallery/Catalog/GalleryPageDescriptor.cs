using Avalonia.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Catalog;

public sealed record GalleryPageDescriptor(
    string Id,
    string Title,
    string Subtitle,
    GalleryCategory Category,
    IconKey Icon,
    Func<Control> Factory);
