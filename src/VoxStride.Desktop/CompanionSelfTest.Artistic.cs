using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

public partial class App
{
    /// <summary>
    /// Artistic 2.5D checks on the installed build: the package validates and loads, the real renderer draws states driven by
    /// CompanionMotion (speech, blink, gestures, sleep), the output has transparent pixels around the art, frame times are
    /// measured, and repeated create/render/dispose cycles release memory.
    /// </summary>
    private async Task ArtisticSelfTestAsync(string outDir, Action<string, bool, string> check)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var art = ArtisticCharacter.TryCreate("nova", out var error);
        if (art is not null) art.NaturalBlinks = false; // fixed states: blinks only where the test asks for them
        check("artistic-load", art is not null, art is null ? error ?? "?" : $"{art.Rig.Parts.Length} parts, {art.Rig.TriangleCount:N0} triangles, atlas {art.Rig.AtlasWidth}x{art.Rig.AtlasHeight}, fixture={art.IsFixture}; adapter={art.Info.Adapter}; software={art.Info.Software}; MSAA {art.Info.Msaa}x");
        if (art is null) return;
        const int W = 360, H = 450;
        try
        {
            var motion = new CompanionMotion(3); double t = 0; const double dt = 1 / 30.0;
            var frames = new List<BitmapSource>(); var labels = new List<string>(); var times = new List<double>();
            void Run(double seconds, string label, Func<double, double>? voice = null, float blink = 0)
            {
                var n = (int)(seconds / dt);
                for (var i = 0; i < n; i++, t += dt)
                {
                    var pose = motion.Update(t, voice?.Invoke(t) ?? 0, 0);
                    art.Apply(pose, t, blink, (float)dt, 0, 0, 1);
                    art.Render(W, H); times.Add(art.LastFrameMs);
                }
                frames.Add(art.Bitmap!.Clone()); labels.Add(label);
            }
            motion.OnState(CompanionState.Listening, t); Run(1.0, "idle (listening)");
            Run(0.2, "blink", blink: 1);
            motion.OnState(CompanionState.Hearing, t); Run(1.0, "listening");
            motion.OnState(CompanionState.Thinking, t); Run(1.0, "thinking");
            motion.OnState(CompanionState.Speaking, t); Run(0.6, "speaking (loud)", _ => 0.9); Run(0.5, "speaking (soft)", x => 0.25 + 0.2 * Math.Sin(x * 20));
            motion.OnState(CompanionState.Listening, t); motion.OnToolFinished(true, true, t); Run(0.8, "celebrate (verified)");
            motion.OnState(CompanionState.Off, t); Run(1.0, "asleep", blink: 1);
            Save(Combine(frames, [.. labels], columns: 4), Path.Combine(outDir, "artistic-states.png"));
            var sorted = times.Skip(5).OrderBy(x => x).ToArray(); double P(double q) => sorted.Length == 0 ? 0 : sorted[(int)((sorted.Length - 1) * q)];
            check("artistic-states", frames.Count == 8, $"{frames.Count} states; frame time at {W}x{H}: median {P(0.5):0.0} ms, p95 {P(0.95):0.0} ms ({(art.Info.Software ? "software WARP, no GPU" : "GPU")})");
            // transparency: corners transparent, centre opaque (premultiplied BGRA)
            var px = art.Pixels.ToArray(); byte A(int x, int y) => px[(y * W + x) * 4 + 3];
            check("artistic-alpha", A(1, 1) == 0 && A(W - 2, 1) == 0 && A(W / 2, H / 2) > 200, $"corner alpha {A(1, 1)}/{A(W - 2, 1)}, centre alpha {A(W / 2, H / 2)}");
        }
        finally { art.Dispose(); }
        async Task<long> Private() { for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(150); } return Process.GetCurrentProcess().PrivateMemorySize64 / 1048576; }
        var cycles = new List<long>();
        for (var c = 0; c < 4; c++)
        {
            var a = ArtisticCharacter.TryCreate("nova", out _); if (a is null) break;
            var m = new CompanionMotion(c); m.OnState(CompanionState.Speaking, 0);
            for (var i = 0; i < 60; i++) { a.Apply(m.Update(i / 30.0, 0.4, 0), i / 30.0, 0, 1 / 30f, 0, 0, 1); a.Render(W, H); }
            a.Dispose(); cycles.Add(await Private());
        }
        var drift = cycles.Count == 4 ? cycles[3] - cycles[1] : long.MaxValue;
        check("artistic-release", drift < 15, $"private memory after 4 create-render-dispose cycles {string.Join(" / ", cycles)} MB (drift {drift} MB)");
    }
}
