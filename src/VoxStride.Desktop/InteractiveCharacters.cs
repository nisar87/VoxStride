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
    /// <summary>An official VoxStride Signature character (product asset; not third-party, not an import).</summary>
    public bool Official { get; init; }
    public int Order { get; init; } = 100;
    public string? Edition { get; init; }
    /// <summary>A few words for the gallery ("Cheerful and playful").</summary>
    public string? Tagline { get; init; }
    /// <summary>How the character talks (given to the live conversation).</summary>
    public string? Personality { get; init; }
    /// <summary>The voice recommended for this character (the user may choose any other).</summary>
    public string? DefaultVoice { get; init; }
    /// <summary>Behaviour profile name for the shared animation engine (graceful, playful, confident, energetic, calm, composed, curious).</summary>
    public string? Behaviour { get; init; }
    /// <summary>How the gallery describes it ("Female robotic companion"); defaults to Female/Male.</summary>
    public string? GenderLabel { get; init; }
    /// <summary>A persistent conversational persona with Conversation Style levels (Scarlett); null for characters without one.</summary>
    public VoxStride.Core.Live.PersonaSpec? Persona { get; init; }
    public string FullName => Edition is { Length: > 0 } e ? $"{DisplayName} {e}" : DisplayName;
    /// <summary>Third-party character shipped with VoxStride under its own licence (credited).</summary>
    public bool ThirdParty => !Official && !Imported;

    /// <summary>The user's own import (kept privately on this PC, can be removed).</summary>
    public bool Imported => Id.StartsWith("user-", StringComparison.Ordinal);
    /// <summary>The description without file-format details ("(VRM 0.x, converted on load)").</summary>
    public string ShortStyle => System.Text.RegularExpressions.Regex.Replace(Style, @"\s*\((VRM|Your imported)[^)]*\)\s*$", "").Trim();
}

/// <summary>Active companion identity (name, gender) for whichever character style is on.</summary>
public static class ActiveCharacter
{
    public static InteractiveCharacterInfo? Interactive(AppSettings s) => s.CharacterMode == "interactive" ? InteractiveCharacters.FindOrDefault(s.InteractiveCharacter) : null;
    /// <summary>How the active character talks (null for the user's own picture).</summary>
    public static string? Personality(AppSettings s) => Interactive(s) is { } i
        ? (i.Persona is { } p ? VoxStride.Core.Live.ConversationPersona.Compose(i.FullName, p, Style(s, i), Nicknames(s, i)) : i.Personality)
        : s.CompanionImagePath is null ? CompanionCharacters.Get(s.CompanionCharacter).Personality : null;
    /// <summary>The Conversation Style for a character with a persona (saved per character; its own default otherwise).</summary>
    public static VoxStride.Core.Live.ConversationStyle Style(AppSettings s, InteractiveCharacterInfo i) =>
        VoxStride.Core.Live.ConversationPersona.Parse(s.CharacterStyles.TryGetValue(i.Id, out var v) ? v : null, i.Persona?.DefaultStyle ?? VoxStride.Core.Live.ConversationStyle.Charming);
    /// <summary>Affectionate names allowed for this character (the user can turn them off independently of the style).</summary>
    public static bool Nicknames(AppSettings s, InteractiveCharacterInfo i) => !s.CharacterNicknamesOff.Contains(i.Id, StringComparer.OrdinalIgnoreCase);
    /// <summary>The active character's persona and style, or null when it has none.</summary>
    public static (VoxStride.Core.Live.PersonaSpec Spec, VoxStride.Core.Live.ConversationStyle Style)? Persona(AppSettings s) =>
        Interactive(s) is { Persona: { } p } i ? (p, Style(s, i)) : null;
    /// <summary>Speaking-style direction for a voice provider ("gemini", "openai", "live") for the active character, or null.</summary>
    public static string? Delivery(AppSettings s, string provider) => Persona(s) is { } p ? VoxStride.Core.Live.ConversationPersona.Delivery(p.Spec, provider, p.Style) : null;
    /// <summary>Key under which the user's own voice choice for the active character is remembered.</summary>
    public static string? VoiceKey(AppSettings s) => Interactive(s) is { } i ? "3d:" + i.Id : s.CompanionImagePath is null ? "classic:" + s.CompanionCharacter : null;
    /// <summary>The voice for the active character: the user's own choice for it if they made one, else the recommended one.</summary>
    public static string? Voice(AppSettings s, IReadOnlyList<string> available)
    {
        if (VoiceKey(s) is { } k && s.CharacterVoices.TryGetValue(k, out var mine) && available.Contains(mine, StringComparer.OrdinalIgnoreCase)) return mine;
        return Recommended(s, available);
    }
    /// <summary>The recommended voice: the character's own default if available, else the first voice of its gender.</summary>
    public static string? Recommended(AppSettings s, IReadOnlyList<string> available)
    {
        // a persona names its best voice per provider; the first one available wins (Gemini first, as the voice list does)
        if (Interactive(s)?.Persona is { } p)
            foreach (var provider in new[] { "gemini", "openai" })
                if (p.Voices.TryGetValue(provider, out var pv) && available.Contains(pv, StringComparer.OrdinalIgnoreCase)) return pv;
        var def = Interactive(s) is { } i ? i.DefaultVoice : s.CompanionImagePath is null ? CompanionCharacters.Get(s.CompanionCharacter).Voice : null;
        if (def is not null && available.Contains(def, StringComparer.OrdinalIgnoreCase)) return def;
        return Gender(s) is { } g ? VoxStride.Providers.VoiceGenders.Matching(null, available, g) : null;
    }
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
        // official Signature characters first (in their own order), then third-party ones, then the user's imports
        return [.. list.OrderBy(c => c.Official ? 0 : c.Imported ? 2 : 1).ThenBy(c => c.ValidationOnly).ThenBy(c => c.Order).ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)];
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

    /// <summary>The chosen character, or the first official one (Nova) when none is chosen or it's gone.</summary>
    public static InteractiveCharacterInfo? FindOrDefault(string? id) => Find(id) ?? All().FirstOrDefault(c => !c.ValidationOnly);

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
        string? O(string k) => j[k]?.GetValue<string>()?.Trim() is { Length: > 0 } v ? v : null;
        return new InteractiveCharacterInfo(S("id"), S("displayName"), style, path, S("creditId"), S("attribution"), j["validationOnly"]?.GetValue<bool>() == true, portrait, dir,
            male ? VoxStride.Providers.VoiceGender.Male : VoxStride.Providers.VoiceGender.Female)
        {
            // an import can never claim to be official
            Official = j["official"]?.GetValue<bool>() == true && !Path.GetFullPath(dir).StartsWith(Path.GetFullPath(UserFolder), StringComparison.OrdinalIgnoreCase),
            Order = j["order"]?.GetValue<int>() ?? 100,
            Edition = O("edition"), Tagline = O("tagline"), Personality = O("personality"), DefaultVoice = O("voice"), Behaviour = O("behaviour"), GenderLabel = O("genderLabel"),
            Persona = VoxStride.Core.Live.ConversationPersona.FromManifest(j["persona"] as JsonObject),
        };
    }

}
