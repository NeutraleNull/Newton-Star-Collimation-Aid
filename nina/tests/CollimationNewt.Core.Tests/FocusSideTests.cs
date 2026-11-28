// Focus side from the frames themselves: manual focusing without a focuser (ReadSide) and the orientation check
// of a both-side window (sides swapped: defocused inwards first, focuser direction reversed).
using CollimationNewt.Core.Fit;
using Xunit;
using Xunit.Abstractions;

namespace CollimationNewt.Core.Tests;

public class FocusSideTests {
    readonly ITestOutputHelper _out;
    public FocusSideTests(ITestOutputHelper o) { _out = o; }

    static HoleSlope Slope(double sigma, double rho, double k = 0, double err = 1e-5) {
        // A = sigma*rho*G + k*I with G = -0.7 I (a Newtonian with the camera square to the tube)
        var g = -0.7;
        var a = sigma * rho * g + k;
        var cov = Enumerable.Range(0, 4).Select(i => Enumerable.Range(0, 4).Select(j => i == j ? err * err : 0.0).ToArray()).ToArray();
        return new HoleSlope(new[] { a, 0, 0, a }, cov, rho, 40);
    }
    static readonly double[] G = { -0.7, 0, 0, -0.7 };

    [Fact]
    public void SameAndOtherSideAreTellApartAtAnyDistance() {
        var refs = new[] { (Slope(1, 2e-3, k: 5e-3), 1), (Slope(1, 2e-3, k: 5e-3), 1) };
        foreach (var rho in new[] { 0.8e-3, 2e-3, 3.5e-3 }) {
            Assert.Equal(1, FieldFit.ReadFocusSide(Slope(1, rho, k: 5e-3), refs, G).Side);
            Assert.Equal(-1, FieldFit.ReadFocusSide(Slope(-1, rho, k: 5e-3), refs, G).Side);
        }
        // references on the other side work the same way
        var minus = new[] { (Slope(-1, 2e-3), -1) };
        Assert.Equal(1, FieldFit.ReadFocusSide(Slope(1, 2e-3), minus, G).Side);
    }

    [Fact]
    public void NoisyOrDissimilarFramesStayUndecided() {
        var refs = new[] { (Slope(1, 2e-3), 1) };
        Assert.Equal(0, FieldFit.ReadFocusSide(Slope(-1, 2e-3, err: 1e-3), refs, G).Side);         // too noisy
        Assert.Null(FieldFit.ReadFocusSide(Slope(-1, 1e-3), refs, G, maxRhoRatio: 1.35));           // size differs too much
        Assert.Equal(-1, FieldFit.ReadFocusSide(Slope(-1, 2.2e-3), refs, G, maxRhoRatio: 1.35).Side);
    }

    [SkippableFact]
    public void ReadSideFollowsTheUserThroughFocus() {
        Skip.If(SessionTests.FixtureDir() == null, "fixtures missing: run node experiments/09_export_fixtures.mjs");
        var (sc, root) = SessionTests.Load();
        var frames = SessionTests.Frames(root, "both"); // +1.5, -1.5, +1.5, ...
        var truth = new CollimationSession(sc) { SeeingFwhmArcsec = 2 };
        SessionResult want = null;
        foreach (var f in frames) want = truth.AddFrame(f.Data, f.W, f.H, f.Focus, 2);

        // the caller only knows "+1.5" and flips its label when the session says so (what the plugin does)
        var s = new CollimationSession(sc) { SeeingFwhmArcsec = 2, ReadSide = true };
        double label = 1.5;
        SessionResult r = null;
        foreach (var f in frames) {
            r = s.AddFrame(f.Data, f.W, f.H, label, 2);
            _out.WriteLine($"true {f.Focus:+0.0;-0.0} -> used {r.Focus:+0.0;-0.0} changed {r.SideChanged} unclear {r.SideUnclear} score {r.SideReading?.Score:F2}±{r.SideReading?.Err:F2}");
            Assert.False(r.SideUnclear);
            Assert.Equal(Math.Sign(f.Focus), Math.Sign(r.Focus));
            if (r.SideChanged) label = r.Focus;
        }
        Assert.Equal("both", r.MeasMode);
        Assert.Equal(want.C[0], r.C[0], 6); Assert.Equal(want.T[1], r.T[1], 8);
    }

    [SkippableFact]
    public void SwappedSidesAreTurnedRound() {
        Skip.If(SessionTests.FixtureDir() == null, "fixtures missing: run node experiments/09_export_fixtures.mjs");
        var (sc, root) = SessionTests.Load();
        var frames = SessionTests.Frames(root, "both");
        var right = new CollimationSession(sc) { SeeingFwhmArcsec = 2 };
        var swapped = new CollimationSession(sc) { SeeingFwhmArcsec = 2 };
        SessionResult a = null, b = null;
        int swaps = 0;
        foreach (var f in frames) {
            a = right.AddFrame(f.Data, f.W, f.H, f.Focus, 2);
            b = swapped.AddFrame(f.Data, f.W, f.H, -f.Focus, 2); // e.g. "steps increase outwards" set wrongly
            if (b.SidesSwapped) swaps++;
            _out.WriteLine($"orientation right {a.Orientation:F2} swapped {b.Orientation:F2} sign {b.FocusSign} {b.SidesSwapped}");
        }
        Assert.Equal(1, swaps);
        Assert.Equal(-1, swapped.FocusSign);
        Assert.Equal(1, right.FocusSign);
        Assert.InRange(a.Orientation.Value, 0.7, 1.3);
        Assert.InRange(b.Orientation.Value, 0.7, 1.3);
        // after turning round the measurement is the same as with the right labels
        Assert.Equal(a.T[0], b.T[0], 8); Assert.Equal(a.T[1], b.T[1], 8);
        Assert.Equal(a.C[0], b.C[0], 6); Assert.Equal(a.C[1], b.C[1], 6);
        // the caller's view: its "+" frames are now counted as the other side
        Assert.Equal(right.AcceptedFrames(1), swapped.AcceptedFrames(-1));
    }

    [SkippableFact]
    public void StayingOnOneSideNeverFlips() {
        Skip.If(SessionTests.FixtureDir() == null, "fixtures missing: run node experiments/09_export_fixtures.mjs");
        var (sc, root) = SessionTests.Load();
        var s = new CollimationSession(sc) { SeeingFwhmArcsec = 2, ReadSide = true };
        foreach (var f in SessionTests.Frames(root, "single").Concat(SessionTests.Frames(root, "single"))) {
            var r = s.AddFrame(f.Data, f.W, f.H, f.Focus, 2);
            Assert.False(r.SideChanged);
            Assert.False(r.SideUnclear);
        }
    }
}
