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
    public int MaxDiffEdits { get; init; } = 4_000;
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
        @"(^|[\\/])(id_(rsa|dsa|ecdsa|ed25519)(\.pub)?|secrets?\.json|credentials?(\.(json|xml|txt|ini|ya?ml|csv))?|\.env(\.[a-z0-9_-]+)?|[^\\/]*\.(pfx|p12|pem|key|snk|kdbx|keystore|jks|publishsettings|pubxml\.user|ppk|ovpn|rdp)|appsettings\.(development|local|secrets?)\.json|nuget\.config|\.npmrc|\.netrc|\.git-credentials|token(s)?\.(txt|json))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool IsSecretLike(string relativeOrName) => SecretName.IsMatch(relativeOrName.Replace('\\', '/'));

    /// <summary>Executables and Windows script hosts: never created or changed by a patch (no script writer).</summary>
    public static readonly IReadOnlySet<string> NeverWrittenExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".msi", ".msix", ".appx", ".sys", ".drv", ".cpl", ".ocx",
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".vbs", ".vbe", ".js_", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".url", ".reg", ".scf", ".pif", ".application",
    };

    /// <summary>Files whose content runs during a build or install (MSBuild targets, package scripts). Changes to them are
    /// called out in the approval.</summary>
    public static bool IsBuildFile(string relative)
    {
        var name = Path.GetFileName(relative);
        var ext = Path.GetExtension(relative);
        return ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) || ext.Equals(".fsproj", StringComparison.OrdinalIgnoreCase) || ext.Equals(".vbproj", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".props", StringComparison.OrdinalIgnoreCase) || ext.Equals(".targets", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase)
            || name.Equals("package.json", StringComparison.OrdinalIgnoreCase) || name.Equals("global.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Makefile", StringComparison.OrdinalIgnoreCase) || name.Equals("CMakeLists.txt", StringComparison.OrdinalIgnoreCase)
            || name.Equals("build.gradle", StringComparison.OrdinalIgnoreCase) || name.Equals("setup.py", StringComparison.OrdinalIgnoreCase)
            || name.Equals("pyproject.toml", StringComparison.OrdinalIgnoreCase);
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
