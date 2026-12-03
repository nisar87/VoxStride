using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Avatar;

/// <summary>
/// VRM 0.x → VRM 1.0 runtime representation, in memory, before the normal VRM 1.0 validation and loading. A real
/// conversion, not a relabel: the scene is turned to face +Z (VRM 0.x faces −Z; geometry, skin weights and inverse binds
/// stay untouched, only the root turns), humanoid bones are remapped (VRM 0.x thumb Proximal/Intermediate/Distal →
/// VRM 1.0 Metacarpal/Proximal/Distal), blend-shape groups become expressions (mesh binds → node binds, weights 0–100 →
/// 0–1, material values → colour / texture-transform binds), MToon material properties become VRMC_materials_mtoon,
/// look-at curves become range maps, and the licence fields are translated with the original 0.x meta kept verbatim.
/// Spring bones (secondaryAnimation) are not converted: the character then has no hair physics (reported as a warning).
/// </summary>
public static class Vrm0Converter
{
    private static readonly Dictionary<string, string> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = "aa", ["i"] = "ih", ["u"] = "ou", ["e"] = "ee", ["o"] = "oh", ["blink"] = "blink", ["blink_l"] = "blinkLeft", ["blink_r"] = "blinkRight",
        ["joy"] = "happy", ["angry"] = "angry", ["sorrow"] = "sad", ["fun"] = "relaxed", ["surprised"] = "surprised", ["neutral"] = "neutral",
        ["lookup"] = "lookUp", ["lookdown"] = "lookDown", ["lookleft"] = "lookLeft", ["lookright"] = "lookRight",
    };

    /// <summary>True when the document is VRM 0.x (and not already 1.0).</summary>
    public static bool IsVrm0(JsonObject gltf) => gltf["extensions"]?["VRM"] is JsonObject && gltf["extensions"]?["VRMC_vrm"] is null;

    /// <summary>Rewrites <paramref name="gltf"/> in place; adds what could not be carried over to <paramref name="warnings"/>.</summary>
    public static void Convert(JsonObject gltf, List<string> warnings)
    {
        var ext = gltf["extensions"]!.AsObject();
        var v0 = ext["VRM"]!.AsObject();
        var nodes = gltf["nodes"] as JsonArray ?? throw new AvatarFormatException("The VRM 0.x model has no nodes.");
        var materials = gltf["materials"] as JsonArray ?? [];

        // ---- facing: turn the scene roots 180° about Y so the character faces +Z ----
        var children = new HashSet<int>(nodes.SelectMany(n => (n?["children"] as JsonArray ?? []).Select(c => c!.GetValue<int>())));
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        for (var i = 0; i < nodes.Count; i++)
        {
            if (children.Contains(i) || nodes[i] is not JsonObject n) continue;
            if (n["matrix"] is not null) throw new AvatarFormatException("A VRM 0.x root node uses a matrix transform, which this converter does not handle.");
            var r = n["rotation"] is JsonArray ra ? new Quaternion(F(ra[0]), F(ra[1]), F(ra[2]), F(ra[3])) : Quaternion.Identity;
            var t = n["translation"] is JsonArray ta ? new Vector3(F(ta[0]), F(ta[1]), F(ta[2])) : Vector3.Zero;
            var q = turn * r; var t2 = Vector3.Transform(t, turn);
            n["rotation"] = new JsonArray((double)q.X, (double)q.Y, (double)q.Z, (double)q.W);
            n["translation"] = new JsonArray((double)t2.X, (double)t2.Y, (double)t2.Z);
        }

        // ---- humanoid ----
        var bones = new JsonObject();
        foreach (var b in v0["humanoid"]?["humanBones"] as JsonArray ?? [])
        {
            var name = b?["bone"]?.GetValue<string>(); var node = b?["node"]?.GetValue<int>() ?? -1;
            if (name is null || node < 0) continue;
            name = name.Replace("ThumbProximal", "ThumbMetacarpal").Replace("ThumbIntermediate", "ThumbProximal");
            if (!bones.ContainsKey(name)) bones[name] = new JsonObject { ["node"] = node };
        }

        // ---- expressions ----
        var preset = new JsonObject(); var custom = new JsonObject();
        int MaterialByName(string? name) { for (var i = 0; i < materials.Count; i++) if (materials[i]?["name"]?.GetValue<string>() == name) return i; return -1; }
        foreach (var g in v0["blendShapeMaster"]?["blendShapeGroups"] as JsonArray ?? [])
        {
            if (g is not JsonObject go) continue;
            var binds = new JsonArray();
            foreach (var bd in go["binds"] as JsonArray ?? [])
            {
                var mesh = bd?["mesh"]?.GetValue<int>() ?? -1; var index = bd?["index"]?.GetValue<int>() ?? -1;
                var w = Math.Clamp((bd?["weight"]?.GetValue<double>() ?? 100) / 100.0, 0, 1);
                if (mesh < 0 || index < 0 || w <= 0) continue;
                for (var ni = 0; ni < nodes.Count; ni++)
                    if (nodes[ni]?["mesh"]?.GetValue<int>() == mesh) binds.Add(new JsonObject { ["node"] = ni, ["index"] = index, ["weight"] = w });
            }
            var colors = new JsonArray(); var uvs = new JsonArray();
            foreach (var mv in go["materialValues"] as JsonArray ?? [])
            {
                var mi = MaterialByName(mv?["materialName"]?.GetValue<string>()); var v = mv?["targetValue"] as JsonArray;
                if (mi < 0 || v is null || v.Count < 4) continue;
                var prop = mv!["propertyName"]?.GetValue<string>();
                var type = prop switch { "_Color" => "color", "_EmissionColor" => "emissionColor", "_ShadeColor" => "shadeColor", "_RimColor" => "rimColor", "_OutlineColor" => "outlineColor", _ => null };
                if (type is not null) colors.Add(new JsonObject { ["material"] = mi, ["type"] = type, ["targetValue"] = new JsonArray(D(v[0]), D(v[1]), D(v[2]), D(v[3])) });
                else if (prop == "_MainTex_ST") uvs.Add(new JsonObject { ["material"] = mi, ["scale"] = new JsonArray(D(v[0]), D(v[1])), ["offset"] = new JsonArray(D(v[2]), D(v[3])) });
                else warnings.Add($"VRM 0.x expression {go["name"]}: material value {prop} isn't supported.");
            }
            var e = new JsonObject { ["morphTargetBinds"] = binds, ["isBinary"] = go["isBinary"]?.GetValue<bool>() == true };
            if (colors.Count > 0) e["materialColorBinds"] = colors;
            if (uvs.Count > 0) e["textureTransformBinds"] = uvs;
            var p = go["presetName"]?.GetValue<string>() ?? "unknown";
            if (Presets.TryGetValue(p, out var vrm1)) { if (!preset.ContainsKey(vrm1)) preset[vrm1] = e; }
            else
            {
                var name = go["name"]?.GetValue<string>() ?? $"custom{custom.Count}";
                if (!custom.ContainsKey(name) && !Presets.ContainsValue(name)) custom[name] = e;
            }
        }

        // ---- look-at ----
        var fp = v0["firstPerson"] as JsonObject;
        JsonObject Range(string k, double inMax, double scale) => new() { ["inputMaxValue"] = fp?[k]?["xRange"]?.GetValue<double>() ?? inMax, ["outputScale"] = fp?[k]?["yRange"]?.GetValue<double>() ?? scale };
        var lookType = fp?["lookAtTypeName"]?.GetValue<string>() == "BlendShape" ? "expression" : "bone";
        var off = fp?["firstPersonBoneOffset"];
        var lookAt = new JsonObject
        {
            ["type"] = lookType,
            ["offsetFromHeadBone"] = new JsonArray(-(off?["x"]?.GetValue<double>() ?? 0), off?["y"]?.GetValue<double>() ?? 0.06, -(off?["z"]?.GetValue<double>() ?? 0)),
            ["rangeMapHorizontalInner"] = Range("lookAtHorizontalInner", 90, lookType == "bone" ? 10 : 1),
            ["rangeMapHorizontalOuter"] = Range("lookAtHorizontalOuter", 90, lookType == "bone" ? 10 : 1),
            ["rangeMapVerticalDown"] = Range("lookAtVerticalDown", 90, lookType == "bone" ? 10 : 1),
            ["rangeMapVerticalUp"] = Range("lookAtVerticalUp", 90, lookType == "bone" ? 10 : 1),
        };

        // ---- MToon materials ----
        foreach (var mp in v0["materialProperties"] as JsonArray ?? [])
        {
            if (mp is not JsonObject mo || mo["shader"]?.GetValue<string>() != "VRM/MToon") continue;
            var mi = MaterialByName(mo["name"]?.GetValue<string>());
            if (mi < 0 || materials[mi] is not JsonObject mat) continue;
            var fl = mo["floatProperties"] as JsonObject; var vec = mo["vectorProperties"] as JsonObject; var tex = mo["textureProperties"] as JsonObject;
            double Fl(string k, double d) => fl?[k]?.GetValue<double>() ?? d;
            JsonArray V3(string k, double r, double g, double b) => vec?[k] is JsonArray a && a.Count >= 3 ? new JsonArray(D(a[0]), D(a[1]), D(a[2])) : new JsonArray(r, g, b);
            var mt = new JsonObject
            {
                ["specVersion"] = "1.0",
                ["shadeColorFactor"] = V3("_ShadeColor", 0.9, 0.9, 0.9),
                // UniVRM's migration: toony and shift are re-expressed for VRM 1.0's ramp (approximation documented there)
                ["shadingToonyFactor"] = Math.Clamp(Fl("_ShadeToony", 0.9), 0, 1),
                ["shadingShiftFactor"] = Math.Clamp(Fl("_ShadeShift", 0), -1, 1),
                ["parametricRimColorFactor"] = V3("_RimColor", 0, 0, 0),
                ["parametricRimFresnelPowerFactor"] = Fl("_RimFresnelPower", 5),
                ["outlineColorFactor"] = V3("_OutlineColor", 0, 0, 0),
                ["outlineWidthMode"] = Fl("_OutlineWidthMode", 0) switch { 1 => "worldCoordinates", 2 => "screenCoordinates", _ => "none" },
                ["outlineWidthFactor"] = Fl("_OutlineWidth", 0) * 0.01,                    // VRM 0.x: centimetres (world) / screen %; VRM 1.0: metres
                ["renderQueueOffsetNumber"] = 0,
            };
            if (tex?["_ShadeTexture"]?.GetValue<int>() is int st) mt["shadeMultiplyTexture"] = new JsonObject { ["index"] = st };
            var mext = mat["extensions"] as JsonObject ?? new JsonObject();
            mext["VRMC_materials_mtoon"] = mt; mat["extensions"] = mext;
        }

        // ---- meta (licence): translated, and the original 0.x fields kept verbatim ----
        var m0 = v0["meta"] as JsonObject ?? [];
        string S(string k) => m0[k]?.GetValue<string>() ?? "";
        var lic = S("licenseName");
        var nc = lic.Contains("_NC", StringComparison.Ordinal);
        var meta = new JsonObject
        {
            ["name"] = S("title") is { Length: > 0 } t0 ? t0 : "Unnamed",
            ["version"] = S("version"),
            ["authors"] = new JsonArray(S("author") is { Length: > 0 } a0 ? a0 : "unknown"),
            ["copyrightInformation"] = S("author"),
            ["licenseUrl"] = lic switch
            {
                "CC0" => "https://creativecommons.org/publicdomain/zero/1.0/", "CC_BY" => "https://creativecommons.org/licenses/by/4.0/",
                "CC_BY_NC" => "https://creativecommons.org/licenses/by-nc/4.0/", "CC_BY_SA" => "https://creativecommons.org/licenses/by-sa/4.0/",
                "CC_BY_NC_SA" => "https://creativecommons.org/licenses/by-nc-sa/4.0/", "CC_BY_ND" => "https://creativecommons.org/licenses/by-nd/4.0/",
                "CC_BY_NC_ND" => "https://creativecommons.org/licenses/by-nc-nd/4.0/", _ => S("otherLicenseUrl"),
            },
            ["avatarPermission"] = S("allowedUserName") switch { "Everyone" => "everyone", "ExplicitlyLicensedPerson" => "onlySeparatelyLicensedPerson", _ => "onlyAuthor" },
            ["allowRedistribution"] = lic is "CC0" or "CC_BY" or "CC_BY_SA" or "CC_BY_ND" or "CC_BY_NC" or "CC_BY_NC_SA" or "CC_BY_NC_ND",
            ["modification"] = lic switch { "CC_BY_ND" or "CC_BY_NC_ND" => "prohibited", "Redistribution_Prohibited" => "allowModification", "CC0" or "CC_BY" or "CC_BY_SA" or "CC_BY_NC" or "CC_BY_NC_SA" => "allowModificationRedistribution", _ => "prohibited" },
            ["commercialUsage"] = nc || S("commercialUssageName") == "Disallow" ? "personalNonProfit" : "corporation",
            ["creditNotation"] = lic == "CC0" ? "unnecessary" : "required",
            ["allowExcessivelyViolentUsage"] = S("violentUssageName") == "Allow",
            ["allowExcessivelySexualUsage"] = S("sexualUssageName") == "Allow",
            ["otherLicenseUrl"] = S("otherLicenseUrl"),
            ["voxstrideOriginalVrm0Meta"] = m0.DeepClone(),
        };
        if (lic is "" or "Other") warnings.Add($"VRM 0.x licence '{(lic.Length == 0 ? "not stated" : lic)}': check {S("otherLicenseUrl")} before redistributing.");
        if (v0["secondaryAnimation"]?["boneGroups"] is JsonArray { Count: > 0 }) warnings.Add("VRM 0.x spring bones (hair/cloth physics) are not converted; the character has no secondary motion.");

        ext["VRMC_vrm"] = new JsonObject
        {
            ["specVersion"] = "1.0",
            ["meta"] = meta,
            ["humanoid"] = new JsonObject { ["humanBones"] = bones },
            ["expressions"] = new JsonObject { ["preset"] = preset, ["custom"] = custom },
            ["lookAt"] = lookAt,
        };
        ext.Remove("VRM");
        warnings.Add("Converted from VRM 0.x (facing, bones, expressions, MToon materials and licence translated).");
    }

    private static float F(JsonNode? n) => (float)D(n);
    private static double D(JsonNode? n) => n?.GetValue<double>() ?? 0;   // the loader reads doubles: never store floats
}
