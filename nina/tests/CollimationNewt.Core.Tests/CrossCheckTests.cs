// Cross-check of the C# port against the JavaScript reference implementation.
// Fixtures are produced by experiments/09_export_fixtures.mjs (node) into tests/fixtures/.
using System.Text.Json;
using CollimationNewt.Core;
using CollimationNewt.Core.Fit;
using CollimationNewt.Core.Optics;
using CollimationNewt.Core.Solver;
using CollimationNewt.Core.Stability;
using Xunit;
using Xunit.Abstractions;

namespace CollimationNewt.Core.Tests;

public class CrossCheckTests {
    readonly ITestOutputHelper _out;
    public CrossCheckTests(ITestOutputHelper o) { _out = o; }

    static string FixtureDir() {
        var d = AppContext.BaseDirectory;
        while (d != null && !Directory.Exists(Path.Combine(d, "tests", "fixtures"))) d = Path.GetDirectoryName(d);
        return d == null ? null : Path.Combine(d, "tests", "fixtures");
    }
    static JsonElement Load() => JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir(), "fixtures.json"))).RootElement;
    static double[] Arr(JsonElement e) => e.EnumerateArray().Select(x => x.GetDouble()).ToArray();
    static ScopeConfig Scope(JsonElement s) => JsonSerializer.Deserialize<ScopeConfig>(s.GetRawText());
    static MisalignState State(JsonElement s) {
        var st = MisalignState.Zero;
        foreach (var p in s.EnumerateObject()) st = st.With(p.Name, p.Value.GetDouble());
        return st;
    }
    static void Near(double[] exp, double[] act, double tol, string what) {
        for (int i = 0; i < exp.Length; i++) Assert.True(Math.Abs(exp[i] - act[i]) <= tol, $"{what}[{i}]: expected {exp[i]:G6}, got {act[i]:G6} (tol {tol})");
    }

    [SkippableFact]
    public void OpticalModelMatchesJs() {
        Skip.If(FixtureDir() == null, "fixtures missing: run node experiments/09_export_fixtures.mjs");
        var f = Load();
        foreach (var (key, sc) in new[] { ("default", ScopeConfig.Default), ("fast", Scope(f.GetProperty("scope"))) }) {
            foreach (var item in f.GetProperty("optics").GetProperty(key).EnumerateArray()) {
                var t = new Newtonian(sc, State(item.GetProperty("state"))).ComputeTruth();
                var js = item.GetProperty("truth");
                Near(Arr(js.GetProperty("C")), t.C.ToArray(), 1e-6, $"{key} C");
                Near(Arr(js.GetProperty("H")), t.H.ToArray(), 1e-6, $"{key} H");
                Near(Arr(js.GetProperty("T")), t.T.ToArray(), 1e-8, $"{key} T");
            }
        }
        var scf = Scope(f.GetProperty("scope"));
        Near(Arr(f.GetProperty("optics").GetProperty("theoryG")), FieldFit.TheoryG(scf).ToArray(), 1e-9, "theoryG");
        Near(Arr(f.GetProperty("optics").GetProperty("kC")), CollimationSolver.DonutComaK(scf).ToArray(), 1e-12, "kC");
        var j = CollimationSolver.Jacobian(scf);
        foreach (var col in f.GetProperty("optics").GetProperty("jacobianFast").EnumerateObject()) {
            Near(Arr(col.Value.GetProperty("C")), j.Cols[col.Name].C.ToArray(), 1e-3, "J C " + col.Name);
            Near(Arr(col.Value.GetProperty("T")), j.Cols[col.Name].T.ToArray(), 1e-5, "J T " + col.Name);
        }
    }

    [SkippableTheory]
    [InlineData("both")]
    [InlineData("single")]
    [InlineData("two")]
    public void PipelineMatchesJsAndTruth(string scenario) {
        Skip.If(FixtureDir() == null, "fixtures missing: run node experiments/09_export_fixtures.mjs");
        var f = Load();
        var sc = Scope(f.GetProperty("scope"));
        var session = new CollimationSession(sc) { SeeingFwhmArcsec = 2 };
        var sce = f.GetProperty("scenarios").GetProperty(scenario);
        SessionResult r = null;
        foreach (var fr in sce.GetProperty("frames").EnumerateArray()) {
            int w = fr.GetProperty("W").GetInt32(), h = fr.GetProperty("H").GetInt32();
            var raw = File.ReadAllBytes(Path.Combine(FixtureDir(), fr.GetProperty("file").GetString()));
            var data = new float[w * h];
            for (int i = 0; i < w * h; i++) data[i] = BitConverter.ToUInt16(raw, 2 * i);
            r = session.AddFrame(data, w, h, fr.GetProperty("focus").GetDouble(), fr.GetProperty("exp").GetDouble());
            var jsN = fr.GetProperty("jsDonuts").GetInt32();
            _out.WriteLine($"frame focus {fr.GetProperty("focus").GetDouble()}: donuts C# {r.Stats.Used} / JS {jsN}");
            Assert.InRange(r.Stats.Used, jsN - 2, jsN + 2);
        }
        var js = sce.GetProperty("js");
        _out.WriteLine($"mode {r.MeasMode}; C {r.C[0]:F4},{r.C[1]:F4} (JS {string.Join(",", Arr(js.GetProperty("C")).Select(v => v.ToString("F4")))}); T {r.T[0] * 1e3:F3},{r.T[1] * 1e3:F3} mrad; ccComa {r.CcComa:F3}");
        Assert.Equal(js.GetProperty("mode").GetString(), r.MeasMode);
        Near(Arr(js.GetProperty("C")), r.C, 0.01, "C vs JS");
        if (js.TryGetProperty("eC", out var jsEC)) {
            // error bars incl. the floors of the JS meas object; one side: full control covariance in both ports
            var e = Arr(jsEC);
            _out.WriteLine($"eC {r.EC[0]:F4},{r.EC[1]:F4} (JS {e[0]:F4},{e[1]:F4})");
            Near(e, r.EC, 0.05 * e.Max(), "eC vs JS"); // the old diagonal approximation was 7-15 % off
        }
        Near(Arr(js.GetProperty("T")), r.T, 3e-5, "T vs JS");
        if (js.TryGetProperty("eT", out var jsET)) {
            // one side: includes the systematic floor ONE_SIDE_T_SYS in both ports
            var e = Arr(jsET);
            _out.WriteLine($"eT {r.ET[0] * 1e3:F4},{r.ET[1] * 1e3:F4} mrad (JS {e[0] * 1e3:F4},{e[1] * 1e3:F4})");
            Near(e, r.ET, 0.05 * e.Max(), "eT vs JS");
        }
        Assert.Equal(StabilityState.Stable, r.Stability.State); // steady simulated frames are all used
        Assert.Equal(sce.GetProperty("frames").GetArrayLength(), r.WindowFrames);
        Assert.True(Math.Abs(js.GetProperty("ccComa").GetDouble() - r.CcComa.Value) < 0.01, "ccComa vs JS");
        var jsP = js.GetProperty("advice").GetProperty("primary").EnumerateArray().Select(a => a.GetProperty("deg").GetDouble()).ToArray();
        Near(jsP, r.Advice.Primary.Select(a => a.Deg).ToArray(), 1.0, "primary screw deg");
        // and the physics: coma-free point within the imaging tolerance of the truth
        var truthC = Arr(f.GetProperty("truth").GetProperty("C"));
        Near(truthC, r.C, r.TolC, "C vs truth");
        Assert.NotEmpty(r.Tips);
    }
}
