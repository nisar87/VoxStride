using System;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;
using VoxStride.Render3D;

namespace VoxStride.Desktop;

/// <summary>
/// Cinematic mode: a real rigged 3D character rendered by Direct3D 11 and shown in the transparent companion window
/// (premultiplied alpha, so the desktop shows through around and between the character's edges).
/// The same CompanionMotion that animates the 2D characters drives it, so states, gestures and lip sync are shared.
/// </summary>
public sealed class CinematicCharacter : IDisposable
{
    private readonly D3DAvatarRenderer _renderer;
    private readonly AvatarPoser _poser;
    private readonly AvatarAnimator _animator;
    private WriteableBitmap? _bitmap;
    private byte[] _buffer = [];
    private Vector3 _head;
    public AvatarModel Model { get; }
    public Image View { get; } = new() { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
    /// <summary>0…1: luminous parts (digital face, light accents) take the status colour (red while the mic is muted).</summary>
    public float StatusTint { get => _poser.EmissiveTintAmount; set => _poser.EmissiveTintAmount = value; }
    public bool HasLuminousParts => _poser.HasLuminousParts;
    public bool LuminousLooksRed => _poser.LuminousLooksRed;
    /// <summary>The character has glowing eyes of its own: "muted" turns just the eyes red.</summary>
    public bool HasEyeLights => _poser.HasEyeLights;
    /// <summary>0…1: a soft blush glow on the luminous parts (persona characters only).</summary>
    public float Blush { get => _poser.BlushAmount; set => _poser.BlushAmount = value; }
    public RendererInfo Info => _renderer.Info;
    /// <summary>Key-light shadow map size (0 = off), from the quality preset.</summary>
    public int ShadowMapSize { get => _renderer.ShadowMapSize; set => _renderer.ShadowMapSize = value; }
    public string Id { get; }
    public double LastFrameMs { get; private set; }
    public float Yaw { get; set; }
    public float Zoom { get; set; } = 1;

    private CinematicCharacter(string id, AvatarModel model, D3DAvatarRenderer renderer)
    {
        Id = id; Model = model; _renderer = renderer;
        _poser = new AvatarPoser(model); _animator = new AvatarAnimator(model);
        _poser.Update(new AvatarRigPose(), 0);
        _head = _poser.World[model.Bone("head")].Translation;
        RenderOptions.SetBitmapScalingMode(View, BitmapScalingMode.HighQuality);
    }

    public static string ModelPath(string id) => Path.Combine(AppContext.BaseDirectory, "Assets", "Characters3D", id + ".vrm");

    /// <summary>The 3D model to use: the user's imported one when set and still present, otherwise the built-in model for the character.</summary>
    public static string? ResolveModel(AppSettings s, string id) =>
        s.CustomModelPath is { } p && File.Exists(p) ? p : File.Exists(ModelPath(id)) ? ModelPath(id) : null;

    /// <summary>Colours for hair, eyes and outfit from the settings, applied by material name (works for VRoid, MakeHuman and most VRM models).</summary>
    public void ApplyTints(AppSettings s)
    {
        var tints = _renderer.MaterialTints;
        for (var i = 0; i < tints.Length && i < Model.Materials.Length; i++)
        {
            var n = Model.Materials[i].Name.ToLowerInvariant();
            string? hex = n.Contains("hair") || n.Contains("brow") ? s.HairTint
                : (n.Contains("iris") || (n.Contains("eye") && !n.Contains("white") && !n.Contains("highlight") && !n.Contains("line") && !n.Contains("lash"))) ? s.EyeTint
                : n.Contains("cloth") || n.Contains("tops") || n.Contains("jacket") || n.Contains("suit") || n.Contains("shirt") || n.Contains("bottoms") ? s.OutfitTint : null;
            tints[i] = ParseTint(hex);
        }
    }

    /// <summary>"#RRGGBB" to a multiplier that keeps the texture's shading (white = unchanged).</summary>
    public static Vector3 ParseTint(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 7 || hex[0] != '#') return Vector3.One;
        try
        {
            var c = (System.Windows.Media.Color)ColorConverter.ConvertFromString(hex);
            return new Vector3(c.R / 255f, c.G / 255f, c.B / 255f) * 1.35f;   // brighten: base textures are mid-tones
        }
        catch (FormatException) { return Vector3.One; }
    }
    public static bool Available(string id) => File.Exists(ModelPath(id));

    /// <summary>Loads the character's 3D model and creates the renderer; on any failure returns null and the reason (the caller stays in Classic).</summary>
    public static CinematicCharacter? TryCreate(string id, out string? error, bool forceSoftware = false) => TryCreateFrom(ModelPath(id), id, out error, forceSoftware);

    /// <summary>Quality presets: render-size multiplier, anti-aliasing, frame interval while active and at rest (seconds).</summary>
    public sealed record Quality(string Name, double Resolution, int Msaa, double ActiveInterval, double IdleInterval, int ShadowMap = 1024);
    public static Quality QualityFor(string? setting, bool software) => (setting is null or "auto" ? (software ? "economy" : "balanced") : setting) switch
    {
        "economy" => new("Economy", 0.75, 1, 1 / 20.0, 1 / 5.0, 0),
        "high" => new("High", 1.25, 4, 1 / 60.0, 1 / 10.0, 2048),
        _ => new("Balanced", 1.0, 4, 1 / 30.0, 1 / 7.0, 1024),
    };

    public static CinematicCharacter? TryCreateFrom(string path, string id, out string? error, bool forceSoftware = false, int maxMsaa = 4)
    {
        error = null;
        D3DAvatarRenderer? renderer = null;
        try
        {
            if (!File.Exists(path)) { error = $"No 3D model for {id} yet."; return null; }
            var sw = Stopwatch.StartNew();
            var model = AvatarModel.Load(File.ReadAllBytes(path));
            renderer = new D3DAvatarRenderer(forceSoftware, maxMsaa);
            renderer.Load(model, Decode);
            Log.Info("cinematic", $"{id}: {model.TriangleCount:N0} triangles, {model.Nodes.Length} nodes, adapter {renderer.Info.Adapter} (software={renderer.Info.Software}, {renderer.Info.FeatureLevel}, MSAA {renderer.Info.Msaa}x) in {sw.ElapsedMilliseconds} ms");
            return new CinematicCharacter(id, model, renderer);
        }
        catch (Exception ex)
        {
            renderer?.Dispose();
            error = ex is AvatarFormatException ? ex.Message : $"3D isn't available on this PC ({ex.GetType().Name}: {ex.Message})";
            Log.Warn("cinematic", $"{id}: falling back to Classic", ex);
            return null;
        }
    }

    /// <summary>Decodes a PNG/JPEG texture with WIC (via WPF) into straight BGRA.</summary>
    public static DecodedImage? Decode(AvatarImage img)
    {
        using var ms = new MemoryStream(img.Data, writable: false);
        var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        if (frame.PixelWidth > 4096 || frame.PixelHeight > 4096) return null;
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var data = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(data, bgra.PixelWidth * 4, 0);
        return new DecodedImage(bgra.PixelWidth, bgra.PixelHeight, data);
    }

    /// <summary>The default companion framing: head to hips, a soft key light from the upper left and a lavender rim.</summary>
    public AvatarView ViewFor(float yaw = 0, float zoom = 1)
    {
        var target = _head + new Vector3(0, -0.2f, 0);    // head (with headphones and hair) to hips, with a little headroom
        var dist = 1.7f / zoom;
        var a = (Yaw + yaw) * MathF.PI / 180;
        var eye = target + new Vector3(MathF.Sin(a) * dist, 0.06f, MathF.Cos(a) * dist);
        return new AvatarView(eye, target, 30, Vector3.Normalize(new Vector3(-0.4f, 0.6f, 0.8f)), new Vector3(1.0f, 0.97f, 1.0f), new Vector3(0.06f, 0.05f, 0.08f), new Vector3(0.62f, 0.5f, 1.0f), 0.55f);
    }

    public Vector3 HeadPosition => _head;

    /// <summary>Poses and draws one frame at the given pixel size.</summary>
    public void Render(CompanionPose pose, double t, float blink, float dt, int width, int height, float intensity = 1, AvatarView? view = null)
    {
        width = Math.Clamp(width, 16, 2048); height = Math.Clamp(height, 16, 2048);
        _poser.Update(_animator.Pose(pose, t, blink, intensity), dt);
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _buffer = new byte[width * height * 4];
            View.Source = _bitmap;
        }
        LastFrameMs = _renderer.Render(_poser, view ?? ViewFor(0, Zoom), width, height, _buffer).TotalMilliseconds;
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), _buffer, width * 4, 0);
    }

    /// <summary>The conversation pose (face, lip sync, gaze, gestures) from the shared <see cref="AvatarAnimator"/>.</summary>
    public AvatarRigPose ProceduralPose(CompanionPose pose, double t, float blink, float intensity = 1) => _animator.Pose(pose, t, blink, intensity);

    /// <summary>Poses the character with an already mixed rig pose (Interactive 3D: clip + conversation) and draws it.</summary>
    public void RenderRig(AvatarRigPose rig, float dt, int width, int height, AvatarView view)
    {
        width = Math.Clamp(width, 16, 2048); height = Math.Clamp(height, 16, 2048);
        _poser.Update(rig, dt);
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            _buffer = new byte[width * height * 4];
            View.Source = _bitmap;
        }
        LastFrameMs = _renderer.Render(_poser, view, width, height, _buffer).TotalMilliseconds;
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), _buffer, width * 4, 0);
    }

    /// <summary>Full-body framing for a desktop actor: the feet sit <paramref name="footMargin"/> (share of the height)
    /// above the image bottom and the whole standing body fits; the character's height in metres is <paramref name="bodyHeight"/>.</summary>
    public static AvatarView FullBodyView(float bodyHeight, float aspect, float footMargin = 0.04f)
    {
        const float fov = 24;                                                // narrow: little perspective, feet map to the image bottom
        var half = MathF.Tan(fov * MathF.PI / 360);
        var visible = bodyHeight * 1.12f;                                    // head room and foot margin
        var dist = visible / 2 / half;
        var centreY = visible / 2 - footMargin * visible;
        var target = new Vector3(0, centreY, 0);
        var eye = target + new Vector3(0, 0, dist);
        _ = aspect;
        return new AvatarView(eye, target, fov, Vector3.Normalize(new Vector3(-0.4f, 0.6f, 0.8f)), new Vector3(1.0f, 0.97f, 1.0f), new Vector3(0.06f, 0.05f, 0.08f), new Vector3(0.62f, 0.5f, 1.0f), 0.55f);
    }

    /// <summary>The last frame's pixels (premultiplied BGRA), e.g. for hit-testing or snapshots.</summary>
    public ReadOnlySpan<byte> Pixels => _buffer;
    public WriteableBitmap? Bitmap => _bitmap;
    public bool DeviceLost => _renderer.DeviceLost;
    public void ResetPhysics() => _poser.ResetPhysics();

    public void Dispose()
    {
        View.Source = null; _bitmap = null; _buffer = [];
        _renderer.Dispose();
    }
}

/// <summary>What the Studio shows about the running 3D renderer.</summary>
public sealed record RenderInfoSnapshot(string Adapter, bool Software, int Msaa, double LastFrameMs);
