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

/// <summary>Not thread-safe: call AddFrame / Reset / ClearWindow / SetScope from one thread at a time.</summary>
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

    ModelJacobian _j; double[] _kC, _g;
    /// <summary>Hole slopes of recent used frames with their side (session orientation): references for ReadSide.
    /// They survive a window restart: a turned screw moves the shadow as a whole, not its parallax.</summary>
    readonly List<(HoleSlope Slope, int Sigma)> _sideRefs = new();
    const int SideRefs = 8;
    readonly List<(int Id, double Focus, double Exp, List<DonutSample> Samples, FrameStats Stats)> _frames = new();
    int _frameNo;

    public CollimationSession(ScopeConfig scope) { SetScope(scope); }

    /// <summary>Recomputes the optical model (Jacobian ~1 s). Call when telescope/camera settings change.
    /// Drops the frames and the shadow calibration (the model changed).</summary>
    public void SetScope(ScopeConfig scope) {
        Scope = scope;
        _j = CollimationSolver.Jacobian(scope);
        _kC = CollimationSolver.DonutComaK(scope);
        _g = FieldFit.TheoryG(scope);
        Calibration = null;
        FocusSign = 1;
        _sideRefs.Clear();
        Reset();
    }

    /// <summary>Forget all frames and the shake-protection history, e.g. after the user turned a screw.
    /// The shadow calibration stays: it describes the model error, which does not change with the screws.</summary>
    public void Reset() { ClearWindow(); Stability.Reset(); }

    /// <summary>Forget the frames only (new measurement window, e.g. phase 1 restarted).</summary>
    public void ClearWindow() => _frames.Clear();

    /// <summary>Frames in the window with donut samples on this side of focus (sign +1 or -1).</summary>
    public int AcceptedFrames(int sign) => _frames.Count(f => f.Samples.Count > 0 && Math.Sign(f.Focus) * FocusSign == sign);

    public double PixMM => Scope.Pixel * Scope.Bin * 1e-3;

    /// <param name="focusMM">focus of this frame (mm, + = extrafocal) as the caller sees it; with
    /// <see cref="ReadSide"/> only the starting assumption for the side</param>
    /// <param name="calibrationSide">Focus side (+1 / -1) the shadow calibration is made for, i.e. the side that will
    /// be kept for one-side measurements (automatic workflow: its home side). Null: the side of this frame.</param>
    public SessionResult AddFrame(float[] data, int width, int height, double focusMM, double exposureS, int? calibrationSide = null) {
        bool nearFocus = Math.Abs(focusMM) < NearFocusMM;
        var an = DonutAnalyzer.AnalyseFrame(data, width, height);
        // ---- which side of focus: the caller's view (fc), corrected from the frame itself with ReadSide ----
        double fc = focusMM;
        bool sideChanged = false, sideUnclear = false;
        FocusSideReading reading = null;
        HoleSlope slope = nearFocus ? null : FieldFit.FitHoleSlope(FieldFit.DonutSamples(an, _frameNo, fc, PixMM), Scope);
        if (ReadSide && !nearFocus && _sideRefs.Count > 0) {
            var refs = _sideRefs.Select(r => (r.Slope, r.Sigma)).ToList();
            reading = slope == null ? null : FieldFit.ReadFocusSide(slope, refs, _g, Scope.Cc ? double.PositiveInfinity : 1.35);
            int callerSide = Math.Sign(fc) * FocusSign; // the side in the session's orientation
            if (reading?.Side is int sd && sd != 0) { if (sd != callerSide) { fc = -fc; sideChanged = true; } }
            // with a coma corrector the reading is reliable: undecided means refocusing is in progress. Without one
            // it often stays undecided (the coma term depends on the defocus): then the caller's side counts.
            else sideUnclear = Scope.Cc;
        }
        var res = new SessionResult {
            FrameNo = _frameNo + 1, Focus = fc, Stats = an.Stats, HRef = _j.RefH,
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
            var stab = Stability.Update(new StabilityFrame(fc, FieldShift.FramePoints(an), an.Stats.EdgeSmear, 206265 * PixMM / Scope.F));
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
        while (_frames.Count > Window) _frames.RemoveAt(0);
        res.WindowFrames = _frames.Count;
        Evaluate(res, calibrationSide);
        // the both-side fit shows that every frame carried the wrong side: turn the window round and fit again
        if (res.Orientation is double o && o < -0.5) {
            FocusSign = -FocusSign;
            for (int i = 0; i < _frames.Count; i++) {
                var fr = _frames[i];
                _frames[i] = (fr.Id, -fr.Focus, fr.Exp, fr.Samples.Select(x => x with { Sigma = -x.Sigma }).ToList(), fr.Stats);
            }
            for (int i = 0; i < _sideRefs.Count; i++) _sideRefs[i] = (_sideRefs[i].Slope, -_sideRefs[i].Sigma);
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
        if (all.Count > 20) {
            var sf = FieldFit.FitSizeField(all, Scope);
            if (sf != null) {
                Estimate est = null;
                double[] eT = sf.ET;
                if (sides == 2) {
                    var hf = FieldFit.FitHoleField(all, Scope, isoK: Scope.Cc);
                    if (hf != null) {
                        res.MeasMode = "both";
                        res.C = Scope.Cc ? new[] { -hf.C0[0] / _kC[0], -hf.C0[1] / _kC[3] } : hf.C;
                        res.EC = Scope.Cc ? new[] { hf.EC0[0] / Math.Abs(_kC[0]), hf.EC0[1] / Math.Abs(_kC[3]) } : hf.EC;
                        res.H = hf.H; res.EH = hf.EH;
                        res.Orientation = FieldFit.FocusOrientation(hf.G, _g);
                        if (Scope.Cc && hf.EK.HasValue) { res.CcComa = hf.K[0] / _kC[0]; res.CcComaErr = hf.EK / Math.Abs(_kC[0]); }
                    }
                } else {
                    var hf = FieldFit.FitHoleFieldOneSide(all, Scope, _g);
                    if (hf != null) {
                        res.CcComa = hf.KIso / _kC[0]; res.CcComaErr = hf.EK / Math.Abs(_kC[0]);
                        if (hf.Separable) {
                            res.MeasMode = "two";
                            res.C = new[] { -hf.C0[0] / _kC[0], -hf.C0[1] / _kC[3] };
                            res.EC = new[] { hf.EC0[0] / Math.Abs(_kC[0]), hf.EC0[1] / Math.Abs(_kC[3]) };
                            res.H = hf.H; res.EH = hf.EH;
                        } else {
                            res.MeasMode = "single";
                            // one side: T has a state-dependent systematic error (see OneSideTSys)
                            eT = eT.Select(e => Math.Sqrt(e * e + CollimationSolver.OneSideTSys * CollimationSolver.OneSideTSys)).ToArray();
                            // with a calibrated shadow reference (both sides measured earlier, same side and
                            // distance) instead of the bare model
                            var cal = Calibration != null && Math.Abs(hf.Sigma * hf.RhoBar / Calibration.Sr - 1) < 0.15 ? Calibration : null;
                            est = cal != null
                                ? CollimationSolver.EstimateOneSide(_j, hf, _g, _kC, sf.T, eT, cal.Err, cal.HRef)
                                : CollimationSolver.EstimateOneSide(_j, hf, _g, _kC, sf.T, eT);
                            res.CalibrationUsed = cal != null;
                            res.C = est.C; res.EC = est.EC; res.SysC = est.SysC;
                        }
                    }
                }
                if (res.C != null) {
                    res.T = sf.T; res.ET = eT.Select(e => Math.Max(e, 2e-5)).ToArray(); res.Curv = sf.Curv;
                    var corner = Math.Sqrt(Scope.Nx * (double)Scope.Nx + Scope.Ny * (double)Scope.Ny) / 2 * Scope.Pixel * 1e-3;
                    res.CornerDefocusMM = sf.Curv * corner * corner;
                    if (sf.Focus.Count > 0) res.FocusMeasured = sf.Focus[^1].Focus * FocusSign;
                    if (!Scope.Cc) { res.CcComa = null; res.CcComaErr = null; }
                    // error floors as in the JS meas object (0.01 mm, 0.03 mm, 2e-5 rad); the result carries the floored values
                    res.EC = res.EC.Select(e => Math.Max(e, 0.01)).ToArray();
                    res.EH = res.EH?.Select(e => Math.Max(e, 0.03)).ToArray();
                    var meas = new Measurement { C = res.C, H = res.H, T = res.T, EC = res.EC, EH = res.EH, ET = res.ET };
                    est ??= CollimationSolver.Estimate(_j, meas, res.MeasMode == "both" && Mode == "full" ? "full" : "imaging");
                    // both focus sides measured: calibrate the shadow reference for later one-side measurements
                    // on the side that will be kept (automatic: the home side; manual: the current side)
                    if (res.MeasMode == "both") {
                        int side = calibrationSide is int cs && cs != 0 ? Math.Sign(cs) * FocusSign : res.Focus * FocusSign < 0 ? -1 : 1;
                        var one = _frames.Where(f => f.Samples.Count > 0 && Math.Sign(f.Focus) == side).SelectMany(f => f.Samples).ToList();
                        var fo = one.Count > 20 ? FieldFit.FitHoleFieldOneSide(one, Scope, _g) : null;
                        if (fo != null && !fo.Separable) Calibration = CollimationSolver.CalibrateOneSide(_j, CollimationSolver.Estimate(_j, meas, "imaging"), fo, _g, _kC);
                    }
                    res.Estimate = est;
                    res.Advice = CollimationSolver.Correction(Scope, est.Est);
                    var errAdv = CollimationSolver.Correction(Scope, est.Err);
                    for (int i = 0; i < res.Advice.Primary.Count; i++) res.Advice.Primary[i].ErrDeg = Math.Abs(errAdv.Primary[i].Deg);
                    for (int i = 0; i < res.Advice.Secondary.Count; i++) res.Advice.Secondary[i].ErrDeg = Math.Abs(errAdv.Secondary[i].Deg);
                }
            }
        }
        res.Calibrated = Calibration != null;
        res.CalErr = Calibration?.Err;
    }
}
