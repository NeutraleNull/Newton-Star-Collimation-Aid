// Stress test of the shake protection and drift tracking with rough, realistic handling, on the real pipeline:
// frames rendered by the demo simulator (ray trace of the misaligned telescope + phase-screen seeing), analysed
// by analyseFrame, measured by CollimationSession (shake protection, drift tracking, window, fits), driven by the
// automatic workflow or with the focuser left on one side (manual). With cs=1 the very same pixels also go
// through the C# plugin core (experiments/stress_harness) and its verdicts are compared frame by frame.
//
// What a hand on a real telescope does, modelled here:
//   turn      a screw turns over 1-60 s: the mirror tilts progressively, the field moves during the exposure
//   backlash  after a reversal the first 0.15 deg (primary) / 0.3 deg (secondary) of screw turn do nothing
//   creep     15 % (primary) / 10 % (secondary) of a turn arrives late (tau 15 s / 8 s): springs, pads settle
//   slip      the mirror slips a little later on its own, without a hand
//   hand      wobble 2-12" while touched, then a damped ring-down (ScreenAtmosphere.kick)
//   push      the mount gives a little when the hand lets go: pointing step
//   sky       mount drift, periodic error, wind gusts, a seeing burst, a cloud
// Every frame is rendered with the mirror state at mid-exposure; the mount's pointing turns the star directions
// (traced again whenever it changed by more than 2"), so every donut carries the shadow, coma and size of the field
// point it is at. The field motion during the exposure (mirror turning, pointing) is added to the image-motion path,
// relative to mid-exposure.
// Truth: what the analysis should report now (coma-free point C, focal-plane tilt T of the current state), in
// tolerance units (2" design seeing). "Stale": frames in the window taken before the mirror moved by more than
// a quarter tolerance (C or T) from where it is now.
//
// Usage: node experiments/stability_stress.mjs [scen=all|a,b] [wf=auto,manual] [seeds=3] [seed0=1] [cs=0|1]
//        [items=name:seed,...] [variant=new|old|accelN|steady|steadyaccelN (old: without drift tracking; others: prototype fixes, N = limit in 0.1"/frame^2)]
//        [variant=consistN: core monitor + consistency check of the window, threshold N/10 tolerances in C (default 4)]
//        [variant=baseline: results/stress/baseline/stability.js, a saved earlier state] [cadence=3.5: s per frame]
//        [pointing=jitter: the earlier simulator (mount drift only as image motion, see Hands.install)]
//        The prototypes (accel*, steady*, consist*) are historical: they were run against the core before it adopted
//        accel3p (2026-11-30); see experiments/lib/stability_variants.mjs. Today 'new' (the default) is the core.
//        [out=results/stress/runs.json] [check=1: only the field-shift calibration check]
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname } from 'node:path';
import { spawn } from 'node:child_process';
import { SimEngine } from '../demo/engine.js';
import { Newtonian, solve } from '../core/optics.js';
import { analyseFrame } from '../core/analysis.js';
import { framePoints, fieldShift, StabilityMonitor } from '../core/stability.js';
import { RNG } from '../core/random.js';
import { AccelLimitedMonitor, SteadyLearnMonitor, TouchPauseMonitor, consistencyTrim } from './lib/stability_variants.mjs';
import { measure } from '../core/session.js';

const A = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const ARC = Math.PI / 180 / 3600;
// frame interval: 3.5 s as in demo/engine.js (2 s exposure + 1.5 s); cadence=<s> for longer ones (N.I.N.A.: 5-8 s)
const EXP = 2, CADENCE = +(A.cadence ?? 3.5);
const REGEN = 2 * ARC; // pointing change after which the stars are traced again at their new field point
const T0 = Math.max(90, 25 * CADENCE); // the touch starts here: phase 1 of the automatic workflow (at most 24 frames) is over
const TAIL = 120; // s after the last event
const MECH = { primary: { backlash: 0.15, creep: 0.15, tau: 15 }, secondary: { backlash: 0.3, creep: 0.10, tau: 8 } };

// ---------------- scenarios: events relative to the touch (s, screw degrees, arcsec) ----------------
const fumble = [
  { t: 0, dur: 1.5, m: 'secondary', i: 0, deg: 1.5 }, { t: 3, dur: 1, m: 'secondary', i: 0, deg: -0.8 },
  { t: 6, dur: 1, m: 'secondary', i: 0, deg: 1.0 }, { t: 9, dur: 2, m: 'primary', i: 0, deg: 2 },
  { t: 12.5, dur: 0.6, m: 'primary', i: 0, deg: -0.5 },
];
const slowSec = { turns: [{ t: 0, dur: 40, m: 'secondary', i: 1, deg: 3 }], hands: [{ t: 0, dur: 40, amp: 2 }] };
export const SCENARIOS = {
  ruhe: { label: 'Ruhe (Referenz)', ev: () => ({}) },
  fein: { label: 'Haupt 3° in 2 s', ev: () => ({ turns: [{ t: 0, dur: 2, m: 'primary', i: 0, deg: 3 }], hands: [{ t: 0, dur: 3, amp: 8 }] }) },
  grob_zurueck: { label: 'Haupt +20°, dann −4° zurück', ev: () => ({
    turns: [{ t: 0, dur: 8, m: 'primary', i: 1, deg: 20 }, { t: 14, dur: 2, m: 'primary', i: 1, deg: -4 }],
    hands: [{ t: 0, dur: 9, amp: 10 }, { t: 13, dur: 4, amp: 10 }], pushes: [{ t: 17, amp: 3 }] }) },
  viertel: { label: 'Haupt Vierteldrehung (90°) in 12 s', ev: () => ({ turns: [{ t: 0, dur: 12, m: 'primary', i: 2, deg: 90 }], hands: [{ t: 0, dur: 13, amp: 12 }] }) },
  gefummel: { label: 'Gefummel: Fang ±, Haupt ± in 14 s', ev: () => ({ turns: fumble, hands: [{ t: 0, dur: 14, amp: 12 }], pushes: [{ t: 14, amp: 4 }] }) },
  klein: { label: 'Fang 0,3° (unter Sprungschwelle)', ev: () => ({ turns: [{ t: 0, dur: 1, m: 'secondary', i: 1, deg: 0.3 }], hands: [{ t: 0, dur: 1.5, amp: 3 }] }) },
  nachrutschen: { label: 'Haupt 5°, rutscht nach 25 s 0,5° nach', ev: () => ({
    turns: [{ t: 0, dur: 2, m: 'primary', i: 0, deg: 5 }], hands: [{ t: 0, dur: 3, amp: 8 }], slips: [{ t: 25, m: 'primary', i: 0, deg: 0.5 }] }) },
  langsam_fang: { label: 'Fang 3° ganz langsam (40 s)', ev: () => slowSec },
  langsam_haupt: { label: 'Haupt 5° ganz langsam (60 s)', ev: () => ({ turns: [{ t: 0, dur: 60, m: 'primary', i: 1, deg: 5 }], hands: [{ t: 0, dur: 60, amp: 2 }] }) },
  hand_ohne: { label: 'Hand am Tubus, nichts gedreht', ev: () => ({ hands: [{ t: 0, dur: 8, amp: 12 }], pushes: [{ t: 8, amp: 6 }] }) },
  verdeckt: { label: 'Haupt 2°, Montierung gibt genau dagegen nach', ev: () => ({
    turns: [{ t: 0, dur: 2, m: 'primary', i: 0, deg: 2 }], hands: [{ t: 0, dur: 3, amp: 8 }], pushes: [{ t: 3, cancel: 0.9 }] }) },
  windboeen: { label: 'Windböen, nichts gedreht', ev: (rng) => {
    const hands = []; for (let t = 0; t < 200; t += 15 + 15 * rng.uniform()) hands.push({ t, dur: 1 + rng.uniform(), amp: 3 + 3 * rng.uniform(), tau: 0.8 });
    return { hands, end: 200 };
  } },
  seeing: { label: 'Seeing-Schub ×2 für 40 s', ev: () => ({ seeing: [{ t: 0, dur: 40, f: 2 }] }) },
  wolke: { label: 'Wolke: 12 s nur 10 % Licht', ev: () => ({ clouds: [{ t: 0, dur: 12, flux: 0.1 }] }) },
  drift_gefummel: { label: 'Drift 0,5″/s + PE ±20″ + Gefummel', ev: () => ({ drift: 0.5, pe: { amp: 20, period: 288 }, turns: fumble, hands: [{ t: 0, dur: 14, amp: 12 }], pushes: [{ t: 14, amp: 4 }] }) },
  drift_langsam: { label: 'Drift 0,5″/s + Fang 3° langsam', ev: () => ({ ...slowSec, drift: 0.5 }) },
  drift_ruhe: { label: 'Drift 0,5″/s, nichts gedreht', ev: () => ({ drift: 0.5, end: 210 }) },
};

const smooth = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));
/** Star direction turned by the pointing p (rad, same tangent-plane angles as the image motion of ScreenAtmosphere). */
const turned = (dir, p) => { const ax = dir[0] / dir[2] + p[0], ay = dir[1] / dir[2] + p[1], n = Math.hypot(ax, ay, 1); return [ax / n, ay / n, 1 / n]; };
const len = (v) => Math.hypot(v[0], v[1]);

/** Everything that moves the mirrors or the image, on a time line (absolute s). */
class Hands {
  constructor(e, ev, rng) {
    this.e = e; this.ev = ev; this.rng = rng;
    this.base = { ...e.truth };
    const shift = rng.uniform(0, CADENCE); // random phase of the touch relative to the exposures
    const at = (x) => ({ ...x, t: T0 + shift + x.t });
    this.turns = (ev.turns ?? []).map(at); this.slips = (ev.slips ?? []).map(at);
    this.hands = (ev.hands ?? []).map(at); this.seeingEv = (ev.seeing ?? []).map(at); this.clouds = (ev.clouds ?? []).map(at);
    const ends = [...this.turns.map((x) => x.t + x.dur), ...this.slips.map((x) => x.t), ...this.hands.map((x) => x.t + x.dur),
      ...this.seeingEv.map((x) => x.t + x.dur), ...this.clouds.map((x) => x.t + x.dur), T0 + shift + (ev.end ?? 0)];
    this.lastEvent = Math.max(T0 + shift, ...ends);
    this.firstEvent = T0 + shift;
    this.tEnd = this.lastEvent + TAIL;
    this._mirrorModel();
    // field shift (mm on the sensor) per rad of tilt, and back to an image-motion angle
    const sc = { ...e.sc, ...e.modelError }, h = 1e-5, keys = ['pTiltX', 'pTiltY', 'sTiltX', 'sTiltY'];
    const q0 = new Newtonian(sc, this.base).imageOf([0, 0, 1]);
    this.D = keys.map((k) => { const q = new Newtonian(sc, { ...this.base, [k]: this.base[k] + h }).imageOf([0, 0, 1]); return [(q[0] - q0[0]) / h, (q[1] - q0[1]) / h]; });
    this.Minv = new Newtonian(sc, this.base).plateScale().Minv;
    // pointing pushes: random direction, or exactly against the field shift of the turns so far (worst case)
    this.pushes = (ev.pushes ?? []).map(at).map((p) => {
      if (p.cancel) { const f = this.fieldAngle(p.t), f0 = this.fieldAngle(this.firstEvent - 1); return { t: p.t, d: [-(f[0] - f0[0]) * p.cancel, -(f[1] - f0[1]) * p.cancel] }; }
      const a = rng.uniform(0, 2 * Math.PI); return { t: p.t, d: [p.amp * ARC * Math.cos(a), p.amp * ARC * Math.sin(a)] };
    });
  }

  // effective rotation (deg) of each screw on a 0.02 s grid: hysteresis (backlash) + first-order creep + slips
  _mirrorModel() {
    const dt = this.dt = 0.02, n = this.n = Math.ceil(this.tEnd / dt) + 2;
    this.eff = {};
    for (const m of ['primary', 'secondary']) {
      const { backlash: b, creep: c, tau } = MECH[m];
      this.eff[m] = [0, 1, 2].map((i) => {
        const turns = this.turns.filter((x) => x.m === m && x.i === i), slips = this.slips.filter((x) => x.m === m && x.i === i);
        const out = new Float64Array(n);
        let p = 0, pr = 0;
        const k1 = 1 - Math.exp(-dt / tau);
        for (let k = 0; k < n; k++) {
          const t = k * dt;
          let s = b / 2; // engaged in the forward direction at the start
          for (const x of turns) s += x.deg * smooth((t - x.t) / x.dur);
          if (s - p > b / 2) p = s - b / 2; else if (p - s > b / 2) p = s + b / 2;
          pr += (p - pr) * k1;
          let slip = 0;
          for (const x of slips) slip += x.deg * smooth((t - x.t) / 0.2);
          out[k] = (1 - c) * p + c * pr + slip;
        }
        return out;
      });
    }
    const rows = (scr) => scr.angles.map((a) => { const r = a * Math.PI / 180; return [scr.radius * Math.sin(r), -scr.radius * Math.cos(r), 1]; });
    this.rows = { primary: rows(this.e.sc.primaryScrews), secondary: rows(this.e.sc.secondaryScrews) };
    this.pitch = { primary: this.e.sc.primaryScrews.pitch, secondary: this.e.sc.secondaryScrews.pitch };
  }

  /** Mirror tilts (rad) at time t. */
  state(t) {
    const x = Math.min(this.n - 1.001, Math.max(0, t / this.dt)), k = Math.floor(x), f = x - k;
    const st = { ...this.base };
    for (const [m, kx, ky] of [['primary', 'pTiltX', 'pTiltY'], ['secondary', 'sTiltX', 'sTiltY']]) {
      const dz = this.eff[m].map((a) => (a[k] * (1 - f) + a[k + 1] * f) / 360 * this.pitch[m]);
      if (dz.every((v) => v === 0)) continue;
      const [ax, ay] = solve(this.rows[m], dz);
      st[kx] += ax; st[ky] += ay;
    }
    return st;
  }

  /** Image motion (rad, as ScreenAtmosphere jitter) equivalent to the field shift of the mirror state at t. */
  fieldAngle(t) {
    const st = this.state(t), d = [st.pTiltX - this.base.pTiltX, st.pTiltY - this.base.pTiltY, st.sTiltX - this.base.sTiltX, st.sTiltY - this.base.sTiltY];
    let u = 0, v = 0;
    for (let j = 0; j < 4; j++) { u += this.D[j][0] * d[j]; v += this.D[j][1] * d[j]; }
    return [this.Minv[0] * u + this.Minv[1] * v, this.Minv[2] * u + this.Minv[3] * v];
  }

  /** Mount pointing (rad): drift, periodic error, pushes. */
  pointing(t) {
    const ev = this.ev, dr = (ev.drift ?? 0) * ARC, pe = ev.pe ? ev.pe.amp * ARC * Math.sin(2 * Math.PI * t / ev.pe.period) : 0;
    let x = dr * t * 0.8 + pe, y = dr * t * 0.6;
    for (const p of this.pushes) { const s = smooth((t - p.t) / 0.3); x += p.d[0] * s; y += p.d[1] * s; }
    return [x, y];
  }

  seeingFactor(t) { let f = 1; for (const s of this.seeingEv) if (t >= s.t && t < s.t + s.dur) f *= s.f; return f; }
  flux(t) { let f = 1; for (const c of this.clouds) if (t + EXP > c.t && t < c.t + c.dur) f *= c.flux; return f; }

  /** Hook the hands into the simulated atmosphere: wobble, image motion of turns and pointing.
   *  The mount's pointing moves the stars themselves: whenever it has changed by more than REGEN since the last time,
   *  the star directions are turned to the pointing at mid-exposure and traced again (gen counts these), so every star
   *  carries the coma, shadow and donut size of the field point it is at. Only the rest (less than REGEN, and the motion
   *  during the exposure) is image motion. starPointing = false: the earlier simulator, where the whole pointing was
   *  image motion and the donuts kept the aberrations of their starting field point (pointing=jitter). */
  install(atm, starPointing = true) {
    this.starPointing = starPointing; this.pGen = [0, 0]; this.gen = 0;
    for (const h of this.hands) atm.kick({ t0: h.t, dur: h.dur, amp: h.amp, tau: h.tau ?? 1.2, freq: h.freq ?? 2.5 });
    const base = atm._disturbance.bind(atm), next = atm.next.bind(atm);
    atm._disturbance = (t) => {
      const [x, y] = base(t), tm = atm.t + atm.o.expTime / 2;
      const p = this.pointing(t), f = this.fieldAngle(t), fm = this.fieldAngle(tm), p0 = this.pGen;
      // pointing relative to the pointing the stars were traced for; the mirror state at mid-exposure is in the ray trace
      return [x + p[0] - p0[0] + f[0] - fm[0], y + p[1] - p0[1] + f[1] - fm[1]];
    };
    atm.next = (dt) => {
      if (this.starPointing) {
        const pm = this.pointing(atm.t + dt + atm.o.expTime / 2);
        if (Math.hypot(pm[0] - this.pGen[0], pm[1] - this.pGen[1]) > REGEN) { this.pGen = pm; this.gen++; }
      }
      next(dt); atm.strength *= this.seeingFactor(atm.t + atm.o.expTime / 2); return atm;
    };
  }
}

/** C# plugin core in a child process (experiments/stress_harness). */
class CsCore {
  constructor(sc) {
    const dll = new URL('./stress_harness/bin/Release/net8.0/stress_harness.dll', import.meta.url).pathname;
    this.p = spawn('nice', ['-n', '19', 'dotnet', dll], { stdio: ['pipe', 'pipe', 'inherit'], env: { ...process.env, DOTNET_PROCESSOR_COUNT: '1' } });
    this.lines = []; this.buf = '';
    this.p.stdout.on('data', (d) => { this.buf += d; let i; while ((i = this.buf.indexOf('\n')) >= 0) { this.lines.push(JSON.parse(this.buf.slice(0, i))); this.buf = this.buf.slice(i + 1); } });
    this.done = new Promise((res) => this.p.on('close', res));
    this._send({ scope: toCs(sc) });
  }
  async _send(h, pixels = null) {
    const head = Buffer.from(JSON.stringify(h)), len = Buffer.alloc(4);
    len.writeInt32LE(head.length);
    let ok = this.p.stdin.write(len) && this.p.stdin.write(head);
    if (pixels) ok = this.p.stdin.write(Buffer.from(pixels.buffer, pixels.byteOffset, pixels.byteLength));
    if (!ok) await new Promise((r) => this.p.stdin.once('drain', r));
  }
  frame(k, fr, focus, cal, time) { return this._send({ k, W: fr.W, H: fr.H, focus, exp: EXP, cal: cal ?? null, time }, fr.data); }
  async close() { this.p.stdin.end(); await this.done; return this.lines; }
}
const toCs = (s) => ({
  Name: s.name, D: s.D, F: s.f, SecMinor: s.secMinor, SecOffset: s.secOffset, HolderRadius: s.holderRadius, SpiderVanes: s.spiderVanes,
  SpiderWidth: s.spiderWidth, SpiderAngle: s.spiderAngle, TubeRadius: s.tubeRadius, FocuserRadius: s.focuserRadius, FocuserLength: s.focuserLength,
  S: s.s, SecPivotHeight: s.secPivotHeight, PrimaryPivotDepth: s.primaryPivotDepth, Pixel: s.pixel, Bin: s.bin, Nx: s.nx, Ny: s.ny, CamRot: s.camRot,
  Cc: s.cc, Lambda: s.lambda,
});

/** One run: a scenario, a workflow, a seed. Returns the per-frame trace. */
export async function run(name, wf, seed, { cs = false, variant = 'new' } = {}) {
  const rng = new RNG(1000 * seed + 17);
  const e = new SimEngine({ seed, workflow: wf, focus: 2 });
  e._live = () => null;
  // variant 'old': the shake protection before the drift tracking (no learnt drift), same frames otherwise
  if (variant === 'old') e.session.stability = new StabilityMonitor({ maxDriftArcsec: 0 });
  // prototypes from experiments/lib/stability_variants.mjs
  const acc = /^accel(\d*)(p?)$/.exec(variant); // accel6 = 0.6"/frame^2; accel3p: also no learning during a touch
  if (acc) e.session.stability = new (acc[2] ? TouchPauseMonitor : AccelLimitedMonitor)({ maxDriftAccel: +(acc[1] || 3) / 10 });
  if (variant.startsWith('steady')) e.session.stability = new SteadyLearnMonitor(variant.startsWith('steadyaccel') ? { maxDriftAccel: +variant.slice(11) / 10 } : {});
  // 'baseline': a saved earlier state of the shake protection (results/stress/baseline/stability.js), for before/after
  if (variant === 'baseline') e.session.stability = new (await import(new URL('../results/stress/baseline/stability.js', import.meta.url))).StabilityMonitor();
  const H = new Hands(e, SCENARIOS[name].ev(rng), rng);
  H.install(e.atm, A.pointing !== 'jitter');
  let stars = e.stars, gen = 0;
  const tol = e.tolerance();
  const truthCache = new Map(), frameTruth = new Map();
  const truthOf = (st) => {
    const key = ['pTiltX', 'pTiltY', 'sTiltX', 'sTiltY'].map((k) => st[k].toExponential(6)).join(',');
    if (!truthCache.has(key)) { const t = new Newtonian({ ...e.sc, ...e.modelError }, st).truth(); truthCache.set(key, { C: t.C, T: t.T }); }
    return truthCache.get(key);
  };
  const diff = (a, b) => Math.max(len([a.C[0] - b.C[0], a.C[1] - b.C[1]]) / tol.C, len([a.T[0] - b.T[0], a.T[1] - b.T[1]]) / tol.T);
  const core = cs ? new CsCore(e.sc) : null;
  const rows = [];
  let focusPos = 2;
  for (let k = 0; ; k++) {
    const focus = wf === 'auto' ? e.workflow.nextFocus(e.session, focusPos) : 2;
    focusPos = focus;
    e.atm.next(CADENCE);
    const tMid = e.atm.t + EXP / 2;
    if (tMid > H.tEnd) break;
    const st = H.state(tMid);
    if (['pTiltX', 'pTiltY', 'sTiltX', 'sTiltY'].some((key) => Math.abs(st[key] - e.truth[key]) > 1e-9)) { e.truth = st; e._buildRenderers(); }
    if (H.gen !== gen) { // the mount moved the field: the stars sit at other field points now
      gen = H.gen;
      stars = e.stars.map((s0) => ({ ...s0, id: `${s0.id}~${gen}`, dir: turned(s0.dir, H.pGen) }));
      for (const rr of e.renderers.values()) rr.cache.clear();
    }
    const r = e._renderer(focus);
    const fr = r.render(stars, e.atm, { seed: 1000 + k + 100000 * seed, expTime: EXP, focusMode: false, scintillation: false, fluxScale: H.flux(e.atm.t) });
    // a camera delivers integers: round and clip like a 16-bit sensor
    for (let i = 0; i < fr.data.length; i++) { const v = Math.round(fr.data[i]); fr.data[i] = v < 0 ? 0 : v > 65535 ? 65535 : v; }
    const now = truthOf(st);
    frameTruth.set(k, now);
    const an = analyseFrame(fr);
    const window0 = e.session.frames.map((f) => f.id); // the window before this frame (for judging a restart)
    const cal = wf === 'auto' ? e.workflow.home : undefined;
    const m = e.session.addFrame(an, { id: k, focus, exp: EXP, pixMM: r.scope.pixMM, calSide: cal, time: e.atm.t });
    // variant 'consist': drop the older frames when the latest ones measure another collimation (prototype)
    let trim = null;
    if (variant.startsWith('consist') && m.accepted) {
      trim = consistencyTrim(e.session, cal ?? 1, tol.C, { thresh: +(variant.slice(7) || 4) / 10 });
      if (trim?.trimmed) {
        const res = measure(e.session.frames.flatMap((f) => f.samples), e.session.model, { estMode: e.session.o.estMode, calib: e.session.calib });
        Object.assign(m, { meas: res?.meas ?? null, measMode: res?.measMode ?? null, est: res?.est ?? null, advice: res?.advice ?? null });
      }
    }
    e.workflow.update(e.session, m, focus, tol);
    if (core) await core.frame(k, fr, focus, cal, e.atm.t);
    const stale = e.session.frames.filter((f) => diff(frameTruth.get(f.id), now) > 0.25).length;
    const dropped = m.stability.reset ? Math.max(0, ...window0.map((id) => diff(frameTruth.get(id), now))) : null;
    const meas = m.meas;
    rows.push({
      k, t: +tMid.toFixed(2), focus, phase: e.workflow.phase, refining: e.workflow.refining,
      state: m.stability.state, accept: m.accepted, reset: m.stability.reset, reason: m.stability.reason,
      shift: m.stability.shiftArcsec, drift: m.stability.driftArcsecPerFrame, donuts: an.items.length, smear: an.stats.edgeSmear,
      win: e.session.frames.length, stale, resetDiscards: dropped, mode: m.measMode,
      trimD: trim?.d ?? null, trim: !!trim?.trimmed, trimDiscards: trim?.trimmed ? Math.max(0, ...trim.dropped.map((id) => diff(frameTruth.get(id), now))) : null,
      eC: meas ? len([meas.C[0] - now.C[0], meas.C[1] - now.C[1]]) / tol.C : null,
      eT: meas ? len([meas.T[0] - now.T[0], meas.T[1] - now.T[1]]) / tol.T : null,
      sC: meas ? len(meas.eC) / tol.C : null, sT: meas ? len(meas.eT) / tol.T : null,
      C: meas?.C ?? null, T: meas?.T ?? null, tC: now.C, tT: now.T, moved: k > 0 ? diff(now, frameTruth.get(k - 1)) : 0,
    });
  }
  const csRows = core ? await core.close() : null;
  return { name, wf, seed, variant, tol, firstEvent: H.firstEvent, lastEvent: H.lastEvent, rows, cs: csRows };
}

// field-shift calibration check: a turned screw (ray trace) and the equivalent image motion must move the field alike
async function check() {
  const e = new SimEngine({ seed: 3, workflow: 'manual', focus: 2 });
  const H = new Hands(e, {}, new RNG(1));
  const frame = (truth, jit) => {
    e.truth = truth; e._buildRenderers();
    e.atm.next(CADENCE);
    if (jit) e.atm.frame.jitter = e.atm.frame.jitter.map((p) => [p[0] + jit[0], p[1] + jit[1]]);
    const fr = e._renderer(2).render(e.stars, e.atm, { seed: 5, expTime: EXP, focusMode: false, scintillation: false });
    return framePoints(analyseFrame(fr));
  };
  const asp = 206265 * e.sc.pixel * e.sc.bin * 1e-3 / e.sc.f;
  for (const [m, i, deg] of [['primary', 0, 2], ['secondary', 1, 2]]) {
    const T = new Hands(e, { turns: [{ t: -T0 + 1, dur: 0.1, m, i, deg }] }, new RNG(1));
    const st = T.state(10), f = T.fieldAngle(10);
    const p0 = frame(H.base), p1 = frame(st), p2 = frame(H.base, f);
    const s1 = fieldShift(p0, p1, { tolPx: 3 }), s2 = fieldShift(p0, p2, { tolPx: 3 });
    console.log(`${m} ${i} ${deg} deg: turned mirror shifts the field by (${(s1.dx * asp).toFixed(1)}, ${(s1.dy * asp).toFixed(1)})", equivalent image motion by (${(s2.dx * asp).toFixed(1)}, ${(s2.dy * asp).toFixed(1)})"`);
  }
}

if (process.argv[1] && import.meta.url.endsWith(process.argv[1].split('/').pop())) {
  if (A.check) await check();
  else {
    const names = !A.scen || A.scen === 'all' ? Object.keys(SCENARIOS) : A.scen.split(',');
    const wfs = (A.wf ?? 'auto,manual').split(','), seeds = +(A.seeds ?? 3), seed0 = +(A.seed0 ?? 1), cs = A.cs === '1';
    // items=name:seed,name:seed (parallel batches) instead of scen x seeds
    const items = A.items ? A.items.split(',').map((x) => x.split(':')).map(([n, s]) => [n, +s])
      : names.flatMap((n) => Array.from({ length: seeds }, (_, i) => [n, seed0 + i]));
    const out = A.out ?? new URL('../results/stress/runs.json', import.meta.url).pathname;
    mkdirSync(dirname(out), { recursive: true });
    const runs = [];
    for (const [name, s] of items) for (const wf of wfs) {
      const t0 = Date.now(), r = await run(name, wf, s, { cs, variant: A.variant ?? 'new' });
      runs.push(r);
      const acc = r.rows.filter((x) => x.t >= r.firstEvent);
      console.log(`${name} ${wf} seed ${s}: ${r.rows.length} frames, ${(Date.now() - t0) / 1000 | 0} s; after the touch dropped ${acc.filter((x) => !x.accept).length}/${acc.length},`
        + ` restarts ${acc.filter((x) => x.reset).length}, stale accepted ${acc.filter((x) => x.stale && x.accept).length}, max eC ${Math.max(0, ...acc.filter((x) => x.accept).map((x) => x.eC ?? 0)).toFixed(2)}`);
      writeFileSync(out, JSON.stringify(runs));
    }
  }
}
