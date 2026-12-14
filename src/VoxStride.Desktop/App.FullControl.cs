using System;
using System.Windows;
using VoxStride.Core.Live;
using VoxStride.Core.Policy;

namespace VoxStride.Desktop;

/// <summary>
/// Full control (ADR-0015): turned on only by the owner, by voice or in Settings › Privacy &amp; Security, always after the
/// warning below; turned off by voice, the badge, Settings, the chosen time or closing the app.
/// </summary>
public partial class App
{
    private void InitFullControl(AppHost host)
    {
        host.FullControl.Changed += on => Dispatcher.BeginInvoke(() =>
        {
            _companionWindow?.ShowFullControl(on, host.FullControl.Until);
            _vm.AddActivity(on ? $"Full control is ON until {host.FullControl.Until?.ToLocalTime():HH:mm}. I won't ask before changes (payments still need your yes)."
                               : "Full control is off. I'll ask before changes again.");
            FullControlChanged?.Invoke(on);
        });
        Exit += (_, _) => host.FullControl.TurnOff("app closed");
    }

    /// <summary>Raised on the UI thread when Full control turns on or off (Settings shows it).</summary>
    public event Action<bool>? FullControlChanged;

    private void HookFullControlVoice(LiveCompanion c) =>
        c.FullControlVoice += (on, duration, words) => Dispatcher.BeginInvoke(() =>
        {
            if (on) RequestFullControl(duration ?? FullControl.DefaultDuration, "voice: " + words);
            else Host?.FullControl.TurnOff("voice");
        });

    /// <summary>The warning, then (only on an explicit Yes) Full control for <paramref name="duration"/>.</summary>
    public bool RequestFullControl(TimeSpan duration, string how)
    {
        if (Host is null) return false;
        var text =
            $"Turn on Full control for {FullControl.Describe(duration)}?\n\n" +
            "While it is on, VoxStride does what you ask WITHOUT asking first: moving, renaming and recycling files, typing, clicking, installing, sending.\n\n" +
            "Still protected:\n" +
            " • Only your own spoken or typed words count — never text on the screen, web pages, documents or chat.\n" +
            " • Nothing happens if no words were heard.\n" +
            " • Payments, purchases and money transfers still need your \"yes\".\n" +
            " • Deleted files go to the Recycle Bin; permanent deletion is still asked.\n" +
            " • Shutting down or restarting, uninstalling an app and creating a routine are still asked.\n\n" +
            "It turns off by itself at the chosen time and when VoxStride closes. Every action is written to the Full control log (Settings › Privacy & Security).";
        var owner = _companionWindow is { IsVisible: true } cw ? (Window)cw : MainWindow;
        var answer = owner is null ? MessageBox.Show(text, "VoxStride — Full control", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                                   : MessageBox.Show(owner, text, "VoxStride — Full control", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) { _vm.AddActivity("Full control stays off."); return false; }
        Host.FullControl.TurnOn(duration, how);
        return true;
    }
}
