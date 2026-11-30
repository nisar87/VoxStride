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
/// One JSON file, replaced atomically (write a temporary file, then move it over). A damaged file is moved aside and
/// never overwritten (the same rule as the memory store); a file that cannot be opened right now makes saving fail
/// loudly instead of silently dropping every task.
/// </summary>
public sealed class JsonFileTaskStore(string path) : ITaskStore
{
    public const int KeepFinished = 200;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly object _gate = new();

    public IReadOnlyList<TaskRecord> Load()
    {
        lock (_gate)
        {
            if (!File.Exists(path)) return [];
            try { return JsonSerializer.Deserialize<List<TaskRecord>>(File.ReadAllText(path), Json) ?? []; }
            catch (JsonException ex)
            {
                var aside = $"{path}.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
                File.Move(path, aside);
                Log.Warn("tasks", $"task file was damaged; kept it as {Path.GetFileName(aside)} and started empty", ex);
                return [];
            }
        }
    }

    public void Save(IReadOnlyList<TaskRecord> tasks)
    {
        // bounded: every unfinished task is kept; only the newest finished ones
        var keep = tasks.Where(t => !TaskStates.IsTerminal(t.State))
            .Concat(tasks.Where(t => TaskStates.IsTerminal(t.State)).OrderByDescending(t => t.UpdatedAt).Take(KeepFinished))
            .OrderBy(t => t.CreatedAt).ToList();
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(keep, Json));
            File.Move(tmp, path, overwrite: true);
        }
    }
}
