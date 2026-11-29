// Exact 3D ray tracer for a Newtonian telescope with misalignments.
// Dependency-free ES module (runs in Node and in the browser). C# port: nina/src/CollimationNewt.Core/Optics/Newtonian.cs.
//
// How it works: a star is a bundle of parallel rays. Each ray is followed through the telescope:
//   1. past the spider, the secondary holder and the back of the secondary (these block it: the "obstruction"),
//   2. to the primary (a paraboloid) and reflected there,
//   3. to the secondary (a flat ellipse at 45°) and reflected there,
//   4. through the focuser tube (which can clip it: "vignetting"),
//   5. to the sensor plane, where its position (mm) and slope are recorded.
// Tilting a mirror or the camera changes where the rays land; comparing that with the aligned telescope gives
// the model the solver needs ("which screw moves what").
//
// Telescope frame (mm):
//   z = tube axis, primary vertex at the origin, sky towards +z
//   x = towards the focuser, y = completes the right-handed frame
// The secondary holder axis is the z axis; the mirror surface crosses it at z = zs = f - s.
// The focuser axis runs along +x through (0, 0, zs). The sensor sits at distance s (+focus).
//
// Sensor frame: e_u = +y, e_v = +z for camRot = 0 (rotated by camRot about the focuser axis).
// Pixel coordinates: col = W/2 + u/pix, row = H/2 - v/pix.

export const DEFAULT_SCOPE = {
  name: '200/1000 Newton',
  D: 200,                // primary diameter
  f: 1000,               // focal length
  secMinor: 58,          // secondary minor axis
  secOffset: 2.9,        // secondary offset (towards primary and away from focuser)
  holderRadius: 0,       // extra obstruction of the holder (0 = only the mirror silhouette)
  spiderVanes: 4,
  spiderWidth: 1.0,
  spiderAngle: 0,        // deg
  tubeRadius: 115,
  focuserRadius: 24,     // clear radius of the drawtube / coma corrector
  focuserLength: 70,     // drawtube from the tube wall outwards
  s: 230,                // secondary (holder axis) to focal plane along the focuser axis
  secPivotHeight: 30,    // pivot of the secondary holder above the mirror centre (+z)
  primaryPivotDepth: 20, // pivot of the primary cell behind the vertex
  pixel: 3.76, bin: 2, nx: 6248, ny: 4176,
  camRot: 0,             // deg, rotation of the camera around the focuser axis
  cc: true,              // coma corrector attached to the camera (ideal unless residuals set)
  ccBackfocusErr: 0,     // mm, + = sensor too far from the corrector
  ccComaPerMM: -0.03,    // residual fraction of the uncorrected coma per mm back-focus error (assumption)
  ccFieldPerMM: 0.12,    // residual fraction of field curvature + astigmatism per mm (assumption)
  ccResidComa: 0, ccResidField: 0, // design residuals of the corrector itself
  lambda: 550e-6,
  // Collimation screws (telescope frame azimuth, deg: 0 = +x = focuser side, 90 = +y)
  primaryScrews: { radius: 70, pitch: 1.0, angles: [0, 120, 240], labels: ['A', 'B', 'C'] },
  secondaryScrews: { radius: 10, pitch: 0.7, angles: [60, 180, 300], labels: ['1', '2', '3'] },
};

// Fast 8" imaging Newtonian (f/3.75) as an alternative preset
export const FAST_SCOPE = {
  name: '200/750 Newton f/3.75', f: 750, secMinor: 70, secOffset: 4.7, s: 210, bin: 2,
};

export const ZERO_STATE = {
  pTiltX: 0, pTiltY: 0,   // primary rotation about x / y (rad)
  sTiltX: 0, sTiltY: 0,   // secondary holder rotation about x / y (rad)
  secDecX: 0, secDecY: 0, // secondary holder decentre (mm), e.g. spider not centred
  camTiltY: 0, camTiltZ: 0, // focuser/camera tilt fixed in the telescope frame (rad)
  camOwnU: 0, camOwnV: 0,   // tilt fixed in the camera frame (adapter, CC, sensor), rotates with camRot (rad)
  camDecY: 0, camDecZ: 0,   // camera decentre relative to focuser axis (mm)
  focus: 0,                 // sensor displacement along focuser axis (mm), + = extra-focal
};

// R = Ry(ay) * Rx(ax), row major
function rotYX(ax, ay) {
  const cx = Math.cos(ax), sx = Math.sin(ax), cy = Math.cos(ay), sy = Math.sin(ay);
  return [cy, sy * sx, sy * cx, 0, cx, -sx, -sy, cy * sx, cy * cx];
}
// R = Rz(az) * Ry(ay)
function rotZY(ay, az) {
  const cy = Math.cos(ay), sy = Math.sin(ay), cz = Math.cos(az), sz = Math.sin(az);
  // Ry = [[cy,0,sy],[0,1,0],[-sy,0,cy]], Rz = [[cz,-sz,0],[sz,cz,0],[0,0,1]]
  return [cz * cy, -sz, cz * sy, sz * cy, cz, sz * sy, -sy, 0, cy];
}
const mul = (R, v) => [R[0] * v[0] + R[1] * v[1] + R[2] * v[2], R[3] * v[0] + R[4] * v[1] + R[5] * v[2], R[6] * v[0] + R[7] * v[1] + R[8] * v[2]];
const mulT = (R, v) => [R[0] * v[0] + R[3] * v[1] + R[6] * v[2], R[1] * v[0] + R[4] * v[1] + R[7] * v[2], R[2] * v[0] + R[5] * v[1] + R[8] * v[2]];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const scl = (a, k) => [a[0] * k, a[1] * k, a[2] * k];
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const norm = (a) => { const l = Math.hypot(a[0], a[1], a[2]); return [a[0] / l, a[1] / l, a[2] / l]; };

export class Newtonian {
  constructor(scope = {}, state = {}) {
    this.sc = { ...DEFAULT_SCOPE, ...scope };
    this.setState(state);
  }

  clone(stateOverride = {}) {
    return new Newtonian(this.sc, { ...this.st, ...stateOverride });
  }

  setState(state) {
    this.st = { ...ZERO_STATE, ...state };
    this._prepare();
    this._ref = null; // aligned reference system for the ideal coma corrector
    this._M = null;
  }

  get zs() { return this.sc.f - this.sc.s; }
  get pixMM() { return this.sc.pixel * this.sc.bin * 1e-3; }
  get width() { return Math.floor(this.sc.nx / this.sc.bin); }
  get height() { return Math.floor(this.sc.ny / this.sc.bin); }

  _prepare() {
    const sc = this.sc, st = this.st, zs = this.zs;
    // Primary
    this.Rp = rotYX(st.pTiltX, st.pTiltY);
    this.pPiv = [0, 0, -sc.primaryPivotDepth];
    this.pVertex = add(mul(this.Rp, sub([0, 0, 0], this.pPiv)), this.pPiv);
    this.pAxis = mul(this.Rp, [0, 0, 1]);
    // Secondary (rotation about pivot on the holder axis, above the mirror)
    const Rs = rotYX(st.sTiltX, st.sTiltY);
    const piv = [st.secDecX, st.secDecY, zs + sc.secPivotHeight];
    const tr = (p) => add(mul(Rs, sub(p, piv)), piv);
    const Q0 = [st.secDecX, st.secDecY, zs];
    const o = sc.secOffset;
    this.sQ = tr(Q0);
    this.sN = mul(Rs, norm([1, 0, -1]));
    this.sE = tr([Q0[0] - o, Q0[1], Q0[2] - o]);
    this.sMaj = mul(Rs, norm([1, 0, 1]));
    this.sMin = mul(Rs, [0, 1, 0]);
    this.sA = sc.secMinor / Math.SQRT2; // semi-major
    this.sB = sc.secMinor / 2;          // semi-minor
    this.holderC = [st.secDecX, st.secDecY];
    this.spiderZ = zs + sc.secPivotHeight;
    // Camera
    const Rc = rotZY(st.camTiltY, st.camTiltZ);
    this.cP = [sc.s + st.focus, st.camDecY, zs + st.camDecZ];
    this.cN = mul(Rc, [1, 0, 0]);
    const eu0 = mul(Rc, [0, 1, 0]), ev0 = mul(Rc, [0, 0, 1]);
    const r = sc.camRot * Math.PI / 180, cr = Math.cos(r), sr = Math.sin(r);
    let cU = add(scl(eu0, cr), scl(ev0, sr));
    let cV = add(scl(eu0, -sr), scl(ev0, cr));
    let cN = this.cN;
    // own tilt of the camera: small rotations about its u and v axes
    if (st.camOwnU || st.camOwnV) {
      const rot = (v, k, a) => { // Rodrigues rotation of v about unit axis k by angle a
        const c = Math.cos(a), s2 = Math.sin(a), kv = dot(k, v);
        const kx = [k[1] * v[2] - k[2] * v[1], k[2] * v[0] - k[0] * v[2], k[0] * v[1] - k[1] * v[0]];
        return add(add(scl(v, c), scl(kx, s2)), scl(k, kv * (1 - c)));
      };
      const ku = cU, kv = cV;
      cN = rot(rot(cN, kv, st.camOwnU), ku, -st.camOwnV);
      cU = rot(rot(cU, kv, st.camOwnU), ku, -st.camOwnV);
      cV = rot(rot(cV, kv, st.camOwnU), ku, -st.camOwnV);
    }
    this.cN = cN; this.cU = cU; this.cV = cV;
    // spider vanes
    this.vanes = [];
    for (let k = 0; k < sc.spiderVanes; k++) {
      const a = (sc.spiderAngle + k * 360 / sc.spiderVanes) * Math.PI / 180;
      this.vanes.push([Math.cos(a), Math.sin(a)]);
    }
  }

  // Trace one ray. P = start point, d = unit direction (travelling down the tube).
  // flags: 1 = apply obstruction (secondary, holder, spider), 2 = apply vignetting (mirror edges, drawtube)
  // out: [u, v, du/dn, dv/dn] on the sensor (position in mm, in-plane slopes);
  // returns 0 ok, else where the ray was lost: 1 obstruction, 2 primary, 3 secondary, 4 drawtube
  traceFrom(P, d, flags, out) {
    const sc = this.sc;
    let px = P[0], py = P[1], pz = P[2], dx = d[0], dy = d[1], dz = d[2];
    if (flags & 1) {
      // spider + holder plane
      const t0 = (this.spiderZ - pz) / dz;
      const x0 = px + t0 * dx - this.holderC[0], y0 = py + t0 * dy - this.holderC[1];
      if (sc.holderRadius > 0 && x0 * x0 + y0 * y0 < sc.holderRadius * sc.holderRadius) return 1;
      const hw = sc.spiderWidth / 2;
      for (const [cv, sv] of this.vanes) {
        const along = x0 * cv + y0 * sv, perp = -x0 * sv + y0 * cv;
        if (along > 0 && Math.abs(perp) < hw && along < sc.tubeRadius) return 1;
      }
      // back of the secondary
      const n = this.sN, Q = this.sQ;
      const dn = dx * n[0] + dy * n[1] + dz * n[2];
      const t1 = ((Q[0] - px) * n[0] + (Q[1] - py) * n[1] + (Q[2] - pz) * n[2]) / dn;
      if (t1 > 0) {
        const ex = px + t1 * dx - this.sE[0], ey = py + t1 * dy - this.sE[1], ez = pz + t1 * dz - this.sE[2];
        const a1 = ex * this.sMaj[0] + ey * this.sMaj[1] + ez * this.sMaj[2];
        const b1 = ex * this.sMin[0] + ey * this.sMin[1] + ez * this.sMin[2];
        if ((a1 * a1) / (this.sA * this.sA) + (b1 * b1) / (this.sB * this.sB) <= 1) return 1;
      }
    }
    // --- primary (paraboloid in its local frame) ---
    const R = this.Rp, pv = this.pPiv;
    const lx0 = px - pv[0], ly0 = py - pv[1], lz0 = pz - pv[2];
    let lx = R[0] * lx0 + R[3] * ly0 + R[6] * lz0 + pv[0];
    let ly = R[1] * lx0 + R[4] * ly0 + R[7] * lz0 + pv[1];
    let lz = R[2] * lx0 + R[5] * ly0 + R[8] * lz0 + pv[2];
    let ldx = R[0] * dx + R[3] * dy + R[6] * dz;
    let ldy = R[1] * dx + R[4] * dy + R[7] * dz;
    let ldz = R[2] * dx + R[5] * dy + R[8] * dz;
    const f4 = 4 * sc.f;
    const a = ldx * ldx + ldy * ldy;
    const b = 2 * (lx * ldx + ly * ldy) - f4 * ldz;
    const c = lx * lx + ly * ly - f4 * lz;
    let t;
    if (a < 1e-14) t = -c / b;
    else {
      const disc = b * b - 4 * a * c;
      if (disc < 0) return 2;
      const q = -0.5 * (b + (b >= 0 ? 1 : -1) * Math.sqrt(disc));
      const t1 = q / a, t2 = c / q;
      t = Math.min(t1 > 1e-9 ? t1 : Infinity, t2 > 1e-9 ? t2 : Infinity);
      if (!isFinite(t)) return 2;
    }
    lx += t * ldx; ly += t * ldy; lz += t * ldz;
    if ((flags & 2) && lx * lx + ly * ly > (sc.D / 2) * (sc.D / 2)) return 2;
    let nx = -lx / (2 * sc.f), ny = -ly / (2 * sc.f), nz = 1;
    const nl = Math.sqrt(nx * nx + ny * ny + 1); nx /= nl; ny /= nl; nz /= nl;
    const dd = ldx * nx + ldy * ny + ldz * nz;
    ldx -= 2 * dd * nx; ldy -= 2 * dd * ny; ldz -= 2 * dd * nz;
    // back to world
    const wx0 = lx - pv[0], wy0 = ly - pv[1], wz0 = lz - pv[2];
    px = R[0] * wx0 + R[1] * wy0 + R[2] * wz0 + pv[0];
    py = R[3] * wx0 + R[4] * wy0 + R[5] * wz0 + pv[1];
    pz = R[6] * wx0 + R[7] * wy0 + R[8] * wz0 + pv[2];
    dx = R[0] * ldx + R[1] * ldy + R[2] * ldz;
    dy = R[3] * ldx + R[4] * ldy + R[5] * ldz;
    dz = R[6] * ldx + R[7] * ldy + R[8] * ldz;
    // --- secondary ---
    {
      const n = this.sN, Q = this.sQ;
      const dn = dx * n[0] + dy * n[1] + dz * n[2];
      const t1 = ((Q[0] - px) * n[0] + (Q[1] - py) * n[1] + (Q[2] - pz) * n[2]) / dn;
      if (!(t1 > 0)) return 3;
      px += t1 * dx; py += t1 * dy; pz += t1 * dz;
      if (flags & 2) {
        const ex = px - this.sE[0], ey = py - this.sE[1], ez = pz - this.sE[2];
        const a1 = ex * this.sMaj[0] + ey * this.sMaj[1] + ez * this.sMaj[2];
        const b1 = ex * this.sMin[0] + ey * this.sMin[1] + ez * this.sMin[2];
        if ((a1 * a1) / (this.sA * this.sA) + (b1 * b1) / (this.sB * this.sB) > 1) return 3;
      }
      const d2 = dx * n[0] + dy * n[1] + dz * n[2];
      dx -= 2 * d2 * n[0]; dy -= 2 * d2 * n[1]; dz -= 2 * d2 * n[2];
    }
    // --- focuser drawtube ---
    if ((flags & 2) && dx > 0) {
      const zs = this.zs;
      for (const xp of [sc.tubeRadius, sc.tubeRadius + sc.focuserLength]) {
        const tt = (xp - px) / dx;
        const yy = py + tt * dy, zz = pz + tt * dz - zs;
        if (yy * yy + zz * zz > sc.focuserRadius * sc.focuserRadius) return 4;
      }
    }
    // --- sensor ---
    const cn = this.cN, cp = this.cP;
    const dn = dx * cn[0] + dy * cn[1] + dz * cn[2];
    const t2 = ((cp[0] - px) * cn[0] + (cp[1] - py) * cn[1] + (cp[2] - pz) * cn[2]) / dn;
    const hx = px + t2 * dx - cp[0], hy = py + t2 * dy - cp[1], hz = pz + t2 * dz - cp[2];
    out[0] = hx * this.cU[0] + hy * this.cU[1] + hz * this.cU[2];
    out[1] = hx * this.cV[0] + hy * this.cV[1] + hz * this.cV[2];
    // in-plane slope of the ray (du/dn, dv/dn): needed to refocus analytically
    const du = dx * this.cU[0] + dy * this.cU[1] + dz * this.cU[2];
    const dv = dx * this.cV[0] + dy * this.cV[1] + dz * this.cV[2];
    out[2] = du / dn; out[3] = dv / dn;
    return 0;
  }

  // Ray from a star in direction u (unit vector pointing to the star), crossing z=0 at (px,py)
  // if it were not deflected. (px,py) are entrance-pupil coordinates in mm.
  tracePupil(px, py, u, flags, out) {
    const L = (this.zs + 400) / u[2];
    const P = [px + u[0] * L, py + u[1] * L, u[2] * L];
    return this.traceFrom(P, [-u[0], -u[1], -u[2]], flags, out);
  }

  // Chief ray through the pupil centre, no obstruction / vignetting -> [u, v]
  imageOf(u) {
    const out = [0, 0, 0, 0];
    this.tracePupil(this.pVertex[0], this.pVertex[1], u, 0, out);
    return [out[0], out[1]];
  }

  // Plate-scale matrix (mm on sensor per rad of star direction) of the aligned system
  plateScale() {
    if (this._M) return this._M;
    const ref = this.refSystem();
    const h = 1e-4;
    const q0 = ref.imageOf([0, 0, 1]);
    const qx = ref.imageOf(norm([h, 0, 1]));
    const qy = ref.imageOf(norm([0, h, 1]));
    const M = [(qx[0] - q0[0]) / h, (qy[0] - q0[0]) / h, (qx[1] - q0[1]) / h, (qy[1] - q0[1]) / h];
    const det = M[0] * M[3] - M[1] * M[2];
    this._M = { M, Minv: [M[3] / det, -M[1] / det, -M[2] / det, M[0] / det] };
    return this._M;
  }

  // Direction of the star whose chief ray lands at sensor position q = [u, v] (mm)
  directionFor(q) {
    const { Minv } = this.plateScale();
    let ax = Minv[0] * q[0] + Minv[1] * q[1], ay = Minv[2] * q[0] + Minv[3] * q[1];
    for (let i = 0; i < 4; i++) {
      const qq = this.imageOf(norm([ax, ay, 1]));
      const eu = q[0] - qq[0], ev = q[1] - qq[1];
      ax += Minv[0] * eu + Minv[1] * ev; ay += Minv[2] * eu + Minv[3] * ev;
      if (Math.abs(eu) + Math.abs(ev) < 1e-9) break;
    }
    return norm([ax, ay, 1]);
  }

  // Perfectly aligned reference system with the same optics, nominal focus (for the ideal CC)
  refSystem() {
    if (!this._ref) {
      const allZero = Object.keys(ZERO_STATE).every((k) => this.st[k] === 0);
      this._ref = allZero ? this : new Newtonian(this.sc, {});
    }
    return this._ref;
  }

  // Trace a bundle of rays for one star.
  // pupil: {x: Float64Array, y: Float64Array, n} in mm (entrance pupil)
  // Returns {u, v, su, sv, ok, n}: positions on the sensor (mm) and in-plane slopes.
  traceStar(u, pupil, opts = {}) {
    const flags = opts.flags ?? 3;
    const n = pupil.n;
    const U = new Float64Array(n), V = new Float64Array(n), SU = new Float64Array(n), SV = new Float64Array(n);
    const ok = new Uint8Array(n);
    const out = [0, 0, 0, 0];
    for (let i = 0; i < n; i++) {
      const code = this.tracePupil(pupil.x[i], pupil.y[i], u, flags, out);
      if (code === 0) { U[i] = out[0]; V[i] = out[1]; SU[i] = out[2]; SV[i] = out[3]; ok[i] = 1; }
    }
    const chief = this.imageOf(u);
    if (this.sc.cc && opts.cc !== false) this._applyIdealCC(chief, pupil, U, V, ok);
    return { u: U, v: V, su: SU, sv: SV, ok, n, chief };
  }

  // Coma corrector rigidly attached to the camera. The ideal corrector removes exactly the
  // aberrations a perfectly aligned system has at the same sensor position. A real corrector
  // at the wrong back focus leaves a fraction of them: rho_c of the coma-like part (quadratic in
  // the pupil) and rho_f of the field-curvature/astigmatism part (linear in the pupil).
  // Misalignment-induced aberrations (axis offset, focal-plane tilt) always remain.
  ccResiduals() {
    const sc = this.sc, d = DEFAULT_SCOPE, db = sc.ccBackfocusErr ?? 0;
    return {
      coma: (sc.ccResidComa ?? 0) + (sc.ccComaPerMM ?? d.ccComaPerMM) * db,
      field: (sc.ccResidField ?? 0) + (sc.ccFieldPerMM ?? d.ccFieldPerMM) * db,
    };
  }

  _applyIdealCC(chief, pupil, U, V, ok) {
    const ref = this.refSystem();
    const uref = ref.directionFor(chief);
    const c0 = ref.imageOf(uref);
    const out = [0, 0, 0, 0];
    const res = this.ccResiduals();
    const a = this.sc.D / 2;
    let poly = null;
    if (res.coma !== 0 || res.field !== 0) poly = this._ccPoly(ref, uref, c0);
    for (let i = 0; i < pupil.n; i++) {
      if (!ok[i]) continue;
      ref.tracePupil(pupil.x[i], pupil.y[i], uref, 0, out);
      let eu = out[0] - c0[0], ev = out[1] - c0[1];
      if (poly) {
        const x = pupil.x[i] / a, y = pupil.y[i] / a;
        const lin = [x, y], quad = [x * x, x * y, y * y];
        for (let c = 0; c < 2; c++) {
          const P = poly[c];
          const vl = P[1] * lin[0] + P[2] * lin[1], vq = P[3] * quad[0] + P[4] * quad[1] + P[5] * quad[2];
          const keep = res.field * vl + res.coma * vq; // part the corrector fails to remove
          if (c === 0) eu -= keep; else ev -= keep;
        }
      }
      U[i] -= eu;
      V[i] -= ev;
    }
  }

  // Polynomial decomposition of the aligned system's transverse aberrations at one field point:
  // e(x, y) = p0 + p1 x + p2 y + p3 x^2 + p4 xy + p5 y^2  (per sensor component, pupil normalised)
  _ccPoly(ref, uref, c0) {
    const a = this.sc.D / 2, out = [0, 0, 0, 0];
    const rows = [], ru = [], rv = [];
    for (let i = 0; i < 9; i++) for (let j = 0; j < 9; j++) {
      const x = -1 + 2 * i / 8, y = -1 + 2 * j / 8;
      if (x * x + y * y > 1) continue;
      ref.tracePupil(x * a * 0.999, y * a * 0.999, uref, 0, out);
      rows.push([1, x, y, x * x, x * y, y * y]); ru.push(out[0] - c0[0]); rv.push(out[1] - c0[1]);
    }
    return [lstsq(rows, ru), lstsq(rows, rv)];
  }

  // ---------- ground-truth geometry ----------

  // Coma-free point: image of a star lying on the axis of the paraboloid
  comaFreePoint() {
    const u = this.pAxis;
    const out = [0, 0, 0, 0];
    const L = (this.zs + 400) / u[2];
    const P = add(this.pVertex, scl(u, L));
    this.traceFrom(P, scl(u, -1), 0, out);
    return [out[0], out[1]];
  }

  // Shadow-centred point: image of the star whose secondary shadow falls exactly on the
  // centre of the primary (the direction primary centre -> secondary silhouette centre).
  holeCentrePoint() {
    const u = norm(sub(this.sE, this.pVertex));
    const out = [0, 0, 0, 0];
    const L = (this.zs + 400) / u[2];
    const P = add(this.pVertex, scl(u, L));
    this.traceFrom(P, scl(u, -1), 0, out);
    return [out[0], out[1]];
  }

  // Best-focus offset (mm along the focuser axis) at sensor position q
  bestFocusAt(q, ring = null) {
    const u = this.directionFor(q);
    const r = ring ?? makeRing(this.sc.D / 2 * 0.75, 24);
    const tr = this.traceStar(u, r, { flags: 0 });
    let mu = 0, mv = 0, msu = 0, msv = 0, n = 0;
    for (let i = 0; i < tr.n; i++) if (tr.ok[i]) { mu += tr.u[i]; mv += tr.v[i]; msu += tr.su[i]; msv += tr.sv[i]; n++; }
    mu /= n; mv /= n; msu /= n; msv /= n;
    let num = 0, den = 0;
    for (let i = 0; i < tr.n; i++) if (tr.ok[i]) {
      const a = tr.u[i] - mu, b = tr.v[i] - mv, c = tr.su[i] - msu, d = tr.sv[i] - msv;
      num += a * c + b * d; den += c * c + d * d;
    }
    // positions move by slope * dn when the sensor moves by dn along its normal
    return this.st.focus - num / den;
  }

  // Plane fit of best focus over the sensor: returns {tilt:[Tu,Tv] (rad), curv, piston}
  focalSurface(frac = 0.8, n = 5) {
    const W = this.width * this.pixMM / 2 * frac, H = this.height * this.pixMM / 2 * frac;
    const ring = makeRing(this.sc.D / 2 * 0.75, 24);
    const rows = [], rhs = [];
    for (let i = 0; i < n; i++) for (let j = 0; j < n; j++) {
      const q = [-W + 2 * W * i / (n - 1), -H + 2 * H * j / (n - 1)];
      rows.push([1, q[0], q[1], q[0] * q[0] + q[1] * q[1]]);
      rhs.push(this.bestFocusAt(q, ring));
    }
    const sol = lstsq(rows, rhs);
    return { piston: sol[0], tilt: [sol[1], sol[2]], curv: sol[3] };
  }

  // Ground-truth observables: C = coma-free point, H = shadow-centred point (sensor mm),
  // T = focal-plane tilt (rad), focus0 = best-focus piston (mm), curv = field curvature (mm/mm^2)
  truth() {
    const fs = this.focalSurface();
    return { C: this.comaFreePoint(), H: this.holeCentrePoint(), T: fs.tilt, focus0: fs.piston, curv: fs.curv };
  }
}

export function makeRing(r, n) {
  const x = new Float64Array(n), y = new Float64Array(n);
  for (let i = 0; i < n; i++) { const a = 2 * Math.PI * i / n; x[i] = r * Math.cos(a); y[i] = r * Math.sin(a); }
  return { x, y, n };
}

// Uniform "sunflower" sampling of a disc of radius R with n points
export function makePupil(R, n) {
  const x = new Float64Array(n), y = new Float64Array(n);
  const ga = Math.PI * (3 - Math.sqrt(5));
  for (let i = 0; i < n; i++) {
    const r = R * Math.sqrt((i + 0.5) / n), a = i * ga;
    x[i] = r * Math.cos(a); y[i] = r * Math.sin(a);
  }
  return { x, y, n, R };
}

// Small dense least squares (normal equations with partial pivoting), rows: array of arrays
export function lstsq(rows, rhs, weights = null) {
  const m = rows[0].length;
  const A = Array.from({ length: m }, () => new Float64Array(m));
  const b = new Float64Array(m);
  for (let k = 0; k < rows.length; k++) {
    const w = weights ? weights[k] : 1, r = rows[k];
    for (let i = 0; i < m; i++) {
      b[i] += w * r[i] * rhs[k];
      for (let j = 0; j < m; j++) A[i][j] += w * r[i] * r[j];
    }
  }
  return solve(A, b);
}

// Gaussian elimination with partial pivoting. A (numerically) singular system does not throw:
// the affected unknowns come out as +-Infinity / NaN, so callers must check for finite results.
export function solve(A, b) {
  const n = b.length;
  const M = A.map((r) => Float64Array.from(r)), x = Float64Array.from(b);
  for (let c = 0; c < n; c++) {
    let p = c;
    for (let r = c + 1; r < n; r++) if (Math.abs(M[r][c]) > Math.abs(M[p][c])) p = r;
    [M[c], M[p]] = [M[p], M[c]]; [x[c], x[p]] = [x[p], x[c]];
    const piv = M[c][c];
    if (Math.abs(piv) < 1e-300) continue;
    for (let r = c + 1; r < n; r++) {
      const fct = M[r][c] / piv;
      if (fct === 0) continue;
      for (let k = c; k < n; k++) M[r][k] -= fct * M[c][k];
      x[r] -= fct * x[c];
    }
  }
  for (let c = n - 1; c >= 0; c--) {
    let s = x[c];
    for (let k = c + 1; k < n; k++) s -= M[c][k] * x[k];
    x[c] = s / M[c][c];
  }
  return Array.from(x);
}

// Covariance (inverse of the normal matrix) for error estimates
export function lstsqCov(rows, weights = null) {
  const m = rows[0].length;
  const A = Array.from({ length: m }, () => new Float64Array(m));
  for (let k = 0; k < rows.length; k++) {
    const w = weights ? weights[k] : 1, r = rows[k];
    for (let i = 0; i < m; i++) for (let j = 0; j < m; j++) A[i][j] += w * r[i] * r[j];
  }
  const inv = [];
  for (let i = 0; i < m; i++) { const e = new Array(m).fill(0); e[i] = 1; inv.push(solve(A, e)); }
  return inv; // symmetric, column i = row i
}
