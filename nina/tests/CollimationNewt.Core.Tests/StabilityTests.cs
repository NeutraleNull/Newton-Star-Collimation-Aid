// Shake protection (port of core/stability.js): field-shift voting and the stable/disturbed/settling state machine.
using CollimationNewt.Core.Stability;
using Xunit;

namespace CollimationNewt.Core.Tests;

public class StabilityTests {
    const double Asp = 2.0; // "/px

    static List<StarPoint> Field(int n = 30, int seed = 3) {
        var rng = new Random(seed);
        return Enumerable.Range(0, n).Select(_ => new StarPoint(40 + rng.NextDouble() * 900, 40 + rng.NextDouble() * 600, 1 + rng.NextDouble() * 99)).ToList();
    }

    /// <summary>The field moved by (dx, dy) px plus a little seeing jitter.</summary>
    static List<StarPoint> Moved(List<StarPoint> f, double dx, double dy, int seed) {
        var rng = new Random(seed);
        return f.Select(p => p with { X = p.X + dx + (rng.NextDouble() - 0.5) * 0.3, Y = p.Y + dy + (rng.NextDouble() - 0.5) * 0.3 }).ToList();
    }

    static StabilityFrame Frame(List<StarPoint> pts, double smear = 0.05, double focus = 1.5) => new(focus, pts, smear, Asp);

    [Fact]
    public void SteadySequenceIsAlwaysAccepted() {
        var m = new StabilityMonitor();
        var f = Field();
        for (int i = 0; i < 12; i++) {
            // two focus positions, sub-arcsecond wander, smear at the steady level
            var r = m.Update(Frame(Moved(f, 0.2 * Math.Sin(i), 0.2 * Math.Cos(i), i), 0.04 + 0.01 * (i % 3), i % 2 == 0 ? 1.5 : -1.5));
            Assert.Equal(StabilityState.Stable, r.State);
            Assert.True(r.Accept);
            Assert.False(r.Reset);
            Assert.Null(r.Reason);
            if (i >= 2) Assert.InRange(r.ShiftArcsec.Value, 0, 1.5);
        }
    }

    [Fact]
    public void SmearedFrameIsDroppedThenSettlesWithoutReset() {
        var m = new StabilityMonitor();
        var f = Field();
        for (int i = 0; i < 4; i++) Assert.True(m.Update(Frame(Moved(f, 0, 0, i))).Accept);
        // the telescope is touched: rims smeared in a common direction, field in place
        var d = m.Update(Frame(Moved(f, 0, 0, 10), smear: 0.7));
        Assert.Equal(StabilityState.Disturbed, d.State);
        Assert.Equal("smear", d.Reason);
        Assert.False(d.Accept);
        var s1 = m.Update(Frame(Moved(f, 0, 0, 11)));
        Assert.Equal(StabilityState.Settling, s1.State);
        Assert.Equal(1, s1.Settled);
        Assert.Equal(2, s1.Needed);
        Assert.False(s1.Accept);
        var s2 = m.Update(Frame(Moved(f, 0, 0, 12)));
        Assert.Equal(StabilityState.Stable, s2.State);
        Assert.True(s2.Accept);
        Assert.False(s2.Reset); // same field as before the disturbance: the screws were not turned
    }

    [Fact]
    public void FieldJumpRestartsTheMeasurement() {
        var m = new StabilityMonitor();
        var f = Field();
        for (int i = 0; i < 4; i++) Assert.True(m.Update(Frame(Moved(f, 0, 0, i))).Accept);
        // a screw was turned: the field jumps by 20" (10 px) and stays there
        var d = m.Update(Frame(Moved(f, 10, 0, 20)));
        Assert.Equal(StabilityState.Disturbed, d.State);
        Assert.Equal("shift", d.Reason);
        Assert.InRange(d.ShiftArcsec.Value, 19, 21);
        Assert.False(d.Accept);
        var s1 = m.Update(Frame(Moved(f, 10, 0, 21)));
        Assert.Equal(StabilityState.Settling, s1.State);
        Assert.False(s1.Accept);
        var s2 = m.Update(Frame(Moved(f, 10, 0, 22)));
        Assert.Equal(StabilityState.Stable, s2.State);
        Assert.True(s2.Accept);
        Assert.True(s2.Reset);
        // afterwards steady again, no second reset
        var s3 = m.Update(Frame(Moved(f, 10, 0, 23)));
        Assert.True(s3.Accept);
        Assert.False(s3.Reset);
    }

    [Fact]
    public void FieldShiftToleratesMissingAndExtraStarsAndLargeShifts() {
        var f = Field(30);
        // 80 px jump, a third of the stars lost, five new ones (e.g. hot pixels, stars entering the field)
        var cur = Moved(f, 80, -35, 7).Where((_, i) => i % 3 != 0).ToList();
        var rng = new Random(9);
        for (int i = 0; i < 5; i++) cur.Add(new StarPoint(rng.NextDouble() * 1000, rng.NextDouble() * 700, 500));
        var s = FieldShift.Compute(f, cur);
        Assert.NotNull(s);
        Assert.Equal(80, s.Dx, 0.3);
        Assert.Equal(-35, s.Dy, 0.3);
        Assert.InRange(s.N, 5, 25);
        // too few stars on one side: no verdict
        Assert.Null(FieldShift.Compute(f, cur.Take(4).ToList()));
        // a completely different field: no consistent shift
        Assert.Null(FieldShift.Compute(f, Field(30, seed: 99)));
    }

    [Fact]
    public void LostFieldCountsAsMovement() {
        var m = new StabilityMonitor();
        Assert.True(m.Update(Frame(Field(30))).Accept);
        var r = m.Update(Frame(Field(30, seed: 42)));
        Assert.Equal(StabilityState.Disturbed, r.State);
        Assert.Equal("shift", r.Reason);
        Assert.Null(r.ShiftArcsec);
    }

    [Fact]
    public void FirstFrameAtAFocusIsAccepted() {
        var m = new StabilityMonitor();
        var r = m.Update(Frame(new List<StarPoint>(), double.NaN));
        Assert.Equal(StabilityState.Stable, r.State);
        Assert.True(r.Accept);
        Assert.Null(r.ShiftArcsec);
    }

    /// <summary>The field drifts steadily (unguided mount, poor polar alignment): 1.75" per frame, i.e. 0.5"/s at 3.5 s
    /// per frame, with the focus alternating like the automatic workflow. Once the drift is learnt nothing is dropped,
    /// and nothing restarts.</summary>
    [Fact]
    public void SteadyDriftIsFollowed() {
        var m = new StabilityMonitor();
        var f = Field();
        double step = 1.75 / Asp; // px per frame
        int dropped = 0;
        for (int i = 0; i < 60; i++) {
            var r = m.Update(Frame(Moved(f, step * i * 0.8, step * i * 0.6, i), focus: i % 2 == 0 ? 1.5 : -1.5));
            Assert.False(r.Reset);
            if (i >= 8 && !r.Accept) dropped++;
        }
        Assert.Equal(0, dropped);
        Assert.InRange(m.Update(Frame(Moved(f, step * 60 * 0.8, step * 60 * 0.6, 60))).DriftArcsecPerFrame, 1.5, 2.0);
    }

    /// <summary>A turned screw is a sudden jump (about 10" per degree): still detected on top of the drift, exactly once.</summary>
    [Fact]
    public void ScrewTurnIsDetectedDespiteDrift() {
        var m = new StabilityMonitor();
        var f = Field();
        double step = 1.75 / Asp, jump = 11 / Asp;
        int resets = 0;
        for (int i = 0; i < 40; i++) {
            double turned = i >= 20 ? jump : 0;
            if (m.Update(Frame(Moved(f, step * i * 0.8 + turned, step * i * 0.6, i), focus: i % 2 == 0 ? 1.5 : -1.5)).Reset) resets++;
        }
        Assert.Equal(1, resets);
    }

    static double Smoothstep(double u) => u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u);

    /// <summary>A screw turned slowly moves the field smoothly: 40" over 11 frames (3 deg of the secondary in 40 s, one
    /// focus side) or 55" over 17 frames (5 deg of the primary in 60 s, focus alternating). Without the limit on how fast
    /// the learnt drift may change, the motion is learnt as drift within three frames and the measurement never
    /// restarts; with it, the field runs ahead of the prediction and the restart follows.</summary>
    [Theory]
    [InlineData(40.0, 11, false)]
    [InlineData(55.0, 17, true)]
    public void SlowlyTurnedScrewRestarts(double totalArcsec, int frames, bool alternate) {
        var m = new StabilityMonitor();
        var f = Field();
        int resets = 0;
        for (int i = 0; i < 60; i++) {
            double s = totalArcsec * Smoothstep((i - 15.0) / frames) / Asp;
            if (m.Update(Frame(Moved(f, s * 0.8, s * 0.6, i), focus: alternate && i % 2 == 1 ? -1.5 : 1.5)).Reset) resets++;
        }
        Assert.Equal(1, resets);
    }

    /// <summary>A calm periodic error (±20" over 288 s, i.e. 82 frames of 3.5 s) on top of 0.1"/s drift changes the field
    /// velocity slowly enough for the limit: once the drift is learnt nothing is dropped and nothing restarts.</summary>
    [Fact]
    public void CalmPeriodicErrorIsFollowed() {
        var m = new StabilityMonitor();
        var f = Field();
        int dropped = 0;
        for (int i = 0; i < 160; i++) {
            double t = 3.5 * i, x = (0.1 * t * 0.8 + 20 * Math.Sin(2 * Math.PI * t / 288)) / Asp, y = 0.1 * t * 0.6 / Asp;
            var r = m.Update(Frame(Moved(f, x, y, i), focus: i % 2 == 0 ? 1.5 : -1.5));
            Assert.False(r.Reset);
            if (i >= 8 && !r.Accept) dropped++;
        }
        Assert.Equal(0, dropped);
    }

    /// <summary>The limit is an acceleration ("/s²): the change of the drift allowed per frame grows with the frame interval
    /// squared. The field starts to move by 2" per frame; with 10 s between the frames (0.0245"/s² x (10 s)² = 2.4" per
    /// frame per frame) the drift follows at once, with 3.5 s (0.3") only by 0.3" per frame.</summary>
    [Fact]
    public void DriftLimitScalesWithTheFrameInterval() {
        double After(double frameS) {
            var m = new StabilityMonitor();
            var f = Field();
            double v = 0;
            for (int i = 0; i <= 12; i++)
                v = m.Update(Frame(Moved(f, i < 10 ? 0 : 2.0 * (i - 9) / Asp, 0, i)) with { Time = frameS * i }).DriftArcsecPerFrame;
            return v;
        }
        Assert.InRange(After(10), 1.8, 2.2);
        Assert.InRange(After(3.5), 0.25, 0.35);
    }

    /// <summary>At 8 s per frame (longer exposures, download, focuser moves) a drift of 0.75"/s moves the field by 6" per
    /// frame, 12" between frames of the same focus in the automatic workflow. The drift is a velocity per second and is
    /// learnt from the start; afterwards nothing is dropped and nothing restarts.</summary>
    [Fact]
    public void FastDriftIsFollowedAtLongFrameIntervals() {
        var m = new StabilityMonitor();
        var f = Field();
        int dropped = 0;
        for (int i = 0; i < 60; i++) {
            double t = 8.0 * i;
            var r = m.Update(Frame(Moved(f, 0.75 * t * 0.8 / Asp, 0.75 * t * 0.6 / Asp, i), focus: i % 2 == 0 ? 1.5 : -1.5) with { Time = t });
            Assert.False(r.Reset);
            if (i >= 10 && !r.Accept) dropped++;
        }
        Assert.Equal(0, dropped);
    }

    /// <summary>A screw turned by 1 deg (11") at 8 s per frame, on top of 0.5"/s drift: detected exactly once.</summary>
    [Fact]
    public void ScrewTurnIsDetectedAtLongFrameIntervals() {
        var m = new StabilityMonitor();
        var f = Field();
        int resets = 0;
        for (int i = 0; i < 40; i++) {
            double t = 8.0 * i, turned = i >= 20 ? 11 / Asp : 0;
            var r = m.Update(Frame(Moved(f, 0.5 * t * 0.8 / Asp + turned, 0.5 * t * 0.6 / Asp, i), focus: i % 2 == 0 ? 1.5 : -1.5) with { Time = t });
            if (r.Reset) resets++;
        }
        Assert.Equal(1, resets);
    }

    /// <summary>"I turned a screw" (Restart) keeps the learnt drift: at 8 s per frame in the automatic workflow a drift of
    /// 0.5"/s goes on after the press and no frame is dropped. Reset forgets it, and frames are dropped until it is learnt
    /// again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestartKeepsTheLearntDrift(bool restart) {
        var m = new StabilityMonitor();
        var f = Field();
        int dropped = 0;
        for (int i = 0; i < 40; i++) {
            double t = 8.0 * i;
            if (i == 25) { if (restart) m.Restart(); else m.Reset(); }
            var r = m.Update(Frame(Moved(f, 0.5 * t * 0.8 / Asp, 0.5 * t * 0.6 / Asp, i), focus: i % 2 == 0 ? 1.5 : -1.5) with { Time = t });
            Assert.False(r.Reset);
            if (i >= 25 && !r.Accept) dropped++;
        }
        if (restart) Assert.Equal(0, dropped);
        else Assert.True(dropped >= 2, $"{dropped} frames dropped after Reset");
    }

    /// <summary>A drift learnt before the press can be wrong: a slow turn taken for drift, which has ended. After Restart
    /// a shift that fits no drift at all counts as steady until three new samples are in, so nothing is dropped and the
    /// drift is learnt anew. Without that the old 0.8"/s (5.6" between frames of one focus at 3.5 s) made every frame
    /// "moving" until the acceleration limit had worn it down.</summary>
    [Theory]
    [InlineData(3.5)]
    [InlineData(8.0)]
    public void RestartForgetsADriftThatHasStopped(double dt) {
        var m = new StabilityMonitor();
        var f = Field();
        double x = 0;
        int dropped = 0;
        StabilityResult r = null;
        for (int i = 0; i < 40; i++) {
            double t = dt * i;
            if (i < 20) x = 0.8 * t; // the field moves at 0.8"/s until frame 20, then stands still
            if (i == 20) m.Restart();
            r = m.Update(Frame(Moved(f, x / Asp, 0, i), focus: i % 2 == 0 ? 1.5 : -1.5) with { Time = t });
            if (i >= 20) { Assert.False(r.Reset); if (!r.Accept) dropped++; }
        }
        Assert.Equal(0, dropped);
        Assert.True(r.DriftArcsecPerFrame < 0.3, $"drift {r.DriftArcsecPerFrame:0.00}\" per frame");
    }

    /// <summary>A frame with fewer than MinMatches stars (a cloud) is accepted but never becomes the reference: after a
    /// disturbance the field is compared with the last frame that had enough stars, so nothing restarts.</summary>
    [Fact]
    public void FrameWithTooFewStarsIsNoReference() {
        var m = new StabilityMonitor();
        var f = Field();
        for (int i = 0; i < 10; i++) m.Update(Frame(Moved(f, 0, 0, i)));
        for (int i = 10; i < 12; i++) m.Update(Frame(Moved(f, 0, 0, i).Take(3).ToList()));
        int resets = 0;
        for (int i = 12; i < 20; i++) if (m.Update(Frame(Moved(f, 0, 0, i), smear: i == 12 ? 0.8 : 0.05)).Reset) resets++;
        Assert.Equal(0, resets);
    }

    /// <summary>A steady motion faster than MaxDriftArcsec per frame is not taken as drift (a slowly turned screw would
    /// otherwise pass unnoticed): the frames are dropped.</summary>
    [Fact]
    public void TooFastMotionIsNotTakenAsDrift() {
        var m = new StabilityMonitor();
        var f = Field();
        double step = 8.0 / Asp; // 8" per frame
        int accepted = 0;
        for (int i = 0; i < 20; i++) if (m.Update(Frame(Moved(f, step * i, 0, i))).Accept) accepted++;
        Assert.True(accepted <= 2, $"{accepted} frames accepted");
    }
}
