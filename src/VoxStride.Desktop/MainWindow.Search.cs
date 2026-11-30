using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VoxStride.Desktop;

/// <summary>Searchable settings: type a word ("microphone", "theme", "key") and jump to the section that has it.</summary>
public partial class MainWindow
{
    private sealed record SearchItem(string Label, int Page, string Keywords)
    {
        public override string ToString() => Label;
    }

    private static readonly SearchItem[] SearchIndex =
    [
        new("Talk, status and recent activity", Pages.Overview, "home overview start talking companion show status activity command run"),
        new("Background tasks, approvals, workflows and usage", Pages.Tasks, "tasks task background pause resume cancel retry priority approvals permission waiting workflow library usage cost tokens evidence steps undo"),
        new("Choose a character", Pages.Studio, "character nova ayaan zara kai sage rehan studio gallery look"),
        new("3D preview, colours and your own avatar", Pages.Studio, "3d cinematic preview rotate zoom colour color hair eyes outfit photo palette import vrm avatar model custom create companion"),
        new("Companion size and fade", Pages.Studio, "size scale opacity fade transparency desktop position"),
        new("Voice and personality of the character", Pages.Studio, "voice personality natural human tone"),
        new("AI provider, models and API keys", Pages.Providers, "ai provider model claude gemini openai ollama api key backup usage budget cost"),
        new("Microphone, speech recognition and wake word", Pages.Voice, "microphone mic speech recognition wake word hey voxstride sensitivity dictation engine cloud speech"),
        new("Live conversation and interruptions", Pages.Voice, "live conversation gemini headset speakers interrupt barge idle minutes listening"),
        new("History and undo", Pages.History, "history activity undo runs diagnostics report log"),
        new("Your name and memories", Pages.Memory, "memory remember forget name personal"),
        new("Browser extension and Twitch", Pages.Integrations, "browser extension edge chrome twitch stream chat co-host integrations"),
        new("Permissions, folders and blocked apps", Pages.Privacy, "privacy permissions folders desktop documents downloads blocked apps websites screen capture logging consent microphone allow"),
        new("Theme", Pages.Appearance, "theme aurora pearl obsidian dark light system appearance colours"),
        new("Character style: Classic, Premium, Cinematic 3D", Pages.Appearance, "style classic premium illustrated cinematic 3d automatic graphics gpu renderer"),
        new("Motion and reduced motion", Pages.Appearance, "motion animation intensity reduced motion accessibility"),
        new("Updates, start with Windows and shortcuts", Pages.System, "update version startup sign in shortcuts hotkeys ctrl alt system diagnostics about"),
    ];

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        SearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (q.Length == 0) { SearchResults.Visibility = Visibility.Collapsed; Nav.Visibility = Visibility.Visible; return; }
        var words = q.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = SearchIndex.Where(i => words.All(w => i.Keywords.Contains(w, StringComparison.OrdinalIgnoreCase) || i.Label.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        SearchResults.ItemsSource = hits.Count > 0 ? hits : [new SearchItem($"Nothing found for “{q}”", -1, "")];
        SearchResults.Visibility = Visibility.Visible;
        Nav.Visibility = Visibility.Collapsed;
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && SearchResults.Items.Count > 0) { SearchResults.SelectedIndex = 0; (SearchResults.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && SearchResults.Items.Count > 0) { Go(SearchResults.Items[0] as SearchItem); e.Handled = true; }
        else if (e.Key == Key.Escape) { SearchBox.Clear(); e.Handled = true; }
    }

    private void SearchResults_Pick(object sender, MouseButtonEventArgs e) => Go(SearchResults.SelectedItem as SearchItem);

    private void SearchResults_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Go(SearchResults.SelectedItem as SearchItem); e.Handled = true; }
        else if (e.Key == Key.Escape) { SearchBox.Clear(); SearchBox.Focus(); e.Handled = true; }
    }

    private void Go(SearchItem? item)
    {
        if (item is null || item.Page < 0) return;
        SearchBox.Clear();
        ShowPage(item.Page);
    }
}
