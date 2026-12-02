using System.Text.Json;
using System.Text.Json.Serialization;
using VoxStride.Contracts;

namespace VoxStride.Core.Tasks;

/// <summary>Durable task records. Every change is written before it is reported (checkpoint after each step).</summary>
public interface ITaskStore
{
    IReadOnlyList<TaskRecord> Load();
    void Save(IReadOnlyList<TaskRecord> tasks);
}

public sealed class InMemoryTaskStore : ITaskStore
{
    private IReadOnlyList<TaskRecord> _tasks = [];
    public IReadOnlyList<TaskRecord> Load() => _tasks;
    public void Save(IReadOnlyList<TaskRecord> tasks) => _tasks = tasks.ToList();
}

/// <summary>
/// One JSON file, replaced atomically: written to a unique temporary file, flushed to disk, then moved over the old one,
/// so a power cut leaves either the old or the new file, never an empty one. A damaged file (not valid JSON, or records
/// missing their id, goal or receipts) is moved aside and never overwritten. A file that cannot be opened right now
/// (locked by antivirus or sync software) puts the store in a safe mode: nothing is loaded and every save fails, so the
/// unread file is never replaced; the caller tells the user tasks can't be saved at the moment.
/// </summary>
public sealed class JsonFileTaskStore(string path) : ITaskStore
{
    public const int KeepFinished = 200;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly object _gate = new();

    /// <summary>True when the file exists but could not be read: saving is refused until the app is restarted.</summary>
    public bool Unavailable { get; private set; }

    public IReadOnlyList<TaskRecord> Load()
    {
        lock (_gate)
        {
            if (!File.Exists(path)) return [];
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Unavailable = true;
                Log.Warn("tasks", "task file can't be opened right now; not loading or replacing it", ex);
                return [];
            }
            List<TaskRecord>? list = null;
            try { list = JsonSerializer.Deserialize<List<TaskRecord>>(text, Json); }
            catch (JsonException ex) { Log.Warn("tasks", "task file is not valid JSON", ex); }
            if (list is not null && list.All(Valid)) return list;
            var aside = $"{path}.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            try { File.Move(path, aside); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Unavailable = true;
                Log.Warn("tasks", "damaged task file could not be moved aside; not replacing it", ex);
                return [];
            }
            Log.Warn("tasks", $"task file was damaged; kept it as {Path.GetFileName(aside)} and started empty");
            return [];
        }
    }

    private static bool Valid(TaskRecord? t) =>
        t is not null && t.Id != Guid.Empty && !string.IsNullOrWhiteSpace(t.Goal) && t.GoalTranscriptHash is not null && t.Receipts is not null
        && Enum.IsDefined(t.State) && t.Receipts.All(r => r is not null && r.StepId is not null && r.Tool is not null && r.ChangedResources is not null);

    public void Save(IReadOnlyList<TaskRecord> tasks)
    {
        // bounded: every unfinished task is kept; only the newest finished ones
        var keep = tasks.Where(t => !TaskStates.IsTerminal(t.State))
            .Concat(tasks.Where(t => TaskStates.IsTerminal(t.State)).OrderByDescending(t => t.UpdatedAt).Take(KeepFinished))
            .OrderBy(t => t.CreatedAt).ToList();
        lock (_gate)
        {
            if (Unavailable) throw new IOException("The task file couldn't be read when VoxStride started, so it is not being replaced.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(fs, keep, Json);
                    fs.Flush(flushToDisk: true);
                }
                // Windows can hold a just-written file for a moment (antivirus scan, indexer, backup): retry briefly
                for (var attempt = 1; ; attempt++)
                {
                    try { File.Move(tmp, path, overwrite: true); break; }
                    catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5)
                    {
                        Thread.Sleep(40 * attempt);
                    }
                }
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
        }
    }
}
