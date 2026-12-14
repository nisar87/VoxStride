using System.Collections.Concurrent;
using VoxStride.Contracts;

namespace VoxStride.Core.Ux;

/// <summary>Whether a provider can be used right now, from what VoxStride really knows (never a guess).</summary>
public enum ProviderReadiness { Ready, Untested, NoKey, NotChosen, BudgetReached, KeyRejected, RateLimited, Unreachable, Failing }

/// <summary>One provider's setup as the app sees it. Never contains the key itself, only whether one is saved.</summary>
public sealed record ProviderState(
    ProviderKind Kind, bool KeySaved, string Role, string Model, bool BudgetReached,
    ProviderErrorKind? LastError, DateTimeOffset? LastErrorAt, DateTimeOffset? LastOkAt);

/// <summary>
/// P8 provider setup status (Production Intelligence, 2026-12-04). Before, the only signals were "key present / not set" in
/// the diagnostics report and an error message after a failed request; the assistant could not tell the user why it
/// couldn't think, and a rejected key or an exhausted daily budget looked like "a technical issue". Now each provider's
/// real state (key saved, chosen as main or backup, model, budget, the last real success or error and when) becomes one
/// readiness value and a plain summary with the next step. Recorded outcomes come from real requests only.
/// </summary>
public sealed class ProviderHealth(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<ProviderKind, (DateTimeOffset? Ok, ProviderErrorKind? Error, DateTimeOffset? ErrorAt)> _last = new();

    public void Succeeded(ProviderKind kind) =>
        _last.AddOrUpdate(kind, _ => (_time.GetUtcNow(), null, null), (_, v) => (_time.GetUtcNow(), v.Error, v.ErrorAt));

    public void Failed(ProviderKind kind, ProviderErrorKind error) =>
        _last.AddOrUpdate(kind, _ => (null, error, _time.GetUtcNow()), (_, v) => (v.Ok, error, _time.GetUtcNow()));

    public (DateTimeOffset? Ok, ProviderErrorKind? Error, DateTimeOffset? ErrorAt) Last(ProviderKind kind) => _last.GetValueOrDefault(kind);
}

public static class ProviderSetup
{
    /// <summary>The newest real outcome decides: an error newer than the last success is the current state.</summary>
    public static ProviderReadiness Readiness(ProviderState s)
    {
        if (!s.KeySaved) return ProviderReadiness.NoKey;
        if (s.BudgetReached) return ProviderReadiness.BudgetReached;
        var errorIsCurrent = s.LastError is not null && (s.LastOkAt is null || s.LastErrorAt > s.LastOkAt);
        if (errorIsCurrent)
            return s.LastError switch
            {
                ProviderErrorKind.Unauthorized => ProviderReadiness.KeyRejected,
                ProviderErrorKind.RateLimited => ProviderReadiness.RateLimited,
                ProviderErrorKind.BudgetExceeded => ProviderReadiness.BudgetReached,
                ProviderErrorKind.Timeout or ProviderErrorKind.Disconnected => ProviderReadiness.Unreachable,
                _ => ProviderReadiness.Failing,
            };
        if (s.Role == "none") return ProviderReadiness.NotChosen;
        return s.LastOkAt is null ? ProviderReadiness.Untested : ProviderReadiness.Ready;
    }

    public static string Name(ProviderKind k) => k switch { ProviderKind.OpenAI => "OpenAI", ProviderKind.Gemini => "Gemini", ProviderKind.Ollama => "Ollama (on this PC)", _ => k.ToString() };

    /// <summary>One line per provider and an overall verdict with the next step, in plain words.</summary>
    public static string Describe(IReadOnlyList<ProviderState> all, bool liveNeedsGemini = true)
    {
        var lines = new List<string>();
        foreach (var s in all)
        {
            var r = Readiness(s);
            var role = s.Role switch { "active" => "main", "fallback" => "backup", _ => "not chosen" };
            var state = r switch
            {
                ProviderReadiness.Ready => "working",
                ProviderReadiness.Untested => "set up, not used yet",
                ProviderReadiness.NoKey => "no key saved",
                ProviderReadiness.NotChosen => "key saved",
                ProviderReadiness.BudgetReached => "today's usage limit reached",
                ProviderReadiness.KeyRejected => "key rejected",
                ProviderReadiness.RateLimited => "busy / rate-limited",
                ProviderReadiness.Unreachable => "couldn't be reached",
                _ => "failing (" + s.LastError + ")",
            };
            lines.Add($"{Name(s.Kind)}: {role}, {state}" + (s.KeySaved ? $", model {s.Model}" : ""));
        }
        var main = all.FirstOrDefault(s => s.Role == "active");
        var backup = all.FirstOrDefault(s => s.Role == "fallback");
        string verdict;
        if (main is null) verdict = "No AI provider is chosen, so I can only do built-in commands. Choose one under Settings › AI providers.";
        else if (Readiness(main) is ProviderReadiness.Ready or ProviderReadiness.Untested) verdict = $"Thinking uses {Name(main.Kind)}.";
        else if (backup is not null && Readiness(backup) is ProviderReadiness.Ready or ProviderReadiness.Untested)
            verdict = $"{Name(main.Kind)} isn't usable right now, so {Name(backup.Kind)} (backup) takes over. " + Fix(main);
        else verdict = $"{Name(main.Kind)} isn't usable right now. " + Fix(main);
        // live conversation works with Gemini Live or OpenAI Realtime (since 2026-12-05), so either key is enough
        if (liveNeedsGemini && !all.Any(s => s.Kind is ProviderKind.Gemini or ProviderKind.OpenAI && s.KeySaved))
            verdict += " The live voice conversation needs a Gemini or OpenAI key.";
        return verdict + "\n" + string.Join("\n", lines);
    }

    private static string Fix(ProviderState s) => Readiness(s) switch
    {
        ProviderReadiness.NoKey => ProviderGuide.For(s.Kind).NeedsKey ? $"Add its key under Settings › AI providers ({ProviderGuide.For(s.Kind).KeyUrl})." : "Set it up under Settings › AI providers.",
        ProviderReadiness.BudgetReached => "Today's usage limit is reached; it resets at midnight, or raise it in Settings › Usage.",
        _ => ProviderGuide.Explain(s.Kind, s.LastError),
    };
}
