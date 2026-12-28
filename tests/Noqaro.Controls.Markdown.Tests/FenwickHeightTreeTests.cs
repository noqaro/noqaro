using Noqaro.Controls.Markdown.Layout;
using Xunit;

namespace Noqaro.Controls.Markdown.Tests;

public sealed class FenwickHeightTreeTests
{
    [Fact]
    public void ResetAndSetHeight_MatchesLinearPrefixSumOracleAcrossRandomizedUpdates()
    {
        const int count = 128;
        var tree = new FenwickHeightTree();
        tree.Reset(count, 24.0);

        var expected = new double[count];
        Array.Fill(expected, 24.0);

        var rng = new Random(42);
        for (var step = 0; step < 300; step++)
        {
            var idx = rng.Next(count);
            var nextHeight = 10.0 + rng.Next(0, 200) * 0.5;
            expected[idx] = nextHeight;
            tree.SetHeight(idx, nextHeight);

            Assert.Equal(expected[idx], tree.GetHeight(idx), precision: 6);
        }

        double running = 0;
        for (var i = 0; i < count; i++)
        {
            Assert.Equal(running, tree.GetOffset(i), precision: 4);
            Assert.Equal(i, tree.FindIndexAtOffset(running + 0.01));
            running += expected[i];
        }

        Assert.Equal(running, tree.TotalHeight, precision: 4);
        Assert.Equal(count - 1, tree.FindIndexAtOffset(running + 100));
        Assert.Equal(0, tree.FindIndexAtOffset(-50));
    }

    [Fact]
    public void EmptyTree_ReturnsSafeZeroDefaults()
    {
        var tree = new FenwickHeightTree();
        tree.Reset(0, 20.0);

        Assert.Equal(0, tree.Count);
        Assert.Equal(0, tree.TotalHeight);
        Assert.Equal(0, tree.GetOffset(0));
        Assert.Equal(0, tree.GetOffset(5));
        Assert.Equal(0, tree.FindIndexAtOffset(10));
    }
}
