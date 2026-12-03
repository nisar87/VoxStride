using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

/// <summary>
/// QA recording of Interactive 3D on the real desktop (--interactive-demo --character orion --out dir [--fps 12]):
/// the installed app runs the real companion window and the real actor window; a script makes the character walk, talk
/// while walking, sit, talk seated, stand, dance, walk home for a conversation, gesture, sit, sleep and wake. Each frame
/// is captured from the screen (BitBlt with CAPTUREBLT: what the user sees, layered windows included) and the run writes
/// demo.json with the measurements. No provider, microphone or speaker is used: the voice is a scripted level.
/// </summary>
public partial class App
{
    private static readonly JsonSerializerOptions DemoJson = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    private async Task<int> RunInteractiveDemoAsync(string[] args)
    {
        var outDir0 = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "voxstride-interactive");
        var partial = new Dictionary<string, object?>();
        try { return await InteractiveDemoCoreAsync(args, partial); }
        catch (Exception ex)
        {
            Log.Error("interactive", "interactive demo failed", ex);
            partial["error"] = ex.ToString();
            try { Directory.CreateDirectory(outDir0); await File.WriteAllTextAsync(Path.Combine(outDir0, "demo.json"), JsonSerializer.Serialize(partial, DemoJson)); }
            catch (Exception inner) { Log.Error("interactive", "demo.json not written", inner); }
            return 5;
        }
    }

    private async Task<int> InteractiveDemoCoreAsync(string[] args, Dictionary<string, object?> report)
    {
        string? Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var outDir = Arg("--out") ?? Path.Combine(Path.GetTempPath(), "voxstride-interactive");
        var fps = double.TryParse(Arg("--fps"), System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 12;
        var id = Arg("--character") ?? "nova-celestia";
        Directory.CreateDirectory(Path.Combine(outDir, "frames"));
        DiagnosticsLog.Start(includeContent: false);
        report["character"] = id; report["fps"] = fps;
        var area = SystemParameters.WorkArea;                                 // DIP; converted with the DPI below
        Settings = new AppSettings { ActiveProvider = null, SpeakResults = false, WakeWordEnabled = false, LiveMode = true, CompanionVisible = true,
            CharacterMode = "interactive", InteractiveCharacter = id, InteractiveMovementLevel = "scripted", InteractiveSize = 300 };
        Host = new AppHost(Settings, new NoClickApprovals(), enableSpeech: false);
        var proc = Process.GetCurrentProcess();
        var window = new CompanionWindow(this) { Left = 40, Top = 40 };
        window.Show();
        await Task.Delay(500);
        var cpu0 = proc.TotalProcessorTime; proc.Refresh(); var ws0 = proc.WorkingSet64;
        window.ApplyLook();
        window.DemoBegin();
        var actor = window.Actor;
        if (actor is null) { report["error"] = window.CinematicStatus ?? "no actor"; await File.WriteAllTextAsync(Path.Combine(outDir, "demo.json"), JsonSerializer.Serialize(report, DemoJson)); return 3; }
        report["renderer"] = actor.RenderInfo;
        var dpi = VisualTreeHelperDpi(window);
        var workLeft = area.Left * dpi; var workRight = area.Right * dpi; var workBottom = area.Bottom * dpi;
        var width = workRight - workLeft;
        window.DemoTick(0, (0, 0, VoiceShape.Unknown));                       // first frame: monitors known, home chosen beside the bar
        var home = actor.Behaviour.HomeX;                                     // beside the companion bar when its place is known
        report["home"] = Math.Round(home); report["companionWindow"] = new[] { Math.Round(window.Left * dpi), Math.Round((window.Left + window.ActualWidth) * dpi) };

        // the script: (time, action)
        var talking = new List<(double From, double To)> { (21.5, 25), (26, 29.5), (32.5, 35) };
        var away = home - workLeft > width * 0.3 ? workLeft + width * 0.12 : workLeft + width * 0.88;   // away from the companion bar side
        var steps = new List<(double T, string What, Action A)>
        {
            (2, "walk across the desktop", () => actor.Behaviour.WalkTo(away, 2)),
            (4.8, "idle gesture: head tilt", () => actor.Behaviour.GestureNow(Gesture.HeadTilt, 4.8)),
            (7.6, "sit down (away from home)", () => actor.Behaviour.SitNow(7.6)),
            (10.5, "stand up", () => actor.Behaviour.StandNow(10.5)),
            (12.5, "dance", () => actor.Behaviour.DanceNow(12.5)),
            (21, "listening: walk home and face the user", () => window.DemoState(CompanionState.Listening)),
            (21.5, "speaking while walking home", () => window.DemoState(CompanionState.Speaking)),
            (26, "speaking with gestures at home", () => window.DemoState(CompanionState.Speaking)),
            (27.5, "gesture", () => window.DemoPoke()),
            (30, "conversation over", () => window.DemoState(CompanionState.Off)),
            (30.5, "typed command 'baith jao': sits down at home (local, no AI)", () => report["command:baith jao"] = window.TryCharacterCommand("baith jao")),
            (32.5, "speaking seated", () => window.DemoState(CompanionState.Speaking)),
            (35.2, "quiet", () => window.DemoState(CompanionState.Off)),
            (36, "sleep", () => actor.Behaviour.SleepNow(36)),
            (39, "wake: listening", () => window.DemoState(CompanionState.Listening)),
            (41, "mic muted: luminous face and accents red (no label)", () => actor.SetIndicator(CharacterIndicator.Muted, "demo")),
            (44, "mic unmuted: original colours", () => actor.SetIndicator(CharacterIndicator.None)),
            (45, "connection failure: amber badge", () => actor.SetIndicator(CharacterIndicator.Disconnected, "demo: provider unreachable")),
            (47, "reconnecting", () => actor.SetIndicator(CharacterIndicator.Reconnecting, "demo")),
            (48.5, "connected again", () => actor.SetIndicator(CharacterIndicator.None)),
            (49, "Stationary level: a walk request is ignored", () => { Settings.InteractiveMovementLevel = "stationary"; actor.UseSettings(Settings); actor.Behaviour.WalkTo(away, 49); }),
            (51, "back to Active", () => { Settings.InteractiveMovementLevel = "scripted"; actor.UseSettings(Settings); }),
            (51.5, "idle gesture: think", () => actor.Behaviour.GestureNow(Gesture.Think, 51.5)),
            (55, "spoken command 'naacho': dances (local, no AI)", () => report["command:naacho"] = window.TryCharacterCommand("naacho")),
            (60, "command 'idhar aao': comes home", () => report["command:idhar aao"] = window.TryCharacterCommand("idhar aao")),
        };
        var duration = 63.0;
        if (actor.Info.Persona is { } persona)
        {
            // Scarlett (persona character): her conversational reactions, Conversation Style and the muted look on a pink face.
            // Text goes through the same local reaction code as a real conversation; no provider, no AI call.
            Settings.CharacterStyles[actor.Info.Id] = persona.DefaultStyle.ToString();
            window.ApplyPersonaMotion();
            report["persona"] = new { style = persona.DefaultStyle.ToString(), oneEyeBlinks = actor.HasExpression("blinkLeft") && actor.HasExpression("blinkRight"), instructionsChars = ActiveCharacter.Personality(Settings)?.Length ?? 0 };
            steps.AddRange(new List<(double T, string What, Action A)>
            {
                (63, "listening", () => window.DemoState(CompanionState.Listening)),
                (63.5, "user: 'you look gorgeous today' -> compliment reaction", () => window.DemoUserSays("you look gorgeous today")),
                (66.5, "assistant: 'Careful, handsome. You're going to make me blush.'", () => window.DemoAssistantSays("Careful, handsome. You're going to make me blush.")),
                (69, "playful wink", () => report["gesture:wink"] = window.DemoGesture(Gesture.Wink)),
                (71, "hand to heart", () => report["gesture:handToHeart"] = window.DemoGesture(Gesture.HandToHeart)),
                (73.5, "blown kiss", () => report["gesture:blowKiss"] = window.DemoGesture(Gesture.BlowKiss)),
                (76, "Conversation Style: Professional", () => { Settings.CharacterStyles[actor.Info.Id] = "Professional"; window.ApplyPersonaMotion(); report["professionalInstructions"] = ActiveCharacter.Personality(Settings)?.Contains("PROFESSIONAL") == true; }),
                (76.5, "user compliment in Professional: friendly smile only", () => { window.DemoUserSays("you look beautiful"); report["professional:winkRefused"] = !window.DemoGesture(Gesture.Wink); }),
                (79, "mic muted: red face + crossed-mic symbol (pink glow)", () => actor.SetIndicator(CharacterIndicator.Muted, "demo")),
                (81.5, "mic unmuted: original pink restored", () => actor.SetIndicator(CharacterIndicator.None)),
                (82, "back to Bold", () => { Settings.CharacterStyles[actor.Info.Id] = "Bold"; window.ApplyPersonaMotion(); }),
                (82.5, "user joke -> laughter", () => window.DemoUserSays("haha that's so funny")),
                (85, "assistant goodbye", () => window.DemoAssistantSays("Take care, handsome. Go have a wonderful day.")),
            });
            duration = 88.0;
        }
        var capTop = (int)Math.Max(0, workBottom - 470 * dpi); var capH = (int)(SystemParameters.PrimaryScreenHeight * dpi) - capTop;
        var capW = (int)(SystemParameters.PrimaryScreenWidth * dpi);
        var timeline = new List<object>(); var frameMs = new List<double>();
        var seen = new HashSet<string>(); double minX = double.MaxValue, maxX = double.MinValue, sitLift = 0;
        var next = 0; var n = (int)(duration * fps);
        var wall = Stopwatch.StartNew();
        for (var i = 0; i < n; i++)
        {
            var t = i / fps;
            while (next < steps.Count && steps[next].T <= t) { steps[next].A(); timeline.Add(new { t = Math.Round(t, 2), step = steps[next].What }); next++; }
            var speaking = talking.Any(r => t >= r.From && t < r.To);
            var level = speaking ? 0.25 + 0.3 * Math.Abs(Math.Sin(t * 9.1) * Math.Sin(t * 3.7)) : 0;
            window.DemoTick(t, (level, speaking ? 0.4 : 0, VoiceShape.Unknown));
            Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            await Task.Delay(30);                                            // let the desktop compositor show the moved window
            var fr = actor.LastFrame; var rect = actor.WindowRect;
            frameMs.Add(actor.LastFrameMs);
            seen.Add(fr.Activity.ToString());
            minX = Math.Min(minX, fr.FeetX); maxX = Math.Max(maxX, fr.FeetX);
            if (fr.Activity == DesktopActivity.Sitting) sitLift = Math.Max(sitLift, rect.Y + rect.H - workBottom);
            if (i % (int)Math.Max(1, fps / 2) == 0) timeline.Add(new { t = Math.Round(t, 2), activity = fr.Activity.ToString(), clip = fr.Clip, feetX = Math.Round(fr.FeetX), yaw = Math.Round(fr.FacingYawDeg), rect = new[] { rect.X, rect.Y, rect.W, rect.H } });
            var png = CaptureScreen(0, capTop, capW, capH);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(png));
            await using (var fs = File.Create(Path.Combine(outDir, "frames", $"{i:D5}.png"))) enc.Save(fs);
        }
        var last = actor.LastFrame;
        // the real cost while walking, without screen capture: 10 s of live frames at the app's busy rate (25 fps)
        actor.Behaviour.WalkTo(home > workLeft + width / 2 ? workLeft + width * 0.2 : workLeft + width * 0.8, duration);
        var cpuW = proc.TotalProcessorTime; var wallW = Stopwatch.StartNew(); var liveMs = new List<double>(); var tl = duration;
        while (wallW.Elapsed.TotalSeconds < 10)
        {
            tl += 0.04; window.DemoTick(tl, (0, 0, VoiceShape.Unknown)); liveMs.Add(actor.LastFrameMs);
            Dispatcher.Invoke(() => { }, DispatcherPriority.Render); await Task.Delay(40);
        }
        proc.Refresh();
        report["liveWalking"] = new { seconds = 10, frames = liveMs.Count, cpuPercentOfOneCore = Math.Round((proc.TotalProcessorTime - cpuW).TotalSeconds / wallW.Elapsed.TotalSeconds * 100, 1),
            renderMsMean = liveMs.Count > 0 ? Math.Round(liveMs.Average(), 2) : -1, cores = Environment.ProcessorCount, renderer = actor.RenderInfo.Adapter, software = actor.RenderInfo.Software };
        proc.Refresh();
        report["captureRegion"] = new[] { 0, capTop, capW, capH };
        report["workArea"] = new[] { workLeft, workBottom, width, dpi };
        report["activitiesSeen"] = seen.OrderBy(x => x).ToArray();
        report["walkedPx"] = Math.Round(maxX - minX);
        report["seatBelowWorkAreaPx"] = sitLift;
        report["endsHome"] = Math.Abs(last.FeetX - home) < 4;
        report["endsFacingUser"] = Math.Abs(last.FacingYawDeg) < 1;
        report["renderMs"] = new { mean = Math.Round(frameMs.Average(), 2), p95 = Math.Round(frameMs.OrderBy(x => x).ElementAt((int)(frameMs.Count * 0.95)), 2), max = Math.Round(frameMs.Max(), 2) };
        report["framesDrawn"] = actor.FramesDrawn;
        report["wallSeconds"] = Math.Round(wall.Elapsed.TotalSeconds, 1);
        report["cpuSecondsDuringRun"] = Math.Round((proc.TotalProcessorTime - cpu0).TotalSeconds, 2);
        report["workingSetMb"] = new { before = ws0 >> 20, after = proc.WorkingSet64 >> 20 };
        report["timeline"] = timeline;

        // switching and disposal: drop the 3D character (Artistic 2.5D mode) and bring it back three times
        var switches = new List<object>();
        async Task<long> Settle() { for (var q = 0; q < 3; q++) { Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); await Task.Delay(150); } GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return GC.GetTotalMemory(true) >> 20; }
        for (var k = 0; k < 6; k++)
        {
            Settings.CharacterMode = "artistic"; window.ApplyLook(); var settled = await Settle(); proc.Refresh();
            var dropped = window.Actor is null; var wsArt = proc.WorkingSet64 >> 20; var managed = settled;
            Settings.CharacterMode = "interactive"; window.ApplyLook(); proc.Refresh();
            switches.Add(new { round = k + 1, actorDisposed = dropped, workingSetMbIn25D = wsArt, managedMbIn25D = managed, actorBack = window.Actor is not null, workingSetMbBack = proc.WorkingSet64 >> 20 });
        }
        report["switching"] = switches;
        await File.WriteAllTextAsync(Path.Combine(outDir, "demo.json"), JsonSerializer.Serialize(report, DemoJson));
        window.Close();
        return seen.Contains("Walking") && seen.Contains("Sitting") ? 0 : 4;
    }

    private static double VisualTreeHelperDpi(Window w) => PresentationSource.FromVisual(w)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
}
