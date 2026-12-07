using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Updates;

public sealed record UpdateInfo(Version Version, string Tag, string Notes, Uri InstallerUrl, string InstallerName, long Size, Uri? ChecksumsUrl, DateTimeOffset PublishedAt);

/// <summary>Pure logic for the GitHub Releases updater (parsing, version comparison, checksum verification).</summary>
public static partial class UpdateLogic
{
    public const string ReleasesApi = "https://api.github.com/repos/nisar87/VoxStride/releases/latest";

    /// <summary>The public releases page. Its "latest" address redirects to the newest release's tag page and, unlike the API, has no 60-per-hour limit per network.</summary>
    public const string LatestPage = "https://github.com/nisar87/VoxStride/releases/latest";

    /// <summary>Reads the release tag from the redirect target of <see cref="LatestPage"/> (…/nisar87/VoxStride/releases/tag/&lt;tag&gt;). Anything else is refused.</summary>
    public static string? TagFromRedirect(Uri? location)
    {
        if (location is null) return null;
        if (!location.IsAbsoluteUri) location = new Uri(new Uri("https://github.com"), location);
        if (location.Scheme != Uri.UriSchemeHttps || !location.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !location.IsDefaultPort) return null;
        const string prefix = "/nisar87/VoxStride/releases/tag/";
        if (!location.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var tag = Uri.UnescapeDataString(location.AbsolutePath[prefix.Length..]);
        return ParseTag(tag) is null || tag.Contains('/') ? null : tag;
    }

    /// <summary>Builds the update from a release tag alone: the installer and checksum addresses follow the release's fixed naming. The download still has to match SHA256SUMS.txt.</summary>
    public static UpdateInfo? FromTag(string tag, Version current)
    {
        var v = ParseTag(tag);
        if (v is null || v <= Normalize(current)) return null;
        var name = $"VoxStride-Setup-{v.ToString(3)}-x64.exe";
        var baseUrl = "https://github.com/nisar87/VoxStride/releases/download/" + Uri.EscapeDataString(tag) + "/";
        return new UpdateInfo(v, tag, "", new Uri(baseUrl + name), name, 0, new Uri(baseUrl + "SHA256SUMS.txt"), DateTimeOffset.MinValue);
    }

    public static Version? ParseTag(string tag)
    {
        var m = TagRegex().Match(tag.Trim());
        return m.Success && Version.TryParse(m.Groups[1].Value, out var v) ? Normalize(v) : null;
    }

    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), 0);

    /// <summary>Returns the update if the latest release is newer than <paramref name="current"/> and has a Windows installer.</summary>
    public static UpdateInfo? Evaluate(JsonNode release, Version current)
    {
        if (release["draft"]?.GetValue<bool>() == true || release["prerelease"]?.GetValue<bool>() == true) return null;
        var tag = release["tag_name"]?.GetValue<string>() ?? "";
        var v = ParseTag(tag);
        if (v is null || v <= Normalize(current)) return null;
        if (release["assets"] is not JsonArray assets) return null;
        JsonNode? installer = null, sums = null;
        foreach (var a in assets)
        {
            var name = a?["name"]?.GetValue<string>() ?? "";
            // The installer must carry the release's own version (VoxStride-Setup-<tag version>-x64.exe): an asset left
            // over from another version is never offered as this update (U12 install/upgrade review, finding IU-03).
            if (InstallerRegex().Match(name) is { Success: true } im)
            {
                if (Version.TryParse(im.Groups[1].Value, out var iv) && Normalize(iv) == v) installer = a;
            }
            else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sums = a;
        }
        if (installer is null) return null;
        if (installer["browser_download_url"]?.GetValue<string>() is not { } u || !Uri.TryCreate(u, UriKind.Absolute, out var url)) return null;
        if (!IsOurDownload(url) || !IsAssetOfTag(url, tag, installer["name"]!.GetValue<string>())) return null;
        Uri? sumsUrl = sums?["browser_download_url"]?.GetValue<string>() is { } s && Uri.TryCreate(s, UriKind.Absolute, out var su) ? su : null;
        // a checksum from anywhere else, or from another release, is worthless
        if (sumsUrl is not null && (!IsOurDownload(sumsUrl) || !IsAssetOfTag(sumsUrl, tag, sums!["name"]!.GetValue<string>()))) sumsUrl = null;
        return new UpdateInfo(v, tag, release["body"]?.GetValue<string>() ?? "", url, installer["name"]!.GetValue<string>(),
            installer["size"]?.GetValue<long>() ?? 0, sumsUrl,
            DateTimeOffset.TryParse(release["published_at"]?.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var p) ? p : DateTimeOffset.MinValue);
    }

    /// <summary>Exactly https://github.com/nisar87/VoxStride/releases/download/… (no look-alike hosts such as evilgithub.com; audit F-06).</summary>
    public static bool IsOurDownload(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && url.IsDefaultPort
        && url.AbsolutePath.StartsWith("/nisar87/VoxStride/releases/download/", StringComparison.Ordinal) && !url.AbsolutePath.Contains("..", StringComparison.Ordinal);

    /// <summary>The download path is exactly …/releases/download/&lt;this release's tag&gt;/&lt;this asset's name&gt; (review U12A-2).</summary>
    public static bool IsAssetOfTag(Uri url, string tag, string assetName) =>
        url.AbsolutePath == "/nisar87/VoxStride/releases/download/" + Uri.EscapeDataString(tag) + "/" + Uri.EscapeDataString(assetName);

    /// <summary>Finds the expected SHA-256 for a file in a "hash  filename" checksum list.</summary>
    public static string? ExpectedHash(string checksums, string fileName)
    {
        foreach (var line in checksums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = SumLine().Match(line);
            if (m.Success && m.Groups[2].Value.Trim().TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase))
                return m.Groups[1].Value.ToUpperInvariant();
        }
        return null;
    }

    [GeneratedRegex(@"\Av?(\d+\.\d+(?:\.\d+)?)\z")]
    private static partial Regex TagRegex();
    [GeneratedRegex(@"\AVoxStride-Setup-(\d+\.\d+(?:\.\d+)?)-x64\.exe\z", RegexOptions.IgnoreCase)]
    private static partial Regex InstallerRegex();
    [GeneratedRegex(@"\A([0-9a-fA-F]{64})\s+(.+)\z")]
    private static partial Regex SumLine();
}
