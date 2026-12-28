using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Zio;

namespace Noqaro.Workbench.Features.Logging;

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
