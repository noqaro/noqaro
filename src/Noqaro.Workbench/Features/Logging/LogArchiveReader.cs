using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Zio;

namespace Noqaro.Workbench.Features.Logging;

public sealed class LogArchiveReader(WorkbenchLogService logService)
{
    public async Task<ImmutableArray<LogArchiveFile>> ListArchivesAsync(CancellationToken cancellationToken = default)
    {
        var fs = logService.LogsFileSystem;
        if (fs is null)
            return [];

        var pattern = $"{logService.FilePrefix}-*.jsonl";
        var builder = ImmutableArray.CreateBuilder<LogArchiveFile>();
        await foreach (var path in fs.EnumeratePathsAsync(UPath.Root, pattern, SearchOption.TopDirectoryOnly, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var length = await fs.GetFileLengthAsync(path, cancellationToken).ConfigureAwait(false);
                var modified = new DateTimeOffset((await fs.GetLastWriteTimeAsync(path, cancellationToken).ConfigureAwait(false)).ToUniversalTime(), TimeSpan.Zero);
                builder.Add(new LogArchiveFile(path, path.GetName(), length, modified));
            }
            catch (IOException)
            {
            }
        }

        builder.Sort(static (a, b) => StringComparer.Ordinal.Compare(b.FileName, a.FileName));
        return builder.ToImmutable();
    }

    public async Task<ImmutableArray<LogRecord>> ReadArchiveAsync(UPath path, CancellationToken cancellationToken = default)
    {
        var fs = logService.LogsFileSystem;
        if (fs is null || !await fs.FileExistsAsync(path, cancellationToken).ConfigureAwait(false))
            return [];

        var builder = ImmutableArray.CreateBuilder<LogRecord>();
        long sequence = 0;

        await using var stream = await fs.OpenFileAsync(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (TryParseJsonLine(line, ++sequence, out var record))
                builder.Add(record);
        }

        return builder.ToImmutable();
    }

    public static async Task ExportAsJsonlAsync(
        IReadOnlyList<LogRecord> records,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            buffer.Clear();
            WorkbenchLogService.WriteJsonLine(buffer, record);
            await destination.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static bool TryParseJsonLine(string jsonLine, long sequenceId, out LogRecord record)
    {
        record = null!;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            var ts = root.TryGetProperty("ts", out var tsEl) && tsEl.TryGetDateTimeOffset(out var parsedTs)
                ? parsedTs
                : DateTimeOffset.UtcNow;

            var level = root.TryGetProperty("level", out var lvlEl) &&
                        Enum.TryParse<LogLevel>(lvlEl.GetString(), ignoreCase: true, out var parsedLvl)
                ? parsedLvl
                : LogLevel.Information;

            var category = root.TryGetProperty("category", out var catEl) ? catEl.GetString() ?? string.Empty : string.Empty;
            var source = root.TryGetProperty("source", out var srcEl) && srcEl.GetString() is { Length: > 0 } s
                ? s
                : root.TryGetProperty("extensionId", out var extEl) && extEl.GetString() is { Length: > 0 } ext
                    ? ext
                    : HostContract.WorkbenchOwnerId;
            var eventId = root.TryGetProperty("eventId", out var evEl) && evEl.TryGetInt32(out var ev) ? ev : 0;
            var message = root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() ?? string.Empty : string.Empty;
            var exception = root.TryGetProperty("exception", out var exEl) ? exEl.GetString() : null;
            var traceId = root.TryGetProperty("traceId", out var trEl) ? trEl.GetString() : null;
            var spanId = root.TryGetProperty("spanId", out var spEl) ? spEl.GetString() : null;

            ImmutableArray<LogProperty> props = [];
            if (root.TryGetProperty("props", out var propsEl) && propsEl.ValueKind == JsonValueKind.Object)
            {
                var propBuilder = ImmutableArray.CreateBuilder<LogProperty>();
                foreach (var p in propsEl.EnumerateObject())
                    propBuilder.Add(new LogProperty(p.Name, p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? string.Empty : p.Value.GetRawText()));
                props = propBuilder.ToImmutable();
            }

            record = new LogRecord(sequenceId, ts, level, category, source, eventId, message, props, exception, traceId, spanId);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
