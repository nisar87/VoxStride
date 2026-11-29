using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;

// VoxStride animation QA recorder.
//   dotnet run --project tools/ArtisticQa -- <script.json> <out-dir> [--package nova.vxart]
// Plays a scripted conversation (states, captions, tool results, pokes, and speech audio from a 16-bit mono WAV)
// through the same code the app uses: SpeechShapes (lip-sync analysis at queue time, 40 ms lead), CompanionMotion
// (gestures, GesturePolicy), NaturalMotion and ArtisticFaceDriver. Writes frames.jsonl (every rig channel per frame,
// for rendering with tools/AvatarArt/kit_qa.py) and metrics.json (speech sync, blinks, gestures, smoothness) with
// pass/fail checks. Deterministic. Local only: reads files, writes files, nothing else.

var args_ = Environment.GetCommandLineArgs().Skip(1).ToArray();
if (args_.Length < 2) { Console.Error.WriteLine("usage: ArtisticQa <script.json> <out-dir> [--package file.vxart]"); return 2; }
var scriptPath = Path.GetFullPath(args_[0]); var outDir = Path.GetFullPath(args_[1]);
var package = args_.SkipWhile(a => a != "--package").Skip(1).FirstOrDefault();
Directory.CreateDirectory(outDir);
var script = JsonNode.Parse(File.ReadAllText(scriptPath))!.AsObject();
var fps = script["fps"]?.GetValue<double>() ?? 30;
var duration = script["duration"]!.GetValue<double>();
var baseDir = Path.GetDirectoryName(scriptPath)!;

// ---- speech audio, analysed exactly like WaveOutStream does when it queues audio (one or more clips) ----
var clips = new List<Clip>();
var speechNodes = script["speech"] switch { JsonArray arr => arr.Select(x => x!.AsObject()).ToList(), JsonObject one => [one], _ => new List<JsonObject>() };
var labels = new List<(double From, double To, VoiceShape Shape)>();
foreach (var sp in speechNodes)
{
    var start = sp["start"]!.GetValue<double>();
    var (pcm, rate) = Wav.Read(Path.Combine(baseDir, sp["wav"]!.GetValue<string>()));
    var (lv, br, sh) = SpeechShapes.Analyse(pcm, rate);
    clips.Add(new Clip(start, start + pcm.Length / 2.0 / rate, lv, br, sh));
    if (sp["labels"] is JsonArray la)
        foreach (var l in la) labels.Add((start + l!["from"]!.GetValue<double>(), start + l["to"]!.GetValue<double>(), Enum.Parse<VoiceShape>(l["shape"]!.GetValue<string>())));
}
var speechStart = clips.Count == 0 ? 0 : clips.Min(c => c.Start);
var speechEnd = clips.Count == 0 ? 0 : clips.Max(c => c.End);
const double Lead = 0.04; // WaveOutStream.LeadSeconds
(double L, double B, VoiceShape S) Audio(double t)
{
    foreach (var c in clips)
    {
        if (t < c.Start || t >= Math.Min(c.End, c.CutAt)) continue;
        var i = Math.Min(c.Level.Length - 1, (int)((t - c.Start) / SpeechShapes.WindowSeconds));
        var j = Math.Min(c.Level.Length - 1, (int)((t + Lead - c.Start) / SpeechShapes.WindowSeconds));
        return (c.Level[i], c.Bright[i], t + Lead < Math.Min(c.End, c.CutAt) ? c.Shape[j] : VoiceShape.Silence);
    }
    return (0, 0, VoiceShape.Unknown);
}

var events = (script["events"] as JsonArray ?? []).Select(e => e!.AsObject()).OrderBy(e => e["t"]!.GetValue<double>()).ToList();
var interrupts = new List<double>();
var motion = new CompanionMotion(7); var face = new ArtisticFaceDriver(7);
ArtisticPose? pose = null; ArtisticRig? rig = null;
if (package is not null) { rig = ArtisticRig.LoadPackage(File.ReadAllBytes(package)); pose = new ArtisticPose(rig); face.Arms = rig.Arms; }
var gate = new ArtisticFrameGate();

var frames = new StreamWriter(Path.Combine(outDir, "frames.jsonl"));
frames.WriteLine(JsonSerializer.Serialize(new { channels = ArtisticFaceDriver.Channels, fps, duration, speechStart, speechEnd }));
double mouth = 0; var state = CompanionState.Off; var ei = 0;
var dt = 1 / fps; var n = (int)Math.Round(duration * fps);
var openTrace = new double[n]; var levelTrace = new double[n]; var blinkTrace = new double[n];
var gestureLog = new List<(double T, string G, string State)>(); var lastGesture = Gesture.None;
var visemeTrace = new string[n]; var shownTrace = new int[n]; var shapeTrace = new VoiceShape[n]; var stateTrace = new CompanionState[n];
var headTrace = new double[n, 3];
for (var f = 0; f < n; f++)
{
    var t = f * dt;
    while (ei < events.Count && events[ei]["t"]!.GetValue<double>() <= t + 1e-9)
    {
        var e = events[ei++];
        if (e["state"] is { } s) { state = Enum.Parse<CompanionState>(s.GetValue<string>()); motion.OnState(state, t); }
        if (e["assistantText"] is { } at) motion.OnAssistantText(at.GetValue<string>(), e["turnStart"]?.GetValue<bool>() ?? true, t);
        if (e["userText"] is { } ut) motion.OnUserText(ut.GetValue<string>(), t);
        if (e["toolFinished"] is JsonObject tf) motion.OnToolFinished(tf["ok"]!.GetValue<bool>(), tf["changed"]?.GetValue<bool>() ?? true, t);
        if (e["toolStarted"] is not null) motion.OnToolStarted(t);
        if (e["poke"] is not null) motion.OnPoke(t);
        if (e["interrupt"] is not null) { foreach (var c in clips) if (t >= c.Start && t < c.End) c.CutAt = t; interrupts.Add(t); } // barge-in: the speaker queue is cleared
    }
    var (lv, br, sh) = Audio(t);
    // the window's mouth smoothing (CompanionWindow.Animate)
    mouth = lv > mouth ? mouth + (lv - mouth) * 0.6 : mouth + (lv - mouth) * 0.3; if (Math.Abs(mouth - lv) < 0.02) mouth = lv;
    var p = motion.Update(t, mouth, 0, br, sh);
    face.Update(p, t, (float)dt, (float)Math.Clamp((1 - p.Lid) / 0.88, 0, 1), 0, 0, 1);
    var drawn = true;
    if (pose is not null) { face.ApplyTo(pose); pose.Evaluate(); drawn = gate.ShouldRender(pose, 240, 360, 360f / rig!.Height, t); }
    var vals = face.Values.ToArray();
    frames.WriteLine(JsonSerializer.Serialize(new { t = Math.Round(t, 4), state = state.ToString(), gesture = p.Gesture.ToString(), viseme = p.Mouth.ToString(), shape = sh.ToString(), level = Math.Round(lv, 3), drawn, v = vals.Select(x => MathF.Round(x, 4)) }));
    { var bi = -1; float bw = 0.3f; for (var k = 0; k < 6; k++) if (face.ShapeWeight(k) > bw) { bw = face.ShapeWeight(k); bi = k; } shownTrace[f] = bi; }
    openTrace[f] = face["mouthOpen"]; levelTrace[f] = lv; blinkTrace[f] = face["blink"]; visemeTrace[f] = p.Mouth.ToString(); shapeTrace[f] = sh; stateTrace[f] = state;
    headTrace[f, 0] = face["headYaw"]; headTrace[f, 1] = face["headPitch"]; headTrace[f, 2] = face["headRoll"];
    if (p.Gesture != lastGesture) { gestureLog.Add((t, p.Gesture.ToString(), state.ToString())); lastGesture = p.Gesture; }
}
frames.Close();

// ---- metrics ----
var m = new JsonObject();
var checks = new JsonArray();
void Check(string name, bool ok, string detail) => checks.Add(new JsonObject { ["check"] = name, ["pass"] = ok, ["detail"] = detail });
// speech: onset latency (audio crosses the gate -> mouth visibly open), closure in silence, flicker
var onsets = new List<double>();
for (var f = 1; f < n; f++)
    if (levelTrace[f] >= 0.08 && levelTrace[f - 1] < SpeechShapes.SilenceLevel)
    {
        var g = f; while (g < n && openTrace[g] < 0.15) g++;
        if (g < n) onsets.Add((g - f) * dt);
    }
int silentFrames = 0, silentOpen = 0;
for (var f = 0; f < n; f++)
{
    var t = f * dt;
    if (!clips.Any(c => t >= c.Start && t <= Math.Min(c.End, c.CutAt) + 0.5)) continue; // pauses in and right after speech (laughs/yawns elsewhere are intended)
    var clipStart = clips.Where(c => t >= c.Start).Select(c => c.Start).DefaultIfEmpty(0).Max();
    var quietFor = 0.0; var k = f;
    while (k >= 0 && k * dt >= clipStart && levelTrace[k] < SpeechShapes.SilenceLevel) { quietFor += dt; k--; }   // a pause in this reply
    var resumes = false; for (var a = f + 1; a < n && (a - f) * dt <= Lead + dt; a++) if (levelTrace[a] >= SpeechShapes.SilenceLevel) resumes = true;
    if (resumes) continue;                                            // the mouth anticipating the next sound (40 ms lead) is intended
    if (quietFor >= 0.25) { silentFrames++; if (openTrace[f] > 0.05) silentOpen++; }   // closed within 250 ms of silence
}
// flicker: a painted mouth shape that takes over from a different shape and is replaced by another different shape
// within 70 ms (moments with no dominant shape, e.g. a quick closure between syllables, are motion, not flicker)
var runs = new List<(int Shape, int Frames)>();
for (var f = 0; f < n; f++)
{
    if (shownTrace[f] < 0) continue;
    if (runs.Count > 0 && runs[^1].Shape == shownTrace[f]) runs[^1] = (runs[^1].Shape, runs[^1].Frames + 1);
    else runs.Add((shownTrace[f], 1));
}
int flicker = 0;
for (var r = 1; r + 1 < runs.Count; r++) if (runs[r].Frames * dt < 0.07 && runs[r - 1].Shape != runs[r].Shape && runs[r + 1].Shape != runs[r].Shape) flicker++;
var talkSeconds = Math.Max(0.001, levelTrace.Count(l => l >= SpeechShapes.SilenceLevel) * dt);
m["speech"] = new JsonObject
{
    ["onsets"] = onsets.Count, ["onsetLatencyMedianMs"] = onsets.Count == 0 ? null : Math.Round(Median(onsets) * 1000, 1), ["onsetLatencyMaxMs"] = onsets.Count == 0 ? null : Math.Round(onsets.Max() * 1000, 1),
    ["silentFramesOpenPct"] = Math.Round(100.0 * silentOpen / Math.Max(1, silentFrames), 2),
    ["shortVisemeRunsPerSecond"] = Math.Round(flicker / talkSeconds, 2),
    ["shapeDistribution"] = new JsonObject(shapeTrace.Where(s => s != VoiceShape.Unknown).GroupBy(s => s).Select(g => KeyValuePair.Create(g.Key.ToString(), (JsonNode?)g.Count()))),
};
if (onsets.Count > 0) Check("speech-onset", Median(onsets) <= 0.07, $"median {Median(onsets) * 1000:F0} ms from sound to open mouth (≤ 70 ms)");
Check("silence-closed", silentOpen <= silentFrames * 0.01, $"{silentOpen}/{silentFrames} frames more than 250 ms into a pause with the mouth open (≤ 1 %)");
Check("no-viseme-flicker", flicker / talkSeconds <= 1.0, $"{flicker / talkSeconds:F2} shape runs shorter than 70 ms per second of speech (≤ 1)");
if (labels.Count > 0)
{
    int total = 0, right = 0;
    var confusion = new Dictionary<string, int>();
    for (var f = 0; f < n; f++)
    {
        var t = f * dt + Lead; var lab = labels.FirstOrDefault(l => t >= l.From + 0.03 && t < l.To - 0.03);
        if (lab == default) continue;
        total++; if (Compatible(lab.Shape, shapeTrace[f])) right++;
        var key = $"{lab.Shape}->{shapeTrace[f]}"; confusion[key] = confusion.GetValueOrDefault(key) + 1;
    }
    m["speech"]!["labelledFrames"] = total; m["speech"]!["shapeAccuracyPct"] = Math.Round(100.0 * right / Math.Max(1, total), 1);
    m["speech"]!["confusion"] = new JsonObject(confusion.OrderByDescending(c => c.Value).Select(c => KeyValuePair.Create(c.Key, (JsonNode?)c.Value)));
    Check("shape-accuracy", right >= total * 0.8, $"{100.0 * right / Math.Max(1, total):F1} % of labelled frames in the right mouth class (≥ 80 %, synthetic labels)");
}
// interruptions: after the speaker is cleared the mouth must be closed within 250 ms
var interruptJson = new JsonArray();
foreach (var it in interrupts)
{
    var f0 = (int)Math.Ceiling(it / dt); var g = f0; while (g < n && openTrace[g] > 0.05) g++;
    var ms = (g - f0) * dt * 1000; interruptJson.Add(Math.Round(ms));
    Check("interruption", ms <= 250, $"mouth closed {ms:F0} ms after the speech was cut at {it:F2}s (≤ 250 ms)");
}
m["interruptions"] = interruptJson;
// blinks
var blinkStarts = new List<double>();
for (var f = 1; f < n; f++) if (blinkTrace[f] > 0.5 && blinkTrace[f - 1] <= 0.5) blinkStarts.Add(f * dt);
var perMin = blinkStarts.Count / (duration / 60);
m["blinks"] = new JsonObject { ["count"] = blinkStarts.Count, ["perMinute"] = Math.Round(perMin, 1) };
if (duration >= 20) Check("blink-rate", perMin is >= 6 and <= 30, $"{perMin:F1} blinks a minute (6–30)");
// gestures and state rules
var bad = gestureLog.Where(g => (g.State is "Error" && g.G is "Celebrate" or "ThumbsUp" or "Hop" or "Giggle") || (g.State is "AwaitingYes" && g.G is not ("None" or "Nod"))).ToList();
m["gestures"] = new JsonArray(gestureLog.Select(g => (JsonNode)new JsonObject { ["t"] = Math.Round(g.T, 2), ["gesture"] = g.G, ["state"] = g.State }).ToArray());
Check("gestures-fit-state", bad.Count == 0, bad.Count == 0 ? $"{gestureLog.Count(g => g.G != "None")} gestures, none against the state rules" : string.Join(", ", bad.Select(b => $"{b.G} in {b.State} at {b.T:F1}s")));
// smoothness: what looks robotic is a sudden change of speed (a jerk), not a quick but smooth movement
double maxJump = 0, maxJerk = 0;
for (var f = 2; f < n; f++) for (var c = 0; c < 3; c++)
{
    maxJump = Math.Max(maxJump, Math.Abs(headTrace[f, c] - headTrace[f - 1, c]));
    maxJerk = Math.Max(maxJerk, Math.Abs(headTrace[f, c] - 2 * headTrace[f - 1, c] + headTrace[f - 2, c]));
}
m["smoothness"] = new JsonObject { ["maxHeadStepPerFrame"] = Math.Round(maxJump, 4), ["maxHeadSpeedChangePerFrame"] = Math.Round(maxJerk, 4) };
Check("smooth-head", maxJerk <= 0.02, $"largest change of head speed in one frame {maxJerk:F3} (≤ 0.02); fastest movement {maxJump * 30:F2} units/s");
if (pose is not null) m["frames"] = new JsonObject { ["drawn"] = gate.Drawn, ["skipped"] = gate.Skipped };
m["checks"] = checks;
m["passed"] = checks.All(c => c!["pass"]!.GetValue<bool>());
File.WriteAllText(Path.Combine(outDir, "metrics.json"), m.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
foreach (var c in checks) Console.WriteLine($"{(c!["pass"]!.GetValue<bool>() ? "PASS" : "FAIL")}  {c["check"]}: {c["detail"]}");
return m["passed"]!.GetValue<bool>() ? 0 : 1;

static double Median(List<double> v) { var s = v.OrderBy(x => x).ToList(); return s[s.Count / 2]; }
static bool Compatible(VoiceShape want, VoiceShape got) => want == got
    || (want, got) is (VoiceShape.Open, VoiceShape.Mid) or (VoiceShape.Mid, VoiceShape.Open) or (VoiceShape.Mid, VoiceShape.Spread) or (VoiceShape.Teeth, VoiceShape.Spread) or (VoiceShape.Soft, VoiceShape.Silence) or (VoiceShape.Closed, VoiceShape.Silence);

static class Wav
{
    public static (byte[] Pcm, int Rate) Read(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length < 44 || b[0] != 'R' || b[8] != 'W') throw new InvalidDataException("not a WAV file");
        int pos = 12, rate = 0, channels = 0, bits = 0;
        while (pos + 8 <= b.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, pos, 4); var size = BitConverter.ToInt32(b, pos + 4);
            if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); bits = BitConverter.ToInt16(b, pos + 22); }
            if (id == "data")
            {
                if (channels != 1 || bits != 16) throw new InvalidDataException("need 16-bit mono PCM");
                return (b.AsSpan(pos + 8, Math.Min(size, b.Length - pos - 8)).ToArray(), rate);
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException("no audio data");
    }
}

record Clip(double Start, double End, double[] Level, double[] Bright, VoiceShape[] Shape) { public double CutAt { get; set; } = double.MaxValue; }
