// Export test fixtures for the C# port: simulated frames (uint16 raw) + truth + results of the
// JS pipeline, plus optical-model reference values. Output: nina/tests/fixtures/
import { Newtonian, DEFAULT_SCOPE, FAST_SCOPE } from '../core/optics.js';
import { Renderer, makeStarField } from '../core/render.js';
import { ScreenAtmosphere } from '../core/turbulence.js';
import { analyseFrame } from '../core/analysis.js';
import { donutSamples } from '../core/fieldfit.js';
import { makeModel, measure } from '../core/session.js';
import { mkdirSync, writeFileSync } from 'node:fs';

const outDir = new URL('../nina/tests/fixtures/', import.meta.url).pathname;
mkdirSync(outDir, { recursive: true });
const sc = { ...DEFAULT_SCOPE, ...FAST_SCOPE, bin: 4, ccBackfocusErr: 1.5 };
const toCs = (s) => ({
  Name: s.name, D: s.D, F: s.f, SecMinor: s.secMinor, SecOffset: s.secOffset, HolderRadius: s.holderRadius, SpiderVanes: s.spiderVanes,
  SpiderWidth: s.spiderWidth, SpiderAngle: s.spiderAngle, TubeRadius: s.tubeRadius, FocuserRadius: s.focuserRadius, FocuserLength: s.focuserLength,
  S: s.s, SecPivotHeight: s.secPivotHeight, PrimaryPivotDepth: s.primaryPivotDepth, Pixel: s.pixel, Bin: s.bin, Nx: s.nx, Ny: s.ny, CamRot: s.camRot,
  Cc: s.cc, Lambda: s.lambda,
});
// the analysis model does not know the back-focus error of the real telescope
const model = { ...sc, ccBackfocusErr: 0 };
const mod = makeModel(model);
const { J, kC, parallax: G } = mod;
const mis = { pTiltX: 0.35e-3, pTiltY: -0.25e-3, sTiltX: 0.6e-3, sTiltY: -0.45e-3 };
const base = new Newtonian(sc, mis);
const truth = base.truth();
const stars = makeStarField(base, 21, { n: 90, magMin: 6.5, magMax: 11, minSepPx: 30 });

const scenarios = { both: [1.5, -1.5, 1.5, -1.5, 1.5, -1.5], single: [1.5, 1.5, 1.5, 1.5], two: [1.0, 2.0, 1.0, 2.0] };
const fixtures = { scope: toCs(model), truth: { C: truth.C, H: truth.H, T: truth.T, mis }, scenarios: {} };
for (const [name, plan] of Object.entries(scenarios)) {
  const atm = new ScreenAtmosphere({ seeing: 2, expTime: 2, steps: 24 }, 77);
  const rend = new Map();
  const samples = [], frames = [];
  plan.forEach((f, i) => {
    if (!rend.has(f)) rend.set(f, new Renderer(base.clone({ focus: f }), { rays: 5000 }));
    atm.next(3.5);
    const fr = rend.get(f).render(stars, atm, { seed: 500 + i, expTime: 2 });
    const file = `${name}_${i}.u16`;
    const buf = Buffer.alloc(fr.W * fr.H * 2);
    for (let k = 0; k < fr.W * fr.H; k++) buf.writeUInt16LE(Math.round(fr.data[k]), 2 * k);
    writeFileSync(outDir + file, buf);
    const an = analyseFrame(fr);
    samples.push(...donutSamples(an, { id: i, focus: f }, rend.get(f).scope));
    frames.push({ file, W: fr.W, H: fr.H, focus: f, exp: 2, jsDonuts: an.items.length });
  });
  // the same measurement as the demo and the plugin session (core/session.js)
  const m = measure(samples, mod);
  const res = {
    mode: m.measMode, C: m.meas.C, eC: m.meas.eC, H: m.meas.H, T: m.meas.T, eT: m.meas.eT, ccComa: m.meas.ccComa,
    est: m.est.est, sysC: m.meas.sysC, advice: m.advice, nSamples: samples.length,
  };
  fixtures.scenarios[name] = { frames, js: res };
  console.log(name, res.mode, 'C', res.C.map((v) => v.toFixed(3)), 'truth', truth.C.map((v) => v.toFixed(3)), 'T', res.T.map((v) => (v * 1e3).toFixed(2)), 'samples', samples.length);
}
// optical model reference values
const states = [{}, { pTiltX: 1e-3 }, { sTiltY: 1e-3 }, { pTiltY: -0.5e-3, sTiltX: 0.7e-3, camTiltY: 0.3e-3 }];
fixtures.optics = {
  default: states.map((st) => ({ state: st, truth: (({ C, H, T, curv }) => ({ C, H, T, curv }))(new Newtonian(DEFAULT_SCOPE, st).truth()) })),
  fast: states.map((st) => ({ state: st, truth: (({ C, H, T, curv }) => ({ C, H, T, curv }))(new Newtonian(model, st).truth()) })),
  theoryG: G, kC, jacobianFast: J.cols,
};
writeFileSync(outDir + 'fixtures.json', JSON.stringify(fixtures, null, 1));
console.log('written', outDir);
