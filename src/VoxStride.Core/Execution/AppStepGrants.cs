using System.Collections.Concurrent;
using VoxStride.Contracts;

namespace VoxStride.Core.Execution;

/// <summary>
/// Scoped multi-step authorization inside ONE app for ONE request (Production Intelligence §9/§10, 2026-12-04).
/// Drawing in Paint or working through an unfamiliar app takes many clicks at screen positions and drags, and each one
/// asked the user separately, so such work was impractical. Now the user may, on the first such question, explicitly choose
/// "allow more in this app" (a tick on the card, or "yes to all" / "haan sab" by voice). That grant:
/// <list type="bullet">
/// <item>covers only clicks at a screen position, drags and strokes along points (drawing) (<see cref="Scopable"/>), never Send/Delete/Pay presses,
/// typing that ends with Enter, screenshots, files, the browser or anything else;</item>
/// <item>only in the same app (process) and the same run (the same request), never another app or a later request;</item>
/// <item>ends after <see cref="MaxSteps"/> steps or <see cref="Lifetime"/>, when the run ends, and at once in careful mode
/// (after untrusted content was read, every step is confirmed again);</item>
/// <item>is never created without the user's explicit choice: a plain "yes" or Approve covers only that one step.</item>
/// </list>
/// </summary>
public sealed class AppStepGrants(TimeProvider time)
{
    public const string EvidenceSuffix = "+app-scope";
    public const int MaxSteps = 25;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public static readonly IReadOnlySet<string> Scopable = new HashSet<string>(StringComparer.Ordinal) { "ui.click_point", "ui.drag", "ui.drag_path" };

    private sealed class Grant(DateTimeOffset expires) { public DateTimeOffset Expires = expires; public int Left = MaxSteps; }
    private readonly ConcurrentDictionary<(Guid Run, string App), Grant> _grants = new();

    /// <summary>The app scope a UI tool puts on its approval request ("app:mspaint").</summary>
    public static string ScopeFor(string processName) => "app:" + processName.Trim().ToLowerInvariant();

    /// <summary>Whether the card may offer "allow more in this app" for this request at all.</summary>
    public static bool Offers(ApprovalRequest r) =>
        Scopable.Contains(r.Operation) && r.Scope is { } s && s.StartsWith("app:", StringComparison.Ordinal) && s.Length > 4 && !r.AfterUntrusted && r.Risk <= RiskTier.Moderate;

    public static string AppName(ApprovalRequest r) => r.Scope is { } s && s.StartsWith("app:", StringComparison.Ordinal) ? s[4..] : "";

    /// <summary>The line the card and the spoken question add when the grant is on offer.</summary>
    public static string OfferText(ApprovalRequest r) =>
        $"Also allow up to {MaxSteps} more clicks, drags and strokes in {AppName(r)} for this request ({(int)Lifetime.TotalMinutes} minutes). Send, Delete and Pay buttons still ask.";

    /// <summary>After an approval: starts the grant only when the user explicitly chose it (evidence ends with the suffix).</summary>
    public bool OnApproved(ApprovalRequest r, Approval a, bool careful)
    {
        if (careful || !Offers(r) || !a.Evidence.EndsWith(EvidenceSuffix, StringComparison.Ordinal) || a.RunId != r.RunId) return false;
        _grants[(r.RunId, r.Scope!)] = new Grant(time.GetUtcNow() + Lifetime);
        Log.Info("approval", $"app grant started: {r.Scope} for run {r.RunId.ToString("N")[..8]} ({MaxSteps} steps, {Lifetime.TotalMinutes:0} min)");
        return true;
    }

    /// <summary>True when this exact kind of step is covered by the user's earlier "allow more in this app" (uses one step).</summary>
    public bool TryUse(ApprovalRequest r, bool careful, out string why)
    {
        why = "";
        if (r.Scope is null || !_grants.TryGetValue((r.RunId, r.Scope), out var g)) { why = "no grant for this app and request"; return false; }
        if (careful || r.AfterUntrusted) { _grants.TryRemove((r.RunId, r.Scope), out _); why = "careful mode: untrusted content was read"; return false; }
        if (!Offers(r)) { why = "this kind of step always asks"; return false; }
        lock (g)
        {
            if (time.GetUtcNow() > g.Expires) { _grants.TryRemove((r.RunId, r.Scope), out _); why = "the grant expired"; return false; }
            if (g.Left <= 0) { _grants.TryRemove((r.RunId, r.Scope), out _); why = "the grant's steps are used up"; return false; }
            g.Left--;
            return true;
        }
    }

    public int StepsLeft(Guid run, string scope) => _grants.TryGetValue((run, scope), out var g) ? g.Left : 0;

    /// <summary>The run ended or was stopped: its grants end with it.</summary>
    public void EndRun(Guid run)
    {
        foreach (var k in _grants.Keys.Where(k => k.Run == run)) _grants.TryRemove(k, out _);
    }
}
