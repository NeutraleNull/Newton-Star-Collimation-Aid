// Colour camera (IMX571, RGGB) vs. mono, 200/640 f/3.2 (a user report): donuts found and shake-protection verdicts.
// Usage: node experiments/colour_camera.mjs mode=mono|cell2|bayer2|bayer1|cell1sp|mono1sp|bayer1sp seed=1 n=12 focus=1.2 seeing=wind exp=2 [v=1]
//   mono     mono sensor, 2x2 binning (reference)
//   cell2    colour sensor, the driver sums each RGGB cell when binning 2x2 (pattern gone; = plugin super-pixel at 1x1)
//   bayer2   colour sensor, 2x2 binning that keeps the colour mosaic (same-colour binning)
//   bayer1   colour sensor, 1x1: the raw mosaic as N.I.N.A. hands it to the plugin
//   cell1sp  colour light without a mosaic (uniform filter factor), read 1x1, then 2x2 mean
//   mono1sp  mono sensor read 1x1, then 2x2 mean (software binning without colour: separates the two effects)
//   bayer1sp colour sensor read 1x1, then 2x2 super-pixel (mean of R, G, G, B) before the analysis: the plugin's step since v0.2.4
//            (SoftwareBinning.BlockMean, here without its saturation rule)
const R = '../';
const { SimEngine } = await import(R + 'demo/engine.js');
const { analyseFrame } = await import(R + 'core/analysis.js');
const { Renderer } = await import(R + 'core/render.js');
const A = Object.fromEntries(process.argv.slice(2).map((a) => a.split('=')));
const mode = A.mode ?? 'bayer2', seed = +(A.seed ?? 1), N = +(A.n ?? 12), focus = +(A.focus ?? 1.2);
// signal per pixel relative to the mono sensor: a G2 star and a light-polluted sky through the RGGB filters
const STAR = [0.23, 0.42, 0.27], SKY = [0.27, 0.42, 0.23];
const avg = (c) => (c[0] + 2 * c[1] + c[2]) / 4;
const cfa = mode.startsWith('mono') ? null : mode.startsWith('cell') ? { star: Array(3).fill(avg(STAR)), sky: Array(3).fill(avg(SKY)) } : { star: STAR, sky: SKY };
const bin = mode.endsWith('1') || mode.endsWith('1sp') ? 1 : 2;
const e = new SimEngine({ seed, workflow: 'manual', seeing: A.seeing ?? 'wind', exp: +(A.exp ?? 2), focus });
e.sc = { ...e.sc, name: '200/640 f/3.2', D: 200, f: 640, secMinor: 75, secOffset: 5.5, s: 200, bin };
e._buildOptics(true);
e._renderer = (fc) => { const k = fc.toFixed(2); if (!e.renderers.has(k)) e.renderers.set(k, new Renderer(e.real.clone({ focus: fc }), { rays: 4000 * (bin === 1 ? 4 : 1), raysFocus: 1500 })); return e.renderers.get(k); };
const superPixel = (fr) => { const W = fr.W >> 1, H = fr.H >> 1, d = new Float32Array(W * H); for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) { const i = 2 * y * fr.W + 2 * x; d[y * W + x] = (fr.data[i] + fr.data[i + 1] + fr.data[i + fr.W] + fr.data[i + fr.W + 1]) / 4; } return { ...fr, data: d, W, H }; };
const rows = [];
for (let i = 0; i < N; i++) {
  const r = e._renderer(focus);
  e.atm.next(e.exp + 1.5);
  let fr = r.render(e.stars, e.atm, { seed: 1000 + i, expTime: e.exp, focusMode: false, scintillation: false, cfa });
  let pixMM = r.scope.pixMM;
  if (mode.endsWith('1sp')) { fr = superPixel(fr); pixMM *= 2; }
  const an = analyseFrame(fr);
  const m = e.session.addFrame(an, { id: i, focus, exp: e.exp, pixMM, time: e.atm.t });
  const s = m.stability, st = an.stats;
  rows.push({ i, blobs: st.blobs, donuts: an.items.length, sat: st.saturated, shape: st.shape, fit: st.fitFail, smear: +(st.edgeSmear ?? NaN).toFixed(2), state: s.state, reason: s.reason, shift: s.shiftArcsec == null ? null : +s.shiftArcsec.toFixed(2) });
}
const med = (a) => { const v = a.filter(Number.isFinite).sort((p, q) => p - q); return v.length ? v[v.length >> 1] : NaN; };
console.log(JSON.stringify({ mode, seed, seeing: A.seeing ?? 'wind', focus, blobs: med(rows.map((r) => r.blobs)), donuts: med(rows.map((r) => r.donuts)), dropped: rows.filter((r) => r.state !== 'stable').length, of: N,
  reasons: rows.reduce((o, r) => (r.reason ? ((o[r.reason] = (o[r.reason] ?? 0) + 1), o) : o), {}), accepted0: rows.filter((r) => r.state === 'stable' && r.donuts === 0).length }));
if (A.v) console.table(rows);
