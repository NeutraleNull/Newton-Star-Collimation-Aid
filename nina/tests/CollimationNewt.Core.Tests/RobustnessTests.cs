using CollimationNewt.Core;
using CollimationNewt.Core.Optics;
using Xunit;

namespace CollimationNewt.Core.Tests;

public class RobustnessTests {
    static float[] Noise(int w, int h, int seed) {
        var rng = new Random(seed); var d = new float[w * h];
        for (int i = 0; i < d.Length; i++) d[i] = (float)(500 + 30 + Math.Sqrt(30) * (rng.NextDouble() * 2 - 1) * 1.7);
        return d;
    }

    [Fact]
    public void EmptySkyDoesNotThrowAndAsksForStars() {
        var sc = ScopeConfig.Fast with { Bin = 4 };
        var s = new CollimationSession(sc);
        int w = sc.Nx / sc.Bin, h = sc.Ny / sc.Bin;
        SessionResult r = null;
        for (int i = 0; i < 3; i++) r = s.AddFrame(Noise(w, h, i), w, h, i % 2 == 0 ? 1.5 : -1.5, 2);
        Assert.Null(r.C);
        Assert.Null(r.Advice);
        Assert.Equal(0, r.Stats.Used);
    }

    [Fact]
    public void NearFocusGivesDefocusTip() {
        var sc = ScopeConfig.Fast with { Bin = 4 };
        var s = new CollimationSession(sc);
        int w = sc.Nx / sc.Bin, h = sc.Ny / sc.Bin;
        var r = s.AddFrame(Noise(w, h, 9), w, h, 0.05, 2);
        Assert.Contains(r.Tips, t => t.Area == "Fokus" && t.Level == "warn" && t.Action?.DefocusMM > 0.5);
    }

    [Fact]
    public void ScrewTurnRoundTrip() {
        var sc = ScopeConfig.Default;
        var (ax, ay) = Solver.CollimationSolver.TiltFromScrew(sc.PrimaryScrews, 1, 30);
        var back = Solver.CollimationSolver.Correction(sc, new Dictionary<string, double> { ["pTiltX"] = -ax, ["pTiltY"] = -ay });
        // undoing a negative tilt = turning the same screw by +30 deg (piston-free share removed)
        var expected = Solver.CollimationSolver.ScrewDisplacements(sc.PrimaryScrews, ax, ay);
        for (int i = 0; i < 3; i++) Assert.Equal(expected[i] / sc.PrimaryScrews.Pitch * 360, back.Primary[i].Deg, 6);
    }
}
