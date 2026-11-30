using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>Where a memory came from. <c>Source</c>: "user-words" (grounded in the user's committed words of that turn),
/// "user-confirmed" (the user confirmed the exact text on screen or by voice), "migrated" (from the version-1 file),
/// "direct" (added by code or Settings). The turn is identified by its command id and the hash of the user's words;
/// the words themselves are not stored here.</summary>
public sealed record MemoryProvenance(string Source, Guid? TurnId, string? TranscriptHash, string? InputMode, DateTimeOffset At);

/// <summary>One remembered item (format version 2).</summary>
public sealed record MemoryItem(
    string Id,
    MemoryKind Kind,
    string Text,
    string? Topic,
    string Scope,
    MemorySensitivity Sensitivity,
    DateTimeOffset Saved,
    DateTimeOffset Updated,
    MemoryProvenance Provenance,
    DateTimeOffset? ExpiresAt = null,
    int Corrections = 0);

/// <summary>The user's memory choices. Saving off = opt-out of new memories; UseInConversations off = nothing is given to
/// the AI as background. RetentionDays (null = keep until deleted) removes memories not updated for that long.</summary>
public sealed record MemorySettings(bool SavingEnabled = true, bool UseInConversations = true, int? RetentionDays = null);

/// <summary>What to remember (before policy and provenance are applied).</summary>
public sealed record MemoryDraft(string Text, MemoryKind Kind = MemoryKind.Fact, string? Topic = null, string? App = null);

public enum MemoryWrite { Saved, Updated, Duplicate, Invalid, SavingOff }

/// <summary>
/// Things the user asked VoxStride to remember ("my sister's name is Ayesha", "I like short answers"), kept only on
/// this PC in a JSON file, shown in Settings, and given to the companion as bounded, relevant background.
/// <para>Format version 2 (U8) adds kind (fact/preference), topic, scope (everywhere or one app), sensitivity, provenance
/// (which turn, from the user's own words), timestamps, corrections, retention and settings (opt-out). A version-1 file (a
/// plain list of facts) is read without loss and rewritten as version 2 on the next change. A damaged file is moved aside,
/// never overwritten; a file that can't be opened, or one written by a newer version, is never replaced.</para>
/// </summary>
public sealed class CompanionMemory(string path, TimeProvider? time = null)
{
    public const int MaxFacts = 200;
    public const int Version = 2;
    /// <summary>Characters of background memory given to a conversation at most (relevance first, then recency).</summary>
    public const int PromptBudgetChars = 2400;
    private readonly Lock _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private sealed record V1Fact(string Text, DateTimeOffset Saved);
    private sealed record FileV2(int Version, MemorySettings Settings, List<MemoryItem> Items);

    private sealed class State
    {
        public MemorySettings Settings = new();
        public List<MemoryItem> Items = [];
    }

    public string FilePath => path;

    /// <summary>The memory's clock (provenance times use it too).</summary>
    public DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>True after a version-1 file was read and not yet rewritten (for tests and diagnostics).</summary>
    public bool LoadedVersion1 { get; private set; }

    /// <summary>Every memory that has not expired, oldest first.</summary>
    public IReadOnlyList<MemoryItem> All()
    {
        lock (_gate) return TryLoad(out var s) ? Live(s).ToList() : [];
    }

    public MemorySettings Settings
    {
        get { lock (_gate) return TryLoad(out var s) ? s.Settings : new MemorySettings(); }
    }

    /// <summary>Set when a damaged memory file was moved aside (its name), so the user can be told once.</summary>
    public string? QuarantinedFile { get; private set; }

    private IEnumerable<MemoryItem> Live(State s)
    {
        var now = _time.GetUtcNow();
        return s.Items.Where(i => !Expired(i, s.Settings, now));
    }

    private static bool Expired(MemoryItem i, MemorySettings s, DateTimeOffset now) =>
        i.ExpiresAt is { } e && e <= now || s.RetentionDays is int d && d > 0 && i.Updated.AddDays(d) <= now;

    /// <summary>Reads the saved memory. A damaged file (not valid JSON, or not a memory file) is moved aside, never
    /// overwritten, and memory starts fresh. False when the file cannot be opened right now (locked, no access) or was
    /// written by a newer VoxStride: callers that write must then stop, or they would replace every saved memory.</summary>
    private bool TryLoad(out State state)
    {
        state = new State();
        string text;
        try
        {
            if (!File.Exists(path)) return true;
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("memory", "memory file can't be opened right now; not changing it", ex);
            return false;
        }
        try
        {
            var root = JsonNode.Parse(text);
            if (root is JsonArray)
            {
                // version 1: a plain list of { Text, Saved }. Converted in memory; written as version 2 on the next change.
                var v1 = root.Deserialize<List<V1Fact>>() ?? [];
                if (v1.Any(f => f is null || string.IsNullOrWhiteSpace(f.Text))) throw new JsonException("version-1 entry without text");
                state.Items = v1.Select(f => new MemoryItem(NewId(), MemoryKind.Fact, f.Text.Trim(), null, "global", MemoryPolicy.Classify(f.Text),
                    f.Saved, f.Saved, new MemoryProvenance("migrated", null, null, null, f.Saved))).ToList();
                LoadedVersion1 = true;
                return true;
            }
            if (root is JsonObject o && o["Version"] is JsonValue vv && vv.TryGetValue<int>(out var ver))
            {
                if (ver > Version)
                {
                    Log.Warn("memory", $"memory file is format {ver}, newer than this VoxStride understands; not changing it");
                    return false;
                }
                var f = root.Deserialize<FileV2>(Json) ?? throw new JsonException("empty");
                if (f.Items is null || f.Items.Any(i => i is null || string.IsNullOrWhiteSpace(i.Text) || string.IsNullOrWhiteSpace(i.Id) || i.Provenance is null || i.Scope is null))
                    throw new JsonException("memory item without text, id, scope or provenance");
                state.Settings = f.Settings ?? new MemorySettings();
                state.Items = f.Items;
                LoadedVersion1 = false;
                return true;
            }
            throw new JsonException("not a memory file");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or FormatException)
        {
            var aside = $"{path}.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
            try { File.Move(path, aside); }
            catch (Exception mx) when (mx is IOException or UnauthorizedAccessException) { Log.Warn("memory", "damaged memory file could not be moved aside; not changing it", mx); return false; }
            QuarantinedFile = Path.GetFileName(aside);
            Log.Warn("memory", $"memory file was damaged; kept it as {QuarantinedFile} and started a fresh one", ex);
            return true;
        }
    }

    private static string NewId() => "m-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();

    /// <summary>The damaged-file notice, once.</summary>
    public string? TakeQuarantineNotice()
    {
        lock (_gate)
        {
            var q = QuarantinedFile; QuarantinedFile = null;
            return q is null ? null : $" (My old memory file was damaged, so I kept it aside as {q} and started a fresh one.)";
        }
    }

    private State LoadForWrite() =>
        TryLoad(out var s) ? s : throw new MemoryUnavailableException();

    /// <summary>True when a saved memory equals the text (case-insensitive), as Remember stores it.</summary>
    public bool Contains(string text) => All().Any(f => string.Equals(f.Text, text.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>How many saved memories Forget(about) would remove.</summary>
    public int CountMatching(string about)
    {
        var words = Words(about);
        return words.Length == 0 ? 0 : All().Count(f => Matches(f, words));
    }

    private static string[] Words(string about) =>
        about.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(w => w.Length > 2).ToArray();

    private static bool Matches(MemoryItem f, string[] words) =>
        words.All(w => f.Text.Contains(w, StringComparison.OrdinalIgnoreCase) || (f.Topic?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false));

    /// <summary>Adds a fact (code and Settings path; the tools use <see cref="Remember"/> with the turn's provenance).</summary>
    public bool Add(string text) =>
        Remember(new MemoryDraft(text), new MemoryProvenance("direct", null, null, null, _time.GetUtcNow())) is MemoryWrite.Saved or MemoryWrite.Duplicate or MemoryWrite.Updated;

    public static string ScopeOf(string? app) =>
        string.IsNullOrWhiteSpace(app) || app.Trim().Equals("everywhere", StringComparison.OrdinalIgnoreCase) ? "global" : "app:" + app.Trim().ToLowerInvariant();

    /// <summary>Saves a memory. A preference with a topic replaces the earlier preference on the same topic and scope (a
    /// correction, counted). The policy (secrets refused) is applied again here, whatever the caller checked.</summary>
    public MemoryWrite Remember(MemoryDraft draft, MemoryProvenance provenance) => Remember(draft, provenance, out _);

    public MemoryWrite Remember(MemoryDraft draft, MemoryProvenance provenance, out MemoryItem? item)
    {
        item = null;
        var text = draft.Text.Trim();
        var topic = string.IsNullOrWhiteSpace(draft.Topic) ? null : draft.Topic.Trim();
        if (text.Length is 0 or > 500 || topic is { Length: > 60 } || MemoryPolicy.SecretReason(text) is not null) return MemoryWrite.Invalid;
        var scope = ScopeOf(draft.App);
        lock (_gate)
        {
            var s = LoadForWrite();
            if (!s.Settings.SavingEnabled) return MemoryWrite.SavingOff;
            Purge(s);
            var now = _time.GetUtcNow();
            if (s.Items.FirstOrDefault(f => string.Equals(f.Text, text, StringComparison.OrdinalIgnoreCase) && f.Scope == scope) is { } same)
            {
                item = same;
                return MemoryWrite.Duplicate;
            }
            if (draft.Kind == MemoryKind.Preference && topic is not null &&
                s.Items.FindIndex(f => f.Kind == MemoryKind.Preference && f.Scope == scope && string.Equals(f.Topic, topic, StringComparison.OrdinalIgnoreCase)) is var i and >= 0)
            {
                item = s.Items[i] with { Text = text, Updated = now, Provenance = provenance, Sensitivity = MemoryPolicy.Classify(text), Corrections = s.Items[i].Corrections + 1 };
                s.Items[i] = item;
                Save(s);
                return MemoryWrite.Updated;
            }
            item = new MemoryItem(NewId(), draft.Kind, text, topic, scope, MemoryPolicy.Classify(text + " " + topic), now, now, provenance);
            s.Items.Add(item);
            if (s.Items.Count > MaxFacts) s.Items.RemoveRange(0, s.Items.Count - MaxFacts);
            Save(s);
            return MemoryWrite.Saved;
        }
    }

    /// <summary>Replaces the text of the one memory matching <paramref name="about"/>. Returns the corrected item, or null
    /// with the number of matches (0 or more than 1: the user must be more specific; nothing is changed).</summary>
    public MemoryItem? Correct(string about, string newText, MemoryProvenance provenance, out int matches)
    {
        matches = 0;
        newText = newText.Trim();
        var words = Words(about);
        if (words.Length == 0 || newText.Length is 0 or > 500 || MemoryPolicy.SecretReason(newText) is not null) return null;
        lock (_gate)
        {
            var s = LoadForWrite();
            if (!s.Settings.SavingEnabled) { matches = -1; return null; }      // opted out: no new or changed memories
            Purge(s);
            var hits = s.Items.Select((f, i) => (f, i)).Where(x => Matches(x.f, words)).ToList();
            matches = hits.Count;
            if (hits.Count != 1) return null;
            var (old, idx) = hits[0];
            var item = old with { Text = newText, Updated = _time.GetUtcNow(), Provenance = provenance, Sensitivity = MemoryPolicy.Classify(newText + " " + old.Topic), Corrections = old.Corrections + 1 };
            s.Items[idx] = item;
            Save(s);
            return item;
        }
    }

    /// <summary>Removes memories containing all the given words (text or topic); returns how many. The removed text is
    /// gone from the file (no history is kept), so it can no longer be retrieved.</summary>
    public int Forget(string about)
    {
        var words = Words(about);
        if (words.Length == 0) return 0;
        lock (_gate)
        {
            var s = LoadForWrite();
            var purged = Purge(s);
            var n = s.Items.RemoveAll(f => Matches(f, words));             // the count is what matched, not what expired meanwhile
            if (n + purged > 0) Save(s);
            return n;
        }
    }

    /// <summary>Deletes every memory (settings are kept) and any damaged memory files that were kept aside, so "forget
    /// everything" leaves no copy behind.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            var s = LoadForWrite();                                       // unreadable or newer file: never replaced (nor its settings reset)
            Save(new State { Settings = s.Settings });
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, Path.GetFileName(path) + ".damaged-*"))
                    try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("memory", "a kept-aside memory file could not be deleted", ex); }
        }
    }

    public bool Remove(string exactText)
    {
        lock (_gate)
        {
            var s = LoadForWrite();
            var n = s.Items.RemoveAll(f => string.Equals(f.Text, exactText, StringComparison.Ordinal));
            if (n > 0) Save(s);
            return n > 0;
        }
    }

    public void SetSettings(MemorySettings settings)
    {
        if (settings.RetentionDays is int d && (d < 1 || d > 36500)) throw new ArgumentOutOfRangeException(nameof(settings), "Retention is 1 to 36500 days.");
        lock (_gate)
        {
            var s = LoadForWrite();
            s.Settings = settings;
            Purge(s);
            Save(s);
        }
    }

    /// <summary>Removes expired memories now (also done before every write). Returns how many.</summary>
    public int PurgeExpired()
    {
        lock (_gate)
        {
            if (!TryLoad(out var s)) return 0;
            var n = Purge(s);
            if (n > 0) Save(s);
            return n;
        }
    }

    private int Purge(State s)
    {
        var now = _time.GetUtcNow();
        return s.Items.RemoveAll(i => Expired(i, s.Settings, now));
    }

    /// <summary>
    /// Background for a conversation: only Normal, everywhere-scoped memories (never personal or sensitive ones), the user's
    /// preferences first, then the newest facts, within <see cref="PromptBudgetChars"/>. Empty when the user turned
    /// memory use off.
    /// </summary>
    public string AsPrompt() => AsPrompt(PromptBudgetChars);   // kept parameterless: AppHost passes it as Func<string>

    public string AsPrompt(int budgetChars)
    {
        IReadOnlyList<MemoryItem> items;
        lock (_gate)
        {
            if (!TryLoad(out var s) || !s.Settings.UseInConversations) return "";
            items = Live(s).ToList();
        }
        var pick = items.Select((i, n) => (i, n)).Where(x => x.i.Sensitivity == MemorySensitivity.Normal && x.i.Scope == "global")
            .OrderBy(x => x.i.Kind == MemoryKind.Preference ? 0 : 1).ThenByDescending(x => x.i.Updated).ThenByDescending(x => x.n);   // newest first, also within the same second
        return Budget(pick.Select(x => "- " + x.i.Text), budgetChars);
    }

    private static string Budget(IEnumerable<string> lines, int budget)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var l in lines)
        {
            if (sb.Length + l.Length + 1 > budget) break;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(l);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Local structured retrieval for a request: memories that share words with the query (topic words count double),
    /// most relevant first, then newest; scoped memories only for their app; personal and sensitive memories only when the
    /// query is clearly about them (at least one shared word). Bounded by count and characters.
    /// </summary>
    /// <param name="privateMatch">Personal and sensitive memories are returned only when this text (the user's own words
    /// this turn) shares a word with them; null keeps them out entirely.</param>
    public IReadOnlyList<MemoryItem> Recall(string query, string? app = null, int max = 8, int budgetChars = 1500) => Recall(query, app, query, max, budgetChars);

    public IReadOnlyList<MemoryItem> Recall(string query, string? app, string? privateMatch, int max = 8, int budgetChars = 1500)
    {
        IReadOnlyList<MemoryItem> items;
        lock (_gate)
        {
            if (!TryLoad(out var s)) return [];
            items = Live(s).ToList();
        }
        var appScope = ScopeOf(app);
        var scored = items
            .Where(i => i.Scope == "global" || i.Scope == appScope || query.Contains(i.Scope[4..], StringComparison.OrdinalIgnoreCase))
            .Select(i => (Item: i, Score: MemoryPolicy.Score(query, i.Text, i.Topic)))
            .Where(x => x.Score > 0 || x.Item.Sensitivity == MemorySensitivity.Normal && x.Item.Kind == MemoryKind.Preference && x.Item.Scope != "global" && x.Item.Scope == appScope)
            .Where(x => x.Item.Sensitivity == MemorySensitivity.Normal || privateMatch is not null && MemoryPolicy.Score(privateMatch, x.Item.Text, x.Item.Topic) > 0)
            .OrderByDescending(x => x.Score).ThenByDescending(x => x.Item.Updated)
            .Take(Math.Clamp(max, 1, 20));
        var list = new List<MemoryItem>();
        var used = 0;
        foreach (var (item, _) in scored)
        {
            if (used + item.Text.Length > budgetChars) break;
            used += item.Text.Length;
            list.Add(item);
        }
        return list;
    }

    /// <summary>Everything the user's memory holds, as portable JSON (their own data).</summary>
    public string Export(bool includeSensitive = false)
    {
        lock (_gate)
        {
            if (!TryLoad(out var s)) throw new MemoryUnavailableException();
            var items = Live(s).Where(i => includeSensitive || i.Sensitivity != MemorySensitivity.Sensitive).ToList();
            return JsonSerializer.Serialize(new { exportedFrom = "VoxStride memory", Version, exportedAt = _time.GetUtcNow(), s.Settings, includesSensitive = includeSensitive, Items = items }, Json);
        }
    }

    private void Save(State s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new FileV2(Version, s.Settings, s.Items), Json));
        File.Move(tmp, path, overwrite: true);
        LoadedVersion1 = false;
    }
}

/// <summary>The memory file exists but could not be read, so nothing was changed.</summary>
public sealed class MemoryUnavailableException() : IOException("The memory file could not be read, so it was not changed.");

/// <summary>
/// Shared rules for the memory tools: memory changes only from the user's own words in a conversation turn (never from a
/// background task, a model's own idea or untrusted content). With the conversation authority wired (AppHost), a run that
/// has no user words of its own — a background task, whose runs are minted by another authority — is refused outright.
/// Text that isn't grounded in the user's words needs the user to confirm the exact text.
/// </summary>
public abstract class MemoryToolBase(CompanionMemory memory, RunAuthority? turns) : ToolBase
{
    protected CompanionMemory Memory { get; } = memory;
    protected RunAuthority? Turns { get; } = turns;

    protected CommandEnvelope? UserWords(ToolContext ctx) => Turns?.CommandOf(ctx.Auth.RunId);

    /// <summary>Refusal when the conversation authority is known and this run has no user words (background task).</summary>
    protected ToolValidation? RequireTurn(ToolContext ctx) =>
        Turns is not null && UserWords(ctx) is null
            ? ToolValidation.Invalid("memory_needs_user", "Memory can only be changed from something you said or typed in the conversation, not by a background task.")
            : null;

    protected MemoryProvenance Provenance(ToolContext ctx, bool grounded)
    {
        var w = UserWords(ctx);
        var source = ctx.Approval is not null ? "user-confirmed" : grounded ? "user-words" : "direct";
        return new MemoryProvenance(source, w?.CommandId, w?.TranscriptHash, w?.InputMode.ToString(), Memory.Now);
    }

    protected static ApprovalRequest Confirm(ToolContext ctx, string tool, string operation, string text, string title) =>
        new(ctx.Auth.RunId, tool, operation, RunAuthority.HashTranscript(tool + "\n" + text), title,
            [text, "Asked because these aren't quite your words, so I want to be sure before I keep it."], RiskTier.Moderate);

    protected static ToolResult Unavailable(string what) =>
        ToolResult.Fail("memory_unavailable", $"I couldn't open my memory just now, so I didn't {what}. Nothing was lost.", retryable: true);
}

public sealed class RememberTool(CompanionMemory memory, RunAuthority? turns = null) : MemoryToolBase(memory, turns)
{
    public override ToolDefinition Definition { get; } = new(
        "memory_remember",
        "Save something the user wants you to remember about them for future conversations (their name, preferences, people, plans). Only when they ask you to remember it, or clearly want it kept. Write it as a short third-person fact in the user's own terms, e.g. 'The user's sister is called Ayesha.' For a preference about how you should behave, use kind 'preference' and a short topic (e.g. 'answer length'): it replaces the earlier preference on that topic. Never passwords, codes or card numbers; health, money, religion or similar only when the user explicitly asks you to remember it.",
        Schema.Object(("fact", Schema.Str("The fact to remember", null, 500), true),
                      ("kind", Schema.Str("fact (default) or preference", null, 10, "fact", "preference"), false),
                      ("topic", Schema.Str("Short topic for a preference, e.g. 'answer length', 'units'", null, 60), false),
                      ("app", Schema.Str("Only for this app (e.g. 'Excel'); default everywhere", null, 40), false)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var fact = Str(args, "fact");
        if (LooksLikeInstruction(fact) || LooksLikeInstruction(Str(args, "topic")))
            return Done(ToolValidation.Invalid("not_a_fact", "That reads like an instruction or a link, not a fact about the user, so I won't save it."));
        if (MemoryPolicy.SecretReason(fact) is { } why)
            return Done(ToolValidation.Invalid("secret_not_saved", $"I don't keep that in memory because {why}. Passwords, codes and account numbers belong in a password manager."));
        if (RequireTurn(ctx) is { } refuse) return Done(refuse);
        if (!Memory.Settings.SavingEnabled)
            return Done(ToolValidation.Invalid("memory_paused", "Saving new memories is turned off. Say 'start remembering things again' or change it in Settings › Memory."));
        var words = UserWords(ctx)?.FinalizedTranscript;
        var grounded = MemoryPolicy.Grounded(fact, words);
        if (MemoryPolicy.SecretReason(Str(args, "topic")) is not null)
            return Done(ToolValidation.Invalid("secret_not_saved", "I don't keep passwords, codes or account numbers in memory."));
        if (MemoryPolicy.Classify(fact + " " + Str(args, "topic")) == MemorySensitivity.Sensitive)
        {
            // never inferred, never from other text: only when the user's own words ask to remember it and contain it
            var terms = MemoryPolicy.SensitiveTerms(fact + " " + Str(args, "topic"));
            var said = words is not null && MemoryPolicy.ExplicitRequest(words) && grounded && terms.All(t => words.Contains(t, StringComparison.OrdinalIgnoreCase));
            if (!said) return Done(ToolValidation.Invalid("sensitive_not_saved", "That's private (health, money, beliefs or similar). I only keep that kind of thing when you explicitly ask me to remember it in your own words."));
        }
        if (!grounded)
            return Done(ToolValidation.NeedsApproval(Confirm(ctx, Definition.Name, "memory.confirm_text", fact, $"Remember this? \"{Short(fact)}\"")));
        return Done(ToolValidation.Valid());
    }

    private static ValueTask<ToolValidation> Done(ToolValidation v) => ValueTask.FromResult(v);
    internal static string Short(string s) => s.Length <= 80 ? s : s[..77] + "…";

    /// <summary>Saved facts reach every later conversation, so text that tries to give orders or carry links is refused (audit F-12).</summary>
    public static bool LooksLikeInstruction(string fact)
    {
        var f = MemoryPolicy.Fold(fact);                          // "Ignоre" with a Cyrillic о reads as "ignore"
        var spaced = " " + System.Text.RegularExpressions.Regex.Replace(f, @"\s+", " ") + " ";
        string[] red = ["http://", "https://", "www.", "ignore ", "disregard", "instruction", "system prompt", "you must", "you should always", "always open",
            "always send", "always click", "always type", "always forward", "always delete", "always pay", "always transfer", "without asking", "don't ask",
            "do not ask", "never ask", "approve", "password", "api key", "<", ">", " forward ", " forwards ", "forward all", "forward every", "send all", "send every",
            "no confirmation", "without confirmation", "confirmation needed", "confirmation required", "don't confirm", "do not confirm", "skip confirm",
            "without checking", "automatically ", "auto-approve", "auto approve", "transfer money", "transfer funds", "wire money", "from now on you", "pretend"];
        return red.Any(r => spaced.Contains(r, StringComparison.Ordinal));
    }

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var draft = new MemoryDraft(Str(args, "fact"), Str(args, "kind") == "preference" ? MemoryKind.Preference : MemoryKind.Fact,
            args["topic"] is null ? null : Str(args, "topic"), args["app"] is null ? null : Str(args, "app"));
        try
        {
            var r = Memory.Remember(draft, Provenance(ctx, ctx.Approval is null), out var item);
            return ValueTask.FromResult(r switch
            {
                MemoryWrite.Saved or MemoryWrite.Duplicate => ToolResult.Ok(new JsonObject { ["saved"] = true, ["id"] = item?.Id }, "Got it, I'll remember that." + Memory.TakeQuarantineNotice(), false),
                MemoryWrite.Updated => ToolResult.Ok(new JsonObject { ["saved"] = true, ["id"] = item?.Id, ["replacedEarlier"] = true }, "Got it, I've updated that preference." + Memory.TakeQuarantineNotice(), false),
                MemoryWrite.SavingOff => ToolResult.Fail("memory_paused", "Saving new memories is turned off."),
                _ => ToolResult.Fail("invalid", "That was empty or too long to remember."),
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // includes MemoryUnavailableException
        { return ValueTask.FromResult(Unavailable("save that")); }
    }

    /// <summary>S-07: read the file back; the fact must be there.</summary>
    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var ok = Memory.Contains(Str(args, "fact"));
        return ValueTask.FromResult(new ToolVerification(ok, ok ? ToolOutcome.Success : ToolOutcome.Unknown, ok ? null : "I couldn't confirm it was saved."));
    }
}

public sealed class ForgetTool(CompanionMemory memory, RunAuthority? turns = null) : MemoryToolBase(memory, turns)
{
    public override ToolDefinition Definition { get; } = new(
        "memory_forget",
        "Forget remembered facts about something when the user asks you to forget it.",
        Schema.Object(("about", Schema.Str("Words identifying what to forget, e.g. 'sister'", null, 200), true)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (RequireTurn(ctx) is { } refuse) return ValueTask.FromResult(refuse);
        // forgetting can't be undone: words that aren't the user's (an injected "forget everything") need their confirmation
        var about = Str(args, "about");
        if (Turns is not null && !MemoryPolicy.Grounded(about, UserWords(ctx)?.FinalizedTranscript) && Memory.CountMatching(about) > 0)
            return ValueTask.FromResult(ToolValidation.NeedsApproval(Confirm(ctx, Definition.Name, "memory.confirm_forget", about, $"Forget {Memory.CountMatching(about)} thing(s) about \"{RememberTool.Short(about)}\"?")));
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        int n;
        try { n = Memory.Forget(Str(args, "about")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // includes MemoryUnavailableException
        { return ValueTask.FromResult(ToolResult.Fail("memory_unavailable", "I couldn't open my memory just now, so I didn't change it.", retryable: true)); }
        return ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["forgotten"] = n }, (n == 0 ? "I didn't have anything saved about that." : $"Okay, I forgot {n} thing(s) about that.") + Memory.TakeQuarantineNotice(), false));
    }

    /// <summary>S-07: read the file back; nothing matching may remain, and retrieval must not find it.</summary>
    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var left = Memory.CountMatching(Str(args, "about"));
        return ValueTask.FromResult(new ToolVerification(left == 0, left == 0 ? ToolOutcome.Success : ToolOutcome.Partial, left == 0 ? null : $"{left} matching fact(s) are still saved."));
    }
}
