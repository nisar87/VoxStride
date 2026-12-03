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

    /// <summary>The Interactive 3D list: one card per character (picture, name, female/male, a short description, credit).
    /// Clicking a card uses that character straight away. The user's own imports can be removed; a validation character
    /// is labelled and never pre-selected.</summary>
    private void BuildInteractiveGallery(AppSettings s)
    {
        InteractiveGallery.Children.Clear();
        var all = InteractiveCharacters.All();
        if (all.Count == 0) { InteractiveGallery.Children.Add(new TextBlock { Text = "No Interactive 3D characters are installed yet.", TextWrapping = TextWrapping.Wrap }); return; }
        _cardTemplate ??= (ControlTemplate)XamlReader.Parse(CardTemplateXaml);
        foreach (var c in all)
        {
            var chosen = string.Equals(s.InteractiveCharacter, c.Id, StringComparison.OrdinalIgnoreCase);
            var card = new StackPanel { Width = 180 };
            var picture = new Border { Height = 170, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) };
            picture.SetResourceReference(Border.BackgroundProperty, "Vx.WindowBackground");
            if (c.Portrait is { } png)
                try { picture.Child = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(png)), Stretch = Stretch.Uniform }; }
                catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException) { }
            picture.Child ??= new TextBlock { Text = c.DisplayName[..1].ToUpperInvariant(), FontSize = 64, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.5 };
            card.Children.Add(picture);

            var title = new DockPanel();
            var badge = new TextBlock { Text = "✓ In use", FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Visibility = chosen ? Visibility.Visible : Visibility.Collapsed };
            badge.SetResourceReference(TextBlock.ForegroundProperty, "Vx.Accent");
            DockPanel.SetDock(badge, Dock.Right);
            title.Children.Add(badge);
            title.Children.Add(new TextBlock { Text = c.DisplayName, FontWeight = FontWeights.SemiBold, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis });
            card.Children.Add(title);
            card.Children.Add(Subtle(c.Gender == VoiceGender.Male ? "Male · male voices" : "Female · female voices", 11.5));
            card.Children.Add(new TextBlock { Text = c.ShortStyle, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) });
            if (c.ValidationOnly) card.Children.Add(new TextBlock { Text = "Technical test character — not artistically approved", TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Brushes.DarkOrange, Margin = new Thickness(0, 4, 0, 0) });
            if (c.Imported)
            {
                card.Children.Add(Subtle("Your own character · private to this PC", 11));
                var remove = new Button { Content = "Remove", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
                remove.SetResourceReference(StyleProperty, "PlainButton");
                remove.Click += (_, e) => { e.Handled = true; RemoveInteractive(c); };
                card.Children.Add(remove);
            }
            var credit = Subtle(c.Attribution, 10.5);
            credit.Margin = new Thickness(0, 6, 0, 0); credit.ToolTip = c.Attribution;
            card.Children.Add(credit);

            var rb = new RadioButton { GroupName = "InteractiveCharacter", Content = card, Tag = c.Id, IsChecked = chosen, Margin = new Thickness(0, 0, 12, 12), Template = _cardTemplate, VerticalAlignment = VerticalAlignment.Top };
            rb.Checked += (_, _) => badge.Visibility = Visibility.Visible;
            rb.Unchecked += (_, _) => badge.Visibility = Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetName(rb, $"{c.DisplayName}, {(c.Gender == VoiceGender.Male ? "male" : "female")}: {c.ShortStyle}. {c.Attribution}");
            InteractiveGallery.Children.Add(rb);
        }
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

    /// <summary>Keeps the chosen voice matching the active character (a male character never keeps a female voice).</summary>
    private void EnsureVoiceMatchesCharacter()
    {
        var s = _app.Settings;
        if (ActiveCharacter.Gender(s) is not { } g || _app.Host is null) return;
        var hasOpenAi = _app.Host.Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI)) is { Length: > 0 };
        var hasGemini = _app.Host.Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini)) is { Length: > 0 };
        if (VoiceGenders.Matching(s.CloudVoiceName, AvailableVoices(hasGemini, hasOpenAi), g) is not { } v || v == s.CloudVoiceName) return;
        Log.Info("tts", $"voice {s.CloudVoiceName} doesn't match the {g} character; using {v}");
        s.CloudVoiceName = v; s.Save();
        _app.Host.RefreshVoice();
    }

    /// <summary>After the user picks a voice: the character says a line in it, so the user knows which voice it is.</summary>
    private async System.Threading.Tasks.Task PreviewChosenVoiceAsync()
    {
        var s = _app.Settings;
        var who = ActiveCharacter.Name(s) ?? "your companion";
        var played = await _app.Host!.PreviewVoiceAsync(s.CloudVoiceName, $"Hi, I'm {who}. This is my new voice, {s.CloudVoiceName}.", System.Threading.CancellationToken.None);
        if (!played) ShowApplied($"Applied: voice {s.CloudVoiceName}. Add a Gemini or OpenAI key to hear natural voices.");
    }
}
