// Live engine for the web demo: a simulated telescope and camera (core/render.js,
// core/turbulence.js) feeding the real measurement (core/session.js) and the automatic
// workflow (core/workflow.js). Runs in a Web Worker (worker.js) or on the main thread.
import { Newtonian, DEFAULT_SCOPE, FAST_SCOPE, solve } from './core/optics.js';
import { Renderer, makeStarField } from './core/render.js';
import { ScreenAtmosphere } from './core/turbulence.js';
import { advise } from './core/advisor.js';
import { analyseFrame } from './core/analysis.js';
import { CollimationSession } from './core/session.js';
import { Workflow } from './core/workflow.js';
import { RNG } from './core/random.js';

// Default misalignment for the demo: at f/3.75 the coma-free point sits ~0.58 mm off the sensor
// centre (about 3x the tolerance) and the focal plane is tilted by ~1.1 mrad (about 1.8x).
const TRUTH_START = { pTiltX: 0.45e-3, pTiltY: 0.4e-3, sTiltX: 0.7e-3, sTiltY: -0.6e-3, camTiltY: 0.1e-3, camTiltZ: -0.06e-3 };

export const SCOPES = {
  f5: { ...DEFAULT_SCOPE, bin: 3 },
  f375: { ...DEFAULT_SCOPE, ...FAST_SCOPE, bin: 3 },
};
// physical seeing presets (phase screens): seeing ["], ground wind [m/s], tube seeing r0 [m]
export const SEEING = {
  wind: { seeing: 2.0, wind: 3, tubeR0: Infinity },
  calm: { seeing: 2.0, wind: 0.7, tubeR0: Infinity },
  tube: { seeing: 2.0, wind: 0.7, tubeR0: 0.35 },
  good: { seeing: 1.5, wind: 3, tubeR0: Infinity },
  poor: { seeing: 3.5, wind: 5, tubeR0: Infinity },
};
const OVERHEAD = 1.5; // s per frame: download + focuser move
// live view in the magnifier: short exposures at the camera's native resolution (bin 1), where
// the seeing shows as it does in a real live view: the measurement frames are binned 3x for speed
// (3.1"/px at f/3.75), so their donuts move and deform by only a fifth of a pixel.
const LIVE = { exp: 0.1, steps: 2, dtMs: 100, rays: 14000, min: 8, max: 16 };
const now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());

// the three screws at deg, deg + 120, deg + 240 (0 deg = towards the focuser)
const rotateScrews = (scr, deg) => ({ ...scr, angles: [0, 120, 240].map((a) => (((deg + a) % 360) + 360) % 360) });

export class SimEngine {
  constructor(opts = {}) {
    this.scopeKey = opts.scopeKey ?? 'f375';
    this.sc = { ...SCOPES[this.scopeKey], cc: true, ccBackfocusErr: opts.backfocus ?? 0 };
    this.focusPos = opts.focus ?? 2.0; // simulated focuser: mm from best focus, + = extrafocal (outwards)
    this.exp = opts.exp ?? 2;
    this.seeing = opts.seeing ?? 'wind';
    this.mode = opts.mode ?? 'imaging';
    this.truth = { ...TRUTH_START, ...(opts.truth ?? {}) };
    this.lang = opts.lang ?? 'de';
    this.screwAngles = { primary: this.sc.primaryScrews.angles[0], secondary: this.sc.secondaryScrews.angles[0] };
    // 'auto': phase 1 alternates intra/extra with the focuser, phase 2 stays at one position
    this.workflow = new Workflow(opts.workflow ?? 'auto');
    // simulation only: the real telescope differs from the model the analysis uses
    // (e.g. { secOffset: 1 } = secondary offset 1 mm larger than assumed); seed: other sky/air
    this.modelError = opts.modelError ?? {};
    this.seed = opts.seed ?? 0;
    this.rng = new RNG(4242 + this.seed);
    this.frameNo = 0;
    this.turnNo = 0; // counts changes of the mirrors (screw turns, new misalignment) for the UI history
    this.session = new CollimationSession(this.sc, { window: opts.window ?? 20, estMode: this.mode });
    this._buildOptics();
    this._buildAtmosphere();
    this.workflow.start(this.focusPos);
  }

  _buildOptics(newStars = false) {
    this.session.setScope(this.sc); // new model: window and shadow calibration start over
    const ref = new Newtonian(this.sc);
    if (!this.stars || newStars) this.stars = makeStarField(ref, 17 + this.seed, { n: 80, magMin: 6.5, magMax: 11.5, minSepPx: 30 });
    this._buildRenderers();
  }

  _buildRenderers() {
    this.real = new Newtonian({ ...this.sc, ...this.modelError }, this.truth); // the simulated telescope
    this.renderers = new Map(); // one per focuser position (ray traces are cached inside)
    this.liveRenderers = new Map();
    this.truthObs = this.real.truth();
  }

  _renderer(focus) {
    const key = focus.toFixed(2);
    if (!this.renderers.has(key)) {
      if (this.renderers.size > 12) this.renderers.delete(this.renderers.keys().next().value);
      this.renderers.set(key, new Renderer(this.real.clone({ focus }), { rays: 4000, raysFocus: 1500 }));
    }
    return this.renderers.get(key);
  }

  // same telescope, sensor read out at LIVE.zoom x the resolution (for the magnifier)
  _liveRenderer(focus) {
    const key = focus.toFixed(2);
    if (!this.liveRenderers.has(key)) {
      if (this.liveRenderers.size > 4) this.liveRenderers.delete(this.liveRenderers.keys().next().value);
      const sc = { ...this.sc, ...this.modelError, bin: 1 };
      this.liveRenderers.set(key, new Renderer(new Newtonian(sc, { ...this.truth, focus }), { rays: LIVE.rays, raysFocus: 1500 }));
    }
    return this.liveRenderers.get(key);
  }

  _buildAtmosphere() {
    const p = SEEING[this.seeing];
    this.atm = new ScreenAtmosphere({
      seeing: p.seeing, expTime: this.exp, tubeR0: p.tubeR0, steps: Math.round(Math.min(32, Math.max(10, 8 * this.exp))),
      layers: [{ h: 0, frac: 0.6, v: p.wind, dir: 0.4, delta: 0.02, fine: true }, { h: 8000, frac: 0.4, v: 20, dir: 1.9, delta: 0.04 }],
    }, 99 + this.frameNo + 7919 * this.seed);
  }

  reset(withStability = false) { this.session.reset(withStability); this.workflow.turned(); }

  // Imaging tolerances for a design seeing of 2": the aberration may blur a star by at most
  // a third of the seeing FWHM. Coma with corrector: tangential length 3C/(16N^2);
  // tilt: corner defocus T*r_corner gives a blur of T*r_corner/N.
  tolerance(designSeeing = 2) {
    const N = this.sc.f / this.sc.D;
    const blur = designSeeing / 206265 * this.sc.f / 3; // mm
    const rCorner = Math.hypot(this.sc.nx, this.sc.ny) / 2 * this.sc.pixel * 1e-3;
    return { C: blur * 16 * N * N / 3, T: blur * N / rCorner, seeing: designSeeing };
  }

  set(cfg) {
    let optics = false, atmo = false;
    if (cfg.seeing && cfg.seeing !== this.seeing) { this.seeing = cfg.seeing; atmo = true; }
    if (cfg.exp && cfg.exp !== this.exp) { this.exp = cfg.exp; atmo = true; }
    if (cfg.cc !== undefined && cfg.cc !== this.sc.cc) { this.sc = { ...this.sc, cc: cfg.cc }; optics = true; }
    if (cfg.backfocus !== undefined && cfg.backfocus !== this.sc.ccBackfocusErr) { this.sc = { ...this.sc, ccBackfocusErr: cfg.backfocus }; optics = true; }
    if (cfg.scopeKey && cfg.scopeKey !== this.scopeKey) {
      this.scopeKey = cfg.scopeKey;
      this.sc = { ...SCOPES[cfg.scopeKey], cc: this.sc.cc, ccBackfocusErr: this.sc.ccBackfocusErr };
      this._buildOptics(true); this.reset(true);
    }
    // focuser: absolute position or relative move; earlier frames stay valid (the model knows R per donut)
    if (cfg.focus !== undefined) this.focusPos = Math.round(cfg.focus * 100) / 100;
    if (cfg.focusMove) this.focusPos = Math.round((this.focusPos + cfg.focusMove) * 100) / 100;
    if (cfg.defocusMM) {
      this.focusPos = Math.round((this.focusPos < 0 ? -1 : 1) * cfg.defocusMM * 100) / 100;
      // automatic workflow: a new distance means a new measurement (phase 1 again)
      if (this.workflow.mode === 'auto') { this.workflow.start(this.workflow.home * cfg.defocusMM); this.reset(); }
    }
    if (cfg.mode) { this.mode = cfg.mode; this.session.o.estMode = cfg.mode; }
    if (cfg.lang) this.lang = cfg.lang === 'en' ? 'en' : 'de';
    if (cfg.workflow && cfg.workflow !== this.workflow.mode) { this.workflow.setMode(cfg.workflow, this.focusPos); this.reset(); }
    if (cfg.remeasure) { this.workflow.restart(); this.reset(); }
    for (const [k, m] of [['primaryScrewAngle', 'primary'], ['secondaryScrewAngle', 'secondary']]) {
      if (cfg[k] === undefined || !Number.isFinite(+cfg[k]) || +cfg[k] === this.screwAngles[m]) continue;
      this.screwAngles[m] = +cfg[k];
      const key = m + 'Screws';
      this.sc = { ...this.sc, [key]: rotateScrews(this.sc[key], +cfg[k]) };
      this.session.setScrews(this.sc);
      this.lastAdvice = null; // screw labels and turns refer to the old positions
    }
    // simulator changes (not a hand on the telescope): restart without the shake protection
    if (cfg.truth) { this.truth = { ...this.truth, ...cfg.truth }; this.turnNo++; this._buildRenderers(); this.reset(true); }
    if (cfg.randomize) {
      const u = (a) => this.rng.uniform(-a, a) * 1e-3;
      this.truth = { pTiltX: u(0.9), pTiltY: u(0.9), sTiltX: u(1.4), sTiltY: u(1.4), camTiltY: u(0.25), camTiltZ: u(0.25) };
      this.turnNo++;
      this._buildRenderers(); this.reset(true);
    }
    if (atmo) { this._buildAtmosphere(); this.reset(); }
    if (optics) { this._buildOptics(); this.reset(); }
    if (cfg.resetMeasurement) this.reset(true);
  }

  // Turn one screw by `deg` degrees (positive = that point of the mirror/holder moves towards the sky).
  // The hand on the telescope shakes the image; the measurement is NOT reset here: like with a
  // real telescope, the shake protection has to notice the moved field by itself.
  turnScrew(mirror, idx, deg, kick = true) {
    const scr = mirror === 'primary' ? this.sc.primaryScrews : this.sc.secondaryScrews;
    const dz = scr.angles.map((_, i) => (i === idx ? deg / 360 * scr.pitch : 0));
    // plane through the three screw tips: dz_i = ax*y_i - ay*x_i + p
    const rows = scr.angles.map((a) => { const r = a * Math.PI / 180; return [scr.radius * Math.sin(r), -scr.radius * Math.cos(r), 1]; });
    const [ax, ay] = solve(rows, dz);
    if (mirror === 'primary') { this.truth.pTiltX += ax; this.truth.pTiltY += ay; }
    else { this.truth.sTiltX += ax; this.truth.sTiltY += ay; }
    this.turnNo++;
    this._buildRenderers();
    if (kick) this.atm.kick();
  }

  // Apply the current recommendation, with a human error of `err` (fraction)
  applyAdvice(err = 0.2) {
    const adv = this.lastAdvice;
    if (!adv) return;
    for (const m of ['primary', 'secondary']) adv[m].forEach((s, i) => this.turnScrew(m, i, s.deg * (1 + err * this.rng.gauss()), false));
    this.atm.kick({ dur: 6 }); // six screws take a while
  }

  step() {
    const t0 = now();
    const cycleMs = this._lastStep ? t0 - this._lastStep : 1000;
    this._lastStep = t0;
    const focus = this.focusPos = this.workflow.nextFocus(this.session, this.focusPos);
    const r = this._renderer(focus);
    this.atm.next(this.exp + OVERHEAD);
    // scintillation averages to ~2 % in 2 s: left out of the measurement frames for speed
    const fr = r.render(this.stars, this.atm, { seed: 1000 + this.frameNo, expTime: this.exp, focusMode: Math.abs(focus) < 0.05, scintillation: false });
    const an = analyseFrame(fr);
    const m = this.session.addFrame(an, {
      id: this.frameNo, focus, exp: this.exp, pixMM: r.scope.pixMM, time: this.atm.t,
      calSide: this.workflow.mode === 'auto' ? this.workflow.home : undefined,
    });
    const tol = this.tolerance();
    this.workflow.update(this.session, m, focus, tol);
    this.session.keepSides = this.workflow.keepSides;
    this.frameNo++;
    const { measMode, meas, est, advice, nearFocus, stability: stab } = m;
    if (advice) this.lastAdvice = advice;
    // downsampled preview
    const F = Math.max(1, Math.ceil(fr.W / 760));
    const pw = Math.floor(fr.W / F), ph = Math.floor(fr.H / F);
    const prev = new Float32Array(pw * ph);
    for (let y = 0; y < ph; y++) for (let x = 0; x < pw; x++) {
      let s = 0;
      for (let j = 0; j < F; j++) for (let i = 0; i < F; i++) s += fr.data[(y * F + j) * fr.W + x * F + i];
      prev[y * pw + x] = s / (F * F);
    }
    const sorted = Array.from(prev.filter((_, i) => i % 7 === 0)).sort((a, b) => a - b);
    const lo = sorted[Math.floor(sorted.length * 0.4)], hi = sorted[Math.floor(sorted.length * 0.998)];
    const img = new Uint8ClampedArray(pw * ph);
    for (let i = 0; i < pw * ph; i++) img[i] = 255 * Math.pow(Math.max(0, Math.min(1, (prev[i] - lo) / (hi - lo))), 0.6);
    // magnifier stamps: donuts closest to the centre and the four quadrants
    // keys: c = centre, tl/tr/bl/br = corners (the UI translates them)
    const targets = [[0.5, 0.5, 'c'], [0.2, 0.2, 'tl'], [0.8, 0.2, 'tr'], [0.2, 0.8, 'bl'], [0.8, 0.8, 'br']];
    const S = 76, used = new Set();
    const stamps = targets.map(([tx, ty, name]) => {
      let best = null, bd = Infinity;
      for (const d of an.items) {
        if (used.has(d)) continue;
        const dd = Math.hypot(d.outer.cx - tx * fr.W, d.outer.cy - ty * fr.H);
        if (dd < bd) { bd = dd; best = d; }
      }
      if (!best) return null;
      used.add(best);
      const x0 = Math.round(best.outer.cx - S / 2), y0 = Math.round(best.outer.cy - S / 2);
      const buf = new Float32Array(S * S);
      for (let y = 0; y < S; y++) for (let x = 0; x < S; x++) {
        const X = x0 + x, Y = y0 + y;
        buf[y * S + x] = X >= 0 && Y >= 0 && X < fr.W && Y < fr.H ? fr.data[Y * fr.W + X] : 0;
      }
      const srt = Array.from(buf).sort((a, b) => a - b);
      const lo2 = srt[Math.floor(S * S * 0.1)], hi2 = srt[Math.floor(S * S * 0.995)];
      const data = new Uint8ClampedArray(S * S);
      for (let i = 0; i < S * S; i++) data[i] = 255 * Math.max(0, Math.min(1, (buf[i] - lo2) / (hi2 - lo2)));
      return { name, fx: best.outer.cx / fr.W, fy: best.outer.cy / fr.H, S, x0, y0, data, ox: best.outer.cx - x0, oy: best.outer.cy - y0, R: best.outer.R, ix: best.inner.cx - x0, iy: best.inner.cy - y0, r: best.inner.R };
    }).filter(Boolean);
    const donuts = an.items.map((d) => ({ x: d.outer.cx / F, y: d.outer.cy / F, R: d.outer.R / F, ix: d.inner.cx / F, iy: d.inner.cy / F, r: d.inner.R / F }));
    const live = nearFocus || !stamps.length ? null : this._live(focus, stamps, fr, cycleMs);
    const res = {
      frameNo: this.frameNo, turnNo: this.turnNo, focus, pairs: this.session.frames.length, nDonuts: an.items.length, measMode,
      preview: { w: pw, h: ph, data: img, scale: F, W: fr.W, H: fr.H, pixMM: r.scope.pixMM },
      donuts, stamps, meas, est, advice, mode: this.mode,
      live,
      stability: { state: stab.state, settled: stab.settled, needed: stab.needed, shiftArcsec: stab.shiftArcsec, reason: stab.reason, reset: stab.reset },
      workflow: this.workflow.state(this.session),
      tips: advise(this.session.statsAt(focus), {
        N: this.sc.f / this.sc.D, pixMM: r.scope.pixMM, seeingFwhmPx: SEEING[this.seeing].seeing / (206265 * r.scope.pixMM / this.sc.f),
        focusNow: focus, measMode, sysC: meas?.sysC ?? 0, tolC: tol.C, nearFocus, lang: this.lang,
        calibrated: !!meas?.calibrated,
      }),
      settings: { scopeKey: this.scopeKey, focus, exp: this.exp, seeing: this.seeing, backfocus: this.sc.ccBackfocusErr, cc: this.sc.cc, N: this.sc.f / this.sc.D, bin: this.sc.bin, pixelUm: this.sc.pixel * this.sc.bin, lang: this.lang, primaryScrewAngle: this.screwAngles.primary, secondaryScrewAngle: this.screwAngles.secondary },
      truth: { ...this.truthObs, mis: { ...this.truth } },
      sc: { cc: this.sc.cc, primaryScrews: this.sc.primaryScrews, secondaryScrews: this.sc.secondaryScrews, D: this.sc.D, f: this.sc.f },
      hRef: this.session.model.J.ref.H,
      tol,
    };
    return res;
  }

  // Live view for the magnifier: a series of short exposures (LIVE.exp) at native resolution
  // around each magnifier star, covering the same field as its 2 s stamp. They show what the
  // camera's live view would show: the donuts dance and boil, and they shake when touched.
  // The series spans about one real update interval, so the animation does not repeat itself.
  _live(focus, stamps, fr, cycleMs) {
    const lr = this._liveRenderer(focus), z = this.sc.bin;
    const n = Math.max(LIVE.min, Math.min(LIVE.max, Math.round(cycleMs / LIVE.dtMs)));
    const S = stamps[0].S * z, WL = lr.scope.width, HL = lr.scope.height;
    // brighter than a real 0.1 s exposure (about the 2 s frame's level per pixel): the eye should
    // judge the motion, not the photon noise
    const fluxScale = 0.75 * this.exp / LIVE.exp * z * z;
    const windows = Array.from({ length: n }, (_, k) => this.atm.window(this.atm.t + k * LIVE.dtMs / 1000, LIVE.exp, LIVE.steps));
    const out = stamps.map((st, si) => {
      const x0 = Math.round((st.x0 - fr.W / 2) * z + WL / 2), y0 = Math.round((st.y0 - fr.H / 2) * z + HL / 2);
      const raw = windows.map((w, k) => lr.renderWindow(this.stars, w, { x0, y0, w: S, h: S }, { seed: 7 + 131 * this.frameNo + 17 * k + si, expTime: LIVE.exp, fluxScale, convolve: false, fastNoise: true }).data);
      // one stretch for the whole series, so brightness changes stay visible
      const smp = [];
      for (const d of raw) for (let i = 0; i < d.length; i += 11) smp.push(d[i]);
      smp.sort((a, b) => a - b);
      const lo = smp[Math.floor(smp.length * 0.1)], hi = smp[Math.floor(smp.length * 0.998)];
      const k = 255 / Math.max(1, hi - lo);
      const frames = raw.map((d) => { const u = new Uint8ClampedArray(S * S); for (let i = 0; i < S * S; i++) u[i] = (d[i] - lo) * k; return u; });
      return { key: st.name, frames };
    });
    return { S, zoom: z, dtMs: LIVE.dtMs, expMs: LIVE.exp * 1000, stamps: out };
  }
}
