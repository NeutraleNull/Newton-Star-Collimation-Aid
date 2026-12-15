// Software binning for colour (Bayer) sensors: the block mean removes the colour mosaic for any layout,
// keeps saturated stars visible as saturated, and gives the analysis back the stars a mosaic hides.
using CollimationNewt.Core.Analysis;
using Xunit;
using Xunit.Abstractions;

namespace CollimationNewt.Core.Tests;

public class SoftwareBinningTests {
    readonly ITestOutputHelper _out;
    public SoftwareBinningTests(ITestOutputHelper o) { _out = o; }

    /// <summary>Colour gain of the pixel at (x, y) in an RGGB mosaic shifted by (ox, oy): red, green or blue factor.</summary>
    static double Gain(int x, int y, int ox, int oy, double r, double g, double b) =>
        ((y + oy) & 1) == 0 ? (((x + ox) & 1) == 0 ? r : g) : (((x + ox) & 1) == 0 ? g : b);

    [Theory]
    [InlineData(0, 0, 2)]
    [InlineData(1, 0, 2)]
    [InlineData(0, 1, 2)]
    [InlineData(1, 1, 4)]
    public void BlockMeanRemovesTheMosaicForAnyLayout(int ox, int oy, int n) {
        const int W = 12, H = 8;
        var raw = new ushort[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) raw[y * W + x] = (ushort)Gain(x, y, ox, oy, 1000, 1600, 700);
        var d = SoftwareBinning.BlockMean(raw, W, H, n);
        Assert.Equal(W / n * (H / n), d.Length);
        Assert.All(d, v => Assert.Equal(1225f, v)); // (1000 + 2 × 1600 + 700) / 4
    }

    [Fact]
    public void PartialBlocksAreDroppedAndTheBufferIsReused() {
        // 5 × 3, blocks of 2: one row of two blocks, the last column and row are dropped
        ushort[] raw = { 1, 2, 3, 4, 99,
                         5, 6, 7, 8, 99,
                         99, 99, 99, 99, 99 };
        var d = SoftwareBinning.BlockMean(raw, 5, 3, 2);
        Assert.Equal(new[] { 3.5f, 5.5f }, d);
        Assert.Same(d, SoftwareBinning.BlockMean(raw, 5, 3, 2, d));
        var other = new float[3];
        Assert.NotSame(other, SoftwareBinning.BlockMean(raw, 5, 3, 2, other)); // wrong size: a new buffer
    }

    [Fact]
    public void ABlockWithASaturatedPixelStaysSaturated() {
        ushort[] raw = { 65000, 1000, 59000, 1000,
                         1000, 1000, 1000, 1000 };
        var d = SoftwareBinning.BlockMean(raw, 4, 2, 2);
        Assert.Equal(65000f, d[0]); // the mean (17,000) would hide the clipped pixel
        Assert.Equal(15500f, d[1]); // 59,000 is below the level: plain mean
    }

    [Fact]
    public void TheSaturationLevelIsExclusiveAndWorksForLargerBlocks() {
        var raw = Enumerable.Repeat((ushort)100, 8 * 4).ToArray();
        raw[1 * 8 + 2] = 60000; // first 4x4 block: exactly at the level, not saturated
        raw[2 * 8 + 6] = 60001; // second block: just above it
        var d = SoftwareBinning.BlockMean(raw, 8, 4, 4);
        Assert.Equal((15 * 100 + 60000) / 16f, d[0]);
        Assert.Equal(60001f, d[1]);
        Assert.Equal((15 * 100 + 60001) / 16f, SoftwareBinning.BlockMean(raw, 8, 4, 4, satADU: 65535)[1]); // own level
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 4)]
    public void AColourSensorGetsAnEvenBlock(int binning, int block) => Assert.Equal(block, SoftwareBinning.ColourBlock(binning));

    [Fact]
    public void RejectsBadArguments() {
        Assert.Throws<ArgumentOutOfRangeException>(() => SoftwareBinning.BlockMean(new ushort[4], 2, 2, 0));
        Assert.Throws<ArgumentException>(() => SoftwareBinning.BlockMean(new ushort[3], 2, 2, 2));
        Assert.Throws<ArgumentException>(() => SoftwareBinning.BlockMean(new ushort[4], 1, 4, 2));
    }

    [SkippableFact]
    public void TheBlockMeanGivesBackTheStarsAMosaicHides() {
        Skip.If(SessionTests.FixtureDir() == null, "fixtures missing: run node experiments/09_export_fixtures.mjs");
        var (_, root) = SessionTests.Load();
        var f = SessionTests.Frames(root, "single")[0];
        const double Offset = 500; // camera offset of the JS renderer
        ushort[] Raw(Func<int, int, double> gain) {
            var r = new ushort[f.W * f.H];
            for (int y = 0; y < f.H; y++) for (int x = 0; x < f.W; x++)
                r[y * f.W + x] = (ushort)Math.Clamp(Math.Round(Offset + (f.Data[y * f.W + x] - Offset) * gain(x, y)), 0, 65535);
            return r;
        }
        var mono = Raw((_, _) => 1);
        var colour = Raw((x, y) => Gain(x, y, 0, 0, 0.55, 1, 0.75));
        var refStats = DonutAnalyzer.AnalyseFrame(SoftwareBinning.BlockMean(mono, f.W, f.H, 2), f.W / 2, f.H / 2).Stats;
        var rawStats = DonutAnalyzer.AnalyseFrame(colour.Select(v => (float)v).ToArray(), f.W, f.H).Stats;
        var fixStats = DonutAnalyzer.AnalyseFrame(SoftwareBinning.BlockMean(colour, f.W, f.H, 2), f.W / 2, f.H / 2).Stats;
        Assert.True(refStats.Used >= 10, "the reference frame should hold donuts");
        _out.WriteLine($"mono 2x2: blobs {refStats.Blobs} used {refStats.Used}; mosaic: blobs {rawStats.Blobs} used {rawStats.Used}; mosaic 2x2 mean: blobs {fixStats.Blobs} used {fixStats.Used}");
        // the pattern inflates the noise estimate (no star left) or becomes stars itself: either way few donuts
        Assert.True(rawStats.Used < refStats.Used / 2, "the mosaic should break the analysis");
        Assert.InRange(fixStats.Blobs, refStats.Blobs * 0.8, refStats.Blobs * 1.25);
        Assert.InRange(fixStats.Used, refStats.Used * 0.8, refStats.Used * 1.25);
    }
}
