using VoxStride.Contracts;

namespace VoxStride.Core.Ux;

/// <summary>What one click on the character's mic button (or the talk hotkey) does.</summary>
public enum MicAction
{
    /// <summary>No AI provider yet: open Reasoning providers.</summary>
    OpenProviders,
    /// <summary>No Gemini key: classic voice (wake word / dictation).</summary>
    ClassicTalk,
    /// <summary>Start a new live conversation (also the retry after an error: the failed companion is replaced).</summary>
    Start,
    /// <summary>A live conversation is running: mute or unmute the microphone, the session stays.</summary>
    ToggleMute,
    /// <summary>A start is already under way: say so instead of silently ignoring the click.</summary>
    StillConnecting,
}

/// <summary>
/// Owner correction phase 2026-12-02, P1: the mic button's behaviour in every state, in one testable place. A deliberately
/// muted microphone (ToggleMute), an unavailable or failed connection (Start = retry) and a start in progress
/// (StillConnecting) are different states with different actions; before, a click during a start did nothing visible.
/// </summary>
public static class MicButtonPolicy
{
    public static MicAction Decide(bool canTalkLive, bool hasProvider, CompanionState? live, bool starting)
    {
        if (!canTalkLive) return hasProvider ? MicAction.ClassicTalk : MicAction.OpenProviders;
        if (starting) return MicAction.StillConnecting;
        return live is null or CompanionState.Off or CompanionState.Error ? MicAction.Start : MicAction.ToggleMute;
    }

    /// <summary>
    /// Should a newly started live conversation begin muted? Yes when the whole app is muted, and after an AUTOMATIC
    /// restart (wake from sleep, unlock) when the user had muted the companion before it stopped: a deliberate mute
    /// survives a restart the user didn't ask for. A click on the mic means "talk", so it starts unmuted.
    /// </summary>
    public static bool StartMuted(bool appMuted, bool automatic, bool mutedBeforeStop) => appMuted || automatic && mutedBeforeStop;
}
