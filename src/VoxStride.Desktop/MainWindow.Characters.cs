using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using VoxStride.Contracts;
using VoxStride.Providers;

namespace VoxStride.Desktop;

/// <summary>Interactive 3D character list, importing a character under a name the user gives it, and voices that match
/// the character (female characters get female voices, male characters male voices).</summary>
public partial class MainWindow
{
    // a radio button drawn as a card: accent border when chosen, focus ring for the keyboard
    private const string CardTemplateXaml = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RadioButton">
          <Border x:Name="B" CornerRadius="12" BorderThickness="2" Padding="10" Background="{DynamicResource Vx.Surface}" BorderBrush="{DynamicResource Vx.Border}" Cursor="Hand">
            <ContentPresenter />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="{DynamicResource Vx.SubtleText}" /></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="{DynamicResource Vx.SubtleText}" /></Trigger>
            <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="{DynamicResource Vx.Accent}" /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """;
    private static ControlTemplate? _cardTemplate;

    private readonly System.Collections.Generic.List<RadioButton> _galleryButtons = [];

    /// <summary>The Interactive 3D list in three groups: VoxStride Signature characters (official), other characters (third-party,
    /// credited) and the user's own. Each card: picture, name, female/male, personality, description and licence/credit.
    /// Clicking a card uses that character straight away. Own imports can be removed; a validation character is labelled.</summary>
    private void BuildInteractiveGallery(AppSettings s)
    {
        InteractiveGallery.Children.Clear(); _galleryButtons.Clear();
        var all = InteractiveCharacters.All();
        if (all.Count == 0) { InteractiveGallery.Children.Add(new TextBlock { Text = "No Interactive 3D characters are installed yet.", TextWrapping = TextWrapping.Wrap }); return; }
        _cardTemplate ??= (ControlTemplate)XamlReader.Parse(CardTemplateXaml);
        var inUse = InteractiveCharacters.FindOrDefault(s.InteractiveCharacter)?.Id;
        foreach (var (title, note, items) in new[]
        {
            ("VoxStride Signature characters", "VoxStride's own characters. Use them freely inside VoxStride.", all.Where(c => c.Official).ToList()),
            ("Other characters", "Made by other creators, shared under their own licences (credited on each card).", all.Where(c => c.ThirdParty).ToList()),
            ("Your characters", "Imported by you and kept private on this PC.", all.Where(c => c.Imported).ToList()),
        })
        {
            if (items.Count == 0) continue;
            InteractiveGallery.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 6, 0, 0) });
            InteractiveGallery.Children.Add(Subtle(note, 11.5));
            var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            foreach (var c in items) wrap.Children.Add(CharacterCard(c, string.Equals(inUse, c.Id, StringComparison.OrdinalIgnoreCase)));
            InteractiveGallery.Children.Add(wrap);
        }
    }

    private RadioButton CharacterCard(InteractiveCharacterInfo c, bool chosen)
    {
        var card = new StackPanel { Width = 190 };
        var picture = new Border { Height = 200, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) };
        picture.SetResourceReference(Border.BackgroundProperty, "Vx.WindowBackground");
        if (c.Portrait is { } png)
            try { picture.Child = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(png)), Stretch = Stretch.Uniform }; }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException) { }
        picture.Child ??= new TextBlock { Text = c.DisplayName[..1].ToUpperInvariant(), FontSize = 64, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.5 };
        card.Children.Add(picture);

        var head = new DockPanel();
        var badge = new TextBlock { Text = "✓ In use", FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Visibility = chosen ? Visibility.Visible : Visibility.Collapsed };
        badge.SetResourceReference(TextBlock.ForegroundProperty, "Vx.Accent");
        DockPanel.SetDock(badge, Dock.Right);
        head.Children.Add(badge);
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        name.Inlines.Add(new System.Windows.Documents.Run(c.DisplayName) { FontWeight = FontWeights.SemiBold, FontSize = 16 });
        if (c.Edition is { } ed) name.Inlines.Add(new System.Windows.Documents.Run("  " + ed) { FontSize = 12 });
        head.Children.Add(name);
        card.Children.Add(head);
        var gender = c.Gender == VoiceGender.Male ? "Male" : "Female";
        card.Children.Add(Subtle(c.GenderLabel ?? gender, 11.5));
        if (c.Tagline is { } tag) card.Children.Add(new TextBlock { Text = tag, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        card.Children.Add(new TextBlock { Text = c.Personality ?? c.ShortStyle, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        if (c.Personality is not null) { var look = Subtle(c.ShortStyle, 11); look.Margin = new Thickness(0, 4, 0, 0); card.Children.Add(look); }
        if (c.DefaultVoice is { } v) card.Children.Add(Subtle("Voice: " + v + " (you can choose another)", 11));
        if (c.ValidationOnly) card.Children.Add(new TextBlock { Text = "Technical test character — not artistically approved", TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Brushes.DarkOrange, Margin = new Thickness(0, 4, 0, 0) });
        if (c.Imported)
        {
            var remove = new Button { Content = "Remove", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            remove.SetResourceReference(StyleProperty, "PlainButton");
            remove.Click += (_, e) => { e.Handled = true; RemoveInteractive(c); };
            card.Children.Add(remove);
        }
        var credit = Subtle(c.Official ? "Official VoxStride character" : c.Attribution, 10.5);
        credit.Margin = new Thickness(0, 6, 0, 0); credit.ToolTip = c.Attribution;
        card.Children.Add(credit);

        var rb = new RadioButton { GroupName = "InteractiveCharacter", Content = card, Tag = c.Id, IsChecked = chosen, Margin = new Thickness(0, 0, 12, 12), Template = _cardTemplate, VerticalAlignment = VerticalAlignment.Top };
        rb.Checked += (_, _) => badge.Visibility = Visibility.Visible;
        rb.Unchecked += (_, _) => badge.Visibility = Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(rb, $"{c.FullName}, {gender.ToLowerInvariant()}{(c.Tagline is { } t ? ", " + t : "")}. {c.Attribution}");
        _galleryButtons.Add(rb);
        return rb;
    }

    private static TextBlock Subtle(string text, double size)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = new Thickness(0, 2, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Vx.SubtleText");
        return t;
    }

    private void ImportInteractive_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "VRM avatar (*.vrm)|*.vrm", Title = "Import a VRM character" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var m = VoxStride.Core.Avatar.AvatarModel.Load(File.ReadAllBytes(dlg.FileName));
            var lic = $"\"{m.Meta.Name}\" by {string.Join(", ", m.Meta.Authors.DefaultIfEmpty("unknown"))}\nLicence: {m.Meta.LicenseUrl ?? "not stated"}\nCommercial use: {m.Meta.CommercialUsage}; redistribution {(m.Meta.AllowRedistribution ? "allowed" : "not allowed")}; credit: {m.Meta.CreditNotation}.";
            var notes = m.Warnings.Count > 0 ? "\n\nNotes:\n• " + string.Join("\n• ", m.Warnings.Take(6)) : "";
            if (MessageBox.Show(this, $"{lic}{notes}\n\nUse this character only if you have the right to (it's yours, or its licence allows it). It stays private on this PC. Import it?", "VoxStride", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            if (AskCharacterName(InteractiveCharacters.CleanName(m.Meta.Name)) is not { } named) return;
            var c = InteractiveCharacters.Import(dlg.FileName, named.Name, named.Gender);
            _app.Settings.InteractiveCharacter = c.Id;
            _app.Settings.CharacterMode = "interactive";
            ModeInteractive.IsChecked = true;
            ApplyAppearance();                                   // uses it now, with a voice that matches
            BuildInteractiveGallery(_app.Settings);
            ShowApplied($"Applied: {c.DisplayName} added and now on your desktop");
        }
        catch (VoxStride.Core.Avatar.AvatarFormatException ex) { MessageBox.Show(this, "This file can't be used: " + ex.Message, "VoxStride"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, "The file couldn't be read: " + ex.Message, "VoxStride"); }
    }

    private void RemoveInteractive(InteractiveCharacterInfo c)
    {
        if (MessageBox.Show(this, $"Remove {c.DisplayName}? Its copy on this PC is deleted (your original file is not touched).", "VoxStride", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var wasInUse = string.Equals(_app.Settings.InteractiveCharacter, c.Id, StringComparison.OrdinalIgnoreCase);
        if (wasInUse)
        {
            _app.Settings.InteractiveCharacter = InteractiveCharacters.All().FirstOrDefault(x => x.Id != c.Id && !x.ValidationOnly)?.Id;
            _app.Settings.Save();
            _app.ApplyCompanionLook();                           // the window lets go of the model before its folder goes
        }
        try { InteractiveCharacters.Remove(c); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowApplied("Couldn't remove it: " + ex.Message, problem: true); return; }
        if (wasInUse) ApplyAppearance();
        BuildInteractiveGallery(_app.Settings);
        ShowApplied($"Removed {c.DisplayName}");
    }

    /// <summary>Asks what the new character is called (and whether it's female or male, for its voice). Null if cancelled.</summary>
    private (string Name, VoiceGender Gender)? AskCharacterName(string suggested)
    {
        var w = new Window { Title = "Name your character", Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        w.SetResourceReference(BackgroundProperty, "Vx.WindowBackground");
        var panel = new StackPanel { Margin = new Thickness(20), Width = 340 };
        panel.Children.Add(new TextBlock { Text = "What is this character's name?", FontWeight = FontWeights.SemiBold, FontSize = 14 });
        panel.Children.Add(Subtle("This name is shown everywhere and the character uses it when it talks to you.", 11.5));
        var box = new TextBox { Text = suggested, Margin = new Thickness(0, 10, 0, 0), MaxLength = 30, FontSize = 14 };
        System.Windows.Automation.AutomationProperties.SetName(box, "Character name");
        panel.Children.Add(box);
        panel.Children.Add(new TextBlock { Text = "Voice", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        var female = new RadioButton { Content = "Female (female voices)", IsChecked = true, GroupName = "g" };
        var male = new RadioButton { Content = "Male (male voices)", GroupName = "g", Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(female); panel.Children.Add(male);
        var error = new TextBlock { Foreground = Brushes.IndianRed, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = "Add character", IsDefault = true, Padding = new Thickness(14, 4, 14, 4) };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 4, 14, 4) };
        cancel.SetResourceReference(StyleProperty, "PlainButton");
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        ok.Click += (_, _) =>
        {
            if (InteractiveCharacters.CleanName(box.Text).Length == 0) { error.Text = "Please type a name."; error.Visibility = Visibility.Visible; return; }
            w.DialogResult = true;
        };
        w.Content = panel;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() != true) return null;
        return (InteractiveCharacters.CleanName(box.Text), male.IsChecked == true ? VoiceGender.Male : VoiceGender.Female);
    }

    /// <summary>The voices that can be offered now (by the keys present), in list order.</summary>
    private System.Collections.Generic.List<string> AvailableVoices(bool hasGemini, bool hasOpenAi) =>
        (hasGemini ? GeminiVoice.Voices : Array.Empty<string>()).Concat(hasOpenAi || !hasGemini ? OpenAIVoice.Voices : Array.Empty<string>()).ToList();

    private (bool Gemini, bool OpenAi) VoiceKeys() =>
        (_app.Host!.Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini)) is { Length: > 0 },
         _app.Host.Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI)) is { Length: > 0 });

    /// <summary>When the character changes: its voice is the user's own choice for that character, else the recommended one.</summary>
    private void ApplyCharacterVoice()
    {
        var s = _app.Settings;
        if (_app.Host is null) return;
        var (g, o) = VoiceKeys();
        if (ActiveCharacter.Voice(s, AvailableVoices(g, o)) is not { } v || v == s.CloudVoiceName) return;
        Log.Info("tts", $"character voice {s.CloudVoiceName} → {v}");
        s.CloudVoiceName = v; s.Save();
        _app.Host.RefreshVoice();
    }

    /// <summary>All voices, the recommended one first, then the character's own gender, then the others (any can be chosen).</summary>
    private void FillVoiceList(bool hasGemini, bool hasOpenAi)
    {
        var s = _app.Settings;
        var voices = AvailableVoices(hasGemini, hasOpenAi);
        var rec = ActiveCharacter.Recommended(s, voices);
        var gender = ActiveCharacter.Gender(s);
        var who = ActiveCharacter.Name(s) ?? "your companion";
        string G(string v) => VoiceGenders.Of(v) == VoiceGender.Male ? "male" : "female";
        var ordered = voices.OrderBy(v => v == rec ? 0 : gender is { } g && VoiceGenders.Of(v) == g ? 1 : 2).ToList();
        CloudVoiceBox.ItemsSource = ordered.Select(v => new ComboBoxItem
        {
            Content = (v == rec ? "★ Recommended for " + who + ": " : "") + GeminiVoice.Describe(v) + $" ({G(v)})",
            Tag = v,
        }).ToList();
        CloudVoiceBox.SelectedItem = CloudVoiceBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.CloudVoiceName) ?? CloudVoiceBox.Items[0];
        CloudVoiceBox.ToolTip = $"Voice for {who}. Any voice can be chosen; picking one plays a short sample and is remembered for {who}.";
        // samples for this list are made in the background (the picked voice first, then the list order), so picking plays at once
        _app.Host?.PrefetchVoiceSamples([s.CloudVoiceName, .. ordered.Where(v => v != s.CloudVoiceName)]);
    }

    /// <summary>The user picked a voice: remember it for this character (kept across restarts and character switches).</summary>
    private void RememberCharacterVoice()
    {
        var s = _app.Settings;
        if (ActiveCharacter.VoiceKey(s) is not { } key) return;
        s.CharacterVoices[key] = s.CloudVoiceName; s.Save();
    }

    private System.Threading.CancellationTokenSource? _previewCts;

    /// <summary>After the user picks a voice: play its sample (saved: at once; otherwise made now, with a loading bar).
    /// A newer pick cancels this one at once instead of waiting behind it.</summary>
    private async System.Threading.Tasks.Task PreviewChosenVoiceAsync()
    {
        var s = _app.Settings;
        RememberCharacterVoice();
        _previewCts?.Cancel();
        var cts = _previewCts = new System.Threading.CancellationTokenSource();
        var voice = s.CloudVoiceName;
        try
        {
            var r = await _app.Host!.PreviewVoiceAsync(voice, () => Dispatcher.Invoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                VoiceSampleProgress.Visibility = Visibility.Visible; VoiceSampleText.Text = $"Loading {voice}… (first time only)";
            }), cts.Token);
            if (cts.IsCancellationRequested) return;
            if (r == AppHost.PreviewResult.NoKey) ShowApplied($"Applied: voice {voice}. Add a Gemini or OpenAI key to hear natural voices.");
            else if (r == AppHost.PreviewResult.Failed) ShowApplied($"Applied: voice {voice}. Its sample couldn't be loaded right now (the voice service didn't answer); try again in a minute.", problem: true);
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts)) { VoiceSampleProgress.Visibility = Visibility.Collapsed; VoiceSampleText.Text = ""; }
        }
    }
}
