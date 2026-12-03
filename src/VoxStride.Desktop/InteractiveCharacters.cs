using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VoxStride.Contracts;

namespace VoxStride.Desktop;

/// <summary>One character of the Interactive 3D collection, described by its manifest (Assets/Interactive3D/&lt;id&gt;/character.json).
/// Adding a character needs only a folder with a validated VRM 1.0 model and this manifest: no code.</summary>
public sealed record InteractiveCharacterInfo(
    string Id, string DisplayName, string Style, string ModelPath, string CreditId, string Attribution, bool ValidationOnly, string? Portrait, string Folder,
    VoxStride.Providers.VoiceGender Gender = VoxStride.Providers.VoiceGender.Female)
{
    /// <summary>The user's own import (kept privately on this PC, can be removed).</summary>
    public bool Imported => Id.StartsWith("user-", StringComparison.Ordinal);
    /// <summary>The description without file-format details ("(VRM 0.x, converted on load)").</summary>
    public string ShortStyle => System.Text.RegularExpressions.Regex.Replace(Style, @"\s*\((VRM|Your imported)[^)]*\)\s*$", "").Trim();
}

/// <summary>Active companion identity (name, gender) for whichever character style is on.</summary>
public static class ActiveCharacter
{
    public static InteractiveCharacterInfo? Interactive(AppSettings s) => s.CharacterMode == "interactive" ? InteractiveCharacters.Find(s.InteractiveCharacter) : null;
    public static string? Name(AppSettings s) => Interactive(s)?.DisplayName ?? (s.CompanionImagePath is null ? CompanionCharacters.Get(s.CompanionCharacter).Name : null);
    /// <summary>Null for the user's own picture (any voice may be chosen).</summary>
    public static VoxStride.Providers.VoiceGender? Gender(AppSettings s) =>
        Interactive(s)?.Gender ?? (s.CompanionImagePath is null ? CompanionCharacters.Get(s.CompanionCharacter).Gender : null);
}

public static class InteractiveCharacters
{
    public static string BuiltInFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "Interactive3D");
    /// <summary>The user's own imported characters (private to this PC; never uploaded or shared).</summary>
    public static string UserFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "Interactive3D");

    /// <summary>All available Interactive 3D characters, approved ones first; unreadable manifests are skipped and logged.</summary>
    public static IReadOnlyList<InteractiveCharacterInfo> All(string? folder = null)
    {
        var list = new List<InteractiveCharacterInfo>();
        foreach (var root in folder is null ? new[] { BuiltInFolder, UserFolder } : new[] { folder })
        foreach (var dir in Directory.Exists(root) ? Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase) : Enumerable.Empty<string>())
        {
            var manifest = Path.Combine(dir, "character.json");
            if (!File.Exists(manifest)) continue;
            try { if (Parse(File.ReadAllText(manifest), dir) is { } c) list.Add(c); }
            catch (Exception ex) { Log.Warn("interactive", $"{manifest}: skipped", ex); }
        }
        return [.. list.OrderBy(c => c.ValidationOnly).ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Imports a VRM (1.0, or 0.x converted on load) into the user's private collection after full validation
    /// (size, external references, textures, mesh limits, skeleton, expressions). Nothing in the file is executed.
    /// Returns the new character, or throws <see cref="VoxStride.Core.Avatar.AvatarFormatException"/> with the reason.</summary>
    /// <param name="name">The name the user gave the character: shown everywhere and used when it talks.</param>
    /// <param name="gender">Decides which voices it can have.</param>
    public static InteractiveCharacterInfo Import(string sourcePath, string name, VoxStride.Providers.VoiceGender gender)
    {
        name = CleanName(name);
        if (name.Length == 0) throw new VoxStride.Core.Avatar.AvatarFormatException("Give the character a name.");
        var info = new FileInfo(sourcePath);
        if (info.Length > VoxStride.Core.Avatar.AvatarLimits.Default.MaxFileBytes) throw new VoxStride.Core.Avatar.AvatarFormatException("The file is too large.");
        var bytes = File.ReadAllBytes(sourcePath);
        var model = VoxStride.Core.Avatar.AvatarModel.Load(bytes);           // throws on anything malformed or excessive
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..10].ToLowerInvariant();
        var safe = new string(name.Where(char.IsAsciiLetterOrDigit).Take(24).ToArray());
        var id = $"user-{(safe.Length > 0 ? safe.ToLowerInvariant() : "vrm")}-{hash}";
        var dir = Path.Combine(UserFolder, id);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "model.vrm"), bytes);
        var m = model.Meta;
        var manifest = new JsonObject
        {
            ["id"] = id, ["displayName"] = name, ["gender"] = gender == VoxStride.Providers.VoiceGender.Male ? "male" : "female",
            ["style"] = "Your own character (" + (model.Format.Length > 0 ? model.Format : "VRM") + ")",
            ["model"] = "model.vrm", ["creditId"] = "user-import",
            ["attribution"] = $"\"{m.Name}\" by {string.Join(", ", m.Authors.DefaultIfEmpty("unknown"))} — licence: {m.LicenseUrl ?? "not stated"}; commercial use: {m.CommercialUsage}; redistribution {(m.AllowRedistribution ? "allowed" : "not allowed")}. Private to this PC.",
            ["validationOnly"] = false, ["sourceFile"] = Path.GetFileName(sourcePath), ["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(),
        };
        File.WriteAllText(Path.Combine(dir, "character.json"), manifest.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Log.Info("interactive", $"imported {id} ({model.TriangleCount:N0} triangles, {model.Warnings.Count} warnings)");
        return Parse(File.ReadAllText(Path.Combine(dir, "character.json")), dir)!;
    }

    /// <summary>A display name: printable, single line, at most 30 characters.</summary>
    public static string CleanName(string? name) =>
        new string((name ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim() is var n && n.Length > 30 ? n[..30].Trim() : n;

    /// <summary>Removes one of the user's own imports (never a built-in character). False if it isn't an import.</summary>
    public static bool Remove(InteractiveCharacterInfo c)
    {
        if (!c.Imported || !Path.GetFullPath(c.Folder).StartsWith(Path.GetFullPath(UserFolder), StringComparison.OrdinalIgnoreCase)) return false;
        Directory.Delete(c.Folder, recursive: true);
        Log.Info("interactive", $"removed imported character {c.Id}");
        return true;
    }

    public static InteractiveCharacterInfo? Find(string? id) => id is null ? null : All().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    internal static InteractiveCharacterInfo? Parse(string json, string dir)
    {
        var j = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("not a JSON object");
        string S(string k) => j[k]?.GetValue<string>()?.Trim() is { Length: > 0 } v ? v : throw new InvalidDataException($"missing {k}");
        var model = S("model");
        if (Path.IsPathRooted(model) || model.Contains("..", StringComparison.Ordinal)) throw new InvalidDataException("model must be a file inside the character folder");
        var path = Path.Combine(dir, model);
        if (!File.Exists(path)) return null;
        var portrait = j["portrait"]?.GetValue<string>() is { Length: > 0 } p && !p.Contains("..", StringComparison.Ordinal) && File.Exists(Path.Combine(dir, p)) ? Path.Combine(dir, p) : null;
        var style = S("style");
        var g = j["gender"]?.GetValue<string>()?.Trim().ToLowerInvariant();
        var male = g is not null ? g == "male" : style.Contains(" male", StringComparison.OrdinalIgnoreCase) && !style.Contains("female", StringComparison.OrdinalIgnoreCase);
        return new InteractiveCharacterInfo(S("id"), S("displayName"), style, path, S("creditId"), S("attribution"), j["validationOnly"]?.GetValue<bool>() == true, portrait, dir,
            male ? VoxStride.Providers.VoiceGender.Male : VoxStride.Providers.VoiceGender.Female);
    }
}
