// Stateful measurement: collects frames (any focus positions), picks the measurement mode
// (both sides / one side two distances / one side one distance) and produces screw advice.
// Port of core/session.js (measure, calibrate, CollimationSession.addFrame): shake protection on
// every frame, shadow-reference calibration whenever both focus sides are in the window,
// calibrated one-side estimate. The advisor (statsAt + advise) is called here as well.
// This is the API used by the NINA plugin, its HTTP interface and the tests.
using CollimationNewt.Core.Analysis;
using CollimationNewt.Core.Fit;
using CollimationNewt.Core.Optics;
using CollimationNewt.Core.Solver;
using CollimationNewt.Core.Stability;

namespace CollimationNewt.Core;

public sealed class DonutOverlay { public double X, Y, R, Ix, Iy, Ir; }

public sealed class SessionResult {
    public int FrameNo, WindowFrames;
    public double Focus;
    public string MeasMode; // both | two | single | null
    public FrameStats Stats;
    public List<DonutOverlay> Donuts = new();
    /// <summary>EC, EH, ET carry the error floors of the JS meas object (0.01 mm, 0.03 mm, 2e-5 rad).</summary>
    public double[] C, EC, H, EH, T, ET;
    public double Curv, CornerDefocusMM, SysC;
    public double? CcComa, CcComaErr, FocusMeasured;
    public Estimate Estimate;
    public Correction Advice;
    /// <summary>Tips in <see cref="CollimationSession.Lang"/>; <see cref="TipsFor"/> for another language.</summary>
    public List<AdvisorTip> Tips = new();
    /// <summary>Tips per language ("de", "en").</summary>
    public Dictionary<string, List<AdvisorTip>> TipsByLang = new();
    public double TolC, TolT;
    public double[] HRef;
    /// <summary>Shake protection verdict for this frame (Accept = false: the frame was not added to the window).</summary>
    public StabilityResult Stability;
    /// <summary>A shadow reference calibrated from both focus sides exists, with this error (mm on the sensor).</summary>
    public bool Calibrated;
    public double? CalErr;
    /// <summary>The one-side estimate of this frame used the calibrated shadow reference.</summary>
    public bool CalibrationUsed;
    /// <summary>ReadSide: this frame lies on the other side of focus than the caller said; it was used with the other
    /// sign (<see cref="Focus"/> carries it). The caller should flip its own idea of the side.</summary>
    public bool SideChanged;
    /// <summary>ReadSide: the side of this frame could not be confirmed (refocusing, too few donuts): not used.</summary>
    public bool SideUnclear;
    public FocusSideReading SideReading;
    /// <summary>Both-side fit: &lt;G_fit, G&gt;/|G|^2, about +1 (or -1 before the sides were turned round).</summary>
    public double? Orientation;
    /// <summary>This frame's both-side fit showed that every frame carried the wrong side: the session turned its
    /// window round (<see cref="CollimationSession.FocusSign"/> is now -1, or +1 again).</summary>
    public bool SidesSwapped;
    /// <summary><see cref="CollimationSession.FocusSign"/> after this frame.</summary>
    public int FocusSign = 1;

    public List<AdvisorTip> TipsFor(string lang) =>
        TipsByLang.TryGetValue(AdvisorTexts.Normalize(lang), out var t) ? t : Tips;
}

/// <summary>Not thread-safe: call AddFrame / Reset / ClearWindow / SetScope / ReleaseBuffers from one thread at a time
/// (ReleaseBuffers only between frames, never while AddFrame runs).</summary>
public sealed class CollimationSession {
    /// <summary>|focus| below this (mm) counts as "in focus": no donuts, only the defocus tip.</summary>
    public const double NearFocusMM = 0.3;
    static readonly string[] Langs = { "de", "en" };

    public ScopeConfig Scope { get; private set; }

    int _window = 20;
    /// <summary>Number of most recent frames used for the estimate (at least 1).</summary>
    public int Window { get => _window; set => _window = Math.Max(1, value); }
    public string Mode { get; set; } = "imaging";
    public double SeeingFwhmArcsec { get; set; } = 2.5;
    public double DesignSeeingArcsec { get; set; } = 2;
    /// <summary>Language of <see cref="SessionResult.Tips"/> ("de" | "en").</summary>
    public string Lang { get; set; } = "de";

    /// <summary>Shake protection (one per session; compares frames taken at the same focus).</summary>
    public StabilityMonitor Stability { get; } = new();
    /// <summary>Shadow reference calibrated from both focus sides (null until then, and after a model change).</summary>
    public ShadowCalibration Calibration { get; private set; }

    /// <summary>Read the focus side of every frame from the frame itself (manual focusing without a focuser): the
    /// side passed to AddFrame is only the assumption, a frame that clearly lies on the other side is used with the
    /// other sign (<see cref="SessionResult.SideChanged"/>), an unclear one is skipped.</summary>
    public bool ReadSide { get; set; }
    /// <summary>+1, or -1 once a both-side window showed that the sides passed to AddFrame are swapped (defocused
    /// inwards first, focuser direction reversed). Applied to every later frame of this session.</summary>
    public int FocusSign { get; private set; } = 1;

    ModelJacobian _j;
    /// <summary>Donut coma constant (−k·I) and shadow parallax G of the optical model.</summary>
    Mat2 _kC, _parallax;
    /// <summary>Hole slopes of recent used frames with their side (session orientation): references for ReadSide.
    /// They survive a window restart: a turned screw moves the shadow as a whole, not its parallax.</summary>
    readonly List<(HoleSlope Slope, int Side)> _sideRefs = new();
    const int SideRefs = 8;
    readonly List<(int Id, double Focus, double Exp, List<DonutSample> Samples, FrameStats Stats)> _frames = new();
    int _frameNo;
    /// <summary>Working memory of the frame analysis, reused from frame to frame (see <see cref="FrameBuffers"/>).</summary>
    readonly FrameBuffers _buffers = new();

    public CollimationSession(ScopeConfig scope) { SetScope(scope); }

    /// <summary>Recomputes the optical model (a few ms). Call when telescope/camera settings change.
    /// Drops the frames and the shadow calibration (the model changed).</summary>
    public void SetScope(ScopeConfig scope) {
        Scope = scope;
        _j = CollimationSolver.Jacobian(scope);
        _kC = CollimationSolver.DonutComaK(scope);
        _parallax = FieldFit.TheoryG(scope);
        Calibration = null;
        FocusSign = 1;
        _sideRefs.Clear();
        Reset();
    }

    /// <summary>Forget all frames and the shake-protection history, the learnt drift too (a new run).
    /// The shadow calibration stays: it describes the model error, which does not change with the screws.</summary>
    public void Reset() { ClearWindow(); Stability.Reset(); }

    /// <summary>The user turned a screw: new measurement window, the shake protection forgets the field but keeps the
    /// learnt drift as its start value (<see cref="StabilityMonitor.Restart"/>).</summary>
    public void Restart() { ClearWindow(); Stability.Restart(); }

    /// <summary>Forget the frames only (new measurement window, e.g. phase 1 restarted).</summary>
    public void ClearWindow() => _frames.Clear();

    /// <summary>Automatic workflow at rest on one side (<see cref="CollimationWorkflow.KeepSides"/>): a full window drops
    /// frames of the side with more of them, so that the other side is not pushed out.</summary>
    public bool KeepSides { get; set; }

    /// <summary>Index of the frame that leaves the full window: the oldest one; with <see cref="KeepSides"/> the oldest
    /// one of the side with more frames.</summary>
    int Oldest() {
        if (!KeepSides) return 0;
        int a = _frames.Count(f => Math.Sign(f.Focus) == 1), b = _frames.Count(f => Math.Sign(f.Focus) == -1);
        return a == b ? 0 : Math.Max(0, _frames.FindIndex(f => Math.Sign(f.Focus) == (a > b ? 1 : -1)));
    }

    /// <summary>Hands the frame analysis' working memory back (about three frame-sized float arrays) when no frames are
    /// coming for a while, e.g. after a run stopped. The next frame allocates it again.</summary>
    public void ReleaseBuffers() => _buffers.Release();

    /// <summary>Frames in the window with donut samples on this side of focus (sign +1 or -1).</summary>
    public int AcceptedFrames(int sign) => _frames.Count(f => f.Samples.Count > 0 && Math.Sign(f.Focus) * FocusSign == sign);

    public double PixMM => Scope.Pixel * Scope.Bin * 1e-3;

    /// <param name="focusMM">focus of this frame (mm, + = extrafocal) as the caller sees it; with
    /// <see cref="ReadSide"/> only the starting assumption for the side</param>
    /// <param name="calibrationSide">Focus side (+1 / -1) the shadow calibration is made for, i.e. the side that will
    /// be kept for one-side measurements (automatic workflow: its home side). Null: the side of this frame.</param>
    /// <param name="timeS">start of the exposure (s, any steady clock), for the shake protection's drift limit; null: the
    /// frames are taken as <see cref="StabilityOptions.FrameSeconds"/> apart</param>
    public SessionResult AddFrame(float[] data, int width, int height, double focusMM, double exposureS, int? calibrationSide = null, double? timeS = null) {
        bool nearFocus = Math.Abs(focusMM) < NearFocusMM;
        var an = DonutAnalyzer.AnalyseFrame(data, width, height, buffers: _buffers);
        // ---- which side of focus: the caller's view (fc), corrected from the frame itself with ReadSide ----
        double fc = focusMM;
        bool sideChanged = false, sideUnclear = false;
        FocusSideReading reading = null;
        HoleSlope slope = nearFocus ? null : FieldFit.FitHoleSlope(FieldFit.DonutSamples(an, _frameNo, fc, PixMM), Scope);
        if (ReadSide && !nearFocus && _sideRefs.Count > 0) {
            var refs = _sideRefs.Select(r => (r.Slope, r.Side)).ToList();
            reading = slope == null ? null : FieldFit.ReadFocusSide(slope, refs, _parallax, Scope.Cc ? double.PositiveInfinity : 1.35);
            int callerSide = Math.Sign(fc) * FocusSign; // the side in the session's orientation
            if (reading?.Side is int sd && sd != 0) { if (sd != callerSide) { fc = -fc; sideChanged = true; } }
            // with a coma corrector the reading is reliable: undecided means refocusing is in progress. Without one
            // it often stays undecided (the coma term depends on the defocus): then the caller's side counts.
            else sideUnclear = Scope.Cc;
        }
        var res = new SessionResult {
            FrameNo = _frameNo + 1, Focus = fc, Stats = an.Stats, HRef = _j.RefH.ToArray(),
            SideChanged = sideChanged, SideUnclear = sideUnclear, SideReading = reading,
        };
        (res.TolC, res.TolT) = CollimationSolver.Tolerance(Scope, DesignSeeingArcsec);
        foreach (var d in an.Items) res.Donuts.Add(new DonutOverlay { X = d.Outer.Cx, Y = d.Outer.Cy, R = d.Outer.R, Ix = d.Inner.Cx, Iy = d.Inner.Cy, Ir = d.Inner.R });
        if (sideUnclear) {
            // refocusing in progress (or a frame that fits neither side): not used, the shake protection does not see
            // it either (it compares frames of one focus position)
            res.Stability = new StabilityResult(StabilityState.Settling, 0, Stability.Options.SettleFrames, null, "side", false, false);
        } else {
            // shake protection: drop frames while the telescope moves; restart when the field jumped. Keyed by the
            // caller's focus: it does not change when FocusSign flips.
            var stab = Stability.Update(new StabilityFrame(fc, FieldShift.FramePoints(an), an.Stats.EdgeSmear, 206265 * PixMM / Scope.F) { Time = timeS ?? double.NaN });
            if (stab.Reset) ClearWindow();
            double f = fc * FocusSign;
            var samples = nearFocus || !stab.Accept ? new List<DonutSample>() : FieldFit.DonutSamples(an, _frameNo, f, PixMM);
            if (stab.Accept) {
                _frames.Add((_frameNo, f, exposureS, samples, an.Stats));
                if (slope != null && samples.Count > 0) {
                    _sideRefs.Add((slope, Math.Sign(f)));
                    if (_sideRefs.Count > SideRefs) _sideRefs.RemoveAt(0);
                }
            }
            res.Stability = stab;
        }
        _frameNo++;
        while (_frames.Count > Window) _frames.RemoveAt(Oldest());
        res.WindowFrames = _frames.Count;
        Evaluate(res, calibrationSide);
        // the both-side fit shows that every frame carried the wrong side: turn the window round and fit again
        if (res.Orientation is double o && o < -0.5) {
            FocusSign = -FocusSign;
            for (int i = 0; i < _frames.Count; i++) {
                var fr = _frames[i];
                _frames[i] = (fr.Id, -fr.Focus, fr.Exp, fr.Samples.Select(x => x with { Side = -x.Side }).ToList(), fr.Stats);
            }
            for (int i = 0; i < _sideRefs.Count; i++) _sideRefs[i] = (_sideRefs[i].Slope, -_sideRefs[i].Side);
            Calibration = null; // made with the wrong sides
            Evaluate(res, calibrationSide);
            res.SidesSwapped = true;
        }
        res.FocusSign = FocusSign;
        // tips about the defocus: on the physical side (the user reads "move in / out"); their DefocusMM carries that
        // sign too, callers use its size
        double fPhys = fc * FocusSign;
        var recent = _frames.Where(x => x.Focus == fPhys).TakeLast(4).Select(x => new FrameRecord(x.Stats, x.Focus, x.Exp)).ToList();
        foreach (var lang in Langs) {
            res.TipsByLang[lang] = Advisor.Advise(recent, new AdvisorContext {
                N = Scope.F / Scope.D, PixMM = PixMM, SeeingFwhmPx = SeeingFwhmArcsec / (206265 * PixMM / Scope.F),
                FocusNow = fPhys, MeasMode = res.MeasMode, SysC = res.SysC, TolC = res.TolC, NearFocus = nearFocus,
                // like the JS session: the calibrated tip only when this one-side estimate used the calibration
                Calibrated = res.CalibrationUsed, CalErr = res.CalErr, Lang = lang,
            });
        }
        res.Tips = res.TipsFor(Lang);
        return res;
    }

    /// <summary>Fits the window (session orientation) and fills the measurement part of <paramref name="res"/>.</summary>
    void Evaluate(SessionResult res, int? calibrationSide) {
        res.MeasMode = null; res.C = res.EC = res.H = res.EH = res.T = res.ET = null; res.Estimate = null; res.Advice = null;
        res.CcComa = res.CcComaErr = res.FocusMeasured = null; res.SysC = 0; res.CalibrationUsed = false; res.Orientation = null;
        var all = _frames.SelectMany(f => f.Samples).ToList();
        var sides = _frames.Where(f => f.Samples.Count > 0).Select(f => Math.Sign(f.Focus)).Distinct().Count();
        if (all.Count <= 20) { res.Calibrated = Calibration != null; res.CalErr = Calibration?.Err; return; }
        var sf = FieldFit.FitSizeField(all, Scope);
        if (sf == null) { res.Calibrated = Calibration != null; res.CalErr = Calibration?.Err; return; }
        double k = _kC.XX; // −(donut coma constant): with a corrector the hole offset c0 = −k·C
        Estimate est = null;
        Vec2? c = null, ec = null, h = null, eh = null;
        Vec2 eT = sf.ET;
        if (sides == 2) {
            // both sides of focus: shadow and coma separate directly
            var hf = FieldFit.FitHoleField(all, Scope, radialComaOnly: Scope.Cc);
            if (hf != null) {
                res.MeasMode = "both";
                if (Scope.Cc) {
                    c = new Vec2(-hf.ComaOffset.X / _kC.XX, -hf.ComaOffset.Y / _kC.YY);
                    ec = new Vec2(hf.ComaOffsetErr.X / Math.Abs(_kC.XX), hf.ComaOffsetErr.Y / Math.Abs(_kC.YY));
                } else { c = hf.C; ec = hf.EC; }
                h = hf.H; eh = hf.EH;
                res.Orientation = FieldFit.FocusOrientation(hf.Parallax, _parallax);
                if (Scope.Cc && hf.ComaGradientErr.HasValue) { res.CcComa = hf.ComaGradient.XX / k; res.CcComaErr = hf.ComaGradientErr / Math.Abs(k); }
            }
        } else {
            var hf = FieldFit.FitHoleFieldOneSide(all, Scope, _parallax);
            if (hf != null) {
                res.CcComa = hf.RadialComa / k; res.CcComaErr = hf.RadialComaErr / Math.Abs(k);
                if (hf.Separable) {
                    // one side, two donut sizes: shadow (scales with the size) and coma (does not) separate
                    res.MeasMode = "two";
                    c = new Vec2(-hf.ComaOffset.Value.X / _kC.XX, -hf.ComaOffset.Value.Y / _kC.YY);
                    ec = new Vec2(hf.ComaOffsetErr.Value.X / Math.Abs(_kC.XX), hf.ComaOffsetErr.Value.Y / Math.Abs(_kC.YY));
                    h = hf.H; eh = hf.EH;
                } else {
                    res.MeasMode = "single";
                    // one side: T has a state-dependent systematic error (see OneSideTSys)
                    eT = eT.Map(e => Math.Sqrt(e * e + CollimationSolver.OneSideTSys * CollimationSolver.OneSideTSys));
                    // with a calibrated shadow reference (both sides measured earlier, same side and
                    // distance) instead of the bare model
                    var cal = Calibration != null && Math.Abs(hf.Side * hf.MeanDonutScale / Calibration.Sr - 1) < 0.15 ? Calibration : null;
                    est = cal != null
                        ? CollimationSolver.EstimateOneSide(_j, hf, _parallax, _kC, sf.T, eT, cal.Err, cal.HRef)
                        : CollimationSolver.EstimateOneSide(_j, hf, _parallax, _kC, sf.T, eT);
                    res.CalibrationUsed = cal != null;
                    c = est.C; ec = est.EC; res.SysC = est.SysC;
                }
            }
        }
        res.H = h?.ToArray(); res.EH = eh?.ToArray(); // kept even without a coma-free point (as in the JS session)
        if (c is Vec2 cv) {
            var et = eT.Map(e => Math.Max(e, 2e-5));
            res.Curv = sf.Curv;
            var corner = Math.Sqrt(Scope.Nx * (double)Scope.Nx + Scope.Ny * (double)Scope.Ny) / 2 * Scope.Pixel * 1e-3;
            res.CornerDefocusMM = sf.Curv * corner * corner;
            if (sf.Focus.Count > 0) res.FocusMeasured = sf.Focus[^1].Focus * FocusSign;
            if (!Scope.Cc) { res.CcComa = null; res.CcComaErr = null; }
            // error floors as in the JS meas object (0.01 mm, 0.03 mm, 2e-5 rad); the result carries the floored values
            var ecv = ec.Value.Map(e => Math.Max(e, 0.01));
            var ehv = eh?.Map(e => Math.Max(e, 0.03));
            var meas = new Measurement { C = cv, H = h, T = sf.T, EC = ecv, EH = ehv, ET = et };
            res.C = cv.ToArray(); res.EC = ecv.ToArray(); res.EH = ehv?.ToArray(); res.T = sf.T.ToArray(); res.ET = et.ToArray();
            est ??= CollimationSolver.Estimate(_j, meas, res.MeasMode == "both" && Mode == "full" ? "full" : "imaging");
            // both focus sides measured: calibrate the shadow reference for later one-side measurements
            // on the side that will be kept (automatic: the home side; manual: the current side)
            // not at rest: the sides are of different age then, and after an unnoticed slow turn the calibration would mix
            // two states
            if (res.MeasMode == "both" && !KeepSides) {
                int side = calibrationSide is int cs && cs != 0 ? Math.Sign(cs) * FocusSign : res.Focus * FocusSign < 0 ? -1 : 1;
                var one = _frames.Where(f => f.Samples.Count > 0 && Math.Sign(f.Focus) == side).SelectMany(f => f.Samples).ToList();
                var fo = one.Count > 20 ? FieldFit.FitHoleFieldOneSide(one, Scope, _parallax) : null;
                if (fo != null && !fo.Separable) Calibration = CollimationSolver.CalibrateOneSide(_j, CollimationSolver.Estimate(_j, meas, "imaging"), fo, _parallax, _kC);
            }
            res.Estimate = est;
            res.Advice = CollimationSolver.Correction(Scope, est.Est);
            var errAdv = CollimationSolver.Correction(Scope, est.Err);
            for (int i = 0; i < res.Advice.Primary.Count; i++) res.Advice.Primary[i].ErrDeg = Math.Abs(errAdv.Primary[i].Deg);
            for (int i = 0; i < res.Advice.Secondary.Count; i++) res.Advice.Secondary[i].ErrDeg = Math.Abs(errAdv.Secondary[i].Deg);
        }
        res.Calibrated = Calibration != null;
        res.CalErr = Calibration?.Err;
    }
}
