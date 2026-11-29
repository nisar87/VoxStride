using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Application = System.Windows.Application;
using VoxStride.Core.Live;
using VoxStride.Render3D;

namespace RendererProbe;

public static class Program
{
    static readonly Dictionary<string, object> Results = [];
    static string Out = ".";
    static string ModelPath = "";

    [STAThread]
    public static int Main(string[] args)
    {
        Out = args.Length > 0 ? args[0] : "probe-out"; ModelPath = args.Length > 1 ? args[1] : "nova.vrm";
        Directory.CreateDirectory(Out);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try { await ProbeB(); } catch (Exception ex) { Results["B"] = new { ok = false, error = ex.ToString() }; }
            try { await ProbeC(); } catch (Exception ex) { Results["C"] = new { ok = false, error = ex.ToString() }; }
            File.WriteAllText(Path.Combine(Out, "probe.json"), JsonSerializer.Serialize(Results, new JsonSerializerOptions { WriteIndented = true }));
            app.Shutdown();
        };
        app.Run();
        Console.WriteLine(File.ReadAllText(Path.Combine(Out, "probe.json")));
        return 0;
    }

    // ---------------- B: DirectComposition ----------------
    const int W = 360, H = 450;

    static async Task ProbeB()
    {
        var model = AvatarModel.Load(File.ReadAllBytes(ModelPath));
        using var r = new D3DAvatarRenderer();
        r.Load(model, Decode);
        var poser = new AvatarPoser(model); var anim = new AvatarAnimator(model); var motion = new CompanionMotion(3);
        poser.Update(new AvatarRigPose(), 0);
        var head = poser.World[model.Bone("head")].Translation; var target = head + new Vector3(0, -0.24f, 0);
        var view = new AvatarView(target + new Vector3(0, 0.06f, 1.55f), target, 30, Vector3.Normalize(new Vector3(-0.4f, 0.6f, 0.8f)), Vector3.One, new Vector3(0.06f), new Vector3(0.62f, 0.5f, 1f));

        var back = Backdrop(dark: false); back.Show();
        var hwnd = Native.CreateWindow((int)back.Left + 120, (int)back.Top + 20, W, H);
        using var dxgi = r.Device.QueryInterface<IDXGIDevice>();
        using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);
        var desc = new SwapChainDescription1
        {
            Width = W, Height = H, Format = Format.B8G8R8A8_UNorm, BufferCount = 2, BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0), Scaling = Scaling.Stretch, SwapEffect = SwapEffect.FlipSequential, AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,
        };
        using var swap = factory.CreateSwapChainForComposition(r.Device, desc);
        using var dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgi);
        using var targetComp = dcomp.CreateSurfaceFromHwnd(hwnd, true);
        using var visual = dcomp.CreateVisual();
        visual.SetContent(swap);
        targetComp.SetRoot(visual);
        dcomp.Commit();
        var times = new List<double>(); double t = 0;
        motion.OnState(CompanionState.Listening, 0);
        for (var i = 0; i < 90; i++, t += 1 / 30.0)
        {
            poser.Update(anim.Pose(motion.Update(t, 0, 0), t, 0), 1 / 30f);
            using var buf = swap.GetBuffer<ID3D11Texture2D>(0);
            times.Add(r.RenderTo(poser, view, buf).TotalMilliseconds);
            swap.Present(1, PresentFlags.None);
            if (i % 10 == 0) await Task.Delay(1);
        }
        await Task.Delay(600);
        var shot = Capture((int)back.Left, (int)back.Top, (int)back.Width, (int)back.Height);
        SavePng(shot, "probe-b-dcomp.png");
        var hit = Native.WindowFromPoint((int)back.Left + 125, (int)back.Top + 25) == hwnd; // a transparent corner: does the click fall through?
        Native.DestroyWindow(hwnd); back.Close();
        var sorted = times.OrderBy(x => x).ToArray();
        Results["B"] = new
        {
            ok = true, adapter = r.Info.Adapter, software = r.Info.Software,
            renderMsMedian = sorted[sorted.Length / 2], renderMsP95 = sorted[(int)(sorted.Length * 0.95)],
            transparentCornerCapturesClick = hit,
            note = "No GPU->CPU read-back. Click-through on transparent pixels needs WM_NCHITTEST with a low-resolution alpha mask (not automatic as with layered windows).",
        };
    }

    // ---------------- C: Helix Toolkit ----------------
    static async Task ProbeC()
    {
        var sw = Stopwatch.StartNew();
        var glb = Path.Combine(Out, "model.glb"); File.Copy(ModelPath, glb, true);
        using var importer = new HelixToolkit.SharpDX.Assimp.Importer();
        var scene = importer.Load(glb);
        if (scene?.Root is null) { Results["C"] = new { ok = false, error = "Assimp import returned no scene" }; return; }
        var nodes = HelixToolkit.SharpDX.TreeTraverser.Traverse(scene.Root).ToList();
        var skinned = nodes.OfType<HelixToolkit.SharpDX.Model.Scene.BoneSkinMeshNode>().ToList();
        var morphs = skinned.Count(n => n.MorphTargetWeights is { Length: > 0 });
        var meshes = nodes.OfType<HelixToolkit.SharpDX.Model.Scene.MeshNode>().Count();
        var loadMs = sw.ElapsedMilliseconds;

        var viewport = new HelixToolkit.Wpf.SharpDX.Viewport3DX
        {
            EffectsManager = new HelixToolkit.SharpDX.DefaultEffectsManager(), BackgroundColor = Colors.Transparent, ShowViewCube = false, ShowCoordinateSystem = false,
            Camera = new HelixToolkit.Wpf.SharpDX.PerspectiveCamera { Position = new System.Windows.Media.Media3D.Point3D(0, 1.22, 1.55), LookDirection = new System.Windows.Media.Media3D.Vector3D(0, -0.06, -1.55), UpDirection = new System.Windows.Media.Media3D.Vector3D(0, 1, 0), FieldOfView = 30 },
        };
        viewport.Items.Add(new HelixToolkit.Wpf.SharpDX.DirectionalLight3D { Direction = new System.Windows.Media.Media3D.Vector3D(0.4, -0.6, -0.8), Color = Colors.White });
        viewport.Items.Add(new HelixToolkit.Wpf.SharpDX.AmbientLight3D { Color = Color.FromRgb(90, 90, 100) });
        var group = new HelixToolkit.Wpf.SharpDX.SceneNodeGroupModel3D();
        group.AddNode(scene.Root);
        viewport.Items.Add(group);
        var back = Backdrop(dark: true); back.Show();
        var win = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, Left = back.Left + 120, Top = back.Top + 20, Width = W, Height = H, Content = viewport, WindowStartupLocation = WindowStartupLocation.Manual };
        win.Show();
        await Task.Delay(2500);
        var offscreen = HelixToolkit.Wpf.SharpDX.ViewportExtensions.RenderBitmap(viewport);
        if (offscreen is not null) SavePng(offscreen, "probe-c-helix-offscreen.png");
        var shot = Capture((int)back.Left, (int)back.Top, (int)back.Width, (int)back.Height);
        SavePng(shot, "probe-c-helix-desktop.png");
        win.Close(); back.Close();
        Results["C"] = new
        {
            ok = true, loadMs, sceneNodes = nodes.Count, meshes, skinnedMeshes = skinned.Count, meshesWithMorphTargets = morphs, animations = scene.Animations?.Count ?? 0,
            note = "Assimp sees the glTF mesh, skin and morph data but not VRM (humanoid, expressions, spring bones, constraints, MToon); those would have to be rebuilt on Helix. Built on SharpDX 4.2 (archived upstream).",
        };
    }

    // ---------------- helpers ----------------
    static DecodedImage? Decode(AvatarImage img)
    {
        using var ms = new MemoryStream(img.Data);
        var f = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var b = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0); var d = new byte[b.PixelWidth * b.PixelHeight * 4]; b.CopyPixels(d, b.PixelWidth * 4, 0);
        return new DecodedImage(b.PixelWidth, b.PixelHeight, d);
    }

    static Window Backdrop(bool dark)
    {
        var panel = new StackPanel { Background = dark ? new SolidColorBrush(Color.FromRgb(0x1C, 0x1A, 0x2E)) : new SolidColorBrush(Color.FromRgb(0xF2, 0xEF, 0xF8)) };
        for (var i = 0; i < 14; i++) panel.Children.Add(new TextBlock { Text = $"Line {i + 1}: a document behind the character, to show real transparency.", Margin = new Thickness(14, 8, 0, 0), Foreground = dark ? Brushes.Gainsboro : Brushes.DimGray });
        return new Window { WindowStyle = WindowStyle.None, Left = 60, Top = 60, Width = 600, Height = 500, Content = panel, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    static System.Drawing.Bitmap Capture(int x, int y, int w, int h)
    {
        var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        var dst = g.GetHdc(); var scr = Native.GetDC(IntPtr.Zero);
        try { Native.BitBlt(dst, 0, 0, w, h, scr, x, y, 0x00CC0020 | 0x40000000); } finally { Native.ReleaseDC(IntPtr.Zero, scr); g.ReleaseHdc(dst); }
        return bmp;
    }

    static void SavePng(System.Drawing.Bitmap b, string name) { b.Save(Path.Combine(Out, name), System.Drawing.Imaging.ImageFormat.Png); b.Dispose(); }
    static void SavePng(BitmapSource b, string name) { var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(Out, name)); e.Save(f); }
}

static class Native
{
    delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    static readonly WndProc Proc = (h, m, w, l) => DefWindowProcW(h, m, w, l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX { public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandleW(IntPtr n);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    public static IntPtr WindowFromPoint(int x, int y) => WindowFromPoint(new POINT { X = x, Y = y });
    static bool _registered;

    public static IntPtr CreateWindow(int x, int y, int w, int h)
    {
        var inst = GetModuleHandleW(IntPtr.Zero);
        if (!_registered)
        {
            var c = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc), hInstance = inst, lpszClassName = "VoxStrideDCompProbe" };
            RegisterClassExW(ref c); _registered = true;
        }
        const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80;
        const uint WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000;
        return CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOPMOST | WS_EX_TOOLWINDOW, "VoxStrideDCompProbe", "probe", WS_POPUP | WS_VISIBLE, x, y, w, h, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
    }
}
