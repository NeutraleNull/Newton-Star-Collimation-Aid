// Port of core/fieldfit.js: per-donut samples -> field models -> C (coma-free point),
// H (shadow-centred point), T (focal-plane tilt), corrector residual coma.
using CollimationNewt.Core.Analysis;
using CollimationNewt.Core.Optics;

namespace CollimationNewt.Core.Fit;

/// <summary>One measured donut in sensor coordinates (mm).</summary>
public sealed record DonutSample(double[] Q, double[] Hole, double R, double ER, double EH, int Sigma, int Frame, double Clip);

public sealed class HoleFieldResult {
    public double[] G, K, G0, C0, EC0, H, EH, C, EC;
    public double? EK;
    public int Used; public double Chi;
}

public sealed class OneSideResult {
    public bool Separable;
    public double KIso, EK, RhoBar; public int Sigma;
    public double[] G0, C0, EC0, H, EH, D0, ED0;
    public int Used; public double Chi;
}

/// <summary>Linear part of the hole offsets of one frame (see <see cref="FieldFit.FitHoleSlope"/>).</summary>
public sealed record HoleSlope(double[] A, double[][] CovA, double Rho, int N);

/// <summary>Side: +1 / -1 (the frame's focus side), 0 undecided. Score ~ +-1, Err its uncertainty.</summary>
public sealed record FocusSideReading(int Side, double Score, double Err);

public sealed class SizeFieldResult {
    public double[] T, ET; public double Curv;
    public List<(int Frame, double Focus)> Focus = new();
    public int Used; public double Chi;
}

public static class FieldFit {
    public static double[] PixToSensor(double x, double y, int W, int H, double pixMM) => new[] { (x - W / 2.0) * pixMM, (H / 2.0 - y) * pixMM };

    /// <summary>Convert analysed donuts of one frame. focusMM: + = extrafocal.</summary>
    public static List<DonutSample> DonutSamples(FrameAnalysis an, int frameId, double focusMM, double pixMM) {
        int sgn = Math.Sign(focusMM);
        return an.Items.Where(d => d.Inner != null).Select(d => new DonutSample(
            PixToSensor(d.Outer.Cx, d.Outer.Cy, an.W, an.H, pixMM),
            new[] { (d.Inner.Cx - d.Outer.Cx) * pixMM, -(d.Inner.Cy - d.Outer.Cy) * pixMM },
            d.Outer.R * pixMM, d.Outer.ER * pixMM,
            Math.Sqrt(d.Inner.Ex * d.Inner.Ex + d.Inner.Ey * d.Inner.Ey + d.Outer.Ex * d.Outer.Ex + d.Outer.Ey * d.Outer.Ey) * pixMM,
            sgn, frameId, d.Outer.ClipFrac)).ToList();
    }

    sealed record Fit(double[] Sol, double[][] Cov, int Used, double Chi);

    /// <summary>Iteratively clipped weighted least squares. build(sample) -> the sample's rows (row, y, weight);
    /// a sample is dropped when its residual exceeds clip * 1.48 * the median residual of the used samples.</summary>
    static Fit RobustFit(Func<DonutSample, List<(double[] r, double y, double w)>> build, IList<DonutSample> samples, int nPar, double clip = 3.5, int iters = 4) {
        int ns = samples.Count;
        var built = new List<(double[] r, double y, double w)>[ns]; // the rows do not change between iterations
        for (int k = 0; k < ns; k++) built[k] = build(samples[k]);
        // weighted squared residuals of sample k, added to acc row by row
        void Chi2(int k, double[] sol, ref double acc, ref int n) {
            foreach (var (r, y, w) in built[k]) { double p = 0; for (int i = 0; i < nPar; i++) p += r[i] * sol[i]; acc += w * (y - p) * (y - p); n++; }
        }
        var use = new bool[ns]; Array.Fill(use, true);
        var res = new double[ns];
        double[] sol = null; double chi = 1;
        List<double[]> rows = null; List<double> wts = null;
        for (int it = 0; it < iters; it++) {
            rows = new(); var rhs = new List<double>(); wts = new();
            for (int k = 0; k < ns; k++) if (use[k]) foreach (var (r, y, w) in built[k]) { rows.Add(r); rhs.Add(y); wts.Add(w); }
            if (rows.Count < nPar + 2) return null;
            sol = LinAlg.Lstsq(rows, rhs, wts);
            int cnt = 0;
            for (int k = 0; k < ns; k++) { double r2 = 0; Chi2(k, sol, ref r2, ref cnt); res[k] = Math.Sqrt(r2); }
            var ur = res.Where((_, k) => use[k]).OrderBy(v => v).ToList();
            var med = ur.Count > 0 ? ur[ur.Count >> 1] : 1;
            if (!(med > 0)) med = 1; // 0 or NaN, like `|| 1` in the JS reference
            bool changed = false;
            for (int k = 0; k < ns; k++) { var u = res[k] < clip * 1.48 * med; if (u != use[k]) changed = true; use[k] = u; }
            double ss = 0; int n = 0;
            for (int k = 0; k < ns; k++) if (use[k]) Chi2(k, sol, ref ss, ref n);
            chi = ss / Math.Max(1, n - nPar);
            if (!changed) break;
        }
        var cov = LinAlg.LstsqCov(rows, wts).Select(r => r.Select(v => v * chi).ToArray()).ToArray();
        return new Fit(sol, cov, use.Count(u => u), chi);
    }

    static double[] Propagate(double[] a, double[][] cov) => new[] { 0, 1 }.Select(i => {
        double v = 0;
        for (int j = 0; j < 2; j++) for (int k = 0; k < 2; k++) v += a[2 * i + j] * cov[j][k] * a[2 * i + k];
        return Math.Sqrt(Math.Max(v, 0));
    }).ToArray();

    /// <summary>h = sigma (R/a)(G q + g0) + K q + c0. isoK: K = k I (radial residual coma of the corrector).</summary>
    public static HoleFieldResult FitHoleField(IList<DonutSample> samples, ScopeConfig sc, double[] fixG = null, double[] fixK = null, bool isoK = false, double floor = 0.4e-3) {
        double a = sc.D / 2;
        bool freeG = fixG == null, freeK = fixK == null;
        int nK = isoK ? 1 : 4, n = 0, iG = -1, iK = -1;
        if (freeG) { iG = n; n += 4; }
        int ig0 = n; n += 2;
        if (freeK) { iK = n; n += nK; }
        int ic0 = n; n += 2;
        List<(double[], double, double)> Build(DonutSample s) {
            var sr = s.Sigma * s.R / a;
            var w = 1 / (s.EH * s.EH + floor * floor);
            var outp = new List<(double[], double, double)>();
            for (int c = 0; c < 2; c++) {
                var r = new double[n]; var y = s.Hole[c];
                if (freeG) { r[iG + 2 * c] = sr * s.Q[0]; r[iG + 2 * c + 1] = sr * s.Q[1]; } else y -= sr * (fixG[2 * c] * s.Q[0] + fixG[2 * c + 1] * s.Q[1]);
                r[ig0 + c] = sr;
                if (freeK && isoK) r[iK] = s.Q[c];
                else if (freeK) { r[iK + 2 * c] = s.Q[0]; r[iK + 2 * c + 1] = s.Q[1]; } else y -= fixK[2 * c] * s.Q[0] + fixK[2 * c + 1] * s.Q[1];
                r[ic0 + c] = 1;
                outp.Add((r, y, w));
            }
            return outp;
        }
        var fit = RobustFit(Build, samples, n);
        if (fit == null) return null;
        var p = fit.Sol;
        var G = freeG ? p[iG..(iG + 4)] : fixG;
        var K = freeK ? (isoK ? new[] { p[iK], 0, 0, p[iK] } : p[iK..(iK + 4)]) : fixK;
        var g0 = new[] { p[ig0], p[ig0 + 1] }; var c0 = new[] { p[ic0], p[ic0 + 1] };
        var gi = LinAlg.Inv2(G);
        var res = new HoleFieldResult {
            G = G, K = K, G0 = g0, C0 = c0, Used = fit.Used, Chi = fit.Chi,
            H = LinAlg.Mv(gi, g0).Select(v => -v).ToArray(),
            EH = Propagate(gi, new[] { new[] { fit.Cov[ig0][ig0], fit.Cov[ig0][ig0 + 1] }, new[] { fit.Cov[ig0 + 1][ig0], fit.Cov[ig0 + 1][ig0 + 1] } }),
            EC0 = new[] { Math.Sqrt(Math.Max(0, fit.Cov[ic0][ic0])), Math.Sqrt(Math.Max(0, fit.Cov[ic0 + 1][ic0 + 1])) },
        };
        if (freeK && isoK) res.EK = Math.Sqrt(Math.Max(0, fit.Cov[iK][iK]));
        var detK = K[0] * K[3] - K[1] * K[2];
        if (Math.Abs(detK) > 1e-12) {
            var ki = LinAlg.Inv2(K);
            res.C = LinAlg.Mv(ki, c0).Select(v => -v).ToArray();
            res.EC = Propagate(ki, new[] { new[] { fit.Cov[ic0][ic0], fit.Cov[ic0][ic0 + 1] }, new[] { fit.Cov[ic0 + 1][ic0], fit.Cov[ic0 + 1][ic0 + 1] } });
        }
        return res;
    }

    /// <summary>sigma R 2N = focus_frame + s_u u + s_v v + c2 |q|^2 ; T = -(s_u, s_v) (best-focus surface tilt).</summary>
    public static SizeFieldResult FitSizeField(IList<DonutSample> samples, ScopeConfig sc, double floor = 0.3e-3, bool curvature = true) {
        var n2 = 2 * sc.F / sc.D;
        var frames = samples.Select(s => s.Frame).Distinct().ToList();
        int nf = frames.Count, n = nf + (curvature ? 3 : 2);
        List<(double[], double, double)> Build(DonutSample s) {
            var r = new double[n];
            r[frames.IndexOf(s.Frame)] = 1;
            r[nf] = s.Q[0]; r[nf + 1] = s.Q[1];
            if (curvature) r[nf + 2] = s.Q[0] * s.Q[0] + s.Q[1] * s.Q[1];
            var e = s.ER * n2;
            return new() { (r, s.Sigma * s.R * n2, 1 / (e * e + floor * n2 * floor * n2)) };
        }
        var fit = RobustFit(Build, samples, n);
        if (fit == null) return null;
        var p = fit.Sol;
        var res = new SizeFieldResult {
            T = new[] { -p[nf], -p[nf + 1] }, ET = new[] { Math.Sqrt(Math.Max(0, fit.Cov[nf][nf])), Math.Sqrt(Math.Max(0, fit.Cov[nf + 1][nf + 1])) },
            Curv = curvature ? p[nf + 2] : 0, Used = fit.Used, Chi = fit.Chi,
        };
        for (int i = 0; i < nf; i++) res.Focus.Add((frames[i], p[i]));
        return res;
    }

    /// <summary>Theoretical shadow parallax matrix G = -E_z O M^-1.</summary>
    public static double[] TheoryG(ScopeConfig sc) {
        var s = new Newtonian(sc, new MisalignState { Focus = 1 });
        var o = new double[4]; var u = new[] { 0.0, 0, 1 };
        var pts = new[] { new[] { 0.0, 0 }, new[] { 10.0, 0 }, new[] { 0.0, 10 } }.Select(p => { s.TracePupil(p[0], p[1], u, 0, o); return new[] { o[0], o[1] }; }).ToArray();
        var L = new[] { (pts[1][0] - pts[0][0]) / 10, (pts[2][0] - pts[0][0]) / 10, (pts[1][1] - pts[0][1]) / 10, (pts[2][1] - pts[0][1]) / 10 };
        var rho = Math.Sqrt(Math.Abs(L[0] * L[3] - L[1] * L[2]));
        var O = L.Select(v => v / rho).ToArray();
        var (_, mi) = s.PlateScale();
        var ez = s.SE[2];
        var om = new[] { O[0] * mi[0] + O[1] * mi[2], O[0] * mi[1] + O[1] * mi[3], O[2] * mi[0] + O[3] * mi[2], O[2] * mi[1] + O[3] * mi[3] };
        return om.Select(v => -ez * v).ToArray();
    }

    /// <summary>All frames on one side of focus, G fixed to theory. Two distances separate g0 and c0;
    /// with one distance only d0 = sigma*rho*g0 + c0 is measurable.</summary>
    public static OneSideResult FitHoleFieldOneSide(IList<DonutSample> samples, ScopeConfig sc, double[] G, double floor = 0.4e-3, double minRhoRatio = 1.35) {
        if (samples.Count == 0) return null; // the percentile lookups below need data (JS: robustFit returns null)
        double a = sc.D / 2;
        var rhos = samples.Select(s => s.R / a).OrderBy(v => v).ToList();
        double r10 = rhos[(int)(rhos.Count * 0.1)], r90 = rhos[(int)(rhos.Count * 0.9)];
        bool separable = r90 / r10 >= minRhoRatio;
        int n = separable ? 5 : 3;
        List<(double[], double, double)> Build(DonutSample s) {
            var sr = s.Sigma * s.R / a;
            var w = 1 / (s.EH * s.EH + floor * floor);
            var outp = new List<(double[], double, double)>();
            for (int c = 0; c < 2; c++) {
                var r = new double[n];
                var y = s.Hole[c] - sr * (G[2 * c] * s.Q[0] + G[2 * c + 1] * s.Q[1]);
                r[0] = s.Q[c];
                if (separable) { r[1 + c] = sr; r[3 + c] = 1; } else r[1 + c] = 1;
                outp.Add((r, y, w));
            }
            return outp;
        }
        var fit = RobustFit(Build, samples, n);
        if (fit == null) return null;
        var p = fit.Sol; var cv = fit.Cov;
        var res = new OneSideResult {
            Separable = separable, KIso = p[0], EK = Math.Sqrt(Math.Max(0, cv[0][0])), Used = fit.Used, Chi = fit.Chi,
            Sigma = Math.Sign(samples[0].Sigma), RhoBar = samples.Average(s => s.R / a),
        };
        if (separable) {
            res.G0 = new[] { p[1], p[2] }; res.C0 = new[] { p[3], p[4] };
            res.EC0 = new[] { Math.Sqrt(Math.Max(0, cv[3][3])), Math.Sqrt(Math.Max(0, cv[4][4])) };
            var gi = LinAlg.Inv2(G);
            res.H = LinAlg.Mv(gi, res.G0).Select(v => -v).ToArray();
            res.EH = Propagate(gi, new[] { new[] { cv[1][1], cv[1][2] }, new[] { cv[2][1], cv[2][2] } });
        } else {
            res.D0 = new[] { p[1], p[2] };
            res.ED0 = new[] { Math.Sqrt(Math.Max(0, cv[1][1])), Math.Sqrt(Math.Max(0, cv[2][2])) };
        }
        return res;
    }
    // ---- Which side of focus? (manual focusing without a focuser, focuser direction check) ----
    // The obstruction shadow moves across the field with the parallax term sigma*rho*G q; the coma term K q does
    // not change sign with the focus side. The linear part of the hole offsets of one frame,
    //   h = A q + d,   A = sigma*rho*G + K,
    // therefore changes by (rho - rho_r) G between two frames on the same side and by (rho + rho_r) G between
    // frames on opposite sides (up to the common sign sigma). Port of holeSlope / readFocusSide / focusOrientation.

    /// <summary>Linear part A (2x2, row-major) of the hole offsets of one frame, its covariance and the median
    /// rho = R/a. Null with fewer than <paramref name="minSamples"/> usable donuts.</summary>
    public static HoleSlope FitHoleSlope(IList<DonutSample> samples, ScopeConfig sc, double floor = 0.4e-3, int minSamples = 12) {
        if (samples.Count < minSamples) return null;
        double a = sc.D / 2;
        List<(double[], double, double)> Build(DonutSample s) {
            var w = 1 / (s.EH * s.EH + floor * floor);
            var outp = new List<(double[], double, double)>(2);
            for (int c = 0; c < 2; c++) {
                var r = new double[6];
                r[2 * c] = s.Q[0]; r[2 * c + 1] = s.Q[1]; r[4 + c] = 1;
                outp.Add((r, s.Hole[c], w));
            }
            return outp;
        }
        var fit = RobustFit(Build, samples, 6);
        if (fit == null || fit.Used < minSamples) return null;
        var rhos = samples.Select(s => s.R / a).OrderBy(v => v).ToList();
        return new HoleSlope(fit.Sol[..4], Enumerable.Range(0, 4).Select(i => fit.Cov[i][..4]).ToArray(), rhos[rhos.Count >> 1], fit.Used);
    }

    static double DotG(double[] A, double[] G) { double t = 0; for (int i = 0; i < 4; i++) t += A[i] * G[i]; return t; }

    /// <summary>Error of &lt;A, G&gt;/|G|^2 from the covariance of A.</summary>
    static double ProjErr(double[][] cov, double[] G) {
        double v = 0;
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) v += G[i] * cov[i][j] * G[j];
        return Math.Sqrt(Math.Max(0, v)) / DotG(G, G);
    }

    /// <summary>
    /// Focus side of a frame from reference frames whose side is known. Per reference
    /// v = (|p| - max(rho, rho_r)) / min(rho, rho_r) with p = &lt;A - A_r, G&gt;/|G|^2 is -1 on the same side and +1 on
    /// the other side. maxRhoRatio: compare only frames with similar donut size (without a coma corrector the coma
    /// term depends on the defocus too). Null without a comparable reference; Side 0: undecided.
    /// </summary>
    public static FocusSideReading ReadFocusSide(HoleSlope cur, IEnumerable<(HoleSlope Slope, int Sigma)> refs, double[] G,
                                                 double maxRhoRatio = double.PositiveInfinity, double minScore = 0.5, double minSignif = 4) {
        double gg = DotG(G, G), eCur = ProjErr(cur.CovA, G);
        double sum = 0, eRef2 = 0, lo = 0; int n = 0;
        foreach (var (r, sigma) in refs) {
            double ratio = cur.Rho / r.Rho;
            if (!(ratio <= maxRhoRatio && ratio >= 1 / maxRhoRatio)) continue;
            double p = 0;
            for (int i = 0; i < 4; i++) p += (cur.A[i] - r.A[i]) * G[i];
            p /= gg;
            double l = Math.Min(cur.Rho, r.Rho), h = Math.Max(cur.Rho, r.Rho);
            sum += -sigma * (Math.Abs(p) - h) / l;
            var e = ProjErr(r.CovA, G);
            eRef2 += e * e; lo += l; n++;
        }
        if (n == 0) return null;
        double score = sum / n, err = Math.Sqrt(eCur * eCur + eRef2 / n / n) / (lo / n);
        int side = Math.Abs(score) >= minScore && Math.Abs(score) >= minSignif * err ? Math.Sign(score) : 0;
        return new FocusSideReading(side, score, err);
    }

    /// <summary>Orientation of the focus sides from a both-side hole fit (free G): &lt;G_fit, G&gt;/|G|^2 is +1, or -1
    /// if every frame carried the wrong side (defocused inwards first, focuser direction reversed).</summary>
    public static double FocusOrientation(double[] gFit, double[] g) => DotG(gFit, g) / DotG(g, g);
}
