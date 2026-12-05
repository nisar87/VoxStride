using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoxStride.Contracts;
using VoxStride.Providers;

namespace VoxStride.Desktop;

/// <summary>Speech engine choice. <c>WindowsOnline</c> is kept only so older settings files still load; it means Auto
/// (Windows online dictation requires an MSIX-packaged app and can never work in this installer build).</summary>
public enum SpeechEngine { Auto, Windows, OpenAI, Gemini, WindowsOnline }

public enum TalkKeyMode { Toggle, Hold }

/// <summary>Non-secret user settings (JSON in %LocalAppData%\VoxStride). API keys live in Windows Credential Manager.</summary>
public sealed partial class AppSettings
{
    public bool FirstRunCompleted { get; set; }
    public bool PrivacyConsent { get; set; }
    public bool MicrophoneConsent { get; set; }
    public ProviderKind? ActiveProvider { get; set; }
    /// <summary>Backup provider used when the active one is unavailable before any action ran (needs its own key).</summary>
    public ProviderKind? FallbackProvider { get; set; }
    public Dictionary<ProviderKind, string> Models { get; set; } = new()
    {
        [ProviderKind.OpenAI] = ProviderFactory.DefaultModel(ProviderKind.OpenAI),
        [ProviderKind.Gemini] = ProviderFactory.DefaultModel(ProviderKind.Gemini),
    };
    public string SpeechCulture { get; set; } = "en-US";
    /// <summary>Auto = OpenAI/Gemini cloud speech when allowed and a key exists, else Windows offline speech.</summary>
    public SpeechEngine SpeechEngine { get; set; } = SpeechEngine.Auto;
    /// <summary>Explicit consent to send voice audio (only while giving an instruction) to the chosen speech service.</summary>
    public bool CloudSpeechConsent { get; set; }
    public bool NaturalVoice { get; set; } = true;
    public string CloudVoiceName { get; set; } = "marin";
    public double MicSensitivity { get; set; } = 3.0;
    /// <summary>Recording device name; null = Windows default microphone.</summary>
    public string? MicrophoneName { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>Off by default (audit F-06): an update is downloaded and checked, then installed only when the user clicks.</summary>
    public bool AutoInstallUpdates { get; set; }
    public DateTimeOffset LastUpdateCheck { get; set; }
    public string? Voice { get; set; }
    public int VoiceRate { get; set; } = 1;
    public bool SpeakResults { get; set; } = true;
    public bool AudioCues { get; set; } = true;
    public bool WakeWordEnabled { get; set; } = true;
    /// <summary>Release the microphone (stop wake-word listening) while Teams, Zoom or any other app is using it.</summary>
    public bool YieldMicToOtherApps { get; set; } = true;
    /// <summary>A sentence that is only "proceed", "execute", "go ahead" or "do it" finishes the instruction. On by default (owner feedback 0.7.4).</summary>
    public bool AllowPlainProceed { get; set; } = true;
    /// <summary>Finding 4 (master plan §10, unverified optional features off): opening the Microsoft Store at a search
    /// (apps_open_store, a hand-off: the user installs, VoxStride never does) stays off until it has been checked on a real
    /// PC (OV-STORE-1). Off by default.</summary>
    public bool EnableStoreHandoff { get; set; }

    // ---- Live companion (real-time conversation, owner decision 2026-11-28) ----
    /// <summary>Talk in real time with the on-screen companion (needs a Gemini key). On by default.</summary>
    public bool LiveMode { get; set; } = true;
    /// <summary>Start the conversation (microphone on) as soon as VoxStride starts.</summary>
    public bool LiveStartListening { get; set; } = true;
    /// <summary>Using speakers rather than a headset: VoxStride stops listening while it talks so it doesn't hear itself.</summary>
    public bool LiveUsingSpeakers { get; set; }
    /// <summary>Let the companion glance at the screen now and then and comment (needs "Looking at my screen: whenever it needs to").</summary>
    public bool LiveScreenComments { get; set; }
    /// <summary>Twitch co-host: read this channel's chat (anonymously) and react to viewers out loud.</summary>
    public bool TwitchCoHost { get; set; }
    public string? TwitchChannel { get; set; }

    /// <summary>P3 (owner correction 2026-12-02): the browser VoxStride's automation window starts in (edge, chrome, brave,
    /// vivaldi, opera). Null = Microsoft Edge. Naming a browser in a request switches it for that session only.</summary>
    public string? PreferredBrowser { get; set; }
    public int LiveScreenCommentSeconds { get; set; } = 90;
    /// <summary>End the live conversation after this many minutes with no words from the user (0 = never). Saves Gemini usage (audit F-13).</summary>
    public int LiveIdleMinutes { get; set; } = 20;
    public bool CompanionVisible { get; set; } = true;
    /// <summary>Where the companion was last placed (null: bottom-right of the screen).</summary>
    public double? CompanionLeft { get; set; }
    public double? CompanionTop { get; set; }
    /// <summary>Where the main window (Control Center) was, so it opens on the same screen after a restart or an update
    /// (owner report 2026-12-05: it always came back on the primary screen). Null = centred on the primary screen.</summary>
    public double? MainLeft { get; set; }
    public double? MainTop { get; set; }
    public double? MainWidth { get; set; }
    public double? MainHeight { get; set; }
    public bool MainMaximized { get; set; }
    public double CompanionScale { get; set; } = 1.0;
    public string? UserName { get; set; }
    /// <summary>Which of VoxStride's characters is shown (see CompanionCharacters).</summary>
    public string CompanionCharacter { get; set; } = "nova";
    /// <summary>The user's own picture, copied into VoxStride's folder, shown instead of a drawn character.</summary>
    public string? CompanionImagePath { get; set; }
    public string? CompanionPersonality { get; set; }
    public int InactivityReminderSeconds { get; set; } = 30;
    public int InactivityDiscardSeconds { get; set; } = 120;
    public bool RetainTranscripts { get; set; }
    public bool LaunchAtLogon { get; set; }
    public long MaxTokensPerRun { get; set; } = 200_000;
    public long DailyTokenBudget { get; set; } = 2_000_000;
    public int MaxSteps { get; set; } = 30;
    public int MaxRunSeconds { get; set; } = 180;
    public bool ShowOverlay { get; set; } = true;
    /// <summary>Talk key: Toggle = press to start, press again to finish; Hold = hold Ctrl+Alt+V while speaking, release to run (a quick tap still toggles).</summary>
    public TalkKeyMode TalkKey { get; set; } = TalkKeyMode.Toggle;
    /// <summary>Opt-in natural mode: a pause ends the turn, but such turns may only read and answer (changes still need "VoxStride, execute").</summary>
    public bool NaturalMode { get; set; }
    public double NaturalPauseSeconds { get; set; } = 1.5;
    /// <summary>When the VoxStride extension is connected, act in the user's own Chrome/Edge instead of VoxStride's browser window.</summary>
    public bool UseMyBrowser { get; set; } = true;
    /// <summary>Apps VoxStride must never open or control (names or exe names).</summary>
    public List<string> BlockedApps { get; set; } = [];
    /// <summary>Websites VoxStride must never visit (domains; subdomains included).</summary>
    public List<string> BlockedSites { get; set; } = [];
    /// <summary>Window screenshots for the vision fallback: ask each time (default) or never.</summary>
    public VoxStride.Core.Policy.ScreenCapturePolicy ScreenCapture { get; set; } = VoxStride.Core.Policy.ScreenCapturePolicy.AskEachTime;
    /// <summary>Extra folders (absolute paths) the file tools may use, in addition to the default known folders.</summary>
    public List<string> AllowedFolders { get; set; } = [];
    /// <summary>Default known folders the user switched off (e.g. "Pictures").</summary>
    public List<string> DisabledKnownFolders { get; set; } = [];
    /// <summary>Include what the user says and VoxStride's replies in the local diagnostics log (never audio, never keys).</summary>
    public bool LogConversationText { get; set; }
    /// <summary>Register the Ctrl+Alt global shortcuts. Ctrl+Alt is AltGr on many keyboards, so users can turn them off (audit F-19).</summary>
    public bool GlobalShortcuts { get; set; } = true;
    /// <summary>Visual theme: aurora (default), pearl, obsidian or system.</summary>
    public string Theme { get; set; } = "signature-dark";
    /// <summary>Signature UI (2026-12): the interface accents follow the selected character (off = the theme's own accents).</summary>
    public bool CharacterAccents { get; set; } = true;
    /// <summary>Signature UI: the left navigation shows icons only.</summary>
    public bool NavCollapsed { get; set; }
    /// <summary>Set once the Signature theme has been introduced; an existing install moves to it once, later choices stay.</summary>
    public bool SignatureUiIntroduced { get; set; }
    /// <summary>Less movement: no idle gestures, smaller motions, no floating effects (accessibility).</summary>
    public bool ReducedMotion { get; set; }
    /// <summary>U10: keep the companion above other windows (default on, as before). Off lets other windows cover it.</summary>
    public bool CompanionAlwaysOnTop { get; set; } = true;
    /// <summary>U10 privacy (owner decision 2026-12-01): the live-audio consent version the user agreed to (0 = never).
    /// Live mode sends microphone audio to Google Gemini only when this is current (<see cref="VoxStride.Core.Ux.LivePrivacy"/>).
    /// Settings files from before this existed read as 0, so upgraded installs are asked once; nothing streams silently.</summary>
    public int LiveAudioConsentVersion { get; set; }
    /// <summary>U10: the user was asked (and may have declined); automatic starts then don't ask again, a click does.</summary>
    public bool LiveAudioConsentAsked { get; set; }
    /// <summary>Which service live conversation uses: "auto" (Gemini whenever its key is saved, as before; OpenAI when only an
    /// OpenAI key is saved), "gemini" or "openai" (owner request 2026-12-05).</summary>
    public string LiveProvider { get; set; } = "auto";
    /// <summary>The separate live-audio consent for OpenAI (0 = never). Consent for Google Gemini never covers OpenAI.</summary>
    public int LiveAudioConsentVersionOpenAI { get; set; }
    /// <summary>The user was asked for the OpenAI live-audio consent (and may have declined).</summary>
    public bool LiveAudioConsentAskedOpenAI { get; set; }

    /// <summary>The live-audio consent version the user accepted for this service.</summary>
    public int LiveConsentVersionFor(VoxStride.Core.Ux.LiveService service) => service == VoxStride.Core.Ux.LiveService.OpenAI ? LiveAudioConsentVersionOpenAI : LiveAudioConsentVersion;
    public bool LiveConsentAskedFor(VoxStride.Core.Ux.LiveService service) => service == VoxStride.Core.Ux.LiveService.OpenAI ? LiveAudioConsentAskedOpenAI : LiveAudioConsentAsked;
    /// <summary>Records the answer for this service only.</summary>
    public void SetLiveConsent(VoxStride.Core.Ux.LiveService service, bool yes)
    {
        if (service == VoxStride.Core.Ux.LiveService.OpenAI) { LiveAudioConsentAskedOpenAI = true; LiveAudioConsentVersionOpenAI = yes ? VoxStride.Core.Ux.LivePrivacy.OpenAIConsentVersion : 0; }
        else { LiveAudioConsentAsked = true; LiveAudioConsentVersion = yes ? VoxStride.Core.Ux.LivePrivacy.ConsentVersion : 0; }
    }
    /// <summary>U10: show task titles (the user's own words) on the always-on-top companion. Off by default: the companion
    /// can be visible in screen shares and streams, so it says "A background task" unless the user opts in.</summary>
    public bool CompanionShowsTaskTitles { get; set; }
    // EffectiveReducedMotion (reads Windows' animation setting) lives in AppSettings.Windows.cs, so this file stays free of
    // WPF and the settings format is tested on every platform (P7 upgrade test).
    /// <summary>How much the character moves (0.5 calm … 1.3 lively).</summary>
    public double AnimationIntensity { get; set; } = 1.0;
    /// <summary>Character rendering: "classic" (2D vector, lightest), "cinematic" (real-time 3D where the character has a 3D model)
    /// or "auto" (3D only when a 3D character is production quality — none is yet, P6 2026-12-02 — otherwise classic). Classic stays the default.</summary>
    public string CharacterMode { get; set; } = "classic";
    /// <summary>The user's own 3D character (a validated .vrm copied into VoxStride's folder), used in Cinematic mode instead of the built-in one.</summary>
    public string? CustomModelPath { get; set; }
    /// <summary>3D quality: "auto", "economy" (no anti-aliasing, lower resolution, 20 fps), "balanced" (4× AA, 30 fps) or "high" (4× AA, sharper, 60 fps while active).</summary>
    public string CinematicQuality { get; set; } = "auto";
    public string? CustomModelName { get; set; }
    /// <summary>Interactive 3D (CharacterMode "interactive"): the chosen character id from the Interactive 3D gallery (null = none chosen yet).</summary>
    public string? InteractiveCharacter { get; set; }
    /// <summary>The user's own voice choice per character ("3d:nova-celestia", "classic:zara" → voice), kept across restarts and switches.</summary>
    public Dictionary<string, string> CharacterVoices { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Conversation Style per character with a persona ("scarlett-velvet" → "Bold"), kept across restarts.</summary>
    public Dictionary<string, string> CharacterStyles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Characters whose affectionate names the user turned off (the rest of the personality stays).</summary>
    public List<string> CharacterNicknamesOff { get; set; } = [];
    /// <summary>Interactive 3D on the desktop: character height (DIP), wandering (0 = never … 1 = lively), stationary, interactive behaviour, home (physical px).</summary>
    public double InteractiveSize { get; set; } = 300;
    public double InteractiveMoveFrequency { get; set; } = 0.4;
    /// <summary>"Pause movement" (right-click menu): stays where it is; the movement level is kept for when it resumes.</summary>
    public bool InteractiveStationary { get; set; }
    /// <summary>Movement level: "stationary", "relaxed", "active" (default) or "energetic". "scripted" = QA demos (no spontaneous moves).</summary>
    public string InteractiveMovementLevel { get; set; } = "active";
    /// <summary>False = "Disable idle animations": an almost still character (blinking, lip-sync and expressions stay).</summary>
    public bool InteractiveIdleAnimations { get; set; } = true;
    public bool InteractiveBehaviour { get; set; } = true;
    public double? InteractiveHomeX { get; set; }
    /// <summary>Colour customisation for 3D characters ("#RRGGBB", null = the character's own colours).</summary>
    public string? HairTint { get; set; }
    public string? EyeTint { get; set; }
    public string? OutfitTint { get; set; }
    /// <summary>Companion transparency when idle (0.6 … 1).</summary>
    public double CompanionOpacity { get; set; } = 1.0;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, Converters = { new JsonStringEnumConverter() } };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride");
    public static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = Parse(File.ReadAllText(FilePath), out var dropped);
                if (dropped.Count > 0) Log.Warn("app", "settings: these saved values couldn't be read and were reset to their defaults (everything else kept): " + string.Join(", ", dropped));
                loaded._saved = loaded.Snapshot();
                return loaded;
            }
        }
        catch (Exception ex) { Log.Warn("app", "settings file unreadable; using defaults", ex); /* corrupt settings: fall back to safe defaults */ }
        var fresh = new AppSettings();
        fresh._saved = fresh.Snapshot();
        return fresh;
    }

    /// <summary>
    /// Reads a saved settings file, including one written by an older version, and applies the upgrade steps.
    /// P7 (upgrade 0.15 → 0.16, 2026-12-04): before, one value that no longer fitted (a removed choice, a changed type)
    /// made the whole file fail and EVERY setting fell back to its default on upgrade. Now only that value is dropped
    /// (named in <paramref name="dropped"/>) and the rest are kept. A file that isn't JSON at all still throws.
    /// </summary>
    public static AppSettings Parse(string json, out IReadOnlyList<string> dropped)
    {
        var text = WithoutRemovedProviders(json);
        var bad = new List<string>();
        AppSettings? loaded = null;
        for (var attempt = 0; loaded is null; attempt++)
        {
            try { loaded = JsonSerializer.Deserialize<AppSettings>(text, Json) ?? new AppSettings(); }
            catch (JsonException ex) when (attempt < 40 && TopLevelName(ex.Path) is { } name
                                           && System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject o && o.Remove(name))
            {
                bad.Add(name);
                text = o.ToJsonString();
            }
        }
        if (loaded.SpeechEngine == SpeechEngine.WindowsOnline) loaded.SpeechEngine = SpeechEngine.Auto;
        if (loaded.CharacterMode != "interactive") loaded.CharacterMode = "classic";   // only Classic and Interactive 3D are offered now
        // Signature UI (owner request 2026-12-04): an existing install switches to the new theme once; afterwards
        // whatever the user picks in Settings › Appearance stays (high contrast and "Follow Windows" are kept)
        if (!loaded.SignatureUiIntroduced) { if (loaded.Theme is "aurora" or "pearl" or "obsidian") loaded.Theme = "signature-dark"; loaded.SignatureUiIntroduced = true; }
        dropped = bad;
        return loaded;
    }

    /// <summary>"$.SpeechEngine", "$.Models.X" or "$['Theme']" → the top-level setting's name.</summary>
    private static string? TopLevelName(string? path)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith("$", StringComparison.Ordinal) || path.Length < 3) return null;
        var rest = path[1..];
        if (rest.StartsWith(".", StringComparison.Ordinal)) { var n = rest[1..].Split('.', '[')[0]; return n.Length > 0 ? n : null; }
        if (rest.StartsWith("['", StringComparison.Ordinal) && rest.IndexOf("']", StringComparison.Ordinal) is var end and > 2) return rest[2..end];
        return null;
    }

    /// <summary>
    /// The Claude provider was removed (owner request 2026-12-04). A settings file that still names it would no longer
    /// load (and every setting would fall back to defaults), so its entries are dropped first: the active or fallback
    /// provider "Claude" becomes none, and its model entry goes. Everything else is kept exactly.
    /// </summary>
    public static string WithoutRemovedProviders(string json)
    {
        if (!json.Contains("\"Claude\"", StringComparison.Ordinal)) return json;
        if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject o) return json;
        foreach (var k in new[] { nameof(ActiveProvider), nameof(FallbackProvider) })
            if (o[k] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var p) && p == "Claude") o[k] = null;
        if (o[nameof(Models)] is System.Text.Json.Nodes.JsonObject m) m.Remove("Claude");
        Log.Info("app", "settings: the removed Claude provider was dropped from the saved settings");
        return o.ToJsonString();
    }

    private Dictionary<string, string> _saved = new();

    /// <summary>Every setting as text (settings hold no secrets; keys live in Windows Credential Manager).</summary>
    public Dictionary<string, string> Snapshot()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in JsonSerializer.SerializeToNode(this, Json)!.AsObject())
            d[k] = k is nameof(UserName) or nameof(CompanionPersonality) or nameof(CompanionImagePath) or nameof(CustomModelPath) or nameof(CustomModelName) ? (v is null ? "null" : "(set, not logged)") : v?.ToJsonString() ?? "null"; // personal text stays out of the log
        return d;
    }

    public void Save()
    {
        var now = Snapshot();
        var changes = new List<string>();
        foreach (var (k, v) in now)
            if (k != nameof(LastUpdateCheck) && (!_saved.TryGetValue(k, out var old) || old != v)) changes.Add($"{k}: {(_saved.TryGetValue(k, out var o) ? o : "unset")} -> {v}");
        if (changes.Count > 0) Log.Info("app", "settings changed: " + string.Join("; ", changes));
        _saved = now;
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
