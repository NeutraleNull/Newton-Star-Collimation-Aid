// Measurement assistant: stable tip ids, DE/EN texts (verbatim copy of ADVISOR_TEXTS), number formats.
using CollimationNewt.Core.Analysis;
using Xunit;

namespace CollimationNewt.Core.Tests;

public class AdvisorTests {
    static FrameRecord Frame(double medR = 22, int used = 30, double snr = 9.24, int saturated = 0, double focus = 1.5, double exp = 2) =>
        new(new FrameStats { Blobs = 40, Shape = 2, FitFail = 1, Saturated = saturated, Used = used, MedR = medR, P75RingSNR = snr }, focus, exp);

    static AdvisorContext Ctx(string lang, string measMode = null, bool calibrated = false, double focus = 1.5) => new() {
        N = 3.75, PixMM = 0.015, SeeingFwhmPx = 1.7, FocusNow = focus, MeasMode = measMode, SysC = 0.123, TolC = 0.18,
        Calibrated = calibrated, CalErr = 0.03, Lang = lang,
    };

    static List<AdvisorTip> Advise(string lang, string measMode = null, bool calibrated = false, params FrameRecord[] frames) =>
        Advisor.Advise(frames.Length > 0 ? frames : new[] { Frame(), Frame(22.3), Frame(22.6) }, Ctx(lang, measMode, calibrated));

    [Fact]
    public void TipIdsAreStableAndLanguageIndependent() {
        var de = Advise("de", "single");
        var en = Advise("en", "single");
        Assert.Equal(new[] { "focus.ok", "meas.single", "exp.ok" }, de.Select(t => t.Id));
        Assert.Equal(de.Select(t => t.Id), en.Select(t => t.Id));
        // the area stays the German code in both languages (the UIs map it)
        Assert.Equal(new[] { "Fokus", "Messung", "Belichtung" }, en.Select(t => t.Area));
        Assert.Equal(de.Select(t => t.Level), en.Select(t => t.Level));
        Assert.Equal(new[] { "focus.tooSmall" }, Advise("de", null, false, Frame(8)).Where(t => t.Area == "Fokus").Select(t => t.Id));
        Assert.Equal("exp.saturated", Advise("en", null, false, Frame(saturated: 5)).Single(t => t.Area == "Belichtung").Id);
    }

    [Fact]
    public void GermanAndEnglishTextsDifferAndUseTheirDecimalSeparator() {
        var de = Advise("de", "single");
        var en = Advise("en", "single");
        for (int i = 0; i < de.Count; i++) Assert.NotEqual(de[i].Text, en[i].Text);
        var expDe = de.Single(t => t.Id == "exp.ok");
        var expEn = en.Single(t => t.Id == "exp.ok");
        Assert.Equal("Belichtung passt (Ring-S/N 9,2, keine Sättigung).", expDe.Text);
        Assert.Equal("Exposure is fine (ring S/N 9.2, no saturation).", expEn.Text);
        Assert.Equal("9,2", expDe.Params["snr"]);
        Assert.Equal("9.2", expEn.Params["snr"]);
        var mDe = de.Single(t => t.Id == "meas.single");
        var mEn = en.Single(t => t.Id == "meas.single");
        Assert.Contains("±0,12 mm bei 0,18 mm Toleranz", mDe.Text);
        Assert.Contains("±0.12 mm at 0.18 mm tolerance", mEn.Text);
        Assert.Equal("+3,8 mm", mDe.Params["second"]);
        Assert.Equal("+3.8 mm", mEn.Params["second"]);
        // the flip action label comes from label.otherSide in the tip's language
        Assert.Equal("Andere Fokusseite", mDe.Action.Label);
        Assert.Equal("Other focus side", mEn.Action.Label);
        // intrafocal targets use a real minus sign
        var small = Advisor.Advise(new[] { Frame(8, focus: -1.5) }, Ctx("en", focus: -1.5)).Single(t => t.Id == "focus.tooSmall");
        Assert.Equal(false, small.Params["outwards"]);
        Assert.StartsWith("−", (string)small.Params["target"]);
        Assert.Contains("move further in (intrafocal)", small.Text);
    }

    [Fact]
    public void CalibratedOneSideGivesSingleCalTip() {
        foreach (var lang in new[] { "de", "en" }) {
            var tips = Advise(lang, "single", calibrated: true);
            var t = Assert.Single(tips, x => x.Area == "Messung");
            Assert.Equal("meas.singleCal", t.Id);
            Assert.Equal("info", t.Level);
            Assert.Empty(t.Params);
            Assert.Null(t.Action); // nothing to apply: the text points to "Neu vermessen"
            Assert.Contains(lang == "de" ? "„Neu vermessen“" : "“Measure again”", t.Text);
        }
        // not calibrated, or not a one-side measurement: no singleCal
        Assert.DoesNotContain(Advise("de", "single"), t => t.Id == "meas.singleCal");
        Assert.DoesNotContain(Advise("de", "both", calibrated: true), t => t.Id == "meas.singleCal");
    }

    [Fact]
    public void EveryTextExistsInBothLanguages() {
        var de = AdvisorTexts.All["de"]; var en = AdvisorTexts.All["en"];
        Assert.Equal(de.Keys.OrderBy(k => k), en.Keys.OrderBy(k => k));
        var p = new TipParams { ["target"] = "x", ["radius"] = "1", ["loss"] = "1", ["sys"] = "1", ["tol"] = "1", ["second"] = "x", ["frac"] = "1",
                                ["snr"] = "1", ["exp"] = "1", ["min"] = "1", ["used"] = "1", ["outwards"] = true };
        foreach (var k in de.Keys) Assert.NotEqual(de[k](p), en[k](p));
        Assert.Equal("de", AdvisorTexts.Normalize("fr")); // like the JS reference
    }

    [Fact]
    public void NumberFormattingFollowsJsToFixed() {
        Assert.Equal("0,0", AdvisorTexts.Num("de", -0.0, 1));
        Assert.Equal("-0.0", AdvisorTexts.Num("en", -0.04, 1));
        Assert.Equal("2.35", AdvisorTexts.Num("en", 2.345, 2)); // binary value slightly above 2.345
        // exact binary ties round half up like JS (the .NET "F" format would give "0.12" and "2")
        Assert.Equal("0.13", AdvisorTexts.Fixed(0.125, 2));
        Assert.Equal("3", AdvisorTexts.Fixed(2.5, 0));
        Assert.Equal("-3", AdvisorTexts.Fixed(-2.5, 0));
        Assert.Equal("1.00", AdvisorTexts.Fixed(1.005, 2));
        Assert.Equal("1234567.9", AdvisorTexts.Fixed(1234567.89, 1));
        Assert.Equal("0.000", AdvisorTexts.Fixed(1e-300, 3));
        Assert.Equal("3", AdvisorTexts.Round(2.5));
        Assert.Equal("-2", AdvisorTexts.Round(-2.5));
    }
}
