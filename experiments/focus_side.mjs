// Can the focus side be read from the frames themselves? (manual focusing without a focuser; check of the
// focuser direction). Uses the web demo's simulator with seeing.
//   reading   3 reference frames at +1.5 mm, then single frames on the same / the other side at 0.8-2.5 mm:
//             readFocusSide must name the side or stay undecided, never name the wrong one
//   orient.   both-side window with correct and with swapped side labels: focusOrientation ~ +1 / -1
// Usage: node experiments/focus_side.mjs seeds=2
import { SimEngine } from '../demo/engine.js';
import { analyseFrame } from '../core/analysis.js';
import { donutSamples, holeSlope, readFocusSide, fitHoleField, focusOrientation } from '../core/fieldfit.js';

const A = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const seeds = +(A.seeds ?? 2);
const TESTS = [0.8, 1.0, 1.5, 2.0, 2.5];
const summary = [];

for (const scopeKey of ['f5', 'f375']) for (const [cc, backfocus] of [[true, 0], [true, 1.5], [false, 0]]) {
  const tally = { right: 0, undecided: 0, wrong: 0, orientOk: 0, orientN: 0, scores: [] };
  for (let seed = 1; seed <= seeds; seed++) {
    const e = new SimEngine({ seed, scopeKey });
    e.set({ cc, backfocus });
    const u = (a) => e.rng.uniform(-a, a) * 1e-3;
    e.set({ truth: { pTiltX: u(0.6), pTiltY: u(0.6), sTiltX: u(1), sTiltY: u(1), camTiltY: u(0.2), camTiltZ: u(0.2) } });
    const model = e.session.model;
    const frame = (focus, label = focus) => {
      const r = e._renderer(focus);
      e.atm.next(e.exp + 1.5);
      const fr = r.render(e.stars, e.atm, { seed: 1000 + e.frameNo++, expTime: e.exp, scintillation: false });
      return donutSamples(analyseFrame(fr), { id: e.frameNo, focus: label }, { pixMM: r.scope.pixMM });
    };
    const refs = [1.5, 1.5, 1.5].map((f) => ({ ...holeSlope(frame(f), model), side: 1 }));
    const opts = cc ? {} : { maxRhoRatio: 1.35 };
    for (const sgn of [1, -1]) for (const d of TESTS) {
      const s = holeSlope(frame(sgn * d), model);
      const r = s && readFocusSide(s, refs, model.parallax, opts);
      const k = !r || r.side === 0 ? 'undecided' : r.side === sgn ? 'right' : 'wrong';
      tally[k]++;
      tally.scores.push(`${(sgn * d).toFixed(1)}:${r ? r.score.toFixed(2) : '-'}±${r ? r.err.toFixed(2) : '-'}`);
    }
    // orientation from a both-side window (3 + 3 frames), labels right and swapped
    const both = [1.5, -1.5, 1.5, -1.5, 1.5, -1.5];
    const S = both.map((f) => ({ f, s: frame(f) }));
    for (const swap of [1, -1]) {
      const samples = S.flatMap(({ s }) => s.map((x) => ({ ...x, side: x.side * swap })));
      const hf = fitHoleField(samples, model, { radialComaOnly: cc });
      const o = hf ? focusOrientation(hf.parallax, model.parallax) : NaN;
      tally.orientN++;
      if (Math.sign(o) === swap && Math.abs(o) > 0.5) tally.orientOk++;
      tally.scores.push(`orient(${swap > 0 ? 'right' : 'swapped'}):${o.toFixed(2)}`);
    }
  }
  const row = { scopeKey, cc, backfocus, ...tally };
  summary.push(row);
  console.log(`${scopeKey} cc=${cc} backfocus=${backfocus}: right ${tally.right}, undecided ${tally.undecided}, wrong ${tally.wrong}; orientation ${tally.orientOk}/${tally.orientN}`);
  console.log('  ' + tally.scores.join('  '));
}
const wrong = summary.reduce((t, r) => t + r.wrong, 0);
console.log(wrong ? `WRONG READINGS: ${wrong}` : 'no wrong readings');
