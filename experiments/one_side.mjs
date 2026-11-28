// One focus side vs. both sides: accuracy of the collimation estimate (f/3.75, physical seeing).
// Usage: node experiments/one_side.mjs plan=both|single|singleIntra|two trials=3 seed=1 [offsetErr=1]
// (one JSON line per trial; the model reference is not calibrated here, see two_phase.mjs)
import { Newtonian, DEFAULT_SCOPE, FAST_SCOPE } from '../core/optics.js';
import { Renderer, makeStarField } from '../core/render.js';
import { ScreenAtmosphere } from '../core/turbulence.js';
import { analyseFrame } from '../core/analysis.js';
import { donutSamples } from '../core/fieldfit.js';
import { makeModel, measure } from '../core/session.js';
import { RNG } from '../core/random.js';

const A = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const plan = A.plan ?? 'single', trials = +(A.trials ?? 3), seed = +(A.seed ?? 1);
const focusPlan = { both: [1.5, -1.5], single: [1.5], singleIntra: [-1.5], two: [1.0, 2.0] }[plan];
const model = { ...DEFAULT_SCOPE, ...FAST_SCOPE };
// the real telescope may differ from the model: secondary offset error (mm)
const real = { ...model, secOffset: model.secOffset + +(A.offsetErr ?? 0) };
const mod = makeModel(model);
const rng = new RNG(seed * 7717);
const exp = 2, overhead = 1.5, budget = 60;

for (let t = 0; t < trials; t++) {
  const mis = { pTiltX: rng.uniform(-0.6, 0.6) * 1e-3, pTiltY: rng.uniform(-0.6, 0.6) * 1e-3, sTiltX: rng.uniform(-1, 1) * 1e-3, sTiltY: rng.uniform(-1, 1) * 1e-3 };
  const base = new Newtonian(real, mis);
  const truth = base.truth();
  const stars = makeStarField(base, seed * 100 + t, { n: 90, magMin: 6.5, magMax: 11.5, minSepPx: 30 });
  const atm = new ScreenAtmosphere({ seeing: 2, expTime: exp, steps: 24 }, seed * 1000 + t);
  const rend = new Map(focusPlan.map((f) => [f, new Renderer(base.clone({ focus: f }), { rays: 4000 })]));
  const samples = [];
  let time = 0, fid = 0;
  while (time < budget) {
    const f = focusPlan[fid % focusPlan.length];
    atm.next(exp + overhead);
    const fr = rend.get(f).render(stars, atm, { seed: seed * 1e5 + t * 1000 + fid, expTime: exp });
    samples.push(...donutSamples(analyseFrame(fr), { id: fid, focus: f }, rend.get(f).scope));
    fid++; time += exp + overhead;
  }
  const m = measure(samples, mod);
  const { C, T: sfT, sysC } = m.meas, e = m.est, sf = { T: sfT };
  const label = { both: 'beide Seiten', two: 'eine Seite, zwei Abstände', single: `eine Seite, ein Abstand (sys ±${sysC.toFixed(3)} mm)` }[m.measMode];
  const after = new Newtonian(real, { ...mis, pTiltX: mis.pTiltX - e.est.pTiltX, pTiltY: mis.pTiltY - e.est.pTiltY, sTiltX: mis.sTiltX - e.est.sTiltX, sTiltY: mis.sTiltY - e.est.sTiltY }).truth();
  console.log(JSON.stringify({
    plan, offsetErr: +(A.offsetErr ?? 0), label, trial: t, frames: fid,
    errC: Math.hypot(C[0] - truth.C[0], C[1] - truth.C[1]), errT: Math.hypot(sf.T[0] - truth.T[0], sf.T[1] - truth.T[1]) * 1e3,
    afterC: Math.hypot(...after.C), afterT: Math.hypot(...after.T) * 1e3, startC: Math.hypot(...truth.C), startT: Math.hypot(...truth.T) * 1e3,
  }));
}
