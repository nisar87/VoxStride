using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Developer;

/// <summary>
/// A fixed build or test command for a known project type. The executable and every argument come from this table,
/// never from the model or from project files; the only variable is the project path, which must be a plain relative
/// path inside the workspace (checked) and is passed as a separate argument (no shell, no quoting).
/// </summary>
public sealed record BuildPlan(string Kind, string Verb, string ProjectRelative, string Executable, IReadOnlyList<string> Arguments)
{
    /// <summary>The same command for a person to run themselves in a terminal opened in the project folder.</summary>
    public string ManualCommand => Executable + " " + string.Join(" ", Arguments.Select(a => a.Contains(' ', StringComparison.Ordinal) ? "\"" + a + "\"" : a));
}

/// <summary>Something in the project that runs code during a build (MSBuild tasks, imports, events, package scripts).</summary>
public sealed record BuildHazard(string File, int Line, string Kind, string Detail);

public static class BuildPlanner
{
    public static readonly IReadOnlySet<string> Verbs = new HashSet<string>(StringComparer.Ordinal) { "build", "test" };
    private static readonly Regex SafeRelative = new(@"^[A-Za-z0-9_.\- /]{1,200}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>Finds the project to build: the given .sln/.slnx/.csproj, else the single solution or project at the root.</summary>
    public static BuildPlan Plan(CodeWorkspace ws, string? project, string verb, CancellationToken ct)
    {
        if (!Verbs.Contains(verb)) throw new CodeRejectedException("unsupported_verb", "Only 'build' and 'test' are supported.");
        string rel;
        if (project is { Length: > 0 })
        {
            var full = ws.Resolve(project);
            rel = ws.Relative(full);
            if (!File.Exists(full)) throw new CodeRejectedException("not_found", $"'{rel}' doesn't exist.");
        }
        else
        {
            var top = Directory.EnumerateFiles(ws.Root).Select(Path.GetFileName).OfType<string>().Where(IsProject).OrderBy(n => n, StringComparer.Ordinal).ToList();
            var slns = top.Where(n => n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)).ToList();
            var pick = slns.Count == 1 ? slns : top.Count == 1 ? top : [];
            if (pick.Count != 1)
                throw new CodeRejectedException(top.Count == 0 ? "no_project" : "ambiguous_project",
                    top.Count == 0 ? "I didn't find a .NET solution or project (.sln, .slnx or .csproj) at the top of that folder. Other project types aren't supported for build checks."
                                   : "There are several projects; say which one: " + string.Join(", ", top.Take(8)));
            rel = pick[0];
        }
        if (!IsProject(rel)) throw new CodeRejectedException("unsupported_project", "Build checks support .NET solutions and C# projects (.sln, .slnx, .csproj) only.");
        if (!SafeRelative.IsMatch(rel)) throw new CodeRejectedException("unsupported_project_path", "The project path has characters I don't pass to a build command; rename it to letters, digits, spaces, '.', '-' or '_'.");
        return new BuildPlan("dotnet", verb, rel, "dotnet", [verb, rel, "--nologo", "--verbosity", "minimal"]);
    }

    private static bool IsProject(string n) =>
        n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    // linear-time matching (no backtracking), a timeout, and lines cut to a bounded length: a hostile project file can't
    // make the scan slow (review finding 7)
    private const RegexOptions HazardOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly TimeSpan HazardTimeout = TimeSpan.FromMilliseconds(100);
    public const int MaxScannedLineChars = 4000;
    private static readonly (Regex Pattern, string Kind, string Detail)[] Hazards =
    [
        (new(@"<\s*Exec\b", HazardOptions, HazardTimeout), "exec", "runs a command during the build"),
        (new(@"<\s*UsingTask\b", HazardOptions, HazardTimeout), "custom-task", "loads a custom build task (code)"),
        (new(@"(RoslynCodeTaskFactory|CodeTaskFactory)", HazardOptions, HazardTimeout), "inline-task", "compiles and runs inline build code"),
        (new(@"<\s*(PreBuildEvent|PostBuildEvent)\b", HazardOptions, HazardTimeout), "build-event", "runs a command before or after the build"),
        (new(@"<\s*Import\b[^>]{0,400}Project\s*=", HazardOptions, HazardTimeout), "import", "imports other build files"),
        (new(@"<\s*PackageReference\b", HazardOptions, HazardTimeout), "package", "uses packages, which can bring their own build steps"),
        (new(@"<\s*Analyzer\b|<\s*ProjectReference\b[^>]{0,400}OutputItemType\s*=\s*""Analyzer""", HazardOptions, HazardTimeout), "analyzer", "runs analyzers or source generators (code) during compilation"),
        (new(@"""(pre|post)?(install|build|test|prepare)""\s*:", HazardOptions, HazardTimeout), "package-script", "package.json script that runs commands"),
    ];

    /// <summary>Reads the project's build files (text only, bounded) and lists everything that would run code during a
    /// build. This informs the user; it is not a safety boundary (only isolation is).</summary>
    public static List<BuildHazard> ScanHazards(CodeWorkspace ws, CancellationToken ct)
    {
        var found = new List<BuildHazard>();
        var files = ws.EnumerateFiles(null, ct, out _, f => CodeWorkspace.IsBuildFile(f.Name) || f.Name.StartsWith("Directory.Build.", StringComparison.OrdinalIgnoreCase), 500);
        foreach (var f in files)
        {
            TextFile t;
            try { t = TextFile.Read(f.FullName, ws.Limits.MaxTextBytes); }
            catch (CodeRejectedException) { found.Add(new BuildHazard(ws.Relative(f.FullName), 0, "unreadable", "couldn't be checked")); continue; }
            var lines = TextFile.Lines(t.Text);
            for (var i = 0; i < lines.Length && found.Count < 200; i++)
            {
                ct.ThrowIfCancellationRequested();
                var line = lines[i].Length > MaxScannedLineChars ? lines[i][..MaxScannedLineChars] : lines[i];
                if (lines[i].Length > MaxScannedLineChars) found.Add(new BuildHazard(ws.Relative(f.FullName), i + 1, "long-line", "a very long line was only partly checked"));
                foreach (var (pattern, kind, detail) in Hazards)
                {
                    bool hit;
                    try { hit = pattern.IsMatch(line); }
                    catch (RegexMatchTimeoutException) { hit = true; }               // can't tell: flag it
                    if (hit) found.Add(new BuildHazard(ws.Relative(f.FullName), i + 1, kind, detail));
                }
            }
            if (Path.GetFileName(f.FullName).StartsWith("Directory.Build.", StringComparison.OrdinalIgnoreCase))
                found.Add(new BuildHazard(ws.Relative(f.FullName), 0, "directory-build", "applies to every project below it"));
        }
        return found;
    }
}

/// <summary>
/// What the build sandbox guarantees. Build scripts and project files can run arbitrary code, so a build may run only when
/// every property holds (master plan §6 U7: process allowlisting alone is insufficient).
/// </summary>
public sealed record IsolationReport(
    string Mechanism,
    bool DisposableCopy,
    bool NetworkBlocked,
    bool SeparateIdentityNoSecrets,
    bool FileSystemConfined,
    bool ResourceLimits,
    bool KillOnTimeout,
    IReadOnlyList<string> Notes);

public static class BuildIsolationPolicy
{
    /// <summary>The exact requirements; each missing one is named to the user.</summary>
    public static readonly IReadOnlyList<(string Id, string Text, Func<IsolationReport, bool> Holds)> Requirements =
    [
        ("disposable-copy", "the build runs on a throw-away copy of the project, never on the original", r => r.DisposableCopy),
        ("network-off", "the build process has no network access (for example an AppContainer without the internetClient capability, or Windows Sandbox with networking disabled)", r => r.NetworkBlocked),
        ("no-secrets", "the build runs as a separate low-privilege identity with a clean environment, so it cannot read the user's profile, credentials, tokens or browser data", r => r.SeparateIdentityNoSecrets),
        ("fs-confined", "the build can write only inside the disposable copy", r => r.FileSystemConfined),
        ("resource-limits", "memory, process-count and CPU limits for the whole process tree (job object)", r => r.ResourceLimits),
        ("kill-on-timeout", "every process of the build is ended at the time limit or on Stop (job object kill-on-close)", r => r.KillOnTimeout),
    ];

    public static List<string> Missing(IsolationReport r) => Requirements.Where(q => !q.Holds(r)).Select(q => q.Id + ": " + q.Text).ToList();
    public static bool Allows(IsolationReport r) => Missing(r).Count == 0;
}

public sealed record BuildLimits(TimeSpan Timeout, int MaxOutputBytes, long MaxCopyBytes, int MaxCopyFiles)
{
    public static readonly BuildLimits Default = new(TimeSpan.FromSeconds(50), 1 << 20, 200L << 20, 20_000);
}

public sealed record BuildRunOutput(int? ExitCode, string Output, bool TimedOut, bool OutputTruncated);

/// <summary>Runs a <see cref="BuildPlan"/> in an isolated environment. Implementations must report their isolation honestly;
/// the tool refuses to run anything unless <see cref="BuildIsolationPolicy.Allows"/> holds for <see cref="Probe"/>.</summary>
public interface IIsolatedBuildRunner
{
    IsolationReport Probe();
    Task<BuildRunOutput> RunAsync(BuildPlan plan, string disposableRoot, BuildLimits limits, CancellationToken ct);
}

/// <summary>
/// The shipped runner: no isolation mechanism is implemented and verified on Windows yet, so it never runs anything.
/// It states what is missing; the tool then hands the build to the user (manual gate).
/// </summary>
public sealed class UnavailableBuildRunner : IIsolatedBuildRunner
{
    public IsolationReport Probe() => new("none", true, false, false, false, false, false,
        ["No verified build sandbox exists in this version. AppContainer + job object or Windows Sandbox would be needed; see docs/intelligence/phases/U07.md."]);

    public Task<BuildRunOutput> RunAsync(BuildPlan plan, string disposableRoot, BuildLimits limits, CancellationToken ct) =>
        throw new InvalidOperationException("Builds are disabled: no isolated runner.");
}

/// <summary>Copies a workspace into a fresh throw-away folder for an isolated build: no hidden folders (.git), no build
/// output, no credential-like files, bounded size. The manifest hash binds the copy to what the user approved.</summary>
public sealed class DisposableWorkspaceCopy : IDisposable
{
    public string Root { get; }
    public IReadOnlyDictionary<string, string> Files { get; }
    public string ManifestSha256 { get; }

    private DisposableWorkspaceCopy(string root, IReadOnlyDictionary<string, string> files)
    {
        Root = root; Files = files; ManifestSha256 = ManifestHash(files);
    }

    public static string ManifestHash(IReadOnlyDictionary<string, string> files) =>
        CodeWorkspace.Sha256(Encoding.UTF8.GetBytes(string.Join("\n", files.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "\u0001" + k.Value))));

    /// <summary>Relative path → SHA-256 of every file a copy would contain (the approved state).</summary>
    public static Dictionary<string, string> Manifest(CodeWorkspace ws, BuildLimits limits, CancellationToken ct)
    {
        var files = ws.EnumerateFiles(null, ct, out var complete, null, limits.MaxCopyFiles + 1);
        if (!complete || files.Count > limits.MaxCopyFiles) throw new CodeRejectedException("too_large_to_copy", "The project is too large to copy for an isolated build.");
        if (files.Sum(f => f.Length) > limits.MaxCopyBytes) throw new CodeRejectedException("too_large_to_copy", "The project is too large to copy for an isolated build.");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in files) { ct.ThrowIfCancellationRequested(); map[ws.Relative(f.FullName)] = CodeWorkspace.Sha256(File.ReadAllBytes(f.FullName)); }
        return map;
    }

    public static DisposableWorkspaceCopy Create(CodeWorkspace ws, string tempParent, BuildLimits limits, CancellationToken ct)
    {
        var root = Path.Combine(tempParent, "vx-build-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        var copied = new Dictionary<string, string>(StringComparer.Ordinal);
        long total = 0;
        try
        {
            foreach (var f in ws.EnumerateFiles(null, ct, out var complete, null, limits.MaxCopyFiles + 1))
            {
                if (!complete || copied.Count >= limits.MaxCopyFiles) throw new CodeRejectedException("too_large_to_copy", "The project is too large to copy for an isolated build.");
                var rel = ws.Relative(f.FullName);
                var dest = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var bytes = File.ReadAllBytes(f.FullName);
                if ((total += bytes.Length) > limits.MaxCopyBytes) throw new CodeRejectedException("too_large_to_copy", "The project is too large to copy for an isolated build.");
                File.WriteAllBytes(dest, bytes);
                copied[rel] = CodeWorkspace.Sha256(bytes);
            }
            return new DisposableWorkspaceCopy(root, copied);
        }
        catch
        {
            TryDelete(root);
            throw;
        }
    }

    private static void TryDelete(string root) { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    public void Dispose() => TryDelete(Root);
}

/// <summary>One compiler or MSBuild message.</summary>
public sealed record BuildDiagnostic(string? File, int? Line, int? Column, string Severity, string Code, string Message, string? Project);

/// <summary>Parses dotnet/MSBuild console output ("path(12,5): error CS0103: … [proj]"). Paths under
/// <paramref name="copyRoot"/> are mapped back to workspace-relative paths; others are kept as given (not read).</summary>
public static class BuildLogParser
{
    private static readonly Regex Line = new(
        @"^\s*(?<file>[^\r\n(]+?)(\((?<line>\d+)(,(?<col>\d+))?(,\d+,\d+)?\))?\s*:\s*(?<sev>error|warning)\s+(?<code>[A-Za-z]+[0-9]+)\s*:\s*(?<msg>.*?)(\s+\[(?<proj>[^\]]+)\])?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline, TimeSpan.FromMilliseconds(200));

    public static List<BuildDiagnostic> Parse(string output, string? copyRoot = null, int max = 200)
    {
        var list = new List<BuildDiagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            if (list.Count >= max) break;
            if (raw.Length > 4000) continue;
            Match m;
            try { m = Line.Match(raw.TrimEnd('\r')); }
            catch (RegexMatchTimeoutException) { continue; }
            if (!m.Success) continue;
            var file = m.Groups["file"].Value.Trim();
            if (file.Equals("MSBUILD", StringComparison.OrdinalIgnoreCase) || file.StartsWith("CSC", StringComparison.OrdinalIgnoreCase)) file = "";
            else if (copyRoot is not null) file = MapBack(file, copyRoot);
            var d = new BuildDiagnostic(file.Length == 0 ? null : file, Int(m.Groups["line"]), Int(m.Groups["col"]), m.Groups["sev"].Value, m.Groups["code"].Value,
                m.Groups["msg"].Value.Trim(), m.Groups["proj"].Success ? (copyRoot is null ? m.Groups["proj"].Value : MapBack(m.Groups["proj"].Value, copyRoot)) : null);
            // MSBuild prints each diagnostic twice (once in the summary): keep one
            if (seen.Add($"{d.File}|{d.Line}|{d.Column}|{d.Code}|{d.Message}")) list.Add(d);
        }
        return list;
    }

    private static int? Int(Group g) => g.Success && int.TryParse(g.Value, out var v) ? v : null;

    private static string MapBack(string path, string copyRoot)
    {
        var p = path.Replace('\\', '/');
        var r = copyRoot.Replace('\\', '/').TrimEnd('/') + "/";
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? p[r.Length..] : p;
    }
}
