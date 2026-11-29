using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Avatar;

/// <summary>Limits for 3D character files. Imported models are untrusted: everything is bounds-checked before use.</summary>
public sealed record AvatarLimits
{
    public long MaxFileBytes { get; init; } = 96L * 1024 * 1024;
    public int MaxJsonBytes { get; init; } = 16 * 1024 * 1024;
    public int MaxNodes { get; init; } = 2048;
    public int MaxMeshes { get; init; } = 256;
    public int MaxPrimitives { get; init; } = 512;
    public int MaxVerticesTotal { get; init; } = 600_000;
    public int MaxTrianglesTotal { get; init; } = 600_000;
    public int MaxMorphTargetsPerPrimitive { get; init; } = 256;
    public int MaxJointsPerSkin { get; init; } = 256;
    public int MaxImages { get; init; } = 64;
    public int MaxImageBytes { get; init; } = 24 * 1024 * 1024;
    public int MaxMaterials { get; init; } = 128;
    public int MaxSpringJoints { get; init; } = 1024;
    public static AvatarLimits Default { get; } = new();
}

public sealed class AvatarFormatException(string message) : Exception(message);

/// <summary>Binary glTF 2.0 container: JSON + one embedded binary chunk. External files and URLs are refused.</summary>
public sealed class Glb
{
    public JsonObject Json { get; }
    public ReadOnlyMemory<byte> Bin { get; }
    private readonly AvatarLimits _limits;

    private Glb(JsonObject json, ReadOnlyMemory<byte> bin, AvatarLimits limits) { Json = json; Bin = bin; _limits = limits; }

    public static Glb Parse(ReadOnlyMemory<byte> data, AvatarLimits? limits = null)
    {
        limits ??= AvatarLimits.Default;
        var b = data.Span;
        if (b.Length > limits.MaxFileBytes) throw new AvatarFormatException($"The file is too large ({b.Length / 1048576} MB; the limit is {limits.MaxFileBytes / 1048576} MB).");
        if (b.Length < 20 || b[0] != (byte)'g' || b[1] != (byte)'l' || b[2] != (byte)'T' || b[3] != (byte)'F') throw new AvatarFormatException("This isn't a binary glTF/VRM file.");
        var version = BitConverter.ToUInt32(b[4..8]);
        if (version != 2) throw new AvatarFormatException($"glTF version {version} isn't supported (only 2).");
        var total = BitConverter.ToUInt32(b[8..12]);
        if (total > b.Length) throw new AvatarFormatException("The file is truncated.");
        var jsonLen = BitConverter.ToUInt32(b[12..16]);
        if (BitConverter.ToUInt32(b[16..20]) != 0x4E4F534A) throw new AvatarFormatException("The first chunk must be JSON.");
        if (jsonLen > limits.MaxJsonBytes || 20 + (long)jsonLen > b.Length) throw new AvatarFormatException("The JSON part is too large or truncated.");
        JsonObject json;
        try { json = JsonNode.Parse(Encoding.UTF8.GetString(b.Slice(20, (int)jsonLen)), documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject ?? throw new AvatarFormatException("Empty JSON."); }
        catch (JsonException ex) { throw new AvatarFormatException("The JSON part is invalid: " + ex.Message); }
        ReadOnlyMemory<byte> bin = ReadOnlyMemory<byte>.Empty;
        var off = 20 + (int)jsonLen;
        off = (off + 3) & ~3;
        if (off + 8 <= b.Length)
        {
            var binLen = BitConverter.ToUInt32(b.Slice(off, 4));
            if (BitConverter.ToUInt32(b.Slice(off + 4, 4)) == 0x004E4942)
            {
                if (off + 8 + (long)binLen > b.Length) throw new AvatarFormatException("The binary part is truncated.");
                bin = data.Slice(off + 8, (int)binLen);
            }
        }
        foreach (var buf in json["buffers"] as JsonArray ?? [])
            if (buf?["uri"] is not null) throw new AvatarFormatException("The model refers to external files or web addresses, which isn't allowed. Use a self-contained .glb or .vrm.");
        foreach (var img in json["images"] as JsonArray ?? [])
            if (img?["uri"] is not null) throw new AvatarFormatException("The model refers to external image files or web addresses, which isn't allowed.");
        return new Glb(json, bin, limits);
    }

    public static int Int(JsonNode? n, int fallback = -1) => n is null ? fallback : n.GetValue<int>();
    public static float Float(JsonNode? n, float fallback) => n is null ? fallback : (float)n.GetValue<double>();
    public static float[] Floats(JsonNode? n, params float[] fallback) => n is JsonArray a ? [.. System.Linq.Enumerable.Select(a, x => (float)x!.GetValue<double>())] : fallback;

    public JsonArray Array(string name) => Json[name] as JsonArray ?? [];

    public ReadOnlySpan<byte> View(int index)
    {
        var views = Array("bufferViews");
        if ((uint)index >= views.Count) throw new AvatarFormatException($"bufferView {index} doesn't exist.");
        var v = views[index]!;
        long o = Int(v["byteOffset"], 0), len = Int(v["byteLength"]);
        if (Int(v["buffer"], 0) != 0 || o < 0 || len < 0 || o + len > Bin.Length) throw new AvatarFormatException($"bufferView {index} is out of range.");
        return Bin.Span.Slice((int)o, (int)len);
    }

    private static int Components(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => throw new AvatarFormatException($"Accessor type {type} isn't supported.") };
    private static int Size(int ct) => ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new AvatarFormatException($"Component type {ct} isn't supported.") };

    public int Count(int accessor) => Int(Array("accessors")[accessor]?["count"], 0);

    /// <summary>Reads any accessor as floats (normalized integers are scaled, others converted), sparse included.</summary>
    public float[] Floats(int accessor, out int components)
    {
        var accs = Array("accessors");
        if ((uint)accessor >= accs.Count) throw new AvatarFormatException($"accessor {accessor} doesn't exist.");
        var a = accs[accessor]!;
        var ct = Int(a["componentType"]); components = Components(a["type"]!.GetValue<string>());
        var count = Int(a["count"], 0); var size = Size(ct); var norm = a["normalized"]?.GetValue<bool>() == true;
        if (count < 0 || (long)count * components > 50_000_000) throw new AvatarFormatException("An accessor is too large.");
        var result = new float[count * components];
        if (a["bufferView"] is not null)
        {
            var view = View(Int(a["bufferView"]));
            var bv = Array("bufferViews")[Int(a["bufferView"])]!;
            var stride = Int(bv["byteStride"], 0); var elem = size * components; if (stride == 0) stride = elem;
            var off = Int(a["byteOffset"], 0);
            if (count > 0 && (long)off + (long)stride * (count - 1) + elem > view.Length) throw new AvatarFormatException($"accessor {accessor} reads past its buffer.");
            for (var i = 0; i < count; i++)
                for (var c = 0; c < components; c++)
                    result[i * components + c] = Read(view, off + i * stride + c * size, ct, norm);
        }
        if (a["sparse"] is JsonObject sp)
        {
            var n = Int(sp["count"], 0);
            var idx = sp["indices"]!; var vals = sp["values"]!;
            var iv = View(Int(idx["bufferView"])); var ict = Int(idx["componentType"]); var ioff = Int(idx["byteOffset"], 0);
            var vv = View(Int(vals["bufferView"])); var voff = Int(vals["byteOffset"], 0);
            if ((long)ioff + (long)n * Size(ict) > iv.Length || (long)voff + (long)n * components * size > vv.Length) throw new AvatarFormatException("A sparse accessor reads past its buffer.");
            for (var k = 0; k < n; k++)
            {
                var target = (int)Read(iv, ioff + k * Size(ict), ict, false);
                if ((uint)target >= count) throw new AvatarFormatException("A sparse index is out of range.");
                for (var c = 0; c < components; c++) result[target * components + c] = Read(vv, voff + (k * components + c) * size, ct, norm);
            }
        }
        return result;
    }

    public int[] Ints(int accessor)
    {
        var f = Floats(accessor, out _);
        var r = new int[f.Length];
        for (var i = 0; i < f.Length; i++) r[i] = (int)f[i];
        return r;
    }

    /// <summary>Unsigned integer indices, read exactly (no float rounding above 2^24).</summary>
    public uint[] Indices(int accessor)
    {
        var a = Array("accessors")[accessor]!;
        var ct = Int(a["componentType"]); var count = Int(a["count"], 0);
        var view = View(Int(a["bufferView"])); var off = Int(a["byteOffset"], 0); var size = Size(ct);
        if ((long)off + (long)count * size > view.Length) throw new AvatarFormatException("Indices read past their buffer.");
        var r = new uint[count];
        for (var i = 0; i < count; i++)
            r[i] = ct switch { 5121 => view[off + i], 5123 => BitConverter.ToUInt16(view.Slice(off + i * 2, 2)), 5125 => BitConverter.ToUInt32(view.Slice(off + i * 4, 4)), _ => throw new AvatarFormatException("Index type isn't supported.") };
        return r;
    }

    private static float Read(ReadOnlySpan<byte> s, int o, int ct, bool norm) => ct switch
    {
        5126 => BitConverter.ToSingle(s.Slice(o, 4)),
        5121 => norm ? s[o] / 255f : s[o],
        5120 => norm ? Math.Max((sbyte)s[o] / 127f, -1) : (sbyte)s[o],
        5123 => norm ? BitConverter.ToUInt16(s.Slice(o, 2)) / 65535f : BitConverter.ToUInt16(s.Slice(o, 2)),
        5122 => norm ? Math.Max(BitConverter.ToInt16(s.Slice(o, 2)) / 32767f, -1) : BitConverter.ToInt16(s.Slice(o, 2)),
        5125 => BitConverter.ToUInt32(s.Slice(o, 4)),
        _ => 0,
    };

    public static Matrix4x4 Mat(float[] m, int i) => new(m[i], m[i + 1], m[i + 2], m[i + 3], m[i + 4], m[i + 5], m[i + 6], m[i + 7], m[i + 8], m[i + 9], m[i + 10], m[i + 11], m[i + 12], m[i + 13], m[i + 14], m[i + 15]);
}
