// Software binning of raw camera pixels, used for colour (Bayer) sensors. Every even n×n block of a Bayer mosaic
// holds red, green and blue pixels in the same proportion (1 : 2 : 1), so the block mean removes the colour pattern
// whatever its layout (RGGB, GRBG, ...) or offset. The binning of a colour camera itself may keep the mosaic (ZWO
// combines same-colour pixels unless "mono bin" is on), and the analysis would take the pattern for noise and stars.

namespace CollimationNewt.Core.Analysis;

public static class SoftwareBinning {
    /// <summary>Block size for a colour sensor from the binning setting: even, so that every block holds red, green
    /// and blue 1 : 2 : 1 (setting 1-2 gives 2x2, 3-4 gives 4x4).</summary>
    // shortcut: CMYG2 and LRGB sensors repeat their filters over more than 2x2 pixels, so the mean only weakens their
    // pattern; such cameras are rare, upgrade (block 4) if one reports dropped frames.
    public static int ColourBlock(int binning) => binning <= 2 ? 2 : 4;

    /// <summary>Mean of each n×n block of <paramref name="raw"/> (row-major, <paramref name="width"/> × <paramref name="height"/>)
    /// as an image of (width / n) × (height / n); a last partial row or column of blocks is dropped. A block with a pixel above
    /// <paramref name="satADU"/> gets that pixel's value, so the analysis still drops the star as saturated.
    /// Reuses <paramref name="reuse"/> when it has the size.</summary>
    public static float[] BlockMean(ushort[] raw, int width, int height, int n, float[] reuse = null, double satADU = DonutAnalyzer.DefaultSatADU) {
        ArgumentNullException.ThrowIfNull(raw);
        if (n is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(n), n, "block size 1..16");
        if (width < n || height < n || raw.Length < (long)width * height) throw new ArgumentException("image smaller than one block or than width × height", nameof(raw));
        int w = width / n, h = height / n;
        var dst = reuse?.Length == w * h ? reuse : GC.AllocateUninitializedArray<float>(w * h);
        float inv = 1f / (n * n);
        Parallel.For(0, h, DonutAnalyzer.Par, y => {
            for (int x = 0; x < w; x++) {
                int sum = 0, max = 0; // n <= 16: the sum stays below 2^24, so it is exact as int and as float
                for (int dy = 0; dy < n; dy++) {
                    int row = (y * n + dy) * width + x * n;
                    for (int dx = 0; dx < n; dx++) { int v = raw[row + dx]; sum += v; if (v > max) max = v; }
                }
                dst[y * w + x] = max > satADU ? max : sum * inv;
            }
        });
        return dst;
    }
}
