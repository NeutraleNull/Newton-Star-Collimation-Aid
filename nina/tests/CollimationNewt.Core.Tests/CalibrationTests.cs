// Shadow-reference calibration (port of calibrateOneSide in core/solver.js) and its use in estimateOneSide.
using CollimationNewt.Core.Fit;
using CollimationNewt.Core.Optics;
using CollimationNewt.Core.Solver;
using Xunit;

namespace CollimationNewt.Core.Tests;

public class CalibrationTests {
    static readonly ScopeConfig Sc = ScopeConfig.Fast with { Bin = 4 };
    static readonly ModelJacobian J = CollimationSolver.Jacobian(Sc);
    static readonly Mat2 G = FieldFit.TheoryG(Sc), KC = CollimationSolver.DonutComaK(Sc);
    static readonly string[] Controls = CollimationSolver.Primary.Concat(CollimationSolver.Secondary).ToArray();

    static Estimate Est() {
        var e = new Estimate { Controls = Controls };
        e.Est["pTiltX"] = 0.35e-3; e.Est["pTiltY"] = -0.25e-3; e.Est["sTiltX"] = 0.6e-3; e.Est["sTiltY"] = -0.45e-3;
        return e;
    }

    /// <summary>Linear model observable (C, H or T) for the state <paramref name="e"/>.</summary>
    static Vec2 Model(Estimate e, Func<JacobianColumn, Vec2> col, Vec2 refV) {
        var v = refV;
        foreach (var c in Controls) v += col(J.Cols[c]) * e.Est[c];
        return v;
    }

    /// <summary>One-side observable d0 = -sigma rhoBar G H + k C, with the shadow point offset by <paramref name="dh"/>.</summary>
    static Vec2 D0(Estimate e, double sr, Vec2 dh) {
        var h = Model(e, c => c.H, J.RefH) + dh;
        var c = Model(e, x => x.C, J.RefC);
        return -sr * (G * h) + -KC.XX * c;
    }

    static OneSideResult Fit(Vec2 d0, int side = 1) =>
        new() { Side = side, MeanDonutScale = 0.002, CombinedOffset = d0, CombinedOffsetErr = new Vec2(4e-5, 3e-5), Separable = false };

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void MeasuredD0EqualToTheModelGivesNoCorrection(int sigma) {
        var e = Est();
        var cal = CollimationSolver.CalibrateOneSide(J, e, Fit(D0(e, sigma * 0.002, Vec2.Zero), sigma), G, KC);
        Assert.Equal(0, cal.DH.X, 9);
        Assert.Equal(0, cal.DH.Y, 9);
        Assert.Equal(J.RefH.X, cal.HRef.X, 9);
        Assert.Equal(J.RefH.Y, cal.HRef.Y, 9);
        Assert.Equal(sigma * 0.002, cal.Sr, 12);
    }

    [Fact]
    public void OffsetD0GivesTheShadowOffset() {
        var e = Est();
        var dh = new Vec2(0.3, -0.2); // e.g. a secondary offset the model does not know (mm on the sensor)
        var fit = Fit(D0(e, 0.002, dh));
        var cal = CollimationSolver.CalibrateOneSide(J, e, fit, G, KC);
        Assert.Equal(dh.X, cal.DH.X, 6);
        Assert.Equal(dh.Y, cal.DH.Y, 6);
        Assert.Equal(J.RefH.X + dh.X, cal.HRef.X, 6);
        Assert.Equal(J.RefH.Y + dh.Y, cal.HRef.Y, 6);
        // error from the d0 noise of the calibration frames (at least 0.02 mm)
        var ed = Math.Sqrt(4e-5 * 4e-5 + 3e-5 * 3e-5) / 0.002 / Math.Sqrt(G.XX * G.XX + G.XY * G.XY);
        Assert.Equal(Math.Max(0.02, 1.5 * ed), cal.Err, 12);
    }

    [Fact]
    public void CalibratedReferenceRemovesTheModelBiasOfTheOneSideEstimate() {
        var truth = Est();
        var dh = new Vec2(0.3, -0.2);
        var fit = Fit(D0(truth, 0.002, dh));
        var cal = CollimationSolver.CalibrateOneSide(J, truth, fit, G, KC);
        var t = Model(truth, c => c.T, J.RefT);
        var eT = new Vec2(1e-5, 1e-5);
        // two observables (d0) + two (T) for four tilts: with the calibrated reference the state is recovered
        var withCal = CollimationSolver.EstimateOneSide(J, fit, G, KC, t, eT, cal.Err, cal.HRef);
        foreach (var c in Controls) Assert.Equal(truth.Est[c], withCal.Est[c], 8);
        // the bare model reference turns the unknown shadow offset into a tilt error
        var bare = CollimationSolver.EstimateOneSide(J, fit, G, KC, t, eT);
        Assert.True(Controls.Max(c => Math.Abs(bare.Est[c] - truth.Est[c])) > 1e-5);
        // and the implied coma-free point is off by more than the calibrated one
        double Off(Estimate x) => (x.C.Value - Model(truth, c => c.C, J.RefC)).Length;
        Assert.True(Off(bare) > 10 * Off(withCal) + 1e-3);
    }
}
