using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

public enum DictationKind { None, Start, Stop, Send }

public sealed record DictationCommand(DictationKind Kind, string? App = null);

/// <summary>
/// Dictation mode (owner request 2026-12-04, log 04:23–04:26: "start typing into WhatsApp" never typed anything
/// because the model kept asking for "the specific words"). The phrases are recognised locally, so the app itself, not
/// the model, decides what is typed: after "start typing into &lt;app&gt;" every following utterance is typed verbatim
/// into that window until "stop typing"; "send it" sends what was typed (Enter, which still needs a spoken yes or a
/// click, like every Send) and ends dictation.
/// </summary>
public static partial class DictationCommands
{
    public static DictationCommand Classify(string words)
    {
        var w = Normal(words);
        if (w.Length == 0) return new(DictationKind.None);
        if (Stop().IsMatch(w)) return new(DictationKind.Stop);
        if (Send().IsMatch(w)) return new(DictationKind.Send);
        var m = Start().Match(w);
        if (m.Success) return new(DictationKind.Start, Clean(m.Groups["app"].Value));
        var u = StartUrdu().Match(w);
        if (u.Success) return new(DictationKind.Start, Clean(u.Groups["app"].Value));
        return new(DictationKind.None);
    }

    /// <summary>The text to type for one utterance: the user's words as said, trimmed, one sentence per utterance
    /// separated by a space from what came before.</summary>
    public static string TextOf(string words) => Regex.Replace(words.Trim(), @"\s+", " ");

    private static string Normal(string s) => Regex.Replace(s.Trim().TrimEnd('.', '!', '?', '،', '۔').ToLowerInvariant(), @"\s+", " ");

    private static string? Clean(string app)
    {
        var a = Regex.Replace(app, @"^(?:the|my)\s+", "").Trim().TrimEnd('.', ',');
        a = Regex.Replace(a, @"\s+(?:app|application|window|chat)$", "");
        return a.Length is > 0 and <= 60 ? a : null;
    }

    [GeneratedRegex(@"^(?:ok(?:ay)?[, ]+|please[, ]+|now[, ]+)*(?:stop|end|finish|quit|cancel) (?:the )?(?:typing|dictation|dictating|writing)(?: now| please)?$|^(?:typing|likhna) (?:band|khatam) (?:karo|kar do|kardo)$|^bas(?: karo)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Stop();

    [GeneratedRegex(@"^(?:ok(?:ay)?[, ]+|please[, ]+|now[, ]+)*(?:send it|send this|send the message|send|bhej do|send kar do|send kardo)(?: now| please)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Send();

    [GeneratedRegex(@"^(?:ok(?:ay)?[, ]+|please[, ]+|now[, ]+|can you[, ]+)*(?:start|begin) (?:typing|dictation|dictating|writing)(?: (?:into|in|on|to|for) (?<app>.+?))?(?: (?:for me|please|now))?$|^(?:type|write) (?:everything|what) i (?:say|tell you) (?:into|in|on) (?<app>.+?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Start();

    [GeneratedRegex(@"^(?:(?<app>.+?) (?:mein|me|main|par|pe) )?(?:typing|type karna|likhna) shuru (?:karo|kar do|kardo)$", RegexOptions.CultureInvariant)]
    private static partial Regex StartUrdu();
}

/// <summary>
/// Types one dictated utterance verbatim into the text field of a window the user named (dictation mode). The words
/// are the user's own, so they authorize typing them; pressing Enter (send) is approved like every other send.
/// Never types into password fields or command windows.
/// </summary>
public sealed class DictationTypeTool(UiSession session) : UiToolBase(session)
{
    public const int MaxChars = 2_000;

    public override ToolDefinition Definition { get; } = new(
        "dictation_type",
        "Dictation mode: type the user's words verbatim into the main text field of a window (found by app or window title), or press Enter to send what was typed. VoxStride calls this itself while dictation is on.",
        Schema.Object(
            ("app", Schema.Str("App or window title, e.g. Notepad, WhatsApp, Word", null, 80), true),
            ("text", Schema.Str("Exactly what the user said", null, MaxChars), false),
            ("send", Schema.Bool("true = press Enter to send what was typed"), false)),
        RiskTier.LowReversible, true);

    /// <summary>The window of the app the user named: foreground first, then process name, then title.</summary>
    public static UiWindow? FindWindow(IReadOnlyList<UiWindow> windows, string app)
    {
        var a = app.Trim();
        bool Proc(UiWindow w) => w.ProcessName.Equals(a, StringComparison.OrdinalIgnoreCase) || w.ProcessName.Replace(" ", "").Contains(a.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
        bool Title(UiWindow w) => w.Title.Contains(a, StringComparison.OrdinalIgnoreCase);
        return windows.Where(Proc).OrderByDescending(w => w.Foreground).FirstOrDefault()
            ?? windows.Where(Title).OrderByDescending(w => w.Foreground).FirstOrDefault();
    }

    /// <summary>The field to type into: the largest enabled, non-password edit or document control.</summary>
    public static UiElement? TextField(UiSnapshot s) =>
        s.Elements.Where(e => e.Enabled && !e.IsPassword && e.Role.ToLowerInvariant() is "edit" or "document" or "text field" or "textbox" or "richedit")
            .OrderByDescending(e => (long)e.Width * e.Height).FirstOrDefault();

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var send = args["send"] is JsonValue sv && sv.TryGetValue<bool>(out var b) && b;
        var text = Str(args, "text");
        if (!send && text.Trim().Length == 0) return ToolValidation.Invalid("nothing_to_type", "There are no words to type.");
        var win = FindWindow(await Session.Ui.ListWindowsAsync(ct), Str(args, "app"));
        if (win is null) return ToolValidation.Invalid("window_not_found", $"I can't find {Str(args, "app")} open. Open it first, then say 'start typing into {Str(args, "app")}' again.");
        var snap = await Session.Ui.ObserveAsync(Scope(ctx), win.Id, null, 300, ct);
        if (snap is null) return ToolValidation.Invalid("observe_failed", $"I can't read {win.ProcessName}'s window.");
        var field = TextField(snap);
        if (field is null) return ToolValidation.Invalid("no_text_field", $"I can't find a place to type in {win.ProcessName}. Click the text box once, then tell me what to type.");
        if (UiSession.TypingRefusal(win, field) is { } refused) return ToolValidation.Invalid("command_window", refused);
        Session.Remember(Scope(ctx), snap);
        ctx.Items["window"] = win; ctx.Items["field"] = field;
        if (send)
            return ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, "dictation.send",
                InvokeUiTool.OrganizationPlannerDigest(win.Id, field.Id, "send"), $"Send what I typed in {win.ProcessName}?",
                [$"Window: {win.Title}", "This presses Enter, which sends the message."], RiskTier.Moderate));
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var win = (UiWindow)ctx.Items["window"]; var field = (UiElement)ctx.Items["field"];
        var send = args["send"] is JsonValue sv && sv.TryGetValue<bool>(out var b) && b;
        ctx.EnsureCanWrite(ct);
        var text = send ? "\n" : DictationCommands.TextOf(Str(args, "text")) + " ";
        var r = await Session.Ui.TypeTextAsync(Scope(ctx), win.Id, field.Id, text, ct);
        if (!r.Ok) return ToolResult.Fail(r.Error ?? "type_failed", r.Message ?? "I stopped typing.");
        var state = new JsonObject { ["app"] = win.ProcessName, ["window"] = win.Title, ["typed"] = send ? "(Enter)" : text.TrimEnd(), ["verified"] = r.Verified };
        return new ToolResult(r.Verified ? ToolOutcome.Success : ToolOutcome.Partial, state, null,
            send ? $"Sent in {win.ProcessName}." : $"Typed in {win.ProcessName}.", r.Verified, false, [], null, TimeSpan.Zero);
    }
}
