using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using VoxStride.Core.Json;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>U1 first slice: findings S-01..S-04 of docs/intelligence/THREAT_MODEL.md.</summary>
public sealed class EffectSafetyTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    /// <summary>A mutating tool whose effect is a counter, so duplicates are observable.</summary>
    private sealed class CountingTool(string name, Func<CancellationToken, Task>? verify = null) : ToolBase
    {
        public int Executions;
        public override ToolDefinition Definition { get; } = new(name, "test effect",
            Schema.Object(("text", Schema.Str("free text", null, 500), false), ("elementId", Schema.Str("id", @"^[a-z0-9]{1,8}$", 8), false),
                          ("mode", Schema.Str("mode", null, 10, ["fast", "safe"]), false), ("open", Schema.Bool("open"), false)),
            RiskTier.LowReversible, true);
        public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
        {
            ctx.EnsureCanWrite(ct);
            Interlocked.Increment(ref Executions);
            return ValueTask.FromResult(new ToolResult(ToolOutcome.Success, null, null, "done", true, false, [], null, TimeSpan.Zero));
        }
        public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
        {
            if (verify is not null) await verify(ct);
            return new ToolVerification(true, ToolOutcome.Success);
        }
    }

    private Task<ToolResult> Dispatch(ToolBroker broker, RunAuthorization auth, string tool, string key, JsonObject? args = null) =>
        broker.DispatchAsync(new ToolRequest(Guid.Empty, "s-" + key, key, 1, tool, args ?? []), auth, CancellationToken.None);

    [Fact]
    public async Task S01_a_replayed_effect_is_refused_after_a_restart_because_the_journal_remembers_it()
    {
        var tool = new CountingTool("test_effect");
        _h.Registry.Add(tool);
        var auth = _h.Mint();
        Assert.Equal(ToolOutcome.Success, (await Dispatch(_h.Broker, auth, "test_effect", "k1")).Outcome);
        // a new broker over the same durable journal = the app restarted; its in-memory state is empty
        var restarted = new ToolBroker(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time);
        var again = await Dispatch(restarted, auth, "test_effect", "k1");
        Assert.Equal("duplicate", again.ErrorCode);
        Assert.Equal(1, tool.Executions);
    }

    [Fact]
    public async Task S01_the_in_memory_duplicate_guard_is_bounded_and_evicted_keys_stay_refused()
    {
        var tool = new CountingTool("test_effect");
        _h.Registry.Add(tool);
        var broker = new ToolBroker(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time) { DedupeCapacity = 8 };
        var auth = _h.Mint();
        for (var i = 0; i < 20; i++) await Dispatch(broker, auth, "test_effect", "k" + i);
        Assert.True(broker.RecentKeyCount <= 8, $"recent keys {broker.RecentKeyCount}");
        Assert.Equal("duplicate", (await Dispatch(broker, auth, "test_effect", "k0")).ErrorCode); // evicted from memory, refused via the journal
        Assert.Equal(20, tool.Executions);
    }

    [Fact]
    public async Task S02_a_hung_verifier_is_bounded_and_reports_unknown_not_success()
    {
        var tool = new CountingTool("test_effect", ct => Task.Delay(Timeout.Infinite, ct));
        _h.Registry.Add(tool);
        var broker = new ToolBroker(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time) { VerifyTimeout = TimeSpan.FromMilliseconds(200) };
        var auth = _h.Mint();
        var task = Dispatch(broker, auth, "test_effect", "hang");
        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(task, finished), "the dispatch did not finish: verification is unbounded");
        var r = await task;
        Assert.False(r.Verified);
        Assert.Equal(ToolOutcome.Unknown, r.Outcome);
        Assert.Equal(1, tool.Executions);
        var last = (await _h.Journal.GetRunAsync(auth.RunId, CancellationToken.None)).Last();
        Assert.Equal(JournalStatus.Unknown, last.Status);
    }

    [Fact]
    public async Task S03_the_journal_keeps_ids_enums_and_flags_but_never_free_text()
    {
        _h.Registry.Add(new CountingTool("test_effect"));
        var auth = _h.Mint();
        await Dispatch(_h.Broker, auth, "test_effect", "r1", new JsonObject { ["text"] = "Dear Sam, my salary is 90k", ["elementId"] = "e12", ["mode"] = "safe", ["open"] = true });
        foreach (var e in await _h.Journal.GetRunAsync(auth.RunId, CancellationToken.None))
        {
            Assert.DoesNotContain("salary", e.RedactedArguments);
            Assert.DoesNotContain("Sam", e.RedactedArguments);
            Assert.Contains("\"elementId\":\"e12\"", e.RedactedArguments);
            Assert.Contains("\"mode\":\"safe\"", e.RedactedArguments);
            Assert.Contains("\"open\":true", e.RedactedArguments);
            Assert.Contains("text, 26 chars", e.RedactedArguments);
        }
    }

    [Fact]
    public async Task S02_a_verifier_that_ignores_cancellation_and_blocks_is_still_bounded()
    {
        // e.g. File.Exists on an unreachable network drive: synchronous, ignores the token (review finding 1).
        // The verifier blocks until the test releases it, so the step can only finish if the broker stops waiting.
        // (No wall-clock bound: on a busy CI runner thread-pool injection delays the timeout by seconds; CI run 46436489389.)
        using var release = new ManualResetEventSlim(false);
        var tool = new CountingTool("test_effect", _ => { release.Wait(TimeSpan.FromSeconds(30)); return Task.CompletedTask; });
        _h.Registry.Add(tool);
        var broker = new ToolBroker(_h.Registry, _h.Authority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time) { VerifyTimeout = TimeSpan.FromMilliseconds(200) };
        try
        {
            var dispatch = Dispatch(broker, _h.Mint(), "test_effect", "block");
            var finished = await Task.WhenAny(dispatch, Task.Delay(TimeSpan.FromSeconds(20)));
            Assert.True(finished == dispatch, "the step waited for a blocked verifier");
            var r = await dispatch;
            Assert.False(r.Verified);
            Assert.Equal(ToolOutcome.Unknown, r.Outcome);
        }
        finally { release.Set(); }
    }

    private static readonly HashSet<string> Mutating = new(StringComparer.Ordinal) { "files_create_document", "ui_type_text", "files_rename", "files_copy" };

    [Fact]
    public async Task S04_only_never_finished_effects_are_reported_once_and_never_replayed()
    {
        var auth = _h.Mint();
        var now = _h.Time.GetUtcNow();
        async Task Rec(string key, string tool, JournalStatus st, DateTimeOffset? at = null) =>
            await _h.Journal.RecordAsync(new JournalEntry(Guid.NewGuid(), auth.RunId, "s-" + key, key, tool, "{}", st, null, at ?? now), default);
        await Rec("k-doc", "files_create_document", JournalStatus.Intent);          // crashed mid-effect: report
        await Rec("k-type", "ui_type_text", JournalStatus.Intent);                  // crashed mid-effect: report
        await Rec("k-rename", "files_rename", JournalStatus.Intent);                // move manifest recovery reports it: skip
        await Rec("k-list", "files_list", JournalStatus.Intent);                    // read-only: skip
        await Rec("k-stop", "files_copy", JournalStatus.Unknown);                   // user was told at the time: skip
        await Rec("k-old", "files_create_document", JournalStatus.Intent, now.AddDays(-60)); // too old: skip
        await Rec("k-done", "files_copy", JournalStatus.Intent);
        await Rec("k-done", "files_copy", JournalStatus.Succeeded);                 // finished: skip

        var report = await Reconciliation.ReconcileAfterRestartAsync(_h.Journal, _h.Time, Mutating.Contains, CancellationToken.None);
        Assert.Equal(2, report.Count);
        Assert.Equal("files_create_document,ui_type_text", string.Join(",", report.Tools));
        Assert.Contains("could not be confirmed", report.Message);
        Assert.Contains("not repeated", report.Message);
        var second = await Reconciliation.ReconcileAfterRestartAsync(_h.Journal, _h.Time, Mutating.Contains, CancellationToken.None);
        Assert.Equal(0, second.Count);
    }

    [Fact]
    public async Task S05_a_later_duplicate_refusal_does_not_hide_an_unresolved_effect()
    {
        var auth = _h.Mint();
        var now = _h.Time.GetUtcNow();
        await _h.Journal.RecordAsync(new JournalEntry(Guid.NewGuid(), auth.RunId, "s1", "k1", "files_create_document", "{}", JournalStatus.Intent, null, now), default);
        await _h.Journal.RecordAsync(new JournalEntry(Guid.NewGuid(), auth.RunId, "s1", "k1", "files_create_document", "{}", JournalStatus.Blocked, "duplicate", now), default);
        Assert.Single(await _h.Journal.GetUnresolvedAsync(default));
        Assert.Equal(1, (await Reconciliation.ReconcileAfterRestartAsync(_h.Journal, _h.Time, Mutating.Contains, CancellationToken.None)).Count);
    }

    [Fact]
    public void S03_log_lines_use_the_tool_schema_too()
    {
        _h.Registry.Add(new CountingTool("test_effect"));
        var line = ToolBroker.RedactFor(_h.Registry, "test_effect", new JsonObject { ["text"] = "call mom at 5", ["mode"] = "fast" });
        Assert.DoesNotContain("mom", line);
        Assert.Contains("\"mode\":\"fast\"", line);
        var unknown = ToolBroker.RedactFor(_h.Registry, "no_such_tool", new JsonObject { ["q"] = "my address" });
        Assert.DoesNotContain("address", unknown);
    }
}
