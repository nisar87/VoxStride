using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;

namespace VoxStride.Desktop;

/// <summary>
/// P1 (owner report 2026-12-04): VoxStride's own controls for the assistant (companion_control) and for local spoken or
/// typed commands. One implementation, run on the UI thread without blocking the caller's thread, with the state read
/// back afterwards. Only what the buttons and menus already do; nothing is invented when a control isn't available.
/// </summary>
public partial class App : ICompanionControl
{
    private readonly CompanionEffectGate _effects = new();
    private string? _lastSelfResult;

    /// <summary>The full status for "status": the app's own state from the UI thread, and (P8) which AI providers can be
    /// used right now, read off the UI thread (it looks at today's usage in the database).</summary>
    public CompanionStatus Status()
    {
        var ai = Host?.ProviderSetupText();
        var s = Dispatcher.CheckAccess() ? StatusOnUi() : Dispatcher.Invoke<CompanionStatus>(StatusOnUi, System.Windows.Threading.DispatcherPriority.Send);
        return s with { AiSetup = ai };
    }

    public Task<CompanionActionResult> RunAsync(CompanionAction action, string? value, string source, CancellationToken ct) =>
        Dispatcher.CheckAccess()
            ? Task.FromResult(RunSelfAction(action, value, source))
            : Dispatcher.InvokeAsync(() => RunSelfAction(action, value, source), System.Windows.Threading.DispatcherPriority.Send, ct).Task;

    private CompanionStatus StatusOnUi()
    {
        var s = Settings;
        var c = Companion;
        var actor = _companionWindow?.Actor;
        var interactive = ActiveCharacter.Interactive(s);
        var name = interactive?.FullName ?? (s.CompanionImagePath is null ? CompanionCharacters.Get(s.CompanionCharacter).Name : "your picture");
        var style = s.CharacterMode switch { "interactive" => "Signature 3D", "cinematic" => "3D", _ => "classic 2D" };
        var connection = c is not { IsOn: true } ? (s.LiveMode ? "live conversation off" : "classic voice")
            : c.State switch
            {
                CompanionState.Connecting or CompanionState.Reconnecting => "connecting",
                CompanionState.Error => "connection failed",
                _ => "connected",
            };
        return new CompanionStatus(c is { IsOn: true }, c?.MicMuted == true, connection, name, style, actor is not null,
            s.InteractiveMovementLevel, s.InteractiveStationary, actor?.LastFrame.Activity.ToString() ?? "none", ActiveTaskCount(), _lastSelfResult);
    }

    /// <summary>Background tasks not yet finished (queued, running or waiting for the user). Was always reported as 0.</summary>
    private int ActiveTaskCount()
    {
        try { return Host?.Tasks.All().Count(t => !VoxStride.Core.Tasks.TaskStates.IsTerminal(t.State)) ?? 0; }
        catch (Exception ex) { Log.Debug("self", "task count unavailable: " + ex.Message); return 0; }
    }

    /// <summary>Runs one of the app's own actions on the UI thread. <paramref name="source"/> is "local", "assistant" or "menu".</summary>
    internal CompanionActionResult RunSelfAction(CompanionAction action, string? value, string source)
    {
        CompanionActionResult Fail(string code, string why) => new(false, false, why, code, StatusOnUi());
        CompanionActionResult Done(string what, bool verified) { _lastSelfResult = what; return new(true, verified, what, null, StatusOnUi()); }

        if (action == CompanionAction.Status) return new(true, true, "Here is my current state.", null, StatusOnUi());
        if (!_effects.TryBegin(action, value, source))
            return new(true, true, "Already done for this request.", null, StatusOnUi());   // same words via another route: one effect

        switch (action)
        {
            case CompanionAction.MuteMic:
            case CompanionAction.UnmuteMic:
            {
                var mute = action == CompanionAction.MuteMic;
                if (Companion is not { IsOn: true } c)
                    return Fail("live_off", "The live conversation isn't on, so the microphone isn't in use by me right now.");
                _yieldMuted = false;
                if (c.MicMuted != mute) { c.SetMicMuted(mute); _companionWindow?.Attach(c); }
                Log.Info("self", $"microphone {(mute ? "muted" : "unmuted")} by {source}");
                return c.MicMuted == mute
                    ? Done(mute ? "Microphone muted. Click the mic button or press the mute shortcut to talk again." : "Microphone on again.", true)
                    : Fail("mic_unchanged", "The microphone didn't change.");
            }
            case CompanionAction.OpenSettings:
            {
                // the companion menu's "Settings" (same page), verified by the window being visible
                ShowMain(Pages.Appearance);
                var shown = ControlCenter.IsVisible;
                Log.Info("self", $"settings opened by {source}");
                return shown ? Done("VoxStride's settings are open.", true) : Fail("settings_not_shown", "The settings window didn't appear.");
            }
            case CompanionAction.SetCharacter:
                return SwitchCharacter(value ?? "", source);
            case CompanionAction.Bigger:
            case CompanionAction.Smaller:
            {
                // the companion menu's "Size & position › Bigger/Smaller" (same step and limits), verified by the saved size
                if (_companionWindow is not { IsVisible: true } cw)
                    return Fail("companion_hidden", "The companion isn't on screen right now. Show the companion first.");
                var before = Settings.CompanionScale;
                cw.ApplyScale(before + (action == CompanionAction.Bigger ? 0.15 : -0.15), save: true);
                var after = Settings.CompanionScale;
                Log.Info("self", $"companion size {before:0.00} -> {after:0.00} by {source}");
                if (Math.Abs(after - before) < 0.001)
                    return Fail("size_limit", action == CompanionAction.Bigger ? "I'm already as big as I can be." : "I'm already as small as I can be.");
                return Done(action == CompanionAction.Bigger ? "Made the companion bigger." : "Made the companion smaller.", true);
            }
        }

        if (_companionWindow is not { } w || w.Actor is null)
            return Fail("no_3d_character", Settings.CharacterMode == "interactive"
                ? "The character isn't on screen right now. Show the companion first."
                : "Walking and dancing need a Signature 3D character. Choose one under Characters (Interactive 3D).");
        var r = w.RunCharacterAction(action, value);
        if (r.Done) _lastSelfResult = r.Message;
        Log.Info("self", $"character {action} by {source}: {(r.Done ? "done" : r.ErrorCode)}");
        return r;
    }

    /// <summary>
    /// "Switch to Scarlett": the same steps as choosing a character in the companion menu (Classic) or in Studio's gallery
    /// (Interactive 3D): the setting, the character's own voice, the look, then the personality. A conversation that is
    /// busy (this tool call is part of it) gets the new voice and personality once it is idle again (B47 policy), so the
    /// current reply is never cut off. Only characters of the current mode; a name that fits several is asked about.
    /// </summary>
    private CompanionActionResult SwitchCharacter(string said, string source)
    {
        CompanionActionResult Fail(string code, string why) => new(false, false, why, code, StatusOnUi());
        var interactive = Settings.CharacterMode == "interactive";
        var choices = interactive
            ? InteractiveCharacters.All().Where(c => !c.ValidationOnly)
                .Select(c => (c.Id, (System.Collections.Generic.IReadOnlyList<string>)new[] { c.FullName, c.DisplayName, c.Id.Replace('-', ' ') })).ToList()
            : CompanionCharacters.All.Select(c => (c.Id, (System.Collections.Generic.IReadOnlyList<string>)new[] { c.Name, c.Id })).ToList();
        var m = CharacterNameMatch.Find(said, choices);
        if (m.Id is null) return Fail(m.Ambiguous ? "ambiguous_character" : "character_not_found", m.Message);
        var current = interactive ? Settings.InteractiveCharacter : Settings.CompanionImagePath is null ? Settings.CompanionCharacter : null;
        if (string.Equals(current, m.Id, StringComparison.OrdinalIgnoreCase)) { _lastSelfResult = $"I'm already {m.Name}."; return new(true, true, _lastSelfResult, null, StatusOnUi()); }
        Log.Info("self", $"character switch to {m.Id} by {source}");
        if (!interactive)
        {
            _ = ChooseCharacterAsync(m.Id);   // the companion menu's own path (voice, look, greeting, deferral)
            var ok = Settings.CompanionCharacter == m.Id;
            if (ok) _lastSelfResult = $"Switched to {m.Name}.";
            return ok ? new(true, true, $"Switched to {m.Name}.", null, StatusOnUi()) : Fail("character_unchanged", "The character didn't change.");
        }
        Settings.InteractiveCharacter = m.Id;
        // the character's own voice: the user's choice for it, else the recommended one (as Studio does)
        var gemini = Host?.Secrets.Load(ProviderSelector.SecretName(ProviderKind.Gemini)) is { Length: > 0 };
        var openAi = Host?.Secrets.Load(ProviderSelector.SecretName(ProviderKind.OpenAI)) is { Length: > 0 };
        var voices = (gemini ? VoxStride.Providers.GeminiVoice.Voices : Array.Empty<string>()).Concat(openAi || !gemini ? VoxStride.Providers.OpenAIVoice.Voices : Array.Empty<string>()).ToList();
        if (ActiveCharacter.Voice(Settings, voices) is { } v) Settings.CloudVoiceName = v;
        Settings.Save();
        Host?.RefreshVoice();
        ApplyCompanionLook();
        _ = CharacterIdentityChangedAsync(greet: true);
        var onScreen = string.Equals(_companionWindow?.Actor?.Info.Id, m.Id, StringComparison.OrdinalIgnoreCase);
        _lastSelfResult = $"Switched to {m.Name}.";
        return onScreen
            ? new(true, true, $"Switched to {m.Name}.", null, StatusOnUi())
            : new(true, false, $"Switching to {m.Name}; the character appears on screen in a moment.", null, StatusOnUi());
    }

    /// <summary>A local spoken or typed command ("dance", "mute yourself"), through the same control as the assistant's tool.
    /// Null when the text isn't such a command or nothing on screen can do it (the text then goes to the assistant).</summary>
    internal string? TryLocalSelfCommand(string text, string? characterName, bool hasActor)
    {
        var cmd = CharacterCommands.Parse(text, characterName);
        // §5: a spoken or typed "stop" / "ruko" / "chup" alone stops the reply and cancels running work at once (the Stop
        // hotkey's code), instead of waiting for the model. The words still reach the assistant, so it knows to stop too.
        if (cmd == CharacterCommand.None && Companion is { IsOn: true } live && VoxStride.Core.Voice.StopPhrases.IsWholeStop(text))
        {
            live.Hush();
            _lastSelfResult = "Stopped.";
            Log.Info("self", "stopped by a spoken or typed stop");
            return null;   // not consumed: the assistant hears the same words and simply stops
        }
        if (cmd == CharacterCommand.None || CompanionControlTool.From(cmd) is not { } action) return null;
        if (action != CompanionAction.MuteMic && !hasActor) return null;
        if (action == CompanionAction.MuteMic && Companion is not { IsOn: true }) return null;
        var r = RunSelfAction(action, null, "local");
        return r.Message;
    }
}
