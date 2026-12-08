using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VoxStride.Contracts;
using VoxStride.Core.Files;
using VoxStride.Providers;
using VoxStride.Speech;

namespace VoxStride.Desktop;

public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly AssistantViewModel _vm;
    private readonly FrameworkElement[] _pages;

    public MainWindow(App app, AssistantViewModel vm)
    {
        _app = app;
        _vm = vm;
        InitializeComponent();
        RestorePlacement();   // same screen, position and size as last time (MainWindow.Placement.cs)
        DataContext = vm;
        _pages = [HomePage, TasksPage, StudioPage, ProvidersPage, VoicePage, HistoryPage, MemoryPage, IntegrationsPage, PrivacyPage, AppearancePage, AboutPage, FullControlPage];
        WireAutoApply();   // settings apply as soon as they change (MainWindow.AutoApply.cs)
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { HideStudio(); return; }
            if (_page == Pages.Overview) RefreshOverview();
            if (_page == Pages.Studio) ShowStudio();
        };
        Activated += (_, _) => { if (IsVisible && _page == Pages.Overview) RefreshOverview(); }; // e.g. the character was switched from the companion's menu
        Nav.SelectedIndex = 0;
        ApplyNavCollapsed();
        WireFullControl();
        WelcomePanel.Visibility = Visibility.Collapsed; // first run uses the setup wizard
        Loaded += (_, _) => { LoadSettingsIntoUi(); LoadAccentSetting(); CommandBox.Focus(); };
        app.UpdateStateChanged += () => Dispatcher.BeginInvoke(RefreshUpdateUi);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window keeps VoxStride in the tray; Exit is in the tray menu.
        if (!_app.IsExiting) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }

    /// <summary>The page on screen (a <see cref="Pages"/> index), whichever section and tab shows it.</summary>
    private int _page = -1;
    public int CurrentPage => _page;

    /// <summary>A page was shown: refresh what it needs (unchanged per-page behaviour).</summary>
    private void OnPageShown(int page)
    {
        for (var i = 0; i < _pages.Length; i++) _pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        if (page == Pages.Overview) RefreshOverview();
        if (page == Pages.Tasks) { EnsureTaskCenter(); _app.DismissTaskCue(); }   // the user is looking at the task news
        if (page == Pages.Studio) ShowStudio(); else HideStudio();
        if (page == Pages.History) _ = RefreshHistoryAsync();
        if (page == Pages.Providers) _ = RefreshUsageAsync();
        if (page == Pages.Privacy) _ = RefreshRulesAsync();
        if (page == Pages.Appearance) BuildThemeCards();
        if (page == Pages.System) RefreshDiagnostics();
        if (page == Pages.FullControl) RefreshFullControl();
    }

    private TaskCenterView? _taskCenter;

    /// <summary>U10: builds the task center the first time the Tasks section is opened (never at startup, G-02).</summary>
    public TaskCenterView EnsureTaskCenter()
    {
        if (_taskCenter is not null) return _taskCenter;
        var h = _app.Host!;
        var commands = new VoxStride.Core.Ux.TaskCommands(h.Tasks, h.TaskRunner.Interrupt, h.Conversation.SubmitTyped);
        var model = new VoxStride.Core.Ux.TaskCenterModel(h.Tasks, h.ActiveSteps, commands, h.PendingApprovals, h.Usage, h.Workflows,
            () => new VoxStride.Core.Usage.BudgetLimits(_app.Settings.DailyTokenBudget, _app.Settings.MaxTokensPerRun),
            h.Registry.Mutates, h.TaskRunner.TaskOfRun);   // declared metadata: never builds a deferred tool group on the UI thread
        _taskCenter = new TaskCenterView(model, h.Conversation.SubmitTyped,
            question => MessageBox.Show(this, question, "VoxStride", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
        TasksPage.Content = _taskCenter;
        return _taskCenter;
    }

    /// <summary>Screenshot mode only: shows a task center built on in-memory sample data instead of the real one.</summary>
    internal void UseTaskCenter(TaskCenterView view)
    {
        _taskCenter = view;
        TasksPage.Content = view;
    }

    /// <summary>Re-reads settings into every page (after the setup wizard).</summary>
    public void ReloadSettings() => LoadSettingsIntoUi();

    private void RunSetup_Click(object sender, RoutedEventArgs e) => _app.ShowSetup();

    // ---------- Home ----------
    private void Welcome_Continue(object sender, RoutedEventArgs e) => CompleteWelcome(ConsentBox.IsChecked == true);
    private void Welcome_TypedOnly(object sender, RoutedEventArgs e) => CompleteWelcome(false);

    private void CompleteWelcome(bool mic)
    {
        Log.Info("ui", $"welcome completed microphone={(mic ? "enabled" : "typed only")}");
        var s = _app.Settings;
        s.FirstRunCompleted = true;
        s.PrivacyConsent = true;
        s.MicrophoneConsent = mic;
        s.Save();
        WelcomePanel.Visibility = Visibility.Collapsed;
        _vm.AddActivity(mic ? "Microphone enabled. Say \"Hey VoxStride\" or press Ctrl+Alt+V." : "Typed-only mode. You can enable the microphone under Privacy.");
        if (mic) _ = _app.Host!.StartWakeAsync();
        if (s.ActiveProvider is null) _vm.AddActivity("Tip: add a Gemini or OpenAI key under Reasoning providers for writing, browsing and open-ended tasks.");
        LoadSettingsIntoUi();
    }

    private void CommandBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { RunTyped(); e.Handled = true; }
    }

    private void Run_Click(object sender, RoutedEventArgs e) => RunTyped();

    private void RunTyped()
    {
        var text = CommandBox.Text.Trim();
        if (text.Length == 0) return;
        Log.Info("ui", $"typed command submitted while {(_vm.IsListening ? "listening (replaces the draft and proceeds)" : "idle")} text={Log.Text(text)}");
        if (_vm.IsListening) { _app.Host!.Conversation.EditTranscript(text); _app.Host.Conversation.PressProceed(); }
        else _app.Host!.Conversation.SubmitTyped(text);
        CommandBox.Clear();
    }

    private void Example_Click(object sender, RoutedEventArgs e)
    {
        CommandBox.Text = (string)((Button)sender).Content;
        CommandBox.Focus();
        CommandBox.CaretIndex = CommandBox.Text.Length;
    }

    private void Talk_Click(object sender, RoutedEventArgs e) { Log.Info("ui", "Talk button"); _app.TalkOrProceed(); }
    private void Pause_Click(object sender, RoutedEventArgs e) { Log.Info("ui", "Pause button"); _app.TogglePause(); }
    private void Stop_Click(object sender, RoutedEventArgs e) { Log.Info("ui", "Stop button"); _app.Host?.Conversation.PressCancel(); }
    private void Proceed_Click(object sender, RoutedEventArgs e) { Log.Info("ui", "Proceed button"); _app.Host?.Conversation.PressProceed(); }

    // ---------- History ----------
    public sealed record HistoryRow(string Badge, string When, string Meta, string Title, string Summary, string Steps)
    {
        /// <summary>U10: the list item's automation name (a record would otherwise announce its type and fields).</summary>
        public override string ToString() => $"{When}. {Title}. {Summary}";
    }

    private async Task RefreshHistoryAsync()
    {
        var items = await _app.Host!.Store.GetHistoryAsync(100, CancellationToken.None);
        HistoryList.ItemsSource = items.Select(h => new HistoryRow(
            h.Success ? "✔" : "✖",
            h.StartedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            $"{h.Route}{(h.Provider is null ? "" : " · " + h.Provider)}{(h.InputTokens + h.OutputTokens > 0 ? $" · {h.InputTokens + h.OutputTokens:N0} tokens" : "")}",
            h.Transcript ?? "(instruction not kept)",
            h.Summary,
            string.Join("   ", h.Steps.Select(s => $"{ExecutionStatuses.Mark(ExecutionStatuses.Classify(s.Outcome, s.Verified, null, Mutates(s.Tool)))} {s.Tool} ({s.DurationMs:0} ms)")))).ToList();
    }

    private bool Mutates(string tool) => _app.Host?.Registry.Mutates(tool) == true;   // never builds a deferred group

    private void RefreshHistory_Click(object sender, RoutedEventArgs e) => _ = RefreshHistoryAsync();

    private void UndoLast_Click(object sender, RoutedEventArgs e)
    {
        _app.Host!.Conversation.SubmitTyped("undo the last organization");
        ShowPage(0);
    }

    /// <summary>Saves a zip with the logs, a PC/settings summary and redacted run history, for troubleshooting.</summary>
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save VoxStride diagnostics report",
            FileName = $"VoxStride-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Filter = "Zip archive (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var items = await _app.Host!.Store.GetHistoryAsync(200, CancellationToken.None);
            var runs = JsonSerializer.Serialize(items.Select(h => new
            {
                h.RunId, h.StartedAt, h.Route, h.Provider, h.Success, h.InputTokens, h.OutputTokens,
                Steps = h.Steps.Select(st => new { st.Tool, Outcome = st.Outcome.ToString(), st.Verified, st.DurationMs }),
            }), new JsonSerializerOptions { WriteIndented = true });
            var path = await Task.Run(() => DiagnosticsReport.Export(dlg.FileName, _app.Settings, _app.Host, ("runs.json", runs), ("diagnostics-view.txt", Diagnostics())));
            _vm.AddActivity($"Saved the diagnostics report {DiagnosticsReport.LastReference} to {path}. It has no API keys, audio or files, and your user name, e-mail addresses and numbers are removed. Look inside before sharing it, and quote {DiagnosticsReport.LastReference} when you report the problem.");
        }
        catch (Exception ex) { Log.Error("ui", "saving the diagnostics report failed", ex); _vm.AddActivity("Couldn't save the diagnostics report: " + ex.Message, "!"); }
    }

    // ---------- Providers ----------
    private void LoadSettingsIntoUiCore()
    {
        var s = _app.Settings;
        foreach (ComboBoxItem item in ActiveProviderBox.Items)
            if ((string)item.Tag == (s.ActiveProvider?.ToString() ?? "")) ActiveProviderBox.SelectedItem = item;
        foreach (ComboBoxItem item in FallbackProviderBox.Items)
            if ((string)item.Tag == (s.FallbackProvider?.ToString() ?? "")) FallbackProviderBox.SelectedItem = item;
        BuildProviderCards();
        DailyBudgetBox.Text = s.DailyTokenBudget.ToString(CultureInfo.InvariantCulture);
        RunBudgetBox.Text = s.MaxTokensPerRun.ToString(CultureInfo.InvariantCulture);
        MaxStepsBox.Text = s.MaxSteps.ToString(CultureInfo.InvariantCulture);

        foreach (ComboBoxItem item in TalkKeyBox.Items) if ((string)item.Tag == s.TalkKey.ToString()) TalkKeyBox.SelectedItem = item;
        NaturalBox.IsChecked = s.NaturalMode;
        WakeBox.IsChecked = s.WakeWordEnabled; YieldBox.IsChecked = s.YieldMicToOtherApps; PlainProceedBox.IsChecked = s.AllowPlainProceed; SpeakBox.IsChecked = s.SpeakResults;
        CuesBox.IsChecked = s.AudioCues; OverlayBox.IsChecked = s.ShowOverlay;
        var cultures = SpeechEnvironment.RecognizerCultures().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        CultureBox.ItemsSource = cultures.Count > 0 ? cultures : new List<string> { s.SpeechCulture };
        CultureBox.SelectedItem = cultures.Contains(s.SpeechCulture) ? s.SpeechCulture : cultures.FirstOrDefault();
        var voices = SpeechEnvironment.Voices();
        VoiceBox.ItemsSource = voices;
        VoiceBox.SelectedItem = s.Voice is not null && voices.Contains(s.Voice) ? s.Voice : voices.FirstOrDefault();
        VoiceInfo.Text = cultures.Count == 0
            ? "No Windows speech recognizer is installed. Install an English speech pack (Settings › Time & language › Speech) to use voice. Typed commands still work."
            : $"Installed recognizers: {string.Join(", ", cultures)}. Voices: {voices.Count}.";

        var mics = new List<string> { WaveInRecorder.DescribeDevice(WaveInRecorder.WaveMapper) };
        mics.AddRange(WaveInRecorder.Devices());
        MicBox.ItemsSource = mics;
        MicBox.SelectedItem = s.MicrophoneName is { } mn && mics.Contains(mn) ? mn : mics[0];
        CloudSpeechBox.IsChecked = s.CloudSpeechConsent;
        foreach (ComboBoxItem item in EngineBox.Items) if ((string)item.Tag == s.SpeechEngine.ToString()) EngineBox.SelectedItem = item;
        SensitivitySlider.Value = s.MicSensitivity;
        NaturalVoiceBox.IsChecked = s.NaturalVoice;
        var hasOpenAi = _app.Host!.Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI)) is { Length: > 0 };
        var hasGemini = _app.Host.Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini)) is { Length: > 0 };
        FillVoiceList(hasGemini, hasOpenAi);
        EngineInfo.Text = $"Currently using: {_app.Host.SpeechEngineLabel}. " + (_app.Host.UsingBasicEngine
            ? (!hasOpenAi && !hasGemini
                ? "The offline Windows engine works without a key but is weak with accents. For accurate recognition of your accent and mixed Urdu/English, add an OpenAI or Gemini key under Reasoning providers and tick cloud speech above."
                : "Tick \"Use cloud speech recognition\" above for much better accuracy with accents.")
            : "Your voice is sent for transcription only while you're giving an instruction.");
        AutoUpdateBox.IsChecked = s.AutoCheckUpdates;
        AutoInstallBox.IsChecked = s.AutoInstallUpdates;
        RefreshUpdateUi();
        FolderPermChecks.Children.Clear();
        foreach (var f in VoxStride.Core.Tools.FileScope.DefaultFolders)
            FolderPermChecks.Children.Add(new CheckBox { Content = f.ToString(), Tag = f.ToString(), Margin = new Thickness(0, 3, 16, 3), IsChecked = !s.DisabledKnownFolders.Contains(f.ToString(), StringComparer.OrdinalIgnoreCase) });
        ExtraFoldersList.ItemsSource = s.AllowedFolders.ToList();
        BlockedAppsBox.Text = string.Join(Environment.NewLine, s.BlockedApps);
        StoreHandoffBox.IsChecked = s.EnableStoreHandoff;
        BlockedSitesBox.Text = string.Join(Environment.NewLine, s.BlockedSites);
        ScreenPolicyBox.SelectedItem = ScreenPolicyBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.ScreenCapture.ToString()) ?? ScreenPolicyBox.Items[0];
        LiveAudioConsentBox.IsChecked = VoxStride.Core.Ux.LivePrivacy.MayStream(s.LiveAudioConsentVersion);
        LiveAudioConsentOpenAIBox.IsChecked = VoxStride.Core.Ux.LivePrivacy.MayStream(VoxStride.Core.Ux.LiveService.OpenAI, s.LiveAudioConsentVersionOpenAI);
        LiveServiceBox.SelectedItem = LiveServiceBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (s.LiveProvider ?? "auto")) ?? LiveServiceBox.Items[0];
        LiveModeBox.IsChecked = s.LiveMode; LiveStartBox.IsChecked = s.LiveStartListening; LiveSpeakersBox.IsChecked = s.LiveUsingSpeakers; LiveScreenBox.IsChecked = s.LiveScreenComments;
        TwitchBox.IsChecked = s.TwitchCoHost; TwitchChannelBox.Text = s.TwitchChannel ?? "";
        UserNameBox.Text = s.UserName ?? ""; PersonalityBox.Text = s.CompanionPersonality ?? "";
        RefreshMemoryList();
        _ = RefreshLiveUsageAsync();
        CharacterBox.ItemsSource = CompanionCharacters.All;
        CharacterBox.SelectedItem = CompanionCharacters.Get(s.CompanionCharacter);
        CharacterBox.SelectionChanged -= CharacterBox_Changed;
        CharacterBox.SelectionChanged += CharacterBox_Changed;
        LoadStudioSettings();
        RemovePictureButton.Visibility = s.CompanionImagePath is null ? Visibility.Collapsed : Visibility.Visible;
        UseMyBrowserBox.IsChecked = s.UseMyBrowser;
        RefreshExtensionStatus();
        MicConsentBox.IsChecked = s.MicrophoneConsent; RetainBox.IsChecked = s.RetainTranscripts; StartupBox.IsChecked = s.LaunchAtLogon; LogTextBox.IsChecked = s.LogConversationText; ShortcutsBox.IsChecked = s.GlobalShortcuts;
        _app.RefreshProviderLabel();
    }

    private void ActiveProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ActiveProviderBox.SelectedItem is not ComboBoxItem item || !IsLoaded) return;
        var tag = (string)item.Tag;
        _app.Settings.ActiveProvider = tag.Length == 0 ? null : Enum.Parse<ProviderKind>(tag);
        _app.Settings.Save();
        _app.Host!.Providers.Invalidate();
        _app.RefreshProviderLabel();
    }

    private void FallbackProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (FallbackProviderBox.SelectedItem is not ComboBoxItem item || !IsLoaded) return;
        var tag = (string)item.Tag;
        _app.Settings.FallbackProvider = tag.Length == 0 ? null : Enum.Parse<ProviderKind>(tag);
        _app.Settings.Save();
    }

    private void BuildProviderCards()
    {
        ProviderCards.Items.Clear();
        foreach (var kind in new[] { ProviderKind.Gemini, ProviderKind.OpenAI, ProviderKind.Ollama })
        {
            var local = kind == ProviderKind.Ollama;
            var hasKey = _app.Host!.Secrets.Load(ProviderSelector.SecretName(kind)) is { Length: > 0 };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = kind switch { ProviderKind.Gemini => "Gemini", ProviderKind.Ollama => "Offline AI (Ollama, on this PC)", _ => "OpenAI" }, FontWeight = FontWeights.SemiBold, FontSize = 15 });
            if (local) panel.Children.Add(new TextBlock { Text = "Runs a model on your own PC with Ollama (ollama.com) — nothing leaves your computer. Needs a strong graphics card (8 GB+ video memory) to be quick. Download a model first, e.g. \"ollama pull qwen3:8b\". Real-time conversation still needs Gemini; offline uses the classic voice mode.", TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 2, 0, 4) });
            var status = new TextBlock { Text = local ? (hasKey ? "Offline AI is set up" : "Not set up") : hasKey ? "Key saved in Credential Manager" : "No key saved", Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 2, 0, 8) };
            panel.Children.Add(status);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition());
            PasswordBox? token = null;
            if (local)
            {
                // optional: an Ollama server on another PC behind an access gate (sent as a Bearer token, never logged)
                grid.RowDefinitions.Add(new RowDefinition());
                var tokenLabel = new TextBlock { Text = "Access token", VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(tokenLabel, 2); grid.Children.Add(tokenLabel);
                token = new PasswordBox { Margin = new Thickness(0, 2, 0, 2), ToolTip = _app.Host!.Secrets.Load(ProviderSelector.OllamaTokenSecret) is { Length: > 0 } ? "A token is saved. Type a new one to replace it." : "Optional: only if your Ollama server asks for one (leave empty for Ollama on this PC)." };
                AutomationPropertiesHelper.SetName(token, "Ollama access token (optional)");
                Grid.SetRow(token, 2); Grid.SetColumn(token, 1); grid.Children.Add(token);
            }
            grid.Children.Add(new TextBlock { Text = "Model", VerticalAlignment = VerticalAlignment.Center });
            var model = new ComboBox { IsEditable = true, ItemsSource = ProviderFactory.SuggestedModels(kind), Text = _app.Settings.Models.GetValueOrDefault(kind, ProviderFactory.DefaultModel(kind)), Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetColumn(model, 1); grid.Children.Add(model);
            var keyLabel = new TextBlock { Text = local ? "Server" : "API key", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(keyLabel, 1); grid.Children.Add(keyLabel);
            var key = new PasswordBox { Margin = new Thickness(0, 2, 0, 2) };
            var address = new TextBox { Margin = new Thickness(0, 2, 0, 2), Text = local ? (_app.Host!.Secrets.Load(ProviderSelector.SecretName(kind)) ?? OllamaProvider.DefaultBase.TrimEnd('/')) : "" };
            AutomationPropertiesHelper.SetName(key, kind + " API key");
            AutomationPropertiesHelper.SetName(model, kind + " model");
            AutomationPropertiesHelper.SetName(address, "Ollama server address");
            Control keyBox = local ? address : key;
            Grid.SetRow(keyBox, 1); Grid.SetColumn(keyBox, 1); grid.Children.Add(keyBox);
            panel.Children.Add(grid);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var save = new Button { Content = "Save", Style = (Style)FindResource("PrimaryButton") };
            var test = new Button { Content = "Test connection", Style = (Style)FindResource("PlainButton"), Margin = new Thickness(8, 0, 0, 0) };
            var remove = new Button { Content = "Remove key", Style = (Style)FindResource("PlainButton"), Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(save); buttons.Children.Add(test); buttons.Children.Add(remove);
            panel.Children.Add(buttons);

            save.Click += (_, _) =>
            {
                _app.Settings.Models[kind] = model.Text.Trim();
                if (local)
                {
                    var server = OllamaProvider.ServerFrom(address.Text).ToString().TrimEnd('/');
                    _app.Host!.Secrets.Save(ProviderSelector.SecretName(kind), server);
                    if (token is { Password.Length: > 0 }) { _app.Host!.Secrets.Save(ProviderSelector.OllamaTokenSecret, token.Password.Trim()); token.Clear(); }
                    var hasToken = _app.Host!.Secrets.Load(ProviderSelector.OllamaTokenSecret) is { Length: > 0 };
                    status.Text = hasToken ? "Offline AI is set up (with access token)" : "Offline AI is set up";
                    Log.Info("app", $"offline AI (Ollama) set up at {server} model {model.Text.Trim()} accessToken={(hasToken ? "saved" : "none")} (value never logged)");
                }
                else if (key.Password.Length > 0)
                {
                    try { _app.Host!.Secrets.Save(ProviderSelector.SecretName(kind), key.Password.Trim()); key.Clear(); status.Text = "Key saved in Credential Manager"; Log.Info("app", $"{kind} API key saved (value never logged)"); }
                    catch (InvalidOperationException ex) { status.Text = ex.Message; }
                }
                if (_app.Settings.ActiveProvider is null && _app.Host!.Secrets.Load(ProviderSelector.SecretName(kind)) is { Length: > 0 }) _app.Settings.ActiveProvider = kind;
                _app.Settings.Save();
                _app.Host!.Providers.Invalidate();
                _ = RefreshEngineAfterKeyAsync();
                LoadSettingsIntoUi();
            };
            test.Click += async (_, _) =>
            {
                var k = local ? OllamaProvider.ServerFrom(address.Text).ToString() : key.Password.Length > 0 ? key.Password.Trim() : _app.Host!.Secrets.Load(ProviderSelector.SecretName(kind));
                if (string.IsNullOrEmpty(k)) { status.Text = "Enter a key first."; return; }
                status.Text = "Testing…";
                var accessToken = !local ? null : token is { Password.Length: > 0 } ? token.Password.Trim() : _app.Host!.Secrets.Load(ProviderSelector.OllamaTokenSecret);
                var r = await ProviderFactory.Create(new ProviderSettings(kind, model.Text.Trim(), k, AccessToken: string.IsNullOrWhiteSpace(accessToken) ? null : accessToken)).CheckAsync(CancellationToken.None);
                status.Text = (r.Ok ? "✔ " : "✖ ") + r.Message;
            };
            remove.Click += (_, _) =>
            {
                _app.Host!.Secrets.Delete(ProviderSelector.SecretName(kind));
                if (local) _app.Host!.Secrets.Delete(ProviderSelector.OllamaTokenSecret);
                Log.Info("app", $"{kind} API key removed");
                if (_app.Settings.ActiveProvider == kind) _app.Settings.ActiveProvider = null;
                _app.Settings.Save();
                _app.Host!.Providers.Invalidate();
                _ = RefreshEngineAfterKeyAsync();
                LoadSettingsIntoUi();
            };
            ProviderCards.Items.Add(new Border { Child = panel, Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12), CornerRadius = new CornerRadius(10), Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x10, 0x80, 0x80, 0x80)) });
        }
    }

    private void ApplyLimits()
    {
        var s = _app.Settings;
        if (long.TryParse(DailyBudgetBox.Text, out var d) && d >= 0) s.DailyTokenBudget = d;
        if (long.TryParse(RunBudgetBox.Text, out var r) && r > 0) s.MaxTokensPerRun = r;
        if (int.TryParse(MaxStepsBox.Text, out var m) && m is > 0 and <= 100) s.MaxSteps = m;
        s.Save();
    }

    private async Task RefreshUsageAsync()
    {
        var sb = new StringBuilder("Today's provider-reported usage: ");
        foreach (var k in new[] { ProviderKind.Gemini, ProviderKind.OpenAI, ProviderKind.Ollama })
        {
            var (i, o) = await _app.Host!.Store.GetUsageSinceAsync(VoxStride.Core.Usage.UsageDay.StartOfToday(TimeProvider.System), k.ToString(), CancellationToken.None);
            sb.Append(CultureInfo.InvariantCulture, $"{k} {i:N0} in / {o:N0} out   ");
        }
        UsageText.Text = sb.ToString();
    }

    // ---------- Voice ----------
    /// <param name="fromAuto">A setting changed on its own (auto-apply): the character is only switched by "Use this character",
    /// and problems show in the applied message rather than a dialog.</param>
    private System.Windows.Threading.DispatcherTimer? _liveVoiceRestart;

    private async Task ApplyVoiceAsync(bool fromAuto)
    {
        var s = _app.Settings;
        var wakeChanged = s.WakeWordEnabled != (WakeBox.IsChecked == true);
        s.WakeWordEnabled = WakeBox.IsChecked == true; s.YieldMicToOtherApps = YieldBox.IsChecked == true; s.AllowPlainProceed = PlainProceedBox.IsChecked == true;
        var characterBefore = s.CompanionCharacter;
        var liveBefore = (s.LiveMode, s.LiveUsingSpeakers, s.UserName, s.CompanionPersonality, s.LiveScreenComments, s.TwitchCoHost, s.TwitchChannel, s.LiveProvider);
        var voiceBefore = s.CloudVoiceName;
        var channel = TwitchChannelBox.Text.Trim();
        if (TwitchBox.IsChecked == true && !VoxStride.Core.Live.TwitchIrc.IsValidChannel(channel))
        {
            if (fromAuto) { ShowApplied("Enter your Twitch channel name (letters, numbers and _ only) to turn on the co-host.", problem: true); TwitchBox.IsChecked = false; }
            else MessageBox.Show(this, "Enter your Twitch channel name (letters, numbers and _ only).", "VoxStride");
            return;
        }
        s.TwitchCoHost = TwitchBox.IsChecked == true;
        s.TwitchChannel = channel.Length > 0 ? VoxStride.Core.Live.TwitchIrc.NormalizeChannel(channel) : null;
        s.LiveScreenComments = LiveScreenBox.IsChecked == true;
        // U10 privacy: the separate live-audio consent; withdrawing it stops any audio going to Gemini right away
        var consentBefore = VoxStride.Core.Ux.LivePrivacy.MayStream(s.LiveAudioConsentVersion);
        var consentNow = LiveAudioConsentBox.IsChecked == true;
        s.LiveAudioConsentVersion = consentNow ? VoxStride.Core.Ux.LivePrivacy.ConsentVersion : 0;
        if (consentNow != consentBefore) { s.LiveAudioConsentAsked = true; Log.Info("live", $"live-audio consent {(consentNow ? "given" : "withdrawn")} in Voice settings"); }
        if (consentBefore && !consentNow && _app.Companion is { IsOn: true } live) { live.ConsentChanged(); await _app.StopCompanionAsync("live-audio consent withdrawn"); }
        // the separate OpenAI live-audio consent; withdrawing it stops any audio going to OpenAI right away
        var openAIBefore = VoxStride.Core.Ux.LivePrivacy.MayStream(VoxStride.Core.Ux.LiveService.OpenAI, s.LiveAudioConsentVersionOpenAI);
        var openAINow = LiveAudioConsentOpenAIBox.IsChecked == true;
        if (openAINow != openAIBefore)
        {
            s.SetLiveConsent(VoxStride.Core.Ux.LiveService.OpenAI, openAINow);
            Log.Info("live", $"OpenAI live-audio consent {(openAINow ? "given" : "withdrawn")} in Voice settings");
            if (!openAINow && _app.Companion is { IsOn: true } liveOpenAI && _app.Host?.LiveService == VoxStride.Core.Ux.LiveService.OpenAI)
            { liveOpenAI.ConsentChanged(); await _app.StopCompanionAsync("OpenAI live-audio consent withdrawn"); }
        }
        s.LiveProvider = (LiveServiceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        s.LiveMode = LiveModeBox.IsChecked == true; s.LiveStartListening = LiveStartBox.IsChecked == true; s.LiveUsingSpeakers = LiveSpeakersBox.IsChecked == true;
        s.UserName = UserNameBox.Text.Trim() is { Length: > 0 } un ? un : null;
        s.CompanionPersonality = PersonalityBox.Text.Trim() is { Length: > 0 } pe ? pe : null;
        s.SpeakResults = SpeakBox.IsChecked == true; s.AudioCues = CuesBox.IsChecked == true; s.ShowOverlay = OverlayBox.IsChecked == true;
        if (VoiceBox.SelectedItem is string v) s.Voice = v;
        if (TalkKeyBox.SelectedItem is ComboBoxItem { Tag: string tk }) s.TalkKey = Enum.Parse<TalkKeyMode>(tk);
        var naturalBefore = s.NaturalMode;
        s.NaturalMode = NaturalBox.IsChecked == true;
        var engineBefore = (s.CloudSpeechConsent, s.SpeechEngine, s.MicSensitivity, s.SpeechCulture, naturalBefore);
        var micBefore = s.MicrophoneName;
        s.MicrophoneName = MicBox.SelectedIndex <= 0 ? null : MicBox.SelectedItem as string;
        if (CultureBox.SelectedItem is string c) s.SpeechCulture = c;
        s.CloudSpeechConsent = CloudSpeechBox.IsChecked == true;
        if (EngineBox.SelectedItem is ComboBoxItem { Tag: string tag }) s.SpeechEngine = Enum.Parse<SpeechEngine>(tag);
        s.MicSensitivity = SensitivitySlider.Value;
        s.NaturalVoice = NaturalVoiceBox.IsChecked == true;
        if (CloudVoiceBox.SelectedItem is ComboBoxItem { Tag: string cv }) s.CloudVoiceName = cv;
        s.Save();
        _app.Host!.RefreshVoice();
        if (!string.Equals(micBefore, s.MicrophoneName, StringComparison.Ordinal)) _app.Host.MicrophoneChanged(); // applies immediately
        if (engineBefore.SpeechCulture != s.SpeechCulture || engineBefore.naturalBefore != s.NaturalMode)
        {
            if (MessageBox.Show(this, "The new language or natural-mode setting takes effect after VoxStride restarts. Restart now?", "VoxStride", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            { _app.RestartApp(); return; }
        }
        else if (engineBefore != (s.CloudSpeechConsent, s.SpeechEngine, s.MicSensitivity, s.SpeechCulture, s.NaturalMode))
        {
            await _app.Host.RefreshSpeechEngineAsync(force: true); // engine and sensitivity apply without a restart
            _vm.AddActivity($"Speech engine: {_app.Host.SpeechEngineLabel}.");
        }
        if (_app.Host!.Speech is { } sp) { sp.Enabled = s.SpeakResults; sp.CuesEnabled = s.AudioCues; }
        if (wakeChanged) { if (s.WakeWordEnabled) await _app.Host.StartWakeAsync(); else await _app.Host.StopWakeAsync(); }
        _app.ApplyOverlayVisibility();
        if (!fromAuto && CharacterBox.SelectedItem is CompanionCharacter ch && ch.Id != characterBefore)
        {
            await _app.ChooseCharacterAsync(ch.Id); // also sets its voice and restarts the conversation
            LoadSettingsIntoUi();
        }
        else if (liveBefore == (s.LiveMode, s.LiveUsingSpeakers, s.UserName, s.CompanionPersonality, s.LiveScreenComments, s.TwitchCoHost, s.TwitchChannel, s.LiveProvider)
                 && voiceBefore != s.CloudVoiceName && s.LiveMode && _app.Companion is { IsOn: true })
        {
            // only the voice changed: the live conversation takes it once the user has stopped trying voices (a restart for
            // every pick delayed each sample and could cut it off)
            _liveVoiceRestart ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(6), System.Windows.Threading.DispatcherPriority.Normal, async (_, _) =>
            {
                _liveVoiceRestart?.Stop();
                if (_app.Settings.LiveMode && _app.Companion is { IsOn: true }) await _app.RestartCompanionAsync();
            }, Dispatcher);
            _liveVoiceRestart.Stop(); _liveVoiceRestart.Start();
        }
        else if (liveBefore != (s.LiveMode, s.LiveUsingSpeakers, s.UserName, s.CompanionPersonality, s.LiveScreenComments, s.TwitchCoHost, s.TwitchChannel, s.LiveProvider) || voiceBefore != s.CloudVoiceName)
        {
            if (!s.LiveMode) await _app.StopCompanionAsync("live mode turned off");
            else if (_app.Companion is { IsOn: true }) await _app.RestartCompanionAsync(); // new voice, name or personality
            else if (!liveBefore.LiveMode) { _app.ShowCompanion(); await _app.StartCompanionAsync(); }
        }
    }

    private void CharacterBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CharacterBox.SelectedItem is CompanionCharacter ch && StudioPage.Visibility == Visibility.Visible && ch != _studioSelected) SelectStudio(ch);
    }

    private void ForgetMemory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Forget everything you asked VoxStride to remember?", "VoxStride", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { _app.Host?.Memory.Clear(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MemoryError(ex); return; }
        RefreshMemoryList();
        Log.Info("memory", "all remembered facts cleared by the user");
    }

    private async void CompanionPicture_Click(object sender, RoutedEventArgs e)
    {
        await _app.ChooseCompanionPictureAsync();
        RemovePictureButton.Visibility = _app.Settings.CompanionImagePath is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RemovePicture_Click(object sender, RoutedEventArgs e)
    {
        _app.RemoveCompanionPicture();
        RemovePictureButton.Visibility = Visibility.Collapsed;
    }

    private void ForgetSelected_Click(object sender, RoutedEventArgs e)
    {
        if (MemoryList.SelectedItem is not ListBoxItem { Tag: string text }) return;
        try { _app.Host?.Memory.Remove(text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MemoryError(ex); return; }
        RefreshMemoryList();
        Log.Info("memory", "one remembered fact removed by the user");
    }

    private void MemoryError(Exception ex)
    {
        Log.Warn("memory", "memory change from Settings failed", ex);
        MessageBox.Show(this, "VoxStride couldn't change its memory file just now (another program may be using it). Nothing was lost. Try again in a moment.", "VoxStride", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RefreshMemoryList()
    {
        var facts = _app.Host?.Memory.All() ?? [];
        MemoryCountText.Text = facts.Count == 0 ? "VoxStride doesn't remember anything about you yet. Say \"remember that…\" to teach it." : $"What VoxStride remembers about you ({facts.Count}, kept only on this PC):";
        MemoryList.ItemsSource = facts.Select(f => new ListBoxItem { Content = f.Text, Tag = f.Text, ToolTip = "Saved " + f.Saved.ToString("d MMM yyyy", CultureInfo.CurrentCulture) }).ToList();
    }

    private async Task RefreshLiveUsageAsync()
    {
        if (_app.Host is null) return;
        var today = VoxStride.Core.Usage.UsageDay.StartOfToday(TimeProvider.System);
        var (i, o) = await _app.Host.Store.GetUsageSinceAsync(today, "GeminiLive", CancellationToken.None);
        LiveUsageText.Text = i + o == 0 ? "Live conversation hasn't used any Gemini tokens today." :
            $"Live conversation today: about {(i + o):N0} Gemini tokens ({i:N0} in, {o:N0} out). Check your limits at aistudio.google.com.";
        var (oi, oo) = await _app.Host.Store.GetUsageSinceAsync(today, "OpenAILive", CancellationToken.None);
        if (oi + oo > 0 || _app.Host.LiveService == VoxStride.Core.Ux.LiveService.OpenAI)
            LiveUsageText.Text += oi + oo == 0 ? "\nLive conversation hasn't used any OpenAI tokens today." :
                $"\nLive conversation today through OpenAI: about {(oi + oo):N0} tokens ({oi:N0} in, {oo:N0} out). Check your limits at platform.openai.com.";
        // U9: honest cost line — a price only when a dated price is set, otherwise "unknown" (tokens are still counted)
        if (_app.Host.Usage.Summaries() is { Count: > 0 } sums)
            LiveUsageText.Text += "\nSince VoxStride started: " + string.Join("; ", sums.Select(x => $"{x.Provider} {x.Total:N0} tokens" + (x.EstimatedOnlyTokens > 0 ? $" ({x.EstimatedOnlyTokens:N0} estimated)" : "") + ", " + x.CostText)) +
                ". VoxStride limits what it starts; it can't cap your provider bill.";
    }

    /// <summary>A new OpenAI or Gemini key can enable cloud speech straight away; no restart needed.</summary>
    private async Task RefreshEngineAfterKeyAsync()
    {
        try
        {
            var before = _app.Host!.SpeechEngineLabel;
            await _app.Host.RefreshSpeechEngineAsync();
            _app.Host.RefreshVoice(); // a Gemini or OpenAI key also enables the natural voice
            if (_app.Settings.LiveMode && _app.Host.CanTalkLive && _app.Companion is not { IsOn: true })
            {
                _app.ShowCompanion();
                await _app.StartCompanionAsync(); // a new Gemini key: talk in real time straight away
            }
            if (_app.Host.SpeechEngineLabel != before) _vm.AddActivity($"Speech engine is now {_app.Host.SpeechEngineLabel}.");
            LoadSettingsIntoUi();
        }
        catch (Exception ex) { Log.Error("speech", "switching the speech engine failed", ex); }
    }

    private void TestVoice_Click(object sender, RoutedEventArgs e) =>
        _ = _app.Host!.Speech?.SpeakAsync("Hi! I'm VoxStride. Just tell me what you need, take your time, and say VoxStride, execute when you're done.", CancellationToken.None);

    private void Restart_Click(object sender, RoutedEventArgs e) => _app.RestartApp();

    private bool _micTesting;

    /// <summary>
    /// End-to-end speech test: listens on the selected microphone with the real speech engine for 6 seconds and shows
    /// the words it understood. A working level bar alone doesn't prove VoxStride can hear you; this does.
    /// </summary>
    private async void TestMic_Click(object sender, RoutedEventArgs e)
    {
        if (_micTesting) return;
        _micTesting = true;
        TestSpeechButton.IsEnabled = false;
        var micName = MicBox.SelectedIndex <= 0 ? null : MicBox.SelectedItem as string;
        var shown = MicBox.SelectedItem as string ?? "microphone";
        try
        {
            MicTestText.Text = $"Listening on \"{shown}\" for 6 seconds — say something like \"open Notepad\"…";
            var r = await _app.Host!.TestSpeechAsync(micName, TimeSpan.FromSeconds(6),
                level => Dispatcher.BeginInvoke(() => MicLevel.Value = Math.Min(100, level / 60.0)),
                heard => Dispatcher.BeginInvoke(() => MicTestText.Text = $"Heard so far: \"{heard}\""),
                CancellationToken.None);
            MicTestText.Text = Describe(r, shown);
        }
        catch (Exception ex) { MicTestText.Text = "✖ " + ex.Message; Log.Error("speech", "speech test failed", ex); }
        finally
        {
            MicLevel.Value = 0;
            TestSpeechButton.IsEnabled = true;
            _micTesting = false;
        }
    }

    private static string Describe(AppHost.SpeechTestResult r, string shown)
    {
        if (r.Buffers == 0)
            return $"✖ \"{shown}\" didn't send any audio. Another app may be using it exclusively, or it's disconnected. Try another microphone above.";
        if (r.Peak < VoxStride.Core.Voice.MicHealthCheck.SilenceThreshold)
            return $"✖ No sound at all from \"{shown}\". Check it isn't muted, or pick another microphone above.";
        if (r.Heard.Length > 0)
            return $"✔ VoxStride heard: \"{r.Heard}\"  ({r.Engine}, {r.Device})." + (r.Engine.StartsWith("Windows offline", StringComparison.Ordinal)
                ? " If those aren't quite your words, the offline engine is struggling with your accent — cloud speech fixes that."
                : "");
        var quiet = r.Peak < 600 ? " The sound was very quiet — move closer or raise the microphone level in Windows Sound settings." : "";
        var problem = r.Problems.Count > 0 ? " (" + r.Problems[^1] + ")" : "";
        return $"⚠ The microphone works (level {r.Peak:0}) but the speech engine ({r.Engine}) didn't understand any words.{quiet}{problem}";
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(DiagnosticsLog.Folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{DiagnosticsLog.Folder}\"") { UseShellExecute = true });
    }

    // ---------- Character credits and licences (Assets/Credits/credits.json) ----------
    internal static string CreditsDescription()
    {
        try
        {
            var text = VoxStride.Core.Avatar.CharacterCredits.Load(Path.Combine(AppContext.BaseDirectory, "Assets", "Credits", "credits.json")).Describe();
            return text.Length > 0 ? text : "No third-party characters or animations are included.";
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("credits: credits.json could not be read: " + ex.Message);
            return "The credits list could not be read. It is in the app folder: Assets\\Credits\\credits.json.";
        }
    }

    // ---------- Updates ----------
    private void RefreshUpdateUi()
    {
        VersionText.Text = $"VoxStride {UpdateService.CurrentVersion.ToString(3)}";
        if (string.IsNullOrEmpty(CreditsText.Text)) CreditsText.Text = CreditsDescription();
        if (_app.UpdateProgress is { } progress)
        {
            UpdateText.Text = progress;
            InstallUpdateButton.Visibility = Visibility.Visible;
            InstallUpdateButton.IsEnabled = progress.StartsWith("The update didn't", StringComparison.Ordinal);
            InstallUpdateButton.Content = InstallUpdateButton.IsEnabled ? "Try again" : "Updating…";
        }
        else if (_app.AvailableUpdate is { } u)
        {
            UpdateText.Text = $"Version {u.Version.ToString(3)} is available ({u.Size / 1_000_000} MB)." + (string.IsNullOrWhiteSpace(u.Notes) ? "" : " " + (u.Notes.Length > 300 ? u.Notes[..300] + "…" : u.Notes));
            InstallUpdateButton.Visibility = Visibility.Visible;
            InstallUpdateButton.IsEnabled = true;
            InstallUpdateButton.Content = "Install update now";
        }
        else
        {
            UpdateText.Text = _app.Settings.LastUpdateCheck == default ? "Updates come from the official GitHub releases and are checksum-verified before installing." : $"Last checked {_app.Settings.LastUpdateCheck.ToLocalTime():g}. You're up to date.";
            InstallUpdateButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Opens the owner's website or GitHub page (only these two addresses) in the default browser.</summary>
    private void OwnerLink_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if ((sender as System.Windows.FrameworkElement)?.Tag is string url && (url == "https://nisarworks.com/" || url == "https://github.com/nisar87" || url == "mailto:nisar_87@hotmail.com"))
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warn("ui", "couldn't open the link", ex); }
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) { UpdateText.Text = "Checking…"; await _app.MaybeCheckForUpdatesAsync(true); RefreshUpdateUi(); }
    private async void InstallUpdate_Click(object sender, RoutedEventArgs e) => await _app.InstallUpdateAsync();

    private void UpdatePrefs_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.AutoCheckUpdates = AutoUpdateBox.IsChecked == true;
        _app.Settings.AutoInstallUpdates = AutoInstallBox.IsChecked == true;
        _app.Settings.Save();
    }

    // ---------- Privacy ----------
    private void RefreshExtensionStatus()
    {
        var ext = _app.Host!.Extension;
        ExtensionStatus.Text = ext.Connected ? $"● Connected ({ext.BrowserVersion})" : "○ Extension not connected";
    }

    private void SetupExtension_Click(object sender, RoutedEventArgs e)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "browser-extension");
        Log.Info("ui", "browser extension setup opened");
        if (Directory.Exists(folder))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        MessageBox.Show(this,
            "To connect VoxStride to your own browser:\n\n" +
            "1. In Edge open edge://extensions (in Chrome: chrome://extensions).\n" +
            "2. Turn on \"Developer mode\".\n" +
            "3. Click \"Load unpacked\" and choose the folder that just opened:\n   " + folder + "\n" +
            "4. Click the VoxStride button in the toolbar on a site and choose \"Allow on this site\".\n\n" +
            "VoxStride only works on sites you allow, only in the current tab, and never reads passwords or cookies.",
            "Set up the VoxStride browser extension", MessageBoxButton.OK, MessageBoxImage.Information);
        RefreshExtensionStatus();
    }

    private static List<string> Lines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Allow VoxStride to use this folder", Multiselect = false };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FolderName;
        if (VoxStride.Core.Policy.PathPolicy.IsProtectedLocation(path) || path.Length <= 3)
        {
            _vm.AddActivity("That location can't be allowed (system folders and whole drives are always off-limits).", "!");
            return;
        }
        var list = ExtraFoldersList.Items.OfType<string>().ToList();
        if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        ExtraFoldersList.ItemsSource = list;
        QueueApply(PrivacyPage, "Allowed folders updated");
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ExtraFoldersList.SelectedItem is not string sel) return;
        ExtraFoldersList.ItemsSource = ExtraFoldersList.Items.OfType<string>().Where(x => x != sel).ToList();
        QueueApply(PrivacyPage, "Allowed folders updated");
    }

    private async Task ApplyPrivacyAsync(bool fromAuto)
    {
        var s = _app.Settings;
        var micBefore = s.MicrophoneConsent;
        s.MicrophoneConsent = MicConsentBox.IsChecked == true;
        s.RetainTranscripts = RetainBox.IsChecked == true;
        s.LaunchAtLogon = StartupBox.IsChecked == true;
        s.LogConversationText = LogTextBox.IsChecked == true;
        Log.IncludeContent = s.LogConversationText;
        s.GlobalShortcuts = ShortcutsBox.IsChecked == true;
        s.DisabledKnownFolders = FolderPermChecks.Children.OfType<CheckBox>().Where(c => c.IsChecked != true).Select(c => (string)c.Tag).ToList();
        s.AllowedFolders = ExtraFoldersList.Items.OfType<string>().ToList();
        s.BlockedApps = Lines(BlockedAppsBox.Text);
        s.EnableStoreHandoff = StoreHandoffBox.IsChecked == true;
        s.BlockedSites = Lines(BlockedSitesBox.Text).Select(VoxStride.Core.Policy.UserPermissions.Normalize).Where(x => x.Length > 0).Distinct().ToList();
        if (ScreenPolicyBox.SelectedItem is ComboBoxItem { Tag: string sp }) s.ScreenCapture = Enum.Parse<VoxStride.Core.Policy.ScreenCapturePolicy>(sp);
        s.UseMyBrowser = UseMyBrowserBox.IsChecked == true;
        s.Save();
        _app.Host!.Store.RetainTranscripts = s.RetainTranscripts;
        _app.Host.ApplyStartup(s.LaunchAtLogon);
        if (micBefore && !s.MicrophoneConsent) { await _app.Host.StopWakeAsync(); _app.Host.Conversation.SetMuted(true); }
        if (!micBefore && s.MicrophoneConsent) { _app.Host.Conversation.SetMuted(false); await _app.Host.StartWakeAsync(); }
    }

    private async Task RefreshRulesAsync()
    {
        var rules = await _app.Host!.Store.GetRulesAsync(CancellationToken.None);
        RulesList.ItemsSource = rules.Select(r => new ListBoxItem { Content = $"Organize (reversible): {r.Scope}", Tag = r.RuleId }).ToList();
    }

    private async void RevokeRule_Click(object sender, RoutedEventArgs e)
    {
        if (RulesList.SelectedItem is ListBoxItem { Tag: string id }) { await _app.Host!.Store.RevokeRuleAsync(id, CancellationToken.None); await _app.Host.Rules.RefreshAsync(CancellationToken.None); await RefreshRulesAsync(); }
    }

    private async void RevokeAll_Click(object sender, RoutedEventArgs e)
    {
        await _app.Host!.Store.RevokeAllRulesAsync(CancellationToken.None);
        await _app.Host.Rules.RefreshAsync(CancellationToken.None);
        await RefreshRulesAsync();
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        await _app.Host!.Store.ClearHistoryAsync(false, CancellationToken.None);
        _vm.AddActivity("History cleared. Undo data for recent file moves was kept.");
    }

    private async void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "This also removes undo information for past file moves. Continue?", "VoxStride", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await _app.Host!.Store.ClearHistoryAsync(true, CancellationToken.None);
        _vm.AddActivity("History and undo data cleared.");
    }

    // ---------- Diagnostics ----------
    private void RefreshDiagnostics_Click(object sender, RoutedEventArgs e) => RefreshDiagnostics();
    private void RefreshDiagnostics() => DiagnosticsText.Text = Diagnostics() + Environment.NewLine + DiagnosticsReport.Environment(_app.Settings, _app.Host) + Environment.NewLine + "Recent log:" + Environment.NewLine + RecentLog(60);

    private static string RecentLog(int lines)
    {
        try
        {
            DiagnosticsLog.Flush(TimeSpan.FromMilliseconds(500));
            using var fs = new FileStream(DiagnosticsLog.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            var all = r.ReadToEnd().Split('\n');
            return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)));
        }
        catch (Exception ex) { return "(log not readable: " + ex.Message + ")"; }
    }

    private string Diagnostics()
    {
        var h = _app.Host!;
        var p = System.Diagnostics.Process.GetCurrentProcess();
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"VoxStride {typeof(App).Assembly.GetName().Version}  ·  .NET {Environment.Version}  ·  {Environment.OSVersion}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Working set: {p.WorkingSet64 / 1048576.0:0.0} MB   Private: {p.PrivateMemorySize64 / 1048576.0:0.0} MB   Threads: {p.Threads.Count}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Active provider: {_app.Settings.ActiveProvider?.ToString() ?? "none"}   Model: {(_app.Settings.ActiveProvider is { } k ? _app.Settings.Models.GetValueOrDefault(k) : "-")}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Speech recognizer: {h.Recognizer.Name}   Cultures: {string.Join(", ", SpeechEnvironment.RecognizerCultures())}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Microphone: {h.MicrophoneLabel}   Devices: {string.Join(" | ", WaveInRecorder.Devices())}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Log: {DiagnosticsLog.FilePath}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Wake word: {(_app.Settings.WakeWordEnabled && _app.Settings.MicrophoneConsent ? "on" : "off")}   Mic consent: {_app.Settings.MicrophoneConsent}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"App catalog: {(h.Apps.IsReady ? h.Apps.Snapshot().Count + " apps" : "building")}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Desktop: {h.FileServices.Folders.Resolve(KnownFolder.Desktop)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Tools: {string.Join(", ", h.Registry.Definitions.Select(d => d.Name))}");
        if (h.Runs.LastLatency is { } lat)
        {
            sb.AppendLine("Last run timings (ms from commit):");
            foreach (var m in new[] { "t_ui_ack", "t_route", "t_provider_request", "t_first_provider_delta", "t_first_useful_action", "t_first_verified_result", "t_verified" })
                if (lat.Between("t_commit", m) is { } v) sb.AppendLine(CultureInfo.InvariantCulture, $"  {m,-24} {v,8:0.0}");
        }
        return sb.ToString();
    }
}

internal static class AutomationPropertiesHelper
{
    public static void SetName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);
}
