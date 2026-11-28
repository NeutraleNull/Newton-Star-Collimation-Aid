// Field models: turn per-star measurements into the collimation observables
//   C = coma-free point (sensor mm), H = shadow-centred point (sensor mm), T = focal-plane tilt (rad)
import { lstsq, lstsqCov, Newtonian } from './optics.js';

export function pixToSensor(x, y, W, H, pixMM) { return [(x - W / 2) * pixMM, (H / 2 - y) * pixMM]; }
export function vecPixToSensor(dx, dy, pixMM) { return [dx * pixMM, -dy * pixMM]; }

const inv2 = (m) => { const d = m[0] * m[3] - m[1] * m[2]; return [m[3] / d, -m[1] / d, -m[2] / d, m[0] / d]; };
const mv = (m, v) => [m[0] * v[0] + m[1] * v[1], m[2] * v[0] + m[3] * v[1]];

// Convert analysed donuts of one frame into field samples
export function donutSamples(an, frameInfo, scope) {
  const pix = scope.pixMM;
  const sgn = Math.sign(frameInfo.focus);
  return an.items.filter((d) => d.inner).map((d) => {
    const q = pixToSensor(d.outer.cx, d.outer.cy, an.W, an.H, pix);
    const h = vecPixToSensor(d.inner.cx - d.outer.cx, d.inner.cy - d.outer.cy, pix);
    const eh = Math.hypot(d.inner.ex, d.inner.ey, d.outer.ex, d.outer.ey) * pix;
    return { q, h, R: d.outer.R * pix, eR: d.outer.eR * pix, eh, sigma: sgn, frame: frameInfo.id, asym: d.asym, clip: d.outer.clipFrac };
  });
}

// Iteratively reweighted / clipped linear least squares on 2-component data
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

// Hole-offset field:
//   h = sigma * (R/a) * (G q + g0) + K q + c0
// G: geometric parallax of the obstruction shadow, K: coma gradient. With a coma corrector K = 0.
// Options: G / K fixed to theory (2x2 arrays) -> fewer unknowns.
export function fitHoleField(samples, scope, opts = {}) {
  const a = scope.sc.D / 2;
  // isoK: coma gradient restricted to k*I (radial residual coma, e.g. corrector back-focus error)
  const o = { fixG: null, fixK: null, isoK: false, floor: 0.4e-3, ...opts };
  const freeG = !o.fixG, freeK = !o.fixK;
  const nK = o.isoK ? 1 : 4;
  const idx = {}; let n = 0;
  if (freeG) idx.G = (n += 4) - 4;
  idx.g0 = (n += 2) - 2;
  if (freeK) idx.K = (n += nK) - nK;
  idx.c0 = (n += 2) - 2;
  const build = (s) => {
    const sr = s.sigma * s.R / a;
    const w = 1 / (s.eh * s.eh + o.floor * o.floor);
    const out = [];
    for (let c = 0; c < 2; c++) {
      const r = new Array(n).fill(0);
      let y = s.h[c];
      if (freeG) { r[idx.G + 2 * c] = sr * s.q[0]; r[idx.G + 2 * c + 1] = sr * s.q[1]; }
      else y -= sr * (o.fixG[2 * c] * s.q[0] + o.fixG[2 * c + 1] * s.q[1]);
      r[idx.g0 + c] = sr;
      if (freeK && o.isoK) r[idx.K] = s.q[c];
      else if (freeK) { r[idx.K + 2 * c] = s.q[0]; r[idx.K + 2 * c + 1] = s.q[1]; }
      else y -= o.fixK[2 * c] * s.q[0] + o.fixK[2 * c + 1] * s.q[1];
      r[idx.c0 + c] = 1;
      out.push([r, y, w]);
    }
    return out;
  };
  const fit = robustFit(build, samples, n);
  if (!fit) return null;
  const p = fit.sol;
  const G = freeG ? p.slice(idx.G, idx.G + 4) : o.fixG;
  const K = freeK ? (o.isoK ? [p[idx.K], 0, 0, p[idx.K]] : p.slice(idx.K, idx.K + 4)) : o.fixK;
  const g0 = [p[idx.g0], p[idx.g0 + 1]], c0 = [p[idx.c0], p[idx.c0 + 1]];
  const Gi = inv2(G);
  const Hp = mv(Gi, g0).map((v) => -v);
  const covG0 = [[fit.cov[idx.g0][idx.g0], fit.cov[idx.g0][idx.g0 + 1]], [fit.cov[idx.g0 + 1][idx.g0], fit.cov[idx.g0 + 1][idx.g0 + 1]]];
  const covC0 = [[fit.cov[idx.c0][idx.c0], fit.cov[idx.c0][idx.c0 + 1]], [fit.cov[idx.c0 + 1][idx.c0], fit.cov[idx.c0 + 1][idx.c0 + 1]]];
  const eH = propagate(Gi, covG0);
  const ec0 = [Math.sqrt(Math.max(0, covC0[0][0])), Math.sqrt(Math.max(0, covC0[1][1]))];
  const result = { G, K, g0, c0, ec0, H: Hp, eH, used: fit.used, chi: fit.chi };
  if (freeK && o.isoK) result.eK = Math.sqrt(Math.max(0, fit.cov[idx.K][idx.K]));
  const detK = K[0] * K[3] - K[1] * K[2];
  if (Math.abs(detK) > 1e-12) {
    const Ki = inv2(K);
    result.C = mv(Ki, c0).map((v) => -v);
    result.eC = propagate(Ki, covC0);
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

// Donut-size field: sigma * R * 2N = focus_frame + s_u u + s_v v + c2 |q|^2
// The best-focus surface tilt (same convention as Newtonian.focalSurface) is T = -(s_u, s_v)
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
    return [[r, s.sigma * s.R * N2, 1 / (e * e + (o.floor * N2) ** 2)]];
  };
  const fit = robustFit(build, samples, n);
  if (!fit) return null;
  const p = fit.sol;
  return {
    T: [-p[nf], -p[nf + 1]], eT: [Math.sqrt(Math.max(0, fit.cov[nf][nf])), Math.sqrt(Math.max(0, fit.cov[nf + 1][nf + 1]))],
    curv: o.curvature ? p[nf + 2] : 0, focus: frames.map((f, i) => ({ frame: f, focus: p[i] })), used: fit.used, chi: fit.chi,
  };
}

// Theoretical parallax matrix of the obstruction shadow: h_geo = sigma*(R/a)*(G q + g0),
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

// Hole-offset fit when all frames are on ONE side of focus (G fixed to theory):
//   h - sigma*rho*G q = kIso*q + sigma*rho*g0 + c0
// With several defocus distances rho varies and g0, c0 separate ("twoDistances").
// With a single distance only d0 = sigma*rho*g0 + c0 is measurable ("single").
export function fitHoleFieldOneSide(samples, scope, G, opts = {}) {
  const a = scope.sc.D / 2;
  const o = { floor: 0.4e-3, minRhoRatio: 1.35, ...opts };
  const rhos = samples.map((s) => s.R / a).sort((x, y) => x - y);
  const r10 = rhos[Math.floor(rhos.length * 0.1)], r90 = rhos[Math.floor(rhos.length * 0.9)];
  const separable = r90 / r10 >= o.minRhoRatio;
  const n = separable ? 5 : 3;
  const build = (s) => {
    const sr = s.sigma * s.R / a;
    const w = 1 / (s.eh * s.eh + o.floor * o.floor);
    const out = [];
    for (let c = 0; c < 2; c++) {
      const r = new Array(n).fill(0);
      const y = s.h[c] - sr * (G[2 * c] * s.q[0] + G[2 * c + 1] * s.q[1]);
      r[0] = s.q[c];
      if (separable) { r[1 + c] = sr; r[3 + c] = 1; } else r[1 + c] = 1;
      out.push([r, y, w]);
    }
    return out;
  };
  const fit = robustFit(build, samples, n);
  if (!fit) return null;
  const p = fit.sol, cv = fit.cov;
  const res = { separable, kIso: p[0], eK: Math.sqrt(Math.max(0, cv[0][0])), used: fit.used, chi: fit.chi };
  const sigma = Math.sign(samples[0].sigma);
  res.sigma = sigma;
  res.rhoBar = samples.reduce((t, s) => t + s.R / a, 0) / samples.length;
  if (separable) {
    res.g0 = [p[1], p[2]]; res.c0 = [p[3], p[4]];
    res.ec0 = [Math.sqrt(Math.max(0, cv[3][3])), Math.sqrt(Math.max(0, cv[4][4]))];
    const Gi = inv2(G);
    res.H = mv(Gi, res.g0).map((v) => -v);
    res.eH = propagate(Gi, [[cv[1][1], cv[1][2]], [cv[2][1], cv[2][2]]]);
  } else {
    res.d0 = [p[1], p[2]];
    res.ed0 = [Math.sqrt(Math.max(0, cv[1][1])), Math.sqrt(Math.max(0, cv[2][2]))];
  }
  return res;
}

// ---- Which side of focus? (manual focusing without a focuser, focuser direction check) ----
// The obstruction shadow moves across the field with the parallax term sigma*rho*G q, the coma term K q
// does not change sign with the focus side. The linear part of the hole offsets of one frame,
//   h = A q + d,   A = sigma*rho*G + K,
// therefore changes by (rho - rho_r)*G between two frames on the same side and by (rho + rho_r)*G
// between frames on opposite sides (up to the common sign sigma).

/** Linear part A (2x2, row-major) of the hole offsets of one frame, its covariance and the median rho = R/a. */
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
  return { A: fit.sol.slice(0, 4), covA: fit.cov.slice(0, 4).map((r) => r.slice(0, 4)), rho: rhos[rhos.length >> 1], n: fit.used };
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
 * Focus side of a frame (its holeSlope) from reference frames whose side is known: refs [{A, covA, rho, sigma}].
 * Per reference v = (|p| - max(rho, rho_r)) / min(rho, rho_r) with p = <A - A_r, G>/|G|^2 is -1 for the same
 * side and +1 for the other side. maxRhoRatio: only compare frames with similar donut size (without a coma
 * corrector the coma term depends on the defocus too). Returns {side, score (+-1 = side), err} or null.
 */
export function readFocusSide(cur, refs, G, opts = {}) {
  const o = { maxRhoRatio: Infinity, minScore: 0.5, minSignif: 4, ...opts };
  const gg = dotG(G, G), eCur = projErr(cur.covA, G);
  let sum = 0, n = 0, eRef2 = 0, lo = 0;
  for (const r of refs) {
    const ratio = cur.rho / r.rho;
    if (!(ratio <= o.maxRhoRatio && ratio >= 1 / o.maxRhoRatio)) continue;
    const p = cur.A.reduce((t, v, i) => t + (v - r.A[i]) * G[i], 0) / gg;
    const l = Math.min(cur.rho, r.rho), h = Math.max(cur.rho, r.rho);
    sum += -r.sigma * (Math.abs(p) - h) / l;
    eRef2 += projErr(r.covA, G) ** 2; lo += l; n++;
  }
  if (!n) return null;
  const score = sum / n, err = Math.sqrt(eCur ** 2 + eRef2 / n / n) / (lo / n);
  const side = Math.abs(score) >= o.minScore && Math.abs(score) >= o.minSignif * err ? Math.sign(score) : 0;
  return { side, score, err };
}

/** Orientation of the focus sides from a both-side hole fit: <G_fit, G>/|G|^2 is +1, or -1 if every frame
 *  carried the wrong side (user defocused inwards first, focuser direction reversed). */
export function focusOrientation(Gfit, G) { return dotG(Gfit, G) / dotG(G, G); }
