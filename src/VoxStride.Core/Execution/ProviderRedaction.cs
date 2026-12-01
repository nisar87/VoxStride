using System.Text.Json.Nodes;
using VoxStride.Core.Developer;

namespace VoxStride.Core.Execution;

/// <summary>
/// Removes secrets (API keys, tokens, passwords, connection strings, private-key blocks) from tool results before they
/// are sent to an AI provider (classic runs, background tasks and the live companion). Reuses the U7 pattern set
/// <see cref="SecretContent"/>; the journal and history were already redacted by argument schema (S-03). Files on disk
/// are never changed. Pattern based: unusual formats can be missed (U11-A, F-4). Images (screenshots, pictures in
/// documents, screen captures for the live companion) cannot be redacted: they are sent only under the user's screen and
/// live-audio consent, and that consent text says what is sent.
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

    /// <summary>The text with each secret replaced by <see cref="SecretContent.Mask"/>: only the secret itself (a setting's
    /// name and the surrounding prose stay, so a document summarised from it keeps its words); whole lines are scanned.</summary>
    public static string RedactText(string s)
    {
        if (s.Length == 0) return s;
        var lines = s.Split('\n');
        return SecretContent.Redact(lines) == 0 ? s : string.Join('\n', lines);
    }

    /// <summary>Redacts a list of context lines (classic conversation context, live context and memory prompts).</summary>
    public static IReadOnlyList<string> RedactAll(IReadOnlyList<string> lines)
    {
        string[]? copy = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var r = RedactText(lines[i]);
            if (!ReferenceEquals(r, lines[i])) { copy ??= [.. lines]; copy[i] = r; }
        }
        return copy ?? lines;
    }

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
