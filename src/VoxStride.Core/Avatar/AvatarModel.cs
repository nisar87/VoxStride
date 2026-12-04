using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Avatar;

public sealed record AvatarNode(int Index, string Name, int Parent, int[] Children, Vector3 Translation, Quaternion Rotation, Vector3 Scale, int Mesh, int Skin);

public sealed record AvatarSkin(int[] Joints, Matrix4x4[] InverseBind);

/// <summary>One drawable part. Positions and normals are in the mesh's bind space.</summary>
public sealed class AvatarPrimitive
{
    public required int Node { get; init; }
    public required int Skin { get; init; }            // -1 = rigid (follows Node)
    public required int Material { get; init; }
    public required float[] Positions { get; init; }   // xyz
    public required float[] Normals { get; init; }
    public required float[] UVs { get; init; }
    public required uint[] Indices { get; init; }
    public float[]? Joints { get; init; }              // 4 per vertex (indices into the skin's joint list)
    public float[]? Weights { get; init; }
    public required MorphTarget[] Targets { get; init; }
    public int VertexCount => Positions.Length / 3;
}

public sealed record MorphTarget(float[] Positions, float[]? Normals, string? Name);

public enum AlphaMode { Opaque, Mask, Blend }

/// <summary>Material parameters, MToon (VRM toon shading) where present, otherwise from glTF PBR.</summary>
public sealed record AvatarMaterial(
    string Name, int BaseTexture, Vector4 BaseColor, AlphaMode Alpha, float AlphaCutoff, bool DoubleSided,
    Vector3 ShadeColor, int ShadeTexture, float ShadingShift, float ShadingToony,
    float OutlineWidth, Vector3 OutlineColor, Vector3 RimColor, float RimPower, Vector3 Emissive, int EmissiveTexture, int NormalTexture,
    bool IsMToon, int RenderQueueOffset, bool Unlit)
{
    /// <summary>glTF metallic factor (spec default 1 when the material declares PBR values).</summary>
    public float Metallic { get; init; }
    /// <summary>glTF roughness factor.</summary>
    public float Roughness { get; init; } = 1;
    /// <summary>True for plain glTF PBR materials (not MToon, not unlit): drawn with the stylised PBR-lite path.</summary>
    public bool HasPbr { get; init; }
    /// <summary>Optional shading role from <c>extras.voxstride.shading</c>: "skin", "eye" or "hair" (empty = generic).</summary>
    public string Shading { get; init; } = "";
    /// <summary>glTF normalTexture.scale.</summary>
    public float NormalScale { get; init; } = 1;
}

public sealed record MorphBind(int Node, int Index, float Weight);

/// <summary>VRM 1.0 materialColorBind: at weight w the material value moves from its own value towards <see cref="Target"/>.
/// Type is "color", "emissionColor", "shadeColor", "rimColor", "outlineColor" or "matcapColor".</summary>
public sealed record MaterialColorBind(int Material, string Type, Vector4 Target);

/// <summary>VRM 1.0 textureTransformBind: UV scale/offset of a material at full weight (used for sprite-sheet faces).</summary>
public sealed record TextureTransformBind(int Material, Vector2 Scale, Vector2 Offset);

public sealed record AvatarExpression(string Name, MorphBind[] Binds, bool IsBinary, string OverrideBlink, string OverrideLookAt, string OverrideMouth)
{
    public MaterialColorBind[] ColorBinds { get; init; } = [];
    public TextureTransformBind[] TextureBinds { get; init; } = [];
}

public sealed record SpringCollider(int Node, Vector3 Offset, float Radius, Vector3? Tail);

public sealed record SpringJoint(int Node, float HitRadius, float Stiffness, float GravityPower, Vector3 GravityDir, float DragForce);

public sealed record SpringChain(string Name, SpringJoint[] Joints, int[] Colliders, int Center);

public enum ConstraintKind { Roll, Aim, Rotation }

public sealed record NodeConstraint(int Node, ConstraintKind Kind, int Source, float Weight, Vector3 Axis);

public sealed record LookAtSettings(string Type, Vector3 OffsetFromHead, float HorizontalInnerMax, float HorizontalInnerScale, float HorizontalOuterMax, float HorizontalOuterScale, float VerticalDownMax, float VerticalDownScale, float VerticalUpMax, float VerticalUpScale);

public sealed record AvatarMeta(string Name, string[] Authors, string? Copyright, string? LicenseUrl, bool AllowRedistribution, string Modification, string CommercialUsage, string CreditNotation, string? Version);

public sealed record AvatarImage(int Index, string Mime, byte[] Data, string? Name);

/// <summary>A rigged character loaded from a VRM 1.0 file: skeleton, meshes, morphs, materials, expressions, springs and constraints.</summary>
public sealed class AvatarModel
{
    public required AvatarNode[] Nodes { get; init; }
    public required AvatarSkin[] Skins { get; init; }
    public required AvatarPrimitive[] Primitives { get; init; }
    public required AvatarMaterial[] Materials { get; init; }
    public required int[] TextureSource { get; init; }       // texture index -> image index
    public required AvatarImage[] Images { get; init; }
    public required Dictionary<string, int> Humanoid { get; init; }   // VRM humanoid bone name -> node
    public required Dictionary<string, AvatarExpression> Expressions { get; init; }
    public required SpringChain[] Springs { get; init; }
    public required SpringCollider[] Colliders { get; init; }
    public required NodeConstraint[] Constraints { get; init; }
    public LookAtSettings? LookAt { get; init; }
    public required AvatarMeta Meta { get; init; }
    public required string Format { get; init; }
    public required List<string> Warnings { get; init; }

    /// <summary>Materials used only by the eyes' glowing parts (own copies, see <see cref="SplitEyeLights"/>): the "mic muted"
    /// red is shown on these alone (owner 2026-12-04: "just red eyes"). Empty for a model without glowing eye meshes.</summary>
    public int[] EyeMaterials { get; init; } = [];

    /// <summary>
    /// Gives the glowing parts of the eye meshes (nodes named like "left luminous eye") their own copies of the materials
    /// they share with other parts, so a status colour can light the eyes without touching accents. Expression bindings on
    /// a shared material are copied to its eye copy, so the eyes still change with expressions exactly as before.
    /// </summary>
    internal static (AvatarPrimitive[] Prims, AvatarMaterial[] Mats, int[] EyeMats, Dictionary<string, AvatarExpression> Exprs) SplitEyeLights(
        AvatarNode[] nodes, IReadOnlyList<AvatarPrimitive> prims, AvatarMaterial[] mats, Dictionary<string, AvatarExpression> exprs)
    {
        static bool Glows(AvatarMaterial m) => MathF.Max(m.Emissive.X, MathF.Max(m.Emissive.Y, m.Emissive.Z)) > 0.05f;
        static bool IsEye(string n) => System.Text.RegularExpressions.Regex.IsMatch(n, @"\beyes?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && !n.Contains("brow", StringComparison.OrdinalIgnoreCase) && !n.Contains("lash", StringComparison.OrdinalIgnoreCase);
        var list = mats.ToList();
        var copyOf = new Dictionary<int, int>();
        var outPrims = new AvatarPrimitive[prims.Count];
        for (var i = 0; i < prims.Count; i++)
        {
            var p = prims[i];
            if ((uint)p.Node < (uint)nodes.Length && IsEye(nodes[p.Node].Name) && (uint)p.Material < (uint)mats.Length && Glows(mats[p.Material]))
            {
                if (!copyOf.TryGetValue(p.Material, out var c)) { c = list.Count; list.Add(mats[p.Material] with { Name = mats[p.Material].Name + " (eye)" }); copyOf[p.Material] = c; }
                outPrims[i] = new AvatarPrimitive { Node = p.Node, Skin = p.Skin, Material = c, Positions = p.Positions, Normals = p.Normals, UVs = p.UVs, Indices = p.Indices, Joints = p.Joints, Weights = p.Weights, Targets = p.Targets };
            }
            else outPrims[i] = p;
        }
        if (copyOf.Count == 0) return (outPrims, mats, [], exprs);
        var outExprs = exprs.ToDictionary(kv => kv.Key, kv => kv.Value with
        {
            ColorBinds = [.. kv.Value.ColorBinds, .. kv.Value.ColorBinds.Where(b => copyOf.ContainsKey(b.Material)).Select(b => b with { Material = copyOf[b.Material] })],
            TextureBinds = [.. kv.Value.TextureBinds, .. kv.Value.TextureBinds.Where(b => copyOf.ContainsKey(b.Material)).Select(b => b with { Material = copyOf[b.Material] })],
        }, exprs.Comparer);
        return (outPrims, [.. list], [.. copyOf.Values.Order()], outExprs);
    }

    public int Bone(string name) => Humanoid.TryGetValue(name, out var n) ? n : -1;
    public int TriangleCount => Primitives.Sum(p => p.Indices.Length / 3);
    public int VertexCount => Primitives.Sum(p => p.VertexCount);

    public static readonly string[] RequiredBones = ["hips", "spine", "chest", "neck", "head", "leftUpperArm", "leftLowerArm", "leftHand", "rightUpperArm", "rightLowerArm", "rightHand", "leftUpperLeg", "leftLowerLeg", "leftFoot", "rightUpperLeg", "rightLowerLeg", "rightFoot"];

    public static AvatarModel Load(ReadOnlyMemory<byte> data, AvatarLimits? limits = null)
    {
        limits ??= AvatarLimits.Default;
        var g = Glb.Parse(data, limits);
        var j = g.Json;
        var warnings = new List<string>();
        var ext = j["extensions"] as JsonObject;
        var converted = Vrm0Converter.IsVrm0(j);
        if (converted) Vrm0Converter.Convert(j, warnings);       // VRM 0.x → VRM 1.0 runtime form, then validated like any 1.0 model
        var vrm = ext?["VRMC_vrm"] as JsonObject;
        if (vrm is null)
        {
            throw new AvatarFormatException("This model has no humanoid rig (VRM 1.0 'VRMC_vrm'), so it can't be animated. Export it as a VRM 1.0 avatar.");
        }

        // ---- nodes ----
        var jn = g.Array("nodes");
        if (jn.Count == 0 || jn.Count > limits.MaxNodes) throw new AvatarFormatException($"The model has {jn.Count} nodes (allowed 1 to {limits.MaxNodes}).");
        var parent = Enumerable.Repeat(-1, jn.Count).ToArray();
        var nodes = new AvatarNode[jn.Count];
        for (var i = 0; i < jn.Count; i++)
        {
            var n = jn[i]!;
            var kids = (n["children"] as JsonArray)?.Select(c => c!.GetValue<int>()).ToArray() ?? [];
            foreach (var c in kids)
            {
                if ((uint)c >= jn.Count || c == i || parent[c] != -1) throw new AvatarFormatException("The node hierarchy is invalid.");
                parent[c] = i;
            }
            Vector3 t = Vector3.Zero, s = Vector3.One; var r = Quaternion.Identity;
            if (n["matrix"] is JsonArray ma)
            {
                var m = Glb.Mat([.. ma.Select(x => (float)x!.GetValue<double>())], 0);
                if (!Matrix4x4.Decompose(m, out s, out r, out t)) throw new AvatarFormatException($"Node {i} has a matrix that can't be decomposed.");
            }
            else
            {
                var tt = Glb.Floats(n["translation"], 0, 0, 0); var rr = Glb.Floats(n["rotation"], 0, 0, 0, 1); var ss = Glb.Floats(n["scale"], 1, 1, 1);
                t = new(tt[0], tt[1], tt[2]); r = Quaternion.Normalize(new(rr[0], rr[1], rr[2], rr[3])); s = new(ss[0], ss[1], ss[2]);
            }
            nodes[i] = new AvatarNode(i, n["name"]?.GetValue<string>() ?? $"node{i}", -1, kids, t, r, s, Glb.Int(n["mesh"]), Glb.Int(n["skin"]));
        }
        for (var i = 0; i < nodes.Length; i++) nodes[i] = nodes[i] with { Parent = parent[i] };
        // cycles: every node must reach a root
        for (var i = 0; i < nodes.Length; i++) { var k = i; var steps = 0; while (parent[k] >= 0) { k = parent[k]; if (++steps > nodes.Length) throw new AvatarFormatException("The node hierarchy has a loop."); } }

        // ---- skins ----
        var skins = g.Array("skins").Select((s, si) =>
        {
            var joints = (s!["joints"] as JsonArray)!.Select(x => x!.GetValue<int>()).ToArray();
            if (joints.Length == 0 || joints.Length > limits.MaxJointsPerSkin || joints.Any(x => (uint)x >= nodes.Length)) throw new AvatarFormatException($"Skin {si} has an invalid joint list.");
            Matrix4x4[] ibm;
            if (s["inverseBindMatrices"] is not null)
            {
                var f = g.Floats(Glb.Int(s["inverseBindMatrices"]), out var comps);
                if (comps != 16 || f.Length / 16 != joints.Length) throw new AvatarFormatException($"Skin {si} has the wrong number of bind matrices.");
                ibm = [.. Enumerable.Range(0, joints.Length).Select(k => Glb.Mat(f, k * 16))];
            }
            else ibm = [.. Enumerable.Repeat(Matrix4x4.Identity, joints.Length)];
            return new AvatarSkin(joints, ibm);
        }).ToArray();

        // ---- meshes ----
        var meshes = g.Array("meshes");
        if (meshes.Count > limits.MaxMeshes) throw new AvatarFormatException("The model has too many meshes.");
        var prims = new List<AvatarPrimitive>(); long verts = 0, tris = 0;
        var materialsCount = g.Array("materials").Count;
        foreach (var node in nodes.Where(n => n.Mesh >= 0))
        {
            if (node.Mesh >= meshes.Count) throw new AvatarFormatException($"Node {node.Name} refers to a missing mesh.");
            var mesh = meshes[node.Mesh]!;
            var targetNames = (mesh["extras"]?["targetNames"] as JsonArray)?.Select(x => x?.GetValue<string>()).ToArray();
            foreach (var p in mesh["primitives"] as JsonArray ?? [])
            {
                if (Glb.Int(p!["mode"], 4) != 4) { warnings.Add($"{node.Name}: a non-triangle part was skipped."); continue; }
                var attr = p["attributes"]!;
                if (attr["POSITION"] is null) continue;
                var pos = g.Floats(Glb.Int(attr["POSITION"]), out var pc); if (pc != 3) throw new AvatarFormatException("Positions must be 3D.");
                var vc = pos.Length / 3;
                var nrm = attr["NORMAL"] is null ? FlatNormals(pos) : g.Floats(Glb.Int(attr["NORMAL"]), out _);
                var uv = attr["TEXCOORD_0"] is null ? new float[vc * 2] : g.Floats(Glb.Int(attr["TEXCOORD_0"]), out _);
                var idx = p["indices"] is null ? [.. Enumerable.Range(0, vc).Select(x => (uint)x)] : g.Indices(Glb.Int(p["indices"]));
                if (idx.Any(x => x >= vc)) throw new AvatarFormatException($"{node.Name}: a triangle uses a missing vertex.");
                if (nrm.Length != vc * 3 || uv.Length != vc * 2) throw new AvatarFormatException($"{node.Name}: attribute sizes don't match.");
                float[]? joints = null, weights = null;
                if (attr["JOINTS_0"] is not null && attr["WEIGHTS_0"] is not null)
                {
                    if (node.Skin < 0 || node.Skin >= skins.Length) throw new AvatarFormatException($"{node.Name} has bone weights but no skin.");
                    joints = g.Floats(Glb.Int(attr["JOINTS_0"]), out _); weights = g.Floats(Glb.Int(attr["WEIGHTS_0"]), out _);
                    var jc = skins[node.Skin].Joints.Length;
                    if (joints.Length != vc * 4 || weights.Length != vc * 4 || joints.Any(x => x < 0 || x >= jc)) throw new AvatarFormatException($"{node.Name}: bone weights are invalid.");
                    for (var v = 0; v < vc; v++)
                    {
                        var sum = weights[v * 4] + weights[v * 4 + 1] + weights[v * 4 + 2] + weights[v * 4 + 3];
                        if (sum <= 1e-6f) { weights[v * 4] = 1; continue; }
                        for (var k = 0; k < 4; k++) weights[v * 4 + k] /= sum;
                    }
                }
                var tl = p["targets"] as JsonArray ?? [];
                if (tl.Count > limits.MaxMorphTargetsPerPrimitive) throw new AvatarFormatException($"{node.Name} has too many face shapes ({tl.Count}).");
                var targets = tl.Select((t, ti) =>
                {
                    var tp = t!["POSITION"] is null ? new float[vc * 3] : g.Floats(Glb.Int(t["POSITION"]), out _);
                    var tn = t["NORMAL"] is null ? null : g.Floats(Glb.Int(t["NORMAL"]), out _);
                    if (tp.Length != vc * 3 || (tn is not null && tn.Length != vc * 3)) throw new AvatarFormatException($"{node.Name}: a face shape has the wrong size.");
                    return new MorphTarget(tp, tn, targetNames is not null && ti < targetNames.Length ? targetNames[ti] : null);
                }).ToArray();
                var mat = Glb.Int(p["material"], -1);
                if (mat >= materialsCount) throw new AvatarFormatException($"{node.Name} uses a missing material.");
                verts += vc; tris += idx.Length / 3;
                if (verts > limits.MaxVerticesTotal || tris > limits.MaxTrianglesTotal) throw new AvatarFormatException($"The model is too detailed (more than {limits.MaxTrianglesTotal:N0} triangles or {limits.MaxVerticesTotal:N0} vertices).");
                if (prims.Count >= limits.MaxPrimitives) throw new AvatarFormatException("The model has too many parts.");
                prims.Add(new AvatarPrimitive { Node = node.Index, Skin = joints is null ? -1 : node.Skin, Material = mat, Positions = pos, Normals = nrm, UVs = uv, Indices = idx, Joints = joints, Weights = weights, Targets = targets });
            }
        }
        if (prims.Count == 0) throw new AvatarFormatException("The model has nothing to draw.");

        // ---- textures, images, materials ----
        var images = g.Array("images");
        if (images.Count > limits.MaxImages) throw new AvatarFormatException("The model has too many images.");
        var imgs = images.Select((im, ii) =>
        {
            var mime = im!["mimeType"]?.GetValue<string>() ?? "";
            if (mime is not ("image/png" or "image/jpeg")) throw new AvatarFormatException($"Image {ii} is {mime}; only PNG and JPEG are supported.");
            var bytes = g.View(Glb.Int(im["bufferView"])).ToArray();
            if (bytes.Length > limits.MaxImageBytes) throw new AvatarFormatException($"Image {ii} is too large.");
            if (!ImageHeader.TryGetSize(bytes, out var w, out var h) || w <= 0 || h <= 0 || w > 4096 || h > 4096) throw new AvatarFormatException($"Image {ii} is damaged or larger than 4096×4096.");
            return new AvatarImage(ii, mime, bytes, im["name"]?.GetValue<string>());
        }).ToArray();
        var texSrc = g.Array("textures").Select(t => { var s = Glb.Int(t!["source"]); if (s >= imgs.Length) throw new AvatarFormatException("A texture uses a missing image."); return s; }).ToArray();
        int Tex(JsonNode? n) { var ti = Glb.Int(n?["index"]); if (ti >= texSrc.Length) throw new AvatarFormatException("A material uses a missing texture."); return ti; }
        var jm = g.Array("materials");
        if (jm.Count > limits.MaxMaterials) throw new AvatarFormatException("The model has too many materials.");
        var mats = jm.Select(m =>
        {
            var pbr = m!["pbrMetallicRoughness"];
            var bc = Glb.Floats(pbr?["baseColorFactor"], 1, 1, 1, 1);
            var mt = m["extensions"]?["VRMC_materials_mtoon"];
            var unlit = m["extensions"]?["KHR_materials_unlit"] is not null;
            var alpha = (m["alphaMode"]?.GetValue<string>()) switch { "MASK" => AlphaMode.Mask, "BLEND" => AlphaMode.Blend, _ => AlphaMode.Opaque };
            var sc = Glb.Floats(mt?["shadeColorFactor"], 1, 1, 1); var oc = Glb.Floats(mt?["outlineColorFactor"], 0, 0, 0);
            var rc = Glb.Floats(mt?["parametricRimColorFactor"], 0, 0, 0); var em = Glb.Floats(m["emissiveFactor"], 0, 0, 0);
            var emStrength = Glb.Float(m["extensions"]?["KHR_materials_emissive_strength"]?["emissiveStrength"], 1);
            var ow = mt?["outlineWidthMode"]?.GetValue<string>() == "worldCoordinates" ? Glb.Float(mt?["outlineWidthFactor"], 0) : 0;
            return new AvatarMaterial(m["name"]?.GetValue<string>() ?? "", Tex(pbr?["baseColorTexture"]), new(bc[0], bc[1], bc[2], bc[3]), alpha, Glb.Float(m["alphaCutoff"], 0.5f), m["doubleSided"]?.GetValue<bool>() == true,
                new(sc[0], sc[1], sc[2]), Tex(mt?["shadeMultiplyTexture"]), Glb.Float(mt?["shadingShiftFactor"], 0), Glb.Float(mt?["shadingToonyFactor"], 0.9f),
                ow, new(oc[0], oc[1], oc[2]), new(rc[0], rc[1], rc[2]), Glb.Float(mt?["parametricRimFresnelPowerFactor"], 5), new Vector3(em[0], em[1], em[2]) * emStrength, Tex(m["emissiveTexture"]), Tex(m["normalTexture"]),
                mt is not null, Glb.Int(mt?["renderQueueOffsetNumber"], 0), unlit && mt is null)
            {
                Metallic = Math.Clamp(Glb.Float(pbr?["metallicFactor"], 1), 0, 1),
                Roughness = Math.Clamp(Glb.Float(pbr?["roughnessFactor"], 1), 0.03f, 1),
                HasPbr = pbr is not null && mt is null && !unlit,
                Shading = (m["extras"]?["voxstride"]?["shading"]?.GetValue<string>() ?? "") is "skin" or "eye" or "hair" ? m["extras"]!["voxstride"]!["shading"]!.GetValue<string>() : "",
                NormalScale = Math.Clamp(Glb.Float(m["normalTexture"]?["scale"], 1), 0, 4),
            };
        }).ToArray();

        // ---- humanoid ----
        var humanoid = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, b) in vrm["humanoid"]?["humanBones"] as JsonObject ?? [])
        {
            var n = Glb.Int(b?["node"]);
            if ((uint)n >= nodes.Length) throw new AvatarFormatException($"Humanoid bone {name} points to a missing node.");
            humanoid[name] = n;
        }
        var missing = RequiredBones.Where(b => !humanoid.ContainsKey(b)).ToArray();
        if (missing.Length > 0) throw new AvatarFormatException("The humanoid rig is incomplete; missing: " + string.Join(", ", missing) + ".");

        // ---- expressions ----
        var exprs = new Dictionary<string, AvatarExpression>(StringComparer.Ordinal);
        foreach (var group in new[] { "preset", "custom" })
            foreach (var (name, e) in vrm["expressions"]?[group] as JsonObject ?? [])
            {
                var binds = (e?["morphTargetBinds"] as JsonArray ?? []).Select(b => new MorphBind(Glb.Int(b!["node"]), Glb.Int(b["index"]), Glb.Float(b["weight"], 1))).ToArray();
                foreach (var b in binds)
                    if ((uint)b.Node >= nodes.Length || !prims.Any(p => p.Node == b.Node && b.Index < p.Targets.Length)) throw new AvatarFormatException($"Expression {name} uses a missing face shape.");
                int Mat(JsonNode? b) { var mi = Glb.Int(b?["material"]); if ((uint)mi >= mats.Length) throw new AvatarFormatException($"Expression {name} changes a missing material."); return mi; }
                var colors = (e?["materialColorBinds"] as JsonArray ?? []).Select(b =>
                {
                    var v = Glb.Floats(b!["targetValue"], 0, 0, 0, 1);
                    if (v.Length < 3 || v.Any(x => !float.IsFinite(x))) throw new AvatarFormatException($"Expression {name} has an invalid colour change.");
                    return new MaterialColorBind(Mat(b), b["type"]?.GetValue<string>() ?? "", new Vector4(v[0], v[1], v[2], v.Length > 3 ? v[3] : 1));
                }).ToArray();
                var uvs = (e?["textureTransformBinds"] as JsonArray ?? []).Select(b =>
                {
                    var s = Glb.Floats(b!["scale"], 1, 1); var o = Glb.Floats(b["offset"], 0, 0);
                    if (s.Length < 2 || o.Length < 2 || s.Concat(o).Any(x => !float.IsFinite(x))) throw new AvatarFormatException($"Expression {name} has an invalid texture change.");
                    return new TextureTransformBind(Mat(b), new Vector2(s[0], s[1]), new Vector2(o[0], o[1]));
                }).ToArray();
                if (colors.Any(c => c.Type == "matcapColor")) warnings.Add($"Expression {name}: matcap colour changes aren't shown (this renderer has no matcap).");
                exprs[name] = new AvatarExpression(name, binds, e?["isBinary"]?.GetValue<bool>() == true, e?["overrideBlink"]?.GetValue<string>() ?? "none", e?["overrideLookAt"]?.GetValue<string>() ?? "none", e?["overrideMouth"]?.GetValue<string>() ?? "none")
                { ColorBinds = colors, TextureBinds = uvs };
            }

        // ---- look-at ----
        LookAtSettings? lookAt = null;
        if (vrm["lookAt"] is JsonObject la)
        {
            var off = Glb.Floats(la["offsetFromHeadBone"], 0, 0.06f, 0);
            (float, float) Range(string k) => (Glb.Float(la[k]?["inputMaxValue"], 90), Glb.Float(la[k]?["outputScale"], 10));
            var (hiM, hiS) = Range("rangeMapHorizontalInner"); var (hoM, hoS) = Range("rangeMapHorizontalOuter"); var (vdM, vdS) = Range("rangeMapVerticalDown"); var (vuM, vuS) = Range("rangeMapVerticalUp");
            lookAt = new LookAtSettings(la["type"]?.GetValue<string>() ?? "bone", new(off[0], off[1], off[2]), hiM, hiS, hoM, hoS, vdM, vdS, vuM, vuS);
        }

        // ---- spring bones ----
        var sb = ext?["VRMC_springBone"];
        var colliders = (sb?["colliders"] as JsonArray ?? []).Select(c =>
        {
            var n = Glb.Int(c!["node"]); if ((uint)n >= nodes.Length) throw new AvatarFormatException("A spring collider points to a missing node.");
            var shape = c["shape"];
            if (shape?["sphere"] is JsonObject sp) { var o = Glb.Floats(sp["offset"], 0, 0, 0); return new SpringCollider(n, new(o[0], o[1], o[2]), Glb.Float(sp["radius"], 0), null); }
            if (shape?["capsule"] is JsonObject cp) { var o = Glb.Floats(cp["offset"], 0, 0, 0); var t = Glb.Floats(cp["tail"], 0, 0, 0); return new SpringCollider(n, new(o[0], o[1], o[2]), Glb.Float(cp["radius"], 0), new(t[0], t[1], t[2])); }
            return new SpringCollider(n, Vector3.Zero, 0, null);
        }).ToArray();
        var groups = (sb?["colliderGroups"] as JsonArray ?? []).Select(cg => (cg!["colliders"] as JsonArray ?? []).Select(x => x!.GetValue<int>()).Where(x => (uint)x < colliders.Length).ToArray()).ToArray();
        var springJoints = 0;
        var springs = (sb?["springs"] as JsonArray ?? []).Select(s =>
        {
            var js = (s!["joints"] as JsonArray ?? []).Select(jj =>
            {
                var n = Glb.Int(jj!["node"]); if ((uint)n >= nodes.Length) throw new AvatarFormatException("A spring joint points to a missing node.");
                var gd = Glb.Floats(jj["gravityDir"], 0, -1, 0);
                return new SpringJoint(n, Glb.Float(jj["hitRadius"], 0), Glb.Float(jj["stiffness"], 1), Glb.Float(jj["gravityPower"], 0), new(gd[0], gd[1], gd[2]), Glb.Float(jj["dragForce"], 0.5f));
            }).ToArray();
            springJoints += js.Length;
            var cols = (s["colliderGroups"] as JsonArray ?? []).SelectMany(x => { var gi = x!.GetValue<int>(); return (uint)gi < groups.Length ? groups[gi] : []; }).Distinct().ToArray();
            return new SpringChain(s["name"]?.GetValue<string>() ?? "", js, cols, Glb.Int(s["center"]));
        }).ToArray();
        if (springJoints > limits.MaxSpringJoints) throw new AvatarFormatException("The model has too many spring bones.");

        // ---- constraints ----
        var constraints = new List<NodeConstraint>();
        for (var i = 0; i < jn.Count; i++)
        {
            var c = jn[i]!["extensions"]?["VRMC_node_constraint"]?["constraint"];
            if (c is null) continue;
            if (c["roll"] is JsonObject roll) constraints.Add(new NodeConstraint(i, ConstraintKind.Roll, Glb.Int(roll["source"]), Glb.Float(roll["weight"], 1), AxisOf(roll["rollAxis"]?.GetValue<string>())));
            else if (c["aim"] is JsonObject aim) constraints.Add(new NodeConstraint(i, ConstraintKind.Aim, Glb.Int(aim["source"]), Glb.Float(aim["weight"], 1), AxisOf(aim["aimAxis"]?.GetValue<string>())));
            else if (c["rotation"] is JsonObject rot) constraints.Add(new NodeConstraint(i, ConstraintKind.Rotation, Glb.Int(rot["source"]), Glb.Float(rot["weight"], 1), Vector3.Zero));
        }
        if (constraints.Any(c => (uint)c.Source >= nodes.Length || c.Source == c.Node)) throw new AvatarFormatException("A node constraint is invalid.");

        // ---- meta (licence) ----
        var meta = vrm["meta"];
        var am = new AvatarMeta(meta?["name"]?.GetValue<string>() ?? "Unnamed", (meta?["authors"] as JsonArray)?.Select(a => a!.GetValue<string>()).ToArray() ?? [], meta?["copyrightInformation"]?.GetValue<string>(),
            meta?["licenseUrl"]?.GetValue<string>(), meta?["allowRedistribution"]?.GetValue<bool>() == true, meta?["modification"]?.GetValue<string>() ?? "prohibited",
            meta?["commercialUsage"]?.GetValue<string>() ?? "personalNonProfit", meta?["creditNotation"]?.GetValue<string>() ?? "required", meta?["version"]?.GetValue<string>());

        var (eyePrims, eyeMats, eyeMatIds, eyeExprs) = SplitEyeLights(nodes, prims, mats, exprs);
        return new AvatarModel
        {
            Nodes = nodes, Skins = skins, Primitives = eyePrims, Materials = eyeMats, TextureSource = texSrc, Images = imgs, Humanoid = humanoid,
            Expressions = eyeExprs, Springs = springs, Colliders = colliders, Constraints = [.. constraints], LookAt = lookAt, Meta = am, Format = converted ? "VRM 0.x (converted)" : "VRM 1.0", Warnings = warnings,
            EyeMaterials = eyeMatIds,
        };
    }

    private static Vector3 AxisOf(string? a) => a switch
    {
        "X" or "PositiveX" => Vector3.UnitX, "NegativeX" => -Vector3.UnitX, "Y" or "PositiveY" => Vector3.UnitY, "NegativeY" => -Vector3.UnitY,
        "Z" or "PositiveZ" => Vector3.UnitZ, "NegativeZ" => -Vector3.UnitZ, _ => Vector3.UnitX,
    };

    private static float[] FlatNormals(float[] pos) { var n = new float[pos.Length]; for (var i = 1; i < n.Length; i += 3) n[i] = 1; return n; }
}

/// <summary>Reads PNG/JPEG dimensions from the header without decoding (to reject oversized images early).</summary>
public static class ImageHeader
{
    public static bool TryGetSize(byte[] d, out int w, out int h)
    {
        w = h = 0;
        if (d.Length > 24 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47)
        {
            w = (d[16] << 24) | (d[17] << 16) | (d[18] << 8) | d[19]; h = (d[20] << 24) | (d[21] << 16) | (d[22] << 8) | d[23];
            return true;
        }
        if (d.Length > 4 && d[0] == 0xFF && d[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF) { i++; continue; }
                var marker = d[i + 1];
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) { h = (d[i + 5] << 8) | d[i + 6]; w = (d[i + 7] << 8) | d[i + 8]; return true; }
                var len = (d[i + 2] << 8) | d[i + 3]; if (len < 2) return false; i += 2 + len;
            }
        }
        return false;
    }
}
