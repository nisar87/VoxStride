using System.Text.Json;
using System.Text.RegularExpressions;
using VoxStride.Contracts;

namespace VoxStride.Core.Policy;

/// <summary>One action taken while Full control was on: what, the user's words that asked for it, and the result.</summary>
public sealed record FullControlEntry(DateTimeOffset At, string Action, string Words, string Result);

/// <summary>
/// Full control (admin) mode, owner decision 2026-12-04 (ADR-0015): the owner turns it on after a clear warning, for a
/// chosen time; while it is on, approval prompts are answered automatically and every action is written to the Full
/// control log with the words that asked for it and its result. It turns itself off at the chosen time and whenever the
/// app closes (it is never saved). What stays guarded even in Full control:
/// <list type="bullet">
/// <item>only the user's own words authorize: a run without words, or a question asked after untrusted content (screen,
/// web page, document, chat) was read, is still asked;</item>
/// <item>money: payments, purchases, transfers and checkouts still need the user's "yes";</item>
/// <item>permanent deletion is still asked (deletion goes to the Recycle Bin, which needs no question).</item>
/// </list>
/// </summary>
public sealed partial class FullControl : IDisposable
{
    public static readonly TimeSpan MinDuration = TimeSpan.FromMinutes(5), MaxDuration = TimeSpan.FromHours(8), DefaultDuration = TimeSpan.FromMinutes(30);
    public const int MaxEntries = 500;

    private readonly TimeProvider _time;
    private readonly string? _logPath;
    private readonly Lock _gate = new();
    private readonly List<FullControlEntry> _entries = [];
    private DateTimeOffset? _until;
    private ITimer? _timer;

    public FullControl(TimeProvider time, string? logPath = null) { _time = time; _logPath = logPath; }

    /// <summary>Raised when it turns on or off (also when it expires).</summary>
    public event Action<bool>? Changed;
    /// <summary>Raised for every new log entry.</summary>
    public event Action<FullControlEntry>? Logged;

    public bool IsOn { get { lock (_gate) return _until is { } u && _time.GetUtcNow() < u; } }
    public DateTimeOffset? Until { get { lock (_gate) return IsOnLocked ? _until : null; } }
    private bool IsOnLocked => _until is { } u && _time.GetUtcNow() < u;

    public IReadOnlyList<FullControlEntry> Entries { get { lock (_gate) return [.. _entries]; } }

    public void TurnOn(TimeSpan duration, string how)
    {
        var d = duration < MinDuration ? MinDuration : duration > MaxDuration ? MaxDuration : duration;
        lock (_gate)
        {
            _until = _time.GetUtcNow() + d;
            _timer?.Dispose();
            _timer = _time.CreateTimer(_ => TurnOff("time is up"), null, d, Timeout.InfiniteTimeSpan);
        }
        Log.Warn("full-control", $"Full control ON for {d.TotalMinutes:0} min ({how})");
        Record("Full control turned on for " + Describe(d), how, "on");
        Changed?.Invoke(true);
    }

    public void TurnOff(string why)
    {
        bool was;
        lock (_gate) { was = IsOnLocked; _until = null; _timer?.Dispose(); _timer = null; }
        if (!was) return;
        Log.Info("full-control", "Full control OFF: " + why);
        Record("Full control turned off", why, "off");
        Changed?.Invoke(false);
    }

    /// <summary>
    /// May this approval be answered automatically? Only while on, only for a run the user's own words started, never
    /// after untrusted content, never for money and never for permanent deletion.
    /// </summary>
    public bool MayAutoApprove(ApprovalRequest r, string? userWords, bool careful, out string why)
    {
        why = "";
        if (!IsOn) { why = "off"; return false; }
        if (string.IsNullOrWhiteSpace(userWords) || userWords.StartsWith("(no user words", StringComparison.Ordinal)) { why = "no user words"; return false; }
        if (careful || r.AfterUntrusted || r.Operation.EndsWith("confirm_after_untrusted", StringComparison.Ordinal)) { why = "after untrusted content"; return false; }
        if (IsMoney(r)) { why = "money"; return false; }
        if (IsPermanentDeletion(r)) { why = "permanent deletion"; return false; }
        return true;
    }

    public static bool IsMoney(ApprovalRequest r) =>
        Money().IsMatch(r.Operation) || Money().IsMatch(r.Title) || r.Lines.Any(l => Money().IsMatch(l));

    public static bool IsPermanentDeletion(ApprovalRequest r) =>
        r.Operation.Contains("permanent", StringComparison.OrdinalIgnoreCase) || r.Title.Contains("permanently", StringComparison.OrdinalIgnoreCase)
        || r.Title.Contains("empty the recycle bin", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b(pay|pays|paying|payment|payments|purchase|purchases|buy|buying|checkout|check out|place (?:the |your )?order|transfer (?:money|funds)|send money|bank|credit card|debit card|donat\w*|subscri\w*|wallet|invoice)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Money();

    public void Record(string action, string words, string result)
    {
        var e = new FullControlEntry(_time.GetUtcNow(), Trim(action, 200), Trim(words.ReplaceLineEndings(" ").Trim(), 300), Trim(result, 300));
        lock (_gate)
        {
            _entries.Add(e);
            if (_entries.Count > MaxEntries) _entries.RemoveRange(0, _entries.Count - MaxEntries);
        }
        if (_logPath is not null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
                File.AppendAllText(_logPath, JsonSerializer.Serialize(e) + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("full-control", "the Full control log file couldn't be written; the in-app log has the entry", ex); }
        }
        Logged?.Invoke(e);
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string Describe(TimeSpan d) => d.TotalMinutes < 60 ? $"{d.TotalMinutes:0} minutes" : d.TotalMinutes % 60 == 0 ? $"{d.TotalHours:0} hour{(d.TotalHours == 1 ? "" : "s")}" : $"{d.TotalHours:0.#} hours";

    // ---------------- voice ----------------

    public enum VoiceKind { None, On, Off }

    /// <summary>"turn on full control (for 2 hours)", "full control off", "admin mode on". Turning on always shows the warning first.</summary>
    public static (VoiceKind Kind, TimeSpan? Duration) ParseVoice(string words)
    {
        var w = Regex.Replace(words.Trim().TrimEnd('.', '!', '?').ToLowerInvariant(), @"\s+", " ");
        if (Off().IsMatch(w)) return (VoiceKind.Off, null);
        var m = On().Match(w);
        if (!m.Success) return (VoiceKind.None, null);
        TimeSpan? d = null;
        if (m.Groups["n"].Success && double.TryParse(m.Groups["n"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n))
            d = m.Groups["u"].Value.StartsWith('h') || m.Groups["u"].Value.StartsWith("ghant") ? TimeSpan.FromHours(n) : TimeSpan.FromMinutes(n);
        else if (m.Groups["half"].Success) d = TimeSpan.FromMinutes(30);
        else if (m.Groups["hour"].Success) d = TimeSpan.FromHours(1);
        return (VoiceKind.On, d);
    }

    [GeneratedRegex(@"^(?:please |ok(?:ay)? )?(?:turn|switch) on (?:the )?(?:full control|admin mode)(?: mode)?(?: for (?:(?<n>\d+(?:\.\d+)?) ?(?<u>minutes?|mins?|hours?|hrs?)|(?<half>half an hour)|(?<hour>an hour|one hour)))?(?: please)?$|^(?:full control|admin mode) (?:on|chalu karo|on karo)$", RegexOptions.CultureInvariant)]
    private static partial Regex On();

    [GeneratedRegex(@"^(?:please |ok(?:ay)? )?(?:turn|switch) off (?:the )?(?:full control|admin mode)(?: mode)?(?: please)?$|^(?:full control|admin mode) (?:off|band karo|off karo)$|^stop full control$", RegexOptions.CultureInvariant)]
    private static partial Regex Off();

    public void Dispose() { lock (_gate) { _timer?.Dispose(); _timer = null; } }
}
