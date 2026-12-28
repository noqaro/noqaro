using System.Text;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Features.Logging;
using Xunit;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class LoggingSystemTests
{
    [Fact]
    public async Task WorkbenchLogService_RingBufferJsonlPersistenceAndArchiveReader_RoundTripCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var logsFs = new MemoryFileSystemAsync();
        await using var service = new WorkbenchLogService(
            logsFs,
            Noqaro.Tests.Common.TestProduct.Default,
            ringBufferCapacity: 64);

        var scopeProvider = new LoggerExternalScopeProvider();
        service.SetScopeProvider(scopeProvider);
        service.Configure(LogLevel.Debug, maxFileSizeMb: 1, maxRetainedFiles: 5);

        var hostLogger = service.CreateLogger("Noqaro.Test.Host");
        hostLogger.LogDebug("Debug message {Step}", 1);
        hostLogger.LogInformation("Opened project {Name} with {Count} mounts", "Noqaro", 2);

        using (hostLogger.BeginScope(new KeyValuePair<string, object?>[] { new("extension.id", "acme.git") }))
        {
            hostLogger.LogError(new InvalidOperationException("boom"), "Fetch failed for {Remote}", "origin");
        }

        await service.FlushAsync(ct);

        var snapshot = service.GetSnapshot();
        Assert.Equal(3, snapshot.Length);
        Assert.Equal("noqaro.workbench", snapshot[0].Source);
        Assert.Equal("acme.git", snapshot[2].Source);
        Assert.Contains("InvalidOperationException", snapshot[2].Exception);
        Assert.Contains(snapshot[1].Properties, p => p.Key == "Name" && p.Value == "Noqaro");
        Assert.Contains(snapshot[1].Properties, p => p.Key == "Count" && p.Value == "2");

        var reader = new LogArchiveReader(service);
        var archives = await reader.ListArchivesAsync(TestContext.Current.CancellationToken);
        var latest = Assert.Single(archives);
        var restored = await reader.ReadArchiveAsync(latest.Path, ct);

        Assert.Equal(3, restored.Length);
        Assert.Equal(snapshot[1].Message, restored[1].Message);
        Assert.Equal("acme.git", restored[2].Source);
        Assert.Equal(LogLevel.Error, restored[2].Level);
        Assert.Contains("boom", restored[2].Exception);
    }

    [Fact]
    public void WorkbenchRedactorProvider_TogglesRedactionExplicitlyWithoutTouchingUnmarkedValues()
    {
        var provider = new WorkbenchRedactorProvider();
        var sensitive = new DataClassificationSet(NoqaroDataTaxonomy.Sensitive);

        Assert.Equal("[REDACTED]", provider.GetRedactor(sensitive).Redact("sk-live-secret-999"));
        Assert.Equal(string.Empty, provider.GetRedactor(sensitive).Redact(string.Empty));

        provider.IsEnabled = false;
        Assert.Equal("sk-live-secret-999", provider.GetRedactor(sensitive).Redact("sk-live-secret-999"));
    }

    [Fact]
    public void LogTextFormatter_ProducesValidUtf8StyleSpansFoldsAndLineHighlightsForUnicodeRecords()
    {
        var records = new[]
        {
            new LogRecord(
                1,
                DateTimeOffset.UtcNow,
                LogLevel.Information,
                "Test.Category",
                "noqaro.workbench",
                0,
                "已打开工作区 🚀",
                [new LogProperty("mounts", "2"), new LogProperty("token", "[REDACTED]")]),
            new LogRecord(
                2,
                DateTimeOffset.UtcNow,
                LogLevel.Error,
                "Test.Error",
                "acme.git",
                0,
                "同步失败",
                [],
                Exception: "System.IO.IOException: 失败\n   at Foo.Bar()")
        };

        var formatted = LogTextFormatter.Format(records);
        int totalUtf8Bytes = Encoding.UTF8.GetByteCount(formatted.Text);

        Assert.NotEmpty(formatted.StyleSpans);
        Assert.All(formatted.StyleSpans, span =>
        {
            Assert.True(span.Span.Start.Value >= 0);
            Assert.True(span.Span.End.Value <= totalUtf8Bytes);
            Assert.True(span.Span.Start.Value < span.Span.End.Value);
        });

        Assert.NotEmpty(formatted.LineHighlights);
        var fold = Assert.Single(formatted.FoldRegions);
        Assert.True(fold.Span.Start.Value < fold.Span.End.Value);
        Assert.True(fold.Span.End.Value <= totalUtf8Bytes);
    }
}
