using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Documents;

/// <summary>One saved original, kept so an edit can be undone.</summary>
public sealed record BackupRecord(string EditId, string Target, string OriginalSha256, string EditedSha256, DateTimeOffset At, bool Undone);

/// <summary>
/// Keeps the original bytes of every file VoxStride changes in place, in an app-owned folder outside the user's files
/// (durable across restarts). The newest <see cref="Keep"/> backups are kept. Undo restores only when the file still has
/// exactly the content VoxStride wrote, so a later change by the user is never overwritten.
/// </summary>
public sealed class DocumentBackups(string root, TimeProvider time)
{
    public int Keep { get; init; } = 100;
    /// <summary>Backups older than this are deleted.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(30);
    /// <summary>Total size of kept originals; the oldest go first beyond it.</summary>
    public long MaxTotalBytes { get; init; } = 1L << 30;
    public string Root { get; } = root;
    private readonly object _gate = new();

    public static string Sha256(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    public string Save(string target, byte[] original, string editedSha256)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Root);
            var id = "e-" + Guid.NewGuid().ToString("N")[..12];
            File.WriteAllBytes(Path.Combine(Root, id + ".bak"), original);
            var rec = new BackupRecord(id, target, Sha256(original), editedSha256, time.GetUtcNow(), false);
            Write(rec);
            Prune(id);
            return id;
        }
    }

    private void Write(BackupRecord r)
    {
        var json = new JsonObject
        {
            ["editId"] = r.EditId, ["target"] = r.Target, ["originalSha256"] = r.OriginalSha256, ["editedSha256"] = r.EditedSha256,
            ["at"] = r.At.ToString("O"), ["undone"] = r.Undone,
        };
        var tmp = Path.Combine(Root, r.EditId + ".json.tmp");
        File.WriteAllText(tmp, json.ToJsonString());
        File.Move(tmp, Path.Combine(Root, r.EditId + ".json"), true);
    }

    public BackupRecord? Get(string editId)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(editId, "^e-[0-9a-f]{12}$")) return null;
        var p = Path.Combine(Root, editId + ".json");
        if (!File.Exists(p)) return null;
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(p))!.AsObject();
            return new BackupRecord(o["editId"]!.GetValue<string>(), o["target"]!.GetValue<string>(), o["originalSha256"]!.GetValue<string>(),
                o["editedSha256"]!.GetValue<string>(), DateTimeOffset.Parse(o["at"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture), o["undone"]!.GetValue<bool>());
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException or InvalidOperationException or FormatException or IOException) { return null; }
    }

    /// <summary>The newest edit of a file that hasn't been undone.</summary>
    public BackupRecord? Latest(string target)
    {
        if (!Directory.Exists(Root)) return null;
        return Directory.EnumerateFiles(Root, "e-*.json").Select(f => Get(Path.GetFileNameWithoutExtension(f)))
            .OfType<BackupRecord>().Where(r => !r.Undone && string.Equals(r.Target, target, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            .OrderByDescending(r => r.At).FirstOrDefault();
    }

    public byte[]? Original(BackupRecord r)
    {
        var p = Path.Combine(Root, r.EditId + ".bak");
        if (!File.Exists(p)) return null;
        var b = File.ReadAllBytes(p);
        return Sha256(b) == r.OriginalSha256 ? b : null;
    }

    /// <summary>Removes a backup whose edit never happened (the replace failed and the original is unchanged).</summary>
    public void Forget(string editId)
    {
        if (Get(editId) is null) return;
        lock (_gate)
        {
            try { File.Delete(Path.Combine(Root, editId + ".json")); File.Delete(Path.Combine(Root, editId + ".bak")); }
            catch (IOException) { }
        }
    }

    public void MarkUndone(BackupRecord r) { lock (_gate) Write(r with { Undone = true }); }

    private void Prune(string keepId)
    {
        var all = Directory.EnumerateFiles(Root, "e-*.json").Select(f => (Json: new FileInfo(f), Rec: Get(Path.GetFileNameWithoutExtension(f))))
            .OrderByDescending(e => e.Rec?.EditId == keepId).ThenByDescending(e => e.Rec?.At ?? DateTimeOffset.MinValue).ToList();
        var cutoff = time.GetUtcNow() - MaxAge;
        long total = 0;
        var drop = new List<FileInfo>();
        for (var i = 0; i < all.Count; i++)
        {
            var bak = new FileInfo(Path.ChangeExtension(all[i].Json.FullName, ".bak"));
            total += bak.Exists ? bak.Length : 0;
            // the backup just made is always kept (it is the one "undo" needs right after an edit)
            if (i > 0 && (i >= Keep || all[i].Rec is null || all[i].Rec!.At < cutoff || total > MaxTotalBytes)) drop.Add(all[i].Json);
        }
        foreach (var f in drop)
        {
            try { File.Delete(f.FullName); File.Delete(Path.ChangeExtension(f.FullName, ".bak")); }
            catch (IOException) { }
        }
    }
}

/// <summary>
/// Replaces a user file only after the new content has been written to a temporary file next to it, read back and
/// verified; then checks the original still has the content the user approved and isn't open in another program; then
/// swaps the files. Never leaves a half-written file in place of the original.
/// </summary>
public static class SafeReplace
{
    public static (bool Ok, string Code, string Message) Replace(string target, byte[] content, string expectedCurrentSha256, Func<byte[], List<string>> verify, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(target)!;
        var temp = Path.Combine(dir, "~vx-" + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(content);
                fs.Flush(true);
            }
            var back = File.ReadAllBytes(temp);
            List<string> problems;
            try { problems = verify(back); }
            catch (DocumentRejectedException ex) { problems = [ex.Message]; }
            if (problems.Count > 0) return (false, "verify_failed", "The changed file didn't check out, so the original was left as it was: " + string.Join("; ", problems.Take(3)));
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(target)) return (false, "missing", "The file was moved or deleted before I could save; nothing was changed.");
            byte[] current;
            try
            {
                // exclusive open: fails while Excel (or anything else) has the file open
                using var lockCheck = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                current = new byte[lockCheck.Length];
                lockCheck.ReadExactly(current);
            }
            catch (IOException) { return (false, "in_use", "The file is open in another program. Close it and ask again; nothing was changed."); }
            if (DocumentBackups.Sha256(current) != expectedCurrentSha256)
                return (false, "changed", "The file changed after you approved the edit, so I didn't overwrite it. Ask again to see the new version.");
            try { File.Replace(temp, target, null, ignoreMetadataErrors: true); }
            catch (PlatformNotSupportedException) { File.Move(temp, target, overwrite: true); }
            return (true, "", "");
        }
        catch (UnauthorizedAccessException) { return (false, "access_denied", "Windows didn't let me save over that file; nothing was changed."); }
        catch (IOException ex) { return (false, "io_error", "Saving failed (" + ex.GetType().Name + "); the original was left as it was."); }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
