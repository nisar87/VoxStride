using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VoxStride.Core.Policy;
using VoxStride.Core.Tools;

namespace VoxStride.Core.Developer;

/// <summary>Bounds for every workspace operation (U7). Hostile or huge repositories cannot exhaust memory or time.</summary>
public sealed record CodeLimits
{
    public static readonly CodeLimits Default = new();
    /// <summary>Most directory entries looked at by one listing or search.</summary>
    public int MaxEntriesScanned { get; init; } = 20_000;
    public int MaxDepth { get; init; } = 16;
    public TimeSpan MaxScanTime { get; init; } = TimeSpan.FromSeconds(6);
    /// <summary>Largest text file that is read, searched or patched.</summary>
    public int MaxTextBytes { get; init; } = 1 << 20;
    public int MaxPatchFiles { get; init; } = 20;
    public int MaxEditsPerFile { get; init; } = 50;
    /// <summary>Largest line count the exact diff runs on; bigger files get a whole-file diff.</summary>
    public int MaxDiffLines { get; init; } = 20_000;
    /// <summary>Edit-distance budget of the diff (Myers D); beyond it the diff falls back to one replacement hunk.</summary>
    public int MaxDiffEdits { get; init; } = 2_000;
}

/// <summary>A refused workspace request: the code is shown to the model, the message to the user.</summary>
public sealed class CodeRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// A folder the user chose as a code workspace (repository or project). It must be inside the folders VoxStride may use
/// (<see cref="FileScope"/>) and cannot be one of those top-level folders itself. Every path the tools accept is relative
/// to it and is re-checked with <see cref="PathPolicy"/> (no traversal, links, hidden or system items, alternate streams).
/// Build output and dependency folders are skipped; files that look like credentials are never read or written.
/// </summary>
public sealed class CodeWorkspace
{
    public string Root { get; }
    public CodeLimits Limits { get; }
    private readonly FileScope _scope;

    private CodeWorkspace(FileScope scope, string root, CodeLimits limits) { _scope = scope; Root = root; Limits = limits; }

    private static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Folders never listed, searched or copied: build output, dependencies, IDE state.</summary>
    public static readonly IReadOnlySet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    { "bin", "obj", "node_modules", "packages", "TestResults", "artifacts", "dist", "out", "target", "__pycache__", "venv" };

    /// <summary>File names that hold credentials or keys. Never read, searched, patched or copied.</summary>
    private static readonly Regex SecretName = new(
        @"(^|[\\/])(" +
        @"id_(rsa|dsa|ecdsa|ed25519)(\.pub)?|secrets?\.(json|ya?ml|xml|txt|ini|toml)|credentials?(\.(json|xml|txt|ini|ya?ml|csv))?|\.env(\.[a-z0-9_-]+)?" +
        @"|[^\\/]*\.(pfx|p12|p8|pem|key|der|snk|kdbx|keystore|jks|publishsettings|pubxml\.user|ppk|ovpn|rdp|tfvars|tfstate(\.backup)?|kubeconfig|htpasswd)" +
        @"|appsettings[^\\/]*\.json|local\.settings\.json|client_secrets?[^\\/]*\.json|service-?account[^\\/]*\.json|serviceaccountkey[^\\/]*\.json|[^\\/]*firebase-adminsdk[^\\/]*\.json" +
        @"|google-services\.json|web\.config|app\.config|connectionstrings?\.config|wp-config\.php|kubeconfig|\.?netrc|nuget\.config|\.npmrc|\.yarnrc(\.yml)?|\.pypirc|\.git-credentials|\.dockercfg|config\.json\.dockerconfig|token(s)?\.(txt|json)" +
        @")$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool IsSecretLike(string relativeOrName) => SecretName.IsMatch(relativeOrName.Replace('\\', '/'));

    /// <summary>Executables, Windows script hosts and other files Windows runs or opens as programs: never created or changed
    /// by a patch (no script writer).</summary>
    public static readonly IReadOnlySet<string> NeverWrittenExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".sys", ".drv", ".cpl", ".ocx", ".msc", ".msp", ".mst",
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1", ".vbs", ".vbe", ".js_", ".jse", ".wsf", ".wsh", ".wsc", ".ws", ".sct", ".hta", ".chm", ".jar",
        ".lnk", ".url", ".reg", ".scf", ".pif", ".inf", ".application", ".appref-ms", ".gadget", ".settingcontent-ms", ".library-ms", ".xll", ".xlam", ".ppam",
    };

    /// <summary>Source files that run when someone executes them directly (scripts in a general-purpose language). They
    /// can be patched (they are normal source code) but are called out first in the approval.</summary>
    public static bool IsRunnableScript(string relative) =>
        Path.GetExtension(relative).ToLowerInvariant() is ".js" or ".mjs" or ".cjs" or ".py" or ".pyw" or ".sh" or ".bash" or ".zsh" or ".rb" or ".pl" or ".php" or ".ts" or ".mts" or ".cts";

    /// <summary>Files whose content runs or is obeyed during a build, restore, test run, debug launch or package install
    /// (MSBuild targets and response files, launch profiles, package-manager hooks, build scripts, test bootstraps).
    /// Changes to them are listed first and in full in the approval.</summary>
    public static bool IsBuildFile(string relative)
    {
        var name = Path.GetFileName(relative).ToLowerInvariant();
        var ext = Path.GetExtension(name);
        var parent = Path.GetFileName(Path.GetDirectoryName(relative.Replace('\\', '/')) ?? "").ToLowerInvariant();
        return ext is ".csproj" or ".fsproj" or ".vbproj" or ".vcxproj" or ".proj" or ".props" or ".targets" or ".sln" or ".slnx" or ".rsp" or ".user" or ".tasks" or ".nuspec"
            || name is "package.json" or "global.json" or "makefile" or "cmakelists.txt" or "build.gradle" or "build.gradle.kts" or "settings.gradle" or "gradlew" or "gradlew.bat"
                or "setup.py" or "setup.cfg" or "pyproject.toml" or "conftest.py" or "tox.ini" or "noxfile.py" or "build.sh" or "build.ps1" or "build.cmd" or "build.cake" or "build.fsx"
                or "dockerfile" or "docker-compose.yml" or "docker-compose.yaml" or "launchsettings.json" or "tasks.json" or "launch.json" or ".pnpmfile.cjs" or ".yarnrc.yml"
                or "lerna.json" or "nx.json" or "turbo.json" or "rakefile" or "gemfile" or "cargo.toml" or "build.rs" or "pom.xml" or "vite.config.js" or "webpack.config.js"
                or "jest.config.js" or "babel.config.js" or ".babelrc"
            || (parent == "properties" && name == "launchsettings.json")
            || name.StartsWith("directory.build.", StringComparison.Ordinal) || name.StartsWith("directory.packages.", StringComparison.Ordinal);
    }

    public static CodeWorkspace Open(FileScope scope, string input, CodeLimits? limits = null)
    {
        if (!scope.TryResolve(input, out var root, out var err)) throw new CodeRejectedException("path_not_allowed", err);
        if (!Directory.Exists(root)) throw new CodeRejectedException("not_found", "I couldn't find that project folder.");
        if (scope.Roots.Any(r => string.Equals(PathPolicy.Normalize(Path.GetFullPath(r)), root, Cmp)))
            throw new CodeRejectedException("workspace_too_broad", "Choose the project folder itself, not a whole top-level folder like Documents.");
        return new CodeWorkspace(scope, root, limits ?? CodeLimits.Default);
    }

    /// <summary>Resolves a workspace-relative path ('src/Program.cs'). Absolute paths, '..', drive letters, alternate data
    /// streams and anything the scope policy refuses are rejected.</summary>
    public string Resolve(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 400) throw new CodeRejectedException("invalid_path", "No valid path was given.");
        var r = relative.Trim().Replace('\\', '/');
        if (r.StartsWith('/') || Path.IsPathRooted(r) || r.Contains(':', StringComparison.Ordinal))
            throw new CodeRejectedException("invalid_path", $"'{relative}' must be a path inside the project, like 'src/Program.cs'.");
        var parts = r.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ')))
            throw new CodeRejectedException("invalid_path", $"'{relative}' isn't a valid path inside the project.");
        if (parts.Any(p => p.StartsWith('.')))
            throw new CodeRejectedException("path_not_allowed", $"'{relative}' is a hidden (dot) file or folder, so I leave it alone.");
        if (parts.Any(p => Tools.CreateFolderTool.IsReservedName(Path.GetFileNameWithoutExtension(p)) || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0))
            throw new CodeRejectedException("invalid_path", $"'{relative}' isn't a valid Windows file name.");
        var full = Path.Combine([Root, .. parts]);
        var decision = _scope.Policy().Check(full, out var canonical);
        if (decision != PathDecision.Allowed || !PathPolicy.IsUnder(canonical, Root))
            throw new CodeRejectedException("path_not_allowed", decision switch
            {
                PathDecision.Hidden => $"'{relative}' is hidden (for example under .git), so I leave it alone.",
                PathDecision.ReparsePoint => $"'{relative}' goes through a link or junction, which I don't follow.",
                PathDecision.Protected or PathDecision.System => $"'{relative}' is a protected location.",
                _ => $"'{relative}' is outside the project or not allowed.",
            });
        if (IsSecretLike(r)) throw new CodeRejectedException("sensitive_file", $"'{relative}' looks like a credentials or key file, so I don't read or change it.");
        return canonical;
    }

    public string Relative(string full) => Path.GetRelativePath(Root, full).Replace('\\', '/');

    /// <summary>Walks the workspace breadth-first within the limits. Hidden/system items, links, skipped folders and
    /// credential-like files are left out. <paramref name="complete"/> is false when a limit stopped the walk.</summary>
    public List<FileInfo> EnumerateFiles(string? subfolder, CancellationToken ct, out bool complete, Func<FileInfo, bool>? filter = null, int maxResults = int.MaxValue)
    {
        var start = subfolder is { Length: > 0 } s ? Resolve(s) : Root;
        if (!Directory.Exists(start)) throw new CodeRejectedException("not_found", "That folder isn't in the project.");
        var deadline = DateTime.UtcNow + Limits.MaxScanTime;
        var result = new List<FileInfo>();
        var queue = new Queue<(DirectoryInfo Dir, int Depth)>();
        queue.Enqueue((new DirectoryInfo(start), 0));
        var scanned = 0;
        complete = true;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos("*", opts).OrderBy(e => e.Name, StringComparer.Ordinal).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; continue; }
            foreach (var e in entries)
            {
                if (++scanned > Limits.MaxEntriesScanned || DateTime.UtcNow > deadline) { complete = false; return result; }
                if (e.Name.StartsWith('.') || (e.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 || e.LinkTarget is not null) continue;
                if (e is DirectoryInfo d)
                {
                    if (SkippedFolders.Contains(d.Name)) continue;
                    if (depth + 1 > Limits.MaxDepth) { complete = false; continue; }
                    queue.Enqueue((d, depth + 1));
                }
                else if (e is FileInfo f && !IsSecretLike(Relative(f.FullName)) && (filter is null || filter(f)))
                {
                    result.Add(f);
                    if (result.Count >= maxResults) { complete = queue.Count == 0; return result; }
                }
            }
        }
        return result;
    }

    public static string Sha256(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
}

/// <summary>A decoded text file: strict UTF-8 (with or without BOM) only, no NUL bytes; line ending style remembered so a
/// patch writes the file back the way it was.</summary>
public sealed record TextFile(string Text, byte[] Bytes, string Sha256, bool Bom, string NewLine)
{
    private static readonly UTF8Encoding Strict = new(false, true);

    public static TextFile Read(string path, int maxBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new CodeRejectedException("not_found", "I couldn't find that file.");
        if (info.Length > maxBytes) throw new CodeRejectedException("too_large", $"That file is larger than {maxBytes / 1024} KB, so I don't read it whole.");
        byte[] bytes;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > maxBytes) throw new CodeRejectedException("too_large", $"That file is larger than {maxBytes / 1024} KB.");
            bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new CodeRejectedException("unreadable", "I couldn't open that file (" + ex.GetType().Name + ")."); }
        return Decode(bytes);
    }

    public static TextFile Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            throw new CodeRejectedException("unsupported_encoding", "That file is UTF-16 text; I only read and change UTF-8 text files.");
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var span = bom ? bytes.AsSpan(3) : bytes.AsSpan();
        if (span.IndexOf((byte)0) >= 0) throw new CodeRejectedException("binary", "That isn't a text file.");
        string text;
        try { text = Strict.GetString(span); }
        catch (DecoderFallbackException) { throw new CodeRejectedException("binary", "That file isn't UTF-8 text."); }
        int crlf = 0, lf = 0;
        for (var i = 0; i < text.Length; i++)
            if (text[i] == '\n') { if (i > 0 && text[i - 1] == '\r') crlf++; else lf++; }
        return new TextFile(text, bytes, CodeWorkspace.Sha256(bytes), bom, crlf > lf ? "\r\n" : "\n");
    }

    public byte[] Encode(string text)
    {
        var body = Strict.GetBytes(text);
        if (!Bom) return body;
        var all = new byte[body.Length + 3];
        all[0] = 0xEF; all[1] = 0xBB; all[2] = 0xBF;
        body.CopyTo(all, 3);
        return all;
    }

    public static string[] Lines(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines; // a final newline is not an extra empty line
    }
}

/// <summary>
/// Finds secrets inside otherwise ordinary text files (private key blocks, cloud/API tokens, passwords in settings) and
/// redacts them in what the code tools return. Reading and searching show "[redacted secret]" instead; the file itself
/// is not changed. Detection is pattern-based (it can miss unusual formats); the file-name deny list comes first.
/// </summary>
public static class SecretContent
{
    public const string Mask = "[redacted secret]";
    private static readonly Regex Begin = new(@"-----BEGIN [A-Z0-9 ]*(PRIVATE KEY|PRIVATE KEY BLOCK|CERTIFICATE REQUEST)-----", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(200));
    private static readonly Regex End = new(@"-----END [A-Z0-9 ]*(PRIVATE KEY|PRIVATE KEY BLOCK|CERTIFICATE REQUEST)-----", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(200));
    // Known credential formats (the whole match is the secret), then keyed values where only the value (group v) is the
    // secret and the setting's name (group k) stays readable. Keys in group "amb" (token, access key, api key) are common in
    // ordinary prose (a short order reference after the word "token"), so their values are masked only when credential-shaped.
    private static readonly Regex Token = new(
        @"(AKIA|ASIA)[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{40,}|xox[abpors]-[A-Za-z0-9-]{10,}|sk-(ant-|proj-)?[A-Za-z0-9_-]{20,}|AIza[0-9A-Za-z_-]{35}|ya29\.[0-9A-Za-z_-]{20,}" +
        @"|eyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}|(?<k>(AccountKey|SharedAccessKey|Password|Pwd)\s*=\s*)(?<v>[^;""'\s]{6,})" +
        @"|(?<k>(?i:(password|passwd|pwd|secret|client[_-]?secret|private[_-]?key|connection[_-]?string))[""']?\s*[:=]\s*[""']?)(?<v>[^\s""',;]{8,})" +
        @"|(?<k>(?i:(?<amb>api[_-]?key|access[_-]?key|token))[""']?\s*[:=]\s*[""']?)(?<v>[^\s""',;]{8,})",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(200));

    /// <summary>Lines are scanned in windows of this many characters, overlapping by <see cref="Overlap"/>, so a long line
    /// is scanned whole (nothing is cut off and nothing after a match is dropped) at a cost linear in its length.</summary>
    internal const int Window = 8000;
    internal const int Overlap = 512;

    /// <summary>Redacts every line in place; returns how many lines were changed. Lines inside a private-key block are
    /// replaced whole; otherwise only the secret itself is replaced (a setting's name and the surrounding prose stay).</summary>
    public static int Redact(string[] lines)
    {
        var n = 0;
        var inBlock = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (inBlock || HasBegin(line))
            {
                inBlock = !HasEnd(line);
                lines[i] = Mask; n++;
                continue;
            }
            var red = RedactLine(line);
            if (!ReferenceEquals(red, line)) { lines[i] = red; n++; }
        }
        return n;
    }

    private static bool HasBegin(string line) => line.Contains("-----BEGIN ", StringComparison.Ordinal) && Scan(Begin, line);
    private static bool HasEnd(string line) => line.Contains("-----END ", StringComparison.Ordinal) && Scan(End, line);
    private static bool Scan(Regex r, string line)
    {
        for (var start = 0; start < line.Length; start += Window - Overlap)
        {
            try { if (r.IsMatch(line.AsSpan(start, Math.Min(Window, line.Length - start)))) return true; }
            catch (RegexMatchTimeoutException) { return true; }               // fail closed
            if (start + Window >= line.Length) break;
        }
        return false;
    }

    /// <summary>One line with each secret span masked (the same instance when nothing matched).</summary>
    internal static string RedactLine(string line)
    {
        if (line.Length == 0) return line;
        var spans = new List<(int Start, int End)>();
        for (var start = 0; start < line.Length; start += Window - Overlap)
        {
            var len = Math.Min(Window, line.Length - start);
            var chunk = line.Substring(start, len);
            try
            {
                foreach (Match m in Token.Matches(chunk))
                {
                    var g = m.Groups["v"];
                    if (g.Success && m.Groups["amb"].Success && !CredentialShaped(g.Value)) continue;
                    var (s0, l0) = g.Success ? (g.Index, g.Length) : (m.Index, m.Length);
                    var e = start + s0 + l0;
                    // a match cut by the window edge continues to the end of the token in the full line
                    while (e < line.Length && IsTokenChar(line[e])) e++;
                    spans.Add((start + s0, e));
                }
            }
            catch (RegexMatchTimeoutException) { spans.Add((start, start + len)); }   // fail closed: mask the window
            if (start + len >= line.Length) break;
        }
        if (spans.Count == 0) return line;
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var sb = new StringBuilder(line.Length);
        var pos = 0;
        for (var k = 0; k < spans.Count; k++)
        {
            var (st, en) = spans[k];
            while (k + 1 < spans.Count && spans[k + 1].Start <= en) en = Math.Max(en, spans[++k].End);   // merge overlaps
            st = Math.Max(st, pos);
            if (en <= st) continue;
            sb.Append(line, pos, st - pos).Append(Mask);
            pos = en;
        }
        if (pos < line.Length) sb.Append(line, pos, line.Length - pos);
        return sb.ToString();
    }

    private static bool IsTokenChar(char c) => c is not (' ' or '\t' or '\r' or '"' or '\'' or ',' or ';' or '<' or '>' or ')' or ']' or '}');

    /// <summary>Does a value look like a generated credential rather than a word, an order number or a reference? At
    /// least 20 characters, or 16 with letters and digits, or 12 with three character classes (upper, lower, digit,
    /// symbol). A 12-character upper-case-and-digits order reference is not; a 20-character random token is.</summary>
    internal static bool CredentialShaped(string v)
    {
        int up = 0, lo = 0, di = 0, sy = 0;
        foreach (var c in v) { if (char.IsUpper(c)) up = 1; else if (char.IsLower(c)) lo = 1; else if (char.IsDigit(c)) di = 1; else sy = 1; }
        var classes = up + lo + di + sy;
        return v.Length >= 20 || v.Length >= 16 && (up + lo) > 0 && di > 0 || v.Length >= 12 && classes >= 3;
    }
}
