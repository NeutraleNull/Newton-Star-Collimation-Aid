// Port of core/advisor.js: tells the user how to change focus position and exposure.
// Each tip carries a stable Id plus Params (pre-formatted for the language) and Text in the requested
// language (AdvisorContext.Lang, "de" | "en"). The texts are copied verbatim from ADVISOR_TEXTS.
// Area stays the German code (Fokus, Messung, Belichtung, Sternfeld, Seeing): the UIs map it.
using System.Globalization;
using System.Numerics;
using CollimationNewt.Core.Analysis;

namespace CollimationNewt.Core;

public sealed record TipAction {
    public double? DefocusMM { get; init; }
    public double? ExpFactor { get; init; }
    public double? Exposure { get; init; }
    public bool Flip { get; init; }
    /// <summary>Button text from the advisor (only for flip, in the tip's language); null = generic "apply".</summary>
    public string Label { get; init; }
}

/// <summary>Tip parameters, already formatted for the tip's language: strings, plus the boolean "outwards".</summary>
public sealed class TipParams : Dictionary<string, object> {
    /// <summary>The value as text ("" if missing).</summary>
    public string S(string key) => TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
    /// <summary>JS truthiness of a parameter: true, or a non-empty string.</summary>
    public bool Is(string key) => TryGetValue(key, out var v) && (v is bool b ? b : v is string s ? s.Length > 0 : v != null);
}

public sealed record AdvisorTip(string Id, string Area, string Level, TipParams Params, string Text, TipAction Action = null);

public sealed class FrameScatter { public double C, T, TolC, TolT; }

public sealed class AdvisorContext {
    public double N, PixMM, SeeingFwhmPx = 2;
    public double FocusNow;
    public string MeasMode;
    public double SysC, TolC = double.NaN;
    public bool NearFocus;
    /// <summary>A shadow reference calibrated from both focus sides exists.</summary>
    public bool Calibrated;
    public double? CalErr;
    /// <summary>Optional scatter of the single-frame results (seeing / thermal warning).</summary>
    public FrameScatter FrameScatter;
    /// <summary>"de" or "en" (anything else: "de", like the JS reference).</summary>
    public string Lang = "de";
}

public sealed record FrameRecord(FrameStats Stats, double Focus, double Exposure);

/// <summary>DE/EN texts of the assistant (verbatim copy of ADVISOR_TEXTS in core/advisor.js).</summary>
public static class AdvisorTexts {
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<TipParams, string>>> All =
        new Dictionary<string, IReadOnlyDictionary<string, Func<TipParams, string>>> {
            ["de"] = new Dictionary<string, Func<TipParams, string>> {
                ["focus.inFocus"] = p => $"Praktisch im Fokus, keine Donuts. Raus- oder reinfahren, etwa auf {p.S("target")}.",
                ["focus.noDonuts"] = p => $"Keine auswertbaren Donuts. Defokus prüfen, etwa {p.S("target")}, und ein Feld mit einzeln stehenden Sternen wählen.",
                ["focus.noStars"] = _ => "Keine Sterne erkannt. Wolken, Belichtung und Fokus prüfen.",
                ["focus.tooSmall"] = p => $"Donuts zu klein (Radius {p.S("radius")} px): {(p.Is("outwards") ? "weiter rausfahren (extrafokal)" : "weiter reinfahren (intrafokal)")}, etwa auf {p.S("target")}.",
                ["focus.overlap"] = p => $"Viele Donuts überlappen oder sind beschnitten ({p.S("loss")} %): {(p.Is("outwards") ? "etwas reinfahren" : "etwas rausfahren")}, etwa auf {p.S("target")}.",
                ["focus.ok"] = p => $"Defokus passt (Donut-Radius {p.S("radius")} px).",
                ["focus.tooLarge"] = p => $"Donuts größer als nötig (Radius {p.S("radius")} px): {(p.Is("outwards") ? "etwas reinfahren" : "etwas rausfahren")}, etwa {p.S("target")} reicht und lässt mehr Sterne ohne Überlappung zu.",
                ["meas.single"] = p => $"Nur eine Fokusseite, ein Abstand: Der Hauptspiegel stützt sich auf die Modellreferenz für den Fangspiegelschatten{(p.Is("sys") ? $" (systematisch ca. ±{p.S("sys")} mm{(p.Is("tol") ? $" bei {p.S("tol")} mm Toleranz" : "")})" : "")}, und der Bildfeld-Tilt (Fangspiegel) ist von einer Seite nur grob bestimmbar. Am besten einmal durch den Fokus auf die andere Seite; alternativ ein zweiter Abstand auf dieser Seite, z. B. {p.S("second")}.",
                ["meas.singleCal"] = _ => "Eine Fokusseite mit kalibrierter Schattenreferenz: Der Hauptspiegel wird fast so genau gemessen wie mit beiden Seiten. Der Bildfeld-Tilt (Fangspiegel) ist von einer Seite nur grob bestimmbar – den Fangspiegel nach „Neu vermessen“ (beide Seiten) justieren.",
                ["meas.two"] = _ => "Zwei Abstände auf einer Seite: Hauptspiegel ohne Modellreferenz. Für den Fangspiegel-Tilt bringt die andere Fokusseite noch etwa Faktor 2.",
                ["meas.both"] = _ => "Beide Fokusseiten im Messfenster: höchste Genauigkeit.",
                ["exp.saturated"] = p => $"{p.S("frac")} % der Donuts sind gesättigt. Kürzer belichten oder Gain senken.",
                ["exp.weak"] = p => $"Auch die helleren Donut-Ringe sind schwach (S/N {p.S("snr")} pro Pixel). Länger belichten, etwa {p.S("exp")} s.",
                ["exp.min"] = p => $"Mindestens {p.S("min")} s belichten, damit sich das Brodeln der Luft ausmittelt.",
                ["exp.ok"] = p => $"Belichtung passt (Ring-S/N {p.S("snr")}, keine Sättigung).",
                ["field.sparse"] = p => $"Nur {p.S("used")} brauchbare Donuts. Ein sternreicheres Feld wählen (Milchstraße, offener Sternhaufen) – wichtig sind Sterne bis in die Ecken.",
                ["seeing.scatter"] = _ => "Die Einzelmessungen streuen stark. Länger mitteln; bleibt die Streuung über Minuten, ist der Spiegel vermutlich noch nicht ausgekühlt.",
                ["label.otherSide"] = _ => "Andere Fokusseite",
            },
            ["en"] = new Dictionary<string, Func<TipParams, string>> {
                ["focus.inFocus"] = p => $"Practically in focus, no donuts. Move out or in, to about {p.S("target")}.",
                ["focus.noDonuts"] = p => $"No usable donuts. Check the defocus, about {p.S("target")}, and pick a field with well separated stars.",
                ["focus.noStars"] = _ => "No stars detected. Check clouds, exposure and focus.",
                ["focus.tooSmall"] = p => $"Donuts too small (radius {p.S("radius")} px): {(p.Is("outwards") ? "move further out (extrafocal)" : "move further in (intrafocal)")}, to about {p.S("target")}.",
                ["focus.overlap"] = p => $"Many donuts overlap or are clipped ({p.S("loss")} %): {(p.Is("outwards") ? "move in a little" : "move out a little")}, to about {p.S("target")}.",
                ["focus.ok"] = p => $"Defocus is fine (donut radius {p.S("radius")} px).",
                ["focus.tooLarge"] = p => $"Donuts larger than needed (radius {p.S("radius")} px): {(p.Is("outwards") ? "move in a little" : "move out a little")}; about {p.S("target")} is enough and leaves more stars without overlap.",
                ["meas.single"] = p => $"Only one focus side, one distance: the primary relies on the model reference for the secondary shadow{(p.Is("sys") ? $" (systematic about ±{p.S("sys")} mm{(p.Is("tol") ? $" at {p.S("tol")} mm tolerance" : "")})" : "")}, and the field tilt (secondary) is only roughly known from one side. Best go through focus to the other side once; alternatively a second distance on this side, e.g. {p.S("second")}.",
                ["meas.singleCal"] = _ => "One focus side with a calibrated shadow reference: the primary is measured almost as accurately as with both sides. The field tilt (secondary) is only roughly known from one side – adjust the secondary after “Measure again” (both sides).",
                ["meas.two"] = _ => "Two distances on one side: primary without the model reference. For the secondary tilt the other focus side still gains about a factor of 2.",
                ["meas.both"] = _ => "Both focus sides in the measurement window: highest accuracy.",
                ["exp.saturated"] = p => $"{p.S("frac")} % of the donuts are saturated. Shorten the exposure or lower the gain.",
                ["exp.weak"] = p => $"Even the brighter donut rings are faint (S/N {p.S("snr")} per pixel). Expose longer, about {p.S("exp")} s.",
                ["exp.min"] = p => $"Expose at least {p.S("min")} s so that the boiling of the air averages out.",
                ["exp.ok"] = p => $"Exposure is fine (ring S/N {p.S("snr")}, no saturation).",
                ["field.sparse"] = p => $"Only {p.S("used")} usable donuts. Pick a richer field (Milky Way, open cluster) – stars out to the corners matter.",
                ["seeing.scatter"] = _ => "The single measurements scatter a lot. Average longer; if the scatter persists for minutes, the mirror has probably not cooled down yet.",
                ["label.otherSide"] = _ => "Other focus side",
            },
        };

    /// <summary>"en" for English, else "de" (the JS reference falls back to German).</summary>
    public static string Normalize(string lang) => lang != null && All.ContainsKey(lang) ? lang : "de";

    /// <summary>Number like JS toFixed(digits), with the German decimal comma for "de".</summary>
    public static string Num(string lang, double v, int digits) {
        var s = Fixed(v, digits);
        return lang == "de" ? s.Replace('.', ',') : s;
    }

    /// <summary>JS Number.prototype.toFixed: rounds the exact binary value half up (.NET's "F" format rounds exact
    /// ties to even: 2.5 -> "2", JS "3"), "-" for negative values (also -0.04 -> "-0.0"), none for -0.</summary>
    public static string Fixed(double v, int digits) {
        if (!double.IsFinite(v) || Math.Abs(v) >= 1e21) return v.ToString(CultureInfo.InvariantCulture);
        bool neg = v < 0;
        long bits = BitConverter.DoubleToInt64Bits(Math.Abs(v));
        int exp = (int)((bits >> 52) & 0x7FF);
        long man = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp = 1; else man |= 1L << 52;
        exp -= 1075; // |v| = man * 2^exp exactly
        var scaled = new BigInteger(man) * BigInteger.Pow(10, digits);
        BigInteger n;
        if (exp >= 0) n = scaled << exp;
        else {
            var den = BigInteger.One << -exp;
            n = BigInteger.DivRem(scaled, den, out var rem);
            if (rem * 2 >= den) n += 1; // the larger n on a tie
        }
        var s = n.ToString(CultureInfo.InvariantCulture).PadLeft(digits + 1, '0');
        if (digits > 0) s = s[..^digits] + "." + s[^digits..];
        return neg ? "-" + s : s;
    }

    /// <summary>JS String(Math.round(v)).</summary>
    public static string Round(double v) => Fixed(Math.Floor(v + 0.5), 0);
}

public static class Advisor {
    public const double MinRadiusFwhm = 6, MinRadiusPx = 15, MaxLossFrac = 0.35, MinRingSNR = 4, GoodRingSNR = 10, MaxSatFrac = 0.05, MinExposure = 2;
    public const int MinDonuts = 15;

    static double Med(IEnumerable<double> v) { var s = v.Where(double.IsFinite).OrderBy(x => x).ToList(); return s.Count > 0 ? s[s.Count >> 1] : double.NaN; }

    public static List<AdvisorTip> Advise(IList<FrameRecord> frames, AdvisorContext ctx) {
        var lang = AdvisorTexts.Normalize(ctx.Lang);
        var T = AdvisorTexts.All[lang];
        string Num(double v, int d) => AdvisorTexts.Num(lang, v, d);
        var tips = new List<AdvisorTip>();
        void Say(string id, string area, string level, TipParams p = null, TipAction a = null) {
            p ??= new TipParams();
            if (a is { Flip: true }) a = a with { Label = T["label.otherSide"](p) };
            tips.Add(new AdvisorTip(id, area, level, p, T[id](p), a));
        }

        double rMin = Math.Max(MinRadiusPx, MinRadiusFwhm * (ctx.SeeingFwhmPx > 0 ? ctx.SeeingFwhmPx : 2));
        double MmFor(double rPx) => 2 * ctx.N * rPx * ctx.PixMM;
        int side = double.IsNaN(ctx.FocusNow) || ctx.FocusNow == 0 ? 1 : Math.Sign(ctx.FocusNow);
        bool outwards = side > 0;
        string Fmt(double mm) => (side > 0 ? "+" : "−") + Num(mm, 1) + " mm";

        if (ctx.NearFocus) {
            var t = MmFor(rMin * 1.4);
            Say("focus.inFocus", "Fokus", "warn", new TipParams { ["target"] = Fmt(t) }, new TipAction { DefocusMM = t });
            return tips;
        }
        // deviation from JS: without any frame (all dropped by the shake protection) there is nothing to judge
        if (frames.Count == 0) return tips;
        double R = Med(frames.Select(f => f.Stats.MedR)), snr = Med(frames.Select(f => f.Stats.P75RingSNR));
        double used = Med(frames.Select(f => (double)f.Stats.Used)), blobs = Med(frames.Select(f => (double)f.Stats.Blobs));
        double sat = Med(frames.Select(f => (double)f.Stats.Saturated));
        double exp = Med(frames.Select(f => f.Exposure)), defocus = Math.Abs(Med(frames.Select(f => f.Focus)));

        // fraction of detected blobs lost to overlaps, clipping or failed fits (median over frames)
        var losses = frames.Where(f => f.Stats.Blobs > 0).Select(f => Math.Min(1.0, (f.Stats.Shape + f.Stats.FitFail + f.Stats.Saturated) / (double)f.Stats.Blobs)).OrderBy(x => x).ToList();
        var loss = losses.Count > 0 ? losses[losses.Count >> 1] : 0;
        if (!double.IsFinite(R)) {
            // no donut measured in these frames: radius and S/N are unknown
            if (blobs > 0) {
                var t = MmFor(rMin * 1.4);
                Say("focus.noDonuts", "Fokus", "warn", new TipParams { ["target"] = Fmt(t) }, new TipAction { DefocusMM = t });
            } else Say("focus.noStars", "Fokus", "warn");
        } else if (R < rMin) {
            var t = MmFor(rMin * 1.2);
            Say("focus.tooSmall", "Fokus", "warn", new TipParams { ["radius"] = AdvisorTexts.Fixed(R, 0), ["outwards"] = outwards, ["target"] = Fmt(t) }, new TipAction { DefocusMM = t });
        } else if (loss > MaxLossFrac || used < MinDonuts) {
            if (R > 1.8 * rMin) {
                var t = Math.Max(MmFor(rMin * 1.2), defocus * 0.7);
                Say("focus.overlap", "Fokus", "warn", new TipParams { ["loss"] = AdvisorTexts.Round(loss * 100), ["outwards"] = outwards, ["target"] = Fmt(t) }, new TipAction { DefocusMM = t });
            } else Say("focus.ok", "Fokus", "ok", new TipParams { ["radius"] = AdvisorTexts.Fixed(R, 0) });
        } else if (R > 2.5 * rMin) {
            // simulation (f/3.75, 2" seeing): radius 44 px gave a 3x worse tilt than 18-27 px
            var t = MmFor(rMin * 1.6);
            Say("focus.tooLarge", "Fokus", "info", new TipParams { ["radius"] = AdvisorTexts.Fixed(R, 0), ["outwards"] = outwards, ["target"] = Fmt(t) }, new TipAction { DefocusMM = t });
        } else Say("focus.ok", "Fokus", "ok", new TipParams { ["radius"] = AdvisorTexts.Fixed(R, 0) });

        // ---- measurement mode (which focus positions have been measured) ----
        if (ctx.MeasMode == "single" && ctx.Calibrated) {
            Say("meas.singleCal", "Messung", "info");
        } else if (ctx.MeasMode == "single") {
            var second = R >= 1.5 * rMin ? MmFor(rMin * 1.1) : MmFor(Math.Min(2.4 * rMin, R * 1.5));
            Say("meas.single", "Messung", "info", new TipParams {
                ["sys"] = ctx.SysC != 0 && !double.IsNaN(ctx.SysC) ? Num(ctx.SysC, 2) : "",
                ["tol"] = double.IsFinite(ctx.TolC) ? Num(ctx.TolC, 2) : "",
                ["second"] = Fmt(second),
            }, new TipAction { Flip = true });
        } else if (ctx.MeasMode == "two") {
            Say("meas.two", "Messung", "info", null, new TipAction { Flip = true });
        } else if (ctx.MeasMode == "both") Say("meas.both", "Messung", "ok");

        // ---- exposure ----
        var satFrac = blobs > 0 ? sat / blobs : 0;
        if (satFrac > MaxSatFrac) Say("exp.saturated", "Belichtung", "warn", new TipParams { ["frac"] = AdvisorTexts.Round(satFrac * 100) }, new TipAction { ExpFactor = 0.6 });
        else if (snr < MinRingSNR) {
            var f = Math.Min(4, Math.Pow(GoodRingSNR / snr, 2));
            Say("exp.weak", "Belichtung", "warn", new TipParams { ["snr"] = Num(snr, 1), ["exp"] = AdvisorTexts.Fixed(exp * f, 0) }, new TipAction { ExpFactor = f });
        } else if (exp < MinExposure) Say("exp.min", "Belichtung", "info", new TipParams { ["min"] = MinExposure.ToString(CultureInfo.InvariantCulture) }, new TipAction { Exposure = MinExposure });
        else if (double.IsFinite(snr)) Say("exp.ok", "Belichtung", "ok", new TipParams { ["snr"] = Num(snr, 1) }); // without donuts the ring S/N is unknown: no verdict

        // ---- star field ----
        if (used < MinDonuts && R >= rMin && snr >= MinRingSNR)
            Say("field.sparse", "Sternfeld", "warn", new TipParams { ["used"] = AdvisorTexts.Round(used) });

        // ---- seeing / thermal ----
        if (ctx.FrameScatter is { } fs && (fs.C > 2 * fs.TolC || fs.T > 2 * fs.TolT)) Say("seeing.scatter", "Seeing", "warn");
        return tips;
    }
}
