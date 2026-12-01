using System.Text.Json.Nodes;
using VoxStride.Core.Developer;

namespace VoxStride.Core.Execution;

/// <summary>
/// Removes secrets (API keys, tokens, passwords, connection strings, private-key blocks) from tool results before they
/// are sent to an AI provider (classic runs, background tasks and the live companion). Reuses the U7 pattern set
/// <see cref="SecretContent"/>; the journal and history were already redacted by argument schema (S-03). Files on disk
/// are never changed. Pattern based: unusual formats can be missed (U11-A, F-4).
/// </summary>
public static class ProviderRedaction
{
    /// <summary>A copy of <paramref name="result"/> with every string value redacted (the original is left untouched).</summary>
    public static JsonObject Redact(JsonObject result)
    {
        var copy = (JsonObject)result.DeepClone();
        Walk(copy);
        return copy;
    }

    public static string RedactText(string s)
    {
        if (s.Length == 0) return s;
        var original = s.Split('\n');
        var lines = (string[])original.Clone();
        if (SecretContent.Redact(lines) == 0) return s;
        for (var i = 0; i < lines.Length; i++)
        {
            // keep the setting's name readable ("password": [redacted secret]) when the line is a simple key/value pair
            if (lines[i] == original[i] || lines[i] == SecretContent.Mask && original[i].Contains("-----", StringComparison.Ordinal)) continue;
            var m = KeyValue.Match(original[i].Length > 8000 ? original[i][..8000] : original[i]);
            if (m.Success) lines[i] = m.Groups["k"].Value + SecretContent.Mask;
        }
        return string.Join('\n', lines);
    }

    private static readonly System.Text.RegularExpressions.Regex KeyValue = new(
        @"^(?<k>\s*[""']?[A-Za-z_][A-Za-z0-9_.\- ]{0,60}[""']?\s*[:=]\s*)[^\n]+$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));

    private static void Walk(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) { var r = RedactText(s); if (!ReferenceEquals(r, s)) o[key] = r; }
                    else Walk(o[key]);
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var s)) { var r = RedactText(s); if (!ReferenceEquals(r, s)) a[i] = r; }
                    else Walk(a[i]);
                }
                break;
        }
    }
}
