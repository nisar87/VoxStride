using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

public partial class App
{
    /// <summary>
    /// Cinematic (3D) checks on the installed build: the real model loads, the GPU (or WARP on CI) renders every state and a turnaround,
    /// the output has true premultiplied alpha, it composites over real desktop windows (screen capture), and resources are released.
    /// </summary>
    private async Task CinematicSelfTestAsync(string outDir, Action<string, bool, string> check)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var before = Process.GetCurrentProcess(); var wsBefore = before.WorkingSet64; var privBefore = before.PrivateMemorySize64;
        await CinematicChecksAsync(outDir, check);
        async Task<long> Private() { for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(150); } return Process.GetCurrentProcess().PrivateMemorySize64 / 1048576; }
        var afterFirst = await Private();
        // repeated switching: create, animate 60 frames, dispose; memory must not keep growing
        var cycles = new List<long>(); var managed = new List<long>();
        for (var c = 0; c < 4; c++)
        {
            var cc = CinematicCharacter.TryCreate("nova", out _);
            if (cc is null) break;
            var m = new CompanionMotion(c); m.OnState(CompanionState.Speaking, 0);
            for (var i = 0; i < 60; i++) cc.Render(m.Update(i / 30.0, 0.3, 0), i / 30.0, 0, 1 / 30f, 360, 450);
            cc.Dispose();
            cycles.Add(await Private());
            managed.Add(GC.GetTotalMemory(true) / 1048576);
        }
        var drift = cycles.Count == 4 ? cycles[3] - cycles[1] : long.MaxValue;
        check("cinematic-release", drift < 15, $"private memory: before {privBefore / 1048576} MB, after first use and dispose {afterFirst} MB (runtime/driver pools kept once), after 4 more create-render-dispose cycles {string.Join(" / ", cycles)} MB (drift {drift} MB); managed heap {string.Join(" / ", managed)} MB; device references left at dispose: {VoxStride.Render3D.D3DAvatarRenderer.LastDeviceRefsAtDispose}");
    }

    private async Task CinematicChecksAsync(string outDir, Action<string, bool, string> check)
    {
        var cine = CinematicCharacter.TryCreate("nova", out var error);
        check("cinematic-load", cine is not null, cine is null ? error ?? "?" : $"{cine.Model.TriangleCount:N0} tris, {cine.Model.Nodes.Length} nodes, {cine.Model.Expressions.Count} expressions, {cine.Model.Springs.Length} spring chains; adapter={cine.Info.Adapter}; software={cine.Info.Software}; {cine.Info.FeatureLevel}; MSAA {cine.Info.Msaa}x");
        if (cine is null) return;
        const int W = 360, H = 450;
        try
        {
            // 1) states and gestures, driven by the same CompanionMotion as the 2D characters
            var motion = new CompanionMotion(7); double t = 0; const double dt = 1 / 30.0;
            var frames = new List<BitmapSource>(); var labels = new List<string>(); var times = new List<double>();
            void Run(double seconds, string label, Func<double, double>? voice = null, double? snapAt = null)
            {
                var start = t; var n = (int)(seconds / dt); BitmapSource? snap = null;
                for (var i = 0; i < n; i++, t += dt)
                {
                    var p = motion.Update(t, voice?.Invoke(t - start) ?? 0, 0, 0.4);
                    cine.Render(p, t, (t % 4.1) < 0.1 ? 1 : 0, (float)dt, W, H);
                    times.Add(cine.LastFrameMs);
                    if (snap is null && t - start >= (snapAt ?? seconds * 0.6)) snap = cine.Bitmap!.Clone();
                }
                frames.Add(snap ?? cine.Bitmap!.Clone()); labels.Add(label);
            }
            double Talk(double x) => Math.Max(0, 0.15 + 0.35 * Math.Sin(x * 9.1) * Math.Sin(x * 3.7) + 0.2 * Math.Sin(x * 17));
            motion.OnState(CompanionState.Connecting, t); Run(0.5, "idle");
            motion.OnState(CompanionState.Listening, t); Run(1.2, "greeting (wave)", snapAt: 0.7);
            motion.OnState(CompanionState.Hearing, t); Run(1.0, "listening");
            motion.OnState(CompanionState.Thinking, t); Run(1.2, "thinking");
            motion.OnState(CompanionState.Working, t); motion.OnToolStarted(t); Run(1.0, "working");
            motion.OnState(CompanionState.Speaking, t); motion.OnAssistantText("So here's the plan, it's simple.", true, t); Run(1.2, "speaking", Talk);
            motion.OnState(CompanionState.Listening, t); motion.OnToolFinished(true, true, t); Run(1.4, "celebrate (verified)", snapAt: 0.6);
            motion.OnState(CompanionState.Speaking, t); motion.OnAssistantText("Haha, that's a good one!", true, t); Run(1.0, "laughing", Talk);
            motion.OnState(CompanionState.Listening, t); motion.OnUserText("thank you so much, you're the best", t); Run(1.2, "thank you", snapAt: 0.6);
            motion.OnState(CompanionState.AwaitingYes, t); Run(1.0, "asking");
            motion.SleepNow(t); Run(1.0, "asleep");
            Save(Combine(frames, [.. labels], columns: 6), Path.Combine(outDir, "cinematic-states.png"));
            var sorted = times.Skip(5).OrderBy(x => x).ToArray();
            double P(double q) => sorted[(int)Math.Min(sorted.Length - 1, q * sorted.Length)];
            check("cinematic-states", frames.Count == 11, $"{frames.Count} states; frame time at {W}x{H}: median {P(0.5):0.0} ms, p95 {P(0.95):0.0} ms ({(cine.Info.Software ? "software WARP, no GPU" : "GPU")})");

            // 2) a turnaround: real rotation of the 3D model
            var turn = new List<BitmapSource>(); var yaws = new[] { 0, 35, 90, 150, 180, -60 };
            var rest = motion.Update(t, 0, 0);
            foreach (var y in yaws) { cine.Render(rest, t, 0, 0, W, H, view: cine.ViewFor(y)); turn.Add(cine.Bitmap!.Clone()); }
            Save(Combine(turn, [.. yaws.Select(y => $"yaw {y}°")], columns: 6), Path.Combine(outDir, "cinematic-turnaround.png"));
            check("cinematic-rotation", turn.Select(Hash).Distinct().Count() == yaws.Length, "6 distinct views of the 3D model");

            // 3) real per-pixel alpha (premultiplied): clear corners, solid body, antialiased edges
            cine.Render(rest, t, 0, 0, W, H);
            var px = cine.Pixels.ToArray(); int clear = 0, solid = 0, edge = 0, bad = 0;
            for (var i = 0; i < px.Length; i += 4)
            {
                var a = px[i + 3];
                if (a == 0) clear++; else if (a == 255) solid++; else edge++;
                if (px[i] > a || px[i + 1] > a || px[i + 2] > a) bad++;
            }
            var total = px.Length / 4;
            check("cinematic-alpha", px[3] == 0 && px[^1] == 0 && solid > total / 20 && edge > 200 && clear > total / 3 && bad == 0,
                $"transparent {100.0 * clear / total:0}%, solid {100.0 * solid / total:0}%, soft edges {edge} px, premultiplied violations {bad}");

            // 4) the character over real windows on the desktop (light and dark), captured from the screen
            var shots = new List<BitmapSource>();
            foreach (var dark in new[] { false, true })
            {
                var back = BackdropWindow(dark);
                back.Show();
                var host = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, Topmost = true,
                    Left = back.Left + 120, Top = back.Top + 20, Width = W, Height = H, WindowStartupLocation = WindowStartupLocation.Manual,
                };
                host.Content = cine.View;
                host.Show();
                cine.Render(motion.Update(t, 0, 0), t, 0, 0, W, H);
                await Task.Delay(700);
                shots.Add(CaptureScreen((int)back.Left, (int)back.Top, (int)back.Width, (int)back.Height));
                host.Content = null; host.Close(); back.Close();
            }
            Save(Combine(shots, ["over a light window", "over a dark window"], columns: 2), Path.Combine(outDir, "cinematic-desktop.png"));
            var differs = Hash(shots[0]) != Hash(shots[1]);
            check("cinematic-desktop", shots.All(s => s.PixelWidth > 100) && differs, "the 3D character composited over real windows (screen capture, light and dark)");
        }
        finally { cine.Dispose(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);

    private static int Hash(BitmapSource b)
    {
        var stride = b.PixelWidth * 4; var data = new byte[stride * b.PixelHeight];
        new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0).CopyPixels(data, stride, 0);
        var h = new HashCode(); for (var i = 0; i < data.Length; i += 97) h.Add(data[i]); return h.ToHashCode();
    }

    private static Window BackdropWindow(bool dark)
    {
        var canvas = new Canvas { Width = 600, Height = 500 };
        var bg = dark ? new LinearGradientBrush(Color.FromRgb(0x15, 0x14, 0x22), Color.FromRgb(0x2A, 0x24, 0x48), 45) : new LinearGradientBrush(Color.FromRgb(0xF4, 0xF2, 0xFA), Color.FromRgb(0xC9, 0xD8, 0xF0), 45);
        canvas.Background = bg;
        for (var i = 0; i < 12; i++)
            canvas.Children.Add(new TextBlock { Text = "Quarterly report draft — paragraph " + (i + 1) + ": the quick brown fox jumps over the lazy dog.", Foreground = dark ? Brushes.Gainsboro : Brushes.DimGray, FontSize = 14, Margin = new Thickness(16, 16 + i * 36, 0, 0) });
        canvas.Children.Add(new System.Windows.Shapes.Rectangle { Width = 140, Height = 90, Fill = Brushes.OrangeRed, Margin = new Thickness(430, 360, 0, 0), RadiusX = 12, RadiusY = 12 });
        return new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Left = 60, Top = 60, Width = 600, Height = 500, Content = canvas, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    internal static BitmapSource CaptureScreen(int x, int y, int w, int h)
    {
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            // BitBlt with CAPTUREBLT includes layered (per-pixel transparent) windows, as the user sees them
            var dst = g.GetHdc(); var screen = GetDC(IntPtr.Zero);
            try { BitBlt(dst, 0, 0, w, h, screen, x, y, 0x00CC0020 | 0x40000000); }
            finally { ReleaseDC(IntPtr.Zero, screen); g.ReleaseHdc(dst); }
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return dec.Frames[0];
    }
}
