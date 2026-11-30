// What should "I turned a screw" do with the learnt drift? Synthetic star positions as in drift_stability.mjs (no
// rendering, only core/stability.js). The user turns a screw at t = 200 s (field jump with 7 s of wobble, or a slow
// turn without wobble), then presses the button. Three behaviours of the press:
//   reset    forget everything, the drift too (0.2.1; Touch 'N' Stars button until 0.2.2)
//   keep     forget the references only, keep the drift and its samples (SCT v0.1.0)
//   restart  forget references and samples, keep the drift as the start value and learn it anew without the
//            acceleration limit (core/stability.js restart())
// Counts the frames dropped in the 60 s after the press, and restarts of the window after the press that no mirror
// caused. Usage: node experiments/turned_button.mjs [dt=3.5] [seeds=10]
import { StabilityMonitor } from '../core/stability.js';
import { RNG } from '../core/random.js';

const ARGS = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const ASP = 206265 * 0.00752 / 750; // "/px: 3.76 µm pixels, binning 2, 750 mm
const W = 3124, H = 2088, DT = +(ARGS.dt ?? 3.5), EXP = 2, SEEDS = +(ARGS.seeds ?? 10), AFTER = 60;
const smooth = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));

const press = {
  reset: (m) => m.reset(),
  keep: (m) => { m.last.clear(); m.anchor.clear(); m.settled = m.o.settleFrames; m.disturbed = false; m.jump = false; },
  restart: (m) => m.restart(),
};

function run({ drift = 0, peAmp = 0, pePeriod = 288, turn = null, ramp = null, auto = true, seed = 1, how }) {
  const rng = new RNG(seed);
  const stars = Array.from({ length: 40 }, () => ({ x: 100 + rng.uniform() * (W - 200), y: 100 + rng.uniform() * (H - 200), w: 1 + rng.uniform() * 9 }));
  const mon = new StabilityMonitor();
  const pos = (t) => [drift * t * 0.8 + peAmp * Math.sin(2 * Math.PI * t / pePeriod), drift * t * 0.6];
  const rampAt = (t) => (ramp ? ramp.offset * smooth((t - ramp.t) / ramp.dur) : 0);
  // the press: after the wobble of a quick turn, or when the slow turn is done
  const tPress = turn ? turn.t + 8 : ramp ? ramp.t + ramp.dur + 2 : 200;
  let pressed = false, dropped = 0, frames = 0, falseRestarts = 0;
  for (let t = 0; t < tPress + AFTER + 1e-9; t += DT) {
    if (!pressed && t >= tPress) { press[how](mon); pressed = true; }
    let [ox, oy] = pos(t + EXP / 2);
    const [ax, ay] = pos(t), [bx, by] = pos(t + EXP);
    let motion = Math.hypot(bx - ax, by - ay) / ASP;
    if (turn && t >= turn.t && t < turn.t + 7) motion += 8 / ASP; // wobble for 7 s while turning
    if (turn && t >= turn.t) oy -= turn.offset;
    oy -= rampAt(t + EXP / 2);
    ox += rng.gauss() * 0.5; oy += rng.gauss() * 0.5;
    const points = stars.map((s) => ({ x: s.x + ox / ASP + rng.gauss() * 0.15, y: s.y + oy / ASP + rng.gauss() * 0.15, w: s.w }));
    const nFrame = Math.round(t / DT);
    const focus = auto ? (nFrame % 2 ? 1.5 : -1.5) : 1.5;
    const r = mon.update({ focus, points, smear: 0.05 + 0.4 * motion, arcsecPerPx: ASP, time: t });
    if (pressed) { frames++; if (!r.accept) dropped++; if (r.reset) falseRestarts++; }
  }
  return { frames, dropped, falseRestarts };
}

const scen = [
  { name: 'ohne Drift, Drehung 1°', turn: { t: 200, offset: 11 } },
  { name: 'Drift 0,25″/s, Drehung 1°', drift: 0.25, turn: { t: 200, offset: 11 } },
  { name: 'Drift 0,5″/s, Drehung 1°', drift: 0.5, turn: { t: 200, offset: 11 } },
  { name: 'Drift 0,75″/s, Drehung 1°', drift: 0.75, turn: { t: 200, offset: 11 } },
  { name: 'PE ±20″/288 s, Drehung 1°', drift: 0.1, peAmp: 20, pePeriod: 288, turn: { t: 200, offset: 11 } },
  { name: 'ohne Drift, Haupt 5° langsam (60 s)', ramp: { t: 200, dur: 60, offset: 55 } },
  { name: 'ohne Drift, Fang 3° langsam (40 s)', ramp: { t: 200, dur: 40, offset: 40 } },
  { name: 'Drift 0,5″/s, Haupt 5° langsam', drift: 0.5, ramp: { t: 200, dur: 60, offset: 55 } },
  { name: 'PE ±20″/288 s, Haupt 5° langsam', drift: 0.1, peAmp: 20, pePeriod: 288, ramp: { t: 200, dur: 60, offset: 55 } },
];
const rows = [];
for (const s of scen) for (const auto of [true, false]) {
  const row = { scenario: s.name, workflow: auto ? 'auto' : 'manual' };
  for (const how of Object.keys(press)) {
    let d = 0, f = 0, fr = 0;
    for (let seed = 1; seed <= SEEDS; seed++) { const x = run({ ...s, auto, seed, how }); d += x.dropped; f += x.frames; fr += x.falseRestarts; }
    row[how] = `${(100 * d / f).toFixed(0)} %` + (fr ? ` (${(fr / SEEDS).toFixed(1)} R)` : '');
  }
  rows.push(row);
}
console.log(`frame interval ${DT} s, ${SEEDS} seeds; dropped in the ${AFTER} s after the press (R: window restarts per run after the press)`);
console.table(rows);
