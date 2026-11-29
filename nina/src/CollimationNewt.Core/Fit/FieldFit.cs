// Port of core/fieldfit.js: from the measured donuts of many frames to the quantities the solver needs:
//   C  coma-free point (mm on the sensor)        -> primary mirror
//   H  point where the secondary's shadow sits centred in the donut (mm)
//   T  tilt of the best-focus surface against the sensor (rad) -> secondary mirror / camera
//   plus the residual coma of the coma corrector and the field curvature.
//
// The idea in plain words:
// * Every donut is a defocused star: its outer rim is the image of the primary, the hole in it is the shadow of
//   the secondary. Two numbers per donut matter: how far the hole is off the donut's centre, and how big the
//   donut is.
// * The hole offset has three causes. (1) Parallax: the shadow is cast from a different height than the rim, so
//   it shifts across the field, and the shift flips direction between inside and outside focus. (2) Coma, from a
//   tilted primary: it pushes the hole the same way on both sides of focus. (3) A constant offset (where the
//   secondary sits). Fitting all donuts of the field at once separates the three: what flips with the focus side
//   is the shadow, what does not is coma (see docs/method.md, section 3).
// * The donut size grows with the distance from focus. If it changes steadily across the field, the sensor is
//   tilted against the focal surface: that is T.
//
// Names and the symbols of docs/method.md:
//   side          σ   +1 outside focus (extrafocal), −1 inside
//   donut scale   ρ   donut radius / primary radius = how far out of focus (relative)
//   Parallax      G   2×2: shadow shift per mm of field position, per unit of σρ
//   ShadowOffset  g0  constant part of the shadow shift, per unit of σρ; H = −G⁻¹·g0
//   ComaGradient  K   2×2: hole shift from coma per mm of field position (with a corrector: none, K = 0)
//   ComaOffset    c0  constant hole shift from coma; C = −K⁻¹·c0, or C = c0 / k with a corrector
using CollimationNewt.Core.Analysis;
using CollimationNewt.Core.Optics;

namespace CollimationNewt.Core.Fit;

/// <summary>One measured donut in sensor coordinates (mm): field position, offset of the hole from the rim's
/// centre, rim radius and their errors, focus side (+1 outside, −1 inside), frame and clipped fraction of the rim.</summary>
public sealed record DonutSample(Vec2 Position, Vec2 HoleOffset, double Radius, double RadiusErr, double HoleErr, int Side, int Frame, double Clip);

/// <summary>Hole-offset field from frames on both sides of focus (see the file header for the names).</summary>
public sealed class HoleFieldResult {
    public Mat2 Parallax, ComaGradient;
    public Vec2 ShadowOffset, ComaOffset, ComaOffsetErr;
    /// <summary>Shadow-centred point and its error (mm).</summary>
    public Vec2 H, EH;
    /// <summary>Coma-free point −K⁻¹·c0 and its error (mm); null when the coma gradient is (nearly) zero.</summary>
    public Vec2? C, EC;
    /// <summary>Error of the radial coma gradient (only with <c>radialComaOnly</c>).</summary>
    public double? ComaGradientErr;
    public int Used; public double Chi;
}

/// <summary>Hole-offset field from frames on one side of focus, with the parallax taken from the model.
/// With two clearly different donut sizes, shadow and coma separate (<see cref="Separable"/>); with one size only
/// their sum, <see cref="CombinedOffset"/> = σρ̄·g0 + c0, is measurable.</summary>
public sealed class OneSideResult {
    public bool Separable;
    /// <summary>Radial coma gradient k (K = k·I: the corrector at the wrong spacing) and its error.</summary>
    public double RadialComa, RadialComaErr;
    /// <summary>Mean donut scale ρ̄ of the frames and their focus side σ.</summary>
    public double MeanDonutScale; public int Side;
    /// <summary>Separable only.</summary>
    public Vec2? ShadowOffset, ComaOffset, ComaOffsetErr, H, EH;
    /// <summary>Not separable only: d0 = σρ̄·g0 + c0 and its error (mm).</summary>
    public Vec2? CombinedOffset, CombinedOffsetErr;
    public int Used; public double Chi;
}

/// <summary>Linear part of the hole offsets of one frame (see <see cref="FieldFit.FitHoleSlope"/>): the 2×2 slope,
/// its covariance (4×4, entries in reading order) and the median donut scale ρ.</summary>
public sealed record HoleSlope(Mat2 Slope, double[][] SlopeCov, double DonutScale, int N);

/// <summary>Side: +1 / -1 (the frame's focus side), 0 undecided. Score ~ +-1, Err its uncertainty.</summary>
public sealed record FocusSideReading(int Side, double Score, double Err);

/// <summary>Donut-size field: tilt T of the best-focus surface (rad) and its error, field curvature, and the measured
/// focus of every frame.</summary>
public sealed class SizeFieldResult {
    public Vec2 T, ET; public double Curv;
    public List<(int Frame, double Focus)> Focus = new();
    public int Used; public double Chi;
}

public static class FieldFit {
    /// <summary>Pixel position → sensor position in mm (origin at the centre, v upwards).</summary>
    public static Vec2 PixToSensor(double x, double y, int W, int H, double pixMM) => new((x - W / 2.0) * pixMM, (H / 2.0 - y) * pixMM);

    /// <summary>Convert analysed donuts of one frame. focusMM: + = extrafocal.</summary>
    public static List<DonutSample> DonutSamples(FrameAnalysis an, int frameId, double focusMM, double pixMM) {
        int side = Math.Sign(focusMM);
        return an.Items.Where(d => d.Inner != null).Select(d => new DonutSample(
            PixToSensor(d.Outer.Cx, d.Outer.Cy, an.W, an.H, pixMM),
            new Vec2((d.Inner.Cx - d.Outer.Cx) * pixMM, -(d.Inner.Cy - d.Outer.Cy) * pixMM),
            d.Outer.R * pixMM, d.Outer.ER * pixMM,
            Math.Sqrt(d.Inner.Ex * d.Inner.Ex + d.Inner.Ey * d.Inner.Ey + d.Outer.Ex * d.Outer.Ex + d.Outer.Ey * d.Outer.Ey) * pixMM,
            side, frameId, d.Outer.ClipFrac)).ToList();
    }

    /// <summary>One equation of a linear fit: Σ Coefficients[i]·parameter[i] ≈ Value, counted with Weight (1/error²).</summary>
    readonly record struct Equation(double[] Coefficients, double Value, double Weight);

    sealed record Fit(double[] Sol, double[][] Cov, int Used, double Chi);

    /// <summary>A sample is dropped when its residual exceeds this many robust standard deviations.</summary>
    const double OutlierClip = 3.5;
    /// <summary>Median of |residual| → standard deviation (1.4826 for normal noise, rounded as in the JS reference).</summary>
    const double MedianToSigma = 1.48;

    /// <summary>Weighted least squares that drops outliers: fit, drop every sample whose residual is more than
    /// <paramref name="clip"/> robust standard deviations, fit again (at most <paramref name="iters"/> times).
    /// <paramref name="equationsOf"/> turns one sample into its equations (one per measured axis).</summary>
    static Fit RobustFit(Func<DonutSample, Equation[]> equationsOf, IList<DonutSample> samples, int nPar, double clip = OutlierClip, int iters = 4) {
        int ns = samples.Count;
        var eqs = new Equation[ns][]; // the equations do not change between iterations
        for (int k = 0; k < ns; k++) eqs[k] = equationsOf(samples[k]);
        // weighted squared residuals of sample k, added to acc equation by equation
        void Chi2(int k, double[] sol, ref double acc, ref int n) {
            foreach (var e in eqs[k]) {
                double pred = 0; for (int i = 0; i < nPar; i++) pred += e.Coefficients[i] * sol[i];
                acc += e.Weight * (e.Value - pred) * (e.Value - pred); n++;
            }
        }
        var use = new bool[ns]; Array.Fill(use, true);
        var res = new double[ns];
        double[] sol = null; double chi = 1;
        List<double[]> rows = null; List<double> wts = null;
        for (int it = 0; it < iters; it++) {
            rows = new(); var rhs = new List<double>(); wts = new();
            for (int k = 0; k < ns; k++) if (use[k]) foreach (var e in eqs[k]) { rows.Add(e.Coefficients); rhs.Add(e.Value); wts.Add(e.Weight); }
            if (rows.Count < nPar + 2) return null;
            sol = LinAlg.Lstsq(rows, rhs, wts);
            int cnt = 0;
            for (int k = 0; k < ns; k++) { double r2 = 0; Chi2(k, sol, ref r2, ref cnt); res[k] = Math.Sqrt(r2); }
            var usedRes = res.Where((_, k) => use[k]).OrderBy(v => v).ToList();
            var med = usedRes.Count > 0 ? usedRes[usedRes.Count >> 1] : 1;
            if (!(med > 0)) med = 1; // 0 or NaN, like `|| 1` in the JS reference
            bool changed = false;
            for (int k = 0; k < ns; k++) { var keep = res[k] < clip * MedianToSigma * med; if (keep != use[k]) changed = true; use[k] = keep; }
            double ss = 0; int n = 0;
            for (int k = 0; k < ns; k++) if (use[k]) Chi2(k, sol, ref ss, ref n);
            chi = ss / Math.Max(1, n - nPar); // reduced chi²: > 1 when the scatter exceeds the stated errors
            if (!changed) break;
        }
        // parameter covariance, scaled by the actual scatter
        var cov = LinAlg.LstsqCov(rows, wts).Select(r => r.Select(v => v * chi).ToArray()).ToArray();
        return new Fit(sol, cov, use.Count(u => u), chi);
    }

    /// <summary>Errors of m·x per component, when x (2 values at <paramref name="at"/> of the parameter vector) has the
    /// covariance block cov[at..at+2][at..at+2].</summary>
    static Vec2 Propagate(Mat2 m, double[][] cov, int at) {
        double Row(int i) {
            double v = 0;
            for (int j = 0; j < 2; j++) for (int k = 0; k < 2; k++) v += m[2 * i + j] * cov[at + j][at + k] * m[2 * i + k];
            return Math.Sqrt(Math.Max(v, 0));
        }
        return new Vec2(Row(0), Row(1));
    }

    static Vec2 Errors(double[][] cov, int at) => new(Math.Sqrt(Math.Max(0, cov[at][at])), Math.Sqrt(Math.Max(0, cov[at + 1][at + 1])));

    /// <summary>Positions of the parameter groups in the parameter vector of a fit.</summary>
    sealed class ParameterLayout {
        public int Count { get; private set; }
        /// <summary>Reserves <paramref name="size"/> parameters and returns the index of the first.</summary>
        public int Add(int size) { var at = Count; Count += size; return at; }
    }

    /// <summary>Hole offsets of frames on both sides of focus:
    /// hole offset = σρ·(G·q + g0) + K·q + c0 (q: field position). Free or fixed parallax G and coma gradient K;
    /// <paramref name="radialComaOnly"/>: K = k·I (with a coma corrector: only its residual coma, from a wrong spacing).</summary>
    public static HoleFieldResult FitHoleField(IList<DonutSample> samples, ScopeConfig sc, Mat2? fixedParallax = null, Mat2? fixedComaGradient = null,
                                               bool radialComaOnly = false, double floor = 0.4e-3) {
        double mirrorRadius = sc.D / 2;
        bool freeParallax = fixedParallax == null, freeComa = fixedComaGradient == null;
        var layout = new ParameterLayout();
        int parallaxAt = freeParallax ? layout.Add(4) : -1;
        int shadowAt = layout.Add(2);
        int comaGradAt = freeComa ? layout.Add(radialComaOnly ? 1 : 4) : -1;
        int comaAt = layout.Add(2);
        int n = layout.Count;
        Equation[] EquationsOf(DonutSample s) {
            var scale = s.Side * s.Radius / mirrorRadius; // σρ: signed distance from focus
            var w = 1 / (s.HoleErr * s.HoleErr + floor * floor);
            var q = s.Position;
            var eqs = new Equation[2];
            for (int axis = 0; axis < 2; axis++) {
                var row = new double[n]; var y = s.HoleOffset[axis];
                if (freeParallax) { row[parallaxAt + 2 * axis] = scale * q.X; row[parallaxAt + 2 * axis + 1] = scale * q.Y; }
                else { var g = fixedParallax.Value; y -= scale * (g[2 * axis] * q.X + g[2 * axis + 1] * q.Y); }
                row[shadowAt + axis] = scale;
                if (freeComa && radialComaOnly) row[comaGradAt] = q[axis];
                else if (freeComa) { row[comaGradAt + 2 * axis] = q.X; row[comaGradAt + 2 * axis + 1] = q.Y; }
                else { var k = fixedComaGradient.Value; y -= k[2 * axis] * q.X + k[2 * axis + 1] * q.Y; }
                row[comaAt + axis] = 1;
                eqs[axis] = new Equation(row, y, w);
            }
            return eqs;
        }
        var fit = RobustFit(EquationsOf, samples, n);
        if (fit == null) return null;
        var p = fit.Sol;
        var parallax = freeParallax ? new Mat2(p[parallaxAt], p[parallaxAt + 1], p[parallaxAt + 2], p[parallaxAt + 3]) : fixedParallax.Value;
        var comaGrad = freeComa
            ? (radialComaOnly ? Mat2.Scale(p[comaGradAt]) : new Mat2(p[comaGradAt], p[comaGradAt + 1], p[comaGradAt + 2], p[comaGradAt + 3]))
            : fixedComaGradient.Value;
        var shadowOffset = new Vec2(p[shadowAt], p[shadowAt + 1]);
        var comaOffset = new Vec2(p[comaAt], p[comaAt + 1]);
        var parallaxInv = parallax.Inverse();
        var res = new HoleFieldResult {
            Parallax = parallax, ComaGradient = comaGrad, ShadowOffset = shadowOffset, ComaOffset = comaOffset, Used = fit.Used, Chi = fit.Chi,
            H = -(parallaxInv * shadowOffset), EH = Propagate(parallaxInv, fit.Cov, shadowAt),
            ComaOffsetErr = Errors(fit.Cov, comaAt),
        };
        if (freeComa && radialComaOnly) res.ComaGradientErr = Math.Sqrt(Math.Max(0, fit.Cov[comaGradAt][comaGradAt]));
        if (Math.Abs(comaGrad.Det) > 1e-12) {
            var comaInv = comaGrad.Inverse();
            res.C = -(comaInv * comaOffset);
            res.EC = Propagate(comaInv, fit.Cov, comaAt);
        }
        return res;
    }

    /// <summary>Donut sizes: σ·R·2N = focus of the frame + s·q + κ·|q|² (q: field position). The tilt of the
    /// best-focus surface is T = −s, κ the field curvature; every frame gets its own focus.</summary>
    public static SizeFieldResult FitSizeField(IList<DonutSample> samples, ScopeConfig sc, double floor = 0.3e-3, bool curvature = true) {
        var n2 = 2 * sc.F / sc.D; // 2N: donut radius → distance from focus
        var frames = samples.Select(s => s.Frame).Distinct().ToList();
        int nf = frames.Count, n = nf + (curvature ? 3 : 2);
        Equation[] EquationsOf(DonutSample s) {
            var row = new double[n];
            row[frames.IndexOf(s.Frame)] = 1;
            row[nf] = s.Position.X; row[nf + 1] = s.Position.Y;
            if (curvature) row[nf + 2] = s.Position.X * s.Position.X + s.Position.Y * s.Position.Y;
            var e = s.RadiusErr * n2;
            return new[] { new Equation(row, s.Side * s.Radius * n2, 1 / (e * e + floor * n2 * floor * n2)) };
        }
        var fit = RobustFit(EquationsOf, samples, n);
        if (fit == null) return null;
        var p = fit.Sol;
        var res = new SizeFieldResult {
            T = new Vec2(-p[nf], -p[nf + 1]), ET = Errors(fit.Cov, nf),
            Curv = curvature ? p[nf + 2] : 0, Used = fit.Used, Chi = fit.Chi,
        };
        for (int i = 0; i < nf; i++) res.Focus.Add((frames[i], p[i]));
        return res;
    }

    /// <summary>Shadow parallax G from the optical model: G = −E_z·O·M⁻¹ (E_z height of the secondary's centre, O
    /// how the donut's footprint maps pupil to sensor, M the plate scale).</summary>
    public static Mat2 TheoryG(ScopeConfig sc) {
        var s = new Newtonian(sc, new MisalignState { Focus = 1 });
        // where rays from three pupil points of an on-axis star land 1 mm outside focus
        Vec2 Land(double x, double y) { s.TracePupil(x, y, Vec3.UnitZ, RayChecks.None, out var hit); return hit.Position; }
        Vec2 p0 = Land(0, 0), px = Land(10, 0), py = Land(0, 10);
        var footprint = new Mat2((px.X - p0.X) / 10, (py.X - p0.X) / 10, (px.Y - p0.Y) / 10, (py.Y - p0.Y) / 10);
        var rho = Math.Sqrt(Math.Abs(footprint.Det));
        var o = footprint / rho; // only the orientation (and mirroring) of the footprint
        var (_, plateInv) = s.PlateScale();
        var ez = s.SecondaryCentre.Z;
        return -ez * (o * plateInv);
    }

    /// <summary>All frames on one side of focus, parallax G fixed to the model. Two clearly different donut sizes
    /// separate g0 and c0; with one size only d0 = σρ̄·g0 + c0 is measurable.</summary>
    public static OneSideResult FitHoleFieldOneSide(IList<DonutSample> samples, ScopeConfig sc, Mat2 parallax, double floor = 0.4e-3, double minRhoRatio = 1.35) {
        if (samples.Count == 0) return null; // the percentile lookups below need data (JS: robustFit returns null)
        double mirrorRadius = sc.D / 2;
        var scales = samples.Select(s => s.Radius / mirrorRadius).OrderBy(v => v).ToList();
        double r10 = scales[(int)(scales.Count * 0.1)], r90 = scales[(int)(scales.Count * 0.9)];
        bool separable = r90 / r10 >= minRhoRatio;
        int n = separable ? 5 : 3;
        Equation[] EquationsOf(DonutSample s) {
            var scale = s.Side * s.Radius / mirrorRadius;
            var w = 1 / (s.HoleErr * s.HoleErr + floor * floor);
            var q = s.Position;
            var eqs = new Equation[2];
            for (int axis = 0; axis < 2; axis++) {
                var row = new double[n];
                var y = s.HoleOffset[axis] - scale * (parallax[2 * axis] * q.X + parallax[2 * axis + 1] * q.Y);
                row[0] = q[axis]; // radial coma
                if (separable) { row[1 + axis] = scale; row[3 + axis] = 1; } else row[1 + axis] = 1;
                eqs[axis] = new Equation(row, y, w);
            }
            return eqs;
        }
        var fit = RobustFit(EquationsOf, samples, n);
        if (fit == null) return null;
        var p = fit.Sol; var cv = fit.Cov;
        var res = new OneSideResult {
            Separable = separable, RadialComa = p[0], RadialComaErr = Math.Sqrt(Math.Max(0, cv[0][0])), Used = fit.Used, Chi = fit.Chi,
            Side = Math.Sign(samples[0].Side), MeanDonutScale = samples.Average(s => s.Radius / mirrorRadius),
        };
        if (separable) {
            var shadowOffset = new Vec2(p[1], p[2]);
            res.ShadowOffset = shadowOffset; res.ComaOffset = new Vec2(p[3], p[4]);
            res.ComaOffsetErr = Errors(cv, 3);
            var parallaxInv = parallax.Inverse();
            res.H = -(parallaxInv * shadowOffset);
            res.EH = Propagate(parallaxInv, cv, 1);
        } else {
            res.CombinedOffset = new Vec2(p[1], p[2]);
            res.CombinedOffsetErr = Errors(cv, 1);
        }
        return res;
    }

    // ---- Which side of focus? (manual focusing without a focuser, focuser direction check) ----
    // The obstruction shadow moves across the field with the parallax term σρ·G·q; the coma term K·q does
    // not change sign with the focus side. The linear part of the hole offsets of one frame,
    //   h = A·q + d,   A = σρ·G + K,
    // therefore changes by (ρ − ρ_r)·G between two frames on the same side and by (ρ + ρ_r)·G between
    // frames on opposite sides (up to the common sign σ). Port of holeSlope / readFocusSide / focusOrientation.

    /// <summary>Linear part A (the slope) of the hole offsets of one frame, its covariance and the median donut scale
    /// ρ = R/a. Null with fewer than <paramref name="minSamples"/> usable donuts.</summary>
    public static HoleSlope FitHoleSlope(IList<DonutSample> samples, ScopeConfig sc, double floor = 0.4e-3, int minSamples = 12) {
        if (samples.Count < minSamples) return null;
        double mirrorRadius = sc.D / 2;
        Equation[] EquationsOf(DonutSample s) {
            var w = 1 / (s.HoleErr * s.HoleErr + floor * floor);
            var eqs = new Equation[2];
            for (int axis = 0; axis < 2; axis++) {
                var row = new double[6];
                row[2 * axis] = s.Position.X; row[2 * axis + 1] = s.Position.Y; row[4 + axis] = 1;
                eqs[axis] = new Equation(row, s.HoleOffset[axis], w);
            }
            return eqs;
        }
        var fit = RobustFit(EquationsOf, samples, 6);
        if (fit == null || fit.Used < minSamples) return null;
        var scales = samples.Select(s => s.Radius / mirrorRadius).OrderBy(v => v).ToList();
        var slope = new Mat2(fit.Sol[0], fit.Sol[1], fit.Sol[2], fit.Sol[3]);
        return new HoleSlope(slope, Enumerable.Range(0, 4).Select(i => fit.Cov[i][..4]).ToArray(), scales[scales.Count >> 1], fit.Used);
    }

    /// <summary>Error of ⟨A, G⟩/|G|² from the covariance of A.</summary>
    static double ProjErr(double[][] cov, Mat2 g) {
        double v = 0;
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) v += g[i] * cov[i][j] * g[j];
        return Math.Sqrt(Math.Max(0, v)) / Mat2.Dot(g, g);
    }

    /// <summary>
    /// Focus side of a frame from reference frames whose side is known. Per reference
    /// v = (|p| − max(ρ, ρ_r)) / min(ρ, ρ_r) with p = ⟨A − A_r, G⟩/|G|² is −1 on the same side and +1 on
    /// the other side. maxRhoRatio: compare only frames with similar donut size (without a coma corrector the coma
    /// term depends on the defocus too). Null without a comparable reference; Side 0: undecided.
    /// </summary>
    public static FocusSideReading ReadFocusSide(HoleSlope cur, IEnumerable<(HoleSlope Slope, int Side)> refs, Mat2 parallax,
                                                 double maxRhoRatio = double.PositiveInfinity, double minScore = 0.5, double minSignif = 4) {
        double gg = Mat2.Dot(parallax, parallax), eCur = ProjErr(cur.SlopeCov, parallax);
        double sum = 0, eRef2 = 0, lo = 0; int n = 0;
        foreach (var (r, side) in refs) {
            double ratio = cur.DonutScale / r.DonutScale;
            if (!(ratio <= maxRhoRatio && ratio >= 1 / maxRhoRatio)) continue;
            double p = Mat2.Dot(cur.Slope - r.Slope, parallax) / gg;
            double l = Math.Min(cur.DonutScale, r.DonutScale), h = Math.Max(cur.DonutScale, r.DonutScale);
            sum += -side * (Math.Abs(p) - h) / l;
            var e = ProjErr(r.SlopeCov, parallax);
            eRef2 += e * e; lo += l; n++;
        }
        if (n == 0) return null;
        double score = sum / n, err = Math.Sqrt(eCur * eCur + eRef2 / n / n) / (lo / n);
        int sideRead = Math.Abs(score) >= minScore && Math.Abs(score) >= minSignif * err ? Math.Sign(score) : 0;
        return new FocusSideReading(sideRead, score, err);
    }

    /// <summary>Orientation of the focus sides from a both-side hole fit (free G): ⟨G_fit, G⟩/|G|² is +1, or −1
    /// if every frame carried the wrong side (defocused inwards first, focuser direction reversed).</summary>
    public static double FocusOrientation(Mat2 gFit, Mat2 g) => Mat2.Dot(gFit, g) / Mat2.Dot(g, g);
}
