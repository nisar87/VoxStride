using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Core.Workflows;

/// <summary>Library-wide choices. Schedules can be paused all at once (they only ever remind; see <see cref="WorkflowScheduler"/>).</summary>
public sealed record WorkflowSettings(bool SchedulesPaused = false);

/// <summary>
/// The local library of saved workflows and their reminders: one JSON file replaced atomically (unique temp file, flushed,
/// moved over the old one). A damaged file is moved aside and never overwritten; a file that can't be opened puts the
/// library in a safe mode where every change is refused, so it is never replaced unread. Definitions are data only:
/// typed steps of registered tools with argument templates; no code, scripts, screenshots, approvals or grants.
/// </summary>
public sealed class WorkflowLibrary
{
    public const int MaxWorkflows = 100, MaxSchedules = 50;
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly JsonSerializerOptions Strict = new() { Converters = { new JsonStringEnumConverter() }, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 24 };
    private readonly string? _path;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private List<WorkflowDefinition> _workflows = [];
    private List<WorkflowSchedule> _schedules = [];
    private WorkflowSettings _settings = new();

    private sealed record LibraryFile(int Version, WorkflowSettings Settings, List<WorkflowDefinition> Workflows, List<WorkflowSchedule> Schedules);

    /// <summary>Raised after a change is saved.</summary>
    public event Action? Changed;

    /// <summary>True when the file exists but could not be read: every change is refused until the app restarts.</summary>
    public bool Unavailable { get; private set; }

    public WorkflowLibrary(string? path, TimeProvider time)
    {
        _path = path; _time = time;
        Load();
    }

    private void Load()
    {
        if (_path is null || !File.Exists(_path)) return;
        string text;
        try { text = File.ReadAllText(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unavailable = true; Log.Warn("workflows", "workflow file can't be opened; not loading or replacing it", ex); return; }
        try
        {
            var f = JsonSerializer.Deserialize<LibraryFile>(text, Json) ?? throw new JsonException("empty");
            if (f.Version != 1 || f.Workflows is null || f.Schedules is null || f.Workflows.Any(w => w?.Steps is null || w.Parameters is null || string.IsNullOrWhiteSpace(w.Id)))
                throw new JsonException("not a workflow library");
            _workflows = f.Workflows; _schedules = f.Schedules; _settings = f.Settings ?? new();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            var aside = $"{_path}.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            try { File.Move(_path, aside); Log.Warn("workflows", $"workflow file was damaged; kept it as {Path.GetFileName(aside)}", ex); }
            catch (Exception mx) when (mx is IOException or UnauthorizedAccessException) { Unavailable = true; Log.Warn("workflows", "damaged workflow file could not be moved aside; not replacing it", mx); }
        }
    }

    private void Save()
    {
        if (Unavailable) throw new IOException("The workflow file couldn't be read when VoxStride started, so it is not being replaced.");
        if (_path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, new LibraryFile(1, _settings, _workflows, _schedules), Json);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, _path, overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
    }

    /// <summary>Applies a change and saves it; if saving fails, memory goes back to what is on disk.</summary>
    private T Atomic<T>(Func<T> change)
    {
        T r;
        lock (_gate)
        {
            var (w, s, st) = (_workflows.ToList(), _schedules.ToList(), _settings);
            try { r = change(); Save(); }
            catch { _workflows = w; _schedules = s; _settings = st; throw; }
        }
        try { Changed?.Invoke(); } catch (Exception ex) { Log.Warn("workflows", "a library listener failed", ex); }
        return r;
    }

    public IReadOnlyList<WorkflowDefinition> All() { lock (_gate) return _workflows.ToList(); }
    public IReadOnlyList<WorkflowSchedule> Schedules() { lock (_gate) return _schedules.ToList(); }
    public WorkflowSettings Settings { get { lock (_gate) return _settings; } }

    /// <summary>By id, or by name (case-insensitive) when exactly one workflow has it.</summary>
    public WorkflowDefinition? Find(string idOrName)
    {
        var s = idOrName.Trim();
        lock (_gate)
        {
            var byId = _workflows.FirstOrDefault(w => w.Id == s);
            if (byId is not null) return byId;
            var byName = _workflows.Where(w => string.Equals(w.Name, s, StringComparison.OrdinalIgnoreCase)).ToList();
            return byName.Count == 1 ? byName[0] : null;
        }
    }

    public WorkflowDefinition? Get(string id) { lock (_gate) return _workflows.FirstOrDefault(w => w.Id == id); }

    public WorkflowDefinition Add(WorkflowDefinition d) => Atomic(() =>
    {
        if (_workflows.Count >= MaxWorkflows) throw new InvalidOperationException($"The library holds at most {MaxWorkflows} workflows; delete one first.");
        if (_workflows.Any(w => string.Equals(w.Name, d.Name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"A workflow called \"{d.Name}\" already exists.");
        _workflows.Add(d);
        return d;
    });

    private WorkflowDefinition Replace(string id, Func<WorkflowDefinition, WorkflowDefinition> f)
    {
        var i = _workflows.FindIndex(w => w.Id == id);
        if (i < 0) throw new KeyNotFoundException("No such workflow.");
        _workflows[i] = f(_workflows[i]) with { UpdatedAt = _time.GetUtcNow() };
        return _workflows[i];
    }

    /// <summary>The user's review: a candidate (or a stale workflow after review) becomes active, only after a dry run passed.</summary>
    public WorkflowDefinition Promote(string id, DryRunReport dryRun) => Atomic(() =>
    {
        if (!dryRun.Ok) throw new InvalidOperationException("The dry run found problems: " + string.Join(" ", dryRun.Problems.Take(3)));
        return Replace(id, w => w.State is WorkflowState.Candidate or WorkflowState.Stale or WorkflowState.Active
            ? w with { State = WorkflowState.Active, DryRunPassed = true, StaleReason = null }
            : throw new InvalidOperationException("A disabled workflow must be enabled first."));
    });

    /// <summary>An edit makes a new version that must be reviewed again before it can run.</summary>
    public WorkflowDefinition SetDefault(string id, string parameter, string? value) => Atomic(() => Replace(id, w =>
    {
        if (w.Parameters.All(p => p.Name != parameter)) throw new KeyNotFoundException("No such parameter.");
        if (value is { Length: > 260 }) throw new ArgumentException("That value is too long.");
        var ps = w.Parameters.Select(p => p.Name == parameter ? p with { Default = string.IsNullOrWhiteSpace(value) ? null : value.Trim(), Required = string.IsNullOrWhiteSpace(value) } : p).ToList();
        return w with { Parameters = ps, Version = w.Version + 1, State = WorkflowState.Candidate, DryRunPassed = false };
    }));

    public WorkflowDefinition Rename(string id, string name) => Atomic(() =>
    {
        name = name.Trim();
        if (!WorkflowDeriver.NamePattern.IsMatch(name)) throw new ArgumentException("Use a short name (letters, numbers and spaces).");
        if (_workflows.Any(w => w.Id != id && string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"A workflow called \"{name}\" already exists.");
        return Replace(id, w => w with { Name = name });
    });

    public WorkflowDefinition Disable(string id) => Atomic(() => Replace(id, w => w with { State = WorkflowState.Disabled }));

    /// <summary>Enabling never skips review: a workflow that was never promoted, or is stale, becomes a candidate again.</summary>
    public WorkflowDefinition Enable(string id) => Atomic(() => Replace(id, w => w with { State = w.DryRunPassed && w.StaleReason is null ? WorkflowState.Active : WorkflowState.Candidate }));

    public WorkflowDefinition MarkStale(string id, string reason) => Atomic(() => Replace(id, w => w with { State = WorkflowState.Stale, StaleReason = reason.Length > 300 ? reason[..300] : reason, DryRunPassed = false }));

    /// <summary>Deletes a workflow and its reminders.</summary>
    public bool Delete(string id) => Atomic(() =>
    {
        var n = _workflows.RemoveAll(w => w.Id == id);
        _schedules.RemoveAll(s => s.WorkflowId == id);
        return n > 0;
    });

    public WorkflowSchedule AddSchedule(WorkflowSchedule s) => Atomic(() =>
    {
        if (_schedules.Count >= MaxSchedules) throw new InvalidOperationException($"At most {MaxSchedules} reminders.");
        if (_workflows.All(w => w.Id != s.WorkflowId)) throw new KeyNotFoundException("No such workflow.");
        _schedules.Add(s);
        return s;
    });

    public WorkflowSchedule UpdateSchedule(string id, Func<WorkflowSchedule, WorkflowSchedule> f) => Atomic(() =>
    {
        var i = _schedules.FindIndex(s => s.Id == id);
        if (i < 0) throw new KeyNotFoundException("No such reminder.");
        _schedules[i] = f(_schedules[i]);
        return _schedules[i];
    });

    public bool RemoveSchedule(string id) => Atomic(() => _schedules.RemoveAll(s => s.Id == id) > 0);

    public WorkflowSettings SetSettings(WorkflowSettings s) => Atomic(() => _settings = s);

    /// <summary>A portable, non-executable definition: no state, schedules, review or run history (an import is always
    /// reviewed again).</summary>
    public string Export(string id)
    {
        var w = Get(id) ?? throw new KeyNotFoundException("No such workflow.");
        return JsonSerializer.Serialize(w with { State = WorkflowState.Candidate, DryRunPassed = false, StaleReason = null }, Json);
    }

    /// <summary>
    /// Imports a definition (A14): strict parsing (unknown fields such as approvals or grants are rejected), size and depth
    /// limits, validation against the registered tools, and a fresh id. It always arrives as a candidate that the user must
    /// review and dry-run; it inherits no authority from wherever it came from.
    /// </summary>
    public (WorkflowDefinition? Workflow, string? Error) Import(string json, ToolRegistry registry)
    {
        if (json.Length > 256_000) return (null, "That file is too large to be a workflow.");
        WorkflowDefinition? d;
        try { d = JsonSerializer.Deserialize<WorkflowDefinition>(json, Strict); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException) { return (null, "That isn't a valid workflow file: " + Short(ex.Message)); }
        if (d is null) return (null, "That file is empty.");
        var now = _time.GetUtcNow();
        d = d with { Id = WorkflowIds.New("wf-"), Version = 1, State = WorkflowState.Candidate, DryRunPassed = false, StaleReason = null, Origin = "imported", CreatedAt = now, UpdatedAt = now };
        var problems = WorkflowValidator.Validate(d, registry);
        if (problems.Count > 0) return (null, "That workflow can't be used: " + string.Join(" ", problems.Take(3)));
        try { return (Add(d), null); }
        catch (InvalidOperationException ex) { return (null, ex.Message); }
    }

    private static string Short(string s) => s.Length <= 160 ? s : s[..157] + "…";
}

/// <summary>Structural checks shared by import, dry run and run: only registered, allowed tools with their current
/// contract; bindings of known shapes that refer to earlier steps and declared parameters; bounded sizes.</summary>
public static class WorkflowValidator
{
    private static readonly Regex StepId = new(@"^s[0-9]{1,2}$", RegexOptions.Compiled);
    private static readonly Regex ParamName = new(@"^[a-z][a-z0-9_]{0,39}$", RegexOptions.Compiled);
    private static readonly Regex RowToken = new(@"\{rows:(s[0-9]{1,2})\}", RegexOptions.Compiled);
    private static readonly Regex CondPath = new(@"^[A-Za-z0-9_.]{1,80}$", RegexOptions.Compiled);

    public static List<string> Validate(WorkflowDefinition d, ToolRegistry registry)
    {
        var p = new List<string>();
        if (!WorkflowDeriver.NamePattern.IsMatch(d.Name ?? "")) p.Add("The name isn't valid.");
        if (d.Steps is null || d.Steps.Count is 0 or > WorkflowDeriver.MaxSteps) { p.Add("A workflow has 1 to 40 steps."); return p; }
        if (d.Parameters is null || d.Parameters.Count > 40) { p.Add("A workflow has at most 40 parameters."); return p; }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prm in d.Parameters)
        {
            if (prm is null || !ParamName.IsMatch(prm.Name ?? "") || !names.Add(prm.Name!)) p.Add("A parameter name isn't valid or is repeated.");
            else if (prm.Kind is not ("path" or "text")) p.Add($"Parameter {prm.Name} has an unknown kind.");
            else if (prm.Default is { } def && (def.Length > 260 || VoxStride.Core.Tools.RememberTool.LooksLikeInstruction(def))) p.Add($"Parameter {prm.Name} has an unusable default.");
        }
        var earlier = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < d.Steps.Count; i++)
        {
            var s = d.Steps[i];
            var where = $"Step {i + 1}";
            if (s is null || s.Id != "s" + (i + 1) || !StepId.IsMatch(s.Id)) { p.Add($"{where} has a wrong id."); continue; }
            if (s.Args is null || s.Conditions is null || s.DependsOn is null) { p.Add($"{where} is incomplete."); continue; }
            if (WorkflowDeriver.Excluded(s.Tool ?? "")) p.Add($"{where} uses {s.Tool}, which a workflow can't do.");
            else if (!registry.TryGet(s.Tool ?? "", out var tool)) p.Add($"{where} uses a tool that isn't available ({s.Tool}).");
            else if (tool.Definition.Mutates != s.Mutates || tool.Definition.Risk != s.Risk) p.Add($"{where} doesn't match the tool's contract.");
            if (s.Expect is not ("verified" or "completed")) p.Add($"{where} has an unknown expectation.");
            if (s.Args.ToJsonString().Length > 64_000) p.Add($"{where} is too large.");
            if (s.Conditions.Any(c => c is null || !CondPath.IsMatch(c.Path ?? "") || c.EqualsValue is JsonObject or JsonArray)) p.Add($"{where} has an invalid condition.");
            if (s.Rollback is { Length: > 300 }) p.Add($"{where} has an invalid rollback note.");
            CheckNode(s.Args, 0, where, earlier, names, p);
            earlier.Add(s.Id);
        }
        return p;
    }

    private static void CheckNode(JsonNode? n, int depth, string where, HashSet<string> earlier, HashSet<string> parameters, List<string> p)
    {
        if (depth > 8) { p.Add($"{where} is nested too deeply."); return; }
        switch (n)
        {
            case JsonObject o when o.Any(kv => kv.Key.StartsWith('$')):
                CheckBinding(o, depth, where, earlier, parameters, p);
                break;
            case JsonObject o:
                foreach (var (_, v) in o) CheckNode(v, depth + 1, where, earlier, parameters, p);
                break;
            case JsonArray a:
                if (a.Count > 5000) p.Add($"{where} has too many values.");
                foreach (var v in a) CheckNode(v, depth + 1, where, earlier, parameters, p);
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().Length > 4000:
                p.Add($"{where} has a value that is too long.");
                break;
        }
    }

    private static bool Keys(JsonObject o, params string[] keys) => o.Count == keys.Length && keys.All(o.ContainsKey);
    private static string? S(JsonObject o, string k) => o[k] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static void CheckBinding(JsonObject o, int depth, string where, HashSet<string> earlier, HashSet<string> parameters, List<string> p)
    {
        if (o.ContainsKey("$param"))
        {
            if (!Keys(o, "$param") || S(o, "$param") is not { } name || !parameters.Contains(name)) p.Add($"{where} refers to an unknown parameter.");
        }
        else if (o.ContainsKey("$from"))
        {
            if (!Keys(o, "$from", "path") || !earlier.Contains(S(o, "$from") ?? "") || S(o, "path") is not { Length: > 0 and <= 120 }) p.Add($"{where} has an invalid result reference.");
        }
        else if (o.ContainsKey("$pick"))
        {
            var mp = o["matchParams"] as JsonObject;
            if (!(Keys(o, "$pick", "array", "field", "match") || Keys(o, "$pick", "array", "field", "match", "matchParams") && mp is not null)
                || !earlier.Contains(S(o, "$pick") ?? "") || S(o, "array") is not { Length: <= 120 } || S(o, "field") is not { Length: > 0 and <= 60 }
                || o["match"] is not JsonObject m || m.Count == 0 && (mp is null || mp.Count == 0)
                || m.Any(kv => kv.Value is not JsonValue mv || mv.GetValueKind() != JsonValueKind.String || mv.GetValue<string>().Length > 80)
                || mp is not null && mp.Any(kv => kv.Key.Length > 40 || kv.Value is not JsonValue pv || pv.GetValueKind() != JsonValueKind.String || !parameters.Contains(pv.GetValue<string>())))
                p.Add($"{where} has an invalid selector.");
        }
        else if (o.ContainsKey("$table"))
        {
            if (!(Keys(o, "$table") || Keys(o, "$table", "append") && o["append"] is JsonArray) || !earlier.Contains(S(o, "$table") ?? "")) p.Add($"{where} has an invalid table reference.");
            else if (o["append"] is JsonArray ap) CheckNode(ap, depth + 1, where, earlier, parameters, p);
        }
        else if (o.ContainsKey("$text"))
        {
            if (!Keys(o, "$text") || S(o, "$text") is not { Length: <= 4000 } t || RowToken.Matches(t).Any(m => !earlier.Contains(m.Groups[1].Value))) p.Add($"{where} has an invalid text template.");
        }
        else p.Add($"{where} has an unknown binding.");
    }
}
