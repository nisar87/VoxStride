using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Web;

/// <summary>
/// Which web addresses VoxStride's reader and downloader may contact: public https sites only (no local network, no
/// IP literals, no credentials in the address, default port), never a site the user blocked, and — for addresses the
/// model wrote itself — no long query strings that could carry the user's data to a stranger's server.
/// </summary>
public static class WebUrlPolicy
{
    /// <summary>Query + fragment longer than this, in a model-supplied address, is not contacted quietly.</summary>
    public const int MaxQuietQuery = 160;
    public const int MaxUrlLength = 2048;
    /// <summary>Path length above which a model-supplied address is not contacted quietly (limits data smuggled in the path).</summary>
    public const int MaxQuietPath = 400;

    private static readonly string[] PrivateSuffixes = [".local", ".localhost", ".internal", ".intranet", ".lan", ".home", ".home.arpa", ".corp", ".localdomain", ".test", ".invalid", ".onion"];

    /// <summary>Returns null when allowed, otherwise (code, user-facing reason).</summary>
    public static (string Code, string Message)? Check(Uri? u, UserPermissions permissions, bool modelSupplied)
    {
        if (u is null || !u.IsAbsoluteUri) return ("bad_url", "That isn't a complete web address.");
        if (u.Scheme != Uri.UriSchemeHttps) return ("not_https", "I only read secure (https) web pages.");
        if (u.AbsoluteUri.Length > MaxUrlLength) return ("url_too_long", "That address is too long.");
        if (u.UserInfo.Length > 0) return ("credentials_in_url", "Addresses with a user name or password in them aren't allowed.");
        if (!u.IsDefaultPort) return ("nonstandard_port", "I only read sites on the normal https port.");
        if (u.HostNameType != UriHostNameType.Dns) return ("ip_address", "I don't contact bare IP addresses; use the site's name.");
        var host = u.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (!host.Contains('.') || host == "localhost" || PrivateSuffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal)))
            return ("private_host", "That address is on a local or private network, which I don't contact.");
        if (!permissions.SiteAllowed(u, out var why)) return ("site_blocked_by_user", why);
        if (modelSupplied && u.AbsolutePath.Length > MaxQuietPath)
            return ("long_address", "That address is unusually long, so I won't read it quietly. Open it with browser_open_url, which asks you first.");
        if (modelSupplied && u.Query.Length + u.Fragment.Length > MaxQuietQuery)
            return ("long_query", "That address carries a lot of extra information to the site, so I won't read it quietly. Open it with browser_open_url, which asks you first.");
        return null;
    }

    public static bool SameOrigin(Uri a, Uri b) =>
        a.Scheme == b.Scheme && a.IdnHost.Equals(b.IdnHost, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    public static string Origin(Uri u) => u.GetLeftPart(UriPartial.Authority);
}

/// <summary>Public-internet address check used before every downloader connection (defeats DNS rebinding to local services).</summary>
public static class IpRanges
{
    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast) || ip.Equals(IPAddress.IPv6None)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224                       // this-network, private, loopback, multicast/reserved
                || b[0] == 100 && b[1] >= 64 && b[1] <= 127                                        // carrier-grade NAT
                || b[0] == 169 && b[1] == 254                                                      // link-local (cloud metadata)
                || b[0] == 172 && b[1] >= 16 && b[1] <= 31
                || b[0] == 192 && b[1] == 168
                || b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)                            // IETF, TEST-NET-1
                || b[0] == 198 && (b[1] == 18 || b[1] == 19)                                       // benchmarking
                || b[0] == 198 && b[1] == 51 && b[2] == 100 || b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6UniqueLocal) return false;
            var b = ip.GetAddressBytes();
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return false;      // documentation
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b) return false;      // NAT64 (could reach private v4)
            if (b[0] == 0x20 && b[1] == 0x02) return false;                                        // 6to4 (embeds a v4 address)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false;      // Teredo 2001::/32 (tunnels to v4)
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4] == 0x00 && b[5] == 0x01) return false; // local NAT64 64:ff9b:1::/48
            if (b.Take(12).All(x => x == 0)) return false;                                         // ::/96 IPv4-compatible (deprecated) and ::
            if (b[0] == 0x01 && b[1] == 0x00 && b.Skip(2).Take(6).All(x => x == 0)) return false;  // discard-only 100::/64
            if ((b[0] & 0xE0) != 0x20) return false;                                              // outside global unicast 2000::/3
            return true;
        }
        return false;
    }
}

/// <summary>
/// robots.txt rules (RFC 9309): the group for "VoxStride" if present, otherwise "*"; longest match wins, Allow wins a
/// tie; '*' and '$' wildcards. VoxStride's reader follows these for every page it reads on its own.
/// </summary>
public sealed class RobotsRules
{
    public const string Agent = "VoxStride";
    private readonly List<(bool Allow, string Pattern)> _rules;
    public static readonly RobotsRules AllowAll = new([]);
    public static readonly RobotsRules DisallowAll = new([(false, "/")]);

    private RobotsRules(List<(bool, string)> rules) => _rules = rules;

    public static RobotsRules Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return AllowAll;
        var groups = new List<(List<string> Agents, List<(bool, string)> Rules)>();
        (List<string> Agents, List<(bool, string)> Rules)? cur = null;
        var lastWasAgent = false;
        foreach (var raw in text.Split('\n').Take(5000))
        {
            var line = raw.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var val = line[(colon + 1)..].Trim();
            if (key == "user-agent")
            {
                if (cur is null || !lastWasAgent) { cur = ([], []); groups.Add(cur.Value); }
                cur.Value.Agents.Add(val.ToLowerInvariant());
                lastWasAgent = true;
                continue;
            }
            lastWasAgent = false;
            if (cur is null) continue;
            if (key == "allow" && val.Length > 0) cur.Value.Rules.Add((true, val));
            else if (key == "disallow" && val.Length > 0) cur.Value.Rules.Add((false, val));
        }
        var mine = groups.Where(g => g.Agents.Any(a => a != "*" && Agent.ToLowerInvariant().StartsWith(a, StringComparison.Ordinal))).ToList();
        if (mine.Count == 0) mine = groups.Where(g => g.Agents.Contains("*")).ToList();
        return new RobotsRules(mine.SelectMany(g => g.Rules).ToList());
    }

    public bool Allows(Uri u)
    {
        var path = u.AbsolutePath + u.Query;
        (bool Allow, int Len)? best = null;
        foreach (var (allow, pattern) in _rules)
        {
            if (!Matches(pattern, path)) continue;
            var len = pattern.Length;
            if (best is null || len > best.Value.Len || len == best.Value.Len && allow) best = (allow, len);
        }
        return best?.Allow ?? true;
    }

    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var body = anchored ? pattern[..^1] : pattern;
        var rx = "^" + string.Join(".*", body.Split('*').Select(Regex.Escape)) + (anchored ? "$" : "");
        try { return Regex.IsMatch(path, rx, RegexOptions.None, TimeSpan.FromMilliseconds(50)); }
        catch (RegexMatchTimeoutException) { return true; } // pathological pattern: assume it applies
    }
}
