using System;
using System.IO;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Artistic;
using VoxStride.Core.Live;
using VoxStride.Render3D;

namespace VoxStride.Desktop;

/// <summary>
/// "Artistic 2.5D (preview)": an artwork-driven character (painted layers on deforming meshes) rendered by
/// <see cref="D3DArtisticRenderer"/> into the transparent companion window. It reads the same CompanionPose as the other
/// modes (state, gestures, lip-sync level, gaze, blink), so it adds no events, no audio work and no AI calls.
/// Limits: it is a 2.5D illustration, so head turns are small and there is no free 3D rotation.
/// </summary>
public sealed class ArtisticCharacter : IDisposable
{
    private readonly D3DArtisticRenderer _renderer;
    private readonly ArtisticPose _pose;
    private WriteableBitmap? _bitmap;
    private byte[] _buffer = [];
    private readonly ArtisticFaceDriver _face = new();
    private readonly ArtisticFrameGate _gate = new();
    /// <summary>Frames drawn and frames skipped because nothing visible changed (for the self-test and diagnostics).</summary>
    public (long Drawn, long Skipped) FrameStats => (_gate.Drawn, _gate.Skipped);
    /// <summary>Spontaneous blinks from the natural-motion layer (off for still snapshots and fixed-state tests).</summary>
    public bool NaturalBlinks { get => _face.NaturalBlinks; set => _face.NaturalBlinks = value; }
    /// <summary>A blink or saccade is in progress: don't skip this frame.</summary>
    public bool MotionFast => _face.Fast;
    /// <summary>A driver channel by name (QA: the demo measures lip-sync delay from mouthOpen).</summary>
    public float Channel(string name) => _face[name];
    /// <summary>A blink, saccade or glance is happening or about to (the window should tick smoothly now).</summary>
    public bool WantsSmoothFrames(double t) => _face.WantsSmoothFrames(t);
    public ArtisticRig Rig { get; }
    public Image View { get; } = new() { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
    public RendererInfo Info => _renderer.Info;
    public string Id { get; }
    public double LastFrameMs { get; private set; }
    /// <summary>True for development fixtures (not owner-approved artwork).</summary>
    public bool IsFixture => Rig.Provenance?["kind"]?.GetValue<string>() == "technical-fixture";

    private ArtisticCharacter(string id, ArtisticRig rig, D3DArtisticRenderer renderer)
    {
        Id = id; Rig = rig; _renderer = renderer; _pose = new ArtisticPose(rig); _face.Arms = rig.Arms;
        RenderOptions.SetBitmapScalingMode(View, BitmapScalingMode.HighQuality);
    }

    /// <summary>Owner-approved characters ship next to the app; development and test packages (for example the
    /// technical fixture, or a layer kit being reviewed) go in %LOCALAPPDATA%\VoxStride\Characters2D and are never installed.</summary>
    public static string BundledPath(string id) => Path.Combine(AppContext.BaseDirectory, "Assets", "Characters2D", id + ".vxart");
    public static string UserPath(string id) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "Characters2D", id + ".vxart");
    /// <summary>The development folder is read only when VOXSTRIDE_DEV_CHARACTERS=1 (CI, artists). Without it an old test
    /// package left there could replace the approved art in the installed app (owner report 2026-12-03).</summary>
    public static bool DevPackagesEnabled => Environment.GetEnvironmentVariable("VOXSTRIDE_DEV_CHARACTERS") == "1";
    public static string PackagePath(string id) => File.Exists(BundledPath(id)) || !DevPackagesEnabled ? BundledPath(id) : UserPath(id);
    public static string PackageSource(string id) => PackagePath(id) == BundledPath(id) ? "bundled" : "development folder";
    public static bool Available(string id) => File.Exists(PackagePath(id));

    public static ArtisticCharacter? TryCreate(string id, out string? error, bool forceSoftware = false)
    {
        error = null; D3DArtisticRenderer? r = null;
        try
        {
            var path = PackagePath(id);
            if (!File.Exists(path)) { error = $"No artistic version of {CompanionCharacters.Get(id).Name} yet."; return null; }
            var rig = ArtisticRig.LoadPackage(File.ReadAllBytes(path));
            var atlas = CinematicCharacter.Decode(new Core.Avatar.AvatarImage(0, "image/png", rig.Atlas, "atlas")) ?? throw new ArtisticFormatException("The atlas image couldn't be decoded.");
            r = new D3DArtisticRenderer(forceSoftware);
            r.Load(rig, atlas);
            Log.Info("artistic", $"{id}: {PackageSource(id)} package {path}; {rig.Parts.Length} parts, {rig.TriangleCount:N0} triangles, atlas {rig.AtlasWidth}x{rig.AtlasHeight}, adapter {r.Info.Adapter} (software={r.Info.Software})");
            return new ArtisticCharacter(id, rig, r);
        }
        catch (Exception ex)
        {
            r?.Dispose();
            error = ex is ArtisticFormatException ? ex.Message : $"Artistic mode isn't available on this PC ({ex.GetType().Name}: {ex.Message})";
            Log.Warn("artistic", $"{id}: falling back to Classic", ex);
            return null;
        }
    }

    /// <summary>Maps the shared companion pose onto the rig's channels (see <see cref="ArtisticFaceDriver"/>).</summary>
    public void Apply(CompanionPose p, double t, float blink, float dt, float lookX, float lookY, float intensity)
    {
        _face.Update(p, t, dt, blink, lookX, lookY, intensity);
        _face.ApplyTo(_pose);
        _pose.Evaluate();
    }

    /// <summary>Draws the current pose at the given pixel size, fitted (contain) and bottom-aligned.</summary>
    public void Render(int width, int height)
    {
        width = Math.Clamp(width, 16, 2048); height = Math.Clamp(height, 16, 2048);
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _gate.Invalidate();
            _buffer = new byte[width * height * 4];
            View.Source = _bitmap;
        }
        var scale = Math.Min(width / (float)Rig.Width, height / (float)Rig.Height);
        // nothing visible changed (less than ~⅓ px of movement, no fade): keep the frame on screen, skip the work
        if (!_gate.ShouldRender(_pose, width, height, scale, Environment.TickCount64 / 1000.0)) return;
        var offset = new Vector2((width - Rig.Width * scale) / 2, height - Rig.Height * scale);
        LastFrameMs = _renderer.Render(_pose, width, height, scale, offset, _buffer).TotalMilliseconds;
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), _buffer, width * 4, 0);
    }

    public ArtisticPose Pose => _pose;
    public ReadOnlySpan<byte> Pixels => _buffer;
    public WriteableBitmap? Bitmap => _bitmap;
    public bool DeviceLost => _renderer.DeviceLost;
    public void Dispose() { View.Source = null; _bitmap = null; _buffer = []; _renderer.Dispose(); }
}
