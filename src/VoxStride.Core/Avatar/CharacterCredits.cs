using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Avatar;

/// <summary>One third-party asset VoxStride ships (a character, an animation library). The VoxStride display name is kept
/// apart from the original work and its creator; VoxStride claims neither authorship nor exclusive ownership.</summary>
public sealed record CreditEntry(
    string Id, string Kind, string? DisplayName, string Original, string Creator, string Licence, string LicenceUrl,
    string Credit, bool CreditRequired, string Source, string Sha256, bool Shipped, string? Notes);

/// <summary>
/// The Character Credits and Licences catalogue (Assets/Credits/credits.json). Validated on load: every entry names its
/// original, creator, licence, source and file hash; an entry whose licence requires credit must carry the credit line.
/// The app shows the shipped entries in System &amp; diagnostics → Character credits and licences.
/// </summary>
public sealed class CharacterCredits
{
    public IReadOnlyList<CreditEntry> Entries { get; }
    private CharacterCredits(List<CreditEntry> e) => Entries = e;

    public IEnumerable<CreditEntry> Shipped => Entries.Where(e => e.Shipped);

    public static CharacterCredits Load(string path) => Parse(File.ReadAllText(path));

    public static CharacterCredits Parse(string json)
    {
        var doc = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("credits: not a JSON object");
        if (doc["format"]?.GetValue<string>() != "voxstride-credits" || doc["version"]?.GetValue<int>() != 1) throw new InvalidDataException("credits: unsupported format");
        var list = new List<CreditEntry>(); var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in doc["entries"] as JsonArray ?? throw new InvalidDataException("credits: no entries"))
        {
            string S(string k, bool required = true)
            {
                var v = n?[k]?.GetValue<string>()?.Trim();
                if (required && string.IsNullOrEmpty(v)) throw new InvalidDataException($"credits: entry {n?["id"]} has no {k}");
                return v ?? "";
            }
            var e = new CreditEntry(S("id"), S("kind"), n!["displayName"]?.GetValue<string>(), S("original"), S("creator"), S("licence"), S("licenceUrl"),
                S("credit", required: false), n["creditRequired"]?.GetValue<bool>() == true, S("source"), S("sha256"), n["shipped"]?.GetValue<bool>() == true,
                n["notes"]?.GetValue<string>());
            if (!ids.Add(e.Id)) throw new InvalidDataException($"credits: duplicate id {e.Id}");
            if (e.CreditRequired && e.Credit.Length == 0) throw new InvalidDataException($"credits: {e.Id} requires a credit line");
            if (e.Sha256.Length != 64 || !e.Sha256.All(Uri.IsHexDigit)) throw new InvalidDataException($"credits: {e.Id} has an invalid SHA-256");
            if (!e.LicenceUrl.StartsWith("https://", StringComparison.Ordinal)) throw new InvalidDataException($"credits: {e.Id} licence URL must be https");
            list.Add(e);
        }
        return new CharacterCredits(list);
    }

    /// <summary>Plain text for the in-app section (one paragraph per shipped entry).</summary>
    public string Describe() => string.Join("\n\n", Shipped.Select(e =>
        (e.DisplayName is { Length: > 0 } dn ? $"{dn} — based on \"{e.Original}\" by {e.Creator}" : $"\"{e.Original}\" by {e.Creator}") +
        $"\nLicence: {e.Licence} ({e.LicenceUrl})" + (e.Credit.Length > 0 ? $"\nCredit: {e.Credit}" : "") + $"\nSource: {e.Source}" +
        (e.Notes is { Length: > 0 } no ? $"\n{no}" : "")));
}
