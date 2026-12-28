using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Runtime;

public sealed record InspectedExtensionArchive(string ManifestJson, string Sha256);

/// <summary>
/// Inspects and safely extracts extension archives. Input streams must be seekable and are left open.
/// </summary>
public static class ExtensionArchiveReader
{
    public const int DefaultMaxEntries = 8192;
    public const long DefaultMaxUncompressedBytes = 1024L * 1024 * 1024;

    public static async Task<InspectedExtensionArchive> InspectAsync(
        Stream archiveStream,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archiveStream);

        var sha256 = await ComputeSha256AndRewindAsync(archiveStream, ct).ConfigureAwait(false);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: true);
        var manifestJson = await ReadManifestJsonAsync(archive, ct).ConfigureAwait(false);
        return new InspectedExtensionArchive(manifestJson, sha256);
    }

    public static async Task<InspectedExtensionArchive> ExtractSafelyAsync(
        Stream archiveStream,
        string destinationDirectory,
        int maxEntries = DefaultMaxEntries,
        long maxUncompressedBytes = DefaultMaxUncompressedBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archiveStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var sha256 = await ComputeSha256AndRewindAsync(archiveStream, ct).ConfigureAwait(false);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: true);
        var manifestJson = await ReadManifestJsonAsync(archive, ct).ConfigureAwait(false);
        ExtractArchiveEntries(archive, destinationDirectory, maxEntries, maxUncompressedBytes, ct);
        return new InspectedExtensionArchive(manifestJson, sha256);
    }

    private static async Task<string> ComputeSha256AndRewindAsync(Stream stream, CancellationToken ct)
    {
        if (!stream.CanSeek)
            throw new ArgumentException("Archive stream must be seekable.", nameof(stream));

        stream.Position = 0;
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        stream.Position = 0;
        return Convert.ToHexStringLower(hash);
    }

    private static async Task<string> ReadManifestJsonAsync(ZipArchive archive, CancellationToken ct)
    {
        var entry = archive.GetEntry(SdkSymbolNames.ManifestFileName)
            ?? throw new InvalidDataException($"Package does not contain '{SdkSymbolNames.ManifestFileName}'.");

        await using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    private static void ExtractArchiveEntries(
        ZipArchive archive,
        string destinationDir,
        int maxEntries,
        long maxUncompressedBytes,
        CancellationToken ct)
    {
        if (archive.Entries.Count > maxEntries)
            throw new InvalidDataException($"Extension archive exceeds maximum entry limit ({maxEntries}).");

        long totalBytes = 0;
        var fullDest = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullDest);

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            var targetPath = Path.GetFullPath(Path.Combine(fullDest, entry.FullName));
            if (!targetPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Blocked unsafe archive entry '{entry.FullName}'.");

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            using var entryStream = entry.Open();
            using var fileStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                totalBytes += read;
                if (totalBytes > maxUncompressedBytes)
                    throw new InvalidDataException($"Extension archive exceeds maximum uncompressed size ({maxUncompressedBytes} bytes).");

                fileStream.Write(buffer, 0, read);
            }
        }
    }
}
