using VoxStride.Contracts;

namespace VoxStride.Core.Live;

/// <summary>What the caption bubble is showing.</summary>
public enum CaptionKind { None, Reply, Notice, Question }

/// <summary>
/// When a caption bubble should disappear, so old replies, answered questions and past errors never linger:
/// <list type="bullet">
/// <item>An approval question goes as soon as it is answered or the companion leaves AwaitingYes.</item>
/// <item>A reply stays while it is being spoken, then long enough to read (by length), and goes when the user starts a
/// new turn.</item>
/// <item>A notice (an error, "saved to memory") stays for its read time; an error notice goes when the companion recovers
/// (back to listening).</item>
/// <item>Turning off or going to sleep clears everything.</item>
/// </list>
/// </summary>
public static class CaptionPolicy
{
    /// <summary>Hide the bubble now because the companion moved from <paramref name="from"/> to <paramref name="to"/>?</summary>
    public static bool HideOnState(CaptionKind shown, CompanionState from, CompanionState to) => shown switch
    {
        CaptionKind.None => false,
        _ when to == CompanionState.Off => true,
        CaptionKind.Question => to != CompanionState.AwaitingYes,
        CaptionKind.Reply => to is CompanionState.Hearing or CompanionState.Error,
        CaptionKind.Notice => from == CompanionState.Error && to is CompanionState.Listening or CompanionState.Hearing or CompanionState.Connecting,
        _ => false,
    };

    /// <summary>How long a finished caption stays: about 3.5 words a second of reading, at least 3 s, at most 10 s.</summary>
    public static TimeSpan ReadTime(string text)
    {
        var words = string.IsNullOrWhiteSpace(text) ? 0 : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return TimeSpan.FromSeconds(Math.Clamp(2.0 + words / 3.5, 3, 10));
    }
}
