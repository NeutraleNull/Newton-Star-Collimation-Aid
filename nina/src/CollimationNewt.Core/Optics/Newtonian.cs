// Port of core/optics.js: exact 3D ray tracer of a Newtonian with misalignments.
// Used in the plugin for the model Jacobian, the shadow parallax matrix and tolerances.
//
// Telescope frame (mm): z = tube axis (primary vertex at origin, sky +z), x = towards the focuser.
// Sensor frame: e_u = +y, e_v = +z for camRot = 0. Pixel: col = W/2 + u/pix, row = H/2 - v/pix.
namespace CollimationNewt.Core.Optics;

public sealed record Screws(double Radius, double Pitch, double[] Angles, string[] Labels);

public sealed record ScopeConfig {
    public string Name { get; init; } = "200/1000 Newton";
    public double D { get; init; } = 200;
    public double F { get; init; } = 1000;
    public double SecMinor { get; init; } = 58;
    public double SecOffset { get; init; } = 2.9;
    public double HolderRadius { get; init; } = 0;
    public int SpiderVanes { get; init; } = 4;
    public double SpiderWidth { get; init; } = 1.0;
    public double SpiderAngle { get; init; } = 0;
    public double TubeRadius { get; init; } = 115;
    public double FocuserRadius { get; init; } = 24;
    public double FocuserLength { get; init; } = 70;
    /// <summary>Secondary (holder axis) to focal plane along the focuser axis, mm.</summary>
    public double S { get; init; } = 230;
    public double SecPivotHeight { get; init; } = 30;
    public double PrimaryPivotDepth { get; init; } = 20;
    public double Pixel { get; init; } = 3.76;
    public int Bin { get; init; } = 2;
    public int Nx { get; init; } = 6248;
    public int Ny { get; init; } = 4176;
    public double CamRot { get; init; } = 0;
    public bool Cc { get; init; } = true;
    public double CcBackfocusErr { get; init; } = 0;
    public double CcComaPerMM { get; init; } = -0.03;
    public double CcFieldPerMM { get; init; } = 0.12;
    public double CcResidComa { get; init; } = 0;
    public double CcResidField { get; init; } = 0;
    public double Lambda { get; init; } = 550e-6;
    public Screws PrimaryScrews { get; init; } = new(70, 1.0, new[] { 0.0, 120, 240 }, new[] { "A", "B", "C" });
    public Screws SecondaryScrews { get; init; } = new(10, 0.7, new[] { 60.0, 180, 300 }, new[] { "1", "2", "3" });

    public static ScopeConfig Default => new();
    public static ScopeConfig Fast => new() { Name = "200/750 Newton f/3.75", F = 750, SecMinor = 70, SecOffset = 4.7, S = 210 };
    public double FRatio => F / D;
}

public sealed record MisalignState {
    public double PTiltX { get; init; }
    public double PTiltY { get; init; }
    public double STiltX { get; init; }
    public double STiltY { get; init; }
    public double SecDecX { get; init; }
    public double SecDecY { get; init; }
    public double CamTiltY { get; init; }
    public double CamTiltZ { get; init; }
    public double CamOwnU { get; init; }
    public double CamOwnV { get; init; }
    public double CamDecY { get; init; }
    public double CamDecZ { get; init; }
    public double Focus { get; init; }
    public static MisalignState Zero => new();
    public bool IsZero => this == Zero;

    public double Get(string name) => name switch {
        "pTiltX" => PTiltX, "pTiltY" => PTiltY, "sTiltX" => STiltX, "sTiltY" => STiltY,
        "camTiltY" => CamTiltY, "camTiltZ" => CamTiltZ, _ => throw new ArgumentException(name),
    };
    public MisalignState With(string name, double v) => name switch {
        "pTiltX" => this with { PTiltX = v }, "pTiltY" => this with { PTiltY = v },
        "sTiltX" => this with { STiltX = v }, "sTiltY" => this with { STiltY = v },
        "camTiltY" => this with { CamTiltY = v }, "camTiltZ" => this with { CamTiltZ = v },
        _ => throw new ArgumentException(name),
    };
}

public sealed record Pupil(double[] X, double[] Y) { public int N => X.Length; }

public sealed record StarTrace(double[] U, double[] V, double[] SU, double[] SV, bool[] Ok, double[] Chief);

public sealed record Truth(double[] C, double[] H, double[] T, double Focus0, double Curv);

public sealed class Newtonian {
    public ScopeConfig Sc { get; }
    public MisalignState St { get; }

    double[] _rp, _pPiv;
    public double[] PVertex { get; private set; }
    public double[] PAxis { get; private set; }
    double[] _sQ, _sN, _sMaj, _sMin, _holderC;
    public double[] SE { get; private set; }
    double _sA, _sB, _spiderZ;
    double[] _cP, _cN, _cU, _cV;
    readonly List<double[]> _vanes = new();
    Newtonian _ref;
    double[] _m, _minv;

    public Newtonian(ScopeConfig sc, MisalignState st = null) {
        Sc = sc;
        St = st ?? MisalignState.Zero;
        Prepare();
    }

    public Newtonian With(MisalignState st) => new(Sc, st);
    public double Zs => Sc.F - Sc.S;
    public double PixMM => Sc.Pixel * Sc.Bin * 1e-3;
    public int Width => Sc.Nx / Sc.Bin;
    public int Height => Sc.Ny / Sc.Bin;

    // ---------- small vector helpers ----------
    static double[] RotYX(double ax, double ay) {
        double cx = Math.Cos(ax), sx = Math.Sin(ax), cy = Math.Cos(ay), sy = Math.Sin(ay);
        return new[] { cy, sy * sx, sy * cx, 0, cx, -sx, -sy, cy * sx, cy * cx };
    }
    static double[] RotZY(double ay, double az) {
        double cy = Math.Cos(ay), sy = Math.Sin(ay), cz = Math.Cos(az), sz = Math.Sin(az);
        return new[] { cz * cy, -sz, cz * sy, sz * cy, cz, sz * sy, -sy, 0, cy };
    }
    static double[] Mul(double[] r, double[] v) => new[] { r[0] * v[0] + r[1] * v[1] + r[2] * v[2], r[3] * v[0] + r[4] * v[1] + r[5] * v[2], r[6] * v[0] + r[7] * v[1] + r[8] * v[2] };
    static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
    static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
    static double[] Scl(double[] a, double k) => new[] { a[0] * k, a[1] * k, a[2] * k };
    static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    public static double[] Norm(double[] a) { var l = Math.Sqrt(Dot(a, a)); return new[] { a[0] / l, a[1] / l, a[2] / l }; }
    static double[] Rodrigues(double[] v, double[] k, double a) {
        double c = Math.Cos(a), s = Math.Sin(a), kv = Dot(k, v);
        var kx = new[] { k[1] * v[2] - k[2] * v[1], k[2] * v[0] - k[0] * v[2], k[0] * v[1] - k[1] * v[0] };
        return Add(Add(Scl(v, c), Scl(kx, s)), Scl(k, kv * (1 - c)));
    }

    void Prepare() {
        var sc = Sc; var st = St; var zs = Zs;
        _rp = RotYX(st.PTiltX, st.PTiltY);
        _pPiv = new[] { 0.0, 0, -sc.PrimaryPivotDepth };
        PVertex = Add(Mul(_rp, Sub(new double[3], _pPiv)), _pPiv);
        PAxis = Mul(_rp, new[] { 0.0, 0, 1 });
        var rs = RotYX(st.STiltX, st.STiltY);
        var piv = new[] { st.SecDecX, st.SecDecY, zs + sc.SecPivotHeight };
        double[] Tr(double[] p) => Add(Mul(rs, Sub(p, piv)), piv);
        var q0 = new[] { st.SecDecX, st.SecDecY, zs };
        var o = sc.SecOffset;
        _sQ = Tr(q0);
        _sN = Mul(rs, Norm(new[] { 1.0, 0, -1 }));
        SE = Tr(new[] { q0[0] - o, q0[1], q0[2] - o });
        _sMaj = Mul(rs, Norm(new[] { 1.0, 0, 1 }));
        _sMin = Mul(rs, new[] { 0.0, 1, 0 });
        _sA = sc.SecMinor / Math.Sqrt(2);
        _sB = sc.SecMinor / 2;
        _holderC = new[] { st.SecDecX, st.SecDecY };
        _spiderZ = zs + sc.SecPivotHeight;
        var rc = RotZY(st.CamTiltY, st.CamTiltZ);
        _cP = new[] { sc.S + st.Focus, st.CamDecY, zs + st.CamDecZ };
        _cN = Mul(rc, new[] { 1.0, 0, 0 });
        var eu0 = Mul(rc, new[] { 0.0, 1, 0 });
        var ev0 = Mul(rc, new[] { 0.0, 0, 1 });
        var r = sc.CamRot * Math.PI / 180; double cr = Math.Cos(r), sr = Math.Sin(r);
        var cU = Add(Scl(eu0, cr), Scl(ev0, sr));
        var cV = Add(Scl(eu0, -sr), Scl(ev0, cr));
        var cN = _cN;
        if (st.CamOwnU != 0 || st.CamOwnV != 0) {
            var ku = cU; var kv = cV;
            cN = Rodrigues(Rodrigues(cN, kv, st.CamOwnU), ku, -st.CamOwnV);
            cU = Rodrigues(Rodrigues(cU, kv, st.CamOwnU), ku, -st.CamOwnV);
            cV = Rodrigues(Rodrigues(cV, kv, st.CamOwnU), ku, -st.CamOwnV);
        }
        _cN = cN; _cU = cU; _cV = cV;
        _vanes.Clear();
        for (int k = 0; k < sc.SpiderVanes; k++) {
            var a = (sc.SpiderAngle + k * 360.0 / sc.SpiderVanes) * Math.PI / 180;
            _vanes.Add(new[] { Math.Cos(a), Math.Sin(a) });
        }
    }

    /// <summary>Trace one ray. flags: 1 = obstruction, 2 = vignetting. Returns 0 if it reaches the sensor.</summary>
    public int TraceFrom(double[] p, double[] d, int flags, double[] outv) {
        var sc = Sc;
        double px = p[0], py = p[1], pz = p[2], dx = d[0], dy = d[1], dz = d[2];
        if ((flags & 1) != 0) {
            var t0 = (_spiderZ - pz) / dz;
            double x0 = px + t0 * dx - _holderC[0], y0 = py + t0 * dy - _holderC[1];
            if (sc.HolderRadius > 0 && x0 * x0 + y0 * y0 < sc.HolderRadius * sc.HolderRadius) return 1;
            var hw = sc.SpiderWidth / 2;
            foreach (var v in _vanes) {
                double along = x0 * v[0] + y0 * v[1], perp = -x0 * v[1] + y0 * v[0];
                if (along > 0 && Math.Abs(perp) < hw && along < sc.TubeRadius) return 1;
            }
            var dn0 = dx * _sN[0] + dy * _sN[1] + dz * _sN[2];
            var t1b = ((_sQ[0] - px) * _sN[0] + (_sQ[1] - py) * _sN[1] + (_sQ[2] - pz) * _sN[2]) / dn0;
            if (t1b > 0) {
                double ex = px + t1b * dx - SE[0], ey = py + t1b * dy - SE[1], ez = pz + t1b * dz - SE[2];
                double a1 = ex * _sMaj[0] + ey * _sMaj[1] + ez * _sMaj[2];
                double b1 = ex * _sMin[0] + ey * _sMin[1] + ez * _sMin[2];
                if (a1 * a1 / (_sA * _sA) + b1 * b1 / (_sB * _sB) <= 1) return 1;
            }
        }
        // primary (paraboloid, local frame)
        var R = _rp; var pv = _pPiv;
        double lx0 = px - pv[0], ly0 = py - pv[1], lz0 = pz - pv[2];
        double lx = R[0] * lx0 + R[3] * ly0 + R[6] * lz0 + pv[0];
        double ly = R[1] * lx0 + R[4] * ly0 + R[7] * lz0 + pv[1];
        double lz = R[2] * lx0 + R[5] * ly0 + R[8] * lz0 + pv[2];
        double ldx = R[0] * dx + R[3] * dy + R[6] * dz;
        double ldy = R[1] * dx + R[4] * dy + R[7] * dz;
        double ldz = R[2] * dx + R[5] * dy + R[8] * dz;
        double f4 = 4 * sc.F;
        double a = ldx * ldx + ldy * ldy;
        double b = 2 * (lx * ldx + ly * ldy) - f4 * ldz;
        double c = lx * lx + ly * ly - f4 * lz;
        double t;
        if (a < 1e-14) t = -c / b;
        else {
            var disc = b * b - 4 * a * c;
            if (disc < 0) return 2;
            var q = -0.5 * (b + (b >= 0 ? 1 : -1) * Math.Sqrt(disc));
            double ta = q / a, tb = c / q;
            t = Math.Min(ta > 1e-9 ? ta : double.PositiveInfinity, tb > 1e-9 ? tb : double.PositiveInfinity);
            if (double.IsInfinity(t)) return 2;
        }
        lx += t * ldx; ly += t * ldy; lz += t * ldz;
        if ((flags & 2) != 0 && lx * lx + ly * ly > sc.D / 2 * (sc.D / 2)) return 2;
        double nx = -lx / (2 * sc.F), ny = -ly / (2 * sc.F), nz = 1;
        var nl = Math.Sqrt(nx * nx + ny * ny + 1); nx /= nl; ny /= nl; nz /= nl;
        var dd = ldx * nx + ldy * ny + ldz * nz;
        ldx -= 2 * dd * nx; ldy -= 2 * dd * ny; ldz -= 2 * dd * nz;
        double wx0 = lx - pv[0], wy0 = ly - pv[1], wz0 = lz - pv[2];
        px = R[0] * wx0 + R[1] * wy0 + R[2] * wz0 + pv[0];
        py = R[3] * wx0 + R[4] * wy0 + R[5] * wz0 + pv[1];
        pz = R[6] * wx0 + R[7] * wy0 + R[8] * wz0 + pv[2];
        dx = R[0] * ldx + R[1] * ldy + R[2] * ldz;
        dy = R[3] * ldx + R[4] * ldy + R[5] * ldz;
        dz = R[6] * ldx + R[7] * ldy + R[8] * ldz;
        // secondary
        {
            var n = _sN; var Q = _sQ;
            var dn = dx * n[0] + dy * n[1] + dz * n[2];
            var t1 = ((Q[0] - px) * n[0] + (Q[1] - py) * n[1] + (Q[2] - pz) * n[2]) / dn;
            if (!(t1 > 0)) return 3;
            px += t1 * dx; py += t1 * dy; pz += t1 * dz;
            if ((flags & 2) != 0) {
                double ex = px - SE[0], ey = py - SE[1], ez = pz - SE[2];
                double a1 = ex * _sMaj[0] + ey * _sMaj[1] + ez * _sMaj[2];
                double b1 = ex * _sMin[0] + ey * _sMin[1] + ez * _sMin[2];
                if (a1 * a1 / (_sA * _sA) + b1 * b1 / (_sB * _sB) > 1) return 3;
            }
            var d2 = dx * n[0] + dy * n[1] + dz * n[2];
            dx -= 2 * d2 * n[0]; dy -= 2 * d2 * n[1]; dz -= 2 * d2 * n[2];
        }
        if ((flags & 2) != 0 && dx > 0) {
            foreach (var xp in new[] { sc.TubeRadius, sc.TubeRadius + sc.FocuserLength }) {
                var tt = (xp - px) / dx;
                double yy = py + tt * dy, zz = pz + tt * dz - Zs;
                if (yy * yy + zz * zz > sc.FocuserRadius * sc.FocuserRadius) return 4;
            }
        }
        // sensor
        var cn = _cN; var cp = _cP;
        var dnc = dx * cn[0] + dy * cn[1] + dz * cn[2];
        var t2 = ((cp[0] - px) * cn[0] + (cp[1] - py) * cn[1] + (cp[2] - pz) * cn[2]) / dnc;
        double hx = px + t2 * dx - cp[0], hy = py + t2 * dy - cp[1], hz = pz + t2 * dz - cp[2];
        outv[0] = hx * _cU[0] + hy * _cU[1] + hz * _cU[2];
        outv[1] = hx * _cV[0] + hy * _cV[1] + hz * _cV[2];
        var du = dx * _cU[0] + dy * _cU[1] + dz * _cU[2];
        var dv = dx * _cV[0] + dy * _cV[1] + dz * _cV[2];
        outv[2] = du / dnc; outv[3] = dv / dnc;
        return 0;
    }

    public int TracePupil(double px, double py, double[] u, int flags, double[] outv) {
        var L = (Zs + 400) / u[2];
        var p = new[] { px + u[0] * L, py + u[1] * L, u[2] * L };
        return TraceFrom(p, new[] { -u[0], -u[1], -u[2] }, flags, outv);
    }

    public double[] ImageOf(double[] u) {
        var o = new double[4];
        TracePupil(PVertex[0], PVertex[1], u, 0, o);
        return new[] { o[0], o[1] };
    }

    public Newtonian RefSystem() => _ref ??= St.IsZero ? this : new Newtonian(Sc, MisalignState.Zero);

    /// <summary>Plate scale of the aligned system: mm per rad of star direction (2x2 row major) and inverse.</summary>
    public (double[] M, double[] Minv) PlateScale() {
        if (_m != null) return (_m, _minv);
        var rf = RefSystem();
        const double h = 1e-4;
        var q0 = rf.ImageOf(new[] { 0.0, 0, 1 });
        var qx = rf.ImageOf(Norm(new[] { h, 0, 1 }));
        var qy = rf.ImageOf(Norm(new[] { 0, h, 1 }));
        var m = new[] { (qx[0] - q0[0]) / h, (qy[0] - q0[0]) / h, (qx[1] - q0[1]) / h, (qy[1] - q0[1]) / h };
        var det = m[0] * m[3] - m[1] * m[2];
        _m = m; _minv = new[] { m[3] / det, -m[1] / det, -m[2] / det, m[0] / det };
        return (_m, _minv);
    }

    public double[] DirectionFor(double[] q) {
        var (_, mi) = PlateScale();
        double ax = mi[0] * q[0] + mi[1] * q[1], ay = mi[2] * q[0] + mi[3] * q[1];
        for (int i = 0; i < 4; i++) {
            var qq = ImageOf(Norm(new[] { ax, ay, 1 }));
            double eu = q[0] - qq[0], ev = q[1] - qq[1];
            ax += mi[0] * eu + mi[1] * ev; ay += mi[2] * eu + mi[3] * ev;
            if (Math.Abs(eu) + Math.Abs(ev) < 1e-9) break;
        }
        return Norm(new[] { ax, ay, 1 });
    }

    public StarTrace TraceStar(double[] u, Pupil pupil, int flags = 3, bool applyCc = true) {
        int n = pupil.N;
        var U = new double[n]; var V = new double[n]; var SU = new double[n]; var SV = new double[n]; var ok = new bool[n];
        var o = new double[4];
        for (int i = 0; i < n; i++) {
            if (TracePupil(pupil.X[i], pupil.Y[i], u, flags, o) == 0) { U[i] = o[0]; V[i] = o[1]; SU[i] = o[2]; SV[i] = o[3]; ok[i] = true; }
        }
        var chief = ImageOf(u);
        if (Sc.Cc && applyCc) ApplyCc(chief, pupil, U, V, ok);
        return new StarTrace(U, V, SU, SV, ok, chief);
    }

    public (double Coma, double Field) CcResiduals() =>
        (Sc.CcResidComa + Sc.CcComaPerMM * Sc.CcBackfocusErr, Sc.CcResidField + Sc.CcFieldPerMM * Sc.CcBackfocusErr);

    void ApplyCc(double[] chief, Pupil pupil, double[] U, double[] V, bool[] ok) {
        var rf = RefSystem();
        var uref = rf.DirectionFor(chief);
        var c0 = rf.ImageOf(uref);
        var o = new double[4];
        var (rc, rf2) = CcResiduals();
        double a = Sc.D / 2;
        double[][] poly = (rc != 0 || rf2 != 0) ? CcPoly(rf, uref, c0) : null;
        for (int i = 0; i < pupil.N; i++) {
            if (!ok[i]) continue;
            rf.TracePupil(pupil.X[i], pupil.Y[i], uref, 0, o);
            double eu = o[0] - c0[0], ev = o[1] - c0[1];
            if (poly != null) {
                double x = pupil.X[i] / a, y = pupil.Y[i] / a;
                for (int c = 0; c < 2; c++) {
                    var P = poly[c];
                    double vl = P[1] * x + P[2] * y, vq = P[3] * x * x + P[4] * x * y + P[5] * y * y;
                    var keep = rf2 * vl + rc * vq;
                    if (c == 0) eu -= keep; else ev -= keep;
                }
            }
            U[i] -= eu; V[i] -= ev;
        }
    }

    double[][] CcPoly(Newtonian rf, double[] uref, double[] c0) {
        double a = Sc.D / 2; var o = new double[4];
        var rows = new List<double[]>(); var ru = new List<double>(); var rv = new List<double>();
        for (int i = 0; i < 9; i++) for (int j = 0; j < 9; j++) {
            double x = -1 + 2 * i / 8.0, y = -1 + 2 * j / 8.0;
            if (x * x + y * y > 1) continue;
            rf.TracePupil(x * a * 0.999, y * a * 0.999, uref, 0, o);
            rows.Add(new[] { 1, x, y, x * x, x * y, y * y }); ru.Add(o[0] - c0[0]); rv.Add(o[1] - c0[1]);
        }
        return new[] { LinAlg.Lstsq(rows, ru), LinAlg.Lstsq(rows, rv) };
    }

    // ---------- ground-truth geometry ----------
    public double[] ComaFreePoint() {
        var u = PAxis; var o = new double[4];
        var L = (Zs + 400) / u[2];
        TraceFrom(Add(PVertex, Scl(u, L)), Scl(u, -1), 0, o);
        return new[] { o[0], o[1] };
    }

    public double[] HoleCentrePoint() {
        var u = Norm(Sub(SE, PVertex)); var o = new double[4];
        var L = (Zs + 400) / u[2];
        TraceFrom(Add(PVertex, Scl(u, L)), Scl(u, -1), 0, o);
        return new[] { o[0], o[1] };
    }

    public double BestFocusAt(double[] q, Pupil ring) {
        var u = DirectionFor(q);
        var tr = TraceStar(u, ring, 0);
        double mu = 0, mv = 0, msu = 0, msv = 0; int n = 0;
        for (int i = 0; i < ring.N; i++) if (tr.Ok[i]) { mu += tr.U[i]; mv += tr.V[i]; msu += tr.SU[i]; msv += tr.SV[i]; n++; }
        mu /= n; mv /= n; msu /= n; msv /= n;
        double num = 0, den = 0;
        for (int i = 0; i < ring.N; i++) if (tr.Ok[i]) {
            double a = tr.U[i] - mu, b = tr.V[i] - mv, c = tr.SU[i] - msu, d = tr.SV[i] - msv;
            num += a * c + b * d; den += c * c + d * d;
        }
        return St.Focus - num / den;
    }

    public (double Piston, double[] Tilt, double Curv) FocalSurface(double frac = 0.8, int n = 5) {
        double W = Width * PixMM / 2 * frac, H = Height * PixMM / 2 * frac;
        var ring = MakeRing(Sc.D / 2 * 0.75, 24);
        var rows = new List<double[]>(); var rhs = new List<double>();
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) {
            var q = new[] { -W + 2 * W * i / (n - 1), -H + 2 * H * j / (n - 1) };
            rows.Add(new[] { 1, q[0], q[1], q[0] * q[0] + q[1] * q[1] });
            rhs.Add(BestFocusAt(q, ring));
        }
        var s = LinAlg.Lstsq(rows, rhs);
        return (s[0], new[] { s[1], s[2] }, s[3]);
    }

    public Truth ComputeTruth() {
        var fs = FocalSurface();
        return new Truth(ComaFreePoint(), HoleCentrePoint(), fs.Tilt, fs.Piston, fs.Curv);
    }

    public static Pupil MakeRing(double r, int n) {
        var x = new double[n]; var y = new double[n];
        for (int i = 0; i < n; i++) { var a = 2 * Math.PI * i / n; x[i] = r * Math.Cos(a); y[i] = r * Math.Sin(a); }
        return new Pupil(x, y);
    }
}
