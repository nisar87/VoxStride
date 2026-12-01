using System.Diagnostics;
using System.Runtime;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>The soak measures this process's managed heap, so nothing else may run at the same time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SoakCollection
{
    public const string Name = "Soak (runs alone)";
}

/// <summary>
/// Long-session soak (master plan 8), shortened in CI (U11C_SOAK_SECONDS, default 20 s; 2 h in soak.yml).
///
/// Root cause of the 68.4 MB failure (CI 46627088875 attempt 1, Linux): the old check compared GC.GetTotalMemory before
/// and after the loop while other test classes ran in parallel in the same process (the Windows job of the same run
/// started the soak at 124.9 MB and ended at 106.2 MB: the number was mostly other tests), without compacting, and it
/// counted the rig's unbounded test stand-ins (in-memory journal and undo records, run history, commit and summary
/// recorders, fake desktop windows), about 3.5 KB per turn. Measured in isolation it also showed three small real
/// product leaks, fixed: TaskRunner kept each task's careful-mode flag after its attempt, TaskGrantIssuer kept every
/// revoked grant id, and ConversationCarefulMode only evicted entries older than an hour.
///
/// Now: this class runs alone (non-parallel collection); test stand-ins are reset at each measurement point (the app uses
/// the pruned SQLite journal/history instead); "retained" = managed heap after two full, blocking, compacting
/// collections including the large object heap; the 64 MB limit is unchanged and applies to retained growth from a
/// warmed-up baseline; the product's own per-session collections are asserted to stay bounded; and the growth slope over
/// the second half of the run is reported and bounded.
/// </summary>
[Collection(SoakCollection.Name)]
public sealed class U11CSoakTests
{
    /// <summary>A real per-turn leak of 2 KB would be 64 MB after ~33 000 turns (well under the 2-hour soak); the bounded
    /// caches still filling up (broker dedupe keys ≤ 4096, finished tasks ≤ 200) stay below it.</summary>
    private const double MaxSlopeBytesPerTurn = 2048;

    private sealed class ResettableJournal : IExecutionJournal
    {
        private InMemoryJournal _j = new();
        public void Reset() => _j = new InMemoryJournal();
        public Task RecordAsync(JournalEntry entry, CancellationToken ct) => _j.RecordAsync(entry, ct);
        public Task<IReadOnlyList<JournalEntry>> GetRunAsync(Guid runId, CancellationToken ct) => _j.GetRunAsync(runId, ct);
        public Task<IReadOnlyList<JournalEntry>> GetUnresolvedAsync(CancellationToken ct) => _j.GetUnresolvedAsync(ct);
        public Task RecordMoveAsync(MoveRecord move, CancellationToken ct) => _j.RecordMoveAsync(move, ct);
        public Task<IReadOnlyList<MoveRecord>> GetMovesAsync(string manifestId, CancellationToken ct) => _j.GetMovesAsync(manifestId, ct);
        public Task<IReadOnlyList<MoveRecord>> GetUnresolvedMovesAsync(CancellationToken ct) => _j.GetUnresolvedMovesAsync(ct);
        public Task RecordCreatedFolderAsync(CreatedFolderRecord folder, CancellationToken ct) => _j.RecordCreatedFolderAsync(folder, ct);
        public Task<IReadOnlyList<CreatedFolderRecord>> GetCreatedFoldersAsync(string manifestId, CancellationToken ct) => _j.GetCreatedFoldersAsync(manifestId, ct);
        public Task<string?> GetLastUndoableManifestAsync(CancellationToken ct) => _j.GetLastUndoableManifestAsync(ct);
    }

    /// <summary>Managed heap still reachable after two full, blocking, compacting collections (LOH included).</summary>
    internal static long Retained()
    {
        for (var i = 0; i < 2; i++)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
        return GC.GetTotalMemory(false);
    }

    /// <summary>Least-squares slope of y over x.</summary>
    internal static double Slope(IReadOnlyList<(double X, double Y)> p)
    {
        if (p.Count < 2) return 0;
        var mx = p.Average(q => q.X); var my = p.Average(q => q.Y);
        var den = p.Sum(q => (q.X - mx) * (q.X - mx));
        return den == 0 ? 0 : p.Sum(q => (q.X - mx) * (q.Y - my)) / den;
    }

    [Fact]
    public void Slope_is_least_squares()
    {
        Assert.Equal(2.0, Slope([(0, 1), (1, 3), (2, 5)]), 6);
        Assert.Equal(0.0, Slope([(0, 7), (10, 7)]), 6);
    }

    [Fact]
    public async Task Long_session_soak()
    {
        var seconds = int.TryParse(Environment.GetEnvironmentVariable("U11C_SOAK_SECONDS"), out var s) && s > 0 ? s : 20;
        var journal = new ResettableJournal();
        await using var rig = new TypedRig(journal);
        await rig.StartupAsync();
        rig.Model.OnContains("note", t => t.Round == 0
            ? new CallTools("files_create_document", J(("folder", "Documents"), ("name", "soak " + Guid.NewGuid().ToString("N")[..6]), ("format", "txt"), ("text", "soak"), ("open", false))) : new Reply("Saved."));
        rig.Model.OnContains("tidy", t => t.Round == 0 ? new CallTools("files_list", J(("path", "Documents"))) : t.Round == 1
            ? new CallTools("files_recycle", J(("paths", new JsonArray(TypedCatalog.Items(t.State("files_list")).Where(i => TypedCatalog.Str(i["name"]).StartsWith("soak", StringComparison.Ordinal)).Select(i => (JsonNode)TypedCatalog.Str(i["path"])).ToArray()))))
            : new Reply("Tidied."));
        rig.Model.On(i => i.Contains("Background task (", StringComparison.Ordinal), t => t.Round == 0 ? new CallTools("files_list", J(("path", "Documents"))) : new Reply("Listed."));
        rig.Model.OnContains("background", t => t.Round == 0 ? new CallTools("task_delegate", J(("title", "List docs"))) : new Reply("Started."));
        string[] commands = ["how much space is left on C", "open notepad", "save a note", "save a note", "list docs in the background", "tidy my documents", "list my drives"];
        var failures = new List<string>();
        var turns = 0;

        async Task Turn()
        {
            var cmd = commands[turns % commands.Length];
            var turn = await rig.TypeAsync(cmd, TimeSpan.FromSeconds(30));
            if (!turn.Committed) failures.Add($"{turns}: '{cmd}' not committed: {turn.Reply}");
            turns++;
        }

        // test stand-ins only (the product's journal and history are SQLite and pruned; recorders and fakes are scaffolding)
        async Task<long> Measure()
        {
            await TypedCatalog.Until(() => rig.Tasks.All().All(tk => TaskStates.IsTerminal(tk.State)), 10000);
            rig.Model.Instructions.Clear(); rig.Model.Transcript.Clear(); rig.Model.AllSeen.Clear();
            rig.Journal.Entries.Clear(); journal.Reset(); rig.Desk.Cards.Clear();
            while (rig.History.Runs.TryDequeue(out _)) { }
            while (rig.Commits.TryDequeue(out _)) { }
            while (rig.Tap.Done.TryDequeue(out _)) { }
            rig.Desktop.Windows.Clear(); rig.Apps.Launched.Clear();
            return Retained();
        }

        // warm-up: two full command cycles so one-time caches (regexes, JIT, first task) are in the baseline
        for (var i = 0; i < commands.Length * 2; i++) await Turn();
        var proc = Process.GetCurrentProcess();
        var heap0 = await Measure(); var turns0 = turns; proc.Refresh(); var threads0 = proc.Threads.Count;
        var samples = new List<(double Turns, double Bytes)> { (turns, heap0) };
        var sampleJson = new JsonArray();
        var lat = new List<double>();
        var sw = Stopwatch.StartNew();
        const int SampleEvery = 350;                                  // a multiple of the 7-command cycle
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            var t0 = Stopwatch.StartNew();
            await Turn();
            lat.Add(t0.Elapsed.TotalMilliseconds);
            if ((turns - turns0) % SampleEvery == 0)
            {
                var r = await Measure();
                samples.Add((turns, r));
                proc.Refresh();
                sampleJson.Add(new JsonObject { ["t"] = Math.Round(sw.Elapsed.TotalSeconds, 1), ["turns"] = turns, ["retainedMb"] = Math.Round(r / 1048576.0, 2), ["threads"] = proc.Threads.Count, ["tasks"] = rig.Tasks.All().Count });
            }
        }
        var heap1 = await Measure();
        samples.Add((turns, heap1));
        proc.Refresh(); var threads1 = proc.Threads.Count;
        var half = samples.Skip(samples.Count / 2).ToList();
        var slope = Slope(half);

        // the product's own per-session collections stay bounded however long the session runs
        var bounded = new JsonObject
        {
            ["brokerDedupeKeys"] = rig.Broker.RecentKeyCount, ["conversationCarefulRuns"] = rig.Careful.Count, ["taskCarefulFlags"] = rig.TaskRunner.CarefulCount,
            ["taskCommandMap"] = rig.TaskRunner.CommandMapCount, ["revokedGrantIds"] = rig.Grants.RevokedCount, ["tasksInStore"] = rig.Tasks.All().Count,
        };
        var o = new JsonObject
        {
            ["what"] = "shortened long-session soak on the typed product stack (local commands, cloud turns that create and recycle files, background tasks), run alone; retained heap after full compacting GCs with test stand-ins reset; the 2-hour soak is soak.yml (U11C_SOAK_SECONDS=7200)",
            ["seconds"] = seconds, ["turns"] = turns, ["failures"] = new JsonArray(failures.Take(20).Select(f => (JsonNode)f).ToArray()),
            ["retainedMbBaseline"] = Math.Round(heap0 / 1048576.0, 2), ["retainedMbEnd"] = Math.Round(heap1 / 1048576.0, 2),
            ["slopeBytesPerTurnSecondHalf"] = Math.Round(slope, 1), ["threadsBefore"] = threads0, ["threadsAfter"] = threads1,
            ["turnMs"] = Stats(lat), ["bounded"] = bounded, ["approvalsWaitingAtEnd"] = rig.PendingApprovals.All().Count, ["samples"] = sampleJson,
        };
        o["commit"] = TypedRunner.Commit; o["environment"] = TypedRunner.Environment_; o["generatedUtc"] = DateTimeOffset.UtcNow.ToString("O");
        File.WriteAllText(Path.Combine(TypedRunner.ResultsDir, "u11c-soak.json"), o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("U11C-MEASURE soak " + o.ToJsonString());

        Assert.Empty(failures);
        Assert.True(turns - turns0 >= 20, "too few turns: " + (turns - turns0));
        Assert.True(heap1 - heap0 < 64L * 1024 * 1024, $"retained managed heap grew {(heap1 - heap0) / 1048576.0:0.0} MB");
        Assert.True(slope < MaxSlopeBytesPerTurn, $"retained heap keeps growing: {slope:0} bytes per turn over the second half");
        Assert.True(threads1 - threads0 <= 16, $"threads grew from {threads0} to {threads1}");
        Assert.True(rig.Broker.RecentKeyCount <= 4096, "broker dedupe keys unbounded");
        Assert.True(rig.Careful.Count <= 257, "conversation careful-mode entries unbounded: " + rig.Careful.Count);
        Assert.Equal(0, rig.TaskRunner.CarefulCount);                 // no task is running at a measurement point
        Assert.Equal(0, rig.TaskRunner.CommandMapCount);
        Assert.True(rig.Grants.RevokedCount <= TaskGrantIssuer.RevokedMemory, "revoked grant ids unbounded");
        Assert.True(rig.Tasks.All().Count <= JsonFileTaskStore.KeepFinished, "finished tasks unbounded");
        Assert.Empty(rig.PendingApprovals.All());
    }

    private static JsonObject J(params (string K, JsonNode? V)[] kv)
    {
        var o = new JsonObject();
        foreach (var (k, v) in kv) o[k] = v;
        return o;
    }

    private static JsonObject Stats(List<double> ms)
    {
        if (ms.Count == 0) return new JsonObject { ["n"] = 0 };
        var s = ms.OrderBy(x => x).ToList();
        double P(double q) => Math.Round(s[Math.Min(s.Count - 1, (int)Math.Ceiling(q * s.Count) - 1)], 3);
        return new JsonObject { ["n"] = s.Count, ["p50"] = P(0.5), ["p95"] = P(0.95), ["max"] = Math.Round(s[^1], 3) };
    }
}
