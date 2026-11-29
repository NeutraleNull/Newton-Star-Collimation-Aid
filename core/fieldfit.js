// Field models: from the measured donuts of many frames to the quantities the solver needs:
//   C  coma-free point (mm on the sensor)        -> primary mirror
//   H  point where the secondary's shadow sits centred in the donut (mm)
//   T  tilt of the best-focus surface against the sensor (rad) -> secondary mirror / camera
//   plus the residual coma of the coma corrector and the field curvature.
// The C# port (nina/src/CollimationNewt.Core/Fit/FieldFit.cs) mirrors it, with the same names.
//
// The idea in plain words:
// * Every donut is a defocused star: its outer rim is the image of the primary, the hole in it is the shadow of
//   the secondary. Two numbers per donut matter: how far the hole is off the donut's centre, and how big the
//   donut is.
// * The hole offset has three causes. (1) Parallax: the shadow is cast from a different height than the rim, so
//   it shifts across the field, and the shift flips direction between inside and outside focus. (2) Coma, from a
//   tilted primary: it pushes the hole the same way on both sides of focus. (3) A constant offset (where the
//   secondary sits). Fitting all donuts of the field at once separates the three: what flips with the focus side
//   is the shadow, what does not is coma (see docs/method.md, section 3).
// * The donut size grows with the distance from focus. If it changes steadily across the field, the sensor is
//   tilted against the focal surface: that is T.
//
// Names and the symbols of docs/method.md:
//   side          σ   +1 outside focus (extrafocal), −1 inside
//   donut scale   ρ   donut radius / primary radius = how far out of focus (relative)
//   parallax      G   2×2: shadow shift per mm of field position, per unit of σρ
//   shadowOffset  g0  constant part of the shadow shift, per unit of σρ; H = −G⁻¹·g0
//   comaGradient  K   2×2: hole shift from coma per mm of field position (with a corrector: none, K = 0)
//   comaOffset    c0  constant hole shift from coma; C = −K⁻¹·c0, or C = c0 / k with a corrector
// 2×2 matrices are arrays in reading order [xx, xy, yx, yy].
// A donut sample: {q: field position (mm), h: hole offset (mm), R: rim radius (mm), eR, eh: errors, side, frame, clip}.
import { lstsq, lstsqCov, Newtonian } from './optics.js';

export function pixToSensor(x, y, W, H, pixMM) { return [(x - W / 2) * pixMM, (H / 2 - y) * pixMM]; }
export function vecPixToSensor(dx, dy, pixMM) { return [dx * pixMM, -dy * pixMM]; }

const inv2 = (m) => { const d = m[0] * m[3] - m[1] * m[2]; return [m[3] / d, -m[1] / d, -m[2] / d, m[0] / d]; };
const mv = (m, v) => [m[0] * v[0] + m[1] * v[1], m[2] * v[0] + m[3] * v[1]];

// Convert analysed donuts of one frame into field samples
export function donutSamples(an, frameInfo, scope) {
  const pix = scope.pixMM;
  const side = Math.sign(frameInfo.focus);
  return an.items.filter((d) => d.inner).map((d) => {
    const q = pixToSensor(d.outer.cx, d.outer.cy, an.W, an.H, pix);
    const h = vecPixToSensor(d.inner.cx - d.outer.cx, d.inner.cy - d.outer.cy, pix);
    const eh = Math.hypot(d.inner.ex, d.inner.ey, d.outer.ex, d.outer.ey) * pix;
    return { q, h, R: d.outer.R * pix, eR: d.outer.eR * pix, eh, side, frame: frameInfo.id, asym: d.asym, clip: d.outer.clipFrac };
  });
}

// Weighted least squares that drops outliers: fit, drop every sample whose residual is more than `clip` robust
// standard deviations (1.48 · median residual), fit again (at most `iters` times). build(sample) -> its equations
// [coefficients, value, weight].
function robustFit(build, samples, nPar, clip = 3.5, iters = 4) {
  let use = samples.map(() => true), sol = null, rows, rhs, wts, chi = 1;
  for (let it = 0; it < iters; it++) {
    rows = []; rhs = []; wts = [];
    samples.forEach((s, k) => { if (use[k]) for (const [r, y, w] of build(s)) { rows.push(r); rhs.push(y); wts.push(w); } });
    if (rows.length < nPar + 2) return null;
    sol = lstsq(rows, rhs, wts);
    // normalised residual per sample
    const res = samples.map((s) => {
      let r2 = 0;
      for (const [r, y, w] of build(s)) { let p = 0; for (let i = 0; i < nPar; i++) p += r[i] * sol[i]; r2 += w * (y - p) ** 2; }
      return Math.sqrt(r2);
    });
    const ur = res.filter((_, k) => use[k]).sort((a, b) => a - b);
    const med = ur[ur.length >> 1] || 1;
    let changed = false;
    samples.forEach((_, k) => { const u = res[k] < clip * 1.48 * med; if (u !== use[k]) changed = true; use[k] = u; });
    // reduced chi^2 for error scaling
    let ss = 0, n = 0;
    samples.forEach((s, k) => { if (use[k]) for (const [r, y, w] of build(s)) { let p = 0; for (let i = 0; i < nPar; i++) p += r[i] * sol[i]; ss += w * (y - p) ** 2; n++; } });
    chi = ss / Math.max(1, n - nPar);
    if (!changed) break;
  }
  const cov = lstsqCov(rows, wts).map((r) => r.map((v) => v * chi));
  return { sol, cov, used: use.filter(Boolean).length, chi };
}

// Hole offsets of frames on both sides of focus:
//   hole offset = σρ·(G·q + g0) + K·q + c0      (q: field position)
// G: parallax of the secondary's shadow, K: coma gradient (with a coma corrector K = 0).
// Options: fixedParallax / fixedComaGradient (2×2, e.g. from theory) -> fewer unknowns;
// radialComaOnly: K = k·I (with a coma corrector: only its residual coma, from a wrong spacing).
export function fitHoleField(samples, scope, opts = {}) {
  const mirrorRadius = scope.sc.D / 2;
  const o = { fixedParallax: null, fixedComaGradient: null, radialComaOnly: false, floor: 0.4e-3, ...opts };
  const freeParallax = !o.fixedParallax, freeComa = !o.fixedComaGradient;
  // positions of the parameter groups in the parameter vector
  const at = {}; let n = 0;
  if (freeParallax) at.parallax = (n += 4) - 4;
  at.shadow = (n += 2) - 2;
  if (freeComa) { const nK = o.radialComaOnly ? 1 : 4; at.comaGradient = (n += nK) - nK; }
  at.coma = (n += 2) - 2;
  const build = (s) => {
    const scale = s.side * s.R / mirrorRadius; // σρ: signed distance from focus
    const w = 1 / (s.eh * s.eh + o.floor * o.floor);
    const out = [];
    for (let axis = 0; axis < 2; axis++) {
      const r = new Array(n).fill(0);
      let y = s.h[axis];
      if (freeParallax) { r[at.parallax + 2 * axis] = scale * s.q[0]; r[at.parallax + 2 * axis + 1] = scale * s.q[1]; }
      else y -= scale * (o.fixedParallax[2 * axis] * s.q[0] + o.fixedParallax[2 * axis + 1] * s.q[1]);
      r[at.shadow + axis] = scale;
      if (freeComa && o.radialComaOnly) r[at.comaGradient] = s.q[axis];
      else if (freeComa) { r[at.comaGradient + 2 * axis] = s.q[0]; r[at.comaGradient + 2 * axis + 1] = s.q[1]; }
      else y -= o.fixedComaGradient[2 * axis] * s.q[0] + o.fixedComaGradient[2 * axis + 1] * s.q[1];
      r[at.coma + axis] = 1;
      out.push([r, y, w]);
    }
    return out;
  };
  const fit = robustFit(build, samples, n);
  if (!fit) return null;
  const p = fit.sol;
  const parallax = freeParallax ? p.slice(at.parallax, at.parallax + 4) : o.fixedParallax;
  const comaGradient = freeComa
    ? (o.radialComaOnly ? [p[at.comaGradient], 0, 0, p[at.comaGradient]] : p.slice(at.comaGradient, at.comaGradient + 4))
    : o.fixedComaGradient;
  const shadowOffset = [p[at.shadow], p[at.shadow + 1]], comaOffset = [p[at.coma], p[at.coma + 1]];
  const parallaxInv = inv2(parallax);
  const Hp = mv(parallaxInv, shadowOffset).map((v) => -v);
  const covShadow = [[fit.cov[at.shadow][at.shadow], fit.cov[at.shadow][at.shadow + 1]], [fit.cov[at.shadow + 1][at.shadow], fit.cov[at.shadow + 1][at.shadow + 1]]];
  const covComa = [[fit.cov[at.coma][at.coma], fit.cov[at.coma][at.coma + 1]], [fit.cov[at.coma + 1][at.coma], fit.cov[at.coma + 1][at.coma + 1]]];
  const eH = propagate(parallaxInv, covShadow);
  const eComaOffset = [Math.sqrt(Math.max(0, covComa[0][0])), Math.sqrt(Math.max(0, covComa[1][1]))];
  const result = { parallax, comaGradient, shadowOffset, comaOffset, eComaOffset, H: Hp, eH, used: fit.used, chi: fit.chi };
  if (freeComa && o.radialComaOnly) result.eComaGradient = Math.sqrt(Math.max(0, fit.cov[at.comaGradient][at.comaGradient]));
  const detK = comaGradient[0] * comaGradient[3] - comaGradient[1] * comaGradient[2];
  if (Math.abs(detK) > 1e-12) {
    const comaInv = inv2(comaGradient);
    result.C = mv(comaInv, comaOffset).map((v) => -v);
    result.eC = propagate(comaInv, covComa);
  }
  return result;
}

// 1-sigma errors of x = A y given cov(y)
function propagate(A, cov) {
  return [0, 1].map((i) => {
    let v = 0;
    for (let j = 0; j < 2; j++) for (let k = 0; k < 2; k++) v += A[2 * i + j] * cov[j][k] * A[2 * i + k];
    return Math.sqrt(Math.max(v, 0));
  });
}

// Donut sizes: σ·R·2N = focus of the frame + s·q + κ·|q|² (q: field position). The tilt of the best-focus
// surface (same convention as Newtonian.focalSurface) is T = −s, κ the field curvature; every frame gets its own focus.
export function fitSizeField(samples, scope, opts = {}) {
  const N2 = 2 * scope.sc.f / scope.sc.D;
  const frames = [...new Set(samples.map((s) => s.frame))];
  const nf = frames.length;
  const o = { floor: 0.3e-3, curvature: true, ...opts };
  const n = nf + (o.curvature ? 3 : 2);
  const build = (s) => {
    const r = new Array(n).fill(0);
    r[frames.indexOf(s.frame)] = 1;
    r[nf] = s.q[0]; r[nf + 1] = s.q[1];
    if (o.curvature) r[nf + 2] = s.q[0] ** 2 + s.q[1] ** 2;
    const e = (s.eR ?? 0) * N2;
    return [[r, s.side * s.R * N2, 1 / (e * e + (o.floor * N2) ** 2)]];
  };
  const fit = robustFit(build, samples, n);
  if (!fit) return null;
  const p = fit.sol;
  return {
    T: [-p[nf], -p[nf + 1]], eT: [Math.sqrt(Math.max(0, fit.cov[nf][nf])), Math.sqrt(Math.max(0, fit.cov[nf + 1][nf + 1]))],
    curv: o.curvature ? p[nf + 2] : 0, focus: frames.map((f, i) => ({ frame: f, focus: p[i] })), used: fit.used, chi: fit.chi,
  };
}

// Theoretical parallax matrix of the secondary's shadow: shadow shift = σρ·(G·q + g0),
// G = -E_z * O * M^-1 (O: pupil -> image orientation at extra focus, M: plate scale).
export function theoryG(sc) {
  const s = new Newtonian(sc, { focus: 1 });
  const out = [0, 0, 0, 0], u = [0, 0, 1];
  const pts = [[0, 0], [10, 0], [0, 10]].map(([x, y]) => { s.tracePupil(x, y, u, 0, out); return [out[0], out[1]]; });
  const L = [(pts[1][0] - pts[0][0]) / 10, (pts[2][0] - pts[0][0]) / 10, (pts[1][1] - pts[0][1]) / 10, (pts[2][1] - pts[0][1]) / 10];
  const a = s.sc.D / 2, rho = Math.sqrt(Math.abs(L[0] * L[3] - L[1] * L[2])); // R/a for focus 1 mm
  const O = L.map((v) => v / rho);
  const { Minv } = s.plateScale();
  const Ez = s.sE[2];
  const OM = [O[0] * Minv[0] + O[1] * Minv[2], O[0] * Minv[1] + O[1] * Minv[3], O[2] * Minv[0] + O[3] * Minv[2], O[2] * Minv[1] + O[3] * Minv[3]];
  return OM.map((v) => -Ez * v);
}

// Hole-offset fit when all frames are on ONE side of focus (parallax G fixed to theory):
//   hole offset − σρ·G·q = k·q + σρ·g0 + c0     (k: radial coma of the corrector)
// With several defocus distances ρ varies and g0, c0 separate ("two").
// With a single distance only combinedOffset d0 = σρ·g0 + c0 is measurable ("single").
export function fitHoleFieldOneSide(samples, scope, G, opts = {}) {
  const mirrorRadius = scope.sc.D / 2, a = mirrorRadius;
  const o = { floor: 0.4e-3, minRhoRatio: 1.35, ...opts };
  const rhos = samples.map((s) => s.R / a).sort((x, y) => x - y);
  const r10 = rhos[Math.floor(rhos.length * 0.1)], r90 = rhos[Math.floor(rhos.length * 0.9)];
  const separable = r90 / r10 >= o.minRhoRatio;
  const n = separable ? 5 : 3;
  const build = (s) => {
    const scale = s.side * s.R / a;
    const w = 1 / (s.eh * s.eh + o.floor * o.floor);
    const out = [];
    for (let c = 0; c < 2; c++) {
      const r = new Array(n).fill(0);
      const y = s.h[c] - scale * (G[2 * c] * s.q[0] + G[2 * c + 1] * s.q[1]);
      r[0] = s.q[c]; // radial coma
      if (separable) { r[1 + c] = scale; r[3 + c] = 1; } else r[1 + c] = 1;
      out.push([r, y, w]);
    }
    return out;
  };
  const fit = robustFit(build, samples, n);
  if (!fit) return null;
  const p = fit.sol, cv = fit.cov;
  const res = { separable, radialComa: p[0], eRadialComa: Math.sqrt(Math.max(0, cv[0][0])), used: fit.used, chi: fit.chi };
  res.side = Math.sign(samples[0].side);
  res.meanDonutScale = samples.reduce((t, s) => t + s.R / a, 0) / samples.length;
  if (separable) {
    res.shadowOffset = [p[1], p[2]]; res.comaOffset = [p[3], p[4]];
    res.eComaOffset = [Math.sqrt(Math.max(0, cv[3][3])), Math.sqrt(Math.max(0, cv[4][4]))];
    const parallaxInv = inv2(G);
    res.H = mv(parallaxInv, res.shadowOffset).map((v) => -v);
    res.eH = propagate(parallaxInv, [[cv[1][1], cv[1][2]], [cv[2][1], cv[2][2]]]);
  } else {
    res.combinedOffset = [p[1], p[2]];
    res.eCombinedOffset = [Math.sqrt(Math.max(0, cv[1][1])), Math.sqrt(Math.max(0, cv[2][2]))];
  }
  return res;
}

// ---- Which side of focus? (manual focusing without a focuser, focuser direction check) ----
// The secondary's shadow moves across the field with the parallax term σρ·G·q, the coma term K·q
// does not change sign with the focus side. The linear part of the hole offsets of one frame,
//   h = A·q + d,   A = σρ·G + K   (A: the slope),
// therefore changes by (ρ − ρ_r)·G between two frames on the same side and by (ρ + ρ_r)·G
// between frames on opposite sides (up to the common sign σ).

/** Linear part A (the slope, 2×2) of the hole offsets of one frame, its covariance and the median donut scale ρ = R/a. */
export function holeSlope(samples, scope, opts = {}) {
  const o = { floor: 0.4e-3, minSamples: 12, ...opts };
  if (samples.length < o.minSamples) return null;
  const a = scope.sc.D / 2;
  const build = (s) => {
    const w = 1 / (s.eh * s.eh + o.floor * o.floor);
    return [0, 1].map((c) => {
      const r = [0, 0, 0, 0, 0, 0];
      r[2 * c] = s.q[0]; r[2 * c + 1] = s.q[1]; r[4 + c] = 1;
      return [r, s.h[c], w];
    });
  };
  const fit = robustFit(build, samples, 6);
  if (!fit || fit.used < o.minSamples) return null;
  const rhos = samples.map((s) => s.R / a).sort((x, y) => x - y);
  return { slope: fit.sol.slice(0, 4), slopeCov: fit.cov.slice(0, 4).map((r) => r.slice(0, 4)), donutScale: rhos[rhos.length >> 1], n: fit.used };
}

const dotG = (A, G) => A.reduce((t, v, i) => t + v * G[i], 0);
/** Error of <A, G>/|G|^2 from the covariance of A. */
function projErr(cov, G) {
  let v = 0;
  for (let i = 0; i < 4; i++) for (let j = 0; j < 4; j++) v += G[i] * cov[i][j] * G[j];
  const gg = dotG(G, G);
  return Math.sqrt(Math.max(0, v)) / gg;
}

/**
 * Focus side of a frame (its holeSlope) from reference frames whose side is known: refs [{slope, slopeCov, donutScale, side}].
 * Per reference v = (|p| - max(rho, rho_r)) / min(rho, rho_r) with p = <A - A_r, G>/|G|^2 is -1 for the same
 * side and +1 for the other side. maxRhoRatio: only compare frames with similar donut size (without a coma
 * corrector the coma term depends on the defocus too). Returns {side, score (+-1 = side), err} or null.
 */
export function readFocusSide(cur, refs, G, opts = {}) {
  const o = { maxRhoRatio: Infinity, minScore: 0.5, minSignif: 4, ...opts };
  const gg = dotG(G, G), eCur = projErr(cur.slopeCov, G);
  let sum = 0, n = 0, eRef2 = 0, lo = 0;
  for (const r of refs) {
    const ratio = cur.donutScale / r.donutScale;
    if (!(ratio <= o.maxRhoRatio && ratio >= 1 / o.maxRhoRatio)) continue;
    const p = cur.slope.reduce((t, v, i) => t + (v - r.slope[i]) * G[i], 0) / gg;
    const l = Math.min(cur.donutScale, r.donutScale), h = Math.max(cur.donutScale, r.donutScale);
    sum += -r.side * (Math.abs(p) - h) / l;
    eRef2 += projErr(r.slopeCov, G) ** 2; lo += l; n++;
  }
  if (!n) return null;
  const score = sum / n, err = Math.sqrt(eCur ** 2 + eRef2 / n / n) / (lo / n);
  const side = Math.abs(score) >= o.minScore && Math.abs(score) >= o.minSignif * err ? Math.sign(score) : 0;
  return { side, score, err };
}

/** Orientation of the focus sides from a both-side hole fit: <G_fit, G>/|G|^2 is +1, or -1 if every frame
 *  carried the wrong side (user defocused inwards first, focuser direction reversed). */
export function focusOrientation(Gfit, G) { return dotG(Gfit, G) / dotG(G, G); }
