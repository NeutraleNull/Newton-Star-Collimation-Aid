// How far does the star field move when a collimation screw is turned, and how much does that change the
// collimation? Exact ray trace, per screw and 1 deg of turn (only that screw moves, the others stay).
// Field shift: image of the on-axis star (arcsec on the sky, px at 3.76 µm / binning 2). Change of the coma-free
// point C and the focal-plane tilt T, relative to the imaging tolerances (2" design seeing).
// The shake protection restarts the measurement at a shift of more than 6" (JumpArcsec).
// Usage: node experiments/screw_shift.mjs
import { Newtonian, DEFAULT_SCOPE, FAST_SCOPE, solve } from '../core/optics.js';

const deg = Math.PI / 180;
/** Plate tilt (ax, ay) when screw idx rises by dz (mm) and the others stay: plane through the three supports.
 *  Same convention as screwDisplacements in core/solver.js: dz = ax r sin(a) - ay r cos(a) + piston. */
function tiltFromScrew(screws, idx, dz) {
  const A = screws.angles.map((a) => [screws.radius * Math.sin(a * deg), -screws.radius * Math.cos(a * deg), 1]);
  const b = screws.angles.map((_, i) => (i === idx ? dz : 0));
  const x = solve(A, b);
  return [x[0], x[1]];
}

const scopes = { 'f/5 (200/1000)': { ...DEFAULT_SCOPE }, 'f/3.75 (200/750)': { ...DEFAULT_SCOPE, ...FAST_SCOPE } };
const rows = [];
for (const [name, sc] of Object.entries(scopes)) {
  const N = sc.f / sc.D, blur = 2 / 206265 * sc.f / 3; // tolerance blur: 1/3 of 2" seeing
  const rc = Math.hypot(sc.nx, sc.ny) / 2 * sc.pixel * 1e-3;
  const tolC = blur * 16 * N * N / 3, tolT = blur * N / rc;
  const ref = new Newtonian(sc, {}), t0 = ref.truth(), q0 = ref.imageOf([0, 0, 1]);
  for (const [mirror, screws, kx, ky] of [['primary', sc.primaryScrews, 'pTiltX', 'pTiltY'], ['secondary', sc.secondaryScrews, 'sTiltX', 'sTiltY']]) {
    screws.labels.forEach((label, i) => {
      const [ax, ay] = tiltFromScrew(screws, i, screws.pitch / 360); // 1 deg of turn
      const n = new Newtonian(sc, { [kx]: ax, [ky]: ay }), t = n.truth(), q = n.imageOf([0, 0, 1]);
      const shiftMM = Math.hypot(q[0] - q0[0], q[1] - q0[1]);
      rows.push({
        scope: name, screw: `${mirror} ${label}`, tiltMrad: +(Math.hypot(ax, ay) * 1e3).toFixed(3),
        shiftArcsec: +(shiftMM / sc.f * 206265).toFixed(1), shiftPxBin2: +(shiftMM / (sc.pixel * 2e-3)).toFixed(1),
        dC_tol: +(Math.hypot(t.C[0] - t0.C[0], t.C[1] - t0.C[1]) / tolC).toFixed(3), dT_tol: +(Math.hypot(t.T[0] - t0.T[0], t.T[1] - t0.T[1]) / tolT).toFixed(3),
      });
    });
  }
}
console.table(rows);
