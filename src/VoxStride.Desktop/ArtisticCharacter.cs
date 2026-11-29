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
    private float _mouth, _smile, _yaw, _pitch;      // smoothed channels
    public ArtisticRig Rig { get; }
    public Image View { get; } = new() { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
    public RendererInfo Info => _renderer.Info;
    public string Id { get; }
    public double LastFrameMs { get; private set; }
    /// <summary>True for development fixtures (not owner-approved artwork).</summary>
    public bool IsFixture => Rig.Provenance?["kind"]?.GetValue<string>() == "technical-fixture";

    private ArtisticCharacter(string id, ArtisticRig rig, D3DArtisticRenderer renderer)
    {
        Id = id; Rig = rig; _renderer = renderer; _pose = new ArtisticPose(rig);
        RenderOptions.SetBitmapScalingMode(View, BitmapScalingMode.HighQuality);
    }

    public static string PackagePath(string id) => Path.Combine(AppContext.BaseDirectory, "Assets", "Characters2D", id + ".vxart");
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
            Log.Info("artistic", $"{id}: {rig.Parts.Length} parts, {rig.TriangleCount:N0} triangles, atlas {rig.AtlasWidth}x{rig.AtlasHeight}, adapter {r.Info.Adapter} (software={r.Info.Software})");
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

    /// <summary>Maps the shared companion pose onto the rig's parameters (smoothed so nothing pops).</summary>
    public void Apply(CompanionPose p, double t, float blink, float dt, float lookX, float lookY, float intensity)
    {
        static float Ease(float cur, float target, float dt, float rate) => cur + (target - cur) * (1 - MathF.Exp(-rate * dt));
        var look = p.Look is { } l ? new Vector2((float)l.X, (float)l.Y) : new Vector2(lookX, lookY);
        _yaw = Ease(_yaw, Math.Clamp(look.X / 4f * 0.55f + (float)p.HeadTilt / 14f * 0.35f, -1, 1) * intensity, dt, 6);
        _pitch = Ease(_pitch, Math.Clamp((float)p.HeadNod / 5f + look.Y / 4f * 0.3f, -1, 1) * intensity, dt, 6);
        // audio-driven lip sync: VoxStride's visemes are energy classes, not phonemes; closed shapes stay closed
        var open = p.Mouth switch
        {
            Viseme.M or Viseme.Rest or Viseme.Smile or Viseme.Sad => 0f,
            Viseme.F => 0.25f * (float)Math.Clamp(p.MouthOpen, 0, 1),
            Viseme.Laugh or Viseme.Big or Viseme.Yawn => Math.Max(0.6f, (float)Math.Clamp(p.MouthOpen, 0, 1)),
            _ => (float)Math.Clamp(p.MouthOpen, 0, 1),
        };
        var smileBoost = p.Mouth is Viseme.Smile or Viseme.Laugh ? 0.5f : 0f;
        _mouth = Ease(_mouth, open, dt, 22);                                   // fast: speech
        _smile = Ease(_smile, Math.Clamp((float)p.Smile / 1.2f + smileBoost, 0, 1), dt, 5);
        _pose.Set("headYaw", _yaw); _pose.Set("headPitch", _pitch);
        _pose.Set("blink", p.HappyEyes ? Math.Max(blink, 0.45f) : blink);
        _pose.Set("gazeX", Math.Clamp(look.X / 4f, -1, 1)); _pose.Set("gazeY", Math.Clamp(look.Y / 4f, -1, 1));
        _pose.Set("mouthOpen", _mouth); _pose.Set("smile", _smile);
        _pose.Set("browRaise", Math.Clamp(-(float)(p.BrowL + p.BrowR) / 6f, -1, 1));
        _pose.Set("breath", 0.5f + 0.5f * MathF.Sin((float)t * 1.7f) * intensity);
        _pose.Evaluate();
    }

    /// <summary>Draws the current pose at the given pixel size, fitted (contain) and bottom-aligned.</summary>
    public void Render(int width, int height)
    {
        width = Math.Clamp(width, 16, 2048); height = Math.Clamp(height, 16, 2048);
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _buffer = new byte[width * height * 4];
            View.Source = _bitmap;
        }
        var scale = Math.Min(width / (float)Rig.Width, height / (float)Rig.Height);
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
