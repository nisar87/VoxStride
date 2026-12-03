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
    string Id, string DisplayName, string Style, string ModelPath, string CreditId, string Attribution, bool ValidationOnly, string? Portrait, string Folder);

public static class InteractiveCharacters
{
    public static string BuiltInFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "Interactive3D");

    /// <summary>All available Interactive 3D characters, approved ones first; unreadable manifests are skipped and logged.</summary>
    public static IReadOnlyList<InteractiveCharacterInfo> All(string? folder = null)
    {
        var list = new List<InteractiveCharacterInfo>();
        var root = folder ?? BuiltInFolder;
        if (!Directory.Exists(root)) return list;
        foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var manifest = Path.Combine(dir, "character.json");
            if (!File.Exists(manifest)) continue;
            try { if (Parse(File.ReadAllText(manifest), dir) is { } c) list.Add(c); }
            catch (Exception ex) { Log.Warn("interactive", $"{manifest}: skipped", ex); }
        }
        return [.. list.OrderBy(c => c.ValidationOnly).ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)];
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
        return new InteractiveCharacterInfo(S("id"), S("displayName"), S("style"), path, S("creditId"), S("attribution"), j["validationOnly"]?.GetValue<bool>() == true, portrait, dir);
    }
}
