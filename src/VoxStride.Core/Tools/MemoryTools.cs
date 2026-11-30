using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>
/// Things the user asked VoxStride to remember ("my sister's name is Ayesha", "I like short answers"), kept only on
/// this PC in a JSON file, shown in Settings, and given to the companion at the start of each conversation.
/// </summary>
public sealed class CompanionMemory(string path)
{
    public const int MaxFacts = 200;
    private readonly Lock _gate = new();

    public sealed record Fact(string Text, DateTimeOffset Saved);

    public IReadOnlyList<Fact> All()
    {
        lock (_gate) return TryLoad(out var list) ? list : [];
    }

    /// <summary>Set when a damaged memory file was moved aside (its name), so the user can be told once.</summary>
    public string? QuarantinedFile { get; private set; }

    /// <summary>Reads the saved facts. A damaged file (not valid JSON) is moved aside, never overwritten, and memory
    /// starts fresh. False when the file cannot be opened right now (locked, no access): callers that write must then
    /// stop, or they would replace every saved fact with only the new one.</summary>
    private bool TryLoad(out List<Fact> list)
    {
        list = [];
        try
        {
            if (!File.Exists(path)) return true;
            list = JsonSerializer.Deserialize<List<Fact>>(File.ReadAllText(path)) ?? [];
            return true;
        }
        catch (JsonException ex)
        {
            var aside = $"{path}.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
            try { File.Move(path, aside); }
            catch (Exception mx) when (mx is IOException or UnauthorizedAccessException) { Log.Warn("memory", "damaged memory file could not be moved aside; not changing it", mx); return false; }
            QuarantinedFile = Path.GetFileName(aside);
            Log.Warn("memory", $"memory file was damaged; kept it as {QuarantinedFile} and started a fresh one", ex);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("memory", "memory file can't be opened right now; not changing it", ex);
            return false;
        }
    }

    /// <summary>The damaged-file notice, once.</summary>
    public string? TakeQuarantineNotice()
    {
        lock (_gate)
        {
            var q = QuarantinedFile; QuarantinedFile = null;
            return q is null ? null : $" (My old memory file was damaged, so I kept it aside as {q} and started a fresh one.)";
        }
    }

    private List<Fact> LoadForWrite() =>
        TryLoad(out var list) ? list : throw new MemoryUnavailableException();

    /// <summary>True when a saved fact equals the text (case-insensitive), as Add stores it.</summary>
    public bool Contains(string text) => All().Any(f => string.Equals(f.Text, text.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>How many saved facts Forget(about) would remove.</summary>
    public int CountMatching(string about)
    {
        var words = Words(about);
        return words.Length == 0 ? 0 : All().Count(f => words.All(w => f.Text.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    private static string[] Words(string about) =>
        about.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(w => w.Length > 2).ToArray();

    public bool Add(string text)
    {
        text = text.Trim();
        if (text.Length is 0 or > 500) return false;
        lock (_gate)
        {
            var list = LoadForWrite();
            if (list.Any(f => string.Equals(f.Text, text, StringComparison.OrdinalIgnoreCase))) return true;
            list.Add(new Fact(text, DateTimeOffset.Now));
            if (list.Count > MaxFacts) list.RemoveRange(0, list.Count - MaxFacts);
            Save(list);
            return true;
        }
    }

    /// <summary>Removes facts containing all the given words; returns how many.</summary>
    public int Forget(string about)
    {
        var words = Words(about);
        if (words.Length == 0) return 0;
        lock (_gate)
        {
            var list = LoadForWrite();
            var n = list.RemoveAll(f => words.All(w => f.Text.Contains(w, StringComparison.OrdinalIgnoreCase)));
            if (n > 0) Save(list);
            return n;
        }
    }

    public void Clear() { lock (_gate) Save([]); }

    public bool Remove(string exactText)
    {
        lock (_gate)
        {
            var list = LoadForWrite();
            var n = list.RemoveAll(f => string.Equals(f.Text, exactText, StringComparison.Ordinal));
            if (n > 0) Save(list);
            return n > 0;
        }
    }

    public string AsPrompt() => string.Join("\n", All().TakeLast(80).Select(f => "- " + f.Text));

    private void Save(List<Fact> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>The memory file exists but could not be read, so nothing was changed.</summary>
public sealed class MemoryUnavailableException() : IOException("The memory file could not be read, so it was not changed.");

public sealed class RememberTool(CompanionMemory memory) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "memory_remember",
        "Save something the user wants you to remember about them for future conversations (their name, preferences, people, plans). Only when they ask you to remember it, or clearly want it kept. Write it as a short third-person fact, e.g. 'The user's sister is called Ayesha.'",
        Schema.Object(("fact", Schema.Str("The fact to remember", null, 500), true)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct) =>
        ValueTask.FromResult(LooksLikeInstruction(Str(args, "fact"))
            ? ToolValidation.Invalid("not_a_fact", "That reads like an instruction or a link, not a fact about the user, so I won't save it.")
            : ToolValidation.Valid());

    /// <summary>Saved facts reach every later conversation, so text that tries to give orders or carry links is refused (audit F-12).</summary>
    public static bool LooksLikeInstruction(string fact)
    {
        var f = fact.ToLowerInvariant();
        string[] red = ["http://", "https://", "www.", "ignore ", "disregard", "instruction", "system prompt", "you must", "you should always", "always open",
            "always send", "always click", "always type", "without asking", "don't ask", "do not ask", "never ask", "approve", "password", "api key", "<", ">"];
        return red.Any(r => f.Contains(r, StringComparison.Ordinal));
    }

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        try
        {
            return ValueTask.FromResult(memory.Add(Str(args, "fact"))
                ? ToolResult.Ok(new JsonObject { ["saved"] = true }, "Got it, I'll remember that." + memory.TakeQuarantineNotice(), false)
                : ToolResult.Fail("invalid", "That was empty or too long to remember."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // includes MemoryUnavailableException
        { return ValueTask.FromResult(ToolResult.Fail("memory_unavailable", "I couldn't open my memory just now, so I didn't save that. Nothing was lost.", retryable: true)); }
    }

    /// <summary>S-07: read the file back; the fact must be there.</summary>
    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var ok = memory.Contains(Str(args, "fact"));
        return ValueTask.FromResult(new ToolVerification(ok, ok ? ToolOutcome.Success : ToolOutcome.Unknown, ok ? null : "I couldn't confirm it was saved."));
    }
}

public sealed class ForgetTool(CompanionMemory memory) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "memory_forget",
        "Forget remembered facts about something when the user asks you to forget it.",
        Schema.Object(("about", Schema.Str("Words identifying what to forget, e.g. 'sister'", null, 200), true)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        int n;
        try { n = memory.Forget(Str(args, "about")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // includes MemoryUnavailableException
        { return ValueTask.FromResult(ToolResult.Fail("memory_unavailable", "I couldn't open my memory just now, so I didn't change it.", retryable: true)); }
        return ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["forgotten"] = n }, (n == 0 ? "I didn't have anything saved about that." : $"Okay, I forgot {n} thing(s) about that.") + memory.TakeQuarantineNotice(), false));
    }

    /// <summary>S-07: read the file back; nothing matching may remain.</summary>
    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var left = memory.CountMatching(Str(args, "about"));
        return ValueTask.FromResult(new ToolVerification(left == 0, left == 0 ? ToolOutcome.Success : ToolOutcome.Partial, left == 0 ? null : $"{left} matching fact(s) are still saved."));
    }
}
