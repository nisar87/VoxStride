using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Events;
using VoxStride.Core.Execution;
using VoxStride.Core.Routing;
using VoxStride.Core.Usage;
using Xunit;
using static VoxStride.Tests.Intelligence.U9PlannerSelectionTests;

namespace VoxStride.Tests.Intelligence;

/// <summary>U9 usage accounting and budgets: atomic reservations, unknown prices, estimates vs reports, 429 without loops.</summary>
public sealed class U9UsageTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private static UsageLedger Ledger(long daily, long perRun = 0, long perOwner = 0, long persisted = 0, ManualTime? time = null) =>
        new(time ?? new ManualTime(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)), () => new BudgetLimits(daily, perRun, perOwner), null, (_, _) => persisted);

    [Fact]
    public async Task ConcurrentReservationsNeverPassTheDailyCap()
    {
        var l = Ledger(daily: 10_000);
        var granted = new System.Collections.Concurrent.ConcurrentBag<Reservation>();
        await Task.WhenAll(Enumerable.Range(0, 64).Select(i => Task.Run(() =>
        {
            if (l.TryReserve("OpenAI", "m", Guid.NewGuid(), null, 700, out _) is { } r) granted.Add(r);
        })));
        Assert.Equal(14, granted.Count);                       // 14 × 700 = 9,800 ≤ 10,000; a 15th would pass the cap
        Assert.Equal(9_800, l.Summary("OpenAI").Reserved);
        foreach (var r in granted) r.Dispose();                 // nothing sent: released, nothing counted
        Assert.Equal(0, l.Summary("OpenAI").Reserved);
        Assert.Equal(0, l.UsedToday("OpenAI"));
    }

    [Fact]
    public void StoredUsageFromEarlierTodayCountsAndLocalModelsAreNeverCapped()
    {
        var l = Ledger(daily: 5_000, persisted: 4_800);
        Assert.Null(l.TryReserve("Gemini", "m", Guid.NewGuid(), null, 300, out var why));
        Assert.Equal("daily_budget", why);
        Assert.NotNull(l.TryReserve("Ollama", "qwen", Guid.NewGuid(), null, 300, out _));
    }

    [Fact]
    public void RunAndTaskCapsRefuseNewRequests()
    {
        var l = Ledger(daily: 0, perRun: 1_000, perOwner: 1_500);
        var run = Guid.NewGuid();
        l.TryReserve("OpenAI", "m", run, "task:1", 800, out _)!.Commit(700, 100, 700, "task");
        Assert.Null(l.TryReserve("OpenAI", "m", run, "task:1", 300, out var w1)); Assert.Equal("run_cap", w1);
        l.TryReserve("OpenAI", "m", Guid.NewGuid(), "task:1", 600, out _)!.Commit(500, 100, 500, "task");
        Assert.Null(l.TryReserve("OpenAI", "m", Guid.NewGuid(), "task:1", 200, out var w2)); Assert.Equal("owner_cap", w2);
        Assert.Equal(1_400, l.OwnerTotal("task:1"));
    }

    [Fact]
    public void UnknownPriceIsShownAsUnknownAndNeverGuessed()
    {
        var l = Ledger(daily: 0);
        l.TryReserve("OpenAI", "claude-sonnet-5-5", Guid.NewGuid(), null, 100, out _)!.Commit(90, 10, 90, "classic");
        var s = l.Summary("OpenAI");
        Assert.False(s.CostKnown);
        Assert.Contains("unknown", s.CostText);
        Assert.Null(Assert.Single(l.Records()).Cost);
        Assert.Equal(100, s.Total);
    }

    [Fact]
    public void ADatedPriceGivesACostWithItsSourceAndBadPricesAreRejected()
    {
        var prices = PriceTable.Default();
        prices.Set(new PriceEntry("Gemini", "gemini-live", 0.5m, 2m, "USD", "owner override (test fixture, not a real price)", new DateOnly(2026, 12, 1), 3m, 12m));
        var (cost, cur, note) = prices.Cost("Gemini", "gemini-live-x", 1_000_000, 100_000, UsageModality.Mixed, audioInput: 600_000, audioOutput: 100_000);
        Assert.Equal(0.4m * 0.5m + 0.6m * 3m + 0.1m * 12m, cost);  // text in 400k, audio in 600k, audio out 100k
        Assert.Equal("USD", cur);
        Assert.Contains("2026-12-01", note);
        Assert.Throws<ArgumentException>(() => prices.Set(new PriceEntry("X", "", -1m, 1m, "USD", "s", default)));
        Assert.Throws<ArgumentException>(() => prices.Set(new PriceEntry("X", "", 1m, 1m, "USD", "", default)));
        Assert.Equal((1_000m * 3m + 1_000m * 12m) / 1_000_000m, prices.Cost("Gemini", "gemini-live", 1_000, 1_000, UsageModality.Audio).Cost); // all audio
        Assert.Equal(0m, prices.Cost("Ollama", "qwen3:8b", 5000, 500, UsageModality.Text).Cost);   // local: no API charge
    }

    [Fact]
    public void AMissingAudioPriceMakesTheLiveCostUnknown()
    {
        var prices = PriceTable.Default();
        prices.Set(new PriceEntry("GeminiLive", "", 0.5m, 2m, "USD", "fixture", new DateOnly(2026, 12, 1)));   // no audio rates
        Assert.Null(prices.Cost("GeminiLive", "m", 1000, 500, UsageModality.Audio, 800, 500).Cost);
    }

    [Fact]
    public void UnreportedUsageIsCountedAsAnEstimateAndLabelled()
    {
        var l = Ledger(daily: 0);
        l.TryReserve("OpenAI", "m", Guid.NewGuid(), null, 1_500, out _)!.Commit(null, null, 1_200, "classic");
        var rec = Assert.Single(l.Records());
        Assert.False(rec.Reported);
        Assert.Equal(1_200, rec.InputTokens);
        Assert.Equal(1_200, l.Summary("OpenAI").EstimatedOnlyTokens);
    }

    [Fact]
    public void AWarningComesOnceBeforeTheCapAndLiveUsageIsCountedByModality()
    {
        var l = Ledger(daily: 1_000);
        var warnings = new List<string>();
        l.Warning += (_, _, m) => warnings.Add(m);
        l.RecordReported("live", "GeminiLive", "m", 760, 50, UsageModality.Audio, 600, 50);
        Assert.Single(warnings);
        l.RecordReported("live", "GeminiLive", "m", 10, 10, UsageModality.Audio);
        Assert.Single(warnings);                                 // once per day
        Assert.True(l.OverDailyBudget("GeminiLive") is false);
        l.RecordReported("live", "GeminiLive", "m", 300, 0, UsageModality.Audio);
        Assert.True(l.OverDailyBudget("GeminiLive"));
        Assert.Equal(UsageModality.Audio, l.Records()[0].Modality);
    }

    private static readonly TimeZoneInfo Pakistan = TimeZoneInfo.CreateCustomTimeZone("PKT-test", TimeSpan.FromHours(5), "PKT", "PKT");

    [Fact]
    public void TheDailyLimitResetsAtLocalMidnightNotAtUtcMidnight()
    {
        // Owner report 2026-12-02: in Pakistan the limit reset at 05:00. 23:00 PKT = 18:00 UTC.
        DateTimeOffset? asked = null;
        var time = new ManualTime(new DateTimeOffset(2026, 12, 2, 18, 0, 0, TimeSpan.Zero)) { Zone = Pakistan };
        var l = new UsageLedger(time, () => new BudgetLimits(1_000, 0), null, (_, since) => { asked = since; return 0; });
        l.RecordReported("live", "GeminiLive", "m", 1_200, 0, UsageModality.Audio);
        Assert.True(l.OverDailyBudget("GeminiLive"));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(5)), asked);   // stored usage read from local midnight
        time.Advance(TimeSpan.FromMinutes(90));                                               // 00:30 PKT (still 2 Dec in UTC)
        Assert.False(l.OverDailyBudget("GeminiLive"));
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.FromHours(5)), asked);
    }

    [Fact]
    public void UsageDayGivesLocalMidnightAndTheNextReset()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero)) { Zone = Pakistan };   // 01:00 PKT, 3 Dec
        Assert.Equal(new DateOnly(2026, 12, 3), UsageDay.Today(time));
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.FromHours(5)), UsageDay.StartOfToday(time));
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.FromHours(5)), UsageDay.NextReset(time));
        var utc = new ManualTime(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), UsageDay.StartOfToday(utc));
    }

    [Fact]
    public void ANewDayStartsFromStoredUsage()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 1, 23, 0, 0, TimeSpan.Zero));
        var l = Ledger(daily: 1_000, time: time);
        l.RecordReported("live", "GeminiLive", "m", 990, 0, UsageModality.Audio);
        Assert.True(l.OverDailyBudget("GeminiLive") is false);
        l.RecordReported("live", "GeminiLive", "m", 20, 0, UsageModality.Audio);
        Assert.True(l.OverDailyBudget("GeminiLive"));
        time.Advance(TimeSpan.FromHours(2));
        Assert.False(l.OverDailyBudget("GeminiLive"));
    }

    [Fact]
    public void PrimingBeforeTheStoreWriteNeverCountsLiveUsageTwice()
    {
        // review 5: the app writes live usage to the store AND the ledger; the store is read once, before the session
        long stored = 300;
        var l = new UsageLedger(new ManualTime(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)), () => new BudgetLimits(10_000, 0), null, (_, _) => stored);
        l.Prime("GeminiLive");
        stored += 500;                                            // the session's usage lands in the store…
        l.RecordReported("live", "GeminiLive", "m", 400, 100, UsageModality.Unknown);   // …and in the ledger
        Assert.Equal(800, l.UsedToday("GeminiLive"));             // 300 earlier + 500 now, not 1,300
    }

    [Fact]
    public void UsageWithoutAModalityBreakdownIsNotPricedAsAudioOrText()
    {
        var prices = PriceTable.Default();
        prices.Set(new PriceEntry("GeminiLive", "", 0.5m, 2m, "USD", "fixture", new DateOnly(2026, 12, 1), 3m, 12m));
        Assert.Null(prices.Cost("GeminiLive", "m", 1000, 500, UsageModality.Unknown).Cost);
        prices.Set(new PriceEntry("Flat", "", 1m, 1m, "USD", "fixture", new DateOnly(2026, 12, 1), 1m, 1m));
        Assert.Equal(0.0015m, prices.Cost("Flat", "m", 1000, 500, UsageModality.Unknown).Cost);   // same rate either way: no guess needed
    }

    [Fact]
    public void EndingARunDropsItsCounter()
    {
        var l = Ledger(daily: 0, perRun: 1_000);
        var run = Guid.NewGuid();
        l.TryReserve("OpenAI", "m", run, null, 900, out _)!.Commit(800, 100, 800, "classic");
        Assert.Null(l.TryReserve("OpenAI", "m", run, null, 200, out _));
        l.EndRun(run);
        Assert.NotNull(l.TryReserve("OpenAI", "m", run, null, 200, out _));
    }

    // ---------------- in the planner loop ----------------

    [Fact]
    public async Task TheClassicRunCapRefusalSaysRequestNotTask()
    {
        var p = new RecordingProvider(true, _ => Say("never"));
        var l = new UsageLedger(TimeProvider.System, () => new BudgetLimits(0, 10));
        var r = await Make(p, l).RunAsync(Cmd("tell me a story"), CancellationToken.None);
        Assert.Contains("this request reached the per-request usage limit", r.SpokenSummary);
        Assert.DoesNotContain("task", r.SpokenSummary);
        Assert.Empty(p.Requests);
    }

    [Fact]
    public async Task AStreamThatThrowsStillSettlesItsReservation()
    {
        var p = new RecordingProvider(true, _ => throw new InvalidOperationException("adapter bug"));
        var ledger = Ledger(daily: 0);
        try { await Make(p, ledger).RunAsync(Cmd("tell me a story"), CancellationToken.None); } catch (InvalidOperationException) { }
        Assert.Equal(0, ledger.Summary("OpenAI").Reserved);
        Assert.False(Assert.Single(ledger.Records()).Reported);   // it had started: counted as an estimate
    }

    private RunCoordinator Make(IReasoningProvider p, UsageLedger ledger, Func<CommandEnvelope, string?>? owner = null) =>
        new(new IntentRouter(new FakeCatalog()), _h.Registry, _h.Broker, _h.Authority, new CountingSelector(p), new EventHub(), null, null,
            new RunOptions { SpeakResults = false, ToolSelection = new ToolSelector(), Usage = ledger, UsageOwner = owner }, TimeProvider.System);

    private static CommandEnvelope Cmd(string text) =>
        new(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null);

    [Fact]
    public async Task DeterministicLocalCommandsStillMakeNoProviderCallAndUseNoBudget()
    {
        var p = new RecordingProvider(true, _ => throw new InvalidOperationException("must not be called"));
        var ledger = Ledger(daily: 1);                            // even an exhausted budget doesn't block local commands
        var r = await Make(p, ledger).RunAsync(Cmd("how much space is left on C"), CancellationToken.None);
        Assert.True(r.Success, r.SpokenSummary);
        Assert.Empty(p.Requests);
        Assert.Empty(ledger.Records());
    }

    [Fact]
    public async Task OverTheDailyBudgetNothingIsSent()
    {
        var p = new RecordingProvider(true, _ => Say("never"));
        var ledger = Ledger(daily: 50_000, persisted: 50_000);
        var r = await Make(p, ledger).RunAsync(Cmd("tell me a story"), CancellationToken.None);
        Assert.False(r.Success);
        Assert.Contains("usage limit", r.SpokenSummary);
        Assert.Empty(p.Requests);                                 // no network request at all
        Assert.Equal(0, ledger.Summary("OpenAI").Reserved);
    }

    [Fact]
    public async Task ReportedTokensReplaceTheEstimateAndAreAttributedToTheTask()
    {
        var p = new RecordingProvider(true, _ => Call("system_get_free_space", """{"driveLetter":"C"}"""), _ => Say("Plenty of space."));
        var ledger = Ledger(daily: 0);
        var r = await Make(p, ledger, _ => "task:abc").RunAsync(Cmd("anything new on drive C"), CancellationToken.None);
        Assert.True(r.Success, r.SpokenSummary);
        var recs = ledger.Records();
        Assert.Equal(2, recs.Count);
        Assert.All(recs, x => Assert.True(x.Reported));
        Assert.Equal(220 + 22, recs.Sum(x => x.Total));          // the scripted provider's reported 100+10 and 120+12
        Assert.All(recs, x => Assert.True(x.EstimatedInput > 0));
        Assert.Equal(242, ledger.OwnerTotal("task:abc"));
        Assert.Equal(0, ledger.Summary("OpenAI").Reserved);
    }

    [Fact]
    public async Task RateLimitStopsAfterOneRequestWithoutRetryLoopsAndCostsNothing()
    {
        var p = new RecordingProvider(true, _ => [new ProviderErrorEvent(ProviderErrorKind.RateLimited, "429", 429)]);
        var ledger = Ledger(daily: 100_000);
        var r = await Make(p, ledger).RunAsync(Cmd("summarise the news"), CancellationToken.None);
        Assert.False(r.Success);
        Assert.Single(p.Requests);
        Assert.Contains("busy", r.SpokenSummary);
        Assert.Empty(ledger.Records());                           // refused before processing: nothing counted
        Assert.Equal(0, ledger.Summary("OpenAI").Reserved);
    }

    [Fact]
    public async Task StopDuringAStreamCountsTheEstimateAndLeavesNoReservation()
    {
        var gate = new TaskCompletionSource();
        var p = new SlowProvider(gate.Task);
        var ledger = Ledger(daily: 0);
        var rc = Make(p, ledger);
        using var cts = new CancellationTokenSource();
        var run = rc.RunAsync(Cmd("write me a long poem"), cts.Token);
        await p.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        var r = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(r.Success);
        Assert.Equal(0, ledger.Summary("OpenAI").Reserved);
        var rec = Assert.Single(ledger.Records());
        Assert.False(rec.Reported);                              // the request went out; the provider never reported: estimate
        gate.SetResult();
    }

    private sealed class SlowProvider(Task gate) : IReasoningProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ProviderKind Kind => ProviderKind.OpenAI;
        public string Model => "slow";
        public ProviderCapabilities Capabilities => new(true, true, false, 64);
        public IProviderConversation StartConversation(string s, IReadOnlyList<ToolDefinition> t) => new Conv(this, gate);
        public Task<ProviderCheckResult> CheckAsync(CancellationToken ct) => Task.FromResult(new ProviderCheckResult(true, "ok"));
        private sealed class Conv(SlowProvider p, Task gate) : IProviderConversation
        {
            public bool CanChangeTools => true;
            public void SetTools(IReadOnlyList<ToolDefinition> tools) { }
            public void AddUserText(string text) { }
            public void AddToolResults(IReadOnlyList<ToolCallOutput> outputs) { }
            public async IAsyncEnumerable<ProviderEvent> StreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                p.Started.TrySetResult();
                await gate;                                       // ignores cancellation, like a stuck stream
                yield return new CompletedEvent("end_turn");
            }
        }
    }
}
