namespace VoxStride.Core.Ux;

/// <summary>What asked for Live mode to start.</summary>
public enum LiveTrigger { Explicit, Automatic, WakeWord }

/// <summary>Start now, ask for consent first, stay off quietly, or let the classic pipeline handle the words.</summary>
public enum LiveStart { Start, Ask, Skip, UseClassic }

/// <summary>What the live-audio indicator shows.</summary>
public enum LiveAudioIndicator { Off, MicOpen, Sending }

/// <summary>
/// Live-mode audio privacy (owner decision 2026-12-01, U12 privacy audit P-1). In Live mode, while VoxStride is listening,
/// microphone audio above the noise floor is streamed to Google Gemini Live without a wake word. That behaviour stays, but:
/// (a) no text may claim audio never leaves the PC while Live mode is possible; (b) a separate consent is required at setup
/// and before Live mode first starts — existing installs that never saw it are asked once, never upgraded silently; and
/// (c) an always-visible indicator shows when the microphone is open for the service and when audio is being sent, driven
/// by the live session's real state.
/// </summary>
public static class LivePrivacy
{
    /// <summary>Bump when the consent text changes materially: everyone is asked again.</summary>
    public const int ConsentVersion = 1;

    public const string ConsentText =
        "In Live mode, while VoxStride is listening, your microphone audio is sent to Google Gemini to understand you. " +
        "It is sent whenever the microphone hears speech or other sound above the background noise — no wake word is needed — " +
        "until you mute the microphone or end the conversation. Google's Gemini API terms apply to that audio. " +
        "VoxStride itself never saves the audio.";

    public const string ConsentCheckbox = "I agree: in Live mode my microphone audio is sent to Google Gemini while VoxStride is listening";

    /// <summary>The privacy summary used in setup and the Control Center (accurate for both modes).</summary>
    public const string Summary =
        "Classic mode: the wake word (\"Hey VoxStride\") is detected on this PC, and standby audio isn't stored or uploaded; your instruction is sent to the AI provider you chose only when a task needs it (as audio only if you turned on cloud speech). " +
        "Live mode (with a Gemini key and your separate consent): while VoxStride is listening, microphone audio is sent to Google Gemini without a wake word; the light on the companion shows when. " +
        "Files, screenshots and page contents are sent only when a task you approved needs them.";

    public static bool MayStream(int acceptedVersion) => acceptedVersion >= ConsentVersion;

    /// <summary>
    /// What may start Live mode and whether to ask (review fix 1). With consent: start. Without it:
    /// <list type="bullet">
    /// <item>an explicit request (mic click, "turn on live", Voice settings) asks — even after an earlier "no";</item>
    /// <item>the automatic start at sign-in or after unlocking asks once (the upgrade path) and never again after a "no";</item>
    /// <item>a wake word never opens a dialog: it returns <see cref="LiveStart.UseClassic"/> so the classic pipeline handles
    /// the spoken command and nothing is lost.</item>
    /// </list>
    /// </summary>
    public static LiveStart Decide(LiveTrigger trigger, int acceptedVersion, bool askedBefore) =>
        MayStream(acceptedVersion) ? LiveStart.Start
        : trigger switch
        {
            LiveTrigger.Explicit => LiveStart.Ask,
            LiveTrigger.Automatic => askedBefore ? LiveStart.Skip : LiveStart.Ask,
            _ => LiveStart.UseClassic,
        };

    /// <summary>Must the user be asked before Live mode starts? (Live on, a Gemini key, and no current consent.)</summary>
    public static bool MustAsk(bool liveMode, bool hasGeminiKey, int acceptedVersion) => liveMode && hasGeminiKey && !MayStream(acceptedVersion);

    public static LiveAudioIndicator Indicator(bool micOpenForService, bool sending) =>
        !micOpenForService ? LiveAudioIndicator.Off : sending ? LiveAudioIndicator.Sending : LiveAudioIndicator.MicOpen;

    public static string IndicatorText(LiveAudioIndicator i) => i switch
    {
        LiveAudioIndicator.Sending => "Sending your voice to Google Gemini",
        LiveAudioIndicator.MicOpen => "Live: microphone on — speech goes to Google Gemini",
        _ => "",
    };

    /// <summary>Phrases that would be false while Live mode is possible (used by the wording test over every UI file).</summary>
    public static readonly IReadOnlyList<string> ForbiddenClaims =
    [
        "audio is never stored or uploaded",
        "standby audio stays on this pc",
        "never stored or uploaded",
        "audio is never recorded, stored or uploaded",
        "your voice is sent only while you're giving an instruction",
        "only your instruction text is sent",
        "your instruction text (not audio)",
        "audio never leaves",
        "never in standby",
    ];
}
