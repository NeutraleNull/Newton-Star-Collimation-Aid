// Shadow-reference calibration (port of calibrateOneSide in core/solver.js) and its use in estimateOneSide.
using CollimationNewt.Core.Fit;
using CollimationNewt.Core.Optics;
using CollimationNewt.Core.Solver;
using Xunit;

namespace CollimationNewt.Core.Tests;

public class CalibrationTests {
    static readonly ScopeConfig Sc = ScopeConfig.Fast with { Bin = 4 };
    static readonly ModelJacobian J = CollimationSolver.Jacobian(Sc);
    static readonly double[] G = FieldFit.TheoryG(Sc), KC = CollimationSolver.DonutComaK(Sc);
    static readonly string[] Controls = CollimationSolver.Primary.Concat(CollimationSolver.Secondary).ToArray();

    static Estimate Est() {
        var e = new Estimate { Controls = Controls };
        e.Est["pTiltX"] = 0.35e-3; e.Est["pTiltY"] = -0.25e-3; e.Est["sTiltX"] = 0.6e-3; e.Est["sTiltY"] = -0.45e-3;
        return e;
    }

    /// <summary>Linear model observable (C, H or T) for the state <paramref name="e"/>.</summary>
    static double[] Model(Estimate e, Func<JacobianColumn, double[]> col, double[] refV) =>
        new[] { 0, 1 }.Select(i => refV[i] + Controls.Sum(c => col(J.Cols[c])[i] * e.Est[c])).ToArray();

    /// <summary>One-side observable d0 = -sigma rhoBar G H + k C, with the shadow point offset by <paramref name="dh"/>.</summary>
    static double[] D0(Estimate e, double sr, double[] dh) {
        var h = Model(e, c => c.H, J.RefH);
        var c = Model(e, x => x.C, J.RefC);
        double hx = h[0] + dh[0], hy = h[1] + dh[1], k = -KC[0];
        return new[] { -sr * (G[0] * hx + G[1] * hy) + k * c[0], -sr * (G[2] * hx + G[3] * hy) + k * c[1] };
    }

    static OneSideResult Fit(double[] d0, int sigma = 1) =>
        new() { Sigma = sigma, RhoBar = 0.002, D0 = d0, ED0 = new[] { 4e-5, 3e-5 }, Separable = false };

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void MeasuredD0EqualToTheModelGivesNoCorrection(int sigma) {
        var e = Est();
        var cal = CollimationSolver.CalibrateOneSide(J, e, Fit(D0(e, sigma * 0.002, new[] { 0.0, 0.0 }), sigma), G, KC);
        Assert.Equal(0, cal.DH[0], 9);
        Assert.Equal(0, cal.DH[1], 9);
        Assert.Equal(J.RefH[0], cal.HRef[0], 9);
        Assert.Equal(J.RefH[1], cal.HRef[1], 9);
        Assert.Equal(sigma * 0.002, cal.Sr, 12);
    }

    [Fact]
    public void OffsetD0GivesTheShadowOffset() {
        var e = Est();
        var dh = new[] { 0.3, -0.2 }; // e.g. a secondary offset the model does not know (mm on the sensor)
        var fit = Fit(D0(e, 0.002, dh));
        var cal = CollimationSolver.CalibrateOneSide(J, e, fit, G, KC);
        Assert.Equal(dh[0], cal.DH[0], 6);
        Assert.Equal(dh[1], cal.DH[1], 6);
        Assert.Equal(J.RefH[0] + dh[0], cal.HRef[0], 6);
        Assert.Equal(J.RefH[1] + dh[1], cal.HRef[1], 6);
        // error from the d0 noise of the calibration frames (at least 0.02 mm)
        var ed = Math.Sqrt(4e-5 * 4e-5 + 3e-5 * 3e-5) / 0.002 / Math.Sqrt(G[0] * G[0] + G[1] * G[1]);
        Assert.Equal(Math.Max(0.02, 1.5 * ed), cal.Err, 12);
    }

    [Fact]
    public void CalibratedReferenceRemovesTheModelBiasOfTheOneSideEstimate() {
        var truth = Est();
        var dh = new[] { 0.3, -0.2 };
        var fit = Fit(D0(truth, 0.002, dh));
        var cal = CollimationSolver.CalibrateOneSide(J, truth, fit, G, KC);
        var t = Model(truth, c => c.T, J.RefT);
        var eT = new[] { 1e-5, 1e-5 };
        // two observables (d0) + two (T) for four tilts: with the calibrated reference the state is recovered
        var withCal = CollimationSolver.EstimateOneSide(J, fit, G, KC, t, eT, cal.Err, cal.HRef);
        foreach (var c in Controls) Assert.Equal(truth.Est[c], withCal.Est[c], 8);
        // the bare model reference turns the unknown shadow offset into a tilt error
        var bare = CollimationSolver.EstimateOneSide(J, fit, G, KC, t, eT);
        Assert.True(Controls.Max(c => Math.Abs(bare.Est[c] - truth.Est[c])) > 1e-5);
        // and the implied coma-free point is off by more than the calibrated one
        double Off(Estimate x) => Math.Sqrt(Math.Pow(x.C[0] - Model(truth, c => c.C, J.RefC)[0], 2) + Math.Pow(x.C[1] - Model(truth, c => c.C, J.RefC)[1], 2));
        Assert.True(Off(bare) > 10 * Off(withCal) + 1e-3);
    }
}
