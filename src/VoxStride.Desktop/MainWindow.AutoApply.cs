using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using VoxStride.Contracts;

namespace VoxStride.Desktop;

/// <summary>
/// Settings apply the moment the user changes them (no Save buttons): every check box, option, list, slider and text box on
/// a settings page is watched through routed events (so cards built at run time, like the character gallery, are covered
/// too); a short pause gathers a burst of changes, the page's apply method runs once, and a small message says what was
/// applied. Only the user's own changes count: values set while the page is loading, or by code, never trigger an apply.
/// Text boxes apply when the user leaves them. API keys keep their own explicit buttons.
/// </summary>
public partial class MainWindow
{
    // controls that already act on their own, or that only preview/choose a target (never a saved setting)
    private static readonly HashSet<string> NotAutoApplied = new(StringComparer.Ordinal)
    {
        "CharacterBox", "ActiveProviderBox", "FallbackProviderBox", "AutoUpdateBox", "AutoInstallBox", "StudioView3D", "TintHair", "TintEyes", "TintOutfit",
    };
    // need a restart to take effect (the message says so)
    private static readonly HashSet<string> AfterRestart = new(StringComparer.Ordinal) { "RunBudgetBox", "MaxStepsBox" };

    private int _loadingUi;
    private bool _applyBusy, _previewVoice;
    private readonly List<string> _pendingNotes = [];
    private readonly Dictionary<FrameworkElement, Func<Task>> _applyFor = [];
    private readonly HashSet<FrameworkElement> _pendingPages = [];
    private readonly Dictionary<TextBox, string> _textAtFocus = [];
    private DispatcherTimer? _applyTimer, _toastTimer;

    private void LoadSettingsIntoUi()
    {
        _loadingUi++;
        try { LoadSettingsIntoUiCore(); }
        finally { _loadingUi--; }
    }

    private void WireAutoApply()
    {
        _applyFor[StudioPage] = () => { StudioApply(fromAuto: true); return ApplyVoiceAsync(fromAuto: true); };
        _applyFor[ProvidersPage] = () => { ApplyLimits(); return Task.CompletedTask; };
        _applyFor[VoicePage] = () => ApplyVoiceAsync(fromAuto: true);
        _applyFor[MemoryPage] = () => ApplyVoiceAsync(fromAuto: true);
        _applyFor[IntegrationsPage] = async () => { await ApplyVoiceAsync(fromAuto: true); await ApplyPrivacyAsync(fromAuto: true); };
        _applyFor[PrivacyPage] = () => ApplyPrivacyAsync(fromAuto: true);
        _applyFor[AppearancePage] = () => { ApplyAppearance(); return Task.CompletedTask; };
        _applyFor[AboutPage] = () => ApplyPrivacyAsync(fromAuto: true);   // startup and shortcuts
        foreach (var page in _applyFor.Keys)
        {
            var p = page;
            p.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => Changed(p, e.OriginalSource)));
            p.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => Changed(p, e.OriginalSource)));
            p.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, e) => Changed(p, e.OriginalSource)));
            p.AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, e) => Changed(p, e.OriginalSource)));
            p.AddHandler(UIElement.GotKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) =>
            { if (e.OriginalSource is TextBox t) _textAtFocus[t] = t.Text; }));
            p.AddHandler(UIElement.LostKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) =>
            {
                if (e.OriginalSource is TextBox t && _textAtFocus.Remove(t, out var before) && before != t.Text) Changed(p, t, typed: true);
            }));
        }
    }

    private void Changed(FrameworkElement page, object source, bool typed = false)
    {
        if (_loadingUi > 0 || source is not FrameworkElement c || NotAutoApplied.Contains(c.Name) || ProviderCards.IsAncestorOf(c)) return;
        if (source is not (CheckBox or RadioButton or ComboBox or Slider or TextBox)) return;   // lists, tabs and toggles that aren't settings
        if (source is TextBox && !typed) return;
        if (source is RadioButton { IsChecked: not true }) return;                               // the newly chosen option speaks for the group
        // the user's own change only: a pointer or keyboard on the control (a list's drop-down counts)
        var byUser = typed || c.IsMouseOver || c.IsKeyboardFocusWithin || c is ComboBox { IsDropDownOpen: true };
        if (!byUser) return;
        if (ReferenceEquals(c, CloudVoiceBox)) _previewVoice = true;
        var note = Describe(c);
        _pendingNotes.Remove(_pendingNotes.FirstOrDefault(n => n.StartsWith(Label(c) + ":", StringComparison.Ordinal)) ?? "\0");   // a slider drag gives one line
        _pendingNotes.Add(note);
        _pendingPages.Add(page);
        _applyTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Normal, (_, _) => _ = FlushAppliesAsync(), Dispatcher);
        _applyTimer.Stop(); _applyTimer.Start();
        if (ReferenceEquals(c, CloudVoiceBox)) _applyTimer.Interval = TimeSpan.FromMilliseconds(150);   // a voice pick plays its sample quickly
        else _applyTimer.Interval = TimeSpan.FromMilliseconds(450);
    }

    /// <summary>For changes made by buttons on a page (add/remove a folder): apply now, with this message.</summary>
    private void QueueApply(FrameworkElement page, string note)
    {
        if (_loadingUi > 0) return;
        _pendingNotes.Add(note); _pendingPages.Add(page);
        _applyTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Normal, (_, _) => _ = FlushAppliesAsync(), Dispatcher);
        _applyTimer.Stop(); _applyTimer.Start();
    }

    private async Task FlushAppliesAsync()
    {
        _applyTimer?.Stop();
        if (_applyBusy) { _applyTimer?.Start(); return; }                                         // one apply at a time; try again shortly
        if (_pendingPages.Count == 0) return;
        var pages = _pendingPages.ToList(); var notes = _pendingNotes.ToList();
        _pendingPages.Clear(); _pendingNotes.Clear();
        _applyBusy = true;
        try
        {
            foreach (var p in pages) await _applyFor[p]();
            ShowApplied("Applied: " + string.Join("; ", notes));
            if (_previewVoice) { _previewVoice = false; _ = PreviewChosenVoiceAsync(); }   // not awaited: the next pick isn't queued behind a sample
            Log.Info("settings", $"auto-applied {notes.Count} change(s) on {string.Join(", ", pages.Select(p => p.Name))}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            ShowApplied("Couldn't apply that change: " + ex.Message, problem: true);
            Log.Warn("settings", "auto-apply failed", ex);
        }
        finally { _applyBusy = false; }
    }

    /// <summary>The small message at the bottom of the window (also kept in Activity).</summary>
    private void ShowApplied(string text, bool problem = false)
    {
        AppliedText.Text = text;
        AppliedToast.Visibility = Visibility.Visible;
        _vm.AddActivity(text, problem ? "!" : "✓");
        _toastTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Normal, (_, _) => { _toastTimer!.Stop(); AppliedToast.Visibility = Visibility.Collapsed; }, Dispatcher);
        _toastTimer.Stop(); _toastTimer.Start();
    }

    private static string Describe(FrameworkElement c)
    {
        var label = Label(c);
        var restart = AfterRestart.Contains(c.Name) ? " (from the next restart)" : "";
        return c switch
        {
            CheckBox b => $"{label}: {(b.IsChecked == true ? "on" : "off")}",
            RadioButton => label,
            ComboBox cb => $"{label}: {ItemText(cb.SelectedItem)}",
            Slider s => $"{label}: {Math.Round(s.Value, 2).ToString(CultureInfo.CurrentCulture)}",
            TextBox => $"{label} updated{restart}",
            _ => label,
        };
    }

    private static string Label(FrameworkElement c)
    {
        var text = (c as ContentControl)?.Content as string;
        if (string.IsNullOrWhiteSpace(text)) text = System.Windows.Automation.AutomationProperties.GetName(c);
        if (string.IsNullOrWhiteSpace(text)) text = c.Name;
        var colon = text.IndexOf(':');
        if (colon > 3) text = text[..colon];                                                      // "Interactive 3D (preview): a full-body…" → the option's name
        return Short(text.Trim());
    }

    private static string ItemText(object? item) => item switch
    {
        null => "none",
        ComboBoxItem { Content: string s } => s,
        _ => item.ToString() ?? "",
    };

    private static string Short(string s) => s.Length <= 70 ? s : s[..(s.LastIndexOf(' ', 67) is > 20 and var i ? i : 67)] + "…";
}
