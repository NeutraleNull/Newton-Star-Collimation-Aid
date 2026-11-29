// Small vector and matrix types for the optics and the field fits.
//
// They let the formulas read like the physics: `p + t * d` (a point moved along a ray) instead of
// `Add(p, Scl(d, t))`. They are structs, so they live on the stack instead of in small arrays that
// the garbage collector has to clean up again.
//
// Every operator does its arithmetic in the same order as the array helpers it replaced, so results stay
// bit-identical to before. (The JavaScript reference in core/*.js agrees within the tolerances of the cross-check tests.)
namespace CollimationNewt.Core;

/// <summary>A point or a direction in a plane: a position on the sensor (mm), the offset of a donut's hole
/// (mm), a tilt about two axes (rad) ...</summary>
public readonly record struct Vec2(double X, double Y) {
    public static Vec2 Zero => default;

    /// <summary>Component 0 (X) or 1 (Y), for loops over both axes.</summary>
    public double this[int i] => i switch { 0 => X, 1 => Y, _ => throw new ArgumentOutOfRangeException(nameof(i)) };

    public double Length => Math.Sqrt(X * X + Y * Y);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
    public static Vec2 operator *(double k, Vec2 a) => new(k * a.X, k * a.Y);
    public static Vec2 operator *(Vec2 a, double k) => new(a.X * k, a.Y * k);
    public static Vec2 operator /(Vec2 a, double k) => new(a.X / k, a.Y / k);

    public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

    /// <summary>The same function applied to both components (e.g. an error floor).</summary>
    public Vec2 Map(Func<double, double> f) => new(f(X), f(Y));

    public double[] ToArray() => new[] { X, Y };
    public static Vec2 From(IReadOnlyList<double> a) => new(a[0], a[1]);
    public override string ToString() => $"({X:G6}, {Y:G6})";
}

/// <summary>A 2×2 matrix, written row by row:
/// <code>
/// | XX  XY |
/// | YX  YY |
/// </code>
/// Applied to a vector q it gives (XX·q.X + XY·q.Y, YX·q.X + YY·q.Y). In the field fits it says how something
/// changes across the field, e.g. how far the shadow of the secondary moves per mm of field position.</summary>
public readonly record struct Mat2(double XX, double XY, double YX, double YY) {
    public static Mat2 Identity => new(1, 0, 0, 1);
    /// <summary>k times the identity: the same factor on both axes, no rotation.</summary>
    public static Mat2 Scale(double k) => new(k, 0, 0, k);

    /// <summary>Entry 0..3 in reading order (XX, XY, YX, YY).</summary>
    public double this[int i] => i switch { 0 => XX, 1 => XY, 2 => YX, 3 => YY, _ => throw new ArgumentOutOfRangeException(nameof(i)) };

    /// <summary>Determinant: 0 when the matrix squashes the plane onto a line (then it has no inverse).</summary>
    public double Det => XX * YY - XY * YX;

    /// <summary>The matrix that undoes this one (only valid when <see cref="Det"/> is not 0).</summary>
    public Mat2 Inverse() { var d = Det; return new(YY / d, -XY / d, -YX / d, XX / d); }

    public static Vec2 operator *(Mat2 m, Vec2 v) => new(m.XX * v.X + m.XY * v.Y, m.YX * v.X + m.YY * v.Y);
    public static Mat2 operator *(Mat2 a, Mat2 b) => new(
        a.XX * b.XX + a.XY * b.YX, a.XX * b.XY + a.XY * b.YY,
        a.YX * b.XX + a.YY * b.YX, a.YX * b.XY + a.YY * b.YY);
    public static Mat2 operator *(double k, Mat2 m) => new(k * m.XX, k * m.XY, k * m.YX, k * m.YY);
    public static Mat2 operator /(Mat2 m, double k) => new(m.XX / k, m.XY / k, m.YX / k, m.YY / k);
    public static Mat2 operator -(Mat2 a, Mat2 b) => new(a.XX - b.XX, a.XY - b.XY, a.YX - b.YX, a.YY - b.YY);

    /// <summary>Sum of the products of matching entries (both matrices read as 4-vectors). With b = a it is the
    /// squared size of a; divided by that it tells how much of a points "in the direction" of b.</summary>
    public static double Dot(Mat2 a, Mat2 b) {
        double t = 0;
        t += a.XX * b.XX; t += a.XY * b.XY; t += a.YX * b.YX; t += a.YY * b.YY;
        return t;
    }

    public double[] ToArray() => new[] { XX, XY, YX, YY };
    public static Mat2 From(IReadOnlyList<double> a) => new(a[0], a[1], a[2], a[3]);
    public override string ToString() => $"[{XX:G6} {XY:G6}; {YX:G6} {YY:G6}]";
}

/// <summary>A point or a direction in space (telescope frame, mm): z along the tube towards the sky, x towards
/// the focuser.</summary>
public readonly record struct Vec3(double X, double Y, double Z) {
    public static Vec3 Zero => default;
    public static Vec3 UnitX => new(1, 0, 0);
    public static Vec3 UnitY => new(0, 1, 0);
    public static Vec3 UnitZ => new(0, 0, 1);

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(double k, Vec3 a) => new(k * a.X, k * a.Y, k * a.Z);
    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static Vec3 operator /(Vec3 a, double k) => new(a.X / k, a.Y / k, a.Z / k);

    /// <summary>Length of a times length of b times the cosine of the angle between them: 0 for perpendicular
    /// directions; with a unit vector b, how far a reaches along b.</summary>
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>A vector perpendicular to both a and b (right-hand rule).</summary>
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>The same direction with length 1.</summary>
    public Vec3 Normalized() { var l = Math.Sqrt(Dot(this, this)); return new(X / l, Y / l, Z / l); }

    /// <summary>This vector turned by <paramref name="angle"/> (rad) about the unit vector <paramref name="axis"/>
    /// (Rodrigues' rotation formula).</summary>
    public Vec3 RotatedAbout(Vec3 axis, double angle) {
        double c = Math.Cos(angle), s = Math.Sin(angle), along = Dot(axis, this);
        return this * c + Cross(axis, this) * s + axis * (along * (1 - c));
    }

    public double[] ToArray() => new[] { X, Y, Z };
    public override string ToString() => $"({X:G6}, {Y:G6}, {Z:G6})";
}

/// <summary>A 3×3 matrix given by its rows; here always a rotation (a tilted mirror or camera).</summary>
public readonly record struct Mat3(Vec3 Row0, Vec3 Row1, Vec3 Row2) {
    /// <summary>Rotation by <paramref name="ax"/> about x, then <paramref name="ay"/> about y (rad): the tilt of a
    /// mirror cell, R = Ry(ay)·Rx(ax).</summary>
    public static Mat3 RotationYX(double ax, double ay) {
        double cx = Math.Cos(ax), sx = Math.Sin(ax), cy = Math.Cos(ay), sy = Math.Sin(ay);
        return new(new(cy, sy * sx, sy * cx), new(0, cx, -sx), new(-sy, cy * sx, cy * cx));
    }

    /// <summary>Rotation by <paramref name="ay"/> about y, then <paramref name="az"/> about z (rad): the tilt of the
    /// camera on the focuser, R = Rz(az)·Ry(ay).</summary>
    public static Mat3 RotationZY(double ay, double az) {
        double cy = Math.Cos(ay), sy = Math.Sin(ay), cz = Math.Cos(az), sz = Math.Sin(az);
        return new(new(cz * cy, -sz, cz * sy), new(sz * cy, cz, sz * sy), new(-sy, 0, cy));
    }

    /// <summary>The rotated vector.</summary>
    public static Vec3 operator *(Mat3 m, Vec3 v) => new(Vec3.Dot(m.Row0, v), Vec3.Dot(m.Row1, v), Vec3.Dot(m.Row2, v));

    /// <summary>The vector rotated back (the transpose undoes a rotation).</summary>
    public Vec3 TransposeTimes(Vec3 v) => Row0 * v.X + Row1 * v.Y + Row2 * v.Z;
}
