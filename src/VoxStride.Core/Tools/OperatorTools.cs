using System.Globalization;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

// U3 generic operator actions (gap G-06) for apps VoxStride has no special code for. Every action works on an element
// from this run's own latest observation (ElementScopes), goes through ToolBroker (risk, approval, desktop locks,
// journal) and is checked afterwards by reading the element again (ReadElementAsync) or re-observing the window — never
// by trusting the action's own report.

internal static class Operator
{
    public const string WindowIdPattern = "^w[0-9a-f]{1,16}-[0-9]{1,10}$";
    public const string ElementIdPattern = "^e[0-9]{1,6}$";

    public static ToolResult Acted(UiActionResult r, string fallback, JsonObject? state = null) =>
        r.Ok ? new ToolResult(ToolOutcome.Success, state ?? new JsonObject(), null, r.Message ?? fallback, false, false, [], null, TimeSpan.Zero)
             : ToolResult.Fail(r.Error ?? "action_failed", r.Message ?? "That didn't work.");

    public static string Pct(double? v) => v is null ? "n/a" : v.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%";
}

/// <summary>ui_scroll: scroll a scrollable control (list, document, pane) or bring an item into view.</summary>
public sealed class ScrollUiTool(UiSession session) : UiToolBase(session)
{
    public override ToolDefinition Definition { get; } = new(
        "ui_scroll",
        "Scroll a list, document or pane (element id from the latest ui_observe of that window), or bring an item into view. Checked by reading the scroll position back.",
        Schema.Object(
            ("windowId", Schema.Str("windowId", Operator.WindowIdPattern, 40), true),
            ("elementId", Schema.Str("The scrollable control, or the item to bring into view", Operator.ElementIdPattern, 8), true),
            ("direction", Schema.Str("Which way", null, 10, "up", "down", "left", "right", "into_view"), true),
            ("amount", Schema.Str("small = a line, page = a screenful (default small)", null, 6, "small", "page"), false),
            ("times", Schema.Int("How many times (default 1)", 1, 10), false)),
        RiskTier.LowReversible, true);

    public static ScrollDirection Direction(string s) => s switch
    {
        "up" => ScrollDirection.Up, "down" => ScrollDirection.Down, "left" => ScrollDirection.Left, "right" => ScrollDirection.Right, _ => ScrollDirection.IntoView,
    };

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var (w, err) = await Session.ResolveAsync(Str(args, "windowId"), ct);
        if (err is not null) return err;
        if (Element(ctx, w!.Id, Str(args, "elementId"), out var el) is { } e) return e;
        var dir = Direction(Str(args, "direction"));
        var need = dir == ScrollDirection.IntoView ? "scrollinto" : "scroll";
        if (!el!.Actions.Contains(need))
            return ToolValidation.Invalid("action_unsupported", dir == ScrollDirection.IntoView ? $"{Label(el)} can't be scrolled into view." : $"{Label(el)} doesn't scroll. Observe again and pick the list or pane itself.");
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        string scope = Scope(ctx), win = Str(args, "windowId"), id = Str(args, "elementId");
        ctx.Items["before"] = await Session.Ui.ReadElementAsync(scope, win, id, ct) is { } b ? b : "none";
        ctx.EnsureCanWrite(ct);
        var r = await Session.Ui.ScrollAsync(scope, win, id, new UiScroll(Direction(Str(args, "direction")), Str(args, "amount", "small") == "page", Int(args, "times", 1)), ct);
        return Operator.Acted(r, "Scrolled.");
    }

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var after = await Session.Ui.ReadElementAsync(Scope(ctx), Str(args, "windowId"), Str(args, "elementId"), ct);
        if (after is null) return new ToolVerification(false, ToolOutcome.Partial, "I scrolled, but couldn't read the position back to check.");
        var dir = Direction(Str(args, "direction"));
        if (dir == ScrollDirection.IntoView)
            return after.Offscreen ? new ToolVerification(false, ToolOutcome.Partial, "I asked for it to scroll into view, but it still reads as off-screen.")
                                   : new ToolVerification(true, ToolOutcome.Success, "It's in view now.");
        var before = ctx.Items["before"] as UiElementState;
        var vertical = dir is ScrollDirection.Up or ScrollDirection.Down;
        double? b = vertical ? before?.ScrollVerticalPercent : before?.ScrollHorizontalPercent, a = vertical ? after.ScrollVerticalPercent : after.ScrollHorizontalPercent;
        if (a is null || b is null) return new ToolVerification(false, ToolOutcome.Partial, "I scrolled, but this control doesn't report its scroll position, so I can't confirm it moved.");
        var forward = dir is ScrollDirection.Down or ScrollDirection.Right;
        if (forward ? a > b : a < b) return new ToolVerification(true, ToolOutcome.Success, $"Scrolled {Str(args, "direction")} (position {Operator.Pct(b)} → {Operator.Pct(a)}).");
        if (forward ? b >= 99.9 : b <= 0.1) return new ToolVerification(true, ToolOutcome.Success, $"It was already at the {(forward ? "end" : "start")}, so nothing moved.");
        return new ToolVerification(false, ToolOutcome.Partial, $"The scroll position didn't change ({Operator.Pct(a)}).");
    }
}

/// <summary>ui_set_state: make a checkbox/switch on or off, a tree/menu expanded or collapsed, or an item selected —
/// idempotently, reporting the old and new state (so a setting can be put back on request).</summary>
public sealed class SetStateUiTool(UiSession session) : UiToolBase(session)
{
    public static readonly string[] States = ["on", "off", "expanded", "collapsed", "selected"];

    public override ToolDefinition Definition { get; } = new(
        "ui_set_state",
        "Set a checkbox or switch on/off, expand/collapse a tree item or menu, or select an item, by element id from the latest ui_observe. Does nothing if it is already in that state, and reports the old state so it can be put back. Settings that sound irreversible need the user's approval.",
        Schema.Object(
            ("windowId", Schema.Str("windowId", Operator.WindowIdPattern, 40), true),
            ("elementId", Schema.Str("Element id from ui_observe", Operator.ElementIdPattern, 8), true),
            ("state", Schema.Str("The state you want", null, 10, States), true)),
        RiskTier.LowReversible, true);

    private static string ActionFor(string state) => state switch { "on" or "off" => "toggle", "expanded" or "collapsed" => "expand", _ => "select" };

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var (w, err) = await Session.ResolveAsync(Str(args, "windowId"), ct);
        if (err is not null) return err;
        if (Element(ctx, w!.Id, Str(args, "elementId"), out var el) is { } e) return e;
        var state = Str(args, "state");
        if (!el!.Enabled) return ToolValidation.Invalid("element_disabled", $"{Label(el)} is disabled right now.");
        if (!el.Actions.Contains(ActionFor(state))) return ToolValidation.Invalid("action_unsupported", $"{Label(el)} can't be {state}. It supports: {string.Join(", ", el.Actions)}.");
        if (UiSession.IsIrreversibleName(el.Name))
            return ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "ui.irreversible_setting",
                InvokeUiTool.OrganizationPlannerDigest(w.Id, el.Id, el.Name, state), $"Set {Label(el)} to {state} in {w.ProcessName}?",
                [$"Window: {w.Title}", $"Control: {Label(el)}", "This setting may not be undoable."], RiskTier.Moderate));
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (await ChangedSinceObservedAsync(ctx, Str(args, "windowId"), Str(args, "elementId"), ct) is { } changed) return changed;
        ctx.EnsureCanWrite(ct);
        var r = await Session.Ui.SetStateAsync(Scope(ctx), Str(args, "windowId"), Str(args, "elementId"), Str(args, "state"), ct);
        return Operator.Acted(r, "Done.", new JsonObject { ["oldState"] = r.OldValue, ["requested"] = Str(args, "state"), ["untrusted"] = true /* read from the app */ });
    }

    /// <summary>Does a fresh read show the requested state?</summary>
    public static bool Shows(UiElementState s, string state) => state switch
    {
        "on" => string.Equals(s.Toggle, "On", StringComparison.OrdinalIgnoreCase),
        "off" => string.Equals(s.Toggle, "Off", StringComparison.OrdinalIgnoreCase),
        "expanded" => s.Expand is not null && !s.Expand.Equals("Collapsed", StringComparison.OrdinalIgnoreCase) && !s.Expand.Equals("LeafNode", StringComparison.OrdinalIgnoreCase),
        "collapsed" => string.Equals(s.Expand, "Collapsed", StringComparison.OrdinalIgnoreCase),
        "selected" => s.Selected == true,
        _ => false,
    };

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var state = Str(args, "state");
        var now = await Session.Ui.ReadElementAsync(Scope(ctx), Str(args, "windowId"), Str(args, "elementId"), ct);
        if (now is null) return new ToolVerification(false, ToolOutcome.Partial, "I changed it, but couldn't read it back to check.");
        var old = result.ObservedState?["oldState"]?.GetValue<string>();
        return Shows(now, state)
            ? new ToolVerification(true, ToolOutcome.Success, $"It's {state} now{(old is { Length: > 0 } ? $" (it was {old.ToLowerInvariant()})" : "")}.")
            : new ToolVerification(false, ToolOutcome.Partial, $"I tried, but it reads as {now.Toggle ?? now.Expand ?? (now.Selected == true ? "selected" : "unchanged")}, not {state}.");
    }
}

/// <summary>ui_select_option: choose an option by name in a combo box or list.</summary>
public sealed class SelectOptionUiTool(UiSession session) : UiToolBase(session)
{
    private static readonly HashSet<string> Roles = new(StringComparer.OrdinalIgnoreCase) { "combobox", "list", "tree", "tab", "datagrid", "table" };

    public override ToolDefinition Definition { get; } = new(
        "ui_select_option",
        "Choose an option by its visible name in a combo box (drop-down), list, tab strip or tree, by element id of that control from the latest ui_observe. Checked by reading the selection back.",
        Schema.Object(
            ("windowId", Schema.Str("windowId", Operator.WindowIdPattern, 40), true),
            ("elementId", Schema.Str("The combo box or list", Operator.ElementIdPattern, 8), true),
            ("option", Schema.Str("The option's name exactly as shown", null, 120), true)),
        RiskTier.LowReversible, true);

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var (w, err) = await Session.ResolveAsync(Str(args, "windowId"), ct);
        if (err is not null) return err;
        if (Element(ctx, w!.Id, Str(args, "elementId"), out var el) is { } e) return e;
        if (!el!.Enabled) return ToolValidation.Invalid("element_disabled", $"{Label(el)} is disabled right now.");
        if (!Roles.Contains(el.Role)) return ToolValidation.Invalid("not_a_list", $"{Label(el)} isn't a list or drop-down. Use ui_set_state or ui_invoke on the item itself.");
        var option = Str(args, "option").Trim();
        if (option.Length == 0) return ToolValidation.Invalid("no_option", "Which option?");
        if (UiSession.IsIrreversibleName(option))
            return ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "ui.irreversible_setting",
                InvokeUiTool.OrganizationPlannerDigest(w.Id, el.Id, option), $"Choose \"{option}\" in {w.ProcessName}?",
                [$"Window: {w.Title}", $"Control: {Label(el)}", "This option may not be undoable."], RiskTier.Moderate));
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (await ChangedSinceObservedAsync(ctx, Str(args, "windowId"), Str(args, "elementId"), ct) is { } changed) return changed;
        ctx.EnsureCanWrite(ct);
        var r = await Session.Ui.SelectOptionAsync(Scope(ctx), Str(args, "windowId"), Str(args, "elementId"), Str(args, "option").Trim(), ct);
        return Operator.Acted(r, "Selected.", new JsonObject { ["oldValue"] = r.OldValue, ["untrusted"] = true /* the app's own text */ });
    }

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var option = Str(args, "option").Trim();
        var now = await Session.Ui.ReadElementAsync(Scope(ctx), Str(args, "windowId"), Str(args, "elementId"), ct);
        if (now?.Value is null) return new ToolVerification(false, ToolOutcome.Partial, "I chose it, but this control doesn't let me read the selection back.");
        var selected = now.Value.Split(", ").Select(x => x.Trim());
        return selected.Contains(option, StringComparer.OrdinalIgnoreCase)
            ? new ToolVerification(true, ToolOutcome.Success, $"\"{option}\" is selected.")
            : new ToolVerification(false, ToolOutcome.Partial, $"It reads \"{(now.Value.Length > 80 ? now.Value[..80] + "…" : now.Value)}\", not \"{option}\".");
    }
}

/// <summary>ui_press_keys: one keyboard shortcut in a window, under the strict <see cref="KeyPolicy"/>.</summary>
public sealed class PressKeysUiTool(UiSession session) : UiToolBase(session)
{
    public override ToolDefinition Definition { get; } = new(
        "ui_press_keys",
        "Press one keyboard shortcut or key in a window (e.g. ctrl+s, ctrl+b, down, tab, escape), optionally after putting focus on an element from the latest ui_observe. Only ctrl/shift/alt with one key; never the Windows key, terminals, the Run box, address bars or developer consoles. Enter and closing shortcuts need the user's approval. Give elementId when the shortcut should change that control, so the result can be checked.",
        Schema.Object(
            ("windowId", Schema.Str("windowId", Operator.WindowIdPattern, 40), true),
            ("shortcut", Schema.Str("The keys, e.g. ctrl+shift+n or pagedown", null, 40), true),
            ("repeat", Schema.Int("Press it this many times (movement keys only, default 1)", 1, KeyChord.MaxRepeat), false),
            ("elementId", Schema.Str("Element to focus first and check afterwards", Operator.ElementIdPattern, 8), false)),
        RiskTier.LowReversible, true);

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var (w, err) = await Session.ResolveAsync(Str(args, "windowId"), ct);
        if (err is not null) return err;
        UiElement? el = null;
        if (args["elementId"] is not null)
        {
            if (Element(ctx, w!.Id, Str(args, "elementId"), out el) is { } e) return e;
            if (!el!.Enabled) return ToolValidation.Invalid("element_disabled", $"{Label(el)} is disabled right now.");
        }
        var chord = KeyChord.Parse(Str(args, "shortcut"), Int(args, "repeat", 1), out var parseError);
        if (chord is null) return ToolValidation.Invalid("key_unsupported", parseError!);
        var d = KeyPolicy.Evaluate(w!, el, chord);
        if (d.Refused) return ToolValidation.Invalid("key_refused", d.Refusal!);
        ctx.Items["chord"] = chord;
        ctx.Items["window"] = w!;
        if (d.ApprovalReason is { } why)
            return ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "ui.key_chord",
                InvokeUiTool.OrganizationPlannerDigest(w!.Id, el?.Id ?? "-", chord.ToString()), $"Press {chord} in {w.ProcessName}?",
                [$"Window: {w.Title}", el is null ? "Where the cursor is" : $"Control: {Label(el)}", why], RiskTier.Moderate));
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        string scope = Scope(ctx), win = Str(args, "windowId");
        var elementId = args["elementId"] is null ? null : Str(args, "elementId");
        // A04: the window must still be the same one, unchanged in place, when the keys go out
        var seen = (UiWindow)ctx.Items["window"];
        var now = await Session.Ui.GetWindowAsync(win, ct);
        if (now is null || now.ProcessId != seen.ProcessId || now.ProcessStartUtc != seen.ProcessStartUtc || Session.Refusal(now) is not null)
            return ToolResult.Fail("window_changed", "That window changed or closed, so I didn't press anything. Observe it again.");
        if (elementId is not null)
        {
            if (await ChangedSinceObservedAsync(ctx, win, elementId, ct) is { } changed) return changed;
            ctx.Items["before"] = await Session.Ui.ReadElementAsync(scope, win, elementId, ct) is { } b ? b : "none";
        }
        ctx.EnsureCanWrite(ct);
        var chord = (KeyChord)ctx.Items["chord"];
        var approved = ctx.Approval is not null;
        var r = await Session.Ui.PressKeysAsync(scope, win, elementId, chord, focused => KeyPolicy.FocusGuard(now, focused, chord, approved), ct);
        return Operator.Acted(r, $"Pressed {(KeyChord)ctx.Items["chord"]}.");
    }

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var chord = (KeyChord)ctx.Items["chord"];
        if (args["elementId"] is null)
            return new ToolVerification(false, ToolOutcome.Partial, $"I pressed {chord}; I can't check what the app did with it.");
        var after = await Session.Ui.ReadElementAsync(Scope(ctx), Str(args, "windowId"), Str(args, "elementId"), ct);
        var before = ctx.Items.TryGetValue("before", out var b) ? b as UiElementState : null;
        if (after is null || before is null) return new ToolVerification(false, ToolOutcome.Partial, $"I pressed {chord}, but couldn't read the control back to check.");
        var changed = after.Value != before.Value || after.Toggle != before.Toggle || after.Expand != before.Expand || after.Selected != before.Selected
                      || after.Name != before.Name || after.ScrollVerticalPercent != before.ScrollVerticalPercent || after.ScrollHorizontalPercent != before.ScrollHorizontalPercent;
        return changed ? new ToolVerification(true, ToolOutcome.Success, $"Pressed {chord}; the control changed.")
                       : new ToolVerification(false, ToolOutcome.Partial, $"I pressed {chord}, but the control looks the same as before.");
    }
}

/// <summary>ui_drag: drag one observed element onto another in the same window, always with the user's approval. The
/// window must not have moved, resized or changed scaling since the observation; the button is always released.</summary>
public sealed class DragUiTool(UiSession session) : UiToolBase(session)
{
    public override ToolDefinition Definition { get; } = new(
        "ui_drag",
        "Drag an item onto another control in the same window (e.g. a card to another column, a file to a folder pane), by element ids from the latest ui_observe. The user approves each drag. Checked by observing where the item ended up.",
        Schema.Object(
            ("windowId", Schema.Str("windowId", Operator.WindowIdPattern, 40), true),
            ("sourceElementId", Schema.Str("The item to drag", Operator.ElementIdPattern, 8), true),
            ("targetElementId", Schema.Str("Where to drop it", Operator.ElementIdPattern, 8), true)),
        RiskTier.Moderate, true);

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var (w, err) = await Session.ResolveAsync(Str(args, "windowId"), ct);
        if (err is not null) return err;
        if (Element(ctx, w!.Id, Str(args, "sourceElementId"), out var src, out var snap) is { } e1) return e1;
        if (Element(ctx, w.Id, Str(args, "targetElementId"), out var dst) is { } e2) return e2;
        if (src!.Id == dst!.Id) return ToolValidation.Invalid("same_element", "The item and the drop target are the same control.");
        if (!src.Enabled || !dst.Enabled) return ToolValidation.Invalid("element_disabled", "One of those controls is disabled right now.");
        if (DragGuard.Check(w, snap!, src, dst) is { } refused) return refused;
        if (await DragGuard.ScalingChangedAsync(Session.Ui, w, snap!, ct) is { } scaled) return scaled;
        ctx.Items["snapshot"] = snap!;
        ctx.Items["names"] = (src.Name, dst.Name);
        return ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "ui.drag",
            InvokeUiTool.OrganizationPlannerDigest(w.Id, src.Id, dst.Id, src.Name, dst.Name), $"Drag {Label(src)} onto {Label(dst)} in {w.ProcessName}?",
            [$"Window: {w.Title}", $"From: {Label(src)}", $"To: {Label(dst)}", "VoxStride will move the mouse; moving it yourself stops the drag."], RiskTier.Moderate,
            Scope: AppStepGrants.ScopeFor(w.ProcessName)));
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        // A04: re-check right before input (the user may have taken a while to approve)
        var (w, err) = await Session.ResolveAsync(Str(args, "windowId"), ct);
        if (err is not null) return ToolResult.Fail(err.ErrorCode ?? "window_gone", err.Message ?? "That window changed.");
        var snap = (UiSnapshot)ctx.Items["snapshot"];
        var src = snap.Elements.First(x => x.Id == Str(args, "sourceElementId"));
        var dst = snap.Elements.First(x => x.Id == Str(args, "targetElementId"));
        var refused = DragGuard.Check(w!, snap, src, dst) ?? await DragGuard.ScalingChangedAsync(Session.Ui, w!, snap, ct);
        if (refused is not null) return ToolResult.Fail(refused.ErrorCode!, refused.Message!);
        var changed = await ChangedSinceObservedAsync(ctx, w!.Id, src.Id, ct) ?? await ChangedSinceObservedAsync(ctx, w.Id, dst.Id, ct);
        if (changed is not null) return changed;
        ctx.EnsureCanWrite(ct);
        var r = await Session.Ui.DragAsync(Scope(ctx), w!.Id, src.Id, dst.Id, ct);
        return Operator.Acted(r, "Dragged.");
    }

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var (srcName, _) = ((string, string))ctx.Items["names"];
        if (srcName.Length == 0) return new ToolVerification(false, ToolOutcome.Partial, "I dragged it, but the item has no name I could look for afterwards.");
        var scope = Scope(ctx);
        var target = await Session.Ui.ReadElementAsync(scope, Str(args, "windowId"), Str(args, "targetElementId"), ct);
        var snap = (UiSnapshot)ctx.Items["snapshot"];
        var targetRect = target?.Bounds ?? Rect(snap.Elements.First(x => x.Id == Str(args, "targetElementId")));
        // an independent observation in a throwaway scope, so the run's own element ids stay valid
        var verifyScope = scope + "/verify/" + ctx.StepId;
        try
        {
            var fresh = await Session.Ui.ObserveAsync(verifyScope, Str(args, "windowId"), srcName, 50, ct);
            var landed = fresh?.Elements.Any(e => e.Name == srcName && targetRect.Contains(e.X + e.Width / 2, e.Y + e.Height / 2)) == true;
            return landed ? new ToolVerification(true, ToolOutcome.Success, $"\"{srcName}\" is in the target now.")
                          : new ToolVerification(false, ToolOutcome.Partial, $"I dragged it, but I can't see \"{srcName}\" inside the target afterwards.");
        }
        finally { Session.Ui.ReleaseScope(verifyScope); }
    }

    internal static UiRect Rect(UiElement e) => new(e.X, e.Y, e.Width, e.Height);
}

/// <summary>A04 checks for coordinate input: the window must be exactly where and how it was observed.</summary>
internal static class DragGuard
{
    public static ToolValidation? Check(UiWindow now, UiSnapshot snap, UiElement src, UiElement dst)
    {
        if (snap.WindowRect is not { } seen) return ToolValidation.Invalid("no_geometry", "This observation has no window position, so I can't drag safely. Observe again.");
        var current = new UiRect(now.X, now.Y, now.Width, now.Height);
        if (current != seen) return ToolValidation.Invalid("window_moved", "The window moved or changed size since I looked. Observe it again.");
        var s = DragUiTool.Rect(src);
        var d = DragUiTool.Rect(dst);
        if (s.IsEmpty || d.IsEmpty) return ToolValidation.Invalid("element_hidden", "One of those controls isn't visible.");
        var (sx, sy) = s.Center;
        var (dx, dy) = d.Center;
        if (!current.Contains(sx, sy) || !current.Contains(dx, dy)) return ToolValidation.Invalid("outside_window", "I only drag within one window, and part of that is outside it.");
        return null;
    }

    /// <summary>The display scaling under the window changed since the observation (moved to another monitor, DPI change).</summary>
    public static async Task<ToolValidation?> ScalingChangedAsync(IUiAutomation ui, UiWindow w, UiSnapshot snap, CancellationToken ct)
    {
        if (snap.Dpi <= 0) return null;
        var p = await ui.GetPlacementAsync(w.Id, ct);
        return p is { Dpi: > 0 } && p.Dpi != snap.Dpi ? ToolValidation.Invalid("dpi_changed", "The display scaling changed since I looked. Observe the window again.") : null;
    }
}
