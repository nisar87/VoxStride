namespace VoxStride.Core.Ux;

/// <summary>What asked for Live mode to start.</summary>
public enum LiveTrigger { Explicit, Automatic, WakeWord }

/// <summary>Start now, ask for consent first, stay off quietly, or let the classic pipeline handle the words.</summary>
public enum LiveStart { Start, Ask, Skip, UseClassic }

/// <summary>Which real-time voice service live conversation uses.</summary>
public enum LiveService { None, Gemini, OpenAI }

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
        "Live mode (with a Gemini or OpenAI key and your separate consent for that service): while VoxStride is listening, microphone audio is sent to Google Gemini or OpenAI (the one you use) without a wake word; the light on the companion shows when. " +
        "Files, screenshots and page contents are sent only when a task you approved needs them.";

    public static bool MayStream(int acceptedVersion) => acceptedVersion >= ConsentVersion;

    // ---- OpenAI Realtime (owner request 2026-12-05): its own, separate consent. Agreeing to send audio to Google never
    // covers OpenAI, and the reverse; the Gemini texts and version above are unchanged. ----

    /// <summary>Bump when the OpenAI consent text changes materially.</summary>
    public const int OpenAIConsentVersion = 1;

    public const string OpenAIConsentText =
        "In Live mode with OpenAI, while VoxStride is listening, your microphone audio is sent to OpenAI to understand you. " +
        "It is sent whenever the microphone hears speech or other sound above the background noise — no wake word is needed — " +
        "until you mute the microphone or end the conversation. OpenAI's API terms apply to that audio. " +
        "VoxStride itself never saves the audio.";

    public const string OpenAIConsentCheckbox = "I agree: in Live mode with OpenAI my microphone audio is sent to OpenAI while VoxStride is listening";

    public static string ServiceName(LiveService s) => s == LiveService.OpenAI ? "OpenAI" : "Google Gemini";
    public static int ConsentVersionFor(LiveService s) => s == LiveService.OpenAI ? OpenAIConsentVersion : ConsentVersion;
    public static string ConsentTextFor(LiveService s) => s == LiveService.OpenAI ? OpenAIConsentText : ConsentText;
    public static string ConsentCheckboxFor(LiveService s) => s == LiveService.OpenAI ? OpenAIConsentCheckbox : ConsentCheckbox;
    /// <summary>May audio be streamed to this service, given the consent version the user accepted FOR THIS SERVICE?</summary>
    public static bool MayStream(LiveService s, int acceptedVersionForService) => s != LiveService.None && acceptedVersionForService >= ConsentVersionFor(s);

    /// <summary>Like <see cref="Decide(LiveTrigger,int,bool)"/>, for the service in use (its own consent version).</summary>
    public static LiveStart Decide(LiveService s, LiveTrigger trigger, int acceptedVersionForService, bool askedBefore) =>
        MayStream(s, acceptedVersionForService) ? LiveStart.Start
        : trigger switch
        {
            LiveTrigger.Explicit => LiveStart.Ask,
            LiveTrigger.Automatic => askedBefore ? LiveStart.Skip : LiveStart.Ask,
            _ => LiveStart.UseClassic,
        };

    /// <summary>The indicator text naming the service the audio actually goes to.</summary>
    public static string IndicatorText(LiveAudioIndicator i, LiveService s) => s == LiveService.OpenAI
        ? i switch
        {
            LiveAudioIndicator.Sending => "Sending your voice to OpenAI",
            LiveAudioIndicator.MicOpen => "Live: microphone on — speech goes to OpenAI",
            _ => "",
        }
        : IndicatorText(i);

    /// <summary>
    /// Which service live conversation uses. "auto" keeps the original behaviour exactly: Gemini whenever a Gemini key is
    /// saved; OpenAI only when there is no Gemini key but an OpenAI key. "gemini"/"openai" pick one, falling back to the
    /// other only when the chosen one has no key.
    /// </summary>
    public static LiveService Choose(string? preference, bool hasGeminiKey, bool hasOpenAIKey) => (preference ?? "auto").ToLowerInvariant() switch
    {
        "openai" when hasOpenAIKey => LiveService.OpenAI,
        "gemini" when hasGeminiKey => LiveService.Gemini,
        _ when hasGeminiKey => LiveService.Gemini,
        _ when hasOpenAIKey => LiveService.OpenAI,
        _ => LiveService.None,
    };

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
