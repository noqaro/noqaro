using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Logging;

public sealed class WorkbenchLogService : ILoggerProvider, ISupportExternalScope, IAsyncDisposable
{
    public const int DefaultRingBufferCapacity = 5000;
    private const int WriterChannelCapacity = 8192;

    private readonly IFileSystemAsync? _logsFs;
    private readonly string _filePrefix;
    private readonly int _ringCapacity;
    private readonly Lock _ringGate = new();
    private readonly LogRecord?[] _ring;
    private int _ringHead;
    private int _ringCount;
    private long _nextSequenceId;

    private readonly Subject<LogRecord> _entryStream = new();
    private readonly Channel<LogRecord>? _writeChannel;
    private readonly Task? _writerTask;
    private readonly SemaphoreSlim _fileGate = new(1, 1);
    private Stream? _stream;
    private UPath _currentPath;

    private volatile int _minimumLevel = (int)LogLevel.Information;
    private volatile int _maxFileSizeMb = 10;
    private volatile int _maxRetainedFiles = 10;
    private IExternalScopeProvider? _scopeProvider;
    private int _disposed;

    public WorkbenchLogService(
        IFileSystemAsync? logsFileSystem,
        ProductIdentity product,
        int ringBufferCapacity = DefaultRingBufferCapacity)
    {
        _logsFs = logsFileSystem;
        _filePrefix = product.LogFilePrefix;
        _ringCapacity = Math.Max(64, ringBufferCapacity);
        _ring = new LogRecord?[_ringCapacity];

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
    public Observable<LogRecord> Entries => _entryStream;

    public void Configure(LogLevel minimumLevel, int maxFileSizeMb, int maxRetainedFiles)
    {
        _minimumLevel = (int)minimumLevel;
        _maxFileSizeMb = Math.Clamp(maxFileSizeMb, 1, 100);
        _maxRetainedFiles = Math.Clamp(maxRetainedFiles, 1, 50);
    }

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopeProvider = scopeProvider;

    public ILogger CreateLogger(string categoryName) => new WorkbenchLogger(this, categoryName);

    public ImmutableArray<LogRecord> GetSnapshot()
    {
        lock (_ringGate)
        {
            if (_ringCount == 0)
                return [];

            var builder = ImmutableArray.CreateBuilder<LogRecord>(_ringCount);
            int start = (_ringHead - _ringCount + _ringCapacity) % _ringCapacity;
            for (int i = 0; i < _ringCount; i++)
            {
                var item = _ring[(start + i) % _ringCapacity];
                if (item is not null)
                    builder.Add(item);
            }

            return builder.MoveToImmutable();
        }
    }

    public void ClearLiveBuffer()
    {
        lock (_ringGate)
        {
            Array.Clear(_ring);
            _ringHead = 0;
            _ringCount = 0;
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_writeChannel is null)
            return;

        // Wait briefly for queued items to drain through the single writer loop.
        var start = Stopwatch.GetTimestamp();
        while (_writeChannel.Reader.Count > 0 && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(3))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }

        await _fileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_stream is not null)
                await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        finally
        {
            _fileGate.Release();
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
        {
            _ring[_ringHead] = record;
            _ringHead = (_ringHead + 1) % _ringCapacity;
            if (_ringCount < _ringCapacity)
                _ringCount++;
        }

        _writeChannel?.Writer.TryWrite(record);
        _entryStream.OnNext(record);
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
        for (int i = 0; i < pairs.Count; i++)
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
                bool urgentFlush = false;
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
                    await _fileGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (_stream is not null)
                            await _stream.FlushAsync().ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                    }
                    finally
                    {
                        _fileGate.Release();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await _fileGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_stream is not null)
                {
                    try { await _stream.FlushAsync().ConfigureAwait(false); }
                    catch (IOException) { }
                    await _stream.DisposeAsync().ConfigureAwait(false);
                    _stream = null;
                }
            }
            finally
            {
                _fileGate.Release();
            }
        }
    }

    internal static void WriteJsonLine(IBufferWriter<byte> output, LogRecord record)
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

        await _fileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await EnsureStreamLockedAsync().ConfigureAwait(false);
            await _stream!.WriteAsync(bytes).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        finally
        {
            _fileGate.Release();
        }
    }

    private async Task EnsureStreamLockedAsync()
    {
        if (_logsFs is null)
            return;

        long maxBytes = (long)_maxFileSizeMb * 1024L * 1024L;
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

        for (int i = 1; i < 1000; i++)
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

        int retain = _maxRetainedFiles;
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

        _entryStream.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _writeChannel?.Writer.TryComplete();
        _entryStream.Dispose();
    }

    private sealed class ScopeCapture
    {
        public string? ExtensionId;
    }

    private sealed class WorkbenchLogger(WorkbenchLogService owner, string category) : ILogger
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
