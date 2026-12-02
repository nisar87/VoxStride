using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Packages;

// G-2 (U11-D): install and update of free applications through the Windows Package Manager, as a fixed, typed adapter.
// The model never supplies a command line: it supplies a package identifier, a source from an allow-list, an optional
// version and a scope from an enum. Every one of them is checked against a strict pattern here, and the argument vector
// is built only from fixed templates (WingetArgs). No --force, --override, --custom, --ignore-security-hash, local
// manifests, custom locations or headers exist anywhere in this file; the agreement flags are added only when the user
// approved a card that showed those agreements.

/// <summary>The exact arguments for one winget run. Only <see cref="WingetArgs"/> can create one (the constructor is
/// internal), so no other code — and no model output — can hand the host an arbitrary command line.</summary>
public sealed class WingetCommand
{
    internal WingetCommand(string verb, IReadOnlyList<string> arguments, bool changesThePc)
    {
        Verb = verb;
        Arguments = arguments;
        ChangesThePc = changesThePc;
    }

    public string Verb { get; }
    /// <summary>One element per argument (passed as an argument list, never joined into a command line string).</summary>
    public IReadOnlyList<string> Arguments { get; }
    /// <summary>install/upgrade: started and never killed (an installer stopped half-way can break an app).</summary>
    public bool ChangesThePc { get; }
    public override string ToString() => "winget " + string.Join(' ', Arguments);
}

/// <summary>Allowed sources and the identifier/version/query rules.</summary>
public static class PackagePolicy
{
    public const string WingetSource = "winget";
    public const string StoreSource = "msstore";
    /// <summary>Every source this adapter knows; what is actually allowed comes from <c>PackageServices.AllowedSources</c>
    /// (default: winget only).</summary>
    public static readonly IReadOnlyList<string> KnownSources = [WingetSource, StoreSource];

    // \A…\z (never ^…$: in .NET "$" also matches before a final newline, so "A.B\n--override" would pass)
    private static readonly Regex WingetId = new(@"\A[A-Za-z0-9][A-Za-z0-9_+\-]{0,31}(?:\.[A-Za-z0-9][A-Za-z0-9_+\-]{0,31}){1,7}\z", RegexOptions.CultureInvariant);
    private static readonly Regex StoreId = new(@"\A(?:9[A-Z0-9]{11}|XP[A-Z0-9]{12})\z", RegexOptions.CultureInvariant);
    private static readonly Regex VersionRx = new(@"\A[0-9A-Za-z](?:[0-9A-Za-z._+\-]{0,62}[0-9A-Za-z])?\z", RegexOptions.CultureInvariant);
    // a search phrase: letters/digits first (never a dash, so it can't look like an option), then letters, digits, spaces
    // and . + _ ' - only. Unicode dashes, quotes, ; | & < > and control characters are refused.
    private static readonly Regex QueryRx = new(@"\A[\p{L}\p{N}][\p{L}\p{N}\p{Mn} .+_'\-]{0,63}\z", RegexOptions.CultureInvariant);

    /// <summary>The JSON-schema pattern offered to the model (the real check is <see cref="IsValidId"/>).</summary>
    public const string IdSchemaPattern = "^[A-Za-z0-9][A-Za-z0-9_+.-]{1,127}$";
    public const string VersionSchemaPattern = "^[0-9A-Za-z][0-9A-Za-z._+-]{0,63}$";

    public static bool IsValidId(string? id, string source) =>
        id is { Length: > 0 and <= 128 } && source switch
        {
            WingetSource => WingetId.IsMatch(id),
            StoreSource => StoreId.IsMatch(id),
            _ => false,
        };

    public static bool IsValidVersion(string? v) => v is { Length: > 0 and <= 64 } && VersionRx.IsMatch(v) && !v.StartsWith('-');

    public static bool IsValidQuery(string? q) => q is { Length: > 0 and <= 64 } && QueryRx.IsMatch(q) && !q.Contains("--", StringComparison.Ordinal);

    public static string Describe(string source) => source switch
    {
        WingetSource => "winget (the Windows Package Manager community repository)",
        StoreSource => "msstore (Microsoft Store)",
        _ => source,
    };
}

public enum PackageScope { User, Machine }

/// <summary>Fixed argument templates. Each method validates its inputs again (defence in depth) and throws on anything
/// that does not match, so a bad value can never reach the process.</summary>
public static class WingetArgs
{
    /// <summary>Options this adapter never emits (tests assert it for every template).</summary>
    public static readonly IReadOnlyList<string> Forbidden =
    [
        "--force", "--override", "--custom", "--ignore-security-hash", "--ignore-local-archive-malware-scan", "--manifest", "-m",
        "--location", "-l", "--header", "--rename", "-r", "--skip-dependencies", "--allow-reboot", "--uninstall-previous",
        "--silent", "-h", "--proxy", "--no-proxy", "--dependency-source", "--authentication-mode", "--authentication-account",
        "--installer-type", "--architecture", "-a", "--locale", "--name", "--moniker", "--log", "-o", "--wait",
    ];

    public const string AcceptPackageAgreements = "--accept-package-agreements";
    public const string AcceptSourceAgreements = "--accept-source-agreements";

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new ArgumentException("Refused winget argument: " + what);
    }

    private static string Src(string source)
    {
        Check(PackagePolicy.KnownSources.Contains(source), "source");
        return source;
    }

    private static string ScopeArg(PackageScope s) => s == PackageScope.Machine ? "machine" : "user";

    public static WingetCommand Version() => new("version", ["--version"], false);

    public static WingetCommand Search(string query, string source, int count)
    {
        Check(PackagePolicy.IsValidQuery(query), "query");
        Check(count is >= 1 and <= 20, "count");
        return new("search", ["search", "--query", query, "--source", Src(source), "--count", count.ToString(CultureInfo.InvariantCulture), "--disable-interactivity"], false);
    }

    /// <summary>show: with <paramref name="scope"/> set, winget selects the installer exactly as install --scope does, so
    /// the installer type/URL/SHA-256 shown on the card are the ones that install will use (review G2-2).</summary>
    public static WingetCommand Show(string id, string source, string? version = null, PackageScope? scope = null)
    {
        Check(PackagePolicy.IsValidId(id, source), "id");
        var a = new List<string> { "show", "--id", id, "--exact", "--source", Src(source) };
        if (version is not null) { Check(PackagePolicy.IsValidVersion(version), "version"); a.Add("--version"); a.Add(version); }
        if (scope is { } sc) { a.Add("--scope"); a.Add(ScopeArg(sc)); }
        a.Add("--disable-interactivity");
        return new("show", a, false);
    }

    public static WingetCommand List(string id, string source)
    {
        Check(PackagePolicy.IsValidId(id, source), "id");
        return new("list", ["list", "--id", id, "--exact", "--source", Src(source), "--disable-interactivity"], false);
    }

    /// <summary>install: exact id, pinned version (winget source), the chosen scope, the installer's own interactive UI,
    /// never an upgrade by accident. Agreement flags only when the approved card showed those agreements.</summary>
    public static WingetCommand Install(string id, string source, string? version, PackageScope scope, bool acceptPackageAgreements, bool acceptSourceAgreements)
    {
        Check(PackagePolicy.IsValidId(id, source), "id");
        var a = new List<string> { "install", "--id", id, "--exact" };
        if (version is not null) { Check(PackagePolicy.IsValidVersion(version), "version"); a.Add("--version"); a.Add(version); }
        else Check(source == PackagePolicy.StoreSource, "version (required for the winget source)");
        a.AddRange(["--source", Src(source), "--scope", ScopeArg(scope), "--interactive", "--no-upgrade", "--disable-interactivity"]);
        if (acceptPackageAgreements) a.Add(AcceptPackageAgreements);
        if (acceptSourceAgreements) a.Add(AcceptSourceAgreements);
        return new("install", a, true);
    }

    public static WingetCommand Upgrade(string id, string source, string? version, bool acceptPackageAgreements, bool acceptSourceAgreements)
    {
        Check(PackagePolicy.IsValidId(id, source), "id");
        var a = new List<string> { "upgrade", "--id", id, "--exact" };
        if (version is not null) { Check(PackagePolicy.IsValidVersion(version), "version"); a.Add("--version"); a.Add(version); }
        else Check(source == PackagePolicy.StoreSource, "version (required for the winget source)");
        a.AddRange(["--source", Src(source), "--interactive", "--disable-interactivity"]);
        if (acceptPackageAgreements) a.Add(AcceptPackageAgreements);
        if (acceptSourceAgreements) a.Add(AcceptSourceAgreements);
        return new("upgrade", a, true);
    }
}

/// <summary>Where the verified winget executable is and why it was trusted.</summary>
public sealed record WingetLocation(string Executable, string? PackageVersion, IReadOnlyList<string> Evidence);

/// <summary>Output of a read-only winget run.</summary>
public sealed record WingetRun(int ExitCode, string Output, bool TimedOut);

/// <summary>A running install/upgrade. Never killed by VoxStride; it ends when winget and the installer finish.</summary>
public interface IWingetJob
{
    bool HasExited { get; }
    int? ExitCode { get; }
    /// <summary>Waits for the job to end, at most <paramref name="max"/>. True if it ended. Cancelling stops the WAIT only.</summary>
    Task<bool> WaitAsync(TimeSpan max, CancellationToken ct);
    /// <summary>The last part of winget's output (for logs; untrusted).</summary>
    string OutputTail { get; }
    /// <summary>Process id and start time, persisted so a restarted VoxStride can still tell whether it is running.</summary>
    int? ProcessId { get; }
    DateTime? ProcessStartUtc { get; }
}

/// <summary>
/// The Windows side of the adapter. <see cref="Locate"/> must return winget only from the Microsoft App Installer
/// package with a valid Microsoft signature, or null with a reason. <see cref="RunAsync"/> runs a read-only command
/// (search/show/list/version) and may stop that child on timeout; <see cref="Start"/> starts an install/upgrade that is
/// never stopped. No shell, no "runas": elevation is Windows' own prompt for the user.
/// </summary>
public interface IWingetHost
{
    WingetLocation? Locate(out string reason);
    Task<WingetRun> RunAsync(WingetLocation winget, WingetCommand command, TimeSpan timeout, CancellationToken ct);
    IWingetJob? Start(WingetLocation winget, WingetCommand command);
    /// <summary>After a restart: the install/upgrade process with this id AND start time, or an ended job (exit code
    /// unknown) if it is gone. Never starts or stops anything.</summary>
    IWingetJob Reattach(int processId, DateTime processStartUtc);
}

/// <summary>winget exit codes this adapter explains (winget-cli doc/windows/package-manager/winget/returnCodes.md).</summary>
public static class WingetCodes
{
    public const int NoApplicableInstaller = unchecked((int)0x8A150010);
    public const int HashMismatch = unchecked((int)0x8A150011);
    public const int NoApplicationsFound = unchecked((int)0x8A150014);
    public const int NoManifestFound = unchecked((int)0x8A150017);
    public const int UpdateNotApplicable = unchecked((int)0x8A15002B);
    public const int PackageAgreementsNotAccepted = unchecked((int)0x8A150041);
    public const int SourceAgreementsNotAccepted = unchecked((int)0x8A150046);
    public const int PackageAlreadyInstalled = unchecked((int)0x8A150061);
    public const int InstallPackageInUse = unchecked((int)0x8A150101);
    public const int InstallInProgress = unchecked((int)0x8A150102);
    public const int InstallFileInUse = unchecked((int)0x8A150103);
    public const int InstallMissingDependency = unchecked((int)0x8A150104);
    public const int InstallDiskFull = unchecked((int)0x8A150105);
    public const int InstallNoNetwork = unchecked((int)0x8A150107);
    public const int RebootRequiredToFinish = unchecked((int)0x8A150109);
    public const int RebootRequiredForInstall = unchecked((int)0x8A15010A);
    public const int RebootInitiated = unchecked((int)0x8A15010B);
    public const int CancelledByUser = unchecked((int)0x8A15010C);
    public const int InstallAlreadyInstalled = unchecked((int)0x8A15010D);
    public const int InstallDowngrade = unchecked((int)0x8A15010E);
    public const int BlockedByPolicy = unchecked((int)0x8A15010F);
    public const int InstallPackageInUseByApplication = unchecked((int)0x8A150111);
    public const int ErrorCancelled = 1223;                                   // ERROR_CANCELLED (e.g. UAC declined)
    public const int HresultCancelled = unchecked((int)0x800704C7);           // HRESULT_FROM_WIN32(ERROR_CANCELLED)

    public static string Hex(int code) => "0x" + code.ToString("X8", CultureInfo.InvariantCulture);

    public static bool RestartNeeded(int code) => code is RebootRequiredToFinish or RebootRequiredForInstall or RebootInitiated;
    public static bool Cancelled(int code) => code is CancelledByUser or ErrorCancelled or HresultCancelled;

    /// <summary>Plain-language reason for a failed install/upgrade (null for success and restart-needed).</summary>
    public static (string Code, string Message)? Explain(int code) => code switch
    {
        0 => null,
        _ when RestartNeeded(code) => null,
        _ when Cancelled(code) => ("cancelled_by_user", "The installation was cancelled (the installer or Windows' permission prompt was closed or declined)."),
        HashMismatch => ("hash_mismatch", "winget refused the download because its checksum didn't match the package manifest. Nothing was installed from it; that is a safety stop, not something to work around."),
        NoApplicableInstaller => ("no_applicable_installer", "This package has no installer for this PC with the chosen scope. If it only installs for all users, you can approve the all-users (administrator) install instead."),
        PackageAgreementsNotAccepted => ("agreements_not_accepted", "The package has terms that must be accepted first. I can show them to you in a new approval."),
        SourceAgreementsNotAccepted => ("source_agreements_not_accepted", "The source's terms haven't been accepted on this PC. You can accept them yourself by running a winget search for that source once."),
        PackageAlreadyInstalled or InstallAlreadyInstalled => ("already_installed", "It's already installed. I can update it instead."),
        UpdateNotApplicable => ("no_update_available", "winget found no applicable update for this package."),
        InstallDowngrade => ("downgrade_refused", "That would install an older version than the one on this PC."),
        BlockedByPolicy => ("blocked_by_policy", "Your organisation's policy blocks this installation."),
        InstallInProgress => ("install_in_progress", "Another installation is running. Try again when it finishes."),
        InstallPackageInUse or InstallFileInUse or InstallPackageInUseByApplication => ("package_in_use", "The app is in use. Close it and try again."),
        InstallDiskFull => ("disk_full", "There isn't enough free disk space."),
        InstallNoNetwork => ("no_network", "The download needs an internet connection."),
        InstallMissingDependency => ("missing_dependency", "A required component is missing."),
        NoApplicationsFound or NoManifestFound => ("package_not_found", "winget couldn't find that exact package and version any more."),
        _ => ("install_failed", $"winget reported an error ({Hex(code)})."),
    };
}

// ---------------------------------------------------------------- output parsing (untrusted text) ----------------

/// <summary>Cleans winget console output: progress redraws (\r), VT escape sequences and control characters.</summary>
public static class WingetText
{
    private static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07]*\x07", RegexOptions.CultureInvariant);

    /// <summary>One output line; <see cref="Tainted"/> when a carriage return was embedded in real text (not winget's
    /// spinner redraw), i.e. a value tried to overwrite what is displayed. Tainted lines are parse failures.</summary>
    public readonly record struct Line(string Text, bool Tainted);

    // winget redraws a spinner (- \\ | /) and download progress bars (blocks, digits, "MB / 3 MB", "%") with \r; nothing else
    private static readonly Regex Progress = new(@"\A[\s\u2580-\u259F\d.,/%]*(?:[KMG]?B)?[\s\u2580-\u259F\d.,/%]*(?:[KMG]?B)?\s*\z", RegexOptions.CultureInvariant);
    private static bool Spinner(string segment) => segment.Trim() is var t && (t.Length <= 1 && t.All(c => c is '-' or '\\' or '|' or '/') || Progress.IsMatch(t));

    public static IReadOnlyList<Line> Lines(string output)
    {
        var text = Ansi.Replace(output ?? "", "");
        var lines = new List<Line>();
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var segments = raw.Split('\r');
            // only spinner frames ("-", "\\", "|", "/", blank) may be overwritten; any other text before a \r is an attack or garbage
            var tainted = segments.Length > 1 && segments[..^1].Any(seg => !Spinner(seg));
            var line = segments[^1];
            var sb = new StringBuilder(line.Length);
            foreach (var c in line) if (!char.IsControl(c) || c == '\t') sb.Append(c == '\t' ? ' ' : c);
            lines.Add(new Line(sb.ToString().TrimEnd(), tainted));
        }
        return lines;
    }

    /// <summary>Terminal cell width of a character (East Asian wide/fullwidth = 2, combining marks = 0).</summary>
    public static int Width(string s, int i)
    {
        var c = s[i];
        if (char.IsLowSurrogate(c)) return 0;
        if (char.IsHighSurrogate(c)) return 2;
        var cat = CharUnicodeInfo.GetUnicodeCategory(c);
        if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return 0;
        return c is >= 'ᄀ' and <= 'ᅟ' or >= '⺀' and <= '꓏' or >= '가' and <= '힣' or >= '豈' and <= '﫿'
            or >= '︰' and <= '﹏' or >= '＀' and <= '｠' or >= '￠' and <= '￦' ? 2 : 1;
    }
}

/// <summary>
/// Parses winget's table output (search, list). Columns are found from the header line that sits above a line of dashes;
/// cells are cut by display width. Rows whose values don't validate are dropped by the callers, never "repaired".
/// </summary>
public static class WingetTable
{
    public static IReadOnlyList<IReadOnlyList<string>> Parse(string output, out int headerColumns)
    {
        headerColumns = 0;
        var all = WingetText.Lines(output);
        var lines = all.Select(l => l.Text).ToList();
        var dash = -1;
        for (var i = 1; i < lines.Count; i++)
            if (lines[i].Length >= 10 && lines[i].All(c => c == '-')) { dash = i; break; }
        if (dash < 1 || all[dash - 1].Tainted) return [];
        var header = lines[dash - 1];
        var starts = new List<int>();
        var col = 0;
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) starts.Add(col);
            col += WingetText.Width(header, i);
        }
        headerColumns = starts.Count;
        if (starts.Count < 3) return [];
        var rows = new List<IReadOnlyList<string>>();
        for (var r = dash + 1; r < lines.Count; r++)
        {
            var line = lines[r];
            if (line.Trim().Length == 0) break;                      // the table ends at the first empty line
            if (all[r].Tainted) continue;                            // a row that overwrote itself is dropped, never repaired
            var cells = new string[starts.Count];
            var sb = new StringBuilder();
            var cell = 0; col = 0;
            for (var i = 0; i < line.Length; i++)
            {
                while (cell + 1 < starts.Count && col >= starts[cell + 1]) { cells[cell] = sb.ToString().Trim(); sb.Clear(); cell++; }
                sb.Append(line[i]);
                col += WingetText.Width(line, i);
            }
            cells[cell] = sb.ToString().Trim();
            for (var k = cell + 1; k < cells.Length; k++) cells[k] = "";
            rows.Add(cells);
        }
        return rows;
    }
}

/// <summary>One row of <c>winget search</c> (name, id, version as reported; untrusted).</summary>
public sealed record PackageSearchHit(string Name, string Id, string? Version);

/// <summary>One row of <c>winget list</c> for an exact id.</summary>
public sealed record InstalledPackage(string Name, string Id, string? Version, string? Available);

public static class WingetParsers
{
    public static IReadOnlyList<PackageSearchHit> Search(string output, string source, out int dropped)
    {
        dropped = 0;
        var hits = new List<PackageSearchHit>();
        foreach (var row in WingetTable.Parse(output, out _))
        {
            var id = row[1];
            if (id.Contains('…') || !PackagePolicy.IsValidId(id, source)) { dropped++; continue; }
            var v = row[2];
            hits.Add(new PackageSearchHit(row[0], id, PackagePolicy.IsValidVersion(v) ? v : null));
        }
        return hits;
    }

    /// <summary>The row for exactly <paramref name="id"/> (winget ids are case-insensitive), or null if not installed.</summary>
    public static InstalledPackage? ListRow(string output, string id)
    {
        foreach (var row in WingetTable.Parse(output, out _))
        {
            if (!string.Equals(row[1], id, StringComparison.OrdinalIgnoreCase)) continue;
            var v = row[2].Trim();
            // columns: Name Id Version [Available] [Source]; a 4th cell that is a source name is not a version
            var avail = row.Count >= 4 && !PackagePolicy.KnownSources.Contains(row[3].Trim()) ? row[3].Trim() : null;
            return new InstalledPackage(row[0], row[1], v.Length == 0 ? null : v, string.IsNullOrEmpty(avail) || !PackagePolicy.IsValidVersion(avail) ? null : avail);
        }
        return null;
    }

    private static readonly Regex FoundLine = new(@"\A\S+\s+(?<name>.*?)\s*\[(?<id>[^\[\]\s]+)\]\z", RegexOptions.CultureInvariant);

    /// <summary>Parses <c>winget show</c> in English or any display language winget is translated into (<see cref="WingetLabels"/>).</summary>
    public static PackageManifest? Show(string output)
    {
        var parsed = WingetText.Lines(output);
        if (parsed.Any(l => l.Tainted)) return null;                 // a field that overwrote other text: refuse the whole answer
        var lines = parsed.Select(l => l.Text).ToList();
        string? id = null, name = null;
        var top = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0) continue;
            if (id is null)
            {
                var m = FoundLine.Match(line.Trim());
                if (m.Success) { id = m.Groups["id"].Value; name = m.Groups["name"].Value; }
                continue;
            }
            var indented = line.StartsWith(' ');
            if (!indented)
            {
                var colon = WingetLabels.LabelColon(line);
                if (colon <= 0) { section = null; continue; }
                var key = WingetLabels.Canonical(line[..colon]);
                var value = line[(colon + 1)..].Trim();
                if (top.ContainsKey(key) || sections.ContainsKey(key)) return null;   // duplicate key: ambiguous, refuse
                if (value.Length == 0) { section = key; sections[key] = []; }
                else { section = null; top[key] = value; }
            }
            else if (section is not null)
            {
                var item = line.Trim();
                // translated labels inside the Installer section become the English ones ("Installer Type: …")
                if (section.Equals("Installer", StringComparison.OrdinalIgnoreCase) && WingetLabels.LabelColon(item) is > 0 and var ic)
                    item = WingetLabels.Canonical(item[..ic]) + ":" + item[(ic + 1)..];
                // a key inside a section (Installer Url, Pricing, …) may appear only once
                var c = item.IndexOf(':');
                if (c > 0 && !section.Equals("Tags", StringComparison.OrdinalIgnoreCase) && !section.Equals("Dependencies", StringComparison.OrdinalIgnoreCase)
                    && !section.Equals("Agreements", StringComparison.OrdinalIgnoreCase)
                    && sections[section].Any(e => e.IndexOf(':') == c && e[..c].Equals(item[..c], StringComparison.OrdinalIgnoreCase))) return null;
                sections[section].Add(item);
            }
        }
        if (id is null) return null;
        string? T(string k) => top.TryGetValue(k, out var v) && v.Length > 0 ? v : null;
        string? Sub(string sec, string key)
        {
            if (!sections.TryGetValue(sec, out var list)) return null;
            foreach (var l in list)
            {
                var c = l.IndexOf(':');
                if (c > 0 && l[..c].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { var v = l[(c + 1)..].Trim(); return v.Length > 0 ? v : null; }
            }
            return null;
        }
        return new PackageManifest(
            id, name ?? id, T("Version"), T("Publisher"), Url(T("Publisher Url")), Url(T("Homepage")), T("License"), Url(T("License Url")),
            T("Description") ?? T("Short Description"), T("Copyright"),
            Sub("Installer", "Installer Type"), Url(Sub("Installer", "Installer Url")), Sha(Sub("Installer", "Installer SHA256")),
            Sub("Agreements", "Pricing"), Sub("Agreements", "Free Trial"),
            sections.TryGetValue("Agreements", out var ag) ? ag : [],
            sections.TryGetValue("Dependencies", out var dep) ? dep : [],
            sections.TryGetValue("Tags", out var tags) ? tags : []);
    }

    private static string? Url(string? s) =>
        s is not null && Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.AbsoluteUri : null;

    private static string? Sha(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit) ? s.ToLowerInvariant() : null;
}

/// <summary>What <c>winget show</c> reported for one exact package version (all third-party text: untrusted).</summary>
public sealed record PackageManifest(
    string Id, string Name, string? Version, string? Publisher, string? PublisherUrl, string? Homepage, string? License, string? LicenseUrl,
    string? Description, string? Copyright, string? InstallerType, string? InstallerUrl, string? InstallerSha256,
    string? Pricing, string? FreeTrial, IReadOnlyList<string> Agreements, IReadOnlyList<string> Dependencies, IReadOnlyList<string> Tags)
{
    /// <summary>The fields an approval binds: a change in any of them after approval means the user didn't approve it.</summary>
    public string BindingText() => string.Join("\n", Id, Name, Version, Publisher, PublisherUrl, Homepage, License, LicenseUrl, Copyright,
        InstallerType, InstallerUrl, InstallerSha256, Pricing, FreeTrial, string.Join("|", Agreements), string.Join("|", Dependencies),
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes((Description ?? "") + "\u0001" + string.Join("|", Tags)))));

    public string? InstallerHost => InstallerUrl is not null && Uri.TryCreate(InstallerUrl, UriKind.Absolute, out var u) ? u.Host : null;
}

/// <summary>Free, paid or unknown — a labelled heuristic from what the manifest says, never a promise.</summary>
public static class PackageCost
{
    private static readonly Regex PaidWords = new(@"\b(?:trial|paid|purchase|subscription|commercial|shareware|freemium|in-app purchases?|premium|pro version|license key|evaluation)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FreeLicence = new(@"\b(?:MIT|GPL|LGPL|AGPL|Apache|BSD|MPL|ISC|Unlicense|Zlib|CC0|EPL|Freeware|Free(?:\s+for\s+personal\s+use)?|Open[- ]?source|Public Domain|WTFPL|Artistic)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static (string Kind, string Note) Classify(PackageManifest m)
    {
        if (m.Pricing is { } p && !p.Equals("Free", StringComparison.OrdinalIgnoreCase))
            return ("paid_or_trial", $"The store lists its pricing as \"{p}\"; it may cost money.");
        if (m.FreeTrial is { } ft && ft.StartsWith("Yes", StringComparison.OrdinalIgnoreCase))
            return ("paid_or_trial", "It has a free trial, so it may need to be bought later.");
        var text = string.Join(" ", m.License, m.Description, m.Name, string.Join(" ", m.Tags));
        if (PaidWords.Match(text) is { Success: true } w)
            return ("paid_or_trial", $"Its details mention \"{w.Value}\"; it may be paid, a trial or have paid features.");
        if (m.License is { } l && FreeLicence.IsMatch(l))
            return ("free_licence", $"Licence: {l} (as the package reports it).");
        if (m.Pricing is { } free)
            return ("free_listed", $"The store lists its pricing as \"{free}\".");
        return ("unknown", "The package doesn't say whether it's free; check the publisher's page before installing.");
    }
}

/// <summary>Compares winget version strings segment by segment (numbers numerically, text ordinally). Unknown → null.</summary>
public static class PackageVersions
{
    public static int? Compare(string? a, string? b)
    {
        if (!PackagePolicy.IsValidVersion(a) || !PackagePolicy.IsValidVersion(b)) return null;
        var x = a!.Split('.', '-', '+', '_');
        var y = b!.Split('.', '-', '+', '_');
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var p = i < x.Length ? x[i] : "0";
            var q = i < y.Length ? y[i] : "0";
            int c;
            if (long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var pn) && long.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out var qn)) c = pn.CompareTo(qn);
            else c = string.CompareOrdinal(p, q);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }

    /// <summary>Same version, allowing "1.2" = "1.2.0.0".</summary>
    public static bool Same(string? a, string? b) => Compare(a, b) == 0;
}
