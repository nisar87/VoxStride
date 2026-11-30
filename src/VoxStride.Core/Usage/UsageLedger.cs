using System.Globalization;
using VoxStride.Contracts;

namespace VoxStride.Core.Usage;

/// <summary>What a usage record measured.</summary>
/// <remarks><c>Unknown</c>: the provider gave a total without saying how much was audio (priced only if audio and text
/// rates are the same).</remarks>
public enum UsageModality { Text, Audio, Image, Mixed, Unknown }

/// <summary>
/// One dated price: per million tokens, in one currency, with where it came from. Unknown prices are simply absent
/// (null), never guessed: then only tokens are counted and the cost is shown as "unknown".
/// </summary>
public sealed record PriceEntry(string Provider, string ModelPrefix, decimal? InputPerMillion, decimal? OutputPerMillion, string Currency, string Source, DateOnly AsOf,
    decimal? AudioInputPerMillion = null, decimal? AudioOutputPerMillion = null);

/// <summary>Price lookup. Ships with no cloud prices (they change and differ by account); a local model costs nothing.
/// Owners can add dated entries (Settings or a price file); the newest matching entry with the longest model prefix wins.</summary>
public sealed class PriceTable
{
    private readonly List<PriceEntry> _entries = [];
    private readonly Lock _gate = new();

    public static PriceTable Default()
    {
        var t = new PriceTable();
        t.Set(new PriceEntry("Ollama", "", 0m, 0m, "USD", "Local model on this PC: no API charge (electricity not counted)", new DateOnly(2026, 12, 1)));
        return t;
    }

    public void Set(PriceEntry e)
    {
        if (e.InputPerMillion < 0 || e.OutputPerMillion < 0 || e.AudioInputPerMillion < 0 || e.AudioOutputPerMillion < 0) throw new ArgumentException("Prices can't be negative.");
        if (string.IsNullOrWhiteSpace(e.Currency) || string.IsNullOrWhiteSpace(e.Source)) throw new ArgumentException("A price needs a currency and a source.");
        lock (_gate) _entries.Add(e);
    }

    public IReadOnlyList<PriceEntry> Entries { get { lock (_gate) return [.. _entries]; } }

    public PriceEntry? Find(string provider, string model)
    {
        lock (_gate)
            return _entries.Where(e => string.Equals(e.Provider, provider, StringComparison.OrdinalIgnoreCase) && model.StartsWith(e.ModelPrefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.ModelPrefix.Length).ThenByDescending(e => e.AsOf).FirstOrDefault();
    }

    /// <summary>Cost of a usage, or null when any needed price is unknown.</summary>
    public (decimal? Cost, string Currency, string Note) Cost(string provider, string model, long input, long output, UsageModality modality, long audioInput = 0, long audioOutput = 0)
    {
        if (Find(provider, model) is not { } p) return (null, "", "price unknown: tokens only");
        if (modality == UsageModality.Unknown && !(p.InputPerMillion is not null && p.AudioInputPerMillion == p.InputPerMillion && p.AudioOutputPerMillion == p.OutputPerMillion))
            return (null, p.Currency, "the provider didn't say which part was audio: tokens only");
        var textIn = input - audioInput; var textOut = output - audioOutput;
        decimal? inRate = p.InputPerMillion, outRate = p.OutputPerMillion;
        decimal? aIn = audioInput > 0 ? p.AudioInputPerMillion : 0m, aOut = audioOutput > 0 ? p.AudioOutputPerMillion : 0m;
        if (modality == UsageModality.Audio && audioInput == 0 && audioOutput == 0) { aIn = p.AudioInputPerMillion; aOut = p.AudioOutputPerMillion; textIn = 0; textOut = 0; audioInput = input; audioOutput = output; }
        if (inRate is null || outRate is null || aIn is null || aOut is null) return (null, p.Currency, "price unknown for part of this usage: tokens only");
        var cost = (textIn * inRate.Value + textOut * outRate.Value + audioInput * aIn.Value + audioOutput * aOut.Value) / 1_000_000m;
        return (cost, p.Currency, $"price as of {p.AsOf:yyyy-MM-dd} ({p.Source})");
    }
}

/// <summary>One accounted provider use. Reported counts come from the provider; when it reported nothing, the estimate is
/// what was counted and <see cref="Reported"/> is false (shown as an estimate).</summary>
public sealed record UsageRecord(DateTimeOffset At, string Session, string? Owner, Guid? RunId, string Provider, string Model, UsageModality Modality,
    long EstimatedInput, long InputTokens, long OutputTokens, bool Reported, decimal? Cost, string Currency, string PriceNote)
{
    public long Total => InputTokens + OutputTokens;
}

/// <summary>User limits (0 = no limit). Local models (Ollama) are never limited by the daily budget.</summary>
public sealed record BudgetLimits(long DailyTokens, long MaxTokensPerRun, long MaxTokensPerOwner = 0);

/// <summary>Totals for status/UI. <see cref="CostKnown"/> is false if any record had no price.</summary>
public sealed record UsageSummary(string Provider, long InputTokens, long OutputTokens, long EstimatedOnlyTokens, long Reserved, decimal Cost, string Currency, bool CostKnown, int Records)
{
    public long Total => InputTokens + OutputTokens;
    public string CostText => Records == 0 ? "nothing used" : CostKnown ? $"{Cost.ToString("0.####", CultureInfo.InvariantCulture)} {Currency} (estimate from a dated price table)" : "cost unknown (no price set); tokens are counted";
}

/// <summary>
/// App-side usage accounting and budget enforcement (U9). Every provider request first reserves its estimated tokens; the
/// reservation is checked atomically against the daily budget (today's persisted usage + everything accounted or reserved
/// since), the run cap and the owner (task) cap, so concurrent conversation turns and tasks can't together overshoot a cap
/// with NEW requests. After the response the reservation is replaced by the reported counts (or the estimate, marked as
/// such). "Today" is the UTC calendar day, the same day the app's existing daily-budget checks and the stored UsageEvents
/// queries use (for Pakistan the budget resets at 05:00 local time); it is not a provider billing period.
/// This limits what VoxStride starts; it is not a provider-side billing cap (other apps, delayed provider accounting
/// and an already streaming response are outside its control).
/// </summary>
public sealed class UsageLedger
{
    private readonly TimeProvider _time;
    private readonly Func<BudgetLimits> _limits;
    private readonly Func<string, DateTimeOffset, long>? _persistedToday;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _today = new(StringComparer.OrdinalIgnoreCase);       // provider -> tokens accounted today
    private readonly Dictionary<string, long> _reservedByProvider = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, long> _byRun = [];
    private readonly Dictionary<string, long> _byOwner = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UsageRecord> _records = [];
    private DateOnly _day;

    public PriceTable Prices { get; }
    /// <summary>At most this many records are kept in memory (the totals stay exact).</summary>
    public int MaxRecords { get; init; } = 2000;
    /// <summary>A warning is raised once per provider per day when today's usage passes this fraction of the budget.</summary>
    public double WarnAt { get; init; } = 0.8;

    /// <summary>(provider, fraction of the daily budget used, message)</summary>
    public event Action<string, double, string>? Warning;
    public event Action<UsageRecord>? Recorded;

    public UsageLedger(TimeProvider time, Func<BudgetLimits> limits, PriceTable? prices = null, Func<string, DateTimeOffset, long>? persistedToday = null)
    {
        _time = time; _limits = limits; _persistedToday = persistedToday; Prices = prices ?? PriceTable.Default();
        _day = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
    }

    public static bool IsLocal(string provider) => provider.Equals("Ollama", StringComparison.OrdinalIgnoreCase);

    private void RollDay()
    {
        var d = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        if (d == _day) return;
        _day = d; _today.Clear(); _warned.Clear(); _seeded.Clear();
    }

    /// <summary>Today's count for a provider (caller holds the lock; <see cref="Prime"/> ran first, else it counts from 0).</summary>
    private long Today(string provider) => _today.GetValueOrDefault(provider);

    /// <summary>
    /// Reads today's stored usage for a provider once per day, OUTSIDE the ledger lock (review 5: no database read under
    /// the lock). Call it before the first record for a provider — the app primes the live provider before a live session
    /// starts, so usage the session writes to the store afterwards is never counted twice. Idempotent.
    /// </summary>
    public void Prime(string provider)
    {
        DateOnly day;
        lock (_gate) { RollDay(); if (_seeded.Contains(provider)) return; day = _day; }
        long seed = 0;
        try { seed = _persistedToday?.Invoke(provider, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)) ?? 0; }
        catch (Exception ex) { Log.Warn("usage", "couldn't read today's stored usage; counting from now", ex); }
        lock (_gate)
        {
            if (_day != day || !_seeded.Add(provider)) return;     // the day rolled, or someone else seeded meanwhile
            _today[provider] = _today.GetValueOrDefault(provider) + seed;
        }
    }

    private readonly HashSet<string> _seeded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reserves <paramref name="estimatedTokens"/> for one provider request, or refuses with a reason (nothing is sent then).
    /// </summary>
    public Reservation? TryReserve(string provider, string model, Guid runId, string? owner, long estimatedTokens, out string? refusal)
    {
        estimatedTokens = Math.Max(1, estimatedTokens);
        Prime(provider);
        var limits = _limits();
        lock (_gate)
        {
            RollDay();
            var reserved = _reservedByProvider.GetValueOrDefault(provider);
            if (!IsLocal(provider) && limits.DailyTokens > 0 && Today(provider) + reserved + estimatedTokens > limits.DailyTokens)
            {
                refusal = "daily_budget";
                return null;
            }
            if (limits.MaxTokensPerRun > 0 && _byRun.GetValueOrDefault(runId) + estimatedTokens > limits.MaxTokensPerRun) { refusal = "run_cap"; return null; }
            if (owner is not null && limits.MaxTokensPerOwner > 0 && _byOwner.GetValueOrDefault(owner) + estimatedTokens > limits.MaxTokensPerOwner) { refusal = "owner_cap"; return null; }
            _reservedByProvider[provider] = reserved + estimatedTokens;
            _byRun[runId] = _byRun.GetValueOrDefault(runId) + estimatedTokens;
            if (owner is not null) _byOwner[owner] = _byOwner.GetValueOrDefault(owner) + estimatedTokens;
            refusal = null;
            return new Reservation(this, provider, model, runId, owner, estimatedTokens);
        }
    }

    internal void Settle(Reservation r, bool release, long? input, long? output, string session, UsageModality modality, long estimatedInput)
    {
        UsageRecord? rec = null;
        string? warn = null; double frac = 0;
        lock (_gate)
        {
            RollDay();
            _reservedByProvider[r.Provider] = Math.Max(0, _reservedByProvider.GetValueOrDefault(r.Provider) - r.Amount);
            _byRun[r.RunId] = Math.Max(0, _byRun.GetValueOrDefault(r.RunId) - r.Amount);
            if (r.Owner is not null) _byOwner[r.Owner] = Math.Max(0, _byOwner.GetValueOrDefault(r.Owner) - r.Amount);
            if (release) return;   // released: nothing was sent
            var reported = input is not null || output is not null;
            var i = input ?? estimatedInput; var o = output ?? 0;
            rec = Account(session, r.Owner, r.RunId, r.Provider, r.Model, modality, estimatedInput, i, o, reported, 0, 0, out warn, out frac);
        }
        Publish(rec, r.Provider, warn, frac);
    }

    /// <summary>The run is over: drop its per-run counter (outstanding reservations, if any, still settle normally).</summary>
    public void EndRun(Guid runId)
    {
        lock (_gate) _byRun.Remove(runId);
    }

    /// <summary>Usage reported after the fact (the live conversation): counted, never reserved in advance.</summary>
    public UsageRecord RecordReported(string session, string provider, string model, long input, long output, UsageModality modality, long audioInput = 0, long audioOutput = 0)
    {
        UsageRecord rec; string? warn; double frac;
        Prime(provider);
        lock (_gate)
        {
            RollDay();
            rec = Account(session, null, null, provider, model, modality, 0, input, output, true, audioInput, audioOutput, out warn, out frac);
        }
        Publish(rec, provider, warn, frac);
        return rec;
    }

    private UsageRecord Account(string session, string? owner, Guid? runId, string provider, string model, UsageModality modality, long estimated, long input, long output, bool reported,
        long audioIn, long audioOut, out string? warn, out double frac)
    {
        var (cost, currency, note) = Prices.Cost(provider, model, input, output, modality, audioIn, audioOut);
        var rec = new UsageRecord(_time.GetUtcNow(), session, owner, runId, provider, model, modality, estimated, input, output, reported, cost, currency, note);
        _today[provider] = Today(provider) + rec.Total;
        if (runId is { } id) _byRun[id] = _byRun.GetValueOrDefault(id) + rec.Total;
        if (owner is not null) _byOwner[owner] = _byOwner.GetValueOrDefault(owner) + rec.Total;
        _records.Add(rec);
        if (_records.Count > MaxRecords) _records.RemoveRange(0, _records.Count - MaxRecords);
        _totals.TryGetValue(provider, out var t);
        _totals[provider] = t with
        {
            In = t.In + input, Out = t.Out + output, EstOnly = t.EstOnly + (reported ? 0 : rec.Total), Cost = t.Cost + (cost ?? 0),
            Currency = cost is null ? t.Currency : currency, Unknown = t.Unknown || cost is null, Count = t.Count + 1, Mixed = t.Mixed || (cost is not null && t.Currency is { Length: > 0 } c && c != currency),
        };
        warn = null; frac = 0;
        var limits = _limits();
        if (!IsLocal(provider) && limits.DailyTokens > 0)
        {
            frac = (double)_today[provider] / limits.DailyTokens;
            if (frac >= WarnAt && _warned.Add(provider))
                warn = frac >= 1 ? $"Today's {provider} usage limit ({limits.DailyTokens:N0} tokens) is reached; new requests won't start." : $"You've used {frac:P0} of today's {provider} limit ({limits.DailyTokens:N0} tokens).";
        }
        return rec;
    }

    private void Publish(UsageRecord? rec, string provider, string? warn, double frac)
    {
        if (rec is not null) try { Recorded?.Invoke(rec); } catch (Exception ex) { Log.Warn("usage", "usage listener failed", ex); }
        if (warn is not null) try { Warning?.Invoke(provider, frac, warn); } catch (Exception ex) { Log.Warn("usage", "usage warning listener failed", ex); }
    }

    private record struct Totals(long In, long Out, long EstOnly, decimal Cost, string Currency, bool Unknown, int Count, bool Mixed);
    private readonly Dictionary<string, Totals> _totals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Since the app started, per provider.</summary>
    public UsageSummary Summary(string provider)
    {
        lock (_gate)
        {
            var t = _totals.GetValueOrDefault(provider);
            return new UsageSummary(provider, t.In, t.Out, t.EstOnly, _reservedByProvider.GetValueOrDefault(provider), t.Cost, t.Currency ?? "", t.Count > 0 && !t.Unknown && !t.Mixed, t.Count);
        }
    }

    public IReadOnlyList<UsageSummary> Summaries() { lock (_gate) return _totals.Keys.ToList().Select(Summary).ToList(); }

    /// <summary>Tokens counted for a provider today (stored usage from before this start + everything since).</summary>
    public long UsedToday(string provider) { Prime(provider); lock (_gate) { RollDay(); return Today(provider); } }

    /// <summary>Is the daily budget for this provider used up (live sessions check this before starting and between turns)?</summary>
    public bool OverDailyBudget(string provider)
    {
        var l = _limits();
        return !IsLocal(provider) && l.DailyTokens > 0 && UsedToday(provider) >= l.DailyTokens;
    }

    public IReadOnlyList<UsageRecord> Records(Func<UsageRecord, bool>? filter = null) { lock (_gate) return _records.Where(filter ?? (_ => true)).ToList(); }

    /// <summary>Tokens accounted to a task (owner key "task:&lt;id&gt;") in this app session.</summary>
    public long OwnerTotal(string owner) { lock (_gate) return _records.Where(r => r.Owner == owner).Sum(r => r.Total); }
}

/// <summary>An outstanding reservation. Commit with what the provider reported, or release (dispose) if nothing was sent.</summary>
public sealed class Reservation : IDisposable
{
    private readonly UsageLedger _ledger;
    private int _done;
    internal Reservation(UsageLedger ledger, string provider, string model, Guid runId, string? owner, long amount)
    {
        _ledger = ledger; Provider = provider; Model = model; RunId = runId; Owner = owner; Amount = amount;
    }
    public string Provider { get; }
    public string Model { get; }
    public Guid RunId { get; }
    public string? Owner { get; }
    public long Amount { get; }

    /// <summary>Replaces the reservation with the provider's counts; null input = the provider reported nothing (the
    /// estimate is counted and marked as an estimate).</summary>
    public void Commit(long? reportedInput, long? reportedOutput, long estimatedInput, string session, UsageModality modality = UsageModality.Text)
    {
        if (Interlocked.Exchange(ref _done, 1) != 0) return;
        _ledger.Settle(this, false, reportedInput, reportedOutput, session, modality, estimatedInput);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _done, 1) != 0) return;
        _ledger.Settle(this, true, null, null, "", UsageModality.Text, 0);
    }
}
