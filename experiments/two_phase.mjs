// Automatic workflow in practice (f/3.75, 2" seeing), using the web demo's simulator:
//   phase 1   both focus sides, adaptive until C and T are known to 1/4 of the tolerance
//   turn      the advised screw turns with 20 % hand error: shake + field jump
//   one side  the calm frames on the home side right after the restart (live feedback)
//   refined   after the other side has been taken in again
// One-side C is evaluated with the calibrated shadow reference and with the bare model, with an
// exact model and with a model error (the real secondary offset differs from the assumed one).
// Usage: node experiments/two_phase.mjs trials=12 secErr=1 seed=1 refine=4
// Writes results/two_phase_<secErr>.json and prints a summary.
import { mkdirSync, writeFileSync } from 'node:fs';
import { SimEngine } from '../demo/engine.js';
import { measure } from '../core/session.js';

const A = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const trials = +(A.trials ?? 12), secErr = +(A.secErr ?? 0), seed0 = +(A.seed ?? 1), nRefine = +(A.refine ?? 4);
const len = (v) => Math.hypot(v[0], v[1]);
const sub = (a, b) => [a[0] - b[0], a[1] - b[1]];
const rows = [];

for (let t = 0; t < trials; t++) {
  const e = new SimEngine({ seed: seed0 * 100 + t, workflow: 'auto' });
  if (secErr) { e.modelError = { secOffset: e.sc.secOffset + secErr }; e._buildRenderers(); }
  e._live = () => null; // no magnifier frames needed
  const u = (a) => e.rng.uniform(-a, a) * 1e-3;
  e.set({ truth: { pTiltX: u(0.6), pTiltY: u(0.6), sTiltX: u(1), sTiltY: u(1), camTiltY: u(0.2), camTiltZ: u(0.2) } });
  let r, guard = 0;
  do { r = e.step(); } while (r.workflow.phase !== 'adjust' && ++guard < 40);
  const phase1 = { C: len(sub(r.meas.C, r.truth.C)), T: len(sub(r.meas.T, r.truth.T)) * 1e3, frames: r.frameNo };
  e.applyAdvice(0.2);
  let sawReset = false, dropped = 0, oneSide = null;
  guard = 0;
  while (++guard < 40) {
    r = e.step();
    if (r.stability.reset) sawReset = true;
    if (!sawReset) { dropped++; continue; }
    if (!r.workflow.refining && r.measMode === 'single') {
      // one side, as the user sees it while turning; same frames with the bare model reference
      const all = e.session.frames.flatMap((f) => f.samples);
      const bare = measure(all, e.session.model);
      oneSide = {
        frames: e.session.frames.length, Ccal: len(sub(r.meas.C, r.truth.C)), Cbare: len(sub(bare.meas.C, r.truth.C)),
        T: len(sub(r.meas.T, r.truth.T)) * 1e3, eT: len(r.meas.eT) * 1e3, calibrated: r.meas.calibrated,
      };
    }
    if (r.workflow.refining && e.session.count(-r.workflow.home) >= nRefine) break;
  }
  const refined = { C: len(sub(r.meas.C, r.truth.C)), T: len(sub(r.meas.T, r.truth.T)) * 1e3, mode: r.measMode, frames: e.session.frames.length };
  rows.push({ t, phase1, sawReset, dropped, oneSide, refined, tol: r.tol });
  console.log(`#${t} phase 1 (${phase1.frames} frames): C ${phase1.C.toFixed(3)} T ${phase1.T.toFixed(2)} | restart ${sawReset} (dropped ${dropped})`
    + ` | one side (${oneSide?.frames}): C cal ${oneSide?.Ccal.toFixed(3)} bare ${oneSide?.Cbare.toFixed(3)} T ${oneSide?.T.toFixed(2)} (±${oneSide?.eT.toFixed(2)})`
    + ` | refined (${refined.frames}, ${refined.mode}): C ${refined.C.toFixed(3)} T ${refined.T.toFixed(2)}`);
}
const rms = (k) => { const v = rows.map(k).filter(Number.isFinite); return Math.sqrt(v.reduce((s, x) => s + x * x, 0) / v.length); };
const med = (k) => { const v = rows.map(k).filter(Number.isFinite).sort((a, b) => a - b); return v[v.length >> 1]; };
const summary = {
  secErr, trials, tolC: rows[0].tol.C, tolT: rows[0].tol.T * 1e3,
  phase1: { frames: med((r) => r.phase1.frames), C: rms((r) => r.phase1.C), T: rms((r) => r.phase1.T) },
  oneSide: { Ccal: rms((r) => r.oneSide?.Ccal), Cbare: rms((r) => r.oneSide?.Cbare), T: rms((r) => r.oneSide?.T), eT: rms((r) => r.oneSide?.eT) },
  refined: { C: rms((r) => r.refined.C), T: rms((r) => r.refined.T) },
  restartDetected: rows.filter((r) => r.sawReset).length,
};
console.log(JSON.stringify(summary, null, 1));
mkdirSync(new URL('../results/', import.meta.url), { recursive: true });
writeFileSync(new URL(`../results/two_phase_${secErr}.json`, import.meta.url), JSON.stringify({ summary, rows }, null, 1));
