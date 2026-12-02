// Measurement session: frames in, collimation result out. Shared by the web demo, the experiments
// and the fixture export; the C# port (nina/src/CollimationNewt.Core/CollimationSession.cs)
// mirrors it.
//   measure()            one window of donut samples -> measurement mode, C, H, T, estimate, screw turns
//   CollimationSession   rolling window of frames + shake protection + shadow calibration
import { Newtonian } from './optics.js';
import { donutSamples, fitHoleField, fitSizeField, fitHoleFieldOneSide, theoryG } from './fieldfit.js';
import { jacobian, estimate, estimateOneSide, correction, donutComaK, calibrateOneSide, ONE_SIDE_T_SYS } from './solver.js';
import { StabilityMonitor, framePoints } from './stability.js';

/** Model quantities that only depend on the telescope description. */
export function makeModel(sc) {
  return { sc, scope: new Newtonian(sc), J: jacobian(sc), kC: donutComaK(sc), parallax: theoryG(sc) };
}

/**
 * Collimation result from the donut samples of a window of frames.
 * The measurement mode follows from the samples: 'both' focus sides, one side at 'two'
 * distances, or one side at a 'single' distance (needs the shadow reference: the model's, or
 * a calibration from an earlier both-side measurement on this side and distance).
 * opts: {radialComaOnly (default: sc.cc), holeFit (fitHoleField options, overrides radialComaOnly), estMode: 'imaging' | 'full', calib}
 * Returns null while there are too few samples.
 */
export function measure(samples, model, opts = {}) {
  const { sc, scope, J, kC, parallax } = model;
  const radialComaOnly = opts.radialComaOnly ?? sc.cc;
  if (samples.length <= 20) return null;
  const sides = new Set(samples.map((s) => Math.sign(s.side)));
  const sf = fitSizeField(samples, scope);
  if (!sf) return null;
  let measMode = null, C = null, eC = null, H = null, eH = null, ccComa = null, ccComaErr = null, sysC = 0, est = null, calibrated = false;
  if (sides.size === 2) {
    const hf = fitHoleField(samples, scope, opts.holeFit ?? (radialComaOnly ? { radialComaOnly: true } : {}));
    if (!hf) return null;
    measMode = 'both';
    C = sc.cc ? [-hf.comaOffset[0] / kC[0], -hf.comaOffset[1] / kC[3]] : hf.C;
    eC = sc.cc ? [hf.eComaOffset[0] / Math.abs(kC[0]), hf.eComaOffset[1] / Math.abs(kC[3])] : hf.eC;
    H = hf.H; eH = hf.eH;
    if (sc.cc && radialComaOnly) { ccComa = hf.comaGradient[0] / kC[0]; ccComaErr = hf.eComaGradient / Math.abs(kC[0]); }
  } else {
    const hf = fitHoleFieldOneSide(samples, scope, parallax);
    if (!hf) return null;
    ccComa = hf.radialComa / kC[0]; ccComaErr = hf.eRadialComa / Math.abs(kC[0]);
    if (hf.separable) {
      measMode = 'two';
      C = [-hf.comaOffset[0] / kC[0], -hf.comaOffset[1] / kC[3]];
      eC = [hf.eComaOffset[0] / Math.abs(kC[0]), hf.eComaOffset[1] / Math.abs(kC[3])];
      H = hf.H; eH = hf.eH;
    } else {
      measMode = 'single';
      sf.eT = sf.eT.map((e) => Math.hypot(e, ONE_SIDE_T_SYS)); // see ONE_SIDE_T_SYS
      // calibrated shadow reference if it was taken on this side and distance
      const cal = opts.calib && Math.abs(hf.side * hf.meanDonutScale / opts.calib.sr - 1) < 0.15 ? opts.calib : null;
      est = cal ? estimateOneSide(J, hf, parallax, kC, sf.T, sf.eT, cal.err, cal.hRef) : estimateOneSide(J, hf, parallax, kC, sf.T, sf.eT);
      C = est.C; eC = est.eC; sysC = est.sysC; calibrated = !!cal;
    }
  }
  const rCorner = Math.hypot(sc.nx, sc.ny) / 2 * sc.pixel * 1e-3;
  const meas = {
    C, H, T: sf.T, eC: eC.map((e) => Math.max(e, 0.01)), eH: eH ? eH.map((e) => Math.max(e, 0.03)) : null,
    eT: sf.eT.map((e) => Math.max(e, 2e-5)), curv: sf.curv, n: samples.length,
    ccComa: sc.cc ? ccComa : null, ccComaErr: sc.cc ? ccComaErr : null, sysC, calibrated,
    cornerDefocus: sf.curv * rCorner * rCorner,
    // actual distance from focus at the sensor centre, from the donut sizes of the latest frame
    focusMeasured: sf.focus.length ? sf.focus[sf.focus.length - 1].focus : null,
  };
  if (!est) est = estimate(J, meas, measMode === 'both' && opts.estMode === 'full' ? 'full' : 'imaging');
  const advice = correction(sc, est.est);
  const errAdv = correction(sc, est.err);
  advice.primary.forEach((s, i) => { s.errDeg = Math.abs(errAdv.primary[i].deg); });
  advice.secondary.forEach((s, i) => { s.errDeg = Math.abs(errAdv.secondary[i].deg); });
  return { measMode, meas, est, advice };
}

/**
 * Shadow calibration from a both-side window, for later one-side measurements on `side`
 * (frames: [{focus, samples}]). Null if that side has too few samples.
 */
export function calibrate(frames, meas, model, side) {
  const one = frames.filter((f) => f.samples.length && Math.sign(f.focus) === side).flatMap((f) => f.samples);
  const fo = one.length > 20 ? fitHoleFieldOneSide(one, model.scope, model.parallax) : null;
  return fo && !fo.separable ? calibrateOneSide(model.J, estimate(model.J, meas, 'imaging'), fo, model.parallax, model.kC) : null;
}

export class CollimationSession {
  /** sc: telescope description; opts: {window (frames), estMode, stability (StabilityMonitor options)} */
  constructor(sc, opts = {}) {
    this.o = { window: 20, estMode: 'imaging', ...opts };
    this.stability = new StabilityMonitor(opts.stability);
    this.keepSides = false; // automatic workflow at rest on one side: see _oldest()
    this.setScope(sc);
  }

  setScope(sc) {
    this.model = makeModel(sc);
    this.calib = null; // the model changed
    this.reset();
  }

  /** New screw positions (they do not change the optics, only the screw turns). */
  setScrews(sc) {
    this.model = { ...this.model, sc: { ...this.model.sc, primaryScrews: sc.primaryScrews, secondaryScrews: sc.secondaryScrews } };
  }

  /** Restart the measurement window (after a screw turn). withStability: forget the field too. */
  reset(withStability = false) {
    this.frames = [];
    if (withStability) this.stability.reset();
  }

  /** The user turned a screw: new window, the shake protection forgets the field but keeps the learnt drift as its
   *  start value (StabilityMonitor.restart). */
  restart() {
    this.frames = [];
    this.stability.restart();
  }

  /** Index of the frame that leaves the full window: the oldest one; with keepSides the oldest one of the side with
   *  more frames, so that frames taken on one side only (the focuser at rest) do not push the other side out. */
  _oldest() {
    if (!this.keepSides) return 0;
    const n = (s) => this.frames.filter((f) => Math.sign(f.focus) === s).length, a = n(1), b = n(-1);
    return a === b ? 0 : Math.max(0, this.frames.findIndex((f) => Math.sign(f.focus) === (a > b ? 1 : -1)));
  }

  /** Frames of the window on one focus side (sgn = +1 / -1) that carry samples. */
  count(sgn) { return this.frames.filter((f) => f.samples.length && Math.sign(f.focus) === sgn).length; }

  /** Recent frame statistics at one focuser position (for the measurement assistant). */
  statsAt(focus, n = 4) { return this.frames.filter((f) => f.focus === focus).slice(-n).map((f) => f.stats); }

  /**
   * Add one analysed frame. info: {id, focus (mm, + = extrafocal), exp (s), pixMM, calSide, time}
   * time: start of the exposure (s, any steady clock), for the shake protection's drift limit; optional.
   * calSide: focus side that later one-side measurements will use (default: this frame's side).
   */
  addFrame(an, info) {
    const { sc } = this.model;
    const nearFocus = Math.abs(info.focus) < 0.3;
    const stab = this.stability.update({
      focus: info.focus, points: framePoints(an), smear: an.stats.edgeSmear, arcsecPerPx: 206265 * info.pixMM / sc.f, time: info.time,
    });
    if (stab.reset) this.reset();
    const samples = nearFocus || !stab.accept ? [] : donutSamples(an, { id: info.id, focus: info.focus }, { pixMM: info.pixMM });
    if (stab.accept) this.frames.push({ id: info.id, focus: info.focus, samples, stats: { ...an.stats, focus: info.focus, exp: info.exp } });
    while (this.frames.length > this.o.window) this.frames.splice(this._oldest(), 1);
    const res = measure(this.frames.flatMap((f) => f.samples), this.model, { estMode: this.o.estMode, calib: this.calib });
    // both focus sides measured: calibrate the shadow reference for later one-side measurements. Not at rest: the sides
    // are of different age then, and after an unnoticed slow turn the calibration would mix two states
    if (res?.measMode === 'both' && !this.keepSides) {
      const cal = calibrate(this.frames, res.meas, this.model, info.calSide ?? (Math.sign(info.focus) || 1));
      if (cal) this.calib = cal;
    }
    return {
      accepted: stab.accept, stability: stab, nearFocus, donuts: an.items.length,
      measMode: res?.measMode ?? null, meas: res?.meas ?? null, est: res?.est ?? null, advice: res?.advice ?? null,
      calibrated: !!this.calib, calErr: this.calib?.err ?? null,
    };
  }
}
