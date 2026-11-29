// From observables (C, H, T) to mirror tilts and screw turns. C# port: nina/src/CollimationNewt.Core/Solver/Solver.cs.
//
// In plain words: the ray tracer tells how much the measured quantities (C, H, T) change when one mirror is
// tilted by a tiny amount about one axis. That gives a small linear model ("Jacobian"): measured − aligned =
// Σ change-per-tilt × tilt. Solving it for the tilts (weighted least squares: precise measurements count more)
// says how far each mirror is off. Undoing those tilts at three screws gives the turns in degrees.
//
//   C: coma-free point on the sensor (mm)     -> mainly primary
//   H: shadow-centred point on the sensor (mm) -> primary + secondary (absolute reference needed)
//   T: focal-plane tilt vs. sensor (rad)       -> secondary + camera tilt
import { Newtonian, solve } from './optics.js';

export const CONTROLS = {
  primary: ['pTiltX', 'pTiltY'],
  secondary: ['sTiltX', 'sTiltY'],
  camera: ['camTiltY', 'camTiltZ'],
};

// Theoretical coma constant of the donut hole offset with an ideal coma corrector:
// hole offset c0 = k * C  (k = 3(1-eps^2)/(16 N^2), +2% from the simulator calibration)
export function donutComaK(sc) {
  const N = sc.f / sc.D, eps = sc.secMinor / sc.D;
  const k = 1.02 * 3 * (1 - eps * eps) / (16 * N * N);
  return [-k, 0, 0, -k];
}

function observe(scope) {
  const t = scope.truth();
  return { C: t.C, H: t.H, T: t.T };
}

// Jacobian d(obs)/d(controls), by central differences of the exact optical model
export function jacobian(sc, state = {}, controls = [...CONTROLS.primary, ...CONTROLS.secondary, ...CONTROLS.camera], h = 2e-4) {
  const cols = {};
  for (const c of controls) {
    const p = observe(new Newtonian(sc, { ...state, [c]: (state[c] ?? 0) + h }));
    const m = observe(new Newtonian(sc, { ...state, [c]: (state[c] ?? 0) - h }));
    cols[c] = {
      C: [(p.C[0] - m.C[0]) / (2 * h), (p.C[1] - m.C[1]) / (2 * h)],
      H: [(p.H[0] - m.H[0]) / (2 * h), (p.H[1] - m.H[1]) / (2 * h)],
      T: [(p.T[0] - m.T[0]) / (2 * h), (p.T[1] - m.T[1]) / (2 * h)],
    };
  }
  const ref = observe(new Newtonian(sc, state));
  return { cols, ref, controls };
}

// Weighted linear least squares for the control vector: normal equations, solution and covariance
function solveWeighted(controls, rows, rhs, w) {
  const m = controls.length;
  const A = Array.from({ length: m }, () => new Array(m).fill(0)), b = new Array(m).fill(0);
  rows.forEach((r, k) => { for (let i = 0; i < m; i++) { b[i] += w[k] * r[i] * rhs[k]; for (let j = 0; j < m; j++) A[i][j] += w[k] * r[i] * r[j]; } });
  const x = solve(A, b);
  const cov = controls.map((_, i) => solve(A, controls.map((__, j) => (i === j ? 1 : 0))));
  const est = Object.fromEntries(controls.map((c, i) => [c, x[i]]));
  const err = Object.fromEntries(controls.map((c, i) => [c, Math.sqrt(Math.max(0, cov[i][i]))]));
  return { est, err, cov };
}

// Weighted least-squares estimate of the misalignment state from measured observables.
// meas: {C, eC, H, eH, T, eT} (any subset); target reference = perfectly aligned model.
// mode: 'full'   -> primary + secondary + camera tilt from C, H, T
//       'imaging'-> primary + secondary from C, T (camera tilt absorbed by the secondary)
//       'mech'   -> primary + secondary from C, H (T left as camera-tilt diagnostic)
export function estimate(J, meas, mode = 'full', hRef = null) {
  const controls = mode === 'full' ? [...CONTROLS.primary, ...CONTROLS.secondary, ...CONTROLS.camera]
    : [...CONTROLS.primary, ...CONTROLS.secondary];
  const obs = mode === 'imaging' ? ['C', 'T'] : mode === 'mech' ? ['C', 'H'] : ['C', 'H', 'T'];
  const rows = [], rhs = [], w = [];
  for (const o of obs) {
    if (!meas[o]) continue;
    const ref = o === 'H' && hRef ? hRef : J.ref[o];
    for (let k = 0; k < 2; k++) {
      rows.push(controls.map((c) => J.cols[c][o][k]));
      rhs.push(meas[o][k] - ref[k]);
      const e = meas['e' + o]?.[k] ?? (o === 'T' ? 1e-4 : 0.05);
      w.push(1 / (e * e));
    }
  }
  const { est, err } = solveWeighted(controls, rows, rhs, w);
  return { est, err, controls };
}

// Tilt of a plate supported by screws -> axial displacement at each screw (mm).
// Rotation R = Ry(ay) Rx(ax): a point (x, y) moves along z by  ax*y - ay*x.
// `fixed`: index of a screw that is not touched (null = piston-free solution).
export function screwDisplacements(screws, ax, ay, fixed = null) {
  const d = screws.angles.map((deg) => {
    const a = deg * Math.PI / 180, x = screws.radius * Math.cos(a), y = screws.radius * Math.sin(a);
    return ax * y - ay * x;
  });
  const p = fixed === null ? d.reduce((s, v) => s + v, 0) / d.length : d[fixed];
  return d.map((v) => v - p);
}

// Correction (undo the estimated tilts) as screw turns
export function correction(sc, est, opts = {}) {
  const fixP = opts.fixPrimary ?? null, fixS = opts.fixSecondary ?? null;
  const dp = screwDisplacements(sc.primaryScrews, -(est.pTiltX ?? 0), -(est.pTiltY ?? 0), fixP);
  const ds = screwDisplacements(sc.secondaryScrews, -(est.sTiltX ?? 0), -(est.sTiltY ?? 0), fixS);
  const mk = (scr, d) => d.map((mm, i) => ({ label: scr.labels[i], angle: scr.angles[i], mm, turns: mm / scr.pitch, deg: 360 * mm / scr.pitch }));
  return { primary: mk(sc.primaryScrews, dp), secondary: mk(sc.secondaryScrews, ds) };
}

// One focus side, one distance: the field tilt T from the donut-size gradient carries a
// systematic error that depends on the misalignment (size changes that do not flip sign with the
// focus side - vignetting, shadow position - cancel only between intra and extra). Simulation
// f/3.75, 2", 6 frames: 0.5-0.6 mrad rms against a fit error of 0.25 mrad; a constant bias taken
// from the both-side phase does not remove it (experiments/two_phase.mjs). Added in
// quadrature to each component of eT so that the error bars stay honest.
export const ONE_SIDE_T_SYS = 0.35e-3;

// One focus side, one defocus distance: the constant hole offset d0 = σρ̄·g0 + c0 (combinedOffset) mixes
// the shadow parallax (-G H) and the coma (k C). Both depend linearly on the mirror tilts, so
// d0 itself is used as observable. It needs the model's shadow reference: a wrong secondary
// offset / holder silhouette (hSys, mm on the sensor) becomes a systematic error.
// hRef: calibrated shadow reference of the aligned state (J.ref.H + measured model error, from a
// measurement on both focus sides, see calibrateShadow); hSys is then that calibration's error.
export function estimateOneSide(J, fit, G, kC, T, eT, hSys = 0.7, hRef = null) {
  const controls = [...CONTROLS.primary, ...CONTROLS.secondary];
  const k = -kC[0];
  const sr = fit.side * fit.meanDonutScale; // σρ̄
  const GH = (h) => [G[0] * h[0] + G[1] * h[1], G[2] * h[0] + G[3] * h[1]];
  const dRef = GH(hRef ?? J.ref.H).map((v, i) => -sr * v + k * J.ref.C[i]);
  const sysD = Math.abs(sr) * Math.hypot(G[0], G[1]) * hSys; // systematic part of d0 (mm)
  const rows = [], rhs = [], w = [];
  for (let i = 0; i < 2; i++) {
    rows.push(controls.map((c) => -sr * GH(J.cols[c].H)[i] + k * J.cols[c].C[i]));
    rhs.push(fit.combinedOffset[i] - dRef[i]);
    w.push(1 / (fit.eCombinedOffset[i] ** 2 + sysD ** 2));
  }
  for (let i = 0; i < 2; i++) {
    rows.push(controls.map((c) => J.cols[c].T[i]));
    rhs.push(T[i] - J.ref.T[i]);
    w.push(1 / Math.max(eT[i], 2e-5) ** 2);
  }
  const { est, err, cov } = solveWeighted(controls, rows, rhs, w);
  // implied coma-free point for display, error with the full control covariance
  const C = [0, 1].map((i) => J.ref.C[i] + controls.reduce((t, c) => t + J.cols[c].C[i] * est[c], 0));
  const eC = [0, 1].map((i) => Math.sqrt(Math.max(0, controls.reduce((t, c, a) => t + controls.reduce((t2, c2, bb) => t2 + J.cols[c].C[i] * cov[a][bb] * J.cols[c2].C[i], 0), 0))));
  return { est, err, controls, C, eC, sysC: sysD / k };
}

// Calibration of the shadow reference for later one-side measurements, from a window that has
// both focus sides. fitOne: fitHoleFieldOneSide() on the frames of the side (and distance) that
// will be used later; est: estimate() from the both-side measurement (C and T, 'imaging').
// The one-side observable d0 = σρ·g0 + c0 (combinedOffset) is predicted from est with the model (as in
// estimateOneSide); the difference to the measured d0 is the model error (secondary offset,
// holder silhouette, camera tilt absorbed in 'imaging' mode, definition of the shadow centre).
// It stays constant to first order while the screws are turned. Returned as a shadow reference
// hRef for estimateOneSide(); valid for this focus side and distance (sr = side · meanDonutScale).
export function calibrateOneSide(J, est, fitOne, G, kC) {
  const k = -kC[0], sr = fitOne.side * fitOne.meanDonutScale;
  const GH = (h) => [G[0] * h[0] + G[1] * h[1], G[2] * h[0] + G[3] * h[1]];
  const pred = [0, 1].map((i) => -sr * GH(J.ref.H)[i] + k * J.ref.C[i]
    + est.controls.reduce((t, c) => t + (-sr * GH(J.cols[c].H)[i] + k * J.cols[c].C[i]) * est.est[c], 0));
  const dd = [fitOne.combinedOffset[0] - pred[0], fitOne.combinedOffset[1] - pred[1]];
  // hRef with -sr*G*(hRef - J.ref.H) = dd
  const det = G[0] * G[3] - G[1] * G[2];
  const Gi = [G[3] / det, -G[1] / det, -G[2] / det, G[0] / det];
  const dh = [-(Gi[0] * dd[0] + Gi[1] * dd[1]) / sr, -(Gi[2] * dd[0] + Gi[3] * dd[1]) / sr];
  // error in shadow-reference units from the d0 noise of the calibration frames
  const ed = Math.hypot(fitOne.eCombinedOffset[0], fitOne.eCombinedOffset[1]) / Math.abs(sr) / Math.hypot(G[0], G[1]);
  return { hRef: [J.ref.H[0] + dh[0], J.ref.H[1] + dh[1]], dH: dh, sr, err: Math.max(0.02, 1.5 * ed) };
}
