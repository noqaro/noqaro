using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Shell.Chrome;

public enum ThemeMode
{
    System,
    Light,
    Dark
}

public enum ToolStripeLabelMode
{
    IconAndText,
    IconOnly
}

public enum BackgroundPlacement
{
    Fill,
    Fit,
    Center,
    Tile
}

public enum BackgroundAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    Center,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

[Flags]
public enum BackgroundFlip
{
    None = 0,
    Horizontal = 1,
    Vertical = 2,
    Both = Horizontal | Vertical
}

public sealed record WorkbenchBackgroundSettings
{
    public const int DefaultOpacity = 15;
    public const int MaxRecentImages = 10;

    private readonly ResourceUri? _imageUri;
    private readonly int _opacity = DefaultOpacity;
    private readonly ImmutableArray<ResourceUri> _recentImages = [];

    public static WorkbenchBackgroundSettings Empty { get; } = new();

    public ResourceUri? ImageUri
    {
        get => _imageUri;
        init => _imageUri = value is { IsInitialized: true } uri ? uri : null;
    }

    public int Opacity
    {
        get => _opacity;
        init => _opacity = Math.Clamp(value, 0, 100);
    }

    public BackgroundPlacement Placement { get; init; } = BackgroundPlacement.Fill;

    public BackgroundAnchor Anchor { get; init; } = BackgroundAnchor.Center;

    public BackgroundFlip Flip { get; init; } = BackgroundFlip.None;

    public ImmutableArray<ResourceUri> RecentImages
    {
        get => _recentImages;
        init => _recentImages = value.IsDefault ? [] : NormalizeRecentList(value);
    }

    [JsonIgnore]
    public bool HasImage => ImageUri is { IsInitialized: true };

    [JsonIgnore]
    public bool IsEffective => HasImage && Opacity > 0;

    public WorkbenchBackgroundSettings WithImage(ResourceUri? uri)
    {
        if (uri is not { IsInitialized: true } valid)
            return this with { ImageUri = null };

        var builder = ImmutableArray.CreateBuilder<ResourceUri>(Math.Min(MaxRecentImages, _recentImages.Length + 1));
        builder.Add(valid);
        foreach (var existing in _recentImages)
        {
            if (builder.Count >= MaxRecentImages)
                break;
            if (existing != valid)
                builder.Add(existing);
        }

        return this with
        {
            ImageUri = valid,
            RecentImages = builder.ToImmutable(),
        };
    }

    public WorkbenchBackgroundSettings ClearImage() => this with { ImageUri = null };

    public WorkbenchBackgroundSettings ClearRecentImages() => this with { RecentImages = [] };

    public bool Equals(WorkbenchBackgroundSettings? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return _imageUri == other._imageUri
            && _opacity == other._opacity
            && Placement == other.Placement
            && Anchor == other.Anchor
            && Flip == other.Flip
            && _recentImages.AsSpan().SequenceEqual(other._recentImages.AsSpan());
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_imageUri);
        hash.Add(_opacity);
        hash.Add(Placement);
        hash.Add(Anchor);
        hash.Add(Flip);
        foreach (var item in _recentImages)
            hash.Add(item);
        return hash.ToHashCode();
    }

    private static ImmutableArray<ResourceUri> NormalizeRecentList(ImmutableArray<ResourceUri> items)
    {
        if (items.IsEmpty)
            return [];

        var seen = new HashSet<ResourceUri>();
        var builder = ImmutableArray.CreateBuilder<ResourceUri>(Math.Min(items.Length, MaxRecentImages));
        foreach (var item in items)
        {
            if (!item.IsInitialized)
                continue;
            if (seen.Add(item))
            {
                builder.Add(item);
                if (builder.Count >= MaxRecentImages)
                    break;
            }
        }

        return builder.ToImmutable();
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorkbenchBackgroundSettings))]
public sealed partial class WorkbenchBackgroundJsonContext : JsonSerializerContext;

public static class AppearanceSettings
{
    private static ExtensionId Owner => HostContract.WorkbenchOwner;

    public static Setting<ThemeMode> Theme { get; } = new(
        Owner, "appearance.theme", ThemeMode.System);

    public static Setting<ToolStripeLabelMode> ToolStripeLabels { get; } = new(
        Owner, "appearance.tool-stripe-labels", ToolStripeLabelMode.IconOnly);

    public static Setting<LocalePreference> Language => KernelSettings.Language;

    public static Setting<WorkbenchBackgroundSettings> Background { get; } = new(
        Owner,
        "appearance.background",
        WorkbenchBackgroundSettings.Empty)
    {
        JsonTypeInfo = WorkbenchBackgroundJsonContext.Default.WorkbenchBackgroundSettings
    };
}
