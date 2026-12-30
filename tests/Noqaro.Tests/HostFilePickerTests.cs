using Noqaro.Workbench.Platform;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Workspace;
using Noqaro.Workbench.FileSystem;
using Noqaro.Extensibility;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class HostFilePickerTests
{
    private sealed class StubFilePickerPort(Func<ResourceUri?> next) : IFilePickerPort
    {
        public Task<ResourceUri?> PickFileAsync(FilePickerOptions options, PathPickerAttribution? attribution = null) =>
            Task.FromResult(next());

        public Task<ResourceUri?> PickSaveFileAsync(SaveFilePickerOptions options, PathPickerAttribution? attribution = null) =>
            Task.FromResult(next());

        public Task<ResourceUri?> PickFolderAsync(FolderPickerOptions options, PathPickerAttribution? attribution = null) =>
            Task.FromResult(next());
    }

    [Fact]
    public async Task PickMethods_ReturnExpectedResults_ForPickedCanceledAndUnregisteredScheme()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mem = new MemoryFileSystemAsync();
        await mem.CreateDirectoryAsync("/docs", ct);
        await mem.WriteAllTextAsync("/docs/hello.txt", "hi", ct);

        await using var registry = new FileSystemRegistry();
        registry.Register(new ResourceScheme("mem"), mem);

        ResourceUri? target = null;
        var testOwner = new ExtensionId("acme.test");
        var picker = new HostFilePicker(
            testOwner,
            new ScopedLocalizationKey(testOwner, "acme-test"),
            new StubFilePickerPort(() => target),
            registry);

        var canceled = await picker.PickFileAsync(cancellationToken: ct);
        Assert.IsType<PickCanceled>(canceled.Value);

        target = new ResourceUri(new ResourceScheme("mem"), new UPath("/docs/hello.txt"));
        var fileRes = await picker.PickFileAsync(cancellationToken: ct);
        var filePicked = Assert.IsType<FilePicked>(fileRes.Value);
        Assert.Equal("hello.txt", filePicked.DisplayName);
        Assert.Equal(target.Value, filePicked.Uri);

        target = new ResourceUri(new ResourceScheme("mem"), new UPath("/docs"));
        var folderRes = await picker.PickFolderAsync(cancellationToken: ct);
        var folderPicked = Assert.IsType<FolderPicked>(folderRes.Value);
        Assert.Equal("docs", folderPicked.DisplayName);

        target = new ResourceUri(new ResourceScheme("missing"), new UPath("/x"));
        var denied = await picker.PickSaveFileAsync(cancellationToken: ct);
        Assert.IsType<PickDenied>(denied.Value);
    }

    [Fact]
    public void PathPickerPathParser_StrictlyParsesResourceUriAndAbsoluteUPath()
    {
        var memScheme = new ResourceScheme("mem");
        Assert.True(PathPickerPathParser.TryParseInput("file:/mnt/c/Users/realy", memScheme, out var scheme1, out var path1));
        Assert.Equal(ResourceScheme.File, scheme1);
        Assert.Equal(new UPath("/mnt/c/Users/realy"), path1);

        Assert.True(PathPickerPathParser.TryParseInput("mem:/notes/todo", ResourceScheme.File, out var scheme2, out var path2));
        Assert.Equal(memScheme, scheme2);
        Assert.Equal(new UPath("/notes/todo"), path2);

        Assert.True(PathPickerPathParser.TryParseInput("/mnt/c", ResourceScheme.File, out var scheme3, out var path3));
        Assert.Equal(ResourceScheme.File, scheme3);
        Assert.Equal(new UPath("/mnt/c"), path3);

        // Strict mode: reject non-canonical formats without heuristic rewriting
        Assert.False(PathPickerPathParser.TryParseInput("file:", ResourceScheme.File, out _, out _));
        Assert.False(PathPickerPathParser.TryParseInput("file:///mnt/c", ResourceScheme.File, out _, out _));
        Assert.False(PathPickerPathParser.TryParseInput(@"C:\Users\realy", ResourceScheme.File, out _, out _));
        Assert.False(PathPickerPathParser.TryParseInput("relative/path", ResourceScheme.File, out _, out _));
        Assert.False(PathPickerPathParser.TryParseInput("   ", ResourceScheme.File, out _, out _));
    }

    [Fact]
    public void PathPickerState_HandlesHistoryHiddenFilesSaveOverwriteAndFilter()
    {
        var memScheme = new ResourceScheme("mem");
        var initial = new PathPickerState(
            Mode: new SaveFile(),
            Scheme: memScheme,
            CurrentPath: UPath.Root,
            History: [new ResourceUri(memScheme, UPath.Root)],
            HistoryIndex: 0,
            Generation: 0,
            Listing: PathPickerListing.Idle.Instance,
            AllowedExtensions: [".json"],
            ShowHiddenFiles: false);

        // Navigate to /docs
        var (s1, load1) = initial.Navigate(memScheme, "/docs");
        Assert.Equal(new UPath("/docs"), load1.Path);
        Assert.True(s1.CanGoBack);
        Assert.False(s1.CanGoForward);

        // Load directory listing with hidden + visible entries
        var listing = new DirectoryListing(
            new ResourceUri(memScheme, "/docs"),
            IsReadOnly: false,
            PathPickerPathParser.BuildBreadcrumbs("/docs"),
            [
                new FileSystemEntryItem("/docs/.secret", ".secret", IsDirectory: false, Size: 10, IsHidden: true),
                new FileSystemEntryItem("/docs/sub", "sub", IsDirectory: true),
                new FileSystemEntryItem("/docs/config.json", "config.json", IsDirectory: false, Size: 42),
                new FileSystemEntryItem("/docs/notes.txt", "notes.txt", IsDirectory: false, Size: 12),
            ]);

        var s2 = s1.WithListingLoaded(load1.Generation, listing);
        var visibleHiddenOff = s2.GetVisibleEntries();
        Assert.Equal(3, visibleHiddenOff.Length);
        Assert.True(visibleHiddenOff[0].Entry.IsDirectory);
        Assert.False(visibleHiddenOff.First(v => v.Entry.Name == "config.json").IsDimmed);
        Assert.True(visibleHiddenOff.First(v => v.Entry.Name == "notes.txt").IsDimmed);

        // Toggle hidden files on -> .secret appears
        var s3 = s2 with { ShowHiddenFiles = true };
        Assert.Equal(4, s3.GetVisibleEntries().Length);

        // Selecting existing file in Save mode fills FileName and triggers overwrite warning
        var s4 = s3.WithSelection("/docs/config.json");
        Assert.Equal("config.json", s4.FileName);
        Assert.True(s4.IsOverwriteWarning);
        Assert.Equal(new ResourceUri(memScheme, "/docs/config.json"), s4.TargetResource);

        // GoBack navigates to /
        var (s5, backLoad) = s4.GoBack();
        Assert.NotNull(backLoad);
        Assert.Equal(UPath.Root, backLoad.Value.Path);
        Assert.True(s5.CanGoForward);

        // Failed load (AccessDenied) still allows GoUp to escape the restricted folder
        var (s6, restrictedLoad) = s5.Navigate(memScheme, "/restricted/sub");
        var s7 = s6.WithListingFailed(restrictedLoad.Generation, PathPickerErrorKind.AccessDenied, "denied");
        var failed = Assert.IsType<PathPickerListing.Failed>(s7.Listing);
        Assert.Equal(PathPickerErrorKind.AccessDenied, failed.Kind);
        Assert.True(s7.CanGoUp);

        var (_, upLoad) = s7.GoUp();
        Assert.NotNull(upLoad);
        Assert.Equal(new UPath("/restricted"), upLoad.Value.Path);
    }
}
