using System.Globalization;
using Noqaro.Extensibility;
using Noqaro.Workbench.Workspace;
using Zio;

namespace Noqaro.Workbench.Shell.Pickers;

internal sealed record PathPickerSchemeItem(
    ResourceScheme Scheme,
    string DisplayName,
    string SchemePrefix,
    IconSource Icon,
    bool IsSelected);

internal sealed record PathPickerWorkspaceMountItem(
    string Name,
    ResourceScheme Scheme,
    UPath Path,
    string ToolTipText,
    bool IsSelected);

internal sealed record PathPickerRecentDirectoryItem(
    string Name,
    ResourceScheme Scheme,
    UPath Path,
    string ToolTipText,
    bool IsSelected);

internal sealed record PathPickerFavoriteItem(
    UPath Path,
    string DisplayName,
    IconSource Icon,
    string ToolTipText,
    bool IsSelected);

internal sealed record PathPickerBreadcrumbItem(
    UPath Path,
    string Name,
    bool IsRoot,
    bool IsLast);

internal sealed record PathPickerEntryItem(
    FileSystemEntryItem Entry,
    IconSource Icon,
    string ModifiedText,
    string SizeText,
    bool IsDimmed)
{
    public string Name => Entry.Name;
    public UPath Path => Entry.Path;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsReadOnly => Entry.IsReadOnly;
    public long? Size => Entry.Size;
    public DateTime? ModifiedAt => Entry.ModifiedAt;
    public double RowOpacity => IsDimmed ? 0.48 : 1.0;
}

internal sealed record PathPickerExtensionFilterOption(
    bool UseExtensionFilter,
    string Label)
{
    public override string ToString() => Label;
}

internal static class PathPickerFormatting
{
    public static string GetSchemeLabel(ResourceScheme scheme) => scheme.Value switch
    {
        "file" => "Local",
        var other => other.ToUpperInvariant()
    };

    public static DateTime? ToNullableDateTime(DateTimeOffset value) =>
        value == default || value.Year <= 1601 ? null : value.UtcDateTime;

    public static string FormatTimestamp(DateTime? dt, CultureInfo culture) =>
        dt is { } value ? value.ToLocalTime().ToString("g", culture) : "—";

    public static string FormatSize(long? bytes) => bytes switch
    {
        null => "—",
        < 1024 => $"{bytes.Value} B",
        < 1024 * 1024 => $"{bytes.Value / 1024.0:F1} KB",
        < 1024L * 1024L * 1024L => $"{bytes.Value / (1024.0 * 1024.0):F2} MB",
        _ => $"{bytes.Value / (1024.0 * 1024.0 * 1024.0):F2} GB"
    };
}
