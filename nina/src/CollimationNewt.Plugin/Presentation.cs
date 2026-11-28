using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CollimationNewt.Core;
using CollimationNewt.Core.Optics;
using CollimationNewt.Core.Solver;

namespace CollimationNewt.Plugin;

public sealed class ScrewRow {
    public string Label { get; init; }
    public string Value { get; init; }
    public string Direction { get; init; }
    public string Detail { get; init; }
    public bool Quiet { get; init; }
    public bool Clockwise { get; init; }
}

/// <summary>One step of the step bar on top of the panel (1 Prepare, 2 Measure, 3 Adjust, 4 Confirm).</summary>
public sealed class FlowStepItem {
    public string Symbol { get; init; }   // number, or ✓ when done
    public string Label { get; init; }
    public bool IsCurrent { get; init; }
    public bool IsDone { get; init; }
    public bool IsLast { get; init; }
    public bool IsNotLast => !IsLast;
    public Brush CircleFill => IsCurrent ? new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32)) : IsDone ? new SolidColorBrush(Color.FromRgb(0x2E, 0x55, 0x30)) : Brushes.Transparent;
    public Brush CircleStroke => IsCurrent || IsDone ? Brushes.LightGreen : Brushes.Gray;
    public Brush TextBrush => IsCurrent ? Brushes.White : IsDone ? Brushes.LightGreen : Brushes.Gray;
    public System.Windows.FontWeight Weight => IsCurrent ? System.Windows.FontWeights.SemiBold : System.Windows.FontWeights.Normal;
}

public sealed class TipRow {
    /// <summary>Area in the UI language (the tip itself carries the German code).</summary>
    public string Area { get; init; }
    public string Level { get; init; }
    public string Text { get; init; }
    public string ActionLabel { get; init; }
    public AdvisorTip Tip { get; init; }
    public Brush Dot => Level switch { "warn" => Brushes.Coral, "info" => Brushes.SkyBlue, _ => Brushes.LightGreen };
}

/// <summary>Tilt plate drawing (300 x 200 canvas units), like the browser prototype.</summary>
public sealed class PlateModel {
    public Geometry Reference { get; init; }
    public Geometry Tilted { get; init; }
    public List<PlateScrew> Screws { get; init; } = new();
    /// <summary>Focuser azimuth (0°) on the dashed reference ring, canvas units.</summary>
    public Point FocuserMark { get; init; }
    /// <summary>Marker triangle pointing down onto <see cref="FocuserMark"/>.</summary>
    public Geometry FocuserMarker { get; init; }
    /// <summary>Label "Auszug"/"Focuser", right-aligned so that it ends just left of the marker.</summary>
    public string Caption { get; init; }
    public double CaptionRight { get; init; }
    public double CaptionTop { get; init; }
}
public sealed class PlateScrew { public double X { get; init; } public double Y { get; init; } public double BaseY { get; init; } public string Label { get; init; } public string Arrow { get; init; } }

public static class Presentation {
    /// <summary>A screw turn within its own error (or below <see cref="ScrewAdvice.MinUsefulTurnDeg"/>): "leave it".</summary>
    public static bool IsQuiet(ScrewAdvice s) => s.IsQuiet;

    /// <summary>Button text for an advisor tip, null if the tip has no (applicable) action.</summary>
    public static string ActionLabel(AdvisorTip t, string lang, bool flipAllowed) => Core.Http.TipLabels.ActionLabel(t, lang, flipAllowed);

    public static List<ScrewRow> ScrewRows(IEnumerable<ScrewAdvice> adv, bool clockwiseMeansUp, string lang) {
        var c = Strings.CultureOf(lang);
        return adv.Select(s => {
            bool quiet = IsQuiet(s);
            bool cw = (s.Deg > 0) == clockwiseMeansUp;
            var v = Math.Abs(s.Deg) < 10 ? Math.Abs(s.Deg).ToString("0.0", c) : Math.Round(Math.Abs(s.Deg)).ToString(c);
            double t = Math.Abs(s.Deg) / 360;
            string frac = t < 1.0 / 200 ? "" : Math.Round(1 / t) <= 1 ? Strings.F(lang, "turnFrac", t.ToString("0.0", c)) : Strings.F(lang, "turnFracN", Math.Round(1 / t));
            return new ScrewRow {
                Label = s.Label, Quiet = quiet, Clockwise = cw,
                Value = quiet ? "≈ 0°" : v + "°",
                Direction = quiet ? "" : Strings.Get(lang, cw ? "cw" : "ccw"),
                Detail = $"± {s.ErrDeg.ToString("0.0", c)}° " + (quiet ? Strings.Get(lang, "noise") : frac),
            };
        }).ToList();
    }

    public static PlateModel Plate(double tiltX, double tiltY, Screws screws, IList<ScrewAdvice> adv, bool flipY, string caption) {
        const double cx = 150, cy = 112, R = 108, sq = 0.42;
        double mag = Math.Sqrt(tiltX * tiltX + tiltY * tiltY);
        double e = mag > 0 ? Math.Min(46, 46 * mag / 1.5e-3) / (mag * R) : 0;
        Point Pr(double x, double y, double z) => new(cx + (flipY ? -y : y) * R, cy - x * R * sq - z);
        double Z(double x, double y) => (tiltX * y - tiltY * x) * R * e;
        var refG = new StreamGeometry(); var tilG = new StreamGeometry();
        using (var a = refG.Open()) using (var b = tilG.Open()) {
            for (int i = 0; i <= 64; i++) {
                double t = 2 * Math.PI * i / 64, x = Math.Cos(t), y = Math.Sin(t);
                if (i == 0) { a.BeginFigure(Pr(x, y, 0), false, true); b.BeginFigure(Pr(x, y, Z(x, y)), true, true); }
                else { a.LineTo(Pr(x, y, 0), true, false); b.LineTo(Pr(x, y, Z(x, y)), true, false); }
            }
        }
        refG.Freeze(); tilG.Freeze();
        var list = new List<PlateScrew>();
        if (screws != null) for (int i = 0; i < screws.Angles.Length; i++) {
            double a = screws.Angles[i] * Math.PI / 180, x = 0.82 * Math.Cos(a), y = 0.82 * Math.Sin(a);
            var p0 = Pr(x, y, 0); var p1 = Pr(x, y, Z(x, y));
            // same criterion as the screw list: no arrow for a turn the list shows as "≈ 0°"
            string arrow = adv != null && !IsQuiet(adv[i]) ? (adv[i].Deg > 0 ? "▲" : "▼") : "";
            list.Add(new PlateScrew { X = p1.X, Y = p1.Y, BaseY = p0.Y, Label = screws.Labels[i], Arrow = arrow });
        }
        // focuser marker on the untilted reference rim: azimuth 0 points to the focuser, for the primary (seen from
        // behind) and the mirrored secondary alike; a triangle pointing down onto the ring, the label to its left
        var fm = Pr(1, 0, 0);
        var marker = new StreamGeometry();
        using (var g = marker.Open()) {
            g.BeginFigure(new Point(fm.X - 7, fm.Y - 14), true, true);
            g.LineTo(new Point(fm.X + 7, fm.Y - 14), true, false);
            g.LineTo(new Point(fm.X, fm.Y - 1), true, false);
        }
        marker.Freeze();
        return new PlateModel {
            Reference = refG, Tilted = tilG, Screws = list, FocuserMark = fm, FocuserMarker = marker,
            Caption = caption, CaptionRight = 300 - (fm.X - 11), CaptionTop = fm.Y - 20,
        };
    }

    /// <summary>Downsampled, stretched preview of the frame with donut fits and measured points.</summary>
    public static BitmapSource Preview(float[] data, int w, int h, SessionResult r, double pixMM, int maxWidth = 900) {
        int f = Math.Max(1, (w + maxWidth - 1) / maxWidth);
        int pw = w / f, ph = h / f;
        var small = new float[pw * ph];
        for (int y = 0; y < ph; y++) for (int x = 0; x < pw; x++) {
            double s = 0;
            for (int j = 0; j < f; j++) for (int i = 0; i < f; i++) s += data[(y * f + j) * w + x * f + i];
            small[y * pw + x] = (float)(s / (f * f));
        }
        var sorted = small.Where((_, i) => i % 7 == 0).OrderBy(v => v).ToArray();
        double lo = sorted[(int)(sorted.Length * 0.4)], hi = sorted[(int)(sorted.Length * 0.998)];
        var px = new byte[pw * ph * 4];
        for (int i = 0; i < pw * ph; i++) {
            var v = (byte)(255 * Math.Pow(Math.Clamp((small[i] - lo) / Math.Max(1e-6, hi - lo), 0, 1), 0.6));
            px[4 * i] = v; px[4 * i + 1] = v; px[4 * i + 2] = v; px[4 * i + 3] = 255;
        }
        void Put(double x, double y, byte rr, byte gg, byte bb) {
            int ix = (int)x, iy = (int)y;
            if (ix < 0 || iy < 0 || ix >= pw || iy >= ph) return;
            int k = 4 * (iy * pw + ix); px[k] = bb; px[k + 1] = gg; px[k + 2] = rr;
        }
        void Circle(double x, double y, double rad, byte rr, byte gg, byte bb) {
            int n = Math.Max(16, (int)(rad * 6));
            for (int i = 0; i < n; i++) { var t = 2 * Math.PI * i / n; Put(x + rad * Math.Cos(t), y + rad * Math.Sin(t), rr, gg, bb); }
        }
        void Line(double x0, double y0, double x1, double y1, byte rr, byte gg, byte bb) {
            int n = (int)Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) + 1;
            for (int i = 0; i <= n; i++) Put(x0 + (x1 - x0) * i / n, y0 + (y1 - y0) * i / n, rr, gg, bb);
        }
        foreach (var d in r.Donuts) {
            Circle(d.X / f, d.Y / f, d.R / f, 150, 160, 180);
            Line(d.X / f, d.Y / f, (d.X + 6 * (d.Ix - d.X)) / f, (d.Y + 6 * (d.Iy - d.Y)) / f, 99, 199, 255);
        }
        double scx = pw / 2.0, scy = ph / 2.0;
        Line(scx - 12, scy, scx + 12, scy, 233, 237, 246); Line(scx, scy - 12, scx, scy + 12, 233, 237, 246);
        if (r.C != null) {
            double x = (w / 2.0 + r.C[0] / pixMM) / f, y = (h / 2.0 - r.C[1] / pixMM) / f;
            for (double rad = 2; rad <= 6; rad += 1) Circle(x, y, rad, 255, 122, 89);
        }
        if (r.T != null) {
            double len = Math.Sqrt(r.T[0] * r.T[0] + r.T[1] * r.T[1]);
            double L = Math.Min(pw, ph) * 0.18 * Math.Min(1, len / 2e-3) / Math.Max(1e-9, len);
            Line(scx, scy, scx + r.T[0] * L, scy - r.T[1] * L, 195, 166, 255);
        }
        var bmp = BitmapSource.Create(pw, ph, 96, 96, PixelFormats.Bgra32, null, px, pw * 4);
        bmp.Freeze();
        return bmp;
    }
}
