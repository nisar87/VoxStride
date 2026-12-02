using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

public partial class App
{
    /// <summary>
    /// QA recording of the real companion window (--companion-demo --script s.json --out dir [--mode artistic] [--fps 25]).
    /// Plays a scripted conversation (the format of tools/ArtisticQa: states, captions, tool results, pokes, interruptions,
    /// speech clips as 16-bit mono WAVs) through the live window on a fixed clock and writes every frame as a PNG plus
    /// demo.json. Speech is analysed exactly like WaveOutStream does at queue time (SpeechShapes, 40 ms lead). No provider,
    /// microphone or speaker is used, and no setting is saved.
    /// </summary>
    private async Task<int> RunCompanionDemoAsync(string[] args)
    {
        string? Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var scriptPath = Arg("--script"); var outDir = Arg("--out") ?? Path.Combine(Path.GetTempPath(), "voxstride-demo");
        var fps = double.TryParse(Arg("--fps"), System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 25;
        if (scriptPath is null || !File.Exists(scriptPath)) { Log.Warn("demo", "no --script"); return 2; }
        Directory.CreateDirectory(Path.Combine(outDir, "frames"));
        DiagnosticsLog.Start(includeContent: false);
        Settings = new AppSettings { ActiveProvider = null, SpeakResults = false, WakeWordEnabled = false, LiveMode = true, CompanionVisible = true, CharacterMode = Arg("--mode") ?? "artistic", CompanionCharacter = "nova" };
        Host = new AppHost(Settings, new NoClickApprovals(), enableSpeech: false);
        var window = new CompanionWindow(this);
        window.Show();
        await Task.Delay(500);
        window.ApplyLook();
        window.DemoBegin();

        var script = JsonNode.Parse(await File.ReadAllTextAsync(scriptPath))!.AsObject();
        var baseDir = Path.GetDirectoryName(Path.GetFullPath(scriptPath))!;
        var duration = script["duration"]!.GetValue<double>();
        var clips = new List<(double Start, double End, double[] L, double[] B, VoiceShape[] S)>();
        var speech = script["speech"] switch { JsonArray a => a.Select(x => x!.AsObject()).ToList(), JsonObject o => [o], _ => [] };
        foreach (var sp in speech)
        {
            var (pcm, rate) = ReadWav(Path.Combine(baseDir, sp["wav"]!.GetValue<string>()));
            var (l, b, s) = SpeechShapes.Analyse(pcm, rate);
            var st = sp["start"]!.GetValue<double>();
            clips.Add((st, st + pcm.Length / 2.0 / rate, l, b, s));
        }
        var events = (script["events"] as JsonArray ?? []).Select(e => e!.AsObject()).OrderBy(e => e["t"]!.GetValue<double>()).ToList();
        var cut = new Dictionary<int, double>();
        (double, double, VoiceShape) Voice(double t)
        {
            for (var i = 0; i < clips.Count; i++)
            {
                var c = clips[i]; var end = Math.Min(c.End, cut.GetValueOrDefault(i, double.MaxValue));
                if (t < c.Start || t >= end) continue;
                var k = Math.Min(c.L.Length - 1, (int)((t - c.Start) / SpeechShapes.WindowSeconds));
                var j = Math.Min(c.L.Length - 1, (int)((t + 0.04 - c.Start) / SpeechShapes.WindowSeconds));
                return (c.L[k], c.B[k], t + 0.04 < end ? c.S[j] : VoiceShape.Silence);
            }
            return (0, 0, VoiceShape.Unknown);
        }

        var voiceTrace = new List<double>(); var mouthTrace = new List<double>();   // lip-sync delay measurement
        var ei = 0; var n = (int)Math.Round(duration * fps); var state = CompanionState.Off; string? lastReply = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var fi = 0; fi < n; fi++)
        {
            var t = fi / fps;
            while (ei < events.Count && events[ei]["t"]!.GetValue<double>() <= t + 1e-9)
            {
                var e = events[ei++];
                if (e["state"] is { } s)
                {
                    var next = Enum.Parse<CompanionState>(s.GetValue<string>());
                    if (state == CompanionState.Speaking && next != CompanionState.Speaking && lastReply is not null) { window.DemoCaption(CaptionSpeaker.Assistant, lastReply, true); lastReply = null; } // the reply's turn ended, as LiveCompanion reports it
                    if (state == CompanionState.AwaitingYes && next != CompanionState.AwaitingYes) window.ClearQuestion();
                    state = next; window.DemoState(state);
                    if (state == CompanionState.AwaitingYes) window.ShowQuestion(e["ask"]?.GetValue<string>() ?? "Move 12 files into new folders? Say yes or no.");
                }
                if (e["userText"] is { } ut) window.DemoCaption(CaptionSpeaker.User, ut.GetValue<string>(), true);
                if (e["assistantText"] is { } at) { lastReply = at.GetValue<string>(); window.DemoCaption(CaptionSpeaker.Assistant, lastReply, false); }
                if (e["toolStarted"] is not null) window.DemoToolStarted("Sorting your files");
                if (e["toolFinished"] is JsonObject tf) window.DemoToolFinished(tf["ok"]!.GetValue<bool>(), tf["changed"]?.GetValue<bool>() ?? true);
                if (e["poke"] is not null) window.DemoPoke();
                if (e["interrupt"] is not null) for (var i = 0; i < clips.Count; i++) if (t >= clips[i].Start && t < clips[i].End) cut[i] = t;   // barge-in clears the speaker queue
            }
            var v = Voice(t);
            var frame = window.DemoFrame(t, v);
            voiceTrace.Add(v.Item1); mouthTrace.Add(window.DemoArtisticChannel("mouthOpen") ?? double.NaN);
            using var fs = File.Create(Path.Combine(outDir, "frames", $"{fi:D5}.png"));
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(frame)); enc.Save(fs);
        }
        var stats = window.DemoArtisticFrames;
        var info = new JsonObject
        {
            ["fps"] = fps, ["frames"] = n, ["mode"] = Settings.CharacterMode, ["renderer"] = window.ArtisticInfo?.Adapter ?? window.CinematicInfo?.Adapter,
            ["artisticDrawn"] = stats?.Drawn, ["artisticSkipped"] = stats?.Skipped, ["recordSeconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1),
            ["cuts"] = new JsonArray(cut.Values.Select(v => (JsonNode)v).ToArray()),
            ["lipSync"] = VoxStride.Core.Artistic.LipSyncTiming.Measure(voiceTrace, mouthTrace, fps) is { } ls
                ? new JsonObject { ["lagMs"] = ls.LagMs, ["correlation"] = Math.Round(ls.Correlation, 3), ["withinLimit"] = ls.LagMs <= VoxStride.Core.Artistic.LipSyncTiming.MaxLagMs, ["limitMs"] = VoxStride.Core.Artistic.LipSyncTiming.MaxLagMs }
                : null,
        };
        await File.WriteAllTextAsync(Path.Combine(outDir, "demo.json"), info.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Log.Info("demo", $"recorded {n} frames in {sw.Elapsed.TotalSeconds:F0} s");
        window.Close();
        return 0;
    }

    private static (byte[] Pcm, int Rate) ReadWav(string path)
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
