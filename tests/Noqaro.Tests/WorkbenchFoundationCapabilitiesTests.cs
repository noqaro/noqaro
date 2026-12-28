using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Diagnostics;
using Xunit;

namespace Noqaro.Tests;

public sealed class WorkbenchFoundationCapabilitiesTests
{
    [Fact]
    public void ResourceUri_RoundTripsLocalFilePaths()
    {
        string sample = OperatingSystem.IsWindows()
            ? @"C:\Users\demo\project\notes.txt"
            : "/tmp/demo/project/notes.txt";

        ResourceUri uri = ResourceUri.FromLocalPath(sample);
        Assert.Equal(ResourceScheme.File, uri.Scheme);
        Assert.True(uri.TryToLocalPath(out string? roundTripped));
        Assert.Equal(Path.GetFullPath(sample), roundTripped);

        Assert.False(ResourceUri.Untitled("/draft.txt").TryToLocalPath(out _));
    }

    [Fact]
    public void WorkbenchDiagnosticsService_IsolatesSourcesAndSortsBySeverity()
    {
        using var diagnostics = new WorkbenchDiagnosticsService();
        var srcA = new DiagnosticSourceId("ext.cad/drc");
        var srcB = new DiagnosticSourceId("ext.plc/validator");
        var file = ResourceUri.File("/project/model.step");

        diagnostics.Publish(srcA, file,
        [
            new Diagnostic("DRC01", DiagnosticSeverity.Warning, "Thin wall", file, LocationDetail: "Face #4")
        ]);
        diagnostics.Publish(srcB, file,
        [
            new Diagnostic("PLC02", DiagnosticSeverity.Error, "Unconnected output", file)
        ]);

        var all = diagnostics.All.CurrentValue;
        Assert.Equal(2, all.Length);
        Assert.Equal(DiagnosticSeverity.Error, all[0].Diagnostic.Severity);
        Assert.Equal("PLC02", all[0].Diagnostic.Code);

        diagnostics.ClearSource(srcB);
        Assert.Single(diagnostics.GetForResource(file));

        diagnostics.Publish(srcA, file, []);
        Assert.Empty(diagnostics.All.CurrentValue);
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
}
