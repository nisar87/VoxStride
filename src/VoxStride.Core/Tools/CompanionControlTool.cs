using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>What VoxStride can do to itself. The same actions as the companion's buttons and right-click menu.</summary>
public enum CompanionAction { Status, MuteMic, UnmuteMic, Walk, ComeHere, Sit, Stand, Dance, Wave, PauseMovement, ResumeMovement, MovementLevel, Bigger, Smaller, OpenSettings, SetCharacter }

/// <summary>VoxStride's own state, as the assistant may see it: no keys, no conversation, no file paths.</summary>
public sealed record CompanionStatus(
    bool LiveOn, bool MicMuted, string Connection, string Character, string CharacterStyle, bool CanMove,
    string MovementLevel, bool MovementPaused, string Activity, int ActiveTasks, string? LastResult, string? AiSetup = null);

/// <summary>The result of one action: done (and checked), or exactly why not.</summary>
public sealed record CompanionActionResult(bool Done, bool Verified, string Message, string? ErrorCode, CompanionStatus After);

/// <summary>
/// The app side of <see cref="CompanionControlTool"/> (implemented by the desktop app on its UI thread). The same code runs
/// for a button, a typed or spoken local command and this tool, so the three never disagree.
/// </summary>
public interface ICompanionControl
{
    CompanionStatus Status();
    Task<CompanionActionResult> RunAsync(CompanionAction action, string? value, string source, CancellationToken ct);
}

/// <summary>
/// P1 (owner report 2026-12-04: "mute yourself" could not be done, walk/dance did not work reliably). Before, none of the
/// app's own controls were reachable by the assistant: the model only had the strict local phrase list, and otherwise
/// answered that it couldn't. One tool, the user's own app only, reversible changes; checked by reading the state back.
/// </summary>
public sealed class CompanionControlTool(ICompanionControl control) : ToolBase
{
    public const string Name = "companion_control";
    public static readonly string[] Levels = ["stationary", "relaxed", "active", "energetic"];

    private static readonly Dictionary<string, CompanionAction> Actions = new(StringComparer.Ordinal)
    {
        ["status"] = CompanionAction.Status, ["mute_mic"] = CompanionAction.MuteMic, ["unmute_mic"] = CompanionAction.UnmuteMic,
        ["walk"] = CompanionAction.Walk, ["come_here"] = CompanionAction.ComeHere, ["sit"] = CompanionAction.Sit, ["stand"] = CompanionAction.Stand,
        ["dance"] = CompanionAction.Dance, ["wave"] = CompanionAction.Wave, ["pause_movement"] = CompanionAction.PauseMovement,
        ["resume_movement"] = CompanionAction.ResumeMovement, ["movement_level"] = CompanionAction.MovementLevel,
        // P1 follow-up (§4 audit): the companion menu's "Size & position › Bigger/Smaller" and "Settings" had no conversational route
        ["bigger"] = CompanionAction.Bigger, ["smaller"] = CompanionAction.Smaller, ["open_settings"] = CompanionAction.OpenSettings,
        ["set_character"] = CompanionAction.SetCharacter,   // the companion menu's "Character" and Studio's gallery
    };

    /// <summary>Actions that don't need the 3D character on screen (the app's own window, microphone or settings).</summary>
    public static bool NeedsCharacter(CompanionAction a) =>
        a is not (CompanionAction.Status or CompanionAction.MuteMic or CompanionAction.UnmuteMic or CompanionAction.Bigger or CompanionAction.Smaller or CompanionAction.OpenSettings or CompanionAction.SetCharacter);

    public override ToolDefinition Definition { get; } = new(
        Name,
        "Control VoxStride itself (you, the on-screen character): mute the microphone, make the character walk, dance, sit, stand, wave, " +
        "come back home, pause/resume its movement or set the movement level, make the companion bigger or smaller, switch to another character by name (set_character with 'character'), or open VoxStride's settings; 'status' reports the real microphone, connection, character, movement state and number of active tasks, and which AI providers work right now (say why if one doesn't). " +
        "Use it whenever the user asks you to do one of these to yourself; never say you can't before trying it. After mute_mic the user can't be heard " +
        "until they unmute with the mic button or shortcut.",
        Schema.Object(
            ("action", Schema.Str("What to do", null, 20, [.. Actions.Keys]), true),
            ("level", Schema.Str("For movement_level only", null, 12, Levels), false),
            ("character", Schema.Str("For set_character only: the character's name as the user said it", null, 60), false)),
        RiskTier.LowReversible, true);

    public static bool TryAction(string? name, out CompanionAction action) => Actions.TryGetValue(name ?? "", out action);

    /// <summary>The same action as a local character command (one implementation for all routes).</summary>
    public static CompanionAction? From(CharacterCommand c) => c switch
    {
        CharacterCommand.ComeHere => CompanionAction.ComeHere, CharacterCommand.SitDown => CompanionAction.Sit, CharacterCommand.StandUp => CompanionAction.Stand,
        CharacterCommand.Dance => CompanionAction.Dance, CharacterCommand.StayThere => CompanionAction.PauseMovement, CharacterCommand.MoveFreely => CompanionAction.ResumeMovement,
        CharacterCommand.Wave => CompanionAction.Wave, CharacterCommand.Walk => CompanionAction.Walk, CharacterCommand.MuteMic => CompanionAction.MuteMic,
        _ => null,
    };

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!TryAction(Str(args, "action"), out var a)) return ValueTask.FromResult(ToolValidation.Invalid("unknown_action", "That isn't one of my own controls."));
        if (a == CompanionAction.MovementLevel && !Levels.Contains(Str(args, "level")))
            return ValueTask.FromResult(ToolValidation.Invalid("level_required", "Say which movement level: stationary, relaxed, active or energetic."));
        if (a == CompanionAction.SetCharacter && string.IsNullOrWhiteSpace(Str(args, "character")))
            return ValueTask.FromResult(ToolValidation.Invalid("character_required", "Say which character to switch to."));
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        TryAction(Str(args, "action"), out var a);
        if (a != CompanionAction.Status) ctx.EnsureCanWrite(ct);
        var r = a == CompanionAction.Status
            ? new CompanionActionResult(true, true, "Here is my current state.", null, control.Status())
            : await control.RunAsync(a, a switch { CompanionAction.MovementLevel => Str(args, "level"), CompanionAction.SetCharacter => Str(args, "character"), _ => null }, "assistant", ct).ConfigureAwait(false);
        var state = ToJson(r.After);
        if (!r.Done) return new ToolResult(ToolOutcome.Failure, state, r.ErrorCode ?? "not_done", r.Message, false, false, [], null, TimeSpan.Zero);
        return new ToolResult(r.Verified ? ToolOutcome.Success : ToolOutcome.Partial, state, null, r.Message, r.Verified, false, [], null, TimeSpan.Zero);
    }

    public static JsonObject ToJson(CompanionStatus s) => new()
    {
        ["liveConversation"] = s.LiveOn, ["micMuted"] = s.MicMuted, ["connection"] = s.Connection, ["character"] = s.Character,
        ["characterStyle"] = s.CharacterStyle, ["canMove"] = s.CanMove, ["movementLevel"] = s.MovementLevel, ["movementPaused"] = s.MovementPaused,
        ["activity"] = s.Activity, ["activeTasks"] = s.ActiveTasks, ["lastResult"] = s.LastResult,
        ["aiSetup"] = s.AiSetup,   // P8: which AI providers can be used right now and why not (no keys, ever)
    };
}

/// <summary>
/// One request, one effect: the same spoken words reach the local command path and the live model, which may also call
/// <see cref="CompanionControlTool"/> for them. A repeat of the same action within a short window (from another route)
/// is reported as already done instead of being done twice. Two requests from the SAME route are never merged.
/// </summary>
public sealed class CompanionEffectGate(TimeProvider? time = null, TimeSpan? window = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _window = window ?? TimeSpan.FromSeconds(4);
    private readonly object _gate = new();
    private (CompanionAction Action, string? Value, string Source, DateTimeOffset At)? _last;

    /// <summary>True when this is a fresh request; false when another route just did exactly this.</summary>
    public bool TryBegin(CompanionAction action, string? value, string source)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var dup = _last is { } l && l.Action == action && l.Value == value && l.Source != source && now - l.At < _window;
            if (!dup) _last = (action, value, source, now);
            return !dup;
        }
    }
}

/// <summary>Lets the tool be registered before the app's window side exists (and in tests/headless hosts with none):
/// with nothing attached every action says plainly that the app's controls aren't available.</summary>
public sealed class CompanionControlSlot : ICompanionControl
{
    private volatile ICompanionControl? _inner;
    public void Attach(ICompanionControl? inner) => _inner = inner;

    private static readonly CompanionStatus None = new(false, false, "off", "none", "none", false, "unknown", false, "none", 0, null);

    public CompanionStatus Status() => _inner?.Status() ?? None;

    public Task<CompanionActionResult> RunAsync(CompanionAction action, string? value, string source, CancellationToken ct) =>
        _inner?.RunAsync(action, value, source, ct)
        ?? Task.FromResult(new CompanionActionResult(false, false, "My own controls aren't available in this mode.", "unavailable", None));
}
