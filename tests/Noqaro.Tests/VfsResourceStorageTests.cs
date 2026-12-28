using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Ports;
using Noqaro.Workbench.Storage;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class VfsResourceStorageTests
{
    [Fact]
    public async Task WriteStreamAsync_DifferentResources_RunConcurrently_AndCleanUpLocks()
    {
        var ct = TestContext.Current.CancellationToken;
        var scheme = new ResourceScheme("mem");
        await using var memFs = new MemoryFileSystemAsync();
        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: false);
        fileSystems.Register(scheme, memFs);
        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);

        var uriA = new ResourceUri(scheme, "/a.bin");
        var uriB = new ResourceUri(scheme, "/b.bin");

        var aEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var writeA = storage.WriteStreamAsync(
            uriA,
            async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 }, token);
                aEntered.SetResult();
                await releaseA.Task.WaitAsync(token);
            },
            expectedFingerprint: null,
            ct);

        await aEntered.Task.WaitAsync(ct);

        // Writing and inspecting a different resource must not block behind uriA's in-flight write.
        var writeBResult = await storage.WriteStreamAsync(
            uriB,
            async (stream, token) => await stream.WriteAsync(new byte[] { 4, 5 }, token),
            expectedFingerprint: null,
            ct).WaitAsync(TimeSpan.FromSeconds(5), ct);

        var writtenB = Assert.IsType<StorageWritten>(writeBResult.Value);
        var inspectB = await storage.InspectAsync(uriB, writtenB.Fingerprint, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.IsType<StorageUnchanged>(inspectB.Value);

        releaseA.SetResult();
        var writeAResult = await writeA;
        Assert.IsType<StorageWritten>(writeAResult.Value);
        Assert.Equal(0, storage.ActiveResourceLockCount);
    }

    [Fact]
    public async Task WriteStreamAsync_SameResource_SerializesStrictly()
    {
        var ct = TestContext.Current.CancellationToken;
        var scheme = new ResourceScheme("mem");
        await using var memFs = new MemoryFileSystemAsync();
        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: false);
        fileSystems.Register(scheme, memFs);
        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);

        var uri = new ResourceUri(scheme, "/same.bin");
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var firstWrite = storage.WriteStreamAsync(
            uri,
            async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1 }, token);
                firstEntered.SetResult();
                await releaseFirst.Task.WaitAsync(token);
            },
            expectedFingerprint: null,
            ct);

        await firstEntered.Task.WaitAsync(ct);

        var secondWrite = storage.WriteStreamAsync(
            uri,
            async (stream, token) =>
            {
                secondEntered.SetResult();
                await stream.WriteAsync(new byte[] { 2, 3 }, token);
            },
            expectedFingerprint: null,
            ct);

        await Task.Delay(50, ct);
        Assert.False(secondEntered.Task.IsCompleted);

        releaseFirst.SetResult();
        await Task.WhenAll(firstWrite, secondWrite);

        Assert.True(secondEntered.Task.IsCompleted);
        Assert.Equal([2, 3], await memFs.ReadAllBytesAsync("/same.bin", ct));
        Assert.Equal(0, storage.ActiveResourceLockCount);
    }

    [Fact]
    public async Task InspectAsync_LargeFileAboveThreshold_SkipsFullHashRead()
    {
        var ct = TestContext.Current.CancellationToken;
        var scheme = new ResourceScheme("mem");
        await using var memFs = new MemoryFileSystemAsync();
        await memFs.WriteAllBytesAsync("/large.bin", new byte[128], ct);
        await using var countingFs = new CountingReadFileSystem(memFs);
        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: false);
        fileSystems.Register(scheme, countingFs);
        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance)
        {
            MaxHashInspectBytes = 64
        };

        var uri = new ResourceUri(scheme, "/large.bin");

        var firstInspect = await storage.InspectAsync(uri, ContentFingerprint.Empty, ct);
        var modified = Assert.IsType<StorageModified>(firstInspect.Value);
        Assert.False(modified.CurrentFingerprint.HasHash);
        Assert.Equal(128, modified.CurrentFingerprint.Length);
        Assert.Equal(0, countingFs.ReadOpenCount);

        var unchangedInspect = await storage.InspectAsync(uri, modified.CurrentFingerprint, ct);
        Assert.IsType<StorageUnchanged>(unchangedInspect.Value);
        Assert.Equal(0, countingFs.ReadOpenCount);

        await memFs.WriteAllBytesAsync("/large.bin", new byte[160], ct);
        var secondInspect = await storage.InspectAsync(uri, modified.CurrentFingerprint, ct);
        var modifiedAgain = Assert.IsType<StorageModified>(secondInspect.Value);
        Assert.False(modifiedAgain.CurrentFingerprint.HasHash);
        Assert.Equal(160, modifiedAgain.CurrentFingerprint.Length);
        Assert.Equal(0, countingFs.ReadOpenCount);
    }

    [Fact]
    public async Task WriteStreamAsync_ReportsCumulativeWrittenBytes()
    {
        var ct = TestContext.Current.CancellationToken;
        var scheme = new ResourceScheme("mem");
        await using var memFs = new MemoryFileSystemAsync();
        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: false);
        fileSystems.Register(scheme, memFs);
        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);

        var reported = new ConcurrentQueue<long>();
        var progress = new DirectProgress<long>(bytes => reported.Enqueue(bytes));

        var result = await storage.WriteStreamAsync(
            new ResourceUri(scheme, "/progress.bin"),
            async (stream, token) =>
            {
                await stream.WriteAsync(new byte[30], token);
                await stream.WriteAsync(new byte[45], token);
            },
            expectedFingerprint: null,
            ct,
            progress: progress);

        Assert.IsType<StorageWritten>(result.Value);
        Assert.Equal([30L, 75L], reported.ToArray());
    }

    private sealed class CountingReadFileSystem(IFileSystemAsync inner) : ComposeFileSystemAsync(inner, owned: false)
    {
        private int _readOpenCount;
        public int ReadOpenCount => Volatile.Read(ref _readOpenCount);

        protected override UPath ConvertPathToDelegate(UPath path) => path;

        protected override UPath ConvertPathFromDelegate(UPath path) => path;

        protected override ValueTask<Stream> OpenFileAsyncImpl(UPath path, FileMode mode, FileAccess access, FileShare share, CancellationToken cancellationToken)
        {
            if (access == FileAccess.Read)
                Interlocked.Increment(ref _readOpenCount);
            return base.OpenFileAsyncImpl(path, mode, access, share, cancellationToken);
        }
    }

    private sealed class DirectProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
