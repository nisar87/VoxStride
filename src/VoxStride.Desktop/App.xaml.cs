using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using VoxStride.Contracts;

namespace VoxStride.Desktop;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private TrayIcon? _tray;
    private HwndSource? _hotkeySink;
    private OverlayWindow? _overlay;
    private MainWindow? _main;
    private MainWindow ControlCenter => _main ??= new MainWindow(this, _vm);
    private readonly AssistantViewModel _vm = new();
    private DispatcherTimer? _elapsedTimer;
    private bool _muted;
    private bool _resumeLiveAfterUnlock;
    private readonly UpdateService _updates = new();
    private DispatcherTimer? _updateTimer;
    public Core.Updates.UpdateInfo? AvailableUpdate { get; private set; }
    /// <summary>Human-readable update progress shown next to the update button (null when idle).</summary>
    public string? UpdateProgress { get; private set; }
    public event Action? UpdateStateChanged;

    public AppHost? Host { get; private set; }
    public AppSettings Settings { get; private set; } = new();
    public bool IsExiting { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Started by Chrome/Edge as the VoxStride extension's native messaging host: relay only, no UI, no single-instance lock.
        if (e.Args.FirstOrDefault(a => a.StartsWith("chrome-extension://", StringComparison.Ordinal)) is { } caller)
        {
            DiagnosticsLog.Start(includeContent: false);
            Log.Info("http", "native host relay started for " + caller);
            var code = await VoxStride.Core.Tools.NativeHostRelay.RunAsync(caller, Console.OpenStandardInput(), Console.OpenStandardOutput());
            Log.Info("http", "native host relay stopped");
            DiagnosticsLog.Flush(TimeSpan.FromSeconds(1));
            Shutdown(code);
            return;
        }
        if (e.Args.Contains("--companion-selftest"))
        {
            var code = await RunCompanionSelfTestAsync(e.Args);
            Shutdown(code);
            return;
        }
        if (e.Args.Contains("--interactive-demo"))
        {
            var code = await RunInteractiveDemoAsync(e.Args);
            Shutdown(code);
            return;
        }
        if (e.Args.Contains("--companion-demo"))
        {
            var code = await RunCompanionDemoAsync(e.Args);
            Shutdown(code);
            return;
        }
        if (e.Args.Contains("--ui-check"))
        {
            var code = await RunUiCheckAsync(e.Args);   // U10 accessibility/DPI check (Windows CI)
            Shutdown(code);
            return;
        }
        if (e.Args.Contains("--smoke-test"))
        {
            var code = await SmokeTest.RunAsync(e.Args);
            Shutdown(code);
            return;
        }

        DiagnosticsLog.Start(includeContent: true);
        WireCrashHandlers();
        _singleInstance = new Mutex(true, @"Local\VoxStride.SingleInstance", out var first);
        if (!first)
        {
            // Another instance is running: it will surface itself via its tray icon.
            Log.Info("app", "another VoxStride is already running; this instance exits");
            DiagnosticsLog.Flush(TimeSpan.FromSeconds(1));
            Shutdown(0);
            return;
        }

        var startup = System.Diagnostics.Stopwatch.StartNew();
        Settings = AppSettings.Load();
        Log.IncludeContent = Settings.LogConversationText;
        ThemeManager.Apply(Settings.Theme);
        ApplyCharacterAccent();
        Log.Info("app", $"===== VoxStride {UpdateService.CurrentVersion.ToString(3)} starting (log session {DiagnosticsLog.SessionId}) args=[{string.Join(" ", e.Args)}] conversationText={(Settings.LogConversationText ? "on" : "off")} =====");
        var approvals = new WpfApproval(Dispatcher, async (op, scope) =>
        {
            await Host!.Store.AddRuleAsync(op, scope, CancellationToken.None);
            await Host.Rules.RefreshAsync(CancellationToken.None);
        });
        MemoryReport.Mark("settings+theme");
        Host = new AppHost(Settings, approvals, enableSpeech: true);
        Host.SelfControl.Attach(this);   // companion_control: the assistant reaches the same mic/character controls as the buttons
        InitFullControl(Host);
        if (Host.DamagedStoreMovedTo is { } damaged)
            _vm.AddActivity($"Your history file was damaged, so I started a new one. Earlier history and undo are not available. The damaged file was kept as {System.IO.Path.GetFileName(damaged)}.");
        MemoryReport.Mark("host built");
        WireEvents();
        CreateTray();
        RegisterHotkeys();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _overlay = new OverlayWindow(this, _vm);
        // The Control Center is built the first time it is opened, so a companion-only session never pays for it.
        RefreshProviderLabel();
        if (!Settings.MicrophoneConsent) { _muted = true; Host.Conversation.SetMuted(true); }
        await Host.StartAsync(CancellationToken.None);
        try { Log.Info("app", "environment\n" + DiagnosticsReport.Environment(Settings, Host)); } catch (Exception ex) { Log.Warn("app", "environment report failed", ex); }
        Log.Info("app", $"startup complete in {startup.ElapsedMilliseconds} ms");
        MemoryReport.Mark("startup complete");
        StartHealthLog();
        if (MemoryReport.RequestedDelay(e.Args) is { } reportAt) MemoryReport.Schedule(reportAt, DescribeWindows); // G-02 diagnostics, off by default
        SetUpCompanion();

        var background = e.Args.Contains("--background") && Settings.FirstRunCompleted;
        var companionIsTheUi = Settings.LiveMode && Host.CanTalkLive && Settings.FirstRunCompleted && Settings.CompanionVisible;
        if (!background && !companionIsTheUi) ControlCenter.Show();
        MemoryReport.Mark("windows created");
        if (!Settings.FirstRunCompleted) _ = Dispatcher.BeginInvoke(ShowSetup); // after startup finishes, never blocking it
        if (e.Args.Contains("--updated")) _vm.AddActivity($"VoxStride was updated to version {UpdateService.CurrentVersion.ToString(3)}.", "✔");
        if (Settings.ActiveProvider is not null && !Settings.CloudSpeechConsent && Settings.MicrophoneConsent)
            _vm.AddActivity("Tip: turn on Cloud speech in Voice settings — it understands accents and mixed Urdu/English much better.");
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _updateTimer.Tick += async (_, _) => await MaybeCheckForUpdatesAsync(false);
        _updateTimer.Start();
        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => _vm.TickElapsed();
        _elapsedTimer.Start();
    }

    private void WireEvents()
    {
        var h = Host!;
        h.Events.Published += ev => Dispatcher.BeginInvoke(() => _vm.Apply(ev));
        h.Conversation.StateChanged += s => Dispatcher.BeginInvoke(() => OnStateChanged(s));
        h.Conversation.TranscriptChanged += (f, i) => Dispatcher.BeginInvoke(() => { _vm.FinalTranscript = f; _vm.InterimTranscript = i; });
        h.Conversation.Notice += n => { Log.Info("ui", "notice shown: " + n); Dispatcher.BeginInvoke(() => { _vm.Status = n; _vm.AddActivity(n); }); };
        h.Events.Published += ev =>
        {
            if (ev.Phase is "draft" or "waiting") return; // streaming text and wait ticks are summarized by the run log
            Log.Write(ev.Phase is "wake-unavailable" or "no-provider" or "recovery" ? LogLevel.Warn : LogLevel.Debug, "ui",
                $"event {ev.Phase} state={ev.State}" + (ev.RunId == Guid.Empty ? "" : " run=" + ev.RunId.ToString("N")[..8]) + (ev.StepId is null ? "" : " step=" + ev.StepId) + " message=" + Log.Text(ev.Message, 300), null);
        };
        h.Conversation.Committed += c => Dispatcher.BeginInvoke(() => _vm.AddActivity("You: " + c.FinalizedTranscript, "🗣"));
        h.Extension.ConnectionChanged += on => Dispatcher.BeginInvoke(() => _vm.AddActivity(on ? $"Your browser is connected ({h.Extension.BrowserVersion}). I'll use it for web tasks on sites you allow." : "Your browser's VoxStride extension disconnected. I'll use my own browser window.", "🌐"));
        h.Broker.Blocked += (tool, reason) => Dispatcher.BeginInvoke(() => _vm.AddActivity($"Blocked {tool}: {reason}", "⛔"));
    }

    /// <summary>Every kind of unhandled exception is logged with its full stack trace and flushed to disk.</summary>
    private void WireCrashHandlers()
    {
        DispatcherUnhandledException += (_, a) => { Log.Error("ui", "unhandled UI exception", a.Exception); DiagnosticsLog.Flush(TimeSpan.FromSeconds(2)); };
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            Log.Error("app", $"FATAL unhandled exception (terminating={a.IsTerminating})", a.ExceptionObject as Exception ?? new Exception(a.ExceptionObject?.ToString()));
            DiagnosticsLog.Flush(TimeSpan.FromSeconds(3));
        };
        TaskScheduler.UnobservedTaskException += (_, a) => Log.Error("app", "unobserved background task exception", a.Exception);
    }

    private DispatcherTimer? _healthTimer;

    /// <summary>Every 10 minutes: memory, threads, handles, state — so leaks and stuck states show up in the log.</summary>
    private void StartHealthLog()
    {
        void Write()
        {
            try
            {
                using var p = System.Diagnostics.Process.GetCurrentProcess();
                Log.Info("app", $"health mem={p.WorkingSet64 / 1_048_576}MB managed={GC.GetTotalMemory(false) / 1_048_576}MB threads={p.Threads.Count} handles={p.HandleCount} " +
                    $"state={_vm.State} muted={_muted} micOpen={Host?.Microphone.IsOpen} micLeases={Host?.Microphone.LeaseCount} wake={(Host?.Wake?.IsListening == true ? "listening" : "off")} up={(DateTime.Now - p.StartTime).TotalMinutes:0}min");
            }
            catch (Exception ex) { Log.Warn("app", "health check failed", ex); }
        }
        Write();
        _healthTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _healthTimer.Tick += (_, _) => Write();
        _healthTimer.Start();
    }

    /// <summary>Open windows for the memory report (UI thread).</summary>
    private string DescribeWindows() =>
        string.Join(", ", Windows.OfType<Window>().Select(w => w.GetType().Name + (w.IsVisible ? "" : "(hidden)"))) + $" controlCenterBuilt={_main is not null} renderTier={System.Windows.Media.RenderCapability.Tier >> 16}";

    private async void OnStateChanged(AgentState s)
    {
        _vm.State = s;
        ApplyOverlayVisibility();
        if (s == AgentState.Listening) { _vm.FinalTranscript = ""; _vm.InterimTranscript = ""; _vm.Status = "Speak naturally — pauses are fine. Say \"VoxStride, execute\" or press Proceed when done."; }
        Host?.SetConversationIdle(s is AgentState.Standby or AgentState.Muted);
        try
        {
            if (s == AgentState.Standby && Host is not null && !_muted) await Host.StartWakeAsync();
            if (s is AgentState.Listening) await (Host?.StopWakeAsync() ?? Task.CompletedTask);
        }
        catch (Exception ex) { Log.Error("wake", $"wake start/stop failed on state {s}", ex); }
    }

    public void ApplyOverlayVisibility()
    {
        if (_overlay is null) return;
        var active = _vm.State is not (AgentState.Standby or AgentState.Muted);
        if (Settings.ShowOverlay && active) { if (!_overlay.IsVisible) { _overlay.PositionTopRight(); _overlay.Show(); } }
        else if (_overlay.IsVisible && !active)
        {
            // Keep the result visible briefly after finishing.
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            t.Tick += (_, _) => { t.Stop(); if (_vm.State is AgentState.Standby or AgentState.Muted) _overlay.Hide(); };
            t.Start();
        }
        else if (!Settings.ShowOverlay) _overlay.Hide();
    }

    // ---------- Updates ----------
    private bool _updateBusy;
    private DateTime _idleSince = DateTime.UtcNow;

    public async Task MaybeCheckForUpdatesAsync(bool userRequested)
    {
        if (_updateBusy) return;
        if (!userRequested)
        {
            if (_vm.State is not (AgentState.Standby or AgentState.Muted)) { _idleSince = DateTime.UtcNow; return; }
            if (AvailableUpdate is not null)
            {
                // Auto-install only after VoxStride has been idle for 2 minutes, so it never interrupts you.
                if (Settings.AutoInstallUpdates && DateTime.UtcNow - _idleSince > TimeSpan.FromMinutes(2)) await InstallUpdateAsync();
                return;
            }
            if (!Settings.AutoCheckUpdates || DateTimeOffset.UtcNow - Settings.LastUpdateCheck < TimeSpan.FromHours(6)) return;
        }
        _updateBusy = true;
        try
        {
            Log.Info("update", $"checking for updates (requested={userRequested}) current={UpdateService.CurrentVersion.ToString(3)}");
            AvailableUpdate = await _updates.CheckAsync(CancellationToken.None);
            Log.Info("update", AvailableUpdate is { } found ? $"update available {found.Version.ToString(3)} size={found.Size / 1_000_000}MB" : "no update available");
            Settings.LastUpdateCheck = DateTimeOffset.UtcNow;
            Settings.Save();
            if (AvailableUpdate is { } u)
            {
                _vm.AddActivity($"A new version ({u.Version.ToString(3)}) is available." + (Settings.AutoInstallUpdates ? " I'll install it when you're not using me." : " Open About to install it."), "⬆");
                _tray?.ShowBalloon("VoxStride update", $"Version {u.Version.ToString(3)} is ready.");
            }
            else if (userRequested) _vm.AddActivity($"You're on the latest version ({UpdateService.CurrentVersion.ToString(3)}).");
        }
        catch (Exception ex)
        {
            Log.Warn("update", "update check failed", ex);
            if (userRequested) _vm.AddActivity("I couldn't check for updates: " + ex.Message, "!");
        }
        finally { _updateBusy = false; UpdateStateChanged?.Invoke(); }
    }

    public async Task InstallUpdateAsync()
    {
        if (AvailableUpdate is not { } u || _updateBusy) return;
        if (Host?.Runs is not null && _vm.IsBusy) { Log.Info("update", "install postponed: a task is running"); _vm.AddActivity("I'll update after the current task finishes."); return; }
        _updateBusy = true;
        try
        {
            void Show(string text) { UpdateProgress = text; _vm.Status = text; UpdateStateChanged?.Invoke(); }
            var sizeMb = u.Size > 0 ? $" ({u.Size / 1_000_000} MB)" : "";
            Show($"Downloading version {u.Version.ToString(3)}{sizeMb}… 0%");
            Log.Info("update", $"download start {u.Version.ToString(3)} from {u.InstallerUrl}");
            var dl = System.Diagnostics.Stopwatch.StartNew();
            var last = -1;
            var (path, sha) = await _updates.DownloadAsync(u, new Progress<double>(p =>
            {
                if ((int)p == last) return;
                last = (int)p;
                Show($"Downloading version {u.Version.ToString(3)}{sizeMb}… {p:0}%");
            }), CancellationToken.None);
            Show("Download verified. Installing — VoxStride will close and reopen by itself in a few seconds.");
            Log.Info("update", $"download verified in {dl.Elapsed.TotalSeconds:0}s; launching installer {path}");
            DiagnosticsLog.Flush(TimeSpan.FromSeconds(2));
            _vm.AddActivity("Update verified. Installing — VoxStride will restart in a few seconds.", "⬆");
            UpdateService.LaunchInstaller(path, sha);
            await Task.Delay(800);
            ExitApp();
        }
        catch (Exception ex)
        {
            UpdateProgress = "The update didn't install: " + ex.Message;
            Log.Error("update", "update failed", ex);
            _vm.AddActivity(UpdateProgress, "!");
            _updateBusy = false;
            UpdateStateChanged?.Invoke();
        }
    }

    /// <summary>Restarts VoxStride (used after changing speech engine settings).</summary>
    public async void RestartApp()
    {
        Log.Info("app", "restarting VoxStride");
        IsExiting = true;
        _tray?.Dispose(); _tray = null;
        UnregisterHotkeys();
        if (Host is not null) await Host.DisposeAsync();
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        _singleInstance = null;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
        DiagnosticsLog.Flush(TimeSpan.FromSeconds(2));
        Shutdown(0);
    }

    public void RefreshProviderLabel() =>
        _vm.ProviderLabel = Settings.ActiveProvider is { } k ? $"{k} · {Settings.Models.GetValueOrDefault(k)}" : "Local commands only";

    public void TalkOrProceed()
    {
        if (Host is null) return;
        Log.Info("ui", $"talk/proceed pressed state={_vm.State} muted={_muted}");
        if (_muted) { ToggleMute(); }
        if (_vm.IsListening) Host.Conversation.PressProceed();
        else Host.Conversation.ActivateFromHotkey();
    }

    /// <summary>Pause or resume the running task: nothing new starts while paused; Stop still works.</summary>
    public void TogglePause()
    {
        if (Host is null) return;
        if (!Host.Runs.TogglePause()) { Log.Info("ui", "pause pressed but no task is running"); _vm.AddActivity("There's no task running to pause."); return; }
        _vm.AddActivity(Host.Runs.IsPaused ? "Paused. Nothing new will start until you resume (Ctrl+Alt+P). Stop still works." : "Resumed.", Host.Runs.IsPaused ? "⏸" : "▶");
    }

    private DispatcherTimer? _holdTimer;

    /// <summary>
    /// Hold-to-talk: listening starts on key-down; releasing Ctrl+Alt+V commits (push-to-talk). A quick tap (under 0.4 s)
    /// keeps listening, like the toggle mode, so a tap still works.
    /// </summary>
    private void StartHoldToTalk()
    {
        if (Host is null) return;
        if (_muted) ToggleMute();
        var down = DateTime.UtcNow;
        Log.Info("ui", "hold-to-talk: key down");
        Host.Conversation.ActivateFromHotkey();
        _holdTimer?.Stop();
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _holdTimer.Tick += (_, _) =>
        {
            if ((GetAsyncKeyState(0x56) & 0x8000) != 0) return; // V still held
            _holdTimer!.Stop();
            var held = DateTime.UtcNow - down;
            if (held < TimeSpan.FromMilliseconds(400)) { Log.Info("ui", $"hold-to-talk: tap ({held.TotalMilliseconds:0} ms), staying in listening mode"); return; }
            Log.Info("ui", $"hold-to-talk: released after {held.TotalSeconds:0.0}s, committing");
            Host.Conversation.PressProceed();
        };
        _holdTimer.Start();
    }

    /// <summary>Opens the 4-step setup (first run, or Settings › Run setup again).</summary>
    public void ShowSetup()
    {
        try
        {
            var w = new SetupWizard(this) { Owner = _main?.IsVisible == true ? _main : null };
            w.ShowDialog();
            _main?.ReloadSettings();
        }
        finally { OpenCompanionDeferredBySetup(); } // the companion deferred at first run appears even if the wizard failed
    }

    /// <summary>Keeps the tray/overlay mute state in step with the microphone choice made in setup.</summary>
    public void SetMutedFromSetup(bool muted)
    {
        _muted = muted;
        _overlay?.SetMuted(muted);
        if (_tray is not null) _tray.Text = muted ? "VoxStride (muted)" : "VoxStride";
    }

    public void ToggleMute()
    {
        if (Host is null) return;
        if (!Settings.MicrophoneConsent && _muted)
        {
            ShowMain(Pages.Privacy);
            _vm.AddActivity("Enable the microphone under Privacy first.");
            return;
        }
        _muted = !_muted;
        Log.Info("ui", $"microphone {(_muted ? "muted" : "unmuted")} by user");
        Host.Conversation.SetMuted(_muted);
        _overlay?.SetMuted(_muted);
        if (Companion is { IsOn: true } live) { live.SetMicMuted(_muted); _companionWindow?.Attach(live); }
        if (_muted) _ = Host.StopWakeAsync(); else _ = Host.StartWakeAsync();
        if (_tray is not null) _tray.Text = _muted ? "VoxStride (muted)" : "VoxStride";
    }

    public void ShowMain(int page = 0)
    {
        var main = ControlCenter;
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.FitToScreen();                                                  // never larger than (or off) its screen
        main.Activate();
        main.ShowPage(page);
    }

    // ---------- Tray ----------
    private void CreateTray()
    {
        var icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "voxstride.ico");
        _tray = new TrayIcon(icoPath, "VoxStride",
        [
            ("Talk  (Ctrl+Alt+V)", TalkOrProceed),
            ("Stop  (Ctrl+Alt+X)", () => { Log.Info("ui", "tray: stop"); Host?.Conversation.PressCancel(); }),
            ("Mute / unmute  (Ctrl+Alt+M)", ToggleMute),
            (null, null),
            ("Show companion", ShowCompanion),
            ("Open VoxStride", () => ShowMain()),
            ("History", () => ShowMain(Pages.History)),
            ("Companion Studio", () => ShowMain(Pages.Studio)),
            ("Settings", () => ShowMain(Pages.Overview)),
            (null, null),
            ("Exit", ExitApp),
        ]);
        _tray.BalloonClicked += () => ShowMain(Pages.System);
        _tray.Clicked += () => ShowMain();
    }

    private async void ExitApp()
    {
        Log.Info("app", "exiting VoxStride");
        IsExiting = true;
        _tray?.Dispose(); _tray = null;
        UnregisterHotkeys();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        await StopCompanionAsync("exiting");
        if (Host is not null) await Host.DisposeAsync();
        try { _singleInstance?.ReleaseMutex(); } catch (ApplicationException) { }
        Log.Info("app", "===== VoxStride stopped =====");
        DiagnosticsLog.Flush(TimeSpan.FromSeconds(2));
        Shutdown(0);
    }

    // ---------- Global hotkeys (work without network; stop is always available) ----------
    private const int HK_TALK = 1, HK_STOP = 2, HK_MUTE = 3, HK_PAUSE = 4;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;

    private void RegisterHotkeys()
    {
        if (!Settings.GlobalShortcuts) { Log.Info("hotkey", "global shortcuts are turned off in Settings › Privacy"); return; }
        var p = new HwndSourceParameters("VoxStrideHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ };
        _hotkeySink = new HwndSource(p);
        _hotkeySink.AddHook(HotkeyHook);
        var ok = RegisterHotKey(_hotkeySink.Handle, HK_TALK, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x56 /* V */)
               & RegisterHotKey(_hotkeySink.Handle, HK_STOP, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x58 /* X */)
               & RegisterHotKey(_hotkeySink.Handle, HK_MUTE, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x4D /* M */)
               & RegisterHotKey(_hotkeySink.Handle, HK_PAUSE, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x50 /* P */);
        if (!ok) { Log.Warn("hotkey", $"some global shortcuts could not be registered (win32 error {Marshal.GetLastWin32Error()}); another app may own them"); _vm.AddActivity("Some global shortcuts are used by another app. The tray menu and buttons still work.", "!"); }
        else Log.Info("hotkey", "shortcuts registered: Ctrl+Alt+V talk ({Settings.TalkKey}), Ctrl+Alt+X stop, Ctrl+Alt+M mute, Ctrl+Alt+P pause");
    }

    private void UnregisterHotkeys()
    {
        if (_hotkeySink is null) return;
        var sink = _hotkeySink;
        _hotkeySink = null;
        UnregisterHotKey(sink.Handle, HK_TALK); UnregisterHotKey(sink.Handle, HK_STOP); UnregisterHotKey(sink.Handle, HK_MUTE); UnregisterHotKey(sink.Handle, HK_PAUSE);
        sink.Dispose();
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x0312 /* WM_HOTKEY */) return IntPtr.Zero;
        handled = true;
        Log.Info("hotkey", wParam.ToInt32() switch { HK_TALK => "Ctrl+Alt+V (talk)", HK_STOP => "Ctrl+Alt+X (stop)", HK_MUTE => "Ctrl+Alt+M (mute)", HK_PAUSE => "Ctrl+Alt+P (pause)", _ => "unknown" } + " pressed");
        switch (wParam.ToInt32())
        {
            case var live when LiveHotkey(live): break;
            case HK_TALK: if (Settings.TalkKey == TalkKeyMode.Hold && !_vm.IsListening) StartHoldToTalk(); else TalkOrProceed(); break;
            case HK_PAUSE: TogglePause(); break;
            case HK_STOP: Host?.Conversation.PressCancel(); break;
            case HK_MUTE: ToggleMute(); break;
        }
        return IntPtr.Zero;
    }

    // ---------- Lock / sleep ----------
    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        Log.Info("app", "windows session: " + e.Reason);
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            Host?.Conversation.SetSessionLocked(true);
            _ = Host?.StopWakeAsync();
            if (Companion is { IsOn: true }) { _resumeLiveAfterUnlock = true; _ = StopCompanionAsync("screen locked"); }
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            Host?.Conversation.SetSessionLocked(false);
            if (_resumeLiveAfterUnlock) { _resumeLiveAfterUnlock = false; _ = Dispatcher.BeginInvoke(() => StartCompanionAsync(automatic: true)); }
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        Log.Info("app", "power: " + e.Mode);
        if (e.Mode == PowerModes.Suspend) { Host?.Conversation.SetSessionLocked(true); _ = Host?.StopWakeAsync(); if (Companion is { IsOn: true }) { _resumeLiveAfterUnlock = true; _ = StopCompanionAsync("sleep"); } }
        else if (e.Mode == PowerModes.Resume) Host?.Conversation.SetSessionLocked(false);
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
