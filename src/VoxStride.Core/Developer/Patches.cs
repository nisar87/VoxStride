using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Core.Documents;

namespace VoxStride.Core.Developer;

/// <summary>A requested change to one file: exact-text replacements on an existing file, or a new file's content.</summary>
public sealed record FileEditRequest(string Path, string? ExpectedSha256, IReadOnlyList<(string Find, string Replace)> Edits, string? NewContent);

/// <summary>One file of a proposed patch. <see cref="BeforeSha256"/> is null for a new file.</summary>
public sealed record FileChange(string Relative, string FullPath, string? BeforeSha256, string AfterSha256, byte[] After, string Diff, int Added, int Removed, bool BuildFile, bool ExactDiff)
{
    /// <summary>Build/launch/hook files and runnable scripts: shown first and in full in the approval.</summary>
    public bool RunsCode => BuildFile || CodeWorkspace.IsRunnableScript(Relative);
}

/// <summary>A reviewed, not yet applied patch. Nothing on disk changes until the user approves its exact digest.</summary>
public sealed record PatchProposal(string Id, string WorkspaceRoot, IReadOnlyList<FileChange> Files, IReadOnlyList<string> Warnings, DateTimeOffset At)
{
    /// <summary>What the approval binds to: workspace, every path, its content before and after.</summary>
    public string Digest => "sha256:" + CodeWorkspace.Sha256(Encoding.UTF8.GetBytes(WorkspaceRoot + "\n" +
        string.Join("\n", Files.OrderBy(f => f.Relative, StringComparer.Ordinal).Select(f => $"{f.Relative}\u0001{f.BeforeSha256 ?? "new"}\u0001{f.AfterSha256}"))));
}

/// <summary>Builds patch proposals: each find text must occur exactly once (the edit is unambiguous), line endings and BOM
/// of the file are kept, hashes are taken, and a unified diff is produced. Pure: reads files, writes nothing.</summary>
public static class PatchPlanner
{
    public static PatchProposal Propose(CodeWorkspace ws, IReadOnlyList<FileEditRequest> requests, TimeProvider time, CancellationToken ct)
    {
        var lim = ws.Limits;
        if (requests.Count == 0) throw new CodeRejectedException("no_changes", "No changes were given.");
        if (requests.Count > lim.MaxPatchFiles) throw new CodeRejectedException("too_many_files", $"A patch can change at most {lim.MaxPatchFiles} files.");
        var seen = new HashSet<string>(CodeWorkspace.PathComparer);
        var files = new List<FileChange>();
        var warnings = new List<string>();
        foreach (var req in requests)
        {
            ct.ThrowIfCancellationRequested();
            var full = ws.Resolve(req.Path);
            var rel = ws.Relative(full);
            if (!seen.Add(full)) throw new CodeRejectedException("duplicate_file", $"'{rel}' appears twice; put all its edits together.");
            var ext = Path.GetExtension(full);
            if (CodeWorkspace.NeverWrittenExtensions.Contains(ext))
                throw new CodeRejectedException("file_type_refused", $"I don't create or change {ext} files (programs and scripts that Windows runs directly).");
            string beforeText; TextFile? before = null;
            string afterText;
            if (req.NewContent is not null)
            {
                if (req.Edits.Count > 0) throw new CodeRejectedException("invalid_edit", $"'{rel}': give either new content or edits, not both.");
                if (File.Exists(full) || Directory.Exists(full)) throw new CodeRejectedException("exists", $"'{rel}' already exists; change it with edits instead.");
                if (!Directory.Exists(Path.GetDirectoryName(full))) throw new CodeRejectedException("no_folder", $"The folder for '{rel}' doesn't exist.");
                beforeText = "";
                afterText = req.NewContent;
            }
            else
            {
                if (!File.Exists(full)) throw new CodeRejectedException("not_found", $"'{rel}' doesn't exist.");
                before = TextFile.Read(full, lim.MaxTextBytes);
                if (req.ExpectedSha256 is { Length: > 0 } exp && !string.Equals(exp, before.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new CodeRejectedException("changed_since_read", $"'{rel}' changed since it was read; read it again first.");
                if (req.Edits.Count == 0) throw new CodeRejectedException("no_changes", $"No edits were given for '{rel}'.");
                if (req.Edits.Count > lim.MaxEditsPerFile) throw new CodeRejectedException("too_many_edits", $"At most {lim.MaxEditsPerFile} edits per file.");
                beforeText = before.Text;
                afterText = beforeText;
                var i = 0;
                foreach (var (findRaw, replaceRaw) in req.Edits)
                {
                    i++;
                    if (findRaw.Length == 0) throw new CodeRejectedException("invalid_edit", $"Edit {i} of '{rel}' has no text to find.");
                    var find = ToNewLine(findRaw, before.NewLine);
                    var replace = ToNewLine(replaceRaw, before.NewLine);
                    var count = Count(afterText, find);
                    if (count != 1)
                        throw new CodeRejectedException(count == 0 ? "find_not_found" : "find_ambiguous",
                            count == 0 ? $"Edit {i} of '{rel}': the text to replace isn't in the file (read it again; it must match exactly)."
                                       : $"Edit {i} of '{rel}': the text to replace occurs {count} times; include more surrounding lines so it is unique.");
                    var at = afterText.IndexOf(find, StringComparison.Ordinal);
                    afterText = string.Concat(afterText.AsSpan(0, at), replace, afterText.AsSpan(at + find.Length));
                }
                if (afterText == beforeText) throw new CodeRejectedException("no_changes", $"The edits leave '{rel}' unchanged.");
            }
            var afterBytes = before is null ? new UTF8Encoding(false).GetBytes(afterText) : before.Encode(afterText);
            if (afterBytes.Length > lim.MaxTextBytes) throw new CodeRejectedException("too_large", $"'{rel}' would be larger than {lim.MaxTextBytes / 1024} KB.");
            if (afterText.Contains('\0')) throw new CodeRejectedException("binary", "Patches can only contain text.");
            var a = before is null ? [] : TextFile.Lines(beforeText);
            var b = TextFile.Lines(afterText);
            List<DiffLine> lines; bool exact;
            if (a.Length + b.Length > lim.MaxDiffLines * 2) { exact = false; lines = WholeFile(a, b); }
            else lines = LineDiff.Compute(a, b, lim.MaxDiffEdits, out exact);
            var diffLines = LineDiff.Unified(before is null ? "/dev/null" : "a/" + rel, "b/" + rel, lines).Split('\n');
            SecretContent.Redact(diffLines);                             // what is shown, not what is written
            var diff = string.Join('\n', diffLines);
            var build = CodeWorkspace.IsBuildFile(rel);
            if (build) warnings.Add($"'{rel}' is a build, launch or package-hook file: its content runs or is obeyed when the project is built, tested, debugged or restored.");
            else if (CodeWorkspace.IsRunnableScript(rel)) warnings.Add($"'{rel}' is a script that runs when someone executes it.");
            if (CodeSyntax.IsCLike(ext))
            {
                var wasOk = before is null || CodeSyntax.Balanced(beforeText);
                if (wasOk && !CodeSyntax.Balanced(afterText)) warnings.Add($"'{rel}': brackets or braces don't balance after this change; check it before applying.");
            }
            files.Add(new FileChange(rel, full, before?.Sha256, CodeWorkspace.Sha256(afterBytes), afterBytes, diff,
                lines.Count(l => l.Op == '+'), lines.Count(l => l.Op == '-'), build, exact));
        }
        return new PatchProposal("p-" + Guid.NewGuid().ToString("N")[..12], ws.Root, files, warnings, time.GetUtcNow());
    }

    private static List<DiffLine> WholeFile(string[] a, string[] b) =>
        [.. a.Select((t, i) => new DiffLine('-', t, i + 1, 0)), .. b.Select((t, j) => new DiffLine('+', t, 0, j + 1))];

    private static string ToNewLine(string s, string nl) => s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", nl, StringComparison.Ordinal);

    private static int Count(string text, string find)
    {
        var n = 0;
        for (var at = text.IndexOf(find, StringComparison.Ordinal); at >= 0; at = text.IndexOf(find, at + 1, StringComparison.Ordinal)) if (++n > 1) break;
        return n;
    }
}

/// <summary>Light syntax sanity for C-like source (C#, Java, JS/TS, C/C++): brackets balance outside strings and comments.
/// Not a compiler; it catches a patch that obviously breaks structure.</summary>
public static class CodeSyntax
{
    private static readonly HashSet<string> CLike = new(StringComparer.OrdinalIgnoreCase) { ".cs", ".java", ".js", ".ts", ".tsx", ".jsx", ".c", ".h", ".cpp", ".hpp", ".go", ".rs", ".kt", ".swift" };
    public static bool IsCLike(string ext) => CLike.Contains(ext);

    public static bool Balanced(string s)
    {
        var stack = new Stack<char>();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { i += 2; while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/')) i++; i++; continue; }
            if (c == '@' && i + 1 < s.Length && s[i + 1] == '"') // C# verbatim string: "" escapes a quote
            {
                i += 2;
                while (i < s.Length) { if (s[i] == '"') { if (i + 1 < s.Length && s[i + 1] == '"') { i += 2; continue; } break; } i++; }
                continue;
            }
            if (c is '"' or '\'' or '`')
            {
                var q = c; i++;
                while (i < s.Length && s[i] != q) { if (s[i] == '\\') i++; else if (s[i] == '\n' && q != '`') break; i++; }
                continue;
            }
            if (c is '(' or '[' or '{') stack.Push(c);
            else if (c is ')' or ']' or '}')
            {
                if (stack.Count == 0) return false;
                var o = stack.Pop();
                if ((c == ')' && o != '(') || (c == ']' && o != '[') || (c == '}' && o != '{')) return false;
            }
        }
        return stack.Count == 0;
    }
}

/// <summary>Proposals waiting for review (in memory, 30 minutes, at most 16). A proposal is applied at most once.</summary>
public sealed class PatchProposals(TimeProvider time)
{
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromMinutes(30);
    public int Capacity { get; init; } = 16;
    private readonly ConcurrentDictionary<string, PatchProposal> _items = new(StringComparer.Ordinal);

    public void Add(PatchProposal p)
    {
        Prune();
        while (_items.Count >= Capacity && _items.Values.OrderBy(x => x.At).FirstOrDefault() is { } oldest) _items.TryRemove(oldest.Id, out _);
        _items[p.Id] = p;
    }

    public PatchProposal? Get(string id) { Prune(); return _items.TryGetValue(id, out var p) ? p : null; }
    public bool Take(string id) => _items.TryRemove(id, out _);

    private void Prune()
    {
        var cutoff = time.GetUtcNow() - MaxAge;
        foreach (var p in _items.Values.Where(p => p.At < cutoff).ToList()) _items.TryRemove(p.Id, out _);
    }
}

/// <summary>A saved patch: originals of changed files (for undo) and the hashes VoxStride wrote.</summary>
public sealed record PatchRecord(string PatchId, string WorkspaceRoot, IReadOnlyList<PatchRecordFile> Files, DateTimeOffset At, string State);
public sealed record PatchRecordFile(string Relative, string FullPath, string? BeforeSha256, string AfterSha256, string? BackupFile);

/// <summary>
/// Durable backups of patched files in an app-owned folder outside the workspace (survives restarts), so a patch can be
/// undone. Undo restores only when every file still has exactly the content VoxStride wrote; files the patch created are
/// moved into the backup folder rather than deleted. Keeps at most <see cref="Keep"/> patches for <see cref="MaxAge"/>.
/// </summary>
public sealed class PatchBackups(string root, TimeProvider time)
{
    public string Root { get; } = root;
    public int Keep { get; init; } = 100;
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(30);
    private readonly Lock _gate = new();
    private static readonly Regex IdPattern = new("^p-[0-9a-f]{12}$", RegexOptions.CultureInvariant);

    public static bool ValidId(string id) => IdPattern.IsMatch(id);
    private string Dir(string id) => Path.Combine(Root, id);

    /// <summary>Saves originals before anything is written. State "pending" until <see cref="MarkApplied"/>.</summary>
    public PatchRecord SaveOriginals(PatchProposal p)
    {
        lock (_gate)
        {
            var dir = Dir(p.Id);
            Directory.CreateDirectory(Path.Combine(dir, "files"));
            var files = new List<PatchRecordFile>();
            var n = 0;
            foreach (var f in p.Files)
            {
                string? backup = null;
                if (f.BeforeSha256 is not null)
                {
                    var bytes = File.ReadAllBytes(f.FullPath);
                    if (CodeWorkspace.Sha256(bytes) != f.BeforeSha256) throw new CodeRejectedException("changed_since_proposal", $"'{f.Relative}' changed after the patch was proposed; nothing was changed.");
                    backup = $"{n++}.orig";
                    File.WriteAllBytes(Path.Combine(dir, "files", backup), bytes);
                }
                files.Add(new PatchRecordFile(f.Relative, f.FullPath, f.BeforeSha256, f.AfterSha256, backup));
            }
            var rec = new PatchRecord(p.Id, p.WorkspaceRoot, files, time.GetUtcNow(), "pending");
            Write(rec);
            Prune(p.Id);
            return rec;
        }
    }

    public void SetState(PatchRecord r, string state) { lock (_gate) Write(r with { State = state }); }

    public byte[]? Original(PatchRecord r, PatchRecordFile f)
    {
        if (f.BackupFile is null) return null;
        var p = Path.Combine(Dir(r.PatchId), "files", f.BackupFile);
        if (!File.Exists(p)) return null;
        var b = File.ReadAllBytes(p);
        return CodeWorkspace.Sha256(b) == f.BeforeSha256 ? b : null;
    }

    /// <summary>Before an undo overwrites a patched file, its patched bytes are kept too (an undo never loses content).</summary>
    public void KeepPatched(PatchRecord r, PatchRecordFile f, byte[] patched)
    {
        if (f.BackupFile is null) return;
        File.WriteAllBytes(Path.Combine(Dir(r.PatchId), "files", f.BackupFile + ".patched"), patched);
    }

    /// <summary>Moves a file the patch created into the backup folder (undo of a creation never deletes bytes).</summary>
    public string Quarantine(PatchRecord r, PatchRecordFile f)
    {
        var dest = Path.Combine(Dir(r.PatchId), "files", "created-" + Guid.NewGuid().ToString("N")[..8] + Path.GetExtension(f.FullPath));
        File.Move(f.FullPath, dest);
        return dest;
    }

    public void Forget(string id)
    {
        lock (_gate) { try { if (Directory.Exists(Dir(id))) Directory.Delete(Dir(id), true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public PatchRecord? Get(string id)
    {
        if (!ValidId(id)) return null;
        var p = Path.Combine(Dir(id), "patch.json");
        if (!File.Exists(p)) return null;
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(p))!.AsObject();
            var files = o["files"]!.AsArray().Select(x => new PatchRecordFile(x!["relative"]!.GetValue<string>(), x["fullPath"]!.GetValue<string>(),
                x["beforeSha256"]?.GetValue<string>(), x["afterSha256"]!.GetValue<string>(), x["backupFile"]?.GetValue<string>())).ToList();
            return new PatchRecord(o["patchId"]!.GetValue<string>(), o["workspaceRoot"]!.GetValue<string>(), files,
                DateTimeOffset.Parse(o["at"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture), o["state"]!.GetValue<string>());
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException or InvalidOperationException or FormatException or IOException) { return null; }
    }

    private void Write(PatchRecord r)
    {
        var json = new JsonObject
        {
            ["patchId"] = r.PatchId, ["workspaceRoot"] = r.WorkspaceRoot, ["at"] = r.At.ToString("O"), ["state"] = r.State,
            ["files"] = new JsonArray(r.Files.Select(f => (JsonNode)new JsonObject
            {
                ["relative"] = f.Relative, ["fullPath"] = f.FullPath, ["beforeSha256"] = f.BeforeSha256, ["afterSha256"] = f.AfterSha256, ["backupFile"] = f.BackupFile,
            }).ToArray()),
        };
        var dir = Dir(r.PatchId);
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, "patch.json.tmp");
        File.WriteAllText(tmp, json.ToJsonString());
        File.Move(tmp, Path.Combine(dir, "patch.json"), true);
    }

    private void Prune(string keepId)
    {
        if (!Directory.Exists(Root)) return;
        var all = Directory.EnumerateDirectories(Root, "p-*").Select(d => Get(Path.GetFileName(d))).OfType<PatchRecord>()
            .Where(r => r.PatchId != keepId).OrderByDescending(r => r.At).ToList();
        var cutoff = time.GetUtcNow() - MaxAge;
        for (var i = 0; i < all.Count; i++)
            if (i >= Keep - 1 || all[i].At < cutoff) Forget(all[i].PatchId);
    }
}

/// <summary>Outcome of applying or undoing a patch.</summary>
public sealed record PatchOutcome(bool Ok, string Code, string Message, IReadOnlyList<string> Changed, bool RolledBack);

/// <summary>
/// Applies an approved proposal: re-checks every path and every precondition hash (nothing is written if any file changed
/// since the proposal), saves originals, writes each file through a verified temporary copy (<see cref="SafeReplace"/>), and
/// rolls back the files already written if a later one fails. Undo requires every file to still hold the patched content.
/// </summary>
public static class PatchApplier
{
    public static PatchOutcome Apply(CodeWorkspace ws, PatchProposal p, PatchBackups backups, Action<CancellationToken> ensureCanWrite, CancellationToken ct)
    {
        // preconditions for every file before any write
        var conflicts = new List<string>();
        foreach (var f in p.Files)
        {
            string again;
            try { again = ws.Resolve(f.Relative); }
            catch (CodeRejectedException ex) { return new PatchOutcome(false, ex.Code, ex.Message, [], false); }
            if (!string.Equals(again, f.FullPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return new PatchOutcome(false, "path_changed", $"'{f.Relative}' now resolves somewhere else; nothing was changed.", [], false);
            if (f.BeforeSha256 is null) { if (File.Exists(f.FullPath) || Directory.Exists(f.FullPath)) conflicts.Add($"{f.Relative} now exists"); }
            else if (!File.Exists(f.FullPath)) conflicts.Add($"{f.Relative} is gone");
            else if (CodeWorkspace.Sha256(File.ReadAllBytes(f.FullPath)) != f.BeforeSha256) conflicts.Add($"{f.Relative} was changed");
        }
        if (conflicts.Count > 0)
            return new PatchOutcome(false, "changed_since_proposal", "Files changed after the patch was proposed, so nothing was changed: " + string.Join("; ", conflicts.Take(5)) + ". Propose it again.", [], false);

        ensureCanWrite(ct);
        PatchRecord rec;
        try { rec = backups.SaveOriginals(p); }
        catch (CodeRejectedException ex) { return new PatchOutcome(false, ex.Code, ex.Message, [], false); }
        var written = new List<FileChange>();
        string? failCode = null, failMessage = null;
        foreach (var f in p.Files)
        {
            // a Stop, a pause or a revoked run between files ends the patch; the files already written are put back
            // below, so a patch is never left half-applied by a cancellation
            try
            {
                ensureCanWrite(ct);
                if (f.BeforeSha256 is null)
                {
                    try
                    {
                        using (var fs = new FileStream(f.FullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { fs.Write(f.After); fs.Flush(true); }
                        written.Add(f);
                        if (CodeWorkspace.Sha256(File.ReadAllBytes(f.FullPath)) != f.AfterSha256) { failCode = "verify_failed"; failMessage = $"'{f.Relative}' didn't read back as written."; break; }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failCode = "io_error"; failMessage = $"Couldn't create '{f.Relative}' ({ex.GetType().Name})."; break; }
                }
                else
                {
                    var (ok, code, message) = SafeReplace.Replace(f.FullPath, f.After, f.BeforeSha256,
                        b => CodeWorkspace.Sha256(b) == f.AfterSha256 ? [] : ["written bytes differ"], ct);
                    if (!ok) { failCode = code; failMessage = $"'{f.Relative}': {message}"; break; }
                    written.Add(f);
                }
            }
            catch (OperationCanceledException)
            {
                // SafeReplace checks the token only before its swap, so a cancelled file was not replaced
                failCode = "cancelled"; failMessage = "Stopped before every file was written.";
                break;
            }
        }
        if (failCode is null)
        {
            backups.SetState(rec, "applied");
            return new PatchOutcome(true, "", "", p.Files.Select(f => f.FullPath).ToList(), false);
        }
        // roll back what was written, newest first (never cancelled: a rollback runs to the end); report exactly what's left
        var rollbackProblems = new List<string>();
        var stillChanged = new List<string>();
        foreach (var f in Enumerable.Reverse(written))
        {
            var rf = rec.Files.First(x => x.Relative == f.Relative);
            try
            {
                if (f.BeforeSha256 is null) backups.Quarantine(rec, rf);
                else
                {
                    var orig = backups.Original(rec, rf);
                    var (ok, _, msg) = orig is null ? (false, "", "backup missing") : SafeReplace.Replace(f.FullPath, orig, f.AfterSha256, b => CodeWorkspace.Sha256(b) == f.BeforeSha256 ? [] : ["restore differs"], CancellationToken.None);
                    if (!ok) { rollbackProblems.Add($"{f.Relative}: {msg}"); stillChanged.Add(f.FullPath); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rollbackProblems.Add($"{f.Relative}: {ex.GetType().Name}"); stillChanged.Add(f.FullPath); }
        }
        if (rollbackProblems.Count == 0) { backups.Forget(rec.PatchId); return new PatchOutcome(false, failCode, failMessage + " The files already written were put back; nothing is changed.", [], true); }
        // the record stays "partial": code_undo_patch restores exactly the files that are still patched (see UndoConflicts)
        backups.SetState(rec, "partial");
        return new PatchOutcome(false, "partial_rollback_failed", failMessage + " Putting back the files already written failed for: " + string.Join("; ", rollbackProblems) +
            $". Their originals are kept: close any program using them, then ask me to undo patch {rec.PatchId} (it restores only the files that are still patched).", stillChanged, false);
    }

    /// <summary>The files an undo must restore: those that hold exactly what the patch wrote. In a "partial" record (a
    /// failed rollback) files already back to their original are skipped. Anything else is a conflict.</summary>
    public static (List<PatchRecordFile> ToRestore, List<string> Conflicts) UndoPlan(PatchRecord rec)
    {
        var restore = new List<PatchRecordFile>();
        var conflicts = new List<string>();
        foreach (var f in rec.Files)
        {
            var exists = File.Exists(f.FullPath);
            var sha = exists ? CodeWorkspace.Sha256(File.ReadAllBytes(f.FullPath)) : null;
            if (sha == f.AfterSha256) restore.Add(f);
            else if (rec.State == "partial" && sha == f.BeforeSha256) continue;          // never written or already restored (null == null: created file absent)
            else conflicts.Add(exists ? $"{f.Relative} was changed after the patch" : $"{f.Relative} is gone");
        }
        return (restore, conflicts);
    }

    public static List<string> UndoConflicts(PatchRecord rec) => UndoPlan(rec).Conflicts;

    /// <summary>Restores the originals. Cancellation is honoured only before the first file is restored; after that the
    /// undo runs to the end, so it never leaves a project half-undone.</summary>
    public static PatchOutcome Undo(PatchRecord rec, PatchBackups backups, Action<CancellationToken> ensureCanWrite, CancellationToken ct)
    {
        var (toRestore, conflicts) = UndoPlan(rec);
        if (conflicts.Count > 0)
            return new PatchOutcome(false, "changed_since_patch", "I won't undo: " + string.Join("; ", conflicts.Take(5)) + ". Undoing would overwrite those changes. Nothing was changed.", [], false);
        if (toRestore.Count == 0) return new PatchOutcome(false, "nothing_to_undo", "Every file already holds its original content.", [], false);
        foreach (var f in toRestore.Where(f => f.BeforeSha256 is not null))
            if (backups.Original(rec, f) is null) return new PatchOutcome(false, "backup_missing", $"The backup of '{f.Relative}' is missing or damaged, so I can't undo. Nothing was changed.", [], false);
        ensureCanWrite(ct);                                               // last point where a Stop or pause takes effect
        var done = new List<string>();
        var problems = new List<string>();
        foreach (var f in toRestore)
        {
            try
            {
                if (f.BeforeSha256 is null) { backups.Quarantine(rec, f); done.Add(f.FullPath); continue; }
                backups.KeepPatched(rec, f, File.ReadAllBytes(f.FullPath));
                var (ok, _, message) = SafeReplace.Replace(f.FullPath, backups.Original(rec, f)!, f.AfterSha256, b => CodeWorkspace.Sha256(b) == f.BeforeSha256 ? [] : ["restored bytes differ"], CancellationToken.None);
                if (ok) done.Add(f.FullPath); else problems.Add($"{f.Relative}: {message}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{f.Relative}: {ex.GetType().Name}"); }
        }
        if (problems.Count == 0) { backups.SetState(rec, "undone"); return new PatchOutcome(true, "", "", done, false); }
        backups.SetState(rec, "partial");
        return new PatchOutcome(false, "partial_undo", $"Restored {done.Count} of {toRestore.Count} files; not restored: {string.Join("; ", problems)}. Ask me to undo again once those files are free; it continues with the rest.", done, false);
    }

    /// <summary>Independent read-back: true when every file holds the expected content (after a patch, or the originals
    /// after an undo; a created file must be gone after an undo).</summary>
    public static List<string> Check(IEnumerable<PatchRecordFile> files, bool undone)
    {
        var problems = new List<string>();
        foreach (var f in files)
        {
            var want = undone ? f.BeforeSha256 : f.AfterSha256;
            if (want is null) { if (File.Exists(f.FullPath)) problems.Add($"{f.Relative} still exists"); continue; }
            if (!File.Exists(f.FullPath)) { problems.Add($"{f.Relative} is missing"); continue; }
            if (CodeWorkspace.Sha256(File.ReadAllBytes(f.FullPath)) != want) problems.Add($"{f.Relative} doesn't hold the expected content");
        }
        return problems;
    }
}
