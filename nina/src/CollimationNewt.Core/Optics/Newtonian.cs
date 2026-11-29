// Port of core/optics.js: exact 3D ray tracer of a Newtonian with misalignments.
// Used in the plugin for the model Jacobian, the shadow parallax matrix and tolerances.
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

/// <summary>Pupil sample points (mm on the primary) that rays of a star are traced from.</summary>
public sealed record Pupil(double[] X, double[] Y) { public int N => X.Length; }

/// <summary>Where the rays of one star land on the sensor: positions U, V (mm), slopes SU, SV (mm per mm of focus
/// shift, i.e. how the point moves when the sensor moves), Ok = the ray got through; Chief = image of the star
/// through the primary's vertex.</summary>
public sealed record StarTrace(double[] U, double[] V, double[] SU, double[] SV, bool[] Ok, Vec2 Chief);

/// <summary>What the telescope's misalignment does to the image, from the exact ray trace:
/// C = coma-free point (where the primary's axis meets the sensor, mm), H = point where the secondary's shadow sits
/// centred in the donut (mm), T = tilt of the best-focus surface against the sensor (rad, per axis),
/// Focus0 = best focus at the field centre (mm), Curv = field curvature (mm of focus per mm² of field).</summary>
public sealed record Truth(Vec2 C, Vec2 H, Vec2 T, double Focus0, double Curv);

/// <summary>Where a ray meets the sensor: position (mm) and slope (change of position per mm of sensor shift).</summary>
public readonly record struct SensorHit(Vec2 Position, Vec2 Slope);

/// <summary>Which obstacles a ray is checked against.</summary>
[Flags]
public enum RayChecks {
    None = 0,
    /// <summary>Spider, secondary holder and the back of the secondary, on the way in.</summary>
    Obstruction = 1,
    /// <summary>Rim of the primary, outline of the secondary, focuser tube.</summary>
    Vignetting = 2,
    All = Obstruction | Vignetting,
}

/// <summary>What happened to a ray.</summary>
public enum RayFate { Sensor = 0, Obstructed = 1, MissedPrimary = 2, MissedSecondary = 3, ClippedByFocuser = 4 }

public sealed class Newtonian {
    public ScopeConfig Sc { get; }
    public MisalignState St { get; }

    // primary: rotation of its cell and the point it pivots about
    Mat3 _primaryRot; Vec3 _primaryPivot;
    /// <summary>Vertex (centre) of the primary and the direction of its axis.</summary>
    public Vec3 PVertex { get; private set; }
    public Vec3 PAxis { get; private set; }
    // secondary: a point on its plane, its normal, the directions of its long and short axis and their half lengths
    Vec3 _secPoint, _secNormal, _secMajorDir, _secMinorDir;
    double _secHalfMajor, _secHalfMinor;
    /// <summary>Centre of the secondary's elliptical outline (mm).</summary>
    public Vec3 SecondaryCentre { get; private set; }
    Vec2 _holderCentre; double _spiderZ;
    readonly List<Vec2> _vanes = new();
    // camera: a point on the sensor plane, its normal and the sensor's u/v directions
    Vec3 _camPoint, _camNormal, _camU, _camV;
    Newtonian _ref;
    Mat2? _plate, _plateInv;

    public Newtonian(ScopeConfig sc, MisalignState st = null) {
        Sc = sc;
        St = st ?? MisalignState.Zero;
        Prepare();
    }

    public Newtonian With(MisalignState st) => new(Sc, st);
    /// <summary>Height of the secondary above the primary vertex (mm).</summary>
    public double Zs => Sc.F - Sc.S;
    public double PixMM => Sc.Pixel * Sc.Bin * 1e-3;
    public int Width => Sc.Nx / Sc.Bin;
    public int Height => Sc.Ny / Sc.Bin;

    void Prepare() {
        var sc = Sc; var st = St; var zs = Zs;
        // primary: tilted about a pivot point behind its vertex
        _primaryRot = Mat3.RotationYX(st.PTiltX, st.PTiltY);
        _primaryPivot = new Vec3(0, 0, -sc.PrimaryPivotDepth);
        PVertex = _primaryRot * (Vec3.Zero - _primaryPivot) + _primaryPivot;
        PAxis = _primaryRot * Vec3.UnitZ;
        // secondary: a flat at 45°, tilted about a pivot on its holder axis
        var secRot = Mat3.RotationYX(st.STiltX, st.STiltY);
        var pivot = new Vec3(st.SecDecX, st.SecDecY, zs + sc.SecPivotHeight);
        Vec3 Tilted(Vec3 p) => secRot * (p - pivot) + pivot;
        var onAxis = new Vec3(st.SecDecX, st.SecDecY, zs);
        var o = sc.SecOffset;
        _secPoint = Tilted(onAxis);
        _secNormal = secRot * new Vec3(1, 0, -1).Normalized();
        SecondaryCentre = Tilted(new Vec3(onAxis.X - o, onAxis.Y, onAxis.Z - o));
        _secMajorDir = secRot * new Vec3(1, 0, 1).Normalized();
        _secMinorDir = secRot * Vec3.UnitY;
        _secHalfMajor = sc.SecMinor / Math.Sqrt(2);
        _secHalfMinor = sc.SecMinor / 2;
        _holderCentre = new Vec2(st.SecDecX, st.SecDecY);
        _spiderZ = zs + sc.SecPivotHeight;
        // camera: tilted on the focuser, then rotated about its own axis by camRot
        var camRot = Mat3.RotationZY(st.CamTiltY, st.CamTiltZ);
        _camPoint = new Vec3(sc.S + st.Focus, st.CamDecY, zs + st.CamDecZ);
        var normal = camRot * Vec3.UnitX;
        var u0 = camRot * Vec3.UnitY;
        var v0 = camRot * Vec3.UnitZ;
        var r = sc.CamRot * Math.PI / 180; double cr = Math.Cos(r), sr = Math.Sin(r);
        var camU = u0 * cr + v0 * sr;
        var camV = u0 * -sr + v0 * cr;
        if (st.CamOwnU != 0 || st.CamOwnV != 0) {
            // sensor tilted inside the camera, about its own v and u axes
            var ku = camU; var kv = camV;
            normal = normal.RotatedAbout(kv, st.CamOwnU).RotatedAbout(ku, -st.CamOwnV);
            camU = camU.RotatedAbout(kv, st.CamOwnU).RotatedAbout(ku, -st.CamOwnV);
            camV = camV.RotatedAbout(kv, st.CamOwnU).RotatedAbout(ku, -st.CamOwnV);
        }
        _camNormal = normal; _camU = camU; _camV = camV;
        _vanes.Clear();
        for (int k = 0; k < sc.SpiderVanes; k++) {
            var a = (sc.SpiderAngle + k * 360.0 / sc.SpiderVanes) * Math.PI / 180;
            _vanes.Add(new Vec2(Math.Cos(a), Math.Sin(a)));
        }
    }

    /// <summary>Mirror image of direction <paramref name="d"/> at a surface with unit normal <paramref name="n"/>.</summary>
    static Vec3 Reflect(Vec3 d, Vec3 n) { var dn = Vec3.Dot(d, n); return d - 2 * dn * n; }

    /// <summary>Position of a point in the plane of the secondary relative to its elliptical outline:
    /// at most 1 inside, more than 1 outside.</summary>
    double SecondaryOutline(Vec3 point) {
        var e = point - SecondaryCentre;
        double a = Vec3.Dot(e, _secMajorDir), b = Vec3.Dot(e, _secMinorDir);
        return a * a / (_secHalfMajor * _secHalfMajor) + b * b / (_secHalfMinor * _secHalfMinor);
    }

    /// <summary>Trace one ray from <paramref name="p"/> in direction <paramref name="d"/> (mm, telescope frame).
    /// <paramref name="hit"/> is set when the ray reaches the sensor, otherwise left at its default.</summary>
    public RayFate TraceFrom(Vec3 p, Vec3 d, RayChecks checks, out SensorHit hit) {
        hit = default;
        var sc = Sc;
        bool vignetting = (checks & RayChecks.Vignetting) != 0;
        // 1. on the way in: spider, secondary holder, back of the secondary
        if ((checks & RayChecks.Obstruction) != 0) {
            var t0 = (_spiderZ - p.Z) / d.Z; // where the ray crosses the plane of the spider
            double x0 = p.X + t0 * d.X - _holderCentre.X, y0 = p.Y + t0 * d.Y - _holderCentre.Y;
            if (sc.HolderRadius > 0 && x0 * x0 + y0 * y0 < sc.HolderRadius * sc.HolderRadius) return RayFate.Obstructed;
            var halfWidth = sc.SpiderWidth / 2;
            foreach (var v in _vanes) {
                double along = x0 * v.X + y0 * v.Y, across = -x0 * v.Y + y0 * v.X;
                if (along > 0 && Math.Abs(across) < halfWidth && along < sc.TubeRadius) return RayFate.Obstructed;
            }
            var tBack = Vec3.Dot(_secPoint - p, _secNormal) / Vec3.Dot(d, _secNormal);
            if (tBack > 0 && SecondaryOutline(p + tBack * d) <= 1) return RayFate.Obstructed;
        }
        // 2. primary: the paraboloid z = (x² + y²) / 4F in its own (tilted) frame
        var lp = _primaryRot.TransposeTimes(p - _primaryPivot) + _primaryPivot;
        var ld = _primaryRot.TransposeTimes(d);
        double f4 = 4 * sc.F;
        // intersection: a t² + b t + c = 0
        double a = ld.X * ld.X + ld.Y * ld.Y;
        double b = 2 * (lp.X * ld.X + lp.Y * ld.Y) - f4 * ld.Z;
        double c = lp.X * lp.X + lp.Y * lp.Y - f4 * lp.Z;
        double t;
        if (a < 1e-14) t = -c / b; // ray parallel to the axis: the equation is linear
        else {
            var disc = b * b - 4 * a * c;
            if (disc < 0) return RayFate.MissedPrimary;
            var q = -0.5 * (b + (b >= 0 ? 1 : -1) * Math.Sqrt(disc)); // numerically stable form of the two roots
            double ta = q / a, tb = c / q;
            t = Math.Min(ta > 1e-9 ? ta : double.PositiveInfinity, tb > 1e-9 ? tb : double.PositiveInfinity);
            if (double.IsInfinity(t)) return RayFate.MissedPrimary;
        }
        lp += t * ld;
        if (vignetting && lp.X * lp.X + lp.Y * lp.Y > sc.D / 2 * (sc.D / 2)) return RayFate.MissedPrimary;
        var normal = new Vec3(-lp.X / (2 * sc.F), -lp.Y / (2 * sc.F), 1).Normalized();
        ld = Reflect(ld, normal);
        p = _primaryRot * (lp - _primaryPivot) + _primaryPivot;
        d = _primaryRot * ld;
        // 3. secondary
        var t1 = Vec3.Dot(_secPoint - p, _secNormal) / Vec3.Dot(d, _secNormal);
        if (!(t1 > 0)) return RayFate.MissedSecondary;
        p += t1 * d;
        if (vignetting && SecondaryOutline(p) > 1) return RayFate.MissedSecondary;
        d = Reflect(d, _secNormal);
        // 4. focuser tube: its inner and outer end
        if (vignetting && d.X > 0) {
            if (OutsideTube(sc.TubeRadius) || OutsideTube(sc.TubeRadius + sc.FocuserLength)) return RayFate.ClippedByFocuser;
            bool OutsideTube(double x) {
                var tt = (x - p.X) / d.X;
                double y = p.Y + tt * d.Y, z = p.Z + tt * d.Z - Zs;
                return y * y + z * z > sc.FocuserRadius * sc.FocuserRadius;
            }
        }
        // 5. sensor plane
        var dn = Vec3.Dot(d, _camNormal);
        var t2 = Vec3.Dot(_camPoint - p, _camNormal) / dn;
        var h = p + t2 * d - _camPoint;
        hit = new SensorHit(new Vec2(Vec3.Dot(h, _camU), Vec3.Dot(h, _camV)), new Vec2(Vec3.Dot(d, _camU) / dn, Vec3.Dot(d, _camV) / dn));
        return RayFate.Sensor;
    }

    /// <summary>Trace the ray of a star in direction <paramref name="u"/> (unit vector towards the star) that meets the
    /// primary's plane at (<paramref name="px"/>, <paramref name="py"/>). It starts 400 mm above the secondary.</summary>
    public RayFate TracePupil(double px, double py, Vec3 u, RayChecks checks, out SensorHit hit) {
        var L = (Zs + 400) / u.Z;
        var p = new Vec3(px + u.X * L, py + u.Y * L, u.Z * L);
        return TraceFrom(p, -u, checks, out hit);
    }

    /// <summary>Image of a star (direction <paramref name="u"/>) through the primary's vertex, mm on the sensor.</summary>
    public Vec2 ImageOf(Vec3 u) {
        TracePupil(PVertex.X, PVertex.Y, u, RayChecks.None, out var hit);
        return hit.Position;
    }

    public Newtonian RefSystem() => _ref ??= St.IsZero ? this : new Newtonian(Sc, MisalignState.Zero);

    /// <summary>Plate scale of the aligned system: mm on the sensor per rad of star direction, and its inverse.</summary>
    public (Mat2 M, Mat2 Minv) PlateScale() {
        if (_plate is Mat2 known) return (known, _plateInv.Value);
        var rf = RefSystem();
        const double h = 1e-4;
        var q0 = rf.ImageOf(Vec3.UnitZ);
        var qx = rf.ImageOf(new Vec3(h, 0, 1).Normalized());
        var qy = rf.ImageOf(new Vec3(0, h, 1).Normalized());
        var m = new Mat2((qx.X - q0.X) / h, (qy.X - q0.X) / h, (qx.Y - q0.Y) / h, (qy.Y - q0.Y) / h);
        _plate = m; _plateInv = m.Inverse();
        return (m, _plateInv.Value);
    }

    /// <summary>Direction of the star whose image (through the primary's vertex) lands at <paramref name="q"/> (mm).</summary>
    public Vec3 DirectionFor(Vec2 q) {
        var (_, mi) = PlateScale();
        var a = mi * q; // first guess from the plate scale, then a few corrections
        for (int i = 0; i < 4; i++) {
            var e = q - ImageOf(new Vec3(a.X, a.Y, 1).Normalized());
            a += mi * e;
            if (Math.Abs(e.X) + Math.Abs(e.Y) < 1e-9) break;
        }
        return new Vec3(a.X, a.Y, 1).Normalized();
    }

    public StarTrace TraceStar(Vec3 u, Pupil pupil, RayChecks checks = RayChecks.All, bool applyCc = true) {
        int n = pupil.N;
        var U = new double[n]; var V = new double[n]; var SU = new double[n]; var SV = new double[n]; var ok = new bool[n];
        for (int i = 0; i < n; i++) {
            if (TracePupil(pupil.X[i], pupil.Y[i], u, checks, out var hit) == RayFate.Sensor) {
                U[i] = hit.Position.X; V[i] = hit.Position.Y; SU[i] = hit.Slope.X; SV[i] = hit.Slope.Y; ok[i] = true;
            }
        }
        var chief = ImageOf(u);
        if (Sc.Cc && applyCc) ApplyCc(chief, pupil, U, V, ok);
        return new StarTrace(U, V, SU, SV, ok, chief);
    }

    /// <summary>Residual coma and field curvature of the coma corrector (fractions), from its spacing error.</summary>
    public (double Coma, double Field) CcResiduals() =>
        (Sc.CcResidComa + Sc.CcComaPerMM * Sc.CcBackfocusErr, Sc.CcResidField + Sc.CcFieldPerMM * Sc.CcBackfocusErr);

    /// <summary>Ideal coma corrector: removes the aberrations the aligned telescope has at this field point (so only
    /// the misalignment remains), except a residual from a wrong spacing.</summary>
    void ApplyCc(Vec2 chief, Pupil pupil, double[] U, double[] V, bool[] ok) {
        var rf = RefSystem();
        var uref = rf.DirectionFor(chief);
        var c0 = rf.ImageOf(uref);
        var (rc, rf2) = CcResiduals();
        double a = Sc.D / 2;
        double[][] poly = (rc != 0 || rf2 != 0) ? CcPoly(rf, uref, c0) : null;
        for (int i = 0; i < pupil.N; i++) {
            if (!ok[i]) continue;
            rf.TracePupil(pupil.X[i], pupil.Y[i], uref, RayChecks.None, out var hit);
            double eu = hit.Position.X - c0.X, ev = hit.Position.Y - c0.Y;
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

    /// <summary>Aberration of the aligned telescope at one field point as a polynomial in the pupil position:
    /// 1, x, y (field curvature/astigmatism part) and x², xy, y² (coma part), for u and v.</summary>
    double[][] CcPoly(Newtonian rf, Vec3 uref, Vec2 c0) {
        double a = Sc.D / 2;
        var rows = new List<double[]>(); var ru = new List<double>(); var rv = new List<double>();
        for (int i = 0; i < 9; i++) for (int j = 0; j < 9; j++) {
            double x = -1 + 2 * i / 8.0, y = -1 + 2 * j / 8.0;
            if (x * x + y * y > 1) continue;
            rf.TracePupil(x * a * 0.999, y * a * 0.999, uref, RayChecks.None, out var hit);
            rows.Add(new[] { 1, x, y, x * x, x * y, y * y }); ru.Add(hit.Position.X - c0.X); rv.Add(hit.Position.Y - c0.Y);
        }
        return new[] { LinAlg.Lstsq(rows, ru), LinAlg.Lstsq(rows, rv) };
    }

    // ---------- ground-truth geometry ----------
    /// <summary>C: where a star on the primary's axis is imaged (no coma there).</summary>
    public Vec2 ComaFreePoint() => ImageAlong(PAxis);

    /// <summary>H: image of a star whose ray through the primary's vertex passes the centre of the secondary.</summary>
    public Vec2 HoleCentrePoint() => ImageAlong((SecondaryCentre - PVertex).Normalized());

    Vec2 ImageAlong(Vec3 u) {
        var L = (Zs + 400) / u.Z;
        TraceFrom(PVertex + u * L, -u, RayChecks.None, out var hit);
        return hit.Position;
    }

    /// <summary>Focus position (mm) of best focus at field point <paramref name="q"/>: where the rays of the ring cross
    /// most closely (least squares over their positions and slopes).</summary>
    public double BestFocusAt(Vec2 q, Pupil ring) {
        var u = DirectionFor(q);
        var tr = TraceStar(u, ring, RayChecks.None);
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

    /// <summary>Best-focus surface over the sensor: focus = piston + tilt·q + curv·|q|², fitted on an n×n grid.</summary>
    public (double Piston, Vec2 Tilt, double Curv) FocalSurface(double frac = 0.8, int n = 5) {
        double W = Width * PixMM / 2 * frac, H = Height * PixMM / 2 * frac;
        var ring = MakeRing(Sc.D / 2 * 0.75, 24);
        var rows = new List<double[]>(); var rhs = new List<double>();
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) {
            var q = new Vec2(-W + 2 * W * i / (n - 1), -H + 2 * H * j / (n - 1));
            rows.Add(new[] { 1, q.X, q.Y, q.X * q.X + q.Y * q.Y });
            rhs.Add(BestFocusAt(q, ring));
        }
        var s = LinAlg.Lstsq(rows, rhs);
        return (s[0], new Vec2(s[1], s[2]), s[3]);
    }

    public Truth ComputeTruth() {
        var fs = FocalSurface();
        return new Truth(ComaFreePoint(), HoleCentrePoint(), fs.Tilt, fs.Piston, fs.Curv);
    }

    /// <summary>n pupil points on a circle of radius <paramref name="r"/> (mm).</summary>
    public static Pupil MakeRing(double r, int n) {
        var x = new double[n]; var y = new double[n];
        for (int i = 0; i < n; i++) { var a = 2 * Math.PI * i / n; x[i] = r * Math.Cos(a); y[i] = r * Math.Sin(a); }
        return new Pupil(x, y);
    }
}
