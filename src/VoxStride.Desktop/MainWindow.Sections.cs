using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VoxStride.Desktop;

/// <summary>One tab of a section: a page, or one tagged group of a page (a container with Tag "tab:&lt;Group&gt;").</summary>
public sealed record SectionTab(string Label, int Page, string? Group = null);

/// <summary>A section of the left navigation and its tabs.</summary>
public sealed record NavSection(string Name, SectionTab[] Tabs);

/// <summary>
/// Signature UI (owner request 2026-12-04, "more tabular, not a lot of settings on one page"): eight sections in the
/// left navigation, each with its own tabs. A tab shows one page, or one group of a long page, so no page shows every
/// setting at once. Every control keeps its one place (and its bindings): the groups are the same controls as before.
/// </summary>
public static class NavSections
{
    public static readonly NavSection[] All =
    [
        new("Home", [new("Overview", Pages.Overview)]),
        new("Companions", [new("Characters", Pages.Studio, "Characters"), new("Personality & voice", Pages.Studio, "Personality & voice"),
            new("Movement & desktop", Pages.Studio, "On your desktop"), new("Customization", Pages.Appearance, "Character style"), new("3D characters", Pages.Appearance, "3D characters")]),
        new("Voice & AI", [new("AI providers", Pages.Providers), new("Microphone", Pages.Voice, "Microphone"), new("Live conversation", Pages.Voice, "Live conversation"),
            new("Wake word & classic", Pages.Voice, "Wake word & classic"), new("Spoken voice", Pages.Voice, "Spoken voice")]),
        new("Tasks & Automation", [new("Tasks", Pages.Tasks), new("Integrations", Pages.Integrations)]),
        new("Memory & Knowledge", [new("Memory", Pages.Memory), new("Activity & history", Pages.History)]),
        new("Settings", [new("Theme & accents", Pages.Appearance, "Theme"), new("Motion & performance", Pages.Appearance, "Motion & performance"),
            new("Startup & shortcuts", Pages.System, "Startup & shortcuts")]),
        new("Privacy & Security", [new("General", Pages.Privacy, "General"), new("Permissions", Pages.Privacy, "Permissions"), new("Approvals & logs", Pages.Privacy, "Approvals & logs"),
            new("Data", Pages.Privacy, "Data"), new("Full control", Pages.FullControl)]),
        new("System", [new("Diagnostics", Pages.System, "Diagnostics"), new("Updates", Pages.System, "Updates"), new("Credits & licences", Pages.System, "Credits & licences")]),
    ];

    /// <summary>Where a page is first shown: (section, tab).</summary>
    /// <summary>The tab a page opens on when no group is named (a page that appears in two sections opens in its main one).</summary>
    private static readonly Dictionary<int, string> Home = new() { [Pages.Appearance] = "Theme", [Pages.System] = "Diagnostics" };

    public static (int Section, int Tab) Find(int page, string? group = null)
    {
        group ??= Home.GetValueOrDefault(page);
        for (var s = 0; s < All.Length; s++)
            for (var t = 0; t < All[s].Tabs.Length; t++)
                if (All[s].Tabs[t].Page == page && (group is null || All[s].Tabs[t].Group == group)) return (s, t);
        return (0, 0);
    }
}

public partial class MainWindow
{
    private int? _pendingTab;
    private readonly Dictionary<int, int> _lastTab = [];

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pages is null || Nav.SelectedIndex < 0) return;
        var section = NavSections.All[Nav.SelectedIndex];
        var tab = _pendingTab ?? _lastTab.GetValueOrDefault(Nav.SelectedIndex);
        _pendingTab = null;
        _fillingTabs = true;
        SectionTabs.Items.Clear();
        foreach (var t in section.Tabs)
            SectionTabs.Items.Add(new ListBoxItem { Content = t.Label, Tag = t, ToolTip = t.Label });
        SectionTabs.Visibility = section.Tabs.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        _fillingTabs = false;
        SectionTabs.SelectedIndex = -1;
        SectionTabs.SelectedIndex = System.Math.Clamp(tab, 0, section.Tabs.Length - 1);
    }

    private bool _fillingTabs;

    private void SectionTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingTabs || SectionTabs.SelectedItem is not ListBoxItem { Tag: SectionTab tab }) return;
        _lastTab[Nav.SelectedIndex] = SectionTabs.SelectedIndex;
        ShowTab(tab);
    }

    private void ShowTab(SectionTab tab)
    {
        // the groups of a long page: only the chosen one is shown; a page without groups shows everything
        foreach (var g in TabGroups(_pages[tab.Page]))
            g.Visibility = tab.Group is null || (string)g.Tag == "tab:" + tab.Group ? Visibility.Visible : Visibility.Collapsed;
        if (_page != tab.Page) { _page = tab.Page; OnPageShown(tab.Page); }
        if (_pages[tab.Page] is ScrollViewer sv) sv.ScrollToTop();
    }

    /// <summary>The tagged groups (Tag "tab:…") of a page, found in its first few levels.</summary>
    private static IEnumerable<FrameworkElement> TabGroups(FrameworkElement page)
    {
        var queue = new Queue<(object Node, int Depth)>([(page, 0)]);
        while (queue.Count > 0)
        {
            var (node, depth) = queue.Dequeue();
            if (node is FrameworkElement fe && fe.Tag is string tag && tag.StartsWith("tab:", System.StringComparison.Ordinal)) { yield return fe; continue; }
            if (depth >= 4 || node is not DependencyObject d) continue;
            foreach (var child in LogicalTreeHelper.GetChildren(d)) queue.Enqueue((child, depth + 1));
        }
    }

    /// <summary>Shows a page (by its <see cref="Pages"/> index), selecting its section and tab.</summary>
    public void ShowPage(int index) => ShowPage(index, null);

    public void ShowPage(int index, string? group)
    {
        var (s, t) = NavSections.Find(index, group);
        _pendingTab = t;
        if (Nav.SelectedIndex == s) { _pendingTab = null; SectionTabs.SelectedIndex = t; if (SectionTabs.SelectedItem is ListBoxItem { Tag: SectionTab tab }) ShowTab(tab); }
        else Nav.SelectedIndex = s;
    }

    // ---------------- Home quick actions ----------------

    /// <summary>Fills in the start of an instruction for the user to finish; nothing runs until they press Run or Enter.</summary>
    private void QuickAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string start }) return;
        CommandBox.Text = start;
        CommandBox.Focus();
        CommandBox.CaretIndex = CommandBox.Text.Length;
    }

    // ---------------- character accents ----------------

    private bool _loadingAccents;

    private void CharacterAccents_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingAccents || !IsLoaded) return;
        _app.Settings.CharacterAccents = CharacterAccentsBox.IsChecked == true;
        _app.Settings.Save();
        _app.ApplyCharacterAccent();
    }

    private void LoadAccentSetting()
    {
        _loadingAccents = true;
        CharacterAccentsBox.IsChecked = _app.Settings.CharacterAccents;
        _loadingAccents = false;
    }

    // ---------------- collapsible navigation ----------------

    private void NavToggle_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.NavCollapsed = !_app.Settings.NavCollapsed;
        _app.Settings.Save();
        ApplyNavCollapsed();
    }

    private void ApplyNavCollapsed()
    {
        var collapsed = _app.Settings.NavCollapsed;
        NavColumn.Width = new GridLength(collapsed ? 84 : 248);
        var v = collapsed ? Visibility.Collapsed : Visibility.Visible;
        BrandText.Visibility = v; SearchArea.Visibility = v; NavFooter.Visibility = v;
        foreach (var item in Nav.Items.OfType<ListBoxItem>())
            if (item.Content is StackPanel sp && sp.Children.Count > 1) sp.Children[1].Visibility = v;
    }

    // ---------------- Full control page (ADR-0015) ----------------

    private void WireFullControl()
    {
        _app.FullControlChanged += _ => RefreshFullControl();
        if (_app.Host?.FullControl is { } fc) fc.Logged += _ => Dispatcher.BeginInvoke(() => { if (_page == Pages.FullControl) RefreshFullControl(); });
    }

    private void RefreshFullControl()
    {
        if (_app.Host?.FullControl is not { } fc) return;
        var on = fc.IsOn;
        FullControlStatus.Text = on ? $"On until {fc.Until?.ToLocalTime():HH:mm}: no approval questions (payments still ask)" : "Off: VoxStride asks before changes";
        FullControlDot.SetResourceReference(Shape.FillProperty, on ? "Vx.Warn" : "Vx.SubtleText");
        FullControlButton.Content = on ? "Turn off now" : "Turn on…";
        FullControlDuration.IsEnabled = !on;
        FullControlLog.Items.Clear();
        foreach (var e in fc.Entries.Reverse().Take(200))
            FullControlLog.Items.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2),
                Text = $"{e.At.ToLocalTime():HH:mm:ss}  {e.Action}\n      words: {(e.Words.Length > 0 ? "“" + e.Words + "”" : "—")}   result: {e.Result}",
            });
        if (FullControlLog.Items.Count == 0) FullControlLog.Items.Add(new TextBlock { Text = "Nothing yet.", Opacity = 0.7 });
    }

    private void FullControl_Click(object sender, RoutedEventArgs e)
    {
        if (_app.Host?.FullControl is not { } fc) return;
        if (fc.IsOn) fc.TurnOff("Settings");
        else
        {
            var minutes = FullControlDuration.SelectedItem is ComboBoxItem { Tag: string m } && int.TryParse(m, out var v) ? v : 30;
            _app.RequestFullControl(System.TimeSpan.FromMinutes(minutes), "Settings › Privacy & Security");
        }
        RefreshFullControl();
    }
}
