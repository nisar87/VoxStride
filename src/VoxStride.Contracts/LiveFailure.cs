

namespace VoxStride.Contracts;

/// <summary>
/// Why the live conversation could not connect (owner correction phase 2026-12-02, priority 1). The companion used to
/// show one generic "Couldn't connect" for every cause, so a rejected key, a used-up quota, a dropped network and a
/// missing microphone all looked the same, and a retry that could never work looked like a broken mic button.
/// </summary>
public enum LiveFailureKind
{
    /// <summary>Gemini refused the API key (invalid, revoked, or without access to the live models).</summary>
    KeyRejected,
    /// <summary>The key's quota or rate limit is used up; retrying now only fails again.</summary>
    QuotaReached,
    /// <summary>None of the live models accepted the session (retired, not available to this key or region).</summary>
    ModelUnavailable,
    /// <summary>No connection to Google (offline, DNS, proxy, firewall, timeout).</summary>
    Network,
    /// <summary>Google's service had an internal or temporary problem.</summary>
    ServiceError,
    /// <summary>The saved session could not be resumed (expired after sleep or a long pause); a fresh session works.</summary>
    ResumeExpired,
    /// <summary>The microphone could not be opened (unplugged, disabled, or blocked by Windows privacy settings).</summary>
    MicrophoneUnavailable,
    /// <summary>The speaker output could not be opened.</summary>
    SpeakerUnavailable,
    /// <summary>The connection kept dropping in quick succession.</summary>
    KeepsDropping,
    /// <summary>Anything else.</summary>
    Unknown,
}

/// <summary>A classified, privacy-safe connection failure: <see cref="Detail"/> is redacted and short.</summary>
public sealed record LiveFailure(LiveFailureKind Kind, string Detail)
{
    /// <summary>True when trying again right away can help (network, temporary service problems, expired resume).</summary>
    public bool Retryable => Kind is LiveFailureKind.Network or LiveFailureKind.ServiceError or LiveFailureKind.ResumeExpired
        or LiveFailureKind.KeepsDropping or LiveFailureKind.Unknown;

    /// <summary>One short line for the character's status bar (plain English, no technical detail).</summary>
    public string StatusText => Kind switch
    {
        LiveFailureKind.KeyRejected => "Gemini rejected the key — check it in Reasoning providers",
        LiveFailureKind.QuotaReached => "Gemini's usage limit is reached — try later",
        LiveFailureKind.ModelUnavailable => "No live Gemini model is available for this key",
        LiveFailureKind.Network => "No connection to Google — click the mic to retry",
        LiveFailureKind.ServiceError => "Gemini had a problem — click the mic to retry",
        LiveFailureKind.ResumeExpired => "The session expired — click the mic to start again",
        LiveFailureKind.MicrophoneUnavailable => "Can't open the microphone — check it's plugged in",
        LiveFailureKind.SpeakerUnavailable => "Can't open the speakers — check the sound output",
        LiveFailureKind.KeepsDropping => "The connection keeps dropping — click the mic to retry",
        _ => "Couldn't connect — click the mic to retry",
    };

    /// <summary>A fuller explanation for the caption bubble and the activity list.</summary>
    public string Explanation => Kind switch
    {
        LiveFailureKind.KeyRejected => "Google rejected the Gemini key, so the live conversation can't start. Check or replace the key under Reasoning providers. Clicking the mic again won't help until the key is fixed.",
        LiveFailureKind.QuotaReached => "Google says this Gemini key has used up its live quota or rate limit for now. It usually resets later (free keys reset daily). Classic voice and typing still work.",
        LiveFailureKind.ModelUnavailable => "None of the Gemini live models accepted this key. The key may not have access to live audio, or the models were renamed. Classic voice and typing still work.",
        LiveFailureKind.Network => "I couldn't reach Google. Check the internet connection (or a VPN, proxy or firewall), then click the mic to try again.",
        LiveFailureKind.ServiceError => "Google's live service had a temporary problem. Click the mic to try again in a moment.",
        LiveFailureKind.ResumeExpired => "The previous live session had expired. Click the mic to start a new one.",
        LiveFailureKind.MicrophoneUnavailable => "Windows didn't let me open the microphone. Check it's plugged in and allowed under Windows Settings › Privacy › Microphone, then click the mic.",
        LiveFailureKind.SpeakerUnavailable => "Windows didn't let me open the sound output. Check the speakers or headset, then click the mic.",
        LiveFailureKind.KeepsDropping => "The connection to Google kept dropping. Click the mic to try again.",
        _ => "I couldn't connect to Gemini Live. Click the mic to try again.",
    };
}

/// <summary>Turns raw connection errors (WebSocket close reasons, exception messages) into a <see cref="LiveFailure"/>.</summary>
public static class LiveFailures
{
    public static LiveFailure Classify(string? message)
    {
        var m = message ?? "";
        var kind = Has(m, "API key not valid", "API_KEY_INVALID", "invalid api key", "API key expired", "PERMISSION_DENIED", "permission denied",
                       "UNAUTHENTICATED", "unauthorized", "(401)", " 401", "(403)", " 403", "Forbidden", "API key was reported as leaked")
                ? LiveFailureKind.KeyRejected
            : Has(m, "quota", "RESOURCE_EXHAUSTED", "rate limit", "(429)", " 429", "Too Many Requests", "exceeded your current")
                ? LiveFailureKind.QuotaReached
            : Has(m, "resum", "session handle", "invalid handle")
                ? LiveFailureKind.ResumeExpired
            : Has(m, "not found", "NOT_FOUND", "is not supported", "not supported for", "unsupported model", "no live model", "(404)", " 404")
                ? LiveFailureKind.ModelUnavailable
            : Has(m, "Unable to connect", "No such host", "name or service not known", "network", "timed out", "timeout", "operation was canceled",
                  "operation was cancelled", "connection lost", "connection reset", "SSL", "TLS", "proxy", "host is unreachable", "actively refused",
                  "Unable to read data from the transport")
                ? LiveFailureKind.Network
            : Has(m, "Internal", "INTERNAL", "UNAVAILABLE", "(500)", "(502)", "(503)", " 503", "overloaded", "try again later", "InternalServerError", "EndpointUnavailable")
                ? LiveFailureKind.ServiceError
            : LiveFailureKind.Unknown;
        return new LiveFailure(kind, SafeDetail(m));
    }

    /// <summary>
    /// The most useful of several failures (one per model tried): a key or quota problem explains everything, and a
    /// "model not found" from the last, oldest model must not hide it (the transport used to report only the last one).
    /// </summary>
    public static LiveFailure MostInformative(IEnumerable<LiveFailure> failures)
    {
        LiveFailure? best = null;
        foreach (var f in failures)
            if (best is null || Rank(f.Kind) < Rank(best.Kind)) best = f;
        return best ?? new LiveFailure(LiveFailureKind.Unknown, "");
    }

    private static int Rank(LiveFailureKind k) => k switch
    {
        LiveFailureKind.KeyRejected => 0,
        LiveFailureKind.QuotaReached => 1,
        LiveFailureKind.Network => 2,
        LiveFailureKind.ServiceError => 3,
        LiveFailureKind.ResumeExpired => 4,
        LiveFailureKind.ModelUnavailable => 5,
        _ => 6,
    };

    /// <summary>Redacted (keys, tokens) and at most 160 characters: safe for the log and the screen.</summary>
    public static string SafeDetail(string message)
    {
        var s = Log.Redact(message.ReplaceLineEndings(" ").Trim());
        return s.Length <= 160 ? s : s[..157] + "...";
    }

    private static bool Has(string m, params string[] needles) => needles.Any(n => m.Contains(n, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A connection attempt failed for a classified reason (thrown by live transports).</summary>
public sealed class LiveConnectException(LiveFailure failure) : Exception(failure.Detail.Length > 0 ? failure.Detail : failure.Kind.ToString())
{
    public LiveFailure Failure { get; } = failure;
}
