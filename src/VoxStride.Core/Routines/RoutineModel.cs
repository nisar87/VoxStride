using VoxStride.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoxStride.Core.Workflows;

namespace VoxStride.Core.Routines;

public static class RoutineKinds
{
    /// <summary>Remove old temporary files (the same safe rules as cleanup_apply_temp: older than 24 h, not in use, no links or system files). No AI involved.</summary>
    public const string CleanupTemp = "cleanup_temp";
    /// <summary>Run what the user asked, as a normal background task, each time it is due.</summary>
    public const string Task = "task";
    public static readonly string[] All = [CleanupTemp, Task];
}

/// <summary>
/// Something the user asked to happen again and again ("clean temporary files every day at 7 PM"). The user approves it
/// once, in their own words, when it is created; after that it runs on its own at the local time they gave. The goal is
/// the user's own committed words (with its hash, re-checked on every run, so an edited file never runs); the tools a
/// "task" routine may use were fixed when it was approved and never grow.
/// </summary>
public sealed record RoutineRecord(
    string Id,
    string Title,
    string Kind,
    string Goal,
    string GoalHash,
    RecurrenceRule Rule,
    string TimeZoneId,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset NextDueUtc,
    DateTimeOffset? LastRunUtc = null,
    string? LastResult = null,
    IReadOnlyList<string>? Tools = null,
    IReadOnlyList<string>? Folders = null)
{
    public string ShortId => Id.Length > 8 ? Id[..8] : Id;
}

public sealed record RoutineRunResult(bool Ok, string Summary);

public interface IRoutineStore
{
    IReadOnlyList<RoutineRecord> Load();
    void Save(IReadOnlyList<RoutineRecord> routines);
}

public sealed class InMemoryRoutineStore : IRoutineStore
{
    private IReadOnlyList<RoutineRecord> _items = [];
    public IReadOnlyList<RoutineRecord> Load() => _items;
    public void Save(IReadOnlyList<RoutineRecord> routines) => _items = routines.ToList();
}

/// <summary>One JSON file replaced atomically. A damaged file is moved aside (never overwritten) and the list starts empty.</summary>
public sealed class JsonRoutineStore(string path) : IRoutineStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly object _gate = new();
    public bool Unavailable { get; private set; }

    public IReadOnlyList<RoutineRecord> Load()
    {
        lock (_gate)
        {
            if (!File.Exists(path)) return [];
            try
            {
                var list = JsonSerializer.Deserialize<List<RoutineRecord>>(File.ReadAllText(path), Json);
                if (list is not null && list.All(r => r is { Id.Length: > 0, Goal.Length: > 0, Rule: not null } && r.Rule.Problem() is null && RoutineKinds.All.Contains(r.Kind))) return list;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Log.Warn("routines", "routine file couldn't be read", ex); }
            var aside = $"{path}.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
            try { File.Move(path, aside); Log.Warn("routines", "routine file was damaged; kept it aside and started empty"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unavailable = true; Log.Warn("routines", "damaged routine file could not be moved aside; not replacing it", ex); }
            return [];
        }
    }

    public void Save(IReadOnlyList<RoutineRecord> routines)
    {
        lock (_gate)
        {
            if (Unavailable) throw new IOException("The routine file couldn't be read when VoxStride started, so it is not being replaced.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(fs, routines, Json);
                    fs.Flush(flushToDisk: true);
                }
                for (var attempt = 1; ; attempt++)
                {
                    try { File.Move(tmp, path, overwrite: true); break; }
                    catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5) { Thread.Sleep(40 * attempt); }
                }
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
        }
    }
}
