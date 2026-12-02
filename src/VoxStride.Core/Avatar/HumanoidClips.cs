using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Avatar;

/// <summary>
/// One shared humanoid clip (VRM 1.0 normalized bone rotations, the convention <see cref="AvatarPoser"/> applies to every
/// VRM). Produced offline by tools/Avatar3D/anim/retarget_humanoid.py; the same clip plays on any VRM 1.0 character.
/// Hips offsets are in rest hip heights, <see cref="Speed"/> (root-motion pace measured from the source) in hip heights per second.
/// </summary>
public sealed class HumanoidClip
{
    public required string Name { get; init; }
    public required float Fps { get; init; }
    public required int Frames { get; init; }
    public required bool Loop { get; init; }
    public required float Speed { get; init; }
    public required IReadOnlyDictionary<string, Quaternion[]> Bones { get; init; }
    public required Vector3[] Hips { get; init; }
    /// <summary>Length in seconds (a loop's last frame wraps to the first).</summary>
    public double Duration => (Loop ? Frames : Frames - 1) / (double)Fps;

    /// <summary>Samples the clip at <paramref name="t"/> seconds (loops wrap, one-shots hold the last frame).</summary>
    public void Sample(double t, Dictionary<string, Quaternion> bones, out Vector3 hips)
    {
        var d = Duration;
        double u = Loop ? ((t % d) + d) % d : Math.Clamp(t, 0, d);
        var f = u * Fps; var a = (int)Math.Floor(f); var w = (float)(f - a);
        var b = a + 1;
        if (Loop) { a %= Frames; b %= Frames; } else { a = Math.Min(a, Frames - 1); b = Math.Min(b, Frames - 1); }
        foreach (var (name, qs) in Bones) bones[name] = Quaternion.Slerp(qs[a], qs[b], w);
        hips = Vector3.Lerp(Hips[a], Hips[b], w);
    }
}

/// <summary>The shared clip library (one file for every compatible character). Loading validates everything.</summary>
public sealed class HumanoidClipLibrary
{
    public const int MaxClips = 256, MaxFrames = 30 * 120, MaxBytes = 64 << 20;
    public IReadOnlyDictionary<string, HumanoidClip> Clips { get; }
    private HumanoidClipLibrary(Dictionary<string, HumanoidClip> clips) => Clips = clips;

    public HumanoidClip? this[string name] => Clips.TryGetValue(name, out var c) ? c : null;

    /// <summary>VRM 1.0 humanoid bone names, each with its humanoid parent (null for hips).</summary>
    public static readonly IReadOnlyDictionary<string, string?> HumanoidParent = BuildParents();

    private static Dictionary<string, string?> BuildParents()
    {
        var p = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["hips"] = null, ["spine"] = "hips", ["chest"] = "spine", ["upperChest"] = "chest", ["neck"] = "upperChest", ["head"] = "neck",
            ["leftEye"] = "head", ["rightEye"] = "head", ["jaw"] = "head",
        };
        foreach (var s in new[] { "left", "right" })
        {
            p[s + "Shoulder"] = "upperChest"; p[s + "UpperArm"] = s + "Shoulder"; p[s + "LowerArm"] = s + "UpperArm"; p[s + "Hand"] = s + "LowerArm";
            p[s + "UpperLeg"] = "hips"; p[s + "LowerLeg"] = s + "UpperLeg"; p[s + "Foot"] = s + "LowerLeg"; p[s + "Toes"] = s + "Foot";
            p[s + "ThumbMetacarpal"] = s + "Hand"; p[s + "ThumbProximal"] = s + "ThumbMetacarpal"; p[s + "ThumbDistal"] = s + "ThumbProximal";
            foreach (var f in new[] { "Index", "Middle", "Ring", "Little" })
            { p[s + f + "Proximal"] = s + "Hand"; p[s + f + "Intermediate"] = s + f + "Proximal"; p[s + f + "Distal"] = s + f + "Intermediate"; }
        }
        return p;
    }

    public static HumanoidClipLibrary Load(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxBytes) throw new InvalidDataException("The animation library file is too large.");
        using var fs = File.OpenRead(path);
        return Load(fs, path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase));
    }

    public static HumanoidClipLibrary Load(Stream stream, bool gzip)
    {
        using var src = gzip ? new GZipStream(stream, CompressionMode.Decompress) : stream;
        using var ms = new MemoryStream();
        var buf = new byte[81920]; int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > MaxBytes) throw new InvalidDataException("The animation library is too large."); }
        var doc = JsonNode.Parse(ms.ToArray()) as JsonObject ?? throw new InvalidDataException("The animation library is not a JSON object.");
        if (doc["format"]?.GetValue<string>() != "voxstride-humanoid-clips" || doc["version"]?.GetValue<int>() != 1 || doc["rotation"]?.GetValue<string>() != "vrm-normalized")
            throw new InvalidDataException("Unsupported animation library format.");
        var clips = new Dictionary<string, HumanoidClip>(StringComparer.Ordinal);
        var arr = doc["clips"] as JsonArray ?? throw new InvalidDataException("The animation library has no clips.");
        if (arr.Count > MaxClips) throw new InvalidDataException("The animation library has too many clips.");
        foreach (var c in arr)
        {
            var name = c?["name"]?.GetValue<string>() ?? throw new InvalidDataException("A clip has no name.");
            var frames = c["frames"]?.GetValue<int>() ?? 0; var fps = (float)(c["fps"]?.GetValue<double>() ?? 0);
            if (frames < 2 || frames > MaxFrames || !(fps is > 1 and <= 120)) throw new InvalidDataException($"Clip {name}: invalid frame count or rate.");
            var bones = new Dictionary<string, Quaternion[]>(StringComparer.Ordinal);
            foreach (var (bone, v) in c["bones"] as JsonObject ?? [])
            {
                if (!HumanoidParent.ContainsKey(bone)) throw new InvalidDataException($"Clip {name}: unknown humanoid bone {bone}.");
                var f = Floats(v, frames * 4, name);
                var q = new Quaternion[frames];
                for (var i = 0; i < frames; i++)
                {
                    var x = new Quaternion(f[i * 4], f[i * 4 + 1], f[i * 4 + 2], f[i * 4 + 3]);
                    if (x.LengthSquared() < 0.25f) throw new InvalidDataException($"Clip {name}: invalid rotation for {bone}.");
                    q[i] = Quaternion.Normalize(x);
                }
                bones[bone] = q;
            }
            var h = Floats(c["hips"], frames * 3, name);
            var hips = new Vector3[frames];
            for (var i = 0; i < frames; i++) hips[i] = new Vector3(h[i * 3], h[i * 3 + 1], h[i * 3 + 2]);
            var speed = (float)(c["speed"]?.GetValue<double>() ?? 0);
            if (!float.IsFinite(speed) || speed < 0 || speed > 20) throw new InvalidDataException($"Clip {name}: invalid speed.");
            clips[name] = new HumanoidClip { Name = name, Fps = fps, Frames = frames, Loop = c["loop"]?.GetValue<bool>() == true, Speed = speed, Bones = bones, Hips = hips };
        }
        return new HumanoidClipLibrary(clips);
    }

    private static float[] Floats(JsonNode? n, int count, string clip)
    {
        if (n is not JsonArray a || a.Count != count) throw new InvalidDataException($"Clip {clip}: wrong number of values.");
        var r = new float[count];
        for (var i = 0; i < count; i++) { r[i] = (float)a[i]!.GetValue<double>(); if (!float.IsFinite(r[i])) throw new InvalidDataException($"Clip {clip}: non-finite value."); }
        return r;
    }
}

/// <summary>
/// Plays shared clips on one character: crossfades between clips, scales the hips by the character's own hip height and
/// folds bones the character lacks (e.g. no upperChest or shoulders) into their children, so every VRM uses the same clips.
/// </summary>
public sealed class HumanoidClipPlayer
{
    private readonly AvatarModel _model;
    private readonly float _hipHeight;
    private HumanoidClip? _cur, _prev;
    private double _curT, _prevT, _fade, _fadeLen;
    private readonly Dictionary<string, Quaternion> _a = new(StringComparer.Ordinal), _b = new(StringComparer.Ordinal);

    public HumanoidClipPlayer(AvatarModel model)
    {
        _model = model;
        var poser = new AvatarPoser(model);
        float Y(string b) => model.Bone(b) is var n and >= 0 ? poser.World[n].Translation.Y : float.NaN;
        var ground = new[] { Y("leftToes"), Y("rightToes"), Y("leftFoot"), Y("rightFoot") }.Where(float.IsFinite).DefaultIfEmpty(0).Min();
        _hipHeight = Math.Max(0.05f, Y("hips") - ground);
    }

    /// <summary>Rest hip height of this character (metres), the unit of the clips' hips offsets and speeds.</summary>
    public float HipHeight => _hipHeight;
    public HumanoidClip? Current => _cur;
    public double Time => _curT;
    /// <summary>True when a one-shot clip has reached its last frame.</summary>
    public bool Finished => _cur is { Loop: false } c && _curT >= c.Duration - 1e-6;
    /// <summary>Ground speed of the current clip in metres per second for this character (0 for in-place clips).</summary>
    public float GroundSpeed => (_cur?.Speed ?? 0) * _hipHeight;

    public void Play(HumanoidClip clip, double fadeSeconds = 0.3, bool restart = false)
    {
        if (ReferenceEquals(clip, _cur) && !restart) return;
        if (_cur is not null && fadeSeconds > 0) { _prev = _cur; _prevT = _curT; _fade = 0; _fadeLen = fadeSeconds; }
        else { _prev = null; _fadeLen = 0; }
        _cur = clip; _curT = 0;
    }

    public void Stop() { _cur = _prev = null; }

    public void Update(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.25);
        _curT += dt; _prevT += dt;
        if (_prev is not null && (_fade += dt) >= _fadeLen) _prev = null;
    }

    /// <summary>Writes the current (crossfaded) clip pose into <paramref name="pose"/>: bone rotations and the hips offset.</summary>
    public bool Apply(AvatarRigPose pose)
    {
        if (_cur is null) return false;
        _a.Clear(); _cur.Sample(_curT, _a, out var hips);
        if (_prev is not null)
        {
            var w = (float)Smooth(_fade / _fadeLen);
            _b.Clear(); _prev.Sample(_prevT, _b, out var ph);
            foreach (var (k, q) in _b) _a[k] = _a.TryGetValue(k, out var c) ? Quaternion.Slerp(q, c, w) : Quaternion.Slerp(q, Quaternion.Identity, w);
            hips = Vector3.Lerp(ph, hips, w);
        }
        Fold(_a);
        foreach (var (k, q) in _a) pose.Bones[k] = q;
        pose.HipsOffset = hips * _hipHeight;
        return true;
    }

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    // a bone the character lacks passes its rotation on to its humanoid children (normalized locals compose along the chain)
    private void Fold(Dictionary<string, Quaternion> bones)
    {
        foreach (var missing in bones.Keys.Where(b => _model.Bone(b) < 0).OrderBy(Depth).ToList())
        {
            var q = bones[missing]; bones.Remove(missing);
            foreach (var (child, parent) in HumanoidClipLibrary.HumanoidParent)
                if (parent == missing && bones.TryGetValue(child, out var c)) bones[child] = q * c;
        }
    }

    private static int Depth(string b) { var d = 0; for (var p = HumanoidClipLibrary.HumanoidParent.GetValueOrDefault(b); p is not null; p = HumanoidClipLibrary.HumanoidParent.GetValueOrDefault(p)) d++; return d; }
}

/// <summary>How a clip pose and the procedural conversation pose (<see cref="AvatarAnimator"/>) are combined.</summary>
public static class HumanoidMotionMixer
{
    private static readonly string[] Torso = ["spine", "chest", "upperChest", "neck", "head"];

    /// <summary>
    /// Legs and hips always come from the clip. The torso and head get the procedural pose on top (breathing, lean, nod,
    /// gaze). Arms and fingers blend from the clip to the procedural gestures by <paramref name="armsProcedural"/>
    /// (1 when standing in conversation, 0 while walking, sitting or dancing). Face, gaze and expressions stay procedural.
    /// </summary>
    public static AvatarRigPose Compose(AvatarRigPose clip, AvatarRigPose procedural, float armsProcedural)
    {
        armsProcedural = Math.Clamp(armsProcedural, 0, 1);
        var r = new AvatarRigPose { HipsOffset = clip.HipsOffset, LookYaw = procedural.LookYaw, LookPitch = procedural.LookPitch };
        foreach (var (k, v) in procedural.Expressions) r.Expressions[k] = v;
        foreach (var (k, q) in clip.Bones) r.Bones[k] = q;
        foreach (var b in Torso)
            if (procedural.Bones.TryGetValue(b, out var p)) r.Bones[b] = p * (clip.Bones.TryGetValue(b, out var c) ? c : Quaternion.Identity);
        foreach (var (k, p) in procedural.Bones)
        {
            if (!IsArm(k)) continue;
            var c = clip.Bones.TryGetValue(k, out var x) ? x : Quaternion.Identity;
            r.Bones[k] = Quaternion.Slerp(c, p, armsProcedural);
        }
        if (armsProcedural > 0)                                              // arm bones the procedural pose leaves alone ease to rest
            foreach (var k in clip.Bones.Keys.Where(IsArm).Where(k => !procedural.Bones.ContainsKey(k)).ToList())
                r.Bones[k] = Quaternion.Slerp(clip.Bones[k], Quaternion.Identity, armsProcedural);
        return r;
    }

    private static bool IsArm(string b) => b.StartsWith("left", StringComparison.Ordinal) || b.StartsWith("right", StringComparison.Ordinal)
        ? !(b.EndsWith("UpperLeg") || b.EndsWith("LowerLeg") || b.EndsWith("Foot") || b.EndsWith("Toes") || b.EndsWith("Eye"))
        : false;
}
