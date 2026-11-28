// Port of core/solver.js: observables -> mirror tilts -> screw turns.
using CollimationNewt.Core.Fit;
using CollimationNewt.Core.Optics;

namespace CollimationNewt.Core.Solver;

public sealed class JacobianColumn { public double[] C, H, T; }

public sealed class ModelJacobian {
    public Dictionary<string, JacobianColumn> Cols = new();
    public double[] RefC, RefH, RefT;
    public string[] Controls;
}

public sealed class Measurement {
    public double[] C, H, T, EC, EH, ET;
}

public sealed class Estimate {
    public Dictionary<string, double> Est = new(), Err = new();
    public string[] Controls;
    /// <summary>Covariance of the controls (rad^2), same order as <see cref="Controls"/>.</summary>
    public double[][] Cov;
    public double[] C, EC; // implied coma-free point (one-side estimate)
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
/// measurements on the side (and distance) with Sr = sigma * rhoBar (see <see cref="CollimationSolver.CalibrateOneSide"/>).</summary>
public sealed class ShadowCalibration {
    public double[] HRef, DH;
    public double Sr, Err;
}

public sealed class Correction { public List<ScrewAdvice> Primary = new(), Secondary = new(); }

public static class CollimationSolver {
    public static readonly string[] Primary = { "pTiltX", "pTiltY" };
    public static readonly string[] Secondary = { "sTiltX", "sTiltY" };
    public static readonly string[] Camera = { "camTiltY", "camTiltZ" };

    /// <summary>Donut coma constant with a coma corrector: c0 = k C, k = 1.02 * 3(1-eps^2)/(16 N^2). Returns [-k,0,0,-k].</summary>
    public static double[] DonutComaK(ScopeConfig sc) {
        double n = sc.F / sc.D, eps = sc.SecMinor / sc.D;
        var k = 1.02 * 3 * (1 - eps * eps) / (16 * n * n);
        return new[] { -k, 0, 0, -k };
    }

    public static ModelJacobian Jacobian(ScopeConfig sc, MisalignState state = null, string[] controls = null, double h = 2e-4) {
        state ??= MisalignState.Zero;
        controls ??= Primary.Concat(Secondary).Concat(Camera).ToArray();
        var j = new ModelJacobian { Controls = controls };
        foreach (var c in controls) {
            var p = new Newtonian(sc, state.With(c, state.Get(c) + h)).ComputeTruth();
            var m = new Newtonian(sc, state.With(c, state.Get(c) - h)).ComputeTruth();
            double[] D(double[] a, double[] b) => new[] { (a[0] - b[0]) / (2 * h), (a[1] - b[1]) / (2 * h) };
            j.Cols[c] = new JacobianColumn { C = D(p.C, m.C), H = D(p.H, m.H), T = D(p.T, m.T) };
        }
        var r = new Newtonian(sc, state).ComputeTruth();
        j.RefC = r.C; j.RefH = r.H; j.RefT = r.T;
        return j;
    }

    static Estimate SolveWeighted(string[] controls, List<double[]> rows, List<double> rhs, List<double> w) {
        int m = controls.Length;
        var a = new double[m][]; for (int i = 0; i < m; i++) a[i] = new double[m];
        var b = new double[m];
        for (int k = 0; k < rows.Count; k++) for (int i = 0; i < m; i++) { b[i] += w[k] * rows[k][i] * rhs[k]; for (int jj = 0; jj < m; jj++) a[i][jj] += w[k] * rows[k][i] * rows[k][jj]; }
        var x = LinAlg.Solve(a, b);
        var cov = Enumerable.Range(0, m).Select(i => LinAlg.Solve(a, Enumerable.Range(0, m).Select(jj => i == jj ? 1.0 : 0).ToArray())).ToArray();
        var e = new Estimate { Controls = controls, Cov = cov };
        for (int i = 0; i < m; i++) { e.Est[controls[i]] = x[i]; e.Err[controls[i]] = Math.Sqrt(Math.Max(0, cov[i][i])); }
        return e;
    }

    /// <summary>mode: "imaging" (C, T; camera tilt absorbed by the secondary), "mech" (C, H), "full" (C, H, T + camera tilt).</summary>
    public static Estimate Estimate(ModelJacobian j, Measurement meas, string mode = "imaging") {
        var controls = mode == "full" ? Primary.Concat(Secondary).Concat(Camera).ToArray() : Primary.Concat(Secondary).ToArray();
        var obs = mode == "imaging" ? new[] { "C", "T" } : mode == "mech" ? new[] { "C", "H" } : new[] { "C", "H", "T" };
        var rows = new List<double[]>(); var rhs = new List<double>(); var w = new List<double>();
        foreach (var o in obs) {
            var val = o == "C" ? meas.C : o == "H" ? meas.H : meas.T;
            var err = o == "C" ? meas.EC : o == "H" ? meas.EH : meas.ET;
            var rf = o == "C" ? j.RefC : o == "H" ? j.RefH : j.RefT;
            if (val == null) continue;
            for (int k = 0; k < 2; k++) {
                rows.Add(controls.Select(c => (o == "C" ? j.Cols[c].C : o == "H" ? j.Cols[c].H : j.Cols[c].T)[k]).ToArray());
                rhs.Add(val[k] - rf[k]);
                var e = err?[k] ?? (o == "T" ? 1e-4 : 0.05);
                w.Add(1 / (e * e));
            }
        }
        return SolveWeighted(controls, rows, rhs, w);
    }

    /// <summary>One focus side, one distance: the field tilt T from the donut-size gradient carries a systematic
    /// error that depends on the misalignment (size changes that do not flip sign with the focus side cancel
    /// only between intra and extra). Simulation f/3.75, 2", 6 frames: 0.5-0.6 mrad rms against a fit error of
    /// 0.25 mrad. Added in quadrature to each component of eT (rad).</summary>
    public const double OneSideTSys = 0.35e-3;

    /// <summary>One focus side, one distance: observable d0 = sigma rhoBar g0 + c0 = -sigma rhoBar G H + k C (needs the model's shadow reference).
    /// <paramref name="hRef"/>: calibrated shadow reference of the aligned state (from <see cref="CalibrateOneSide"/>) instead of the
    /// bare model's J.RefH; <paramref name="hSys"/> is then that calibration's error (mm on the sensor).</summary>
    public static Estimate EstimateOneSide(ModelJacobian j, OneSideResult fit, double[] G, double[] kC, double[] T, double[] eT, double hSys = 0.7, double[] hRef = null) {
        var controls = Primary.Concat(Secondary).ToArray();
        var k = -kC[0];
        var sr = fit.Sigma * fit.RhoBar;
        double[] GH(double[] h) => new[] { G[0] * h[0] + G[1] * h[1], G[2] * h[0] + G[3] * h[1] };
        var dRef = GH(hRef ?? j.RefH).Select((v, i) => -sr * v + k * j.RefC[i]).ToArray();
        var sysD = Math.Abs(sr) * Math.Sqrt(G[0] * G[0] + G[1] * G[1]) * hSys;
        var rows = new List<double[]>(); var rhs = new List<double>(); var w = new List<double>();
        for (int i = 0; i < 2; i++) {
            rows.Add(controls.Select(c => -sr * GH(j.Cols[c].H)[i] + k * j.Cols[c].C[i]).ToArray());
            rhs.Add(fit.D0[i] - dRef[i]);
            w.Add(1 / (fit.ED0[i] * fit.ED0[i] + sysD * sysD));
        }
        for (int i = 0; i < 2; i++) {
            rows.Add(controls.Select(c => j.Cols[c].T[i]).ToArray());
            rhs.Add(T[i] - j.RefT[i]);
            var e = Math.Max(eT[i], 2e-5); w.Add(1 / (e * e));
        }
        var est = SolveWeighted(controls, rows, rhs, w);
        // implied coma-free point and its error with the full control covariance (the controls are correlated)
        est.C = new[] { 0, 1 }.Select(i => j.RefC[i] + controls.Sum(c => j.Cols[c].C[i] * est.Est[c])).ToArray();
        est.EC = new[] { 0, 1 }.Select(i => {
            double v = 0;
            for (int a = 0; a < controls.Length; a++)
                for (int b = 0; b < controls.Length; b++) v += j.Cols[controls[a]].C[i] * est.Cov[a][b] * j.Cols[controls[b]].C[i];
            return Math.Sqrt(Math.Max(0, v));
        }).ToArray();
        est.SysC = sysD / k;
        return est;
    }

    /// <summary>Calibration of the shadow reference for later one-side measurements, from a window that has both
    /// focus sides. <paramref name="fitOne"/>: <see cref="FieldFit.FitHoleFieldOneSide"/> on the frames of the side
    /// (and distance) that will be used later; <paramref name="est"/>: <see cref="Estimate(ModelJacobian, Measurement, string)"/>
    /// from the both-side measurement (C and T, "imaging"). The one-side observable d0 is predicted from est with the
    /// model (as in <see cref="EstimateOneSide"/>); the difference to the measured d0 is the model error (secondary
    /// offset, holder silhouette, camera tilt absorbed in "imaging" mode, definition of the shadow centre). It stays
    /// constant to first order while the screws are turned. Valid for this focus side and distance (Sr = sigma * rhoBar).</summary>
    public static ShadowCalibration CalibrateOneSide(ModelJacobian j, Estimate est, OneSideResult fitOne, double[] G, double[] kC) {
        var k = -kC[0];
        var sr = fitOne.Sigma * fitOne.RhoBar;
        double[] GH(double[] h) => new[] { G[0] * h[0] + G[1] * h[1], G[2] * h[0] + G[3] * h[1] };
        var pred = new double[2];
        for (int i = 0; i < 2; i++) {
            double t = 0;
            foreach (var c in est.Controls) t += (-sr * GH(j.Cols[c].H)[i] + k * j.Cols[c].C[i]) * est.Est[c];
            pred[i] = -sr * GH(j.RefH)[i] + k * j.RefC[i] + t;
        }
        double dd0 = fitOne.D0[0] - pred[0], dd1 = fitOne.D0[1] - pred[1];
        // hRef with -sr*G*(hRef - J.RefH) = dd
        var det = G[0] * G[3] - G[1] * G[2];
        double gi0 = G[3] / det, gi1 = -G[1] / det, gi2 = -G[2] / det, gi3 = G[0] / det;
        var dh = new[] { -(gi0 * dd0 + gi1 * dd1) / sr, -(gi2 * dd0 + gi3 * dd1) / sr };
        // error in shadow-reference units from the d0 noise of the calibration frames
        var ed = Math.Sqrt(fitOne.ED0[0] * fitOne.ED0[0] + fitOne.ED0[1] * fitOne.ED0[1]) / Math.Abs(sr) / Math.Sqrt(G[0] * G[0] + G[1] * G[1]);
        return new ShadowCalibration { HRef = new[] { j.RefH[0] + dh[0], j.RefH[1] + dh[1] }, DH = dh, Sr = sr, Err = Math.Max(0.02, 1.5 * ed) };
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
