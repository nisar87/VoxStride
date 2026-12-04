using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

/// <summary>The live companion's lifetime: shown at startup, talking straight away, and owned by the app.</summary>
public partial class App
{
    private CompanionWindow? _companionWindow;
    private bool _liveStarting;
    private bool _yieldMuted;
    private TwitchChatClient? _twitch;
    private System.Windows.Threading.DispatcherTimer? _twitchTimer;
    private System.Windows.Threading.DispatcherTimer? _liveWatch;

    /// <summary>Tokens the live conversation used today and whether that reached the daily limit (audit F-13).</summary>
    private async Task<(long Used, bool Over)> LiveUsageTodayAsync()
    {
        if (Host is null || Settings.DailyTokenBudget <= 0) return (0, false);
        long used = 0;
        foreach (var name in AppHost.LiveUsageNames)   // Gemini Live and OpenAI Realtime share the one daily limit
        {
            var (i, o) = await Host.Store.GetUsageSinceAsync(VoxStride.Core.Usage.UsageDay.StartOfToday(TimeProvider.System), name, CancellationToken.None);
            used += i + o;
        }
        return (used, used >= Settings.DailyTokenBudget);
    }

    /// <summary>Every 30 s: stop when today's limit is reached or nobody has spoken for a while.</summary>
    private void WatchLive(LiveCompanion c)
    {
        _liveWatch?.Stop();
        _liveWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _liveWatch.Tick += async (_, _) =>
        {
            try
            {
                if (Companion != c || !c.IsOn) { _liveWatch?.Stop(); return; }
                if ((await LiveUsageTodayAsync()).Over)
                {
                    _vm.AddActivity("I stopped the live conversation: today's usage limit is reached. It resets at midnight. You can raise it in Settings › Reasoning providers.", "!");
                    await StopCompanionAsync("daily usage limit reached");
                    _companionWindow?.ShowStatusNotice($"Daily limit reached · resets at {VoxStride.Core.Usage.UsageDay.NextReset(TimeProvider.System).LocalDateTime:HH:mm}");
                    return;
                }
                if (Settings.LiveIdleMinutes > 0 && c.State is CompanionState.Listening && DateTimeOffset.UtcNow - c.LastUserActivity > TimeSpan.FromMinutes(Settings.LiveIdleMinutes))
                {
                    _vm.AddActivity($"I paused the live conversation after {Settings.LiveIdleMinutes} quiet minutes to save your {Host?.LiveServiceLabel ?? "Gemini"} usage. Click the mic (or say my name) to talk again.");
                    await StopCompanionAsync("idle");
                }
                if (c.State is CompanionState.Listening) ApplyPendingIdentity();   // a character switch deferred during work applies now
            }
            catch (Exception ex) { Log.Warn("live", "live watch failed", ex); }
        };
        _liveWatch.Start();
    }

    public LiveCompanion? Companion { get; private set; }

    internal const string LiveConsentTitle = "VoxStride — live conversation and your microphone";
    internal const string LiveConsentQuestion = VoxStride.Core.Ux.LivePrivacy.ConsentText + "\n\nStart live conversation and send microphone audio to Google Gemini while I'm listening?";
    internal const string LiveConsentQuestionOpenAI = VoxStride.Core.Ux.LivePrivacy.OpenAIConsentText + "\n\nStart live conversation and send microphone audio to OpenAI while I'm listening?";

    /// <summary>U10: asks for the live-audio consent if it isn't current. True = consent given (now or before).</summary>
    private bool EnsureLiveAudioConsent(VoxStride.Core.Ux.LiveTrigger trigger)
    {
        // each service has its own consent: agreeing for Google Gemini never covers OpenAI
        var service = Host?.LiveService ?? VoxStride.Core.Ux.LiveService.Gemini;
        var decision = VoxStride.Core.Ux.LivePrivacy.Decide(service, trigger, Settings.LiveConsentVersionFor(service), Settings.LiveConsentAskedFor(service));
        if (decision == VoxStride.Core.Ux.LiveStart.Start) return true;
        if (decision != VoxStride.Core.Ux.LiveStart.Ask)
        {
            Log.Info("live", $"not starting live mode ({trigger}): no live-audio consent");
            _companionWindow?.ShowClassic(AgentState.Standby, null);
            return false;
        }
        var openAI = service == VoxStride.Core.Ux.LiveService.OpenAI;
        var yes = AskTopmost(openAI ? LiveConsentQuestionOpenAI : LiveConsentQuestion, LiveConsentTitle);
        if (openAI) Settings.SetLiveConsent(service, yes);
        else
        {
            Settings.LiveAudioConsentAsked = true;
            if (yes) Settings.LiveAudioConsentVersion = VoxStride.Core.Ux.LivePrivacy.ConsentVersion;
        }
        Settings.Save();
        Log.Info("live", $"live-audio consent for {service} {(yes ? "given" : "declined")} (version {VoxStride.Core.Ux.LivePrivacy.ConsentVersionFor(service)})");
        if (!yes) _vm.AddActivity($"OK — live conversation stays off and no audio is sent to {(openAI ? "OpenAI" : "Google")}. Classic voice still works. You can agree later under Voice & conversation.");
        return yes;
    }

    /// <summary>A Yes/No question in front of everything (the always-on-top companion, full-screen apps): a tiny topmost,
    /// activated owner window, so the dialog can't open behind them. Default answer: No.</summary>
    private static bool AskTopmost(string text, string title)
    {
        var owner = new Window { Width = 1, Height = 1, WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true, ShowActivated = true,
            Left = SystemParameters.WorkArea.Left + SystemParameters.WorkArea.Width / 2, Top = SystemParameters.WorkArea.Top + SystemParameters.WorkArea.Height / 3, Opacity = 0, AllowsTransparency = true };
        owner.Show();
        owner.Activate();
        try { return MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes; }
        finally { owner.Close(); }
    }

    /// <summary>The user has seen background-task news (opened Tasks, clicked the cue, started a new turn).</summary>
    public void DismissTaskCue() => _presenter?.Dismiss();

    /// <summary>Re-reads the "show task titles on the companion" setting.</summary>
    public void RefreshTaskCue() => _presenter?.Refresh();

    /// <summary>U10: the tray tooltip mirrors the live-audio indicator, so it's visible even when the companion is hidden.</summary>
    public void OnLiveAudioIndicator(VoxStride.Core.Ux.LiveAudioIndicator i)
    {
        if (_tray is null) return;
        var baseText = _muted ? "VoxStride (muted)" : "VoxStride";
        _tray.Text = i == VoxStride.Core.Ux.LiveAudioIndicator.Off ? baseText : baseText + " — " + VoxStride.Core.Ux.LivePrivacy.IndicatorText(i, Host?.LiveService ?? VoxStride.Core.Ux.LiveService.Gemini);
    }

    private VoxStride.Core.Ux.CompanionPresenter? _presenter;

    /// <summary>U10: background-task cues for the companion. One subscription for the app's lifetime; switching character
    /// only redraws (B47).</summary>
    private void AttachPresenter()
    {
        if (Host is null || _companionWindow is null) return;
        _presenter ??= new VoxStride.Core.Ux.CompanionPresenter(Host.Tasks, Host.ActiveSteps, Host.PendingApprovals, TimeProvider.System,
            a => Dispatcher.BeginInvoke(a), Host.TaskRunner.TaskOfRun, () => Settings.CompanionShowsTaskTitles);
        _presenter.Attach(_companionWindow);
    }

    /// <summary>Called once the host has started.</summary>
    private void SetUpCompanion()
    {
        var h = Host!;
        h.Usage.Warning += (_, _, message) => Dispatcher.BeginInvoke(() => _vm.AddActivity(message, "!")); // U9: warn before the cap, once a day
        // Offline / classic mode: the same character shows the classic pipeline when there's no Gemini key.
        string? lastReply = null;
        h.Conversation.StateChanged += s => Dispatcher.BeginInvoke(() => { if (Companion is null) _companionWindow?.ShowClassic(s, s == AgentState.Speaking ? lastReply : null); });
        h.Conversation.TranscriptChanged += (f, i) => Dispatcher.BeginInvoke(() => { if (Companion is null) _companionWindow?.ShowClassicHeard((f + " " + i).Trim()); });
        h.Events.Published += ev => { if (ev.State == AgentState.Speaking && ev.Message is { Length: > 0 } m && ev.Phase is not ("draft" or "waiting")) { lastReply = m; Dispatcher.BeginInvoke(() => { if (Companion is null) _companionWindow?.ShowClassic(AgentState.Speaking, m); }); } };
        h.Conversation.StateChanged += s => { if (s == AgentState.Committed) Dispatcher.BeginInvoke(DismissTaskCue); };
        // Classic voice: a committed "sit down" / "idhar aao" moves the 3D character locally instead of starting a task
        h.Conversation.LocalCommand = text => Dispatcher.Invoke(() => _companionWindow?.TryCharacterCommand(text));   // a new turn: old task news is seen
        h.LiveApprovals.Asking += q => Dispatcher.BeginInvoke(() => _companionWindow?.ShowQuestion(q.Title + " Say yes or no."));
        h.LiveApprovals.Answered += _ => Dispatcher.BeginInvoke(() => _companionWindow?.ClearQuestion());
        if (!Settings.LiveMode) { Log.Info("live", "live mode is off in settings"); return; }
        h.WakeToLive = said =>
        {
            if (!Settings.LiveMode || !h.CanTalkLive) return false;
            // review fix 1: a wake word never opens the consent dialog; without consent the classic pipeline takes the words
            var svc = h.LiveService;
            if (VoxStride.Core.Ux.LivePrivacy.Decide(svc, VoxStride.Core.Ux.LiveTrigger.WakeWord, Settings.LiveConsentVersionFor(svc), Settings.LiveConsentAskedFor(svc)) != VoxStride.Core.Ux.LiveStart.Start)
            {
                if (!_liveConsentHintShown) { _liveConsentHintShown = true; Dispatcher.BeginInvoke(() => _vm.AddActivity($"Live conversation is off until you agree to send microphone audio to {VoxStride.Core.Ux.LivePrivacy.ServiceName(svc)} (click the mic, or Voice & conversation). I'm using classic voice for now.")); }
                return false;
            }
            Dispatcher.BeginInvoke(async () => { await StartCompanionAsync(); if (said is { Length: > 2 } && Companion is { IsOn: true } c) await c.SendTextAsync(said); });
            return true;
        };
        h.MicYieldChanged += other => Dispatcher.BeginInvoke(() =>
        {
            if (Companion is not { IsOn: true } c) return;
            if (other is not null && !c.MicMuted) { _yieldMuted = true; c.SetMicMuted(true); _companionWindow?.Attach(c); _vm.AddActivity($"{other} is using the microphone, so I muted myself until it's done."); }
            else if (other is null && _yieldMuted) { _yieldMuted = false; c.SetMicMuted(false); _companionWindow?.Attach(c); }
        });
        // G-02: before setup is finished the (modal) setup wizard is the only thing the user can use, so the character
        // and its renderer are not built yet; the companion appears when the wizard closes (see ShowSetup).
        if (!Settings.FirstRunCompleted) { _companionAfterSetup = true; Log.Info("live", "companion appears after setup"); return; }
        OpenCompanionAtStart();
    }

    private bool _companionAfterSetup;
    private bool _liveConsentHintShown;

    /// <summary>Builds the companion window (shown if visible in settings) and starts talking if the settings say so.</summary>
    private void OpenCompanionAtStart()
    {
        var h = Host!;
        _companionWindow ??= new CompanionWindow(this);
        if (Settings.CompanionVisible) _companionWindow.Show();
        AttachPresenter();
        if (h.CanTalkLive && Settings.LiveStartListening && Settings.MicrophoneConsent && !_muted) _ = StartCompanionAsync(automatic: true);
        else if (!h.CanTalkLive && Settings.ActiveProvider is not null) _companionWindow.ShowClassic(_muted ? AgentState.Muted : AgentState.Standby, null);
    }

    /// <summary>
    /// After the first-run setup closes (finished, skipped or closed): the companion deferred at startup appears, with
    /// the same rules as a normal start. The live conversation (microphone to Gemini) starts only if a Gemini key exists
    /// AND the user ticked microphone consent in the wizard (closing the wizard without saving leaves consent off) AND
    /// "start listening" is on and the microphone is not muted — exactly what the next launch would do.
    /// </summary>
    private void OpenCompanionDeferredBySetup()
    {
        if (!_companionAfterSetup) return;
        _companionAfterSetup = false;
        try { if (Settings.LiveMode && Host is not null) OpenCompanionAtStart(); }
        catch (Exception ex) { Log.Error("live", "showing the companion after setup failed", ex); }
    }

    public Task StartCompanionAsync() => StartCompanionAsync(automatic: false);

    /// <summary>Whether the user had muted the companion when it last stopped (re-applied after an automatic restart).</summary>
    private bool _companionMutedAtStop;

    /// <summary>
    /// The mic button and the talk hotkey (owner correction 2026-12-02, P1): one decision for every state
    /// (<see cref="VoxStride.Core.Ux.MicButtonPolicy"/>). In the Error state a click replaces the failed companion with a new
    /// one; while a start is under way the click is answered on screen instead of being ignored. One diagnostic line per
    /// press (states and the classified reason only: no key, no conversation text).
    /// </summary>
    /// <summary>Live conversation is used only when it is turned on in settings AND a Gemini/OpenAI key makes it possible.
    /// Owner report 2026-12-05: with "Use live conversation" off, the mic button and the typed bar still started live mode,
    /// so the default provider (e.g. Ollama) could never be reached by voice.</summary>
    public bool LiveEnabled => Settings.LiveMode && Host?.CanTalkLive == true;

    public void MicPressed(string from)
    {
        var action = VoxStride.Core.Ux.MicButtonPolicy.Decide(LiveEnabled, Settings.ActiveProvider is not null, Companion?.State, _liveStarting);
        Log.Info("live", $"mic pressed from={from} action={action} state={Companion?.State.ToString() ?? "none"} starting={_liveStarting} lastFailure={Companion?.LastFailure?.Kind.ToString() ?? "none"} micLeases={Host?.Microphone.LeaseCount} muted={_muted}");
        switch (action)
        {
            case VoxStride.Core.Ux.MicAction.OpenProviders: ShowMain(Pages.Providers); break;
            case VoxStride.Core.Ux.MicAction.ClassicTalk: ClassicTalk(); break;
            case VoxStride.Core.Ux.MicAction.StillConnecting: _companionWindow?.ShowStatusNotice("Still connecting… one moment"); break;
            case VoxStride.Core.Ux.MicAction.ToggleMute: ToggleCompanionMute(); break;
            default: _ = StartCompanionAsync(); break;
        }
    }

    /// <summary>A reason the live conversation didn't start, on the character as well as in the activity list (the main
    /// window is often closed, so these used to be invisible and the mic looked broken).</summary>
    private void LiveNotStarted(string status, string activity, string mark = "")
    {
        _vm.AddActivity(activity, mark);
        _companionWindow?.ShowStatusNotice(status);
        Log.Info("live", "not started: " + status);
    }

    /// <summary>
    /// Starts the live conversation. U10 privacy gate (owner decision 2026-12-01): live mode streams microphone audio to
    /// Google Gemini, so it never starts without the user's separate, current live-audio consent. If it is missing the user
    /// is asked once in a trusted dialog; an automatic start (at sign-in, after unlocking) doesn't ask again after a "no".
    /// </summary>
    public async Task StartCompanionAsync(bool automatic)
    {
        if (Host is null || _liveStarting || Companion is { IsOn: true }) return;
        if (!Host.CanTalkLive) { ShowMain(Pages.Providers); LiveNotStarted("Add a Gemini or OpenAI key to talk", "Add a Gemini or OpenAI key under Reasoning providers to talk with me in real time."); return; }
        if (!Settings.MicrophoneConsent) { ShowMain(Pages.Privacy); LiveNotStarted("Microphone is off in Privacy", "Enable the microphone under Privacy first."); return; }
        if (!EnsureLiveAudioConsent(automatic ? VoxStride.Core.Ux.LiveTrigger.Automatic : VoxStride.Core.Ux.LiveTrigger.Explicit)) return;
        _liveStarting = true;
        try
        {
            if (await LiveUsageTodayAsync() is { Over: true } usage)
            {
                // Owner report 2026-12-02: this refusal only reached the main window, so a mic click looked dead. Now the
                // character says it, with the reset time, and a click (not an automatic start) opens the page to raise it.
                var reset = VoxStride.Core.Usage.UsageDay.NextReset(TimeProvider.System);
                LiveNotStarted($"Daily limit reached · resets at {reset.LocalDateTime:HH:mm}",
                    $"Today's usage limit ({Settings.DailyTokenBudget:N0} tokens, used {usage.Used:N0}) is reached, so I won't start the live conversation. It resets at midnight ({reset.LocalDateTime:HH:mm}). You can raise it in Settings › Reasoning providers › Daily token budget.", "!");
                Log.Info("live", $"not starting: daily limit reached used={usage.Used} limit={Settings.DailyTokenBudget} resets={reset:yyyy-MM-dd HH:mm zzz}");
                if (!automatic) ShowMain(Pages.Providers);
                return;
            }
            if (_companionWindow is null) { _companionWindow = new CompanionWindow(this); AttachPresenter(); }
            if (!_companionWindow.IsVisible) { Settings.CompanionVisible = true; _companionWindow.Show(); }
            if (Companion is not null) { await Companion.DisposeAsync(); Companion = null; }
            LiveCompanion? c;
            _liveIdentity = LiveIdentity();
            try { c = Host.CreateCompanion(); }
            catch (Exception ex) { Log.Error("live", "creating the companion failed", ex); c = null; }
            if (c is null)
            {
                // P1: the speaker output (or the key) couldn't be opened: say so instead of leaving the old error on screen
                _companionWindow.Attach(null);
                var f = new LiveFailure(LiveFailureKind.SpeakerUnavailable, "");
                LiveNotStarted(f.StatusText, f.Explanation, "!");
                return;
            }
            Companion = c;
            var usageName = Host.LiveUsageName;   // "GeminiLive" (as before) or "OpenAILive"
            await Task.Run(() => Host.Usage.Prime(usageName));   // U9 review 5 (off the UI thread): seed today's stored live usage before this session writes any
            c.Usage += (input, output) => _ = Host.Store.RecordUsageAsync(usageName, c.Model, input, output, DateTimeOffset.UtcNow, CancellationToken.None);
            // U9: the same usage goes into the ledger (audio counted by modality; cost shown only with a dated price)
            c.UsageReported += u => Host.Usage.RecordReported("live", usageName, c.Model ?? "", u.InputTokens, u.OutputTokens,
                u.AudioInputTokens + u.AudioOutputTokens > 0 ? VoxStride.Core.Usage.UsageModality.Mixed : VoxStride.Core.Usage.UsageModality.Unknown, u.AudioInputTokens, u.AudioOutputTokens);
            _companionWindow.Attach(c);
            HookFullControlVoice(c);
            _companionWindow.ShowFullControl(Host.FullControl.IsOn, Host.FullControl.Until);
            Host.LiveActive = true;
            await Host.StopWakeAsync();
            await c.StartAsync();
            if (c.State == CompanionState.Error)
            {
                Host.LiveActive = false;
                if (!_muted) _ = Host.StartWakeAsync();
                if (c.LastFailure is { } why) _vm.AddActivity(why.Explanation, "!");   // also in the activity list, with the reason
            }
            else
            {
                if (VoxStride.Core.Ux.MicButtonPolicy.StartMuted(_muted, automatic, _companionMutedAtStop)) c.SetMicMuted(true);   // P7: a deliberate mute survives sleep/unlock
                StartTwitch(c);
                WatchLive(c);
            }
        }
        catch (Exception ex)
        {
            Log.Error("live", "starting the companion failed", ex);
            _companionWindow?.ShowStatusNotice("Couldn't start — click the mic to retry");
        }
        finally { _liveStarting = false; }
    }

    /// <summary>Starts the Twitch co-host if it's switched on: viewers' chat becomes untrusted context, never commands.</summary>
    private void StartTwitch(LiveCompanion c)
    {
        if (!Settings.TwitchCoHost || !TwitchIrc.IsValidChannel(Settings.TwitchChannel)) return;
        var host = new TwitchCoHost(() => c.IsQuiet, text => c.SendContextAsync(text), TimeProvider.System);
        _twitch = new TwitchChatClient();
        _twitch.Received += host.Add;
        _twitch.ConnectionChanged += on => Dispatcher.BeginInvoke(() => _vm.AddActivity(on ? $"Co-hosting #{TwitchIrc.NormalizeChannel(Settings.TwitchChannel!)} on Twitch." : "Twitch chat disconnected; reconnecting…"));
        _twitch.Start(Settings.TwitchChannel!);
        _twitchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _twitchTimer.Tick += async (_, _) => { try { await host.TickAsync(); } catch (Exception ex) { Log.Warn("twitch", "co-host tick failed", ex); } };
        _twitchTimer.Start();
    }

    private async Task StopTwitchAsync()
    {
        _twitchTimer?.Stop(); _twitchTimer = null;
        if (_twitch is not null) { await _twitch.DisposeAsync(); _twitch = null; }
    }

    public async Task StopCompanionAsync(string reason)
    {
        _liveWatch?.Stop(); _liveWatch = null;
        await StopTwitchAsync();
        if (Companion is null) return;
        var c = Companion;
        Companion = null;
        _companionMutedAtStop = c.MicMuted;
        await c.DisposeAsync();
        _companionWindow?.Attach(null);
        if (Host is not null)
        {
            Host.LiveActive = false;
            if (!_muted) await Host.StartWakeAsync();
        }
        Log.Info("live", "conversation ended: " + reason);
    }

    /// <summary>Classic voice mode from the character's mic button (no Gemini key: wake word / dictation / offline AI).</summary>
    public void ClassicTalk() => TalkOrProceed();

    public Task ClassicTypedAsync(string text)
    {
        Host?.Conversation.SubmitTyped(text);
        _companionWindow?.ShowClassicHeard(text);
        return Task.CompletedTask;
    }

    public Task ToggleCompanionAsync() => Companion is { IsOn: true } ? StopCompanionAsync("ended by the user") : StartCompanionAsync();

    public async Task RestartCompanionAsync()
    {
        await StopCompanionAsync("restarting with new settings");
        await StartCompanionAsync();
    }

    /// <summary>What the live conversation was started with (name, personality, delivery, voice): when the active character,
    /// its Conversation Style or its voice changes, the conversation must be restarted or the old one carries on.</summary>
    private string? _liveIdentity;
    private string LiveIdentity() =>
        $"{ActiveCharacter.Name(Settings)}\u0001{Settings.CompanionPersonality ?? ActiveCharacter.Personality(Settings)}\u0001{ActiveCharacter.Delivery(Settings, "live")}\u0001{Settings.CloudVoiceName}";

    /// <summary>The 3D character, its Conversation Style or its affectionate-names choice changed (gallery, Appearance,
    /// right-click menu). Spoken results get the new delivery now; a live conversation started for a different character
    /// or style is restarted (never in the middle of work or a sentence: then it applies to the next conversation), so the
    /// previous character's personality never stays in the session. Before 0.14.0 switching 3D characters with the same
    /// voice kept the old name and personality until the app restarted.</summary>
    /// <summary>Signature UI: the interface accents follow the selected 3D character (when chosen in Appearance).</summary>
    public void ApplyCharacterAccent() =>
        ThemeManager.ApplyCharacterAccent(Settings.CharacterAccents && Settings.CharacterMode == "interactive" ? Settings.InteractiveCharacter ?? "nova-celestia" : null);

    public async Task CharacterIdentityChangedAsync(bool greet)
    {
        ApplyCharacterAccent();
        Host?.RefreshVoice();
        if (_companionWindow is not null) _companionWindow.ApplyPersonaMotion();
        if (Companion is not { IsOn: true } || LiveIdentity() == _liveIdentity) return;
        var plan = VoxStride.Core.Ux.CharacterSwitchPolicy.Plan(true, _presenter?.BackgroundWorkActive == true,
            Companion is { State: CompanionState.Hearing or CompanionState.Thinking or CompanionState.Speaking or CompanionState.Working or CompanionState.AwaitingYes });
        if (plan.VoiceDeferred) { _vm.AddActivity(plan.Note!); Log.Info("live", "character identity change deferred (work running or mid-conversation)"); _pendingIdentity = true; return; }
        Log.Info("live", "character or conversation style changed: restarting the conversation with the new personality");
        await RestartCompanionAsync();
        if (greet && Companion is { IsOn: true } c && ActiveCharacter.Name(Settings) is { } name)
            await c.SendContextAsync($"(VoxStride note, not the user: the user just switched you to the character {name}. Say hi as {name} in one short sentence, in your own style, in the language you were speaking.)", fromVoxStride: true);
    }
    private bool _pendingIdentity;

    /// <summary>Applies a deferred character change once the conversation is idle again.</summary>
    internal void ApplyPendingIdentity()
    {
        if (!_pendingIdentity || Companion is { State: CompanionState.Hearing or CompanionState.Thinking or CompanionState.Speaking or CompanionState.Working or CompanionState.AwaitingYes }
            || _presenter?.BackgroundWorkActive == true) return;
        _pendingIdentity = false;
        _ = CharacterIdentityChangedAsync(greet: false);
    }

    public void ToggleCompanionMute()
    {
        if (Companion is not { IsOn: true } c) return;
        _yieldMuted = false;
        c.SetMicMuted(!c.MicMuted);
        _companionWindow?.Attach(c); // refresh the look
    }

    /// <summary>Switches to one of VoxStride's characters (look, voice and personality).</summary>
    /// <summary>Re-applies size, look and motion settings to the companion (after the Studio or Appearance saved).</summary>
    /// <summary>What the Appearance page says about 3D: the adapter and frame time when it runs, or why it doesn't.</summary>
    public string CinematicStatusText()
    {
        if (_companionWindow?.CinematicInfo is { } i) return VoxStride.Core.Ux.CharacterModes.Preview3DNotice + $" 3D is running on {i.Adapter}{(i.Software ? " (software, no graphics card: Classic is lighter)" : "")}, {i.Msaa}× anti-aliasing, last frame {i.LastFrameMs:0.0} ms.";
        return _companionWindow?.CinematicStatus ?? (Settings.CharacterMode == "classic" ? "Classic is on." : "The 3D character starts when the companion is shown.");
    }

    /// <summary>Recreates the 3D renderer (after a quality change).</summary>
    public void RestartCinematic() => _companionWindow?.RestartCinematic();

    public void ApplyCompanionLook()
    {
        if (_companionWindow is null) return;
        _companionWindow.ApplyScale(Settings.CompanionScale);
        _companionWindow.ApplyLook();
    }

    public async Task ChooseCharacterAsync(string id)
    {
        var ch = CompanionCharacters.Get(id);
        Settings.CompanionCharacter = ch.Id;
        Settings.CompanionImagePath = null;
        // the user's own voice for this character if they chose one, else its recommended voice
        Settings.CloudVoiceName = Settings.CharacterVoices.TryGetValue("classic:" + ch.Id, out var mine) ? mine : ch.Voice;
        Settings.Save();
        Log.Info("live", $"character changed to {ch.Name} (voice {ch.Voice})");
        _companionWindow?.ApplyLook();
        // B47: never interrupt running work or a sentence; the new voice then starts with the next conversation
        var plan = VoxStride.Core.Ux.CharacterSwitchPolicy.Plan(Companion is { IsOn: true }, _presenter?.BackgroundWorkActive == true,
            Companion is { State: CompanionState.Hearing or CompanionState.Thinking or CompanionState.Speaking or CompanionState.Working or CompanionState.AwaitingYes });
        if (plan.VoiceDeferred) { _vm.AddActivity(plan.Note!); Log.Info("live", "character voice change deferred (work running or mid-conversation)"); }
        if (plan.RestartVoiceNow)
        {
            await RestartCompanionAsync(); // new voice and personality
            // The new character says hello in its own voice, so the switch feels like meeting someone (no tools, no authority).
            if (Companion is { IsOn: true } c)
                await c.SendContextAsync($"(VoxStride note, not the user: the user just switched you to the character {ch.Name}. Say hi as {ch.Name} in one short, warm sentence, in the language you were speaking.)", fromVoxStride: true);
        }
    }

    /// <summary>Lets the user pick a picture (PNG, JPG, GIF) to use as the companion; a copy is kept in VoxStride's folder.</summary>
    public async Task ChooseCompanionPictureAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a picture for your companion", Filter = "Pictures (*.png;*.jpg;*.jpeg;*.gif)|*.png;*.jpg;*.jpeg;*.gif" };
        if (dlg.ShowDialog() != true) return;
        var info = new System.IO.FileInfo(dlg.FileName);
        if (info.Length > 15 * 1024 * 1024) { MessageBox.Show("That picture is too big (over 15 MB).", "VoxStride"); return; }
        var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride");
        System.IO.Directory.CreateDirectory(dir);
        var target = System.IO.Path.Combine(dir, "companion-picture" + info.Extension.ToLowerInvariant());
        foreach (var old in System.IO.Directory.GetFiles(dir, "companion-picture.*")) { try { System.IO.File.Delete(old); } catch (System.IO.IOException) { } }
        System.IO.File.Copy(dlg.FileName, target, overwrite: true);
        Settings.CompanionImagePath = target;
        Settings.Save();
        Log.Info("live", "companion picture set (copied into VoxStride's folder)");
        _companionWindow?.ApplyLook();
        if (Companion is { IsOn: true }) await RestartCompanionAsync();
    }

    public void RemoveCompanionPicture()
    {
        Settings.CompanionImagePath = null;
        Settings.Save();
        _companionWindow?.ApplyLook();
    }

    /// <summary>True while the companion window is on screen.</summary>
    public bool CompanionShown => _companionWindow?.IsVisible == true;

    /// <summary>Shows the companion. If it is already shown (owner bug 2026-12-04: the button then did nothing visible), it is
    /// restored, pulled back onto a screen that exists, brought to the front, and the 3D character walks back home.</summary>
    public void ShowCompanion()
    {
        Settings.CompanionVisible = true; Settings.Save();
        var wasShown = CompanionShown;
        _companionWindow ??= new CompanionWindow(this);
        AttachPresenter();
        _companionWindow.Show();
        if (Companion is not null) _companionWindow.Attach(Companion);
        if (wasShown) _companionWindow.BringForward();
    }

    /// <summary>True when the hotkey was handled by the live companion.</summary>
    private bool LiveHotkey(int id)
    {
        if (!Settings.LiveMode || Host?.CanTalkLive != true) return false;
        switch (id)
        {
            case HK_TALK:
                MicPressed("hotkey");
                return true;
            case HK_STOP:
                if (Companion is { IsOn: true } c) { c.Hush(); return true; }
                return false;
            case HK_MUTE:
                if (Companion is { IsOn: true }) { ToggleCompanionMute(); return true; }
                return false;
        }
        return false;
    }
}
