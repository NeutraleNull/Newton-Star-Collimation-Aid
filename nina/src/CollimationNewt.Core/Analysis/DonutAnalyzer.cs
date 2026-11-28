// Port of core/analysis.js (donut mode): background, detection, rim and hole fits.
// Pixel convention: pixel (i, j) covers [i, i+1) x [j, j+1); its centre is (i + 0.5, j + 0.5).
using System.Runtime.InteropServices;

namespace CollimationNewt.Core.Analysis;

public sealed class Blob {
    public int X0, Y0, X1, Y1, Area;
    /// <summary>Peak: maximum of the background-subtracted image; RawPeak: maximum of the raw ADU frame
    /// (equals Peak when Detect gets no raw frame).</summary>
    public double Flux, Cx, Cy, Peak, RawPeak;
}

public sealed class CircleFit {
    public double Cx, Cy, R, Rms, Ex, Ey, ER;
    public double[] E2 = new double[2];
    public int Used, N;
    public double ClipFrac;
}

/// <summary>Outer rim sharpness of one donut: median 20 %..80 % edge width (px) and its cos/sin(2a) anisotropy (px).</summary>
public sealed class EdgeWidth {
    public double Width;
    public double[] W2 = new double[2];
}

public sealed class Donut {
    public CircleFit Outer, Inner;
    public double RingLevel;
    public double[] Asym = new double[2];
    public double Flux;
    public Blob Blob;
    /// <summary>Null when fewer than 12 directions gave an edge width.</summary>
    public EdgeWidth Edge;
}

public sealed class FrameStats {
    public int Blobs, Saturated, Shape, FitFail, Used, NGood;
    public double MedR = double.NaN, MedRing = double.NaN, MedEdgeRms = double.NaN, MedRingSNR = double.NaN, P75RingSNR = double.NaN;
    /// <summary>Shake protection: median outer edge width (px) and the magnitude of the field-wide common
    /// direction of edge broadening (px; a shake smears all donuts the same way). NaN without edge data.</summary>
    public double MedEdgeWidth = double.NaN, EdgeSmear = double.NaN;
}

public sealed class FrameAnalysis {
    public List<Donut> Items = new();
    public double Sigma;
    public int W, H;
    public FrameStats Stats = new();
}

public static class DonutAnalyzer {
    /// <summary>Frames from this size on use the thread pool for the pixel passes and the donut fits (results are
    /// identical: every row / column block / donut is computed independently and written to its own slot).</summary>
    const long ParallelMinPixels = 1 << 19;
    /// <summary>Threads for one frame (1: everything on the calling thread). Default: all cores but one, at most 8
    /// (N.I.N.A. keeps running beside it; more threads gain little).</summary>
    public static int MaxThreads { get; set; } = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
    static ParallelOptions Par => new() { MaxDegreeOfParallelism = Math.Max(1, MaxThreads) };

    // ---------- background ----------
    public static (Func<double, double, double> Bg, double Sigma) EstimateBackground(float[] data, int W, int H, int cell = 64) {
        var (bg, sigma) = Background(data, W, H, cell);
        return (bg.At, sigma);
    }

    static (BgGrid Grid, double Sigma) Background(float[] data, int W, int H, int cell) {
        int nx = (W + cell - 1) / cell, ny = (H + cell - 1) / cell;
        var grid = new double[nx * ny];
        void CellRow(int gy) {
            // sorting the float samples gives the same order as sorting them as doubles (exact conversion)
            var buf = new float[((cell + 1) / 2) * ((cell + 1) / 2)];
            for (int gx = 0; gx < nx; gx++) {
                int x0 = gx * cell, y0 = gy * cell, x1 = Math.Min(W, x0 + cell), y1 = Math.Min(H, y0 + cell), cnt = 0;
                for (int y = y0; y < y1; y += 2) for (int x = x0; x < x1; x += 2) buf[cnt++] = data[y * W + x];
                var v = buf.AsSpan(0, cnt);
                v.Sort();
                double med = v[cnt >> 1];
                double mad = (double)v[(int)(cnt * 0.75)] - v[(int)(cnt * 0.25)];
                double s = 0; int n = 0;
                foreach (double x in v) if (x < med + 2 * mad) { s += x; n++; }
                // mode estimate (Pearson): 3 med - 2 mean of the clipped values; a flat cell (mad = 0) has none below the median
                var mean = n > 0 ? s / n : med;
                grid[gy * nx + gx] = Math.Min(med, 3 * med - 2 * mean);
            }
        }
        if ((long)W * H < ParallelMinPixels) for (int gy = 0; gy < ny; gy++) CellRow(gy);
        else Parallel.For(0, ny, Par, CellRow);
        var g2 = new double[nx * ny];
        Span<double> tmp = stackalloc double[9];
        for (int gy = 0; gy < ny; gy++) for (int gx = 0; gx < nx; gx++) {
            int m = 0;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) {
                int X = gx + dx, Y = gy + dy;
                if (X >= 0 && Y >= 0 && X < nx && Y < ny) tmp[m++] = grid[Y * nx + X];
            }
            tmp[..m].Sort();
            g2[gy * nx + gx] = tmp[m >> 1];
        }
        var bg = new BgGrid(g2, nx, ny, cell);
        int step = Math.Max(1, W * H / 200000);
        var res = new double[(W * H + step - 1) / step];
        for (int i = 0, k = 0; i < W * H; i += step, k++) { int y = i / W, x = i - y * W; res[k] = data[i] - bg.At(x + 0.5, y + 0.5); }
        // median and MAD: the order statistic, as res[n / 2] of the sorted array
        int t = res.Length >> 1;
        var md = Select(res, t);
        for (int k = 0; k < res.Length; k++) res[k] = Math.Abs(res[k] - md);
        return (bg, 1.4826 * Select(res, t));
    }

    /// <summary>k-th smallest element (0-based), the value sorted[k] of the sorted array; reorders <paramref name="a"/>.
    /// Quickselect (O(n)) for NaN-free data, a full sort otherwise (NaN orders first, as in Array.Sort).</summary>
    static double Select(double[] a, int k) {
        foreach (var v in a) if (double.IsNaN(v)) { Array.Sort(a); return a[k]; }
        int lo = 0, hi = a.Length - 1, budget = 64;
        while (hi > lo) {
            if (--budget < 0) { Array.Sort(a, lo, hi - lo + 1); return a[k]; } // degenerate pivots: bounded worst case
            int mid = lo + ((hi - lo) >> 1);
            double x = a[lo], y = a[mid], z = a[hi];
            double pivot = x < y ? (y < z ? y : x < z ? z : x) : (x < z ? x : y < z ? z : y);
            int i = lo, j = hi;
            while (i <= j) {
                while (a[i] < pivot) i++;
                while (a[j] > pivot) j--;
                if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
            }
            // a[lo..j] <= pivot <= a[i..hi], everything in between equals the pivot
            if (k <= j) hi = j; else if (k >= i) lo = i; else return a[k];
        }
        return a[k];
    }

    /// <summary>Bilinear interpolation of the cell-median grid (cell centres at (i + 0.5) * cell).</summary>
    sealed class BgGrid {
        readonly double[] _g; readonly int _nx, _ny, _cell;
        public BgGrid(double[] g, int nx, int ny, int cell) { _g = g; _nx = nx; _ny = ny; _cell = cell; }

        double Fx(double x, int n) => Math.Min(Math.Max((x - _cell / 2.0) / _cell, 0), n - 1);
        int Ix(double f, int n) => Math.Min((int)Math.Floor(f), Math.Max(n - 2, 0));

        public double At(double x, double y) {
            int nx = _nx, ny = _ny;
            double fx = Fx(x, nx), fy = Fx(y, ny);
            int ix = Ix(fx, nx), iy = Ix(fy, ny);
            double tx = nx > 1 ? fx - ix : 0, ty = ny > 1 ? fy - iy : 0;
            double G(int a, int b) => _g[Math.Min(b, ny - 1) * nx + Math.Min(a, nx - 1)];
            return (1 - tx) * (1 - ty) * G(ix, iy) + tx * (1 - ty) * G(ix + 1, iy) + (1 - tx) * ty * G(ix, iy + 1) + tx * ty * G(ix + 1, iy + 1);
        }

        /// <summary>outp = data - background, row by row. Same arithmetic as <see cref="At"/> per pixel (bit-identical),
        /// with the column terms tabulated once per frame.</summary>
        public void Subtract(float[] data, float[] outp, int W, int H) {
            int nx = _nx, ny = _ny;
            var c0 = new int[W]; var c1 = new int[W]; var tx = new double[W];
            for (int x = 0; x < W; x++) {
                double fx = Fx(x + 0.5, nx); int ix = Ix(fx, nx);
                tx[x] = nx > 1 ? fx - ix : 0; c0[x] = Math.Min(ix, nx - 1); c1[x] = Math.Min(ix + 1, nx - 1);
            }
            void Row(int y) {
                double fy = Fx(y + 0.5, ny); int iy = Ix(fy, ny);
                double ty = ny > 1 ? fy - iy : 0, uy = 1 - ty;
                var g = _g; int r0 = Math.Min(iy, ny - 1) * nx, r1 = Math.Min(iy + 1, ny - 1) * nx, o = y * W;
                for (int x = 0; x < W; x++) {
                    double t = tx[x], u = 1 - t; int a = c0[x], b = c1[x];
                    outp[o + x] = (float)(data[o + x] - (u * uy * g[r0 + a] + t * uy * g[r0 + b] + u * ty * g[r1 + a] + t * ty * g[r1 + b]));
                }
            }
            if ((long)W * H < ParallelMinPixels) for (int y = 0; y < H; y++) Row(y);
            else Parallel.For(0, H, Par, Row);
        }
    }

    public static (float[] Img, double Sigma) SubtractBackground(float[] data, int W, int H, int cell = 64) {
        var (bg, sigma) = Background(data, W, H, cell);
        var outp = new float[W * H];
        // exact per-pixel evaluation (interpolating per block would be faster but changes the numerics vs. the JS reference)
        bg.Subtract(data, outp, W, H);
        return (outp, sigma);
    }

    // ---------- detection ----------
    public static float[] BoxBlur(float[] img, int W, int H, int r) {
        var tmp = new float[W * H]; var outp = new float[W * H];
        int n = 2 * r + 1;
        // horizontal running sum per row
        void RowPass(int y) {
            int o = y * W;
            double s = 0;
            for (int x = -r; x <= r; x++) s += img[o + Math.Min(W - 1, Math.Max(0, x))];
            for (int x = 0; x < W; x++) {
                tmp[o + x] = (float)(s / n);
                s += img[o + Math.Min(W - 1, x + r + 1)] - img[o + Math.Max(0, x - r)];
            }
        }
        // vertical running sums, one accumulator per column, walking down the rows (cache-friendly; per column the
        // same sequence of operations as a column-by-column walk, so the result is bit-identical)
        const int Block = 512;
        void ColumnPass(int blk) {
            int x0 = blk * Block, x1 = Math.Min(W, x0 + Block);
            var acc = new double[x1 - x0];
            for (int y = -r; y <= r; y++) { int o = Math.Min(H - 1, Math.Max(0, y)) * W; for (int x = x0; x < x1; x++) acc[x - x0] += tmp[o + x]; }
            for (int y = 0; y < H; y++) {
                int o = y * W, add = Math.Min(H - 1, y + r + 1) * W, sub = Math.Max(0, y - r) * W;
                for (int x = x0; x < x1; x++) {
                    ref double a = ref acc[x - x0];
                    outp[o + x] = (float)(a / n);
                    a += tmp[add + x] - tmp[sub + x];
                }
            }
        }
        int blocks = (W + Block - 1) / Block;
        if ((long)W * H < ParallelMinPixels) { for (int y = 0; y < H; y++) RowPass(y); for (int b = 0; b < blocks; b++) ColumnPass(b); }
        else { Parallel.For(0, H, Par, RowPass); Parallel.For(0, blocks, Par, ColumnPass); }
        return outp;
    }

    /// <summary>Connected regions above k sigma (on a box-blurred copy). <paramref name="raw"/>: optional ADU frame for Blob.RawPeak.</summary>
    public static List<Blob> Detect(float[] img, int W, int H, double sigma, double k = 3, int blur = 2, int minArea = 60, int edge = 4,
                                    int maxArea = 1_000_000, float[] raw = null) {
        raw ??= img;
        var thr = k * sigma / (2 * blur + 1);
        var blobs = new List<Blob>();
        if (double.IsNaN(thr)) return blobs; // NaN sigma: every pixel would become a blob of its own
        var sm = BoxBlur(img, W, H, blur);
        // a labelled pixel is set to -inf in sm: below any threshold, so it is neither a seed nor pushed again
        var stack = new int[Math.Min(W * H, 1 << 16)];
        for (int p = 0; p < W * H; p++) {
            if (sm[p] <= thr) continue;
            int sp = 0;
            stack[sp++] = p; sm[p] = float.NegativeInfinity;
            var b = new Blob { X0 = W, Y0 = H, X1 = 0, Y1 = 0, Peak = double.NegativeInfinity, RawPeak = double.NegativeInfinity };
            double sx = 0, sy = 0;
            while (sp > 0) {
                int q = stack[--sp], y = q / W, x = q - y * W;
                b.Area++;
                double v = img[q]; b.Flux += v; sx += v * (x + 0.5); sy += v * (y + 0.5);
                if (v > b.Peak) b.Peak = v;
                if (raw[q] > b.RawPeak) b.RawPeak = raw[q];
                if (x < b.X0) b.X0 = x; if (x > b.X1) b.X1 = x; if (y < b.Y0) b.Y0 = y; if (y > b.Y1) b.Y1 = y;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) {
                    int X = x + dx, Y = y + dy;
                    if (X < 0 || Y < 0 || X >= W || Y >= H) continue;
                    int rr = Y * W + X;
                    if (sm[rr] > thr) {
                        sm[rr] = float.NegativeInfinity;
                        if (sp == stack.Length) Array.Resize(ref stack, (int)Math.Min((long)W * H, 2L * stack.Length));
                        stack[sp++] = rr;
                    }
                }
            }
            b.Cx = sx / b.Flux; b.Cy = sy / b.Flux;
            if (b.Area >= minArea && b.Area <= maxArea && b.X0 >= edge && b.Y0 >= edge && b.X1 < W - edge && b.Y1 < H - edge) blobs.Add(b);
        }
        return blobs;
    }

    static double Bilinear(float[] img, int W, int H, double x, double y) {
        double xc = x - 0.5, yc = y - 0.5;
        int ix = (int)Math.Floor(xc), iy = (int)Math.Floor(yc);
        if (ix < 0 || iy < 0 || ix >= W - 1 || iy >= H - 1) return double.NaN;
        double fx = xc - ix, fy = yc - iy; int p = iy * W + ix;
        return (1 - fx) * (1 - fy) * img[p] + fx * (1 - fy) * img[p + 1] + (1 - fx) * fy * img[p + W] + fx * fy * img[p + W + 1];
    }

    // ---------- circle fits ----------
    static ReadOnlySpan<double> Values(IList<double> v) => v switch {
        double[] a => a,
        List<double> l => CollectionsMarshal.AsSpan(l),
        _ => v.ToArray(),
    };

    public static CircleFit FitCircle(IList<double> xs, IList<double> ys, int iters = 8) => FitCircle(Values(xs), Values(ys), iters);

    static CircleFit FitCircle(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, int iters = 8) {
        int n = xs.Length;
        if (n < 5) return null;
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, sz = 0, sxz = 0, syz = 0;
        for (int i = 0; i < n; i++) {
            double x = xs[i], y = ys[i], z = x * x + y * y;
            sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y; sz += z; sxz += x * z; syz += y * z;
        }
        var s = LinAlg.Solve(new[] { new[] { sxx, sxy, sx }, new[] { sxy, syy, sy }, new[] { sx, sy, (double)n } }, new[] { sxz, syz, sz });
        double cx = s[0] / 2, cy = s[1] / 2, R = Math.Sqrt(s[2] + cx * cx + cy * cy);
        var w = new double[n]; Array.Fill(w, 1.0);
        var res = new double[n]; var ar = new double[n];
        var N = new double[3][] { new double[3], new double[3], new double[3] };
        int used = n;
        // Gauss-Newton normal matrix of the weighted residuals d - R, J = (-dx/d, -dy/d, -1); accumulates into N (cleared) and g
        void Normal(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, Span<double> g, out double sw, out double ss) {
            for (int a = 0; a < 3; a++) Array.Clear(N[a]);
            sw = 0; ss = 0;
            for (int i = 0; i < n; i++) {
                double wi = w[i];
                if (wi == 0) continue;
                double dx = xs[i] - cx, dy = ys[i] - cy, d = Math.Sqrt(dx * dx + dy * dy);
                if (d == 0) d = 1e-9;
                double j0 = -dx / d, j1 = -dy / d, j2 = -1, r = d - R;
                g[0] += wi * j0 * r; g[1] += wi * j1 * r; g[2] += wi * j2 * r;
                N[0][0] += wi * j0 * j0; N[0][1] += wi * j0 * j1; N[0][2] += wi * j0 * j2;
                N[1][0] += wi * j1 * j0; N[1][1] += wi * j1 * j1; N[1][2] += wi * j1 * j2;
                N[2][0] += wi * j2 * j0; N[2][1] += wi * j2 * j1; N[2][2] += wi * j2 * j2;
                sw += wi; ss += wi * r * r;
            }
        }
        Span<double> gv = stackalloc double[3];
        for (int it = 0; it < iters; it++) {
            for (int i = 0; i < n; i++) { res[i] = Math.Sqrt((xs[i] - cx) * (xs[i] - cx) + (ys[i] - cy) * (ys[i] - cy)) - R; ar[i] = Math.Abs(res[i]); }
            Array.Sort(ar);
            var mad = Math.Max(1e-3, 1.4826 * ar[n >> 1]);
            var c = 4.685 * mad;
            used = 0;
            for (int i = 0; i < n; i++) { var u = res[i] / c; w[i] = Math.Abs(u) < 1 ? Math.Pow(1 - u * u, 2) : 0; if (w[i] > 0) used++; }
            gv.Clear();
            Normal(xs, ys, gv, out _, out _);
            var st = LinAlg.Solve(N, new[] { -gv[0], -gv[1], -gv[2] });
            cx += st[0]; cy += st[1]; R += st[2];
            if (Math.Abs(st[0]) + Math.Abs(st[1]) + Math.Abs(st[2]) < 1e-5) break;
        }
        gv.Clear();
        Normal(xs, ys, gv, out double sw, out double ss);
        var s2 = ss / Math.Max(1, sw - 3);
        var cov = LinAlg.Inverse(N);
        return new CircleFit { Cx = cx, Cy = cy, R = R, Rms = Math.Sqrt(s2), Ex = Math.Sqrt(s2 * cov[0][0]), Ey = Math.Sqrt(s2 * cov[1][1]), ER = Math.Sqrt(s2 * cov[2][2]), Used = used, N = n };
    }

    /// <summary>Rim model r(phi) = R + a2 cos 2phi + b2 sin 2phi around (cx, cy); centre absorbs the first harmonic.</summary>
    public static CircleFit FitRimFourier(IList<double> xs, IList<double> ys, bool[] keep, CircleFit c0, bool m2) =>
        FitRimFourier(Values(xs), Values(ys), keep, c0, m2, new double[xs.Count * 6]);

    /// <param name="rows">scratch, at least 6 * xs.Length</param>
    static CircleFit FitRimFourier(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, bool[] keep, CircleFit c0, bool m2, double[] rows) {
        int m = m2 ? 5 : 3;
        double cx = c0.Cx, cy = c0.Cy;
        double[] p = null; double rms = 0; int used = 0; double[][] cov = null;
        // design rows (1, cos, sin[, cos 2, sin 2]) with the radius as right-hand side, row k at rows[k * (m + 1)]
        int Rows(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, double[] rows) {
            int k = 0;
            for (int i = 0; i < xs.Length; i++) {
                if (!keep[i]) continue;
                double dx = xs[i] - cx, dy = ys[i] - cy, r = Math.Sqrt(dx * dx + dy * dy), ph = Math.Atan2(dy, dx);
                var row = rows.AsSpan(k++ * (m + 1), m + 1);
                row[0] = 1; row[1] = Math.Cos(ph); row[2] = Math.Sin(ph);
                if (m2) { row[3] = Math.Cos(2 * ph); row[4] = Math.Sin(2 * ph); }
                row[m] = r;
            }
            return k;
        }
        double[][] Normal(int count, double[] b) {
            var a = new double[m][];
            for (int i = 0; i < m; i++) a[i] = new double[m];
            for (int k = 0; k < count; k++) {
                var row = rows.AsSpan(k * (m + 1), m + 1);
                for (int i = 0; i < m; i++) for (int j = 0; j < m; j++) a[i][j] += row[i] * row[j];
                if (b != null) for (int i = 0; i < m; i++) b[i] += row[i] * row[m];
            }
            return a;
        }
        for (int it = 0; it < 12; it++) {
            used = Rows(xs, ys, rows);
            if (used < (m2 ? 10 : 6)) return null;
            var b = new double[m];
            var a = Normal(used, b);
            p = LinAlg.Solve(a, b);
            cx += p[1]; cy += p[2];
            // residual scatter of this fit (also the error scale if the centre does not converge)
            double ss = 0;
            for (int k = 0; k < used; k++) {
                var row = rows.AsSpan(k * (m + 1), m + 1);
                double v = 0; for (int j = 0; j < m; j++) v += row[j] * p[j];
                ss += (row[m] - v) * (row[m] - v);
            }
            rms = Math.Sqrt(ss / Math.Max(1, used - m));
            if (Math.Abs(p[1]) + Math.Abs(p[2]) < 1e-5) {
                cov = LinAlg.Inverse(a);
                break;
            }
        }
        // not converged in 12 steps: covariance at the final centre, scatter of the last fit
        cov ??= LinAlg.Inverse(Normal(Rows(xs, ys, rows), null));
        return new CircleFit {
            Cx = cx, Cy = cy, R = p[0], E2 = m2 ? new[] { p[3], p[4] } : new double[2], Rms = rms,
            Ex = rms * Math.Sqrt(cov[1][1]), Ey = rms * Math.Sqrt(cov[2][2]), ER = rms * Math.Sqrt(cov[0][0]), Used = used, N = xs.Length,
        };
    }

    /// <summary>Vignetting cuts light away: clipped rim points lie inside. Remove the most-inside points
    /// (with a small angular guard band) until the rest scatters like noise around the rim model.</summary>
    public static CircleFit FitRim(IList<double> xs, IList<double> ys, double guardDeg = 6, double maxRemove = 0.6) =>
        FitRim(Values(xs), Values(ys), guardDeg, maxRemove);

    static CircleFit FitRim(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, double guardDeg = 6, double maxRemove = 0.6) {
        int n = xs.Length;
        var keep = new bool[n]; Array.Fill(keep, true);
        var c0 = FitCircle(xs, ys);
        if (c0 == null) return null;
        var rows = new double[6 * n];
        var c = FitRimFourier(xs, ys, keep, c0, false, rows);
        if (c == null) return null;
        double g = guardDeg * Math.PI / 180;
        bool useM2 = false;
        int kept = n;
        // per kept point and pass: polar angle around the current centre and residual against the rim model
        var ang = new double[n]; var res = new double[n]; var idx = new int[n]; var dif = new double[n];
        // stable order by angle, like OrderBy (ties by index)
        Comparison<int> byAngle = (p, q) => { int o = ang[p].CompareTo(ang[q]); return o != 0 ? o : p.CompareTo(q); };
        for (int it = 0; it < 60; it++) {
            int m = 0;
            for (int i = 0; i < n; i++) {
                if (!keep[i]) continue;
                idx[m++] = i;
                double dx = xs[i] - c.Cx, dy = ys[i] - c.Cy, ph = Math.Atan2(dy, dx);
                ang[i] = ph;
                res[i] = Math.Sqrt(dx * dx + dy * dy) - (c.R + c.E2[0] * Math.Cos(2 * ph) + c.E2[1] * Math.Sin(2 * ph));
            }
            var kept0 = idx.AsSpan(0, m);
            int worst = -1; double wr = double.PositiveInfinity;
            foreach (var i in kept0) if (res[i] < wr) { wr = res[i]; worst = i; }
            kept0.Sort(byAngle);
            for (int k = 1; k < m; k++) dif[k - 1] = Math.Abs(res[kept0[k]] - res[kept0[k - 1]]);
            var dv = dif.AsSpan(0, Math.Max(0, m - 1));
            dv.Sort();
            var scale = Math.Max(0.02, dv.Length > 0 ? 1.4826 * dv[dv.Length >> 1] / Math.Sqrt(2) : 0.1);
            if (wr > -Math.Max(3.5 * scale, 0.08)) {
                if (!useM2) { useM2 = true; var c2m = FitRimFourier(xs, ys, keep, c, true, rows); if (c2m != null) c = c2m; continue; }
                break;
            }
            var aw = ang[worst];
            foreach (var i in kept0) {
                var d = Math.Abs(Math.Atan2(Math.Sin(ang[i] - aw), Math.Cos(ang[i] - aw)));
                if (d < g || i == worst) { keep[i] = false; kept--; }
            }
            if (kept < (1 - maxRemove) * n) { c.ClipFrac = 1; return c; }
            var c2 = FitRimFourier(xs, ys, keep, c, useM2, rows);
            if (c2 == null) break;
            c = c2;
        }
        c.ClipFrac = 1 - kept / (double)n;
        return c;
    }

    // ---------- donut measurement ----------
    public static Donut MeasureDonut(float[] img, int W, int H, Blob blob, int nAng = 120, double level = 0.5, int smooth = 1) {
        double cx = blob.Cx, cy = blob.Cy;
        double R0 = ((blob.X1 - blob.X0) + (blob.Y1 - blob.Y0)) / 4.0 + 0.5;
        double R0init = R0;
        if (R0 < 5) return null;
        int pad = (int)Math.Ceiling(R0 * 0.5) + 6;
        int sx0 = Math.Max(0, blob.X0 - pad), sy0 = Math.Max(0, blob.Y0 - pad);
        int sx1 = Math.Min(W - 1, blob.X1 + pad), sy1 = Math.Min(H - 1, blob.Y1 + pad);
        int sw = sx1 - sx0 + 1, sh = sy1 - sy0 + 1;
        var st = new float[sw * sh];
        for (int y = 0; y < sh; y++) img.AsSpan((sy0 + y) * W + sx0, sw).CopyTo(st.AsSpan(y * sw, sw));
        if (smooth > 0) st = BoxBlur(st, sw, sh, smooth);
        double At(double x, double y) => Bilinear(st, sw, sh, x - sx0, y - sy0);

        CircleFit outer = null, inner = null; double ringLevel = 0;
        var wa = new List<double>(); var wv = new List<double>();
        for (int pass = 0; pass < 3; pass++) {
            var ox = new List<double>(); var oy = new List<double>(); var ix = new List<double>(); var iy = new List<double>();
            wa.Clear(); wv.Clear(); // outer edge width (20 %..80 % of the ring peak) per direction
            double rmax = R0 * 1.35 + 4, dr = 0.2;
            int nS = (int)Math.Ceiling(rmax / dr);
            var prof = new double[nS];
            var peaks = new List<double>();
            for (int k = 0; k < nAng; k++) {
                double a = 2 * Math.PI * (k + 0.5) / nAng, ca = Math.Cos(a), sa = Math.Sin(a);
                double pmax = double.NegativeInfinity; int imax = 0;
                for (int i = 0; i < nS; i++) {
                    var v = At(cx + i * dr * ca, cy + i * dr * sa);
                    prof[i] = double.IsNaN(v) ? 0 : v;
                    if (prof[i] > pmax) { pmax = prof[i]; imax = i; }
                }
                if (pmax <= 0) continue;
                peaks.Add(pmax);
                var lv = level * pmax;
                // outer edge: from outside inwards
                double CrossOut(double l) {
                    for (int i = nS - 1; i > imax; i--)
                        if (prof[i - 1] >= l && prof[i] < l) return (i - 1 + (prof[i - 1] - l) / (prof[i - 1] - prof[i])) * dr;
                    return double.NaN;
                }
                var ro = CrossOut(lv);
                if (double.IsFinite(ro)) { ox.Add(cx + ro * ca); oy.Add(cy + ro * sa); }
                // edge width: a shaking telescope smears the rim along the direction of motion
                var w = CrossOut(0.2 * pmax) - CrossOut(0.8 * pmax);
                if (double.IsFinite(w)) { wa.Add(a); wv.Add(w); }
                if (prof[0] < lv) {
                    for (int i = 0; i < imax; i++) {
                        if (prof[i] < lv && prof[i + 1] >= lv) {
                            var r = (i + (lv - prof[i]) / (prof[i + 1] - prof[i])) * dr;
                            ix.Add(cx + r * ca); iy.Add(cy + r * sa);
                            break;
                        }
                    }
                }
            }
            outer = FitRim(ox, oy);
            if (outer == null || !double.IsFinite(outer.R) || outer.R < 3 || outer.R > 2 * R0init ||
                Math.Sqrt((outer.Cx - blob.Cx) * (outer.Cx - blob.Cx) + (outer.Cy - blob.Cy) * (outer.Cy - blob.Cy)) > R0init) return null;
            inner = ix.Count > 12 ? FitCircle(ix, iy) : null;
            if (inner != null && (!double.IsFinite(inner.R) || inner.R <= 0 || inner.R > outer.R ||
                Math.Sqrt((inner.Cx - outer.Cx) * (inner.Cx - outer.Cx) + (inner.Cy - outer.Cy) * (inner.Cy - outer.Cy)) > outer.R)) inner = null;
            double nx = inner != null ? (inner.Cx + outer.Cx) / 2 : outer.Cx, ny = inner != null ? (inner.Cy + outer.Cy) / 2 : outer.Cy;
            var moved = Math.Sqrt((nx - cx) * (nx - cx) + (ny - cy) * (ny - cy));
            cx = nx; cy = ny; R0 = outer.R;
            peaks.Sort();
            ringLevel = peaks.Count > 0 ? peaks[peaks.Count >> 1] : 0;
            if (moved < 0.02) break;
        }
        var asym = new double[2];
        if (inner != null) {
            double r1 = inner.R + 0.35 * (outer.R - inner.R), r2 = inner.R + 0.75 * (outer.R - inner.R);
            double a0 = 0, a1 = 0, b1 = 0;
            for (int k = 0; k < 90; k++) {
                var a = 2 * Math.PI * (k + 0.5) / 90;
                double s = 0; int m = 0;
                for (var r = r1; r <= r2; r += 0.5) { var v = Bilinear(img, W, H, outer.Cx + r * Math.Cos(a), outer.Cy + r * Math.Sin(a)); if (!double.IsNaN(v)) { s += v; m++; } }
                if (m == 0) continue;
                s /= m; a0 += s; a1 += s * Math.Cos(a); b1 += s * Math.Sin(a);
            }
            if (a0 > 0) asym = new[] { 2 * a1 / a0, 2 * b1 / a0 };
        }
        return new Donut { Outer = outer, Inner = inner, RingLevel = ringLevel, Asym = asym, Flux = blob.Flux, Blob = blob, Edge = EdgeWidthOf(wa, wv) };
    }

    /// <summary>Median outer-edge width and its cos/sin(2a) anisotropy (px) from the per-direction widths
    /// <paramref name="wv"/> at angles <paramref name="wa"/> (rad). Clipped or vignetted directions give
    /// outliers and are dropped. Null with fewer than 12 directions.</summary>
    public static EdgeWidth EdgeWidthOf(IReadOnlyList<double> wa, IReadOnlyList<double> wv) {
        if (wv.Count < 12) return null;
        var med = wv.OrderBy(v => v).ElementAt(wv.Count >> 1);
        double c = 0, s = 0; int n = 0;
        for (int k = 0; k < wv.Count; k++) {
            if (wv[k] > 3 * med + 1) continue;
            c += wv[k] * Math.Cos(2 * wa[k]); s += wv[k] * Math.Sin(2 * wa[k]); n++;
        }
        return n < 12 ? null : new EdgeWidth { Width = med, W2 = new[] { 2 * c / n, 2 * s / n } };
    }

    /// <summary>Full donut measurement of one frame (data in ADU). A blob counts as saturated when its raw peak
    /// exceeds <paramref name="satADU"/> (raw, not background-subtracted: a bright sky must not hide clipped stars).</summary>
    public static FrameAnalysis AnalyseFrame(float[] data, int W, int H, double satADU = 60000, double maxClip = 0.6) {
        if (data == null || W <= 0 || H <= 0 || data.Length < (long)W * H) return new FrameAnalysis { W = W, H = H, Sigma = double.NaN };
        var (img, sigma) = SubtractBackground(data, W, H);
        var blobs = Detect(img, W, H, sigma, 3, 2, 60, raw: data);
        var fa = new FrameAnalysis { Sigma = sigma, W = W, H = H };
        var st = fa.Stats;
        st.Blobs = blobs.Count;
        var cand = new List<Blob>();
        foreach (var b in blobs) {
            if (b.RawPeak > satADU) { st.Saturated++; continue; }
            int bw = b.X1 - b.X0 + 1, bh = b.Y1 - b.Y0 + 1;
            if (bw / (double)bh > 1.35 || bh / (double)bw > 1.35) { st.Shape++; continue; }
            var fill = b.Area / (Math.PI * bw * bh / 4);
            if (fill < 0.55) { st.Shape++; continue; }
            cand.Add(b);
        }
        // donuts are independent: measured in parallel, collected in blob order (same result as one by one)
        var meas = new Donut[cand.Count];
        if (cand.Count < 8) for (int i = 0; i < cand.Count; i++) meas[i] = MeasureDonut(img, W, H, cand[i]);
        else Parallel.For(0, cand.Count, Par, i => meas[i] = MeasureDonut(img, W, H, cand[i]));
        foreach (var d in meas) {
            if (d != null && d.Inner != null && d.Outer.ClipFrac < maxClip) fa.Items.Add(d);
            else st.FitFail++;
        }
        double Med(IEnumerable<double> a) { var v = a.Where(double.IsFinite).OrderBy(x => x).ToList(); return v.Count > 0 ? v[v.Count >> 1] : double.NaN; }
        st.MedR = Med(fa.Items.Select(d => d.Outer.R));
        st.MedRing = Med(fa.Items.Select(d => d.RingLevel));
        st.MedEdgeRms = Med(fa.Items.Select(d => d.Outer.Rms));
        // rim sharpness for the shake protection: median edge width and the field-wide common
        // direction of edge broadening (a shake smears all donuts the same way)
        var ew = fa.Items.Select(d => d.Edge).Where(e => e != null).ToList();
        if (ew.Count > 0) {
            st.MedEdgeWidth = Med(ew.Select(e => e.Width));
            double m0 = Med(ew.Select(e => e.W2[0])), m1 = Med(ew.Select(e => e.W2[1]));
            st.EdgeSmear = Math.Sqrt(m0 * m0 + m1 * m1);
        }
        st.MedRingSNR = Med(fa.Items.Select(d => d.RingLevel / sigma));
        var snrs = fa.Items.Select(d => d.RingLevel / sigma).OrderBy(v => v).ToList();
        st.P75RingSNR = snrs.Count > 0 ? snrs[(int)(snrs.Count * 0.75)] : double.NaN;
        st.NGood = snrs.Count(v => v >= 5);
        st.Used = fa.Items.Count;
        return fa;
    }
}
