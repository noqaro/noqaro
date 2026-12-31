using System.Text.Json;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Chrome;
using Xunit;

namespace Noqaro.Tests;

public sealed class ApiContractTests
{
    [Fact]
    public void ResourceUri_RoundTripsLocalFilePaths()
    {
        var sample = OperatingSystem.IsWindows()
            ? @"C:\Users\demo\project\notes.txt"
            : "/tmp/demo/project/notes.txt";

        var uri = ResourceUri.FromLocalPath(sample);
        Assert.Equal(ResourceScheme.File, uri.Scheme);
        Assert.True(uri.TryToLocalPath(out var roundTripped));
        Assert.Equal(Path.GetFullPath(sample), roundTripped);
        Assert.False(ResourceUri.Untitled("/draft.txt").TryToLocalPath(out _));
    }

    [Fact]
    public void WorkspaceFileWatchOptions_RequiresAtLeastOneNonEmptyPatternAndClampsBatchSize()
    {
        Assert.Throws<ArgumentException>(() => new WorkspaceFileWatchOptions { Patterns = [] });
        Assert.Throws<ArgumentException>(() => new WorkspaceFileWatchOptions { Patterns = ["  "] });

        var opts = new WorkspaceFileWatchOptions
        {
            Patterns = ["**/*.txt"],
            MaxBatchSize = 99999,
            Debounce = TimeSpan.FromMilliseconds(-5)
        };
        Assert.Equal(2048, opts.MaxBatchSize);
        Assert.Equal(TimeSpan.Zero, opts.Debounce);
    }

    [Fact]
    public void WorkbenchBackgroundSettings_NormalizesValues_PreservesSequenceEquality_AndRoundTripsJson()
    {
        var clampedLow = new WorkbenchBackgroundSettings { Opacity = -20 };
        var clampedHigh = new WorkbenchBackgroundSettings { Opacity = 180 };
        Assert.Equal(0, clampedLow.Opacity);
        Assert.Equal(100, clampedHigh.Opacity);
        Assert.False(clampedHigh.HasImage);
        Assert.False(clampedHigh.IsEffective);

        var first = ResourceUri.File("/wallpapers/first.png");
        var second = new ResourceUri(new ResourceScheme("mem"), "/wallpapers/second.jpg");
        var s1 = WorkbenchBackgroundSettings.Empty
            .WithImage(first)
            .WithImage(second)
            .WithImage(first) with
        {
            Opacity = 22,
            Placement = BackgroundPlacement.Tile,
            Anchor = BackgroundAnchor.BottomRight,
            Flip = BackgroundFlip.Horizontal | BackgroundFlip.Vertical,
        };

        Assert.Equal(first, s1.ImageUri);
        Assert.Equal([first, second], s1.RecentImages);
        Assert.True(s1.IsEffective);

        var json = JsonSerializer.Serialize(s1, SettingsJson.Options);
        var roundTripped = JsonSerializer.Deserialize<WorkbenchBackgroundSettings>(json, SettingsJson.Options);
        Assert.NotNull(roundTripped);
        Assert.Equal(s1, roundTripped);
        Assert.Equal(s1.GetHashCode(), roundTripped.GetHashCode());

        var cleared = s1.ClearImage();
        Assert.Null(cleared.ImageUri);
        Assert.False(cleared.IsEffective);
        Assert.Equal([first, second], cleared.RecentImages);
        Assert.Equal(22, cleared.Opacity);

        var clearedRecent = cleared.ClearRecentImages();
        Assert.Empty(clearedRecent.RecentImages);
        Assert.Equal(22, clearedRecent.Opacity);
    }
}
