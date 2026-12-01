using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;

namespace VoxStride.Core.Workflows;

public sealed record DerivationResult(WorkflowDefinition? Workflow, string? Refusal)
{
    public static DerivationResult No(string why) => new(null, why);
}

/// <summary>
/// Turns a finished task into a candidate workflow (master plan U8), deterministically and without a model:
/// <list type="number">
/// <item>Only a task that completed with every step verified (changes) or completed (reads) qualifies; any unverified or
/// partly verified step refuses the whole task. Failed or declined attempts in between are left out.</item>
/// <item>Each kept step's arguments become a template. Values that came from an earlier step's result (ids, paths) become
/// bindings to that step's fresh result; list entries (windows, controls) become stable selectors on their role, automation
/// id or app; table rows read from a file become a table binding (the rows are never stored), and formulas over them get
/// the row count filled in at run time.</item>
/// <item>Top-level free text (file names, titles, text) becomes a parameter the user gives each run; only folders keep the
/// learned value as a default. Nested labels without digits stay as the template's wording. Any other nested value (data
/// that doesn't come from an earlier step) refuses the derivation, so no private data is ever replayed.</item>
/// <item>Every step records its tool's contract hash (a changed tool makes the workflow stale), its expected status,
/// conditions on stable result flags, and an advisory rollback.</item>
/// </list>
/// </summary>
public static class WorkflowDeriver
{
    public const int MaxSteps = 40;
    public static readonly Regex NamePattern = new(@"^[\p{L}\p{N}][\p{L}\p{N} _.'&()-]{0,59}$", RegexOptions.Compiled);
    private static readonly HashSet<string> KnownFolders = new(StringComparer.OrdinalIgnoreCase) { "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos" };
    private static readonly string[] StableMatchFields = ["automationId", "role", "app", "kind", "type", "label"];
    private static readonly string[] ConditionFlags = ["complete", "truncated"];

    /// <summary>Tools a workflow may never contain (beyond what background tasks exclude).</summary>
    public static bool Excluded(string tool) => TaskRunner.NeverInTasks(tool) || tool.StartsWith("workflow_", StringComparison.Ordinal);

    public static DerivationResult FromTask(TaskRecord task, IReadOnlyList<RecordedStep> recorded, ToolRegistry registry, string name, TimeProvider time)
    {
        if (task.State != TaskState.Completed) return DerivationResult.No("Only a task that finished with verified results can become a workflow.");
        if (task.Workflow is not null) return DerivationResult.No("That task was already a saved workflow.");
        if (task.Receipts.FirstOrDefault(r => r.Status is ExecutionStatus.Unverified or ExecutionStatus.PartiallyCompleted) is { } bad)
            return DerivationResult.No($"A step of that task ({bad.Tool}) wasn't fully verified, so I won't learn from it.");
        // join the durable receipts with the in-memory step details, in order
        var kept = new List<RecordedStep>();
        var j = 0;
        foreach (var r in task.Receipts)
        {
            while (j < recorded.Count && !(recorded[j].StepId == r.StepId && recorded[j].Tool == r.Tool)) j++;
            if (j == recorded.Count) return DerivationResult.No("I don't have the details of every step of that task any more (VoxStride may have restarted since). Run it once more, then save it.");
            var s = recorded[j++];
            if (s.Status != r.Status) return DerivationResult.No("The details I kept don't match the task's record, so I won't learn from it.");
            if (r.Status is ExecutionStatus.Verified or ExecutionStatus.Completed) kept.Add(s);
        }
        return Derive(name, kept, registry, "task:" + task.Id.ToString("N")[..8], time);
    }

    public static DerivationResult Derive(string name, IReadOnlyList<RecordedStep> steps, ToolRegistry registry, string origin, TimeProvider time)
    {
        name = name.Trim();
        if (!NamePattern.IsMatch(name)) return DerivationResult.No("Give the workflow a short name (letters, numbers and spaces).");
        if (steps.Count == 0) return DerivationResult.No("That task has no verified steps to learn from.");
        if (steps.Count > MaxSteps) return DerivationResult.No($"That task has more than {MaxSteps} steps; that's too long to save as one workflow.");
        if (steps.Any(s => s.Status is not (ExecutionStatus.Verified or ExecutionStatus.Completed)))
            return DerivationResult.No("Only verified steps can be learned.");
        var ctx = new Ctx();
        var outSteps = new List<WorkflowStep>();
        for (var k = 0; k < steps.Count; k++)
        {
            var s = steps[k];
            var id = "s" + (k + 1);
            if (Excluded(s.Tool)) return DerivationResult.No($"Step {k + 1} uses {s.Tool}, which a saved workflow can't do (it needs you present each time).");
            if (!registry.TryGet(s.Tool, out var tool)) return DerivationResult.No($"Step {k + 1} uses a tool that isn't available any more.");
            var step = new StepCtx(id, k, s.Mutates);
            var args = new JsonObject();
            var props = tool.Definition.ParametersSchema["properties"] as JsonObject;
            foreach (var (key, v) in s.Args)
            {
                var t = TopLevel(ctx, step, steps, key, v, props?[key] as JsonObject);
                if (t.Error is not null) return DerivationResult.No($"Step {k + 1} ({s.Tool}): {t.Error}");
                args[key] = t.Node;
            }
            if (step.Table is { } tb && tb.Rows >= 3) FillRowTokens(args, tb.Step, tb.Rows);
            var conditions = new List<WorkflowCondition>();
            if (s.Observed is JsonObject ob)
                foreach (var f in ConditionFlags)
                    if (ob[f] is JsonValue fv && fv.GetValueKind() is JsonValueKind.True or JsonValueKind.False) conditions.Add(new WorkflowCondition(f, fv.DeepClone()));
            outSteps.Add(new WorkflowStep(id, s.Tool, args, s.Mutates, tool.Definition.Risk, s.Status == ExecutionStatus.Verified ? "verified" : "completed",
                WorkflowIds.SchemaHash(tool.Definition), step.Deps.OrderBy(x => x, StringComparer.Ordinal).ToList(), conditions, Rollback(s.Tool)));
            ctx.Outputs.Add((id, s.Observed));
            if (Table(s) is { } table) ctx.Tables.Add((id, table));
        }
        var now = time.GetUtcNow();
        return new DerivationResult(new WorkflowDefinition(WorkflowIds.New("wf-"), name, 1, WorkflowState.Candidate, now, now, origin, ctx.Params, outSteps), null);
    }

    private sealed class Ctx
    {
        public readonly List<(string Id, JsonNode? Observed)> Outputs = [];
        public readonly List<(string Id, List<List<string>> Rows)> Tables = [];
        public readonly List<WorkflowParameter> Params = [];
        public readonly Dictionary<string, string> ParamByValue = new(StringComparer.Ordinal);
    }

    private sealed class StepCtx(string id, int index, bool mutates)
    {
        public string Id { get; } = id;
        public int Index { get; } = index;
        public bool Mutates { get; } = mutates;
        public HashSet<string> Deps { get; } = new(StringComparer.Ordinal);
        public (string Step, int Rows)? Table { get; set; }
    }

    private readonly record struct T(JsonNode? Node, string? Error);

    private static T TopLevel(Ctx c, StepCtx s, IReadOnlyList<RecordedStep> steps, string key, JsonNode? v, JsonObject? schema)
    {
        switch (v)
        {
            case null: return new(null, null);
            case JsonValue jv when jv.GetValueKind() != JsonValueKind.String: return new(v.DeepClone(), null);
            case JsonValue jv:
                var text = jv.GetValue<string>();
                if (schema?["enum"] is JsonArray e && e.Any(x => x?.ToString() == text)) return new(v.DeepClone(), null);
                if (Bind(c, s, text) is { } b) return new(b, null);
                if (KnownFolders.Contains(text.Trim())) return new(v.DeepClone(), null);
                return new(Param(c, s, key, text), null);
            case JsonArray list when PathList(key, schema, list):
            {
                // U11-D G-3: a top-level list of paths ("sources" of files_copy/files_move) holds the files the user chose,
                // exactly like a single "path": each entry is bound to an earlier result, kept as a bare known folder, or
                // becomes a path parameter given each run. It used to fall into the nested-data rule, which refuses any
                // free string, so a copy task could never be learned.
                var outA = new JsonArray();
                foreach (var item in list)
                {
                    var entry = item!.GetValue<string>();
                    if (Bind(c, s, entry) is { } bound) outA.Add(bound);
                    else if (KnownFolders.Contains(entry.Trim())) outA.Add(JsonValue.Create(entry));
                    else outA.Add(Param(c, s, key, entry, path: true));
                }
                return new(outA, null);
            }
            default:
                return Nested(c, s, key, v);
        }
    }

    /// <summary>A top-level argument that is a short list of path strings: its name says so (sources, paths, files) and the
    /// schema's items are strings. Rows, cells and other nested data never qualify (they are not path-named).</summary>
    internal static bool PathList(string key, JsonObject? schema, JsonArray list) =>
        list.Count is > 0 and <= 20
        && Regex.IsMatch(key, "^(sources?|paths?|files?)$", RegexOptions.IgnoreCase)
        && (schema is null || schema["items"]?["type"]?.GetValue<string>() is null or "string")
        && list.All(x => x is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() is { Length: > 0 and <= 400 });

    private static JsonObject Param(Ctx c, StepCtx s, string key, string value, bool path = false)
    {
        if (!c.ParamByValue.TryGetValue(value, out var name))
        {
            var baseName = (s.Mutates ? "output_" : "input_") + Snake(key);
            name = baseName;
            for (var i = 2; c.Params.Any(p => p.Name == name); i++) name = baseName + i;
            // U11-D: "destination"/"source"/"parent"/"dir" are places too (files_copy/files_move/files_create_folder); a text
            // parameter for them invited a name where a folder belongs
            var isPath = path || IsPathKey(key);
            // nothing from the learned run is kept as a default (a sub-folder can name a client or a person); the user gives
            // the value each run. Only the bare known folders (Desktop, Documents…) stay as constants, decided by the caller.
            c.Params.Add(new WorkflowParameter(name, isPath ? "path" : "text", $"{key} for step {s.Index + 1}"));
            c.ParamByValue[value] = name;
        }
        return new JsonObject { ["$param"] = name };
    }

    /// <summary>An argument naming a place (whole words of its snake_case name: "path", "destination", "parentFolder"; not
    /// "direction" or "resource").</summary>
    internal static bool IsPathKey(string key) => Regex.IsMatch(Snake(key), "(^|_)(paths?|folders?|files?|destination|sources?|parent|dir)(_|$)");

    private static string Snake(string key) =>
        Regex.Replace(key, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant() is var s && Regex.IsMatch(s, "^[a-z][a-z0-9_]{0,30}$") ? s : "value";

    private static T Nested(Ctx c, StepCtx s, string key, JsonNode node)
    {
        switch (node)
        {
            case JsonArray rows when rows.Count > 0 && rows.All(r => r is JsonArray ra && ra.All(x => x is JsonValue xv && xv.GetValueKind() == JsonValueKind.String)):
                foreach (var (id, table) in Enumerable.Reverse(c.Tables))
                {
                    if (rows.Count < table.Count || !table.Select((r, i) => r.SequenceEqual(((JsonArray)rows[i]!).Select(x => x!.GetValue<string>()))).All(b => b)) continue;
                    s.Deps.Add(id);
                    s.Table = (id, table.Count);
                    var bound = new JsonObject { ["$table"] = id };
                    if (rows.Count > table.Count)
                    {
                        var extra = new JsonArray();
                        foreach (var r in rows.Skip(table.Count))
                        {
                            var t = Nested(c, s, key, r!);
                            if (t.Error is not null) return t;
                            extra.Add(t.Node);
                        }
                        bound["append"] = extra;
                    }
                    return new(bound, null);
                }
                return Each(c, s, key, rows);
            case JsonArray a:
                return Each(c, s, key, a);
            case JsonObject o:
            {
                var outO = new JsonObject();
                foreach (var (k, x) in o)
                {
                    var t = x is null ? new T(null, null) : Nested(c, s, k, x);
                    if (t.Error is not null) return t;
                    outO[k] = t.Node;
                }
                return new(outO, null);
            }
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
            {
                var text = v.GetValue<string>();
                if (Bind(c, s, text) is { } b) return new(b, null);
                if (text.StartsWith('='))
                    return StructuralFormula(text) ? new(v.DeepClone(), null)
                        : new(null, $"a formula in '{key}' contains fixed values (numbers or text), so it could replay old data. I can't save this as a workflow.");
                if (TemplateLabel(text)) return new(Label(c, text), null);
                return new(null, $"a value in '{key}' is data that doesn't come from an earlier step, so replaying it could repeat old private data. I can't save this as a workflow.");
            }
            default:
                return new(node.DeepClone(), null);
        }
    }

    private static readonly Regex CellRef = new(@"(?:'[^']{1,31}'|[A-Za-z_][A-Za-z0-9_.]{0,30})!|\$?[A-Za-z]{1,3}\$?[0-9]{1,7}(?![0-9A-Za-z])|\{rows:s[0-9]{1,2}\}", RegexOptions.Compiled);

    /// <summary>A formula is kept only when it is structure: functions over cell ranges, small constants (up to two digits,
    /// e.g. ROUND(x,2)), no text in quotes and nothing secret-looking.</summary>
    internal static bool StructuralFormula(string f)
    {
        if (f.Length > 400 || f.Contains('"') || VoxStride.Core.Tools.MemoryPolicy.SecretReason(f) is not null) return false;
        var rest = CellRef.Replace(f, " ");
        return !Regex.IsMatch(rest, @"[0-9]{3,}") && Regex.IsMatch(rest, @"^[=A-Za-z0-9_ .,:;()+\-*/^<>&%]*$");
    }

    /// <summary>Template wording (a sheet name, a column or row title): short, no digits, nothing personal, sensitive,
    /// secret or instruction-like. Kept as a parameter whose default is shown at review and can be changed.</summary>
    internal static bool TemplateLabel(string t) =>
        t.Trim().Length is > 0 and <= 40 && !t.Any(char.IsDigit) && !t.Any(ch => ch is '@' or '/' or '\\' or ':' or '<' or '>')
        && VoxStride.Core.Tools.MemoryPolicy.Classify(t) == VoxStride.Core.Tools.MemorySensitivity.Normal
        && VoxStride.Core.Tools.MemoryPolicy.SecretReason(t) is null && !VoxStride.Core.Tools.RememberTool.LooksLikeInstruction(t);

    private static JsonObject Label(Ctx c, string value)
    {
        if (!c.ParamByValue.TryGetValue("\u0001label:" + value, out var name))
        {
            name = "text_" + (c.Params.Count(p => p.Name.StartsWith("text_", StringComparison.Ordinal)) + 1);
            c.Params.Add(new WorkflowParameter(name, "text", "fixed text in the template (shown at review; change it if it's private)", false, value));
            c.ParamByValue["\u0001label:" + value] = name;
        }
        return new JsonObject { ["$param"] = name };
    }

    private static T Each(Ctx c, StepCtx s, string key, JsonArray a)
    {
        var outA = new JsonArray();
        foreach (var x in a)
        {
            var t = x is null ? new T(null, null) : Nested(c, s, key, x);
            if (t.Error is not null) return t;
            outA.Add(t.Node);
        }
        return new(outA, null);
    }

    /// <summary>A binding to a value an earlier step returned (an id, path or url), as a stable selector when it sits in a list.</summary>
    private static JsonObject? Bind(Ctx c, StepCtx s, string value)
    {
        if (value.Length < 2 || value.All(char.IsDigit) || value is "true" or "false") return null;
        foreach (var (id, observed) in Enumerable.Reverse(c.Outputs))
        {
            if (observed is null) continue;
            if (Find(observed, value, "", null, null) is { } hit)
            {
                s.Deps.Add(id);
                if (hit.Array is null) return new JsonObject { ["$from"] = id, ["path"] = hit.Path };
                var pick = new JsonObject { ["$pick"] = id, ["array"] = hit.Array, ["field"] = hit.Field, ["match"] = hit.Match };
                if (hit.ByName is { } nameField)
                {
                    // no stable structural selector: the item is chosen by name each run (a parameter), never by the learned name
                    var stem = "choose_" + Snake(hit.Array.Length == 0 ? "item" : hit.Array.Split('.')[^1]);
                    var pname = stem;
                    for (var i = 2; c.Params.Any(p => p.Name == pname); i++) pname = stem + i;
                    c.Params.Add(new WorkflowParameter(pname, "text", $"which item of step {id[1..]}'s list to use (its {nameField})"));
                    pick["matchParams"] = new JsonObject { [nameField] = pname };
                }
                return pick;
            }
        }
        return null;
    }

    private sealed record Hit(string Path, string? Array, string? Field, JsonObject? Match, string? ByName = null);

    private static bool BindableKey(string k) =>
        k is "id" or "path" or "file" or "folder" or "url" || k.EndsWith("Id", StringComparison.Ordinal);

    private static Hit? Find(JsonNode node, string value, string path, string? arrayPath, JsonArray? array)
    {
        if (node is JsonObject o)
        {
            foreach (var (k, v) in o)
            {
                var p = path.Length == 0 ? k : path + "." + k;
                if (v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String && BindableKey(k) && jv.GetValue<string>() == value)
                {
                    if (array is null) return new Hit(p, null, null, null);
                    return Selector(o, k, array, out var byName) is { } m ? new Hit(p, arrayPath, k, m, byName) : null;
                }
                if (v is JsonObject || v is JsonArray && array is null)       // one list level: selectors are relative to a top-level list
                    if (Find(v, value, p, arrayPath, array) is { } h) return h;
            }
        }
        else if (node is JsonArray a)
        {
            for (var i = 0; i < a.Count; i++)
                if (a[i] is JsonObject el && Find(el, value, "", path, a) is { } h) return h;
        }
        return null;
    }

    /// <summary>Structural identifying fields of a list entry (role, automation id, app, kind, type, and a label only when
    /// it is template wording), unique within the list. When they aren't unique, the entry's name becomes a run-time
    /// parameter (<paramref name="byName"/>) instead of being stored. Null when neither works.</summary>
    private static JsonObject? Selector(JsonObject el, string field, JsonArray array, out string? byName)
    {
        byName = null;
        var m = new JsonObject();
        foreach (var f in StableMatchFields)
            if (f != field && el[f] is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() is { Length: > 0 and <= 80 } sv
                && (f != "label" || TemplateLabel(sv)) && VoxStride.Core.Tools.MemoryPolicy.SecretReason(sv) is null) m[f] = sv;
        if (Unique(m, array)) return m;
        foreach (var nf in new[] { "name", "file", "title" })
            if (nf != field && el[nf] is JsonValue nv && nv.GetValueKind() == JsonValueKind.String)
            {
                byName = nf;
                return m;                                              // may be empty: the name given at run time picks the entry
            }
        return null;
    }

    internal static bool Matches(JsonObject el, JsonObject match) =>
        match.All(kv => el[kv.Key] is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() == kv.Value!.GetValue<string>());

    private static bool Unique(JsonObject m, JsonArray array) => m.Count > 0 && array.Count(x => x is JsonObject o && Matches(o, m)) == 1;

    /// <summary>The rows of a whole CSV read (blocks of kind "row"), or null when the read was partial.</summary>
    internal static List<List<string>>? Table(RecordedStep s) => s.Tool == "files_read_document" ? TableFrom(s.Observed) : null;

    internal static List<List<string>>? TableFrom(JsonNode? observed)
    {
        if (observed is not JsonObject o || o["format"]?.GetValue<string>() != "csv" || o["complete"]?.GetValue<bool>() != true || o["nextStart"] is not null) return null;
        if (o["blocks"] is not JsonArray blocks || blocks.Count == 0) return null;
        var rows = new List<List<string>>();
        foreach (var b in blocks)
        {
            if (b?["kind"]?.GetValue<string>() != "row") return null;
            rows.Add(b["text"]!.GetValue<string>().Split(" | ").ToList());
        }
        return rows;
    }

    /// <summary>In formulas of a step bound to a table, references to the table's last row become "{rows:sN}".</summary>
    private static void FillRowTokens(JsonNode node, string tableStep, int rows)
    {
        var re = new Regex(@"(?<=[A-Za-z]\$?)" + rows + @"(?!\d)");
        void Walk(JsonNode? n, Action<JsonNode> replace)
        {
            switch (n)
            {
                case JsonObject o when o.ContainsKey("$table") || o.ContainsKey("$param") || o.ContainsKey("$from") || o.ContainsKey("$pick"):
                    if (o["append"] is JsonArray ap) Walk(ap, _ => { });
                    break;
                case JsonObject o:
                    foreach (var k in o.Select(kv => kv.Key).ToList()) { var key = k; Walk(o[key], r => o[key] = r); }
                    break;
                case JsonArray a:
                    for (var i = 0; i < a.Count; i++) { var idx = i; Walk(a[idx], r => a[idx] = r); }
                    break;
                case JsonValue v when v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() is var s && s.StartsWith('=') && re.IsMatch(s):
                    replace(new JsonObject { ["$text"] = re.Replace(s, "{rows:" + tableStep + "}") });
                    break;
            }
        }
        Walk(node, _ => { });
    }

    private static string? Rollback(string tool) => tool switch
    {
        "files_create_document" or "files_copy" or "files_create_folder" or "memory_export" => "Move the created item to the Recycle Bin (files_recycle; asks you first).",
        "files_edit_workbook" => "Undo the edit with files_undo_document_edit.",
        "files_move" or "files_rename" => "Move or rename it back (files_move / files_rename; asks you first).",
        "files_recycle" => "Restore it from the Recycle Bin yourself.",
        _ => null,
    };
}
