using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VoxStride.Contracts;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

/// <summary>Control Center sections, in navigation order.</summary>
public static class Pages
{
    public const int Overview = 0, Tasks = 1, Studio = 2, Providers = 3, Voice = 4, History = 5, Memory = 6, Integrations = 7, Privacy = 8, Appearance = 9, System = 10, FullControl = 11;
    public const int Count = 12;
}

/// <summary>Companion Studio, the Overview card and Appearance: animated previews and theme choice. Previews never run commands.</summary>
public partial class MainWindow
{
    private CharacterRig? _stageRig;
    private string? _overviewId;
    private CompanionMotion? _stageMotion;
    private DispatcherTimer? _stageTimer;
    private DateTime _stageStart;
    private double _stageVoiceUntil = -1, _stageMicUntil = -1;
    private CompanionCharacter? _studioSelected;
    private readonly Dictionary<string, (CharacterRig Rig, CompanionMotion Motion)> _gallery = [];

    private double StageNow => (DateTime.UtcNow - _stageStart).TotalSeconds;

    // ---------- Overview ----------

    private void RefreshOverview()
    {
        var s = _app.Settings;
        var ch = CompanionCharacters.Get(s.CompanionCharacter);
        // The picture is whoever is on screen now: the Signature/imported 3D character in Interactive mode, the user's own
        // picture, otherwise the classic character (owner bug 2026-12-04: it always showed the classic one, e.g. Sage).
        var interactive = ActiveCharacter.Interactive(s);
        var key = OverviewKey(s, ch, interactive);
        if (_overviewId != key)
        {
            OverviewStage.Content = OverviewPicture(s, ch, interactive);
            _overviewId = key;
        }
        OverviewName.Text = interactive is { } active ? active.FullName
            : s.CompanionImagePath is null ? ch.Name : $"{ch.Name} (your picture)";
        OverviewShow.Content = _app.CompanionShown ? "Bring the companion forward" : "Show the companion";
        var hour = DateTime.Now.Hour;
        OverviewGreeting.Text = (hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening") + (s.UserName is { Length: > 0 } who ? ", " + who : "") + " · your companion";
        var live = _app.Companion;
        OverviewMode.Text = !s.LiveMode ? "Mode: classic voice (say \"Hey VoxStride\")"
            : live is { IsOn: true } ? $"Live conversation: {Describe(live.State)}"
            : _app.Host?.CanTalkLive == true ? "Live conversation: ready, not started" : "Live conversation: needs a Gemini or OpenAI key";
        OverviewProvider.Text = $"AI for tasks: {(s.ActiveProvider?.ToString() ?? "local commands only")}";
        OverviewMic.Text = !s.MicrophoneConsent ? "Microphone: not allowed yet (Privacy and security)" : $"Microphone: {s.MicrophoneName ?? "Windows default"}{(live?.MicMuted == true ? " (muted)" : "")}";
        OverviewTalk.Content = live is { IsOn: true } ? "Stop talking" : "Start talking";
    }

    /// <summary>Identifies the Overview picture, so it is redrawn only when the character on screen changes.</summary>
    internal static string OverviewKey(AppSettings s, CompanionCharacter ch, InteractiveCharacterInfo? interactive) =>
        interactive is { } i ? "3d:" + i.Id
        : s.CompanionImagePath is { } pic ? "picture:" + pic
        : "2d:" + ch.Id + ":" + s.CharacterMode;

    private FrameworkElement OverviewPicture(AppSettings s, CompanionCharacter ch, InteractiveCharacterInfo? interactive)
    {
        var file = interactive is { } i ? i.Portrait : s.CompanionImagePath;
        if (file is not null && File.Exists(file))
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(file);
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // the file isn't kept open
                bmp.DecodePixelHeight = 600;
                bmp.EndInit();
                bmp.Freeze();
                return new Image { Source = bmp, Width = 240, Height = 300, Stretch = Stretch.Uniform };
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or InvalidOperationException) { }
        if (interactive is { } noPortrait)
            return new TextBlock { Text = noPortrait.DisplayName[..1].ToUpperInvariant(), FontSize = 96, FontWeight = FontWeights.SemiBold, Opacity = 0.5,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 240, Height = 300, TextAlignment = TextAlignment.Center, Padding = new Thickness(0, 90, 0, 0) };
        // A still portrait: drawn once into a small bitmap, so the vector art and its effects aren't kept alive.
        var rig = CharacterRig.LoadCopy(ch.Id, s.CharacterMode == "premium");
        Pose(rig, new CompanionMotion { Style = ch.Style }, CompanionState.Listening, smile: true);
        return new Image { Source = Snapshot(rig.Visual, 240, 300, 0.75), Width = 240, Height = 300 };
    }

    private static System.Windows.Media.Imaging.BitmapSource Snapshot(FrameworkElement visual, double w, double h, double scale)
    {
        var dpi = 96 * scale * 1.5; // sharp on high-DPI screens at the Overview's size
        visual.Measure(new Size(w, h));
        visual.Arrange(new Rect(0, 0, w, h));
        visual.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w * dpi / 96), (int)(h * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private static string Describe(CompanionState s) => s switch
    {
        CompanionState.Listening => "listening", CompanionState.Hearing => "hearing you", CompanionState.Thinking => "thinking",
        CompanionState.Speaking => "talking", CompanionState.Working => "working", CompanionState.AwaitingYes => "waiting for your OK",
        CompanionState.Connecting or CompanionState.Reconnecting => "connecting", CompanionState.Error => "couldn't connect", _ => "off",
    };

    private async void OverviewTalk_Click(object sender, RoutedEventArgs e) { await _app.ToggleCompanionAsync(); RefreshOverview(); }
    private void OverviewShow_Click(object sender, RoutedEventArgs e) { _app.ShowCompanion(); RefreshOverview(); }
    private void OverviewStudio_Click(object sender, RoutedEventArgs e) => ShowPage(Pages.Studio);

    /// <summary>Poses a preview rig once (no timer), e.g. a friendly resting smile.</summary>
    private static void Pose(CharacterRig rig, CompanionMotion m, CompanionState state, bool smile)
    {
        m.OnState(state, 0);
        if (smile) m.OnAssistantText("glad", false, 0);
        CompanionPose p = default;
        for (var t = 0.0; t < 2.5; t += 0.1) p = m.Update(t, 0, 0);
        rig.Apply(p, 1, new Pt(0, 0.5), 0.9);
    }

    // ---------- Companion Studio ----------

    private int _studioBuild;   // bumped to stop a build in progress (the user left the tab, or the style changed)

    /// <summary>
    /// Shows the Companions page at once and builds its previews afterwards (owner report 2026-12-15: the tab did nothing
    /// for a long time after a click). The page paints first, then the large preview, then the cards one by one, each
    /// in its own dispatcher slice, so clicks and painting go on in between. Leaving the tab stops the build; coming
    /// back continues where it stopped. WPF visuals can only be made on the window's thread, so "in the background"
    /// means at background priority between other work, not on another thread.
    /// </summary>
    private async void ShowStudio()
    {
        var build = ++_studioBuild;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _stageTimer ??= new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _stageTimer.Tick -= StageTick;
            _stageTimer.Tick += StageTick;
            await Dispatcher.Yield(DispatcherPriority.Background);            // let the page and the tab highlight paint first
            if (build != _studioBuild) return;
            SelectStudio(_studioSelected ?? CompanionCharacters.Get(_app.Settings.CompanionCharacter));
            _stageTimer.Start();
            var stageMs = sw.ElapsedMilliseconds;
            var added = 0;
            foreach (var ch in CompanionCharacters.All)
            {
                if (_gallery.ContainsKey(ch.Id)) continue;
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (build != _studioBuild) return;
                AddGalleryCard(ch);
                added++;
            }
            if (added > 0) Log.Info("ui", $"companions page: preview ready after {stageMs} ms, {added} character cards after {sw.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) { Log.Warn("ui", "building the Companions previews failed", ex); }
    }

    /// <summary>Stops the previews and lets their art be freed (when the Studio is left or the window hidden).</summary>
    private void HideStudio()
    {
        _studioBuild++;   // stop a preview build in progress
        _stageTimer?.Stop();
        if (IsVisible) return;
        StudioGallery.Items.Clear(); _gallery.Clear();
        StudioStage.Content = null; _stageRig = null; _stageMotion = null;
        OverviewStage.Content = null; _overviewId = null;
    }

    /// <summary>Adds one character's card to the Studio gallery (its own animated preview).</summary>
    private void AddGalleryCard(CompanionCharacter ch)
    {
        {
            var rig = CharacterRig.LoadCopy(ch.Id, _app.Settings.CharacterMode == "premium");
            var motion = new CompanionMotion(ch.Id.GetHashCode()) { Style = ch.Style };
            Pose(rig, motion, CompanionState.Listening, smile: false);
            _gallery[ch.Id] = (rig, motion);
            var art = new Viewbox { Width = 110, Height = 132, Child = new ContentControl { Width = 240, Height = 300, Content = rig.Visual, Focusable = false } };
            var label = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            label.Children.Add(new TextBlock { Text = ch.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center });
            var tag = new TextBlock { Text = ch.Tagline, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            tag.SetResourceReference(TextBlock.ForegroundProperty, "Vx.SubtleText");
            label.Children.Add(tag);
            var stack = new StackPanel(); stack.Children.Add(art); stack.Children.Add(label);
            var card = new Button { Content = stack, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(8), Width = 140, Tag = ch, Cursor = System.Windows.Input.Cursors.Hand };
            card.SetResourceReference(StyleProperty, "Chip");
            AutomationPropertiesSetName(card, $"{ch.Name}, {ch.Tagline}");
            card.Click += (_, _) => SelectStudio(ch);
            card.MouseEnter += (_, _) => { motion.OnState(CompanionState.Connecting, StageNow); motion.OnState(CompanionState.Listening, StageNow); _hovered = ch.Id; };
            card.MouseLeave += (_, _) => { if (_hovered == ch.Id) _hovered = null; };
            card.SetResourceReference(BorderBrushProperty, _studioSelected?.Id == ch.Id ? "Vx.Accent" : "Vx.Border");
            StudioGallery.Items.Add(card);
        }
    }

    private string? _hovered;
    private string? _lastQuality;
    private static void AutomationPropertiesSetName(DependencyObject o, string name) => System.Windows.Automation.AutomationProperties.SetName(o, name);

    private void SelectStudio(CompanionCharacter ch)
    {
        _studioSelected = ch;
        foreach (Button b in StudioGallery.Items.OfType<Button>())
            b.SetResourceReference(BorderBrushProperty, b.Tag is CompanionCharacter c && c.Id == ch.Id ? "Vx.Accent" : "Vx.Border");
        if (_stageRig?.Id != CharacterRig.Key(ch.Id, _app.Settings.CharacterMode == "premium"))
        {
            _stageRig = CharacterRig.LoadCopy(ch.Id, _app.Settings.CharacterMode == "premium");
            StudioStage.Content = _stageRig.Visual;
            _stageMotion = new CompanionMotion(Environment.TickCount) { Style = ch.Style };
            _stageStart = DateTime.UtcNow;
            _stageMotion.OnState(CompanionState.Connecting, 0);
            _stageMotion.OnState(CompanionState.Listening, 0.01);   // says hello when chosen
        }
        StudioName.Text = ch.Name;
        StudioTagline.Text = $"{ch.Tagline} · voice {ch.Voice} · {char.ToUpperInvariant(ch.Personality[0])}{ch.Personality[1..]}.";
        CharacterBox.SelectedItem = ch;
    }

    private void StageTick(object? sender, EventArgs e)
    {
        if (!IsVisible || StudioPage.Visibility != Visibility.Visible) { _stageTimer?.Stop(); return; }
        if (_stageRig is null || _stageMotion is null) return;
        var t = StageNow;
        // demo voice: a natural-looking syllable pattern (the real companion uses the real audio)
        var voice = t < _stageVoiceUntil ? Math.Max(0, 0.15 + 0.35 * Math.Sin(t * 9.1) * Math.Sin(t * 3.7) + 0.2 * Math.Sin(t * 17)) : 0;
        var bright = 0.3 + 0.3 * Math.Sin(t * 5.3);
        var mic = t < _stageMicUntil ? Math.Abs(Math.Sin(t * 6)) * (Math.Sin(t * 0.9) > -0.3 ? 0.4 : 0) : 0;
        if (_stageVoiceUntil > 0 && t >= _stageVoiceUntil) { _stageVoiceUntil = -1; _stageMotion.OnState(CompanionState.Listening, t); }
        if (_stageMicUntil > 0 && t >= _stageMicUntil) { _stageMicUntil = -1; _stageMotion.OnState(CompanionState.Listening, t); }
        var p = _stageMotion.Update(t, voice, mic, bright);
        var blink = (t % 4.3) < 0.13 ? 0.12 : p.Lid;
        _stageRig.Apply(p, blink, p.Look ?? new Pt(Math.Sin(t * 0.4) * 1.5, 0.5), 0.9);
        if (_hovered is { } id && _gallery.TryGetValue(id, out var g))
        {
            var gp = g.Motion.Update(t, 0, 0);
            g.Rig.Apply(gp, (t % 3.7) < 0.13 ? 0.12 : gp.Lid, gp.Look ?? new Pt(0, 0.5), 0.9);
        }
    }

    private void StudioDemo_Click(object sender, RoutedEventArgs e)
    {
        if (_stageMotion is not { } m || sender is not Button { Tag: string what }) return;
        var t = StageNow;
        _stageVoiceUntil = -1; _stageMicUntil = -1;
        switch (what)
        {
            case "greet": m.OnState(CompanionState.Connecting, t); m.OnState(CompanionState.Listening, t); m.OnAssistantText("Hi there!", true, t); break;
            case "speak": m.OnState(CompanionState.Speaking, t); m.OnAssistantText("So here's the plan, it's actually pretty simple.", true, t); _stageVoiceUntil = t + 4; break;
            case "listen": m.OnState(CompanionState.Hearing, t); _stageMicUntil = t + 4; break;
            case "think": m.OnState(CompanionState.Thinking, t); break;
            case "work": m.OnState(CompanionState.Working, t); m.OnToolStarted(t); break;
            case "celebrate": m.OnState(CompanionState.Listening, t); m.OnToolFinished(true, true, t); break;
            case "laugh": m.OnState(CompanionState.Speaking, t); m.OnAssistantText("Haha, that's a good one!", true, t); _stageVoiceUntil = t + 2; break;
            case "thanks": m.OnState(CompanionState.Listening, t); m.OnUserText("thank you so much, you're the best", t); break;
            case "sleep": m.SleepNow(t); break;
            case "voice": TestVoice_Click(sender, e); break;
        }
    }

    /// <summary>"Use this character": the one explicit choice on the Studio page (picking in the list only previews).</summary>
    private async void StudioUse_Click(object sender, RoutedEventArgs e)
    {
        StudioApply(fromAuto: false);
        await ApplyVoiceAsync(fromAuto: false);   // switches to the chosen character (and its voice)
        if (CharacterBox.SelectedItem is CompanionCharacter ch) ShowApplied($"Applied: character {ch}");
    }

    private void StudioApply(bool fromAuto)
    {
        var s = _app.Settings;
        s.CompanionScale = Math.Round(StudioSizeSlider.Value, 2);
        s.CompanionOpacity = Math.Round(StudioOpacitySlider.Value, 2);
        _app.ApplyCompanionLook();
    }

    // ---------- Appearance ----------

    private void BuildThemeCards()
    {
        ThemeCards.Items.Clear();
        foreach (var (id, name, description) in ThemeManager.Themes)
        {
            var resolved = ThemeManager.Resolve(id);
            var dict = ThemeManager.Dictionary(resolved);
            var swatch = new Border { Height = 64, CornerRadius = new CornerRadius(10), Background = (Brush)dict["Vx.WindowBackground"], BorderBrush = (Brush)dict["Vx.Border"], BorderThickness = new Thickness(1) };
            var inner = new Border { Margin = new Thickness(12, 18, 12, 18), CornerRadius = new CornerRadius(14), Background = (Brush)dict["Vx.Surface"], BorderBrush = (Brush)dict["Vx.Border"], BorderThickness = new Thickness(1) };
            inner.Child = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = (Brush)dict["Vx.MicOrb"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 0, 0) };
            swatch.Child = inner;
            var stack = new StackPanel { Width = 190 };
            stack.Children.Add(swatch);
            stack.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 8, 0, 0) });
            var d = new TextBlock { Text = description, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 0, 0) };
            d.SetResourceReference(TextBlock.ForegroundProperty, "Vx.SubtleText");
            stack.Children.Add(d);
            var card = new Button { Content = stack, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10), Tag = id };
            card.SetResourceReference(StyleProperty, "Chip");
            card.SetResourceReference(BorderBrushProperty, (_app.Settings.Theme ?? "signature-dark") == id ? "Vx.Accent" : "Vx.Border");
            AutomationPropertiesSetName(card, $"{name} theme");
            card.Click += (_, _) =>
            {
                _app.Settings.Theme = id;
                _app.Settings.Save();
                ThemeManager.Apply(id);
                ShowApplied($"Applied: {name} theme");
                BuildThemeCards();
            };
            ThemeCards.Items.Add(card);
        }
    }

    private void ApplyAppearance()
    {
        var s = _app.Settings;
        s.AnimationIntensity = Math.Round(IntensitySlider.Value, 2);
        s.ReducedMotion = ReducedMotionBox.IsChecked == true;
        s.CompanionAlwaysOnTop = OnTopBox.IsChecked == true;
        s.CompanionShowsTaskTitles = TaskTitlesBox.IsChecked == true;
        s.CinematicQuality = (QualityBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        s.InteractiveMovementLevel = (MovementLevelBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "active";
        s.InteractiveIdleAnimations = IdleAnimationsBox.IsChecked == true;
        // Conversation Style belongs to the character shown in the panel (read before the character choice below changes it)
        if (_styleFor is { } styled && ConversationStyleBox.SelectedItem is ComboBoxItem { Tag: string st })
        {
            s.CharacterStyles[styled] = st;
            s.CharacterNicknamesOff.RemoveAll(x => string.Equals(x, styled, StringComparison.OrdinalIgnoreCase));
            if (NicknamesBox.IsChecked != true) s.CharacterNicknamesOff.Add(styled);
        }
        s.InteractiveCharacter = _galleryButtons.FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? s.InteractiveCharacter;
        s.CharacterMode = ModeInteractive.IsChecked == true ? "interactive" : "classic";
        // a new quality rebuilds the character once, with the character and mode already chosen (never the old one first)
        if (s.CinematicQuality != _lastQuality) { _lastQuality = s.CinematicQuality; _app.RestartCinematic(); }
        s.Save();
        var voiceBefore = s.CloudVoiceName;
        var characterBefore = _lastAppliedCharacter; _lastAppliedCharacter = s.CharacterMode + ":" + s.InteractiveCharacter;
        ApplyCharacterVoice();                                   // the character's own voice: the user's choice for it, else the recommended one
        if (voiceBefore != s.CloudVoiceName) { _loadingUi++; try { LoadSettingsIntoUiCore(); } finally { _loadingUi--; } }
        _app.ApplyCompanionLook();
        _app.RefreshTaskCue();
        ModeStatus.Text = _app.CinematicStatusText();
        _ = _app.CharacterIdentityChangedAsync(greet: characterBefore is not null && characterBefore != _lastAppliedCharacter);
        RefreshConversationStyleUi();
    }
    private string? _lastAppliedCharacter;
    private string? _styleFor;

    /// <summary>Shows Conversation Style and affectionate names for the chosen 3D character when it has a persona (Scarlett).</summary>
    private void RefreshConversationStyleUi()
    {
        var s = _app.Settings;
        var c = s.CharacterMode == "interactive" ? InteractiveCharacters.Find(s.InteractiveCharacter) : null;
        _styleFor = c?.Persona is not null ? c.Id : null;
        ConversationStylePanel.Visibility = _styleFor is null ? Visibility.Collapsed : Visibility.Visible;
        if (c?.Persona is null) return;
        _loadingUi++;
        try
        {
            ConversationStyleLabel.Text = c.DisplayName + "'s style";
            var style = ActiveCharacter.Style(s, c).ToString();
            ConversationStyleBox.SelectedItem = ConversationStyleBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == style);
            NicknamesBox.IsChecked = ActiveCharacter.Nicknames(s, c);
        }
        finally { _loadingUi--; }
    }



    /// <summary>Loads the Studio and Appearance controls from the settings.</summary>
    private void LoadStudioSettings()
    {
        var s = _app.Settings;
        StudioSizeSlider.Value = s.CompanionScale;
        StudioOpacitySlider.Value = s.CompanionOpacity;
        IntensitySlider.Value = s.AnimationIntensity;
        ReducedMotionBox.IsChecked = s.ReducedMotion;
        OnTopBox.IsChecked = s.CompanionAlwaysOnTop;
        TaskTitlesBox.IsChecked = s.CompanionShowsTaskTitles;
        OsMotionText.Text = SystemParameters.ClientAreaAnimation
            ? "Windows animations are on."
            : "Windows animations are off (Settings › Accessibility › Visual effects), so VoxStride already uses reduced motion.";
        ModeClassic.IsChecked = s.CharacterMode != "interactive";
        ModeInteractive.IsChecked = s.CharacterMode == "interactive";
        BuildInteractiveGallery(s);
        QualityBox.SelectedItem = QualityBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.CinematicQuality) ?? QualityBox.Items[0];
        MovementLevelBox.SelectedItem = MovementLevelBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.InteractiveMovementLevel) ?? MovementLevelBox.Items[2];
        IdleAnimationsBox.IsChecked = s.InteractiveIdleAnimations;
        RefreshConversationStyleUi();
        _lastQuality = s.CinematicQuality;
        ModeStatus.Text = _app.CinematicStatusText();
        // previews are rebuilt in the new style next time they're shown
        _studioBuild++;
        StudioGallery.Items.Clear(); _gallery.Clear(); _overviewId = null; _stageRig = null;
    }
}
