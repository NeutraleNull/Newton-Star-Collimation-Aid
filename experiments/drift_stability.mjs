// Does the shake protection tolerate a field that wanders slowly (unguided mount, poor polar alignment,
// periodic error of a harmonic drive)? Synthetic star positions, no rendering: only core/stability.js is tested.
// Per scenario 10 minutes of frames (2 s exposure + 1.5 s overhead; dt=<s>: another frame interval). Counts dropped frames ("disturbed" /
// "settling") and restarts of the measurement window that no mirror caused (false "mirror moved").
// Automatic workflow: the focus alternates every frame (the shake protection compares only frames of the same
// focus, so its reference is 2 frames = 7 s old); manual: every frame on the same side.
// Assumptions: image motion from seeing 0.5" rms per frame, centroid noise 0.15 px, smear (stats.edgeSmear) =
// 0.05 px + 0.4 x motion during the exposure (px). A slowly turned screw (ramp) moves the field smoothly; it hardly
// broadens the rims (rendered stress test, experiments/stability_stress.mjs: edgeSmear 0.1-0.2 px), so its motion is
// not added to the smear. Usage: node experiments/drift_stability.mjs [dt=3.5] [allow=0.5]
import { StabilityMonitor } from '../core/stability.js';
import { RNG } from '../core/random.js';

const ARGS = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const ALLOW = ARGS.allow !== undefined ? +ARGS.allow : null; // override driftArcsec (allowance per frame of reference age)
const ASP = 206265 * 0.00752 / 750; // "/px: 3.76 µm pixels, binning 2, 750 mm
// frame interval (s): 3.5 by default; in N.I.N.A. 5-8 s are realistic (download, analysis, focuser moves)
const W = 3124, H = 2088, DT = +(ARGS.dt ?? 3.5), EXP = 2, MIN = 10;
const smooth = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));
function run({ drift = 0, peAmp = 0, pePeriod = 288, auto = true, touch = null, ramp = null, seed = 1 }) {
  const rng = new RNG(seed);
  const stars = Array.from({ length: 40 }, () => ({ x: 100 + rng.uniform() * (W - 200), y: 100 + rng.uniform() * (H - 200), w: 1 + rng.uniform() * 9 }));
  const mon = new StabilityMonitor(ALLOW !== null ? { driftArcsec: ALLOW } : {});
  // field offset (arcsec) at time t: linear drift along a fixed direction + sinusoidal periodic error in RA
  const pos = (t) => [drift * t * 0.8 + peAmp * Math.sin(2 * Math.PI * t / pePeriod), drift * t * 0.6];
  const rampAt = (t) => (ramp ? ramp.offset * smooth((t - ramp.t) / ramp.dur) : 0); // slowly turned screw, along -y
  let dropped = 0, resets = 0, frames = 0, rampSeen = false;
  for (let t = 0; t < MIN * 60; t += DT) {
    frames++;
    let [ox, oy] = pos(t + EXP / 2);
    const [ax, ay] = pos(t), [bx, by] = pos(t + EXP);
    let motion = Math.hypot(bx - ax, by - ay) / ASP; // px during the exposure
    if (touch && t >= touch.t && t < touch.t + 7 && !touch.gentle) motion += 8 / ASP; // wobble for 7 s after touching
    if (touch && t >= touch.t) { ox += touch.offset; } // pointing changed by the touch
    oy -= rampAt(t + EXP / 2);
    ox += rng.gauss() * 0.5; oy += rng.gauss() * 0.5; // seeing: common image motion
    const points = stars.map((s) => ({ x: s.x + ox / ASP + rng.gauss() * 0.15, y: s.y + oy / ASP + rng.gauss() * 0.15, w: s.w }));
    const focus = auto ? (frames % 2 ? 1.5 : -1.5) : 1.5;
    const r = mon.update({ focus, points, smear: 0.05 + 0.4 * motion, arcsecPerPx: ASP, time: t });
    if (!r.accept) dropped++;
    if (r.reset) resets++;
    if (ramp && t >= ramp.t && t <= ramp.t + ramp.dur + 8 * DT && r.reset) rampSeen = true; // restart during the turn or soon after
  }
  return { frames, dropped, resets, rampSeen };
}
const rows = [];
const scen = [
  ...[0, 0.1, 0.2, 0.3, 0.5, 0.75, 1.0, 1.5].map((d) => ({ name: `Drift ${d}"/s`, drift: d })),
  { name: 'PE ±20" / 288 s (+0.1"/s)', drift: 0.1, peAmp: 20, pePeriod: 288 },
  { name: 'PE ±20" / 120 s', peAmp: 20, pePeriod: 120 },
  { name: 'PE ±40" / 120 s', peAmp: 40, pePeriod: 120 },
  { name: 'Berührt, Wackeln, Versatz 0"', touch: { t: 200, offset: 0 } },
  { name: 'Berührt, Wackeln, Versatz 4"', touch: { t: 200, offset: 4 } },
  { name: 'Berührt, Wackeln, Versatz 10"', touch: { t: 200, offset: 10 } },
  // a turned screw: ~10" per degree; expected: exactly one restart
  { name: 'Drift 0.5"/s + Drehung 1° (11")', drift: 0.5, touch: { t: 200, offset: 11 } },
  { name: 'Drift 0.5"/s + Drehung 0,6° sanft (7")', drift: 0.5, touch: { t: 200, offset: 7, gentle: true } },
  { name: 'PE ±20"/288 s + Drehung 1° (11")', drift: 0.1, peAmp: 20, pePeriod: 288, touch: { t: 200, offset: 11 } },
  { name: 'ohne Drift, Drehung 0,6° sanft (7")', touch: { t: 200, offset: 7, gentle: true } },
  // a screw turned slowly and evenly, without wobble: expected exactly one restart (the mirror moved)
  { name: 'Fang 3° langsam: 40" in 40 s', ramp: { t: 200, dur: 40, offset: 40 } },
  { name: 'Haupt 5° langsam: 55" in 60 s', ramp: { t: 200, dur: 60, offset: 55 } },
  { name: 'Drift 0.5"/s + Fang 3° langsam', drift: 0.5, ramp: { t: 200, dur: 40, offset: 40 } },
  { name: 'PE ±20"/288 s + Haupt 5° langsam', drift: 0.1, peAmp: 20, pePeriod: 288, ramp: { t: 200, dur: 60, offset: 55 } },
];
for (const s of scen) for (const auto of [true, false]) {
  let d = 0, r = 0, f = 0, seen = 0;
  for (let seed = 1; seed <= 5; seed++) { const x = run({ ...s, auto, seed }); d += x.dropped; r += x.resets; f += x.frames; seen += x.rampSeen ? 1 : 0; }
  rows.push({ scenario: s.name, workflow: auto ? 'auto' : 'manual', droppedPct: +(100 * d / f).toFixed(1), restartsPer10min: +(r / 5).toFixed(1),
    ...(s.ramp ? { slowTurnSeen: `${seen}/5` } : {}) });
}
console.table(rows);
