// Monte Carlo for a fast f/3.75 Newtonian with physical (phase-screen) seeing, corrector
// back-focus error, and a fixed wall-clock budget: which defocus / exposure measures best?
// Usage: node experiments/budget_mc.mjs defocus=1.5 exp=2 bf=0 field=0 coma=0 seeing=2 tube=0 trials=3 seed=1 >> results/mc_fast/run.jsonl
// (one JSON line per trial and time budget; summarise with budget_summary.mjs)
import { Newtonian, DEFAULT_SCOPE, FAST_SCOPE } from '../core/optics.js';
import { Renderer, makeStarField } from '../core/render.js';
import { ScreenAtmosphere } from '../core/turbulence.js';
import { analyseFrame } from '../core/analysis.js';
import { donutSamples } from '../core/fieldfit.js';
import { makeModel, measure } from '../core/session.js';
import { RNG } from '../core/random.js';

const A = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const defocus = +(A.defocus ?? 1.5), exp = +(A.exp ?? 2), seed = +(A.seed ?? 1), trials = +(A.trials ?? 3);
const overhead = 1.5; // s per frame: download + focuser move + settle
const budgets = [30, 60, 120];
const sc = {
  ...DEFAULT_SCOPE, ...FAST_SCOPE, cc: true,
  ccBackfocusErr: +(A.bf ?? 0), ccResidField: +(A.field ?? 0), ccResidComa: +(A.coma ?? 0),
};
const isoK = A.isoK !== '0';
const model = makeModel(sc);
const k = model.kC;
const rng = new RNG(seed * 104729);
const steps = Math.round(Math.min(40, Math.max(12, 12 * exp)));

for (let t = 0; t < trials; t++) {
  const mis = {
    pTiltX: rng.uniform(-0.6, 0.6) * 1e-3, pTiltY: rng.uniform(-0.6, 0.6) * 1e-3,
    sTiltX: rng.uniform(-1, 1) * 1e-3, sTiltY: rng.uniform(-1, 1) * 1e-3,
  };
  const base = new Newtonian(sc, mis);
  const truth = base.truth();
  const sep = 2 * defocus / (2 * sc.f / sc.D) / base.pixMM + 12;
  const stars = makeStarField(base, seed * 100 + t, { n: 90, magMin: 6.5, magMax: 11.5, minSepPx: sep });
  const wind = +(A.wind ?? 3);
  const atm = new ScreenAtmosphere({
    seeing: +(A.seeing ?? 2), expTime: exp, steps, tubeR0: +(A.tube ?? 0) > 0 ? +A.tube : Infinity, tubeV: +(A.tubev ?? 0.25),
    layers: [{ h: 0, frac: 0.6, v: wind, dir: 0.4, delta: 0.02, fine: true }, { h: 8000, frac: 0.4, v: 20, dir: 1.9, delta: 0.04 }],
  }, seed * 1000 + t);
  const rE = new Renderer(base.clone({ focus: defocus }), { rays: 4000 });
  const rI = new Renderer(base.clone({ focus: -defocus }), { rays: 4000 });
  const samples = [], qual = [];
  let time = 0, fid = 0, bi = 0;
  while (bi < budgets.length) {
    const extra = fid % 2 === 0;
    const r = extra ? rE : rI;
    atm.next(exp + overhead);
    const fr = r.render(stars, atm, { seed: seed * 1e5 + t * 1000 + fid });
    const an = analyseFrame(fr);
    qual.push(an.stats);
    samples.push(...donutSamples(an, { id: fid, focus: extra ? defocus : -defocus }, r.scope));
    fid++; time += exp + overhead;
    if (fid % 2 === 0 && time >= budgets[bi] - 1e-9) {
      // isoK=0: without the radial coma term of a corrector at the wrong distance
      const m = measure(samples, model, { holeFit: isoK ? { radialComaOnly: true } : { fixedComaGradient: [0, 0, 0, 0] } });
      if (m) {
        const { C, T } = m.meas, e = m.est, sf = { T, curv: m.meas.curv };
        const after = new Newtonian(sc, { ...mis, pTiltX: mis.pTiltX - e.est.pTiltX, pTiltY: mis.pTiltY - e.est.pTiltY, sTiltX: mis.sTiltX - e.est.sTiltX, sTiltY: mis.sTiltY - e.est.sTiltY }).truth();
        const q = (key) => { const v = qual.map((s) => s[key]).filter(Number.isFinite).sort((a, b) => a - b); return v[v.length >> 1]; };
        console.log(JSON.stringify({
          defocus, exp, bf: sc.ccBackfocusErr, field: sc.ccResidField, coma: sc.ccResidComa, seeing: +(A.seeing ?? 2), tube: +(A.tube ?? 0), tubev: +(A.tubev ?? 0.25), wind: +(A.wind ?? 3), isoK,
          trial: t, budget: budgets[bi], frames: fid, nSamples: samples.length,
          errC: Math.hypot(C[0] - truth.C[0], C[1] - truth.C[1]), errT: Math.hypot(sf.T[0] - truth.T[0], sf.T[1] - truth.T[1]) * 1e3,
          afterC: Math.hypot(...after.C), afterT: Math.hypot(...after.T) * 1e3, startC: Math.hypot(...truth.C), startT: Math.hypot(...truth.T) * 1e3,
          beta: isoK ? m.meas.ccComa : null, curv: sf.curv,
          quality: { donuts: q('blobs'), sat: q('saturated'), medR: q('medR'), ringSNR: q('medRingSNR'), edgeRms: q('medEdgeRms') },
        }));
      }
      bi++;
    }
  }
}
