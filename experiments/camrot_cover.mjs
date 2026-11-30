// Experiment: determine the camera rotation from donuts while part of the tube opening is covered (wizard idea).
//
// Every donut is an image of the primary. Holding a card over the edge of the tube opening removes the same
// part of the primary from every donut. Comparing a covered frame with an uncovered one at the same focus gives
// the direction of the missing part on the sensor; the ray tracer says where that part lands for a given camera
// rotation, so the rotation follows. A second step a quarter turn further shows whether the image is mirrored
// (then the sense of the two directions is reversed).
//
// Per case three frames at the same focus (extrafocal): reference, card on the focuser side, card a quarter turn
// counter-clockwise from the focuser (seen from the front). The card's edge is `cover` mm from the tube axis.
// Usage: node experiments/camrot_cover.mjs [bin=4] [seeds=2] [cover=50] [focus=1.5] [rays=6000] [crops=1]
// Output: results/camrot/summary-bin<bin>-cover<cover>.json (+ crops.json with donut cut-outs for the wizard mock-up)
import { mkdirSync, writeFileSync } from 'node:fs';
import { Newtonian, DEFAULT_SCOPE, FAST_SCOPE } from '../core/optics.js';
import { Renderer, makeStarField } from '../core/render.js';
import { ScreenAtmosphere } from '../core/turbulence.js';
import { analyseFrame, subtractBackground } from '../core/analysis.js';

const A = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const BIN = +(A.bin ?? 4), SEEDS = +(A.seeds ?? 2), COVER = +(A.cover ?? 50), FOCUS = +(A.focus ?? 1.5), RAYS = +(A.rays ?? 6000);
const outDir = new URL('../results/camrot/', import.meta.url).pathname;
mkdirSync(outDir, { recursive: true });
const deg = Math.PI / 180;
const wrap = (a) => ((a + 540) % 360) - 180; // degrees to (-180, 180]

/** Newtonian with a card held over the tube opening: rays crossing the opening plane beyond the card's edge
 *  (distance `s` from the tube axis in direction `az`, deg counter-clockwise from the focuser seen from the
 *  front) are blocked like the spider. */
class CoveredNewtonian extends Newtonian {
  constructor(sc, st, cover) { super(sc, st); this.cover = cover; }
  tracePupil(px, py, u, flags, out) {
    const c = this.cover;
    if (c && (flags & 1)) {
      const t = c.z / u[2];
      const x = px + u[0] * t, y = py + u[1] * t;
      if (x * Math.cos(c.az * deg) + y * Math.sin(c.az * deg) > c.s) return 1;
    }
    return super.tracePupil(px, py, u, flags, out);
  }
}

const baseSc = { ...DEFAULT_SCOPE, ...FAST_SCOPE, bin: BIN };
const mis = { pTiltX: 0.35e-3, pTiltY: -0.25e-3, sTiltX: 0.6e-3, sTiltY: -0.45e-3 };
const zFront = (sc) => sc.f - sc.s + 150; // tube opening ~150 mm above the focuser axis

/** Predicted direction (deg, image pixel frame: x right, y down) in which the card's part of the primary lands
 *  in an extrafocal donut at the field centre, for camera rotation camRot. */
function predicted(camRot, az, focus = FOCUS) {
  const n = new Newtonian({ ...baseSc, camRot }, { focus });
  const u = [0, 0, 1], o0 = [0, 0, 0, 0], o1 = [0, 0, 0, 0];
  const r = 0.75 * baseSc.D / 2;
  n.tracePupil(0, 0, u, 0, o0);
  n.tracePupil(r * Math.cos(az * deg), r * Math.sin(az * deg), u, 0, o1);
  const du = o1[0] - o0[0], dv = o1[1] - o0[1];
  return Math.atan2(-dv, du) / deg; // sensor v points up, pixel rows down
}

function bilinear(img, W, H, x, y) {
  const xc = x - 0.5, yc = y - 0.5, ix = Math.floor(xc), iy = Math.floor(yc);
  if (ix < 0 || iy < 0 || ix >= W - 1 || iy >= H - 1) return NaN;
  const fx = xc - ix, fy = yc - iy, p = iy * W + ix;
  return (1 - fx) * (1 - fy) * img[p] + fx * (1 - fy) * img[p + 1] + (1 - fx) * fy * img[p + W] + fx * fy * img[p + W + 1];
}

/** Mean brightness of the outer part of the ring in nAng directions around (cx, cy). */
function ringProfile(img, W, H, cx, cy, rIn, rOut, nAng = 72) {
  const prof = new Float64Array(nAng);
  for (let k = 0; k < nAng; k++) {
    const a = 2 * Math.PI * (k + 0.5) / nAng; let s = 0, m = 0;
    for (let r = rIn; r <= rOut; r += 0.5) { const v = bilinear(img, W, H, cx + r * Math.cos(a), cy + r * Math.sin(a)); if (Number.isFinite(v)) { s += v; m++; } }
    prof[k] = m ? s / m : NaN;
  }
  return prof;
}

/** Direction (deg, pixel frame) of the light missing in `cov` compared with `ref`, summed over all donuts. */
function missingDirection(refFrame, refAn, covFrame, covAn) {
  const ref = subtractBackground(refFrame.data, refFrame.W, refFrame.H).img;
  const cov = subtractBackground(covFrame.data, covFrame.W, covFrame.H).img;
  let vx = 0, vy = 0, used = 0;
  for (const d of refAn.items) {
    // the same donut in the covered frame (its own centre: seeing moves the field a little between frames)
    let best = null, bd = 6;
    for (const e of covAn.items) { const dd = Math.hypot(e.outer.cx - d.outer.cx, e.outer.cy - d.outer.cy); if (dd < bd) { bd = dd; best = e; } }
    if (!best) continue;
    const R = d.outer.R, Ri = d.inner.R, rIn = Ri + 0.45 * (R - Ri), rOut = R - 0.7;
    const pr = ringProfile(ref, refFrame.W, refFrame.H, d.outer.cx, d.outer.cy, rIn, rOut);
    // centre of the covered donut from its hole (the card does not touch the secondary's shadow)
    const cx = best.inner.cx + (d.outer.cx - d.inner.cx), cy = best.inner.cy + (d.outer.cy - d.inner.cy);
    const pc = ringProfile(cov, covFrame.W, covFrame.H, cx, cy, rIn, rOut);
    let sx = 0, sy = 0;
    for (let k = 0; k < pr.length; k++) {
      if (!(pr[k] > 0) || !Number.isFinite(pc[k])) continue;
      const deficit = Math.max(-0.5, Math.min(1, 1 - pc[k] / pr[k]));
      const a = 2 * Math.PI * (k + 0.5) / pr.length;
      sx += deficit * Math.cos(a); sy += deficit * Math.sin(a);
    }
    vx += sx; vy += sy; used++;
  }
  return { angle: Math.atan2(vy, vx) / deg, strength: Math.hypot(vx, vy) / Math.max(1, used), used };
}

/** Camera rotation that best explains the two measured directions, and whether the image looks mirrored. */
function estimate(m1, m2) {
  let best = null;
  for (let c = 0; c < 360; c += 0.25) {
    const e = Math.abs(wrap(m1 - predicted(c, 0))) + Math.abs(wrap(m2 - predicted(c, 90)));
    if (!best || e < best.e) best = { c, e };
  }
  const p1 = predicted(best.c, 0), p2 = predicted(best.c, 90);
  const mirrored = Math.sign(wrap(m2 - m1)) !== Math.sign(wrap(p2 - p1));
  return { camRot: best.c, residual: best.e / 2, mirrored };
}

const flipX = (fr) => {
  const d = new Float32Array(fr.data.length);
  for (let y = 0; y < fr.H; y++) for (let x = 0; x < fr.W; x++) d[y * fr.W + x] = fr.data[y * fr.W + (fr.W - 1 - x)];
  return { ...fr, data: d };
};

const rotations = (A.rot ?? '0,37,90,180,270,313').split(',').map(Number);
const seeings = (A.seeing ?? '1.5,2.5,3.5').split(',').map(Number);
const rows = [];
let crops = null;
const t0 = Date.now();
for (const camRot of rotations) {
  const sc = { ...baseSc, camRot };
  const stars = makeStarField(new Newtonian(sc, mis), 21, { n: 90, magMin: 6.5, magMax: 11, minSepPx: 30 });
  const z = zFront(sc);
  const render = (cover, atm, seed) => new Renderer(new CoveredNewtonian(sc, { ...mis, focus: FOCUS }, cover), { rays: RAYS }).render(stars, atm, { seed, expTime: 2 });
  for (const seeing of seeings) for (let s = 0; s < SEEDS; s++) {
    const atm = new ScreenAtmosphere({ seeing, expTime: 2, steps: 24 }, 100 + s);
    const frames = [null, { z, s: COVER, az: 0 }, { z, s: COVER, az: 90 }].map((cover, i) => { atm.next(3.5); return render(cover, atm, 700 + 10 * s + i); });
    for (const mirror of [false, true]) {
      const fr = mirror ? frames.map(flipX) : frames;
      const an = fr.map((f) => analyseFrame(f));
      const d1 = missingDirection(fr[0], an[0], fr[1], an[1]);
      const d2 = missingDirection(fr[0], an[0], fr[2], an[2]);
      const est = estimate(d1.angle, d2.angle);
      const row = { camRot, seeing, seed: s, mirror, donuts: an[0].items.length, used: d1.used,
        strength1: +d1.strength.toFixed(3), strength2: +d2.strength.toFixed(3),
        estimate: est.camRot, error: +wrap(est.camRot - camRot).toFixed(2), residual: +est.residual.toFixed(2), mirroredDetected: est.mirrored };
      rows.push(row);
      console.log(JSON.stringify(row));
      // donut cut-outs near the field centre for the wizard mock-up (one case)
      if (!crops && !mirror && camRot === 37 && A.crops !== '0') {
        const W = fr[0].W, H = fr[0].H;
        const near = an[0].items.slice().sort((p, q) => Math.hypot(p.outer.cx - W / 2, p.outer.cy - H / 2) - Math.hypot(q.outer.cx - W / 2, q.outer.cy - H / 2)).slice(0, 3);
        crops = { camRot, seeing, binning: BIN, focus: FOCUS, measured: [d1.angle, d2.angle], estimate: est.camRot, donuts: near.map((d) => {
          const half = Math.ceil(d.outer.R * 1.25), size = 2 * half;
          const imgs = fr.map((f) => { const img = subtractBackground(f.data, f.W, f.H).img; const v = new Float32Array(size * size);
            for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) { const X = Math.round(d.outer.cx) - half + x, Y = Math.round(d.outer.cy) - half + y; v[y * size + x] = X >= 0 && Y >= 0 && X < W && Y < H ? img[Y * W + X] : 0; }
            return v; });
          const max = Math.max(...imgs.flatMap((v) => Array.from(v))) || 1;
          return { size, frames: imgs.map((v) => Buffer.from(Uint8Array.from(v, (x) => Math.max(0, Math.min(255, Math.round(255 * x / max))))).toString('base64')) };
        }) };
        writeFileSync(outDir + 'crops.json', JSON.stringify(crops));
      }
    }
  }
}
// summary
const ok = rows.filter((r) => !r.mirror), mir = rows.filter((r) => r.mirror);
const rms = (a) => Math.sqrt(a.reduce((t, r) => t + r.error * r.error, 0) / Math.max(1, a.length));
const summary = {
  bin: BIN, cover: COVER, focus: FOCUS, rays: RAYS, cases: ok.length, seconds: Math.round((Date.now() - t0) / 1000),
  rmsErrorDeg: +rms(ok).toFixed(2), maxErrorDeg: +Math.max(...ok.map((r) => Math.abs(r.error))).toFixed(2),
  bySeeing: Object.fromEntries(seeings.map((sv) => [sv, +rms(ok.filter((r) => r.seeing === sv)).toFixed(2)])),
  mirrorFalseAlarms: ok.filter((r) => r.mirroredDetected).length, mirrorDetected: `${mir.filter((r) => r.mirroredDetected).length}/${mir.length}`,
  rows,
};
writeFileSync(outDir + `summary-bin${BIN}-cover${COVER}.json`, JSON.stringify(summary, null, 1));
console.log(JSON.stringify({ ...summary, rows: undefined }, null, 1));
