// Port of core/solver.js: observables -> mirror tilts -> screw turns.
//
// In plain words: the ray tracer tells how much the measured quantities (C, H, T) change when one mirror is
// tilted by a tiny amount about one axis. That gives a small linear model ("Jacobian"): measured − aligned =
// Σ change-per-tilt × tilt. Solving it for the tilts (weighted least squares: precise measurements count more)
// says how far each mirror is off. Undoing those tilts at three screws gives the turns in degrees.
//
// Controls (rad): pTiltX/Y primary, sTiltX/Y secondary, camTiltY/Z camera on the focuser.
using CollimationNewt.Core.Fit;
using CollimationNewt.Core.Optics;

namespace CollimationNewt.Core.Solver;

/// <summary>How the observables change per unit (rad) of one control: d(C)/d(control), d(H)/d(control), d(T)/d(control).</summary>
public sealed class JacobianColumn { public Vec2 C, H, T; }

/// <summary>The linear model of the telescope: the observables of the aligned state (RefC, RefH, RefT) and, per
/// control (a mirror or camera tilt), how they change. Measured minus aligned = Σ column · tilt.</summary>
public sealed class ModelJacobian {
    public Dictionary<string, JacobianColumn> Cols = new();
    public Vec2 RefC, RefH, RefT;
    public string[] Controls;
}

/// <summary>Measured observables and their errors; null = not measured.</summary>
public sealed class Measurement {
    public Vec2? C, H, T, EC, EH, ET;
}

public sealed class Estimate {
    public Dictionary<string, double> Est = new(), Err = new();
    public string[] Controls;
    /// <summary>Covariance of the controls (rad^2), same order as <see cref="Controls"/>.</summary>
    public double[][] Cov;
    /// <summary>Implied coma-free point and its error (one-side estimate only).</summary>
    public Vec2? C, EC;
    public double SysC;
}

public sealed record ScrewAdvice(string Label, double AngleDeg, double MM, double Turns, double Deg) {
    public double ErrDeg { get; set; }
    /// <summary>Turns below this (deg) are not worth doing even with a tiny error bar.</summary>
    public const double MinUsefulTurnDeg = 0.5;
    /// <summary>A turn within its own error (or below <see cref="MinUsefulTurnDeg"/>): "leave it".</summary>
    public bool IsQuiet => Math.Abs(Deg) <= Math.Max(ErrDeg, MinUsefulTurnDeg);
}

/// <summary>Shadow reference calibrated from a measurement on both focus sides, for later one-side
/// measurements on the side (and distance) with Sr = σ·ρ̄ (see <see cref="CollimationSolver.CalibrateOneSide"/>).</summary>
public sealed class ShadowCalibration {
    public Vec2 HRef, DH;
    public double Sr, Err;
}

public sealed class Correction { public List<ScrewAdvice> Primary = new(), Secondary = new(); }

public static class CollimationSolver {
    public static readonly string[] Primary = { "pTiltX", "pTiltY" };
    public static readonly string[] Secondary = { "sTiltX", "sTiltY" };
    public static readonly string[] Camera = { "camTiltY", "camTiltZ" };

    /// <summary>With a coma corrector the hole of every donut is shifted by c0 = k·C (C: coma-free point), with
    /// k = 1.02 · 3(1−ε²)/(16 N²) (ε: secondary size / aperture, N: focal ratio; 1.02 from the simulator calibration).
    /// Returned as the matrix −k·I.</summary>
    public static Mat2 DonutComaK(ScopeConfig sc) {
        double n = sc.F / sc.D, eps = sc.SecMinor / sc.D;
        var k = 1.02 * 3 * (1 - eps * eps) / (16 * n * n);
        return Mat2.Scale(-k);
    }

    /// <summary>The linear model around <paramref name="state"/>: every control is moved by ±h and the exact ray trace
    /// says how C, H and T change (central differences).</summary>
    public static ModelJacobian Jacobian(ScopeConfig sc, MisalignState state = null, string[] controls = null, double h = 2e-4) {
        state ??= MisalignState.Zero;
        controls ??= Primary.Concat(Secondary).Concat(Camera).ToArray();
        var j = new ModelJacobian { Controls = controls };
        foreach (var c in controls) {
            var plus = new Newtonian(sc, state.With(c, state.Get(c) + h)).ComputeTruth();
            var minus = new Newtonian(sc, state.With(c, state.Get(c) - h)).ComputeTruth();
            Vec2 Slope(Vec2 a, Vec2 b) => (a - b) / (2 * h);
            j.Cols[c] = new JacobianColumn { C = Slope(plus.C, minus.C), H = Slope(plus.H, minus.H), T = Slope(plus.T, minus.T) };
        }
        var r = new Newtonian(sc, state).ComputeTruth();
        j.RefC = r.C; j.RefH = r.H; j.RefT = r.T;
        return j;
    }

    /// <summary>The equations of the solver: one per measured component, Σ rows[k][i]·tilt[i] ≈ rhs[k], weight w[k]
    /// (1 / error²).</summary>
    sealed class Equations {
        public readonly List<double[]> Rows = new();
        public readonly List<double> Rhs = new(), W = new();
        public void Add(double[] row, double rhs, double weight) { Rows.Add(row); Rhs.Add(rhs); W.Add(weight); }
    }

    /// <summary>Weighted least squares for the tilts of <paramref name="controls"/>, with their covariance.</summary>
    static Estimate SolveWeighted(string[] controls, Equations eq) {
        int m = controls.Length;
        var a = new double[m][]; for (int i = 0; i < m; i++) a[i] = new double[m];
        var b = new double[m];
        for (int k = 0; k < eq.Rows.Count; k++) {
            double w = eq.W[k], y = eq.Rhs[k]; var row = eq.Rows[k];
            for (int i = 0; i < m; i++) { b[i] += w * row[i] * y; for (int jj = 0; jj < m; jj++) a[i][jj] += w * row[i] * row[jj]; }
        }
        var x = LinAlg.Solve(a, b);
        var cov = LinAlg.Inverse(a);
        var e = new Estimate { Controls = controls, Cov = cov };
        for (int i = 0; i < m; i++) { e.Est[controls[i]] = x[i]; e.Err[controls[i]] = Math.Sqrt(Math.Max(0, cov[i][i])); }
        return e;
    }

    /// <summary>mode: "imaging" (C, T; camera tilt absorbed by the secondary), "mech" (C, H), "full" (C, H, T + camera tilt).</summary>
    public static Estimate Estimate(ModelJacobian j, Measurement meas, string mode = "imaging") {
        var controls = mode == "full" ? Primary.Concat(Secondary).Concat(Camera).ToArray() : Primary.Concat(Secondary).ToArray();
        var obs = mode == "imaging" ? new[] { "C", "T" } : mode == "mech" ? new[] { "C", "H" } : new[] { "C", "H", "T" };
        var eq = new Equations();
        foreach (var o in obs) {
            var (value, err, aligned, column, defaultErr) = o switch {
                "C" => (meas.C, meas.EC, j.RefC, (Func<JacobianColumn, Vec2>)(c => c.C), 0.05),
                "H" => (meas.H, meas.EH, j.RefH, c => c.H, 0.05),
                _ => (meas.T, meas.ET, j.RefT, c => c.T, 1e-4),
            };
            if (value is not Vec2 v) continue;
            for (int k = 0; k < 2; k++) {
                var e = err?[k] ?? defaultErr;
                eq.Add(controls.Select(c => column(j.Cols[c])[k]).ToArray(), v[k] - aligned[k], 1 / (e * e));
            }
        }
        return SolveWeighted(controls, eq);
    }

    /// <summary>One focus side, one distance: the field tilt T from the donut-size gradient carries a systematic
    /// error that depends on the misalignment (size changes that do not flip sign with the focus side cancel
    /// only between intra and extra). Simulation f/3.75, 2", 6 frames: 0.5-0.6 mrad rms against a fit error of
    /// 0.25 mrad. Added in quadrature to each component of eT (rad).</summary>
    public const double OneSideTSys = 0.35e-3;

    /// <summary>The one-side observable d0 = −σρ̄·G·H + k·C for shadow point <paramref name="h"/> and coma-free point
    /// <paramref name="c"/> (G: parallax, k: donut coma constant).</summary>
    static Vec2 CombinedOffset(Mat2 parallax, double signedScale, double k, Vec2 h, Vec2 c) => -signedScale * (parallax * h) + k * c;

    /// <summary>One focus side, one distance: observable d0 = σρ̄·g0 + c0 = −σρ̄·G·H + k·C (needs the model's shadow reference).
    /// <paramref name="hRef"/>: calibrated shadow reference of the aligned state (from <see cref="CalibrateOneSide"/>) instead of the
    /// bare model's J.RefH; <paramref name="hSys"/> is then that calibration's error (mm on the sensor).</summary>
    public static Estimate EstimateOneSide(ModelJacobian j, OneSideResult fit, Mat2 parallax, Mat2 kC, Vec2 T, Vec2 eT, double hSys = 0.7, Vec2? hRef = null) {
        var controls = Primary.Concat(Secondary).ToArray();
        var k = -kC.XX;
        var sr = fit.Side * fit.MeanDonutScale;
        var d0 = fit.CombinedOffset.Value; var ed0 = fit.CombinedOffsetErr.Value;
        var aligned = CombinedOffset(parallax, sr, k, hRef ?? j.RefH, j.RefC);
        // the model's shadow position is uncertain by hSys on the sensor: that much error in d0
        var sysD = Math.Abs(sr) * Math.Sqrt(parallax.XX * parallax.XX + parallax.XY * parallax.XY) * hSys;
        var eq = new Equations();
        for (int i = 0; i < 2; i++)
            eq.Add(controls.Select(c => CombinedOffset(parallax, sr, k, j.Cols[c].H, j.Cols[c].C)[i]).ToArray(), d0[i] - aligned[i], 1 / (ed0[i] * ed0[i] + sysD * sysD));
        for (int i = 0; i < 2; i++) {
            var e = Math.Max(eT[i], 2e-5);
            eq.Add(controls.Select(c => j.Cols[c].T[i]).ToArray(), T[i] - j.RefT[i], 1 / (e * e));
        }
        var est = SolveWeighted(controls, eq);
        // implied coma-free point and its error with the full control covariance (the controls are correlated)
        double ImpliedC(int i) { double v = j.RefC[i], s = 0; foreach (var c in controls) s += j.Cols[c].C[i] * est.Est[c]; return v + s; }
        double ImpliedCErr(int i) {
            double v = 0;
            for (int a = 0; a < controls.Length; a++)
                for (int b = 0; b < controls.Length; b++) v += j.Cols[controls[a]].C[i] * est.Cov[a][b] * j.Cols[controls[b]].C[i];
            return Math.Sqrt(Math.Max(0, v));
        }
        est.C = new Vec2(ImpliedC(0), ImpliedC(1));
        est.EC = new Vec2(ImpliedCErr(0), ImpliedCErr(1));
        est.SysC = sysD / k;
        return est;
    }

    /// <summary>Calibration of the shadow reference for later one-side measurements, from a window that has both
    /// focus sides. <paramref name="fitOne"/>: <see cref="FieldFit.FitHoleFieldOneSide"/> on the frames of the side
    /// (and distance) that will be used later; <paramref name="est"/>: <see cref="Estimate(ModelJacobian, Measurement, string)"/>
    /// from the both-side measurement (C and T, "imaging"). The one-side observable d0 is predicted from est with the
    /// model (as in <see cref="EstimateOneSide"/>); the difference to the measured d0 is the model error (secondary
    /// offset, holder silhouette, camera tilt absorbed in "imaging" mode, definition of the shadow centre). It stays
    /// constant to first order while the screws are turned. Valid for this focus side and distance (Sr = σ·ρ̄).</summary>
    public static ShadowCalibration CalibrateOneSide(ModelJacobian j, Estimate est, OneSideResult fitOne, Mat2 parallax, Mat2 kC) {
        var k = -kC.XX;
        var sr = fitOne.Side * fitOne.MeanDonutScale;
        var t = Vec2.Zero;
        foreach (var c in est.Controls) t += CombinedOffset(parallax, sr, k, j.Cols[c].H, j.Cols[c].C) * est.Est[c];
        var predicted = CombinedOffset(parallax, sr, k, j.RefH, j.RefC) + t;
        var dd = fitOne.CombinedOffset.Value - predicted;
        // the shadow-reference shift dh that explains it: −σρ̄·G·dh = dd
        var dh = -(parallax.Inverse() * dd) / sr;
        // error in shadow-reference units from the d0 noise of the calibration frames
        var ed = fitOne.CombinedOffsetErr.Value.Length / Math.Abs(sr) / Math.Sqrt(parallax.XX * parallax.XX + parallax.XY * parallax.XY);
        return new ShadowCalibration { HRef = j.RefH + dh, DH = dh, Sr = sr, Err = Math.Max(0.02, 1.5 * ed) };
    }

    /// <summary>Plate tilt -> axial displacement at each screw (rotation Ry(ay)Rx(ax): dz = ax*y - ay*x). Piston-free unless a screw is fixed.</summary>
    public static double[] ScrewDisplacements(Screws s, double ax, double ay, int? fixedScrew = null) {
        var d = s.Angles.Select(deg => { var a = deg * Math.PI / 180; return ax * s.Radius * Math.Sin(a) - ay * s.Radius * Math.Cos(a); }).ToArray();
        var p = fixedScrew is int f ? d[f] : d.Average();
        return d.Select(v => v - p).ToArray();
    }

    /// <summary>Correction (undo the estimated tilts) as screw turns. Positive = that point moves towards the sky.</summary>
    public static Correction Correction(ScopeConfig sc, IReadOnlyDictionary<string, double> est, int? fixPrimary = null, int? fixSecondary = null) {
        double G(string k) => est.TryGetValue(k, out var v) ? v : 0;
        var dp = ScrewDisplacements(sc.PrimaryScrews, -G("pTiltX"), -G("pTiltY"), fixPrimary);
        var ds = ScrewDisplacements(sc.SecondaryScrews, -G("sTiltX"), -G("sTiltY"), fixSecondary);
        List<ScrewAdvice> Mk(Screws s, double[] d) => d.Select((mm, i) => new ScrewAdvice(s.Labels[i], s.Angles[i], mm, mm / s.Pitch, 360 * mm / s.Pitch)).ToList();
        return new Correction { Primary = Mk(sc.PrimaryScrews, dp), Secondary = Mk(sc.SecondaryScrews, ds) };
    }

    /// <summary>Plane tilt caused by turning one screw by deg (inverse of ScrewDisplacements).</summary>
    public static (double Ax, double Ay) TiltFromScrew(Screws s, int idx, double deg) {
        var dz = s.Angles.Select((_, i) => i == idx ? deg / 360 * s.Pitch : 0).ToArray();
        var rows = s.Angles.Select(a => { var r = a * Math.PI / 180; return new[] { s.Radius * Math.Sin(r), -s.Radius * Math.Cos(r), 1 }; }).ToArray();
        var x = LinAlg.Solve(rows, dz);
        return (x[0], x[1]);
    }

    /// <summary>Imaging tolerances: blur of at most a third of the design seeing FWHM.
    /// Coma (with corrector): tangential length 3C/(16N^2). Tilt: corner defocus T r / N.</summary>
    public static (double C, double T) Tolerance(ScopeConfig sc, double designSeeing = 2, double cornerMM = 0) {
        var n = sc.F / sc.D;
        var blur = designSeeing / 206265 * sc.F / 3;
        var rc = cornerMM > 0 ? cornerMM : Math.Sqrt(sc.Nx * (double)sc.Nx + sc.Ny * (double)sc.Ny) / 2 * sc.Pixel * 1e-3;
        return (blur * 16 * n * n / 3, blur * n / rc);
    }
}
