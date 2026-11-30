// Stress-test harness: the C# plugin core (CollimationSession: DonutAnalyzer, StabilityMonitor, fits, solver) on
// frames streamed from experiments/stability_stress.mjs, so JS and C# see the very same pixels.
// stdin:  repeated [int32 length][UTF-8 JSON header][float32 pixels, W*H, little endian]
//         the first header is {"scope": {...ScopeConfig...}} and has no pixels
// stdout: one JSON line per frame (shake protection verdict and the measurement)
// Build:  dotnet build -c Release experiments/stress_harness
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CollimationNewt.Core;
using CollimationNewt.Core.Optics;

var input = Console.OpenStandardInput();
var reader = new BinaryReader(input);
string ReadHeader() {
    int n;
    try { n = reader.ReadInt32(); } catch (EndOfStreamException) { return null; }
    return Encoding.UTF8.GetString(reader.ReadBytes(n));
}
var json = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
var first = JsonDocument.Parse(ReadHeader()).RootElement;
var scope = JsonSerializer.Deserialize<ScopeConfig>(first.GetProperty("scope").GetRawText());
var session = new CollimationSession(scope);
var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
byte[] bytes = null;
float[] data = null;
while (ReadHeader() is string text) {
    var h = JsonDocument.Parse(text).RootElement;
    int w = h.GetProperty("W").GetInt32(), ht = h.GetProperty("H").GetInt32(), n = w * ht * 4;
    if (bytes == null || bytes.Length != n) { bytes = new byte[n]; data = new float[w * ht]; }
    input.ReadExactly(bytes, 0, n);
    Buffer.BlockCopy(bytes, 0, data, 0, n);
    int? cal = h.TryGetProperty("cal", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : null;
    double? time = h.TryGetProperty("time", out var tm) && tm.ValueKind == JsonValueKind.Number ? tm.GetDouble() : null;
    var r = session.AddFrame(data, w, ht, h.GetProperty("focus").GetDouble(), h.GetProperty("exp").GetDouble(), cal, time);
    var s = r.Stability;
    output.WriteLine(JsonSerializer.Serialize(new {
        k = h.GetProperty("k").GetInt32(), state = s.State, accept = s.Accept, reset = s.Reset, reason = s.Reason,
        shift = s.ShiftArcsec, drift = s.DriftArcsecPerFrame, mode = r.MeasMode, win = r.WindowFrames,
        C = r.C, EC = r.EC, T = r.T, ET = r.ET, donuts = r.Donuts.Count,
    }, json));
}
