using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Kernel.Logging;

public readonly record struct LogProperty(string Key, string Value);

public sealed record LogRecord(
    long SequenceId,
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Category,
    string Source,
    int EventId,
    string Message,
    ImmutableArray<LogProperty> Properties,
    string? Exception = null,
    string? TraceId = null,
    string? SpanId = null);

public sealed record LogArchiveFile(
    UPath Path,
    string FileName,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc);

public static class LoggingSettings
{
    private static ExtensionId Owner => HostContract.WorkbenchOwner;

    public static readonly Setting<LogLevel> MinimumLevel = new(Owner, "logging.minimum-level", LogLevel.Information);
    public static readonly Setting<int> MaxFileSizeMb = new(Owner, "logging.max-file-size-mb", 10);
    public static readonly Setting<int> MaxRetainedFiles = new(Owner, "logging.max-retained-files", 10);
    public static readonly Setting<bool> EnableRedaction = new(Owner, "logging.enable-redaction", true);

    public static ImmutableArray<SettingDefinition> All { get; } =
    [
        MinimumLevel,
        MaxFileSizeMb,
        MaxRetainedFiles,
        EnableRedaction
    ];
}

public static class DataTaxonomy
{
    public const string TaxonomyName = "NoqaroDataTaxonomy";

    public static DataClassification Sensitive { get; } = new(TaxonomyName, nameof(Sensitive));
    public static DataClassification Private { get; } = new(TaxonomyName, nameof(Private));
}

[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class SensitiveDataAttribute() : DataClassificationAttribute(DataTaxonomy.Sensitive);

[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class PrivateDataAttribute() : DataClassificationAttribute(DataTaxonomy.Private);

public sealed class ReplacingRedactor(string replacement = "[REDACTED]") : Redactor
{
    private readonly string _replacement = replacement;

    public override int GetRedactedLength(ReadOnlySpan<char> input) =>
        input.IsEmpty ? 0 : _replacement.Length;

    public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
    {
        if (source.IsEmpty)
            return 0;

        _replacement.AsSpan().CopyTo(destination);
        return _replacement.Length;
    }
}

public sealed class LogRedactorProvider(Redactor? activeRedactor = null) : IRedactorProvider
{
    private readonly Redactor _activeRedactor = activeRedactor ?? new ReplacingRedactor();
    private volatile bool _enabled = true;

    public bool IsEnabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public Redactor GetRedactor(DataClassificationSet classifications) =>
        _enabled ? _activeRedactor : NullRedactor.Instance;
}

public sealed class LogService : ILoggerProvider, ISupportExternalScope, IAsyncDisposable
{
    public const int DefaultRingBufferCapacity = 5000;
    private const int WriterChannelCapacity = 8192;

    private readonly IFileSystemAsync? _logsFs;
    private readonly string _filePrefix;
    private readonly Lock _ringGate = new();
    private readonly RingBuffer<LogRecord> _ring;
    private long _nextSequenceId;

    private readonly Subject<LogRecord> _entries = new();
    private readonly Channel<LogRecord>? _writeChannel;
    private readonly Task? _writerTask;
    private readonly AsyncLock _fileLock = new();
    private Stream? _stream;
    private UPath _currentPath;

    private volatile int _minimumLevel = (int)LogLevel.Information;
    private volatile int _maxFileSizeMb = 10;
    private volatile int _maxRetainedFiles = 10;
    private IExternalScopeProvider? _scopeProvider;
    private int _disposed;

    public LogService(
        IFileSystemAsync? logsFileSystem,
        ProductIdentity product,
        int ringBufferCapacity = DefaultRingBufferCapacity)
    {
        ArgumentNullException.ThrowIfNull(product);
        _logsFs = logsFileSystem;
        _filePrefix = product.LogFilePrefix;
        _ring = new RingBuffer<LogRecord>(Math.Max(64, ringBufferCapacity));

        if (_logsFs is not null)
        {
            _writeChannel = Channel.CreateBounded<LogRecord>(new BoundedChannelOptions(WriterChannelCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            _writerTask = Task.Run(RunDiskWriterAsync);
        }
    }

    public IFileSystemAsync? LogsFileSystem => _logsFs;
    public string FilePrefix => _filePrefix;
    public LogLevel MinimumLevel => (LogLevel)_minimumLevel;
    public int MaxFileSizeMb => _maxFileSizeMb;
    public int MaxRetainedFiles => _maxRetainedFiles;
    public Observable<LogRecord> Entries => _entries;

    public void Configure(LogLevel minimumLevel, int maxFileSizeMb, int maxRetainedFiles)
    {
        _minimumLevel = (int)minimumLevel;
        _maxFileSizeMb = Math.Clamp(maxFileSizeMb, 1, 100);
        _maxRetainedFiles = Math.Clamp(maxRetainedFiles, 1, 50);
    }

    public IDisposable BindSettings(ISettings settings, LogRedactorProvider redactorProvider)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(redactorProvider);

        void ApplyAll()
        {
            Configure(
                settings.Get(LoggingSettings.MinimumLevel),
                settings.Get(LoggingSettings.MaxFileSizeMb),
                settings.Get(LoggingSettings.MaxRetainedFiles));
            redactorProvider.IsEnabled = settings.Get(LoggingSettings.EnableRedaction);
        }

        ApplyAll();

        var bag = new CompositeDisposable
        {
            settings.Observe(LoggingSettings.MinimumLevel).Skip(1).Subscribe(_ => ApplyAll()),
            settings.Observe(LoggingSettings.MaxFileSizeMb).Skip(1).Subscribe(_ => ApplyAll()),
            settings.Observe(LoggingSettings.MaxRetainedFiles).Skip(1).Subscribe(_ => ApplyAll()),
            settings.Observe(LoggingSettings.EnableRedaction).Skip(1).Subscribe(enabled => redactorProvider.IsEnabled = enabled)
        };
        return bag;
    }

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopeProvider = scopeProvider;

    public ILogger CreateLogger(string categoryName) => new KernelLogger(this, categoryName);

    public ImmutableArray<LogRecord> GetSnapshot()
    {
        lock (_ringGate)
            return _ring.ToImmutableArray();
    }

    public void ClearLiveBuffer()
    {
        lock (_ringGate)
            _ring.Clear();
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_writeChannel is null)
            return;

        var start = Stopwatch.GetTimestamp();
        while (_writeChannel.Reader.Count > 0 && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(3))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }

        using (await _fileLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                if (_stream is not null)
                    await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
        }
    }

    internal bool IsLevelEnabled(LogLevel level) =>
        level != LogLevel.None &&
        (int)level >= _minimumLevel &&
        Volatile.Read(ref _disposed) == 0;

    internal void Record<TState>(
        string category,
        LogLevel level,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsLevelEnabled(level))
            return;

        var source = CaptureExtensionSource() ?? HostContract.WorkbenchOwnerId;
        var properties = ExtractProperties(state);
        var message = formatter(state, exception);
        var activity = Activity.Current;
        var record = new LogRecord(
            SequenceId: Interlocked.Increment(ref _nextSequenceId),
            Timestamp: DateTimeOffset.UtcNow,
            Level: level,
            Category: category,
            Source: source,
            EventId: eventId.Id,
            Message: message,
            Properties: properties,
            Exception: exception?.ToString(),
            TraceId: activity?.TraceId.ToString(),
            SpanId: activity?.SpanId.ToString());

        lock (_ringGate)
            _ring.Add(record);

        _writeChannel?.Writer.TryWrite(record);
        _entries.OnNext(record);
    }

    private string? CaptureExtensionSource()
    {
        if (_scopeProvider is null)
            return null;

        var capture = new ScopeCapture();
        _scopeProvider.ForEachScope(static (scope, state) =>
        {
            if (scope is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                foreach (var kv in pairs)
                {
                    if (kv.Key == "extension.id" && kv.Value is string ext && !string.IsNullOrWhiteSpace(ext))
                    {
                        state.ExtensionId = ext;
                        break;
                    }
                }
            }
        }, capture);
        return capture.ExtensionId;
    }

    private static ImmutableArray<LogProperty> ExtractProperties<TState>(TState state)
    {
        if (state is not IReadOnlyList<KeyValuePair<string, object?>> pairs || pairs.Count == 0)
            return [];

        ImmutableArray<LogProperty>.Builder? builder = null;
        for (var i = 0; i < pairs.Count; i++)
        {
            var kv = pairs[i];
            if (string.IsNullOrEmpty(kv.Key) || string.Equals(kv.Key, "{OriginalFormat}", StringComparison.Ordinal))
                continue;

            builder ??= ImmutableArray.CreateBuilder<LogProperty>();
            builder.Add(new LogProperty(kv.Key, FormatPropertyValue(kv.Value)));
        }

        return builder is null ? [] : builder.ToImmutable();
    }

    private static string FormatPropertyValue(object? value) => value switch
    {
        null => "null",
        string s => s,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };

    private async Task RunDiskWriterAsync()
    {
        if (_writeChannel is null || _logsFs is null)
            return;

        var reader = _writeChannel.Reader;
        var buffer = new ArrayBufferWriter<byte>(512);

        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                var urgentFlush = false;
                while (reader.TryRead(out var record))
                {
                    buffer.Clear();
                    WriteJsonLine(buffer, record);
                    await WriteBufferToDiskAsync(buffer.WrittenMemory).ConfigureAwait(false);
                    if (record.Level >= LogLevel.Warning)
                        urgentFlush = true;
                }

                if (urgentFlush || reader.Count == 0)
                {
                    using (await _fileLock.AcquireAsync().ConfigureAwait(false))
                    {
                        try
                        {
                            if (_stream is not null)
                                await _stream.FlushAsync().ConfigureAwait(false);
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            try
            {
                using (await _fileLock.AcquireAsync().ConfigureAwait(false))
                {
                    if (_stream is not null)
                    {
                        try { await _stream.FlushAsync().ConfigureAwait(false); }
                        catch (IOException) { }
                        await _stream.DisposeAsync().ConfigureAwait(false);
                        _stream = null;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public static void WriteJsonLine(IBufferWriter<byte> output, LogRecord record)
    {
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("ts", record.Timestamp);
            writer.WriteString("level", record.Level.ToString());
            writer.WriteString("source", record.Source);
            writer.WriteString("category", record.Category);
            if (record.EventId != 0)
                writer.WriteNumber("eventId", record.EventId);
            writer.WriteString("message", record.Message);

            if (!record.Properties.IsDefaultOrEmpty)
            {
                writer.WriteStartObject("props");
                foreach (var prop in record.Properties)
                    writer.WriteString(prop.Key, prop.Value);
                writer.WriteEndObject();
            }

            if (record.TraceId is not null)
                writer.WriteString("traceId", record.TraceId);
            if (record.SpanId is not null)
                writer.WriteString("spanId", record.SpanId);
            if (record.Exception is not null)
                writer.WriteString("exception", record.Exception);

            writer.WriteEndObject();
        }

        output.Write("\n"u8);
    }

    private async Task WriteBufferToDiskAsync(ReadOnlyMemory<byte> bytes)
    {
        if (_logsFs is null)
            return;

        using (await _fileLock.AcquireAsync().ConfigureAwait(false))
        {
            try
            {
                await EnsureStreamLockedAsync().ConfigureAwait(false);
                await _stream!.WriteAsync(bytes).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task EnsureStreamLockedAsync()
    {
        if (_logsFs is null)
            return;

        var maxBytes = (long)_maxFileSizeMb * 1024L * 1024L;
        var expectedName = (UPath)$"/{_filePrefix}-{DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.jsonl";
        if (_stream is not null && _currentPath == expectedName && _stream.Length < maxBytes)
            return;

        if (_stream is not null)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
            _stream = null;
        }

        if (await _logsFs.FileExistsAsync(expectedName).ConfigureAwait(false) &&
            await _logsFs.GetFileLengthAsync(expectedName).ConfigureAwait(false) >= maxBytes)
        {
            var rotated = await FindUniqueRotatedPathAsync().ConfigureAwait(false);
            await _logsFs.MoveFileAsync(expectedName, rotated).ConfigureAwait(false);
            await PruneOldFilesAsync().ConfigureAwait(false);
        }

        _currentPath = expectedName;
        _stream = await _logsFs.OpenFileAsync(_currentPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite).ConfigureAwait(false);
    }

    private async Task<UPath> FindUniqueRotatedPathAsync()
    {
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var candidate = (UPath)$"/{_filePrefix}-{stamp}.jsonl";
        if (!await _logsFs!.FileExistsAsync(candidate).ConfigureAwait(false))
            return candidate;

        for (var i = 1; i < 1000; i++)
        {
            var numbered = (UPath)$"/{_filePrefix}-{stamp}-{i}.jsonl";
            if (!await _logsFs.FileExistsAsync(numbered).ConfigureAwait(false))
                return numbered;
        }

        return (UPath)$"/{_filePrefix}-{stamp}-{Guid.NewGuid():N}.jsonl";
    }

    private async Task PruneOldFilesAsync()
    {
        if (_logsFs is null)
            return;

        var retain = _maxRetainedFiles;
        var files = await _logsFs.EnumeratePathsAsync(UPath.Root, $"{_filePrefix}-*.jsonl", SearchOption.TopDirectoryOnly)
            .OrderByDescending(p => p.FullName, StringComparer.Ordinal)
            .Skip(retain)
            .ToArrayAsync()
            .ConfigureAwait(false);

        foreach (var file in files)
        {
            try { await _logsFs.DeleteFileAsync(file).ConfigureAwait(false); }
            catch (IOException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _writeChannel?.Writer.TryComplete();
        if (_writerTask is not null)
        {
            try
            {
                await _writerTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }

        _fileLock.Dispose();
        _entries.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _writeChannel?.Writer.TryComplete();
        _entries.Dispose();
    }

    private sealed class ScopeCapture
    {
        public string? ExtensionId;
    }

    private sealed class KernelLogger(LogService owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull =>
            owner._scopeProvider?.Push(state);

        public bool IsEnabled(LogLevel logLevel) => owner.IsLevelEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            owner.Record(category, logLevel, eventId, state, exception, formatter);
    }
}

public sealed class LogArchiveReader(LogService logService)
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
            LogService.WriteJsonLine(buffer, record);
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
