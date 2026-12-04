using System.Text.RegularExpressions;

namespace VoxStride.Core.Tools;

/// <summary>
/// Turns a spoken or typed app name into catalogue entries (owner correction phase 2026-12-02, P4: "NetMerge" on the
/// desktop was never found). Order: exact alias, unique "name …" prefix (as before), then the new general steps:
/// the same letters without spaces or punctuation ("net merge" = "NetMerge" = "net-merge"), all words in any order, and
/// a close spelling (speech recognition errors). A close match is resolved only when exactly one app is that close;
/// otherwise the candidates are returned so the user is asked.
/// </summary>
public static partial class AppResolver
{
    public static AppResolution Resolve(IReadOnlyList<AppEntry> apps, string name, Func<string, bool>? blockedName = null)
    {
        var n = Normalize(name);
        if (n.Length == 0) return new AppResolution(null, []);
        if (blockedName is not null && (blockedName(n) || blockedName(n.Replace(".exe", "", StringComparison.OrdinalIgnoreCase)))) return new AppResolution(null, []);

        var exact = apps.Where(a => a.Aliases.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return new AppResolution(exact[0], exact);
        if (exact.Count > 1)
        {
            var byName = exact.Where(a => Simplify(a.DisplayName.ToLowerInvariant()) == n).ToList();
            return byName.Count == 1 ? new AppResolution(byName[0], exact) : new AppResolution(null, exact);
        }
        var prefix = apps.Where(a => a.Aliases.Any(x => x.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase))).ToList();
        if (prefix.Count == 1) return new AppResolution(prefix[0], prefix);
        if (prefix.Count > 1) return new AppResolution(null, prefix);

        // the same letters, without spaces or punctuation
        var c = Compact(n);
        if (c.Length >= 3)
        {
            var compact = Distinct(apps.Where(a => Keys(a).Any(k => k == c)));
            if (compact.Count == 1) return new AppResolution(compact[0], compact);
            if (compact.Count > 1) return new AppResolution(null, compact);
        }
        // every spoken word in the name, in any order ("merge net" → "Net Merge"; "photo editor x" → "X Photo Editor")
        var words = n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
        {
            var all = Distinct(apps.Where(a => a.Aliases.Any(x => words.All(w => x.Split(' ').Contains(w, StringComparer.OrdinalIgnoreCase)))));
            if (all.Count == 1) return new AppResolution(all[0], all);
            if (all.Count > 1) return new AppResolution(null, all);
        }
        // P2 (owner report 2026-12-04, "open computer settings", "bring up Microsoft Paint"): a vendor or "computer/PC"
        // qualifier in front of a name the catalogue knows. Before the close-spelling step,
        // which would call "pc settings" an approximate "settings". Only an exact, unique alias of the rest counts (no guessing).
        var bare = Qualifiers().Replace(n, "").Trim();
        if (bare.Length >= 3 && bare != n)
        {
            var hit = Distinct(apps.Where(a => a.Aliases.Contains(bare, StringComparer.OrdinalIgnoreCase)));
            if (hit.Count == 1) return new AppResolution(hit[0], hit);
            if (hit.Count > 1) return new AppResolution(null, hit);
        }
        // a close spelling: one or two letters off (longer names allow two)
        if (c.Length >= 4)
        {
            var max = c.Length >= 8 ? 2 : 1;
            var close = apps.Select(a => (a, d: Keys(a).Min(k => Distance(k, c, max + 1))))
                            .Where(x => x.d <= max).OrderBy(x => x.d).ToList();
            if (close.Count > 0)
            {
                var best = close[0].d;
                var top = Distinct(close.Where(x => x.d == best).Select(x => x.a));
                return top.Count == 1 ? new AppResolution(top[0], Distinct(close.Select(x => x.a)), Approximate: true) : new AppResolution(null, top);
            }
        }
        return new AppResolution(null, []);
    }

    public static string Normalize(string name)
    {
        var n = Simplify(name.Trim().ToLowerInvariant());
        n = StartWords().Replace(n, "");
        n = EndWords().Replace(n, "");
        n = n.Trim().Trim('"', '\'', '.', ',');
        if (n is "notepad plus plus" or "notepad plus" or "notepad ++") n = "notepad++";
        return n;
    }

    public static string Simplify(string s)
    {
        s = Regex.Replace(s, @"\s*\((x64|x86|64-bit|32-bit|user|preview)\)", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+\d+(\.\d+)*$", "");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    /// <summary>Letters and digits only ("Net-Merge 2" → "netmerge2"; "+" kept for Notepad++).</summary>
    public static string Compact(string s) => NonLetters().Replace(s.ToLowerInvariant(), "");

    private static IEnumerable<string> Keys(AppEntry a) =>
        a.Aliases.Append(a.DisplayName).Append(Path.GetFileNameWithoutExtension(a.LaunchTarget)).Select(Compact).Where(k => k.Length > 0);

    private static List<AppEntry> Distinct(IEnumerable<AppEntry> apps) => apps.GroupBy(a => a.Id).Select(g => g.First()).ToList();

    /// <summary>Optimal-string-alignment distance, giving up above <paramref name="cap"/>.</summary>
    public static int Distance(string a, string b, int cap)
    {
        if (Math.Abs(a.Length - b.Length) > cap) return cap + 1;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var rowMin = int.MaxValue;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 1);
                d[i, j] = v;
                rowMin = Math.Min(rowMin, v);
            }
            if (rowMin > cap) return cap + 1;
        }
        return d[a.Length, b.Length];
    }

    [GeneratedRegex(@"^(the|my|this|that)\s+")]
    private static partial Regex StartWords();
    [GeneratedRegex(@"\s+(app|application|program|software|icon|shortcut)$")]
    private static partial Regex EndWords();
    [GeneratedRegex(@"[^\p{L}\p{Nd}+]")]
    private static partial Regex NonLetters();

    [GeneratedRegex(@"^(?:(?:microsoft|ms|windows|win|the|my|mera|meri|mere|computer|pc|system|laptop)\s+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Qualifiers();
}

/// <summary>
/// Finds launchable apps in folders the catalogue's first pass doesn't read (P4): the user's and the public Desktop
/// (including a OneDrive Desktop), and a folder the user names ("it's in D:\Tools"). Shortcuts (.lnk) whose target is an
/// application, and program files (.exe) themselves (portable apps). Every hit still goes through the launch policy
/// (no shells, scripts, installers), and a program that no installer registered ("portable") is opened only after the
/// user approves the exact file.
/// </summary>
public static class AppDiscovery
{
    public const string Desktop = "desktop", Portable = "portable", Installed = "installed";

    /// <param name="resolveShortcut">The target of a .lnk file (null when unreadable).</param>
    /// <param name="blocked">The launch policy: true for anything that must never be launched.</param>
    public static List<AppEntry> Scan(IEnumerable<(string Folder, string Source, int Depth)> roots, Func<string, string?> resolveShortcut,
        Func<string, string, IEnumerable<string>, bool> blocked, int maxFiles = 4000, CancellationToken ct = default)
    {
        var found = new List<AppEntry>();
        var seen = 0;
        foreach (var (folder, source, depth) in roots)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*.*", new EnumerationOptions { RecurseSubdirectories = depth > 0, MaxRecursionDepth = Math.Max(0, depth), IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                if (++seen > maxFiles) return found;
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is not (".lnk" or ".exe")) continue;
                var name = Path.GetFileNameWithoutExtension(f);
                if (Noise(name)) continue;
                string target;
                string entrySource;
                if (ext == ".lnk")
                {
                    var t = resolveShortcut(f);
                    if (t is null || !t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;   // documents, folders, web links: not apps
                    target = f;                                                                            // launched through the shortcut (its arguments and start folder)
                    entrySource = source;
                    if (blocked(name, t, [])) continue;
                }
                else
                {
                    target = f;
                    entrySource = Portable;                                                                // an unregistered program file: opened only with approval
                }
                var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name.ToLowerInvariant(), AppResolver.Simplify(name.ToLowerInvariant()) };
                if (blocked(name, ext == ".lnk" ? resolveShortcut(f) ?? f : f, aliases)) continue;
                found.Add(new AppEntry(entrySource + ":" + f.ToLowerInvariant(), name, target, aliases.ToList(), entrySource));
            }
        }
        return found;
    }

    private static readonly string[] NoiseWords = ["uninstall", "unins0", "setup", "install", "update", "readme", "help", "crashreport", "crashpad", "helper", "elevation_service", "notification_helper"];
    private static bool Noise(string name) => NoiseWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

}
