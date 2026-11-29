using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Artistic;

/// <summary>
/// Artwork-driven 2.5D character ("artistic rig"): painted layers as textured triangle meshes, deformed by named parameters
/// (head turn, blink, gaze, mouth, smile, ...). Data only: a versioned JSON manifest plus one atlas image in a zip package.
/// Imported packages are untrusted and fully validated before use (limits, finiteness, index ranges, references, safe names).
///
/// Coordinates: canvas pixels, origin top-left, +x right, +y down. UVs: 0..1 in the atlas, origin top-left.
/// Deformation: each part has keys per parameter (value → per-vertex offsets in canvas px and an opacity factor).
/// For a parameter, offsets are interpolated linearly between the bracketing keys; the parameter's default value
/// is an implicit key with zero offset and opacity 1. Offsets from all parameters add; opacities multiply.
/// </summary>
public sealed record ArtisticParameter(string Name, float Min, float Max, float Default);

public sealed record ArtisticKey(string Param, float Value, float[]? Offsets, float Opacity);

/// <summary>
/// A bone of the optional 2D skeleton: a rotation about <see cref="PivotX"/>,<see cref="PivotY"/> (rest canvas px) by
/// (value of <see cref="Param"/> − <see cref="Rest"/>) × <see cref="Scale"/> degrees, applied after the parent's
/// transform (so a forearm turns about an elbow that the upper arm has already moved). Angles use the companion's arm
/// convention: 0° points down, positive turns toward the viewer's left (CompanionMotion.HandAt).
/// </summary>
public sealed record ArtisticBone(string Id, string? Parent, float PivotX, float PivotY, string Param, float Rest, float Scale);

/// <summary>
/// Arm calibration measured from the art (kit_build): the art's own resting shoulder/elbow angles (companion convention)
/// and, per gesture, the arm angles of the delivered pose drawing (e.g. the wave), so gestures look as drawn.
/// </summary>
public sealed record ArtisticArmCalibration(IReadOnlyDictionary<string, float> Rest, IReadOnlyDictionary<string, IReadOnlyDictionary<string, float>> Poses);

public sealed record ArtisticPart(string Id, int DrawOrder, string? Mask, float Opacity, float[] Vertices, float[] Uvs, int[] Indices, ArtisticKey[] Keys, string? Bone = null)
{
    public int VertexCount => Vertices.Length / 2;
}

public sealed record ArtisticLimits
{
    public int MaxPackageBytes { get; init; } = 64 * 1024 * 1024;
    public int MaxManifestBytes { get; init; } = 16 * 1024 * 1024;
    public int MaxEntries { get; init; } = 8;
    public int MaxParts { get; init; } = 256;
    public int MaxParameters { get; init; } = 64;
    public int MaxBones { get; init; } = 64;
    public int MaxVerticesTotal { get; init; } = 200_000;
    public int MaxIndicesTotal { get; init; } = 900_000;
    public int MaxKeysTotal { get; init; } = 4096;
    public int MaxCanvas { get; init; } = 8192;
    public int MaxAtlasBytes { get; init; } = 48 * 1024 * 1024;
    public static ArtisticLimits Default { get; } = new();
}

public sealed class ArtisticFormatException(string message) : Exception(message);

public sealed class ArtisticRig
{
    public const int SchemaVersion = 1;
    public required string CharacterId { get; init; }
    public required string StyleId { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required ArtisticParameter[] Parameters { get; init; }
    /// <summary>Parts sorted by draw order (back to front).</summary>
    public required ArtisticPart[] Parts { get; init; }
    /// <summary>Optional arm calibration (null when the rig has no measured arms).</summary>
    public ArtisticArmCalibration? Arms { get; init; }
    /// <summary>Optional skeleton, parents before children (empty for rigs without bones).</summary>
    public ArtisticBone[] Bones { get; init; } = [];
    /// <summary>The atlas image bytes (PNG), decoded by the host.</summary>
    public required byte[] Atlas { get; init; }
    public required int AtlasWidth { get; init; }
    public required int AtlasHeight { get; init; }
    public JsonObject? Provenance { get; init; }
    public int TriangleCount => Parts.Sum(p => p.Indices.Length / 3);

    private static readonly Regex SafeName = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeId = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    /// <summary>Loads a package (zip with manifest.json, the atlas PNG and optional licenses.json).</summary>
    public static ArtisticRig LoadPackage(byte[] package, ArtisticLimits? limits = null)
    {
        limits ??= ArtisticLimits.Default;
        if (package.Length > limits.MaxPackageBytes) throw new ArtisticFormatException("The character package is too large.");
        ZipArchive zip;
        try { zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new ArtisticFormatException("The character package is not a valid zip file."); }
        using (zip)
        {
            if (zip.Entries.Count > limits.MaxEntries) throw new ArtisticFormatException("The character package has too many files.");
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var e in zip.Entries)
            {
                if (!SafeName.IsMatch(e.FullName)) throw new ArtisticFormatException($"Unexpected file name in package: {e.FullName}");
                var cap = e.FullName == "manifest.json" ? limits.MaxManifestBytes : limits.MaxAtlasBytes;
                if (e.Length > cap) throw new ArtisticFormatException($"{e.FullName} is too large.");
                using var s = e.Open(); using var ms = new MemoryStream();
                var buf = new byte[81920]; int n; long total = 0;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) { total += n; if (total > cap) throw new ArtisticFormatException($"{e.FullName} is too large."); ms.Write(buf, 0, n); }
                files[e.FullName] = ms.ToArray();
            }
            if (!files.TryGetValue("manifest.json", out var manifest)) throw new ArtisticFormatException("The package has no manifest.json.");
            return Load(manifest, name => files.TryGetValue(name, out var b) ? b : null, limits);
        }
    }

    /// <summary>Loads from a manifest and a resolver for files inside the same package (no paths, no URLs).</summary>
    public static ArtisticRig Load(byte[] manifestJson, Func<string, byte[]?> file, ArtisticLimits? limits = null)
    {
        limits ??= ArtisticLimits.Default;
        if (manifestJson.Length > limits.MaxManifestBytes) throw new ArtisticFormatException("The manifest is too large.");
        JsonObject j;
        try { j = JsonNode.Parse(manifestJson, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) as JsonObject ?? throw new ArtisticFormatException("The manifest is not a JSON object."); }
        catch (JsonException ex) { throw new ArtisticFormatException("The manifest is not valid JSON: " + ex.Message); }
        if (Int(j["schemaVersion"]) != SchemaVersion) throw new ArtisticFormatException($"Unsupported schema version (expected {SchemaVersion}).");
        var w = Int(j["canvas"]?["width"]); var h = Int(j["canvas"]?["height"]);
        if (w <= 0 || h <= 0 || w > limits.MaxCanvas || h > limits.MaxCanvas) throw new ArtisticFormatException("Invalid canvas size.");

        var atlasName = Str(j["atlas"]) ?? throw new ArtisticFormatException("No atlas image.");
        if (!SafeName.IsMatch(atlasName) || !atlasName.EndsWith(".png", StringComparison.Ordinal)) throw new ArtisticFormatException("The atlas must be a PNG inside the package.");
        var atlas = file(atlasName) ?? throw new ArtisticFormatException("The atlas image is missing.");
        if (atlas.Length > limits.MaxAtlasBytes) throw new ArtisticFormatException("The atlas image is too large.");
        if (!Avatar.ImageHeader.TryGetSize(atlas, out var aw, out var ah) || aw <= 0 || ah <= 0 || aw > 4096 || ah > 4096) throw new ArtisticFormatException("The atlas is damaged or larger than 4096×4096.");

        var pars = (j["parameters"] as JsonArray ?? []).Select(p =>
        {
            var name = Str(p?["name"]) ?? "";
            if (!SafeId.IsMatch(name)) throw new ArtisticFormatException($"Invalid parameter name '{name}'.");
            var min = Num(p!["min"]); var max = Num(p["max"]); var def = Num(p["default"], 0);
            if (!(min < max) || def < min || def > max) throw new ArtisticFormatException($"Parameter {name}: invalid range.");
            return new ArtisticParameter(name, min, max, def);
        }).ToArray();
        if (pars.Length > limits.MaxParameters) throw new ArtisticFormatException("Too many parameters.");
        if (pars.Select(p => p.Name).Distinct().Count() != pars.Length) throw new ArtisticFormatException("Duplicate parameter names.");
        var byName = pars.ToDictionary(p => p.Name);

        var jparts = j["parts"] as JsonArray ?? throw new ArtisticFormatException("No parts.");
        if (jparts.Count == 0 || jparts.Count > limits.MaxParts) throw new ArtisticFormatException("Invalid number of parts.");
        long vtotal = 0, itotal = 0, ktotal = 0;
        var parts = new List<ArtisticPart>();
        foreach (var jp in jparts)
        {
            var id = Str(jp?["id"]) ?? "";
            if (!SafeId.IsMatch(id)) throw new ArtisticFormatException($"Invalid part id '{id}'.");
            var verts = Floats(jp!["vertices"]); var uvs = Floats(jp["uvs"]); var idx = Ints(jp["indices"]);
            if (verts.Length == 0 || verts.Length % 2 != 0 || uvs.Length != verts.Length) throw new ArtisticFormatException($"Part {id}: vertices and UVs don't match.");
            if (idx.Length == 0 || idx.Length % 3 != 0) throw new ArtisticFormatException($"Part {id}: invalid triangles.");
            var vc = verts.Length / 2;
            foreach (var i in idx) if ((uint)i >= (uint)vc) throw new ArtisticFormatException($"Part {id}: triangle index out of range.");
            for (var i = 0; i < verts.Length; i += 2)
                if (verts[i] < -w || verts[i] > 2 * w || verts[i + 1] < -h || verts[i + 1] > 2 * h) throw new ArtisticFormatException($"Part {id}: vertex outside the canvas range.");
            foreach (var u in uvs) if (u < 0 || u > 1) throw new ArtisticFormatException($"Part {id}: UV outside 0..1.");
            vtotal += vc; itotal += idx.Length;
            var keys = (jp["keys"] as JsonArray ?? []).Select(k =>
            {
                var param = Str(k?["param"]) ?? "";
                if (!byName.TryGetValue(param, out var pdef)) throw new ArtisticFormatException($"Part {id}: unknown parameter '{param}'.");
                var value = Num(k!["value"]);
                if (value < pdef.Min || value > pdef.Max) throw new ArtisticFormatException($"Part {id}: key value outside the range of {param}.");
                var off = k["offsets"] is null ? null : Floats(k["offsets"]);
                if (off is not null && off.Length != verts.Length) throw new ArtisticFormatException($"Part {id}: offsets for {param} don't match the vertex count.");
                if (off is not null) foreach (var o in off) if (MathF.Abs(o) > Math.Max(w, h)) throw new ArtisticFormatException($"Part {id}: offset too large.");
                var op = Num(k["opacity"], 1); if (op < 0 || op > 1) throw new ArtisticFormatException($"Part {id}: opacity outside 0..1.");
                return new ArtisticKey(param, value, off, op);
            }).OrderBy(k => k.Param, StringComparer.Ordinal).ThenBy(k => k.Value).ToArray();
            ktotal += keys.Length;
            var baseOp = Num(jp["opacity"], 1); if (baseOp < 0 || baseOp > 1) throw new ArtisticFormatException($"Part {id}: opacity outside 0..1.");
            parts.Add(new ArtisticPart(id, Int(jp["drawOrder"]), Str(jp["mask"]), baseOp, verts, uvs, idx, keys, Str(jp["bone"])));
        }
        if (vtotal > limits.MaxVerticesTotal || itotal > limits.MaxIndicesTotal || ktotal > limits.MaxKeysTotal) throw new ArtisticFormatException("The character is too complex.");
        var ids = parts.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != parts.Count) throw new ArtisticFormatException("Duplicate part ids.");
        foreach (var p in parts)
            if (p.Mask is not null && (!ids.Contains(p.Mask) || p.Mask == p.Id || parts.First(q => q.Id == p.Mask).Mask is not null))
                throw new ArtisticFormatException($"Part {p.Id}: invalid mask (must name another part that has no mask itself).");

        // optional skeleton: safe ids, known parameters, parents declared first (no cycles), finite pivots inside the canvas
        var bones = new List<ArtisticBone>();
        if (j["bones"] is JsonArray jb)
        {
            if (jb.Count > limits.MaxBones) throw new ArtisticFormatException("Too many bones.");
            foreach (var b in jb)
            {
                var bid = Str(b?["id"]) ?? ""; if (!SafeId.IsMatch(bid)) throw new ArtisticFormatException($"Invalid bone id '{bid}'.");
                if (bones.Any(x => x.Id == bid)) throw new ArtisticFormatException($"Duplicate bone {bid}.");
                var parent = Str(b!["parent"]);
                if (parent is not null && !bones.Any(x => x.Id == parent)) throw new ArtisticFormatException($"Bone {bid}: its parent must be declared before it.");
                var param = Str(b["param"]) ?? ""; if (!pars.Any(x => x.Name == param)) throw new ArtisticFormatException($"Bone {bid}: unknown parameter '{param}'.");
                var piv = Floats(b["pivot"]); if (piv.Length != 2 || piv[0] < -w || piv[0] > 2 * w || piv[1] < -h || piv[1] > 2 * h) throw new ArtisticFormatException($"Bone {bid}: invalid pivot.");
                var scale = Num(b["scale"], 1); if (MathF.Abs(scale) > 10) throw new ArtisticFormatException($"Bone {bid}: invalid scale.");
                bones.Add(new ArtisticBone(bid, parent, piv[0], piv[1], param, Num(b["rest"], 0), scale));
            }
        }
        foreach (var p in parts)
            if (p.Bone is not null && !bones.Any(b => b.Id == p.Bone)) throw new ArtisticFormatException($"Part {p.Id}: unknown bone '{p.Bone}'.");

        ArtisticArmCalibration? arms = null;
        if (j["armRig"] is JsonObject ar)
        {
            string[] angles = ["shoulderL", "elbowL", "shoulderR", "elbowR"];
            Dictionary<string, float> Angles(JsonObject o) => o.Where(kv => angles.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv =>
            { var v = Num(kv.Value); return v is >= -360 and <= 360 ? v : throw new ArtisticFormatException("Arm angle out of range."); });
            var rest = ar["rest"] is JsonObject ro ? Angles(ro) : [];
            var poses = new Dictionary<string, IReadOnlyDictionary<string, float>>();
            if (ar["poses"] is JsonObject po)
                foreach (var kv in po)
                {
                    if (!SafeId.IsMatch(kv.Key) || poses.Count >= 32) throw new ArtisticFormatException("Invalid arm pose.");
                    poses[kv.Key] = Angles(kv.Value as JsonObject ?? throw new ArtisticFormatException("Invalid arm pose."));
                }
            arms = new ArtisticArmCalibration(rest, poses);
        }

        return new ArtisticRig
        {
            Arms = arms,
            Bones = [.. bones],
            CharacterId = Str(j["characterId"]) is { } cid && SafeId.IsMatch(cid) ? cid : throw new ArtisticFormatException("Invalid character id."),
            StyleId = Str(j["styleId"]) ?? "artistic-2.5d",
            Width = w, Height = h, Parameters = pars,
            Parts = [.. parts.OrderBy(p => p.DrawOrder)],
            Atlas = atlas, AtlasWidth = aw, AtlasHeight = ah,
            Provenance = j["provenance"] as JsonObject is { } pv ? (JsonObject)pv.DeepClone() : null,
        };
    }

    private static int Int(JsonNode? n, int def = 0) { try { return n is null ? def : n.GetValue<int>(); } catch (Exception) { throw new ArtisticFormatException("Expected an integer."); } }
    private static string? Str(JsonNode? n) { try { return n?.GetValue<string>(); } catch (Exception) { throw new ArtisticFormatException("Expected text."); } }
    private static float Num(JsonNode? n, float? def = null)
    {
        if (n is null) return def ?? throw new ArtisticFormatException("A required number is missing.");
        float v; try { v = n.GetValue<float>(); } catch (Exception) { throw new ArtisticFormatException("Expected a number."); }
        if (!float.IsFinite(v)) throw new ArtisticFormatException("Numbers must be finite.");
        return v;
    }
    private static float[] Floats(JsonNode? n) => (n as JsonArray ?? throw new ArtisticFormatException("Expected a number list.")).Select(x => Num(x)).ToArray();
    private static int[] Ints(JsonNode? n) => (n as JsonArray ?? throw new ArtisticFormatException("Expected an index list.")).Select(x => Int(x)).ToArray();
}

/// <summary>Evaluates the rig for a set of parameter values. Allocation-free per frame; not thread-safe (one per render thread).</summary>
public sealed class ArtisticPose
{
    private readonly ArtisticRig _rig;
    private readonly float[] _values;
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    /// <summary>Per part: groups of keys per parameter, sorted by value, each including the implicit zero key at the default.</summary>
    private readonly (int Param, ArtisticKey[] Keys)[][] _groups;
    /// <summary>Deformed vertex positions per part (canvas px), same order as <see cref="ArtisticRig.Parts"/>.</summary>
    public float[][] Positions { get; }
    public float[] Opacity { get; }

    private readonly int[] _boneParam, _boneParent, _partBone;
    private readonly float[] _boneM;   // per bone: a, b, c, d, tx, ty (x' = a x + b y + tx, y' = c x + d y + ty)

    public ArtisticPose(ArtisticRig rig)
    {
        _rig = rig;
        _boneParam = rig.Bones.Select(b => Array.FindIndex(rig.Parameters, p => p.Name == b.Param)).ToArray();
        _boneParent = rig.Bones.Select(b => b.Parent is null ? -1 : Array.FindIndex(rig.Bones, x => x.Id == b.Parent)).ToArray();
        _partBone = rig.Parts.Select(p => p.Bone is null ? -1 : Array.FindIndex(rig.Bones, b => b.Id == p.Bone)).ToArray();
        _boneM = new float[rig.Bones.Length * 6];
        Positions = rig.Parts.Select(p => (float[])p.Vertices.Clone()).ToArray();
        Opacity = rig.Parts.Select(p => p.Opacity).ToArray();
        _values = rig.Parameters.Select(p => p.Default).ToArray();
        for (var i = 0; i < rig.Parameters.Length; i++) _index[rig.Parameters[i].Name] = i;
        _groups = rig.Parts.Select(part => part.Keys.GroupBy(k => k.Param, StringComparer.Ordinal).Select(g =>
        {
            var pi = _index[g.Key]; var def = rig.Parameters[pi].Default;
            var keys = g.Any(k => k.Value == def) ? g.ToArray() : g.Append(new ArtisticKey(g.Key, def, null, 1)).ToArray();
            return (pi, keys.OrderBy(k => k.Value).ToArray());
        }).ToArray()).ToArray();
    }

    /// <summary>Sets a parameter (clamped to its range); unknown names are ignored so hosts can drive any rig.</summary>
    public void Set(string name, float value)
    {
        if (!_index.TryGetValue(name, out var i) || !float.IsFinite(value)) return;
        var p = _rig.Parameters[i]; _values[i] = Math.Clamp(value, p.Min, p.Max);
    }

    public float Get(string name) => _index.TryGetValue(name, out var i) ? _values[i] : 0;

    public void Evaluate()
    {
        for (var pi = 0; pi < _rig.Parts.Length; pi++)
        {
            var part = _rig.Parts[pi]; var pos = Positions[pi];
            Array.Copy(part.Vertices, pos, pos.Length);
            var op = part.Opacity;
            foreach (var (param, keys) in _groups[pi])
            {
                var v = _values[param];
                int hi = 0;
                while (hi < keys.Length && keys[hi].Value < v) hi++;
                ArtisticKey a, b;
                if (hi == 0) a = b = keys[0];
                else if (hi == keys.Length) a = b = keys[^1];
                else { a = keys[hi - 1]; b = keys[hi]; }
                var t = b.Value > a.Value ? (v - a.Value) / (b.Value - a.Value) : 0f;
                var ao = a.Offsets; var bo = b.Offsets;
                if (ao is not null || bo is not null)
                    for (var i = 0; i < pos.Length; i++)
                        pos[i] += (ao is null ? 0 : ao[i]) * (1 - t) + (bo is null ? 0 : bo[i]) * t;
                op *= a.Opacity * (1 - t) + b.Opacity * t;
            }
            Opacity[pi] = Math.Clamp(op, 0, 1);
        }
        if (_rig.Bones.Length == 0) return;
        // skeleton: world transforms, parents first (declared order), then rigid per-part transforms
        for (var bi = 0; bi < _rig.Bones.Length; bi++)
        {
            var bone = _rig.Bones[bi];
            var ang = (_values[_boneParam[bi]] - bone.Rest) * bone.Scale * MathF.PI / 180f;
            float c = MathF.Cos(ang), s = MathF.Sin(ang);
            // local: rotate about the rest pivot
            float la = c, lb = -s, lc = s, ld = c, ltx = bone.PivotX - c * bone.PivotX + s * bone.PivotY, lty = bone.PivotY - s * bone.PivotX - c * bone.PivotY;
            var o = bi * 6; var pp = _boneParent[bi];
            if (pp < 0) { _boneM[o] = la; _boneM[o + 1] = lb; _boneM[o + 2] = lc; _boneM[o + 3] = ld; _boneM[o + 4] = ltx; _boneM[o + 5] = lty; continue; }
            var q = pp * 6; float pa = _boneM[q], pb = _boneM[q + 1], pc = _boneM[q + 2], pd = _boneM[q + 3], ptx = _boneM[q + 4], pty = _boneM[q + 5];
            _boneM[o] = pa * la + pb * lc; _boneM[o + 1] = pa * lb + pb * ld; _boneM[o + 2] = pc * la + pd * lc; _boneM[o + 3] = pc * lb + pd * ld;
            _boneM[o + 4] = pa * ltx + pb * lty + ptx; _boneM[o + 5] = pc * ltx + pd * lty + pty;
        }
        for (var pi = 0; pi < _rig.Parts.Length; pi++)
        {
            var bi = _partBone[pi]; if (bi < 0) continue;
            var o = bi * 6; float a = _boneM[o], b = _boneM[o + 1], c = _boneM[o + 2], d = _boneM[o + 3], tx = _boneM[o + 4], ty = _boneM[o + 5];
            var pos = Positions[pi];
            for (var i = 0; i < pos.Length; i += 2) { float x = pos[i], y = pos[i + 1]; pos[i] = a * x + b * y + tx; pos[i + 1] = c * x + d * y + ty; }
        }
    }
}
