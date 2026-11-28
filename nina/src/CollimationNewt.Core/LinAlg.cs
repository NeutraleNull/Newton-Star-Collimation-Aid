namespace CollimationNewt.Core;

/// <summary>Small dense linear algebra (normal equations with partial pivoting).</summary>
public static class LinAlg {
    public static double[] Solve(double[][] a, double[] b) {
        int n = b.Length;
        var m = a.Select(r => (double[])r.Clone()).ToArray();
        var x = (double[])b.Clone();
        for (int c = 0; c < n; c++) {
            int p = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(m[r][c]) > Math.Abs(m[p][c])) p = r;
            (m[c], m[p]) = (m[p], m[c]); (x[c], x[p]) = (x[p], x[c]);
            var piv = m[c][c];
            if (Math.Abs(piv) < 1e-300) continue;
            for (int r = c + 1; r < n; r++) {
                var f = m[r][c] / piv;
                if (f == 0) continue;
                for (int k = c; k < n; k++) m[r][k] -= f * m[c][k];
                x[r] -= f * x[c];
            }
        }
        for (int c = n - 1; c >= 0; c--) {
            var s = x[c];
            for (int k = c + 1; k < n; k++) s -= m[c][k] * x[k];
            x[c] = s / m[c][c];
        }
        return x;
    }

    public static double[][] Normal(IReadOnlyList<double[]> rows, IReadOnlyList<double> w, out int m) {
        m = rows[0].Length;
        var a = new double[m][];
        for (int i = 0; i < m; i++) a[i] = new double[m];
        for (int k = 0; k < rows.Count; k++) {
            var ww = w == null ? 1 : w[k]; var r = rows[k];
            for (int i = 0; i < m; i++) for (int j = 0; j < m; j++) a[i][j] += ww * r[i] * r[j];
        }
        return a;
    }

    public static double[] Lstsq(IReadOnlyList<double[]> rows, IReadOnlyList<double> rhs, IReadOnlyList<double> w = null) {
        var a = Normal(rows, w, out int m);
        var b = new double[m];
        for (int k = 0; k < rows.Count; k++) {
            var ww = w == null ? 1 : w[k];
            for (int i = 0; i < m; i++) b[i] += ww * rows[k][i] * rhs[k];
        }
        return Solve(a, b);
    }

    /// <summary>Inverse of the normal matrix (parameter covariance up to the noise scale).</summary>
    public static double[][] LstsqCov(IReadOnlyList<double[]> rows, IReadOnlyList<double> w = null) => Inverse(Normal(rows, w, out _));

    /// <summary>Inverse of a (row i = Solve(a, e_i)).</summary>
    public static double[][] Inverse(double[][] a) {
        int m = a.Length;
        var inv = new double[m][];
        for (int i = 0; i < m; i++) { var e = new double[m]; e[i] = 1; inv[i] = Solve(a, e); }
        return inv;
    }

    public static double[] Inv2(double[] m) { var d = m[0] * m[3] - m[1] * m[2]; return new[] { m[3] / d, -m[1] / d, -m[2] / d, m[0] / d }; }
    public static double[] Mv(double[] m, double[] v) => new[] { m[0] * v[0] + m[1] * v[1], m[2] * v[0] + m[3] * v[1] };
}
