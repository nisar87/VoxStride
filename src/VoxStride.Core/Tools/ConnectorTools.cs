using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>
/// Hands work to the user's own apps without any account, API key or service: a mail draft through the mailto: link
/// (the mail app opens; the user sends), and a calendar file (.ics) the calendar app imports when the user confirms.
/// </summary>
public interface IExternalHandoff
{
    /// <summary>Opens the default mail app with this mailto: draft. Returns false when no app took it.</summary>
    Task<bool> OpenMailDraftAsync(Uri mailto, CancellationToken ct);
    /// <summary>Opens a .ics file (inside the allowed folders) with the default calendar app.</summary>
    Task<bool> OpenCalendarFileAsync(string path, CancellationToken ct);
}

/// <summary>
/// mail_draft_open — opens the user's mail app with a draft (to, cc, subject, body) through a mailto: link, after the
/// user approves the exact draft. Nothing is sent: the user reviews and presses Send in their mail app. No account
/// access, no attachments. VoxStride can't see the mail app, so the result is honestly reported as unconfirmed.
/// </summary>
public sealed partial class MailDraftTool(IExternalHandoff handoff) : ToolBase
{
    public const string Operation = "connector.mail_draft";
    public const int MaxMailtoLength = 2000; // Windows shell limit for a mailto: hand-off is about 2 KB

    public override ToolDefinition Definition { get; } = new(
        "mail_draft_open",
        "Open the user's mail app with a new email draft (recipients, subject, body) for them to review and send themselves. Nothing is sent by VoxStride. " +
        "The user approves the exact draft on screen first. No attachments.",
        Schema.Object(
            ("to", Schema.Array("Recipient email addresses", Schema.Str("Email address", null, 254), 10), true),
            ("cc", Schema.Array("Cc addresses", Schema.Str("Email address", null, 254), 10), false),
            ("subject", Schema.Str("Subject", null, 200), false),
            ("body", Schema.Str("Plain-text body", null, 1500), false)),
        RiskTier.LowReversible, true);

    [GeneratedRegex(@"^[A-Za-z0-9._+'-]{1,64}@[A-Za-z0-9-]{1,63}(\.[A-Za-z0-9-]{1,63})*\.[A-Za-z]{2,24}$")]
    private static partial Regex Email();

    private static List<string> Addresses(JsonObject a, string k) => (a[k] as JsonArray ?? []).Select(x => x?.GetValue<string>()?.Trim() ?? "").ToList();

    /// <summary>RFC 6068 mailto: link. Line breaks become CRLF; everything is percent-encoded.</summary>
    public static Uri BuildMailto(IReadOnlyList<string> to, IReadOnlyList<string> cc, string subject, string body)
    {
        // System.Uri parses "mailto:user@host" with an authority, so the first address stays literal (it was validated
        // strictly); further recipients go in "to=" (RFC 6068 §2) percent-encoded like every other value
        var q = new List<string>();
        if (to.Count > 1) q.Add("to=" + string.Join(",", to.Skip(1).Select(Uri.EscapeDataString)));
        if (cc.Count > 0) q.Add("cc=" + string.Join(",", cc.Select(Uri.EscapeDataString)));
        if (subject.Length > 0) q.Add("subject=" + Uri.EscapeDataString(subject));
        if (body.Length > 0) q.Add("body=" + Uri.EscapeDataString(body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal)));
        return new Uri("mailto:" + to[0] + (q.Count > 0 ? "?" + string.Join("&", q) : ""));
    }

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var to = Addresses(args, "to");
        var cc = Addresses(args, "cc");
        if (to.Count == 0) return Invalid("no_recipient", "Who should the email go to?");
        if (to.Concat(cc).FirstOrDefault(x => !Email().IsMatch(x)) is { } bad) return Invalid("bad_address", $"'{bad}' isn't a valid email address.");
        var subject = Clean(Str(args, "subject"), false);
        var body = Clean(Str(args, "body"), true);
        var mailto = BuildMailto(to, cc, subject, body);
        if (mailto.OriginalString.Length > MaxMailtoLength) return Invalid("draft_too_long", "That draft is too long to hand to the mail app; shorten the body (about 1,000 characters fit).");
        ctx.Items["mailto"] = mailto;
        var lines = new List<string> { "To: " + string.Join(", ", to) };
        if (cc.Count > 0) lines.Add("Cc: " + string.Join(", ", cc));
        lines.Add("Subject: " + (subject.Length > 0 ? subject : "(none)"));
        lines.Add("Body: " + (body.Length <= 400 ? body : body[..400] + $"… ({body.Length} characters)"));
        lines.Add("Nothing is sent: your mail app opens with this draft and you press Send yourself.");
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, Operation,
            InvokeUiTool.OrganizationPlannerDigest(mailto.OriginalString), "Open this email draft in your mail app?", lines, RiskTier.LowReversible)));
    }

    /// <summary>No control or invisible characters; the subject stays on one line (no header injection).</summary>
    private static string Clean(string s, bool multiline)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '\n' && multiline) { sb.Append('\n'); continue; }
            if (c is '\r' or '\n' or '\t') { sb.Append(' '); continue; }
            var cat = char.GetUnicodeCategory(c);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format) continue;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static ValueTask<ToolValidation> Invalid(string code, string msg) => ValueTask.FromResult(ToolValidation.Invalid(code, msg));

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        ctx.EnsureCanWrite(ct);
        var opened = await handoff.OpenMailDraftAsync((Uri)ctx.Items["mailto"], ct).ConfigureAwait(false);
        if (!opened) return ToolResult.Fail("no_mail_app", "No mail app opened the draft. Set a default mail app in Windows Settings › Apps › Default apps, or copy the text yourself.");
        // VoxStride can't see inside the mail app: the draft is handed over but not observed (S-07: never "verified")
        return ToolResult.Ok(new JsonObject { ["handedTo"] = "default mail app", ["sent"] = false },
            "I opened your mail app with the draft. I can't see the mail app, so please check the draft there; nothing has been sent.", false);
    }
}

/// <summary>
/// calendar_create_event — writes a standard calendar file (.ics, RFC 5545) for one event into an allowed folder and,
/// if asked, opens it so the user's calendar app can import it (the app asks the user to save it). No account access.
/// Verified by parsing the written file back.
/// </summary>
public sealed class CalendarEventTool(FileScope scope, IExternalHandoff? handoff = null, TimeProvider? time = null) : FileOpsToolBase(scope)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public override ToolDefinition Definition { get; } = new(
        "calendar_create_event",
        "Create a calendar event file (.ics) the user's calendar app can import — title, start, end, optional location and notes — in an allowed folder (default Documents), " +
        "and by default open it so the calendar app shows it for the user to save. Times are ISO 8601, e.g. 2026-12-03T15:00 (local time) or with an offset.",
        Schema.Object(
            ("title", Schema.Str("Event title", null, 200), true),
            ("start", Schema.Str("Start, ISO 8601 (e.g. 2026-12-03T15:00 or 2026-12-03 for all day)", @"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2})?(Z|[+-]\d{2}:\d{2})?)?$", 30), true),
            ("end", Schema.Str("End, same format (default: one hour after start, or the same day for all-day events)", @"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2})?(Z|[+-]\d{2}:\d{2})?)?$", 30), false),
            ("location", Schema.Str("Location", null, 200), false),
            ("notes", Schema.Str("Description", null, 2000), false),
            ("folder", Schema.Str("Where to save it (default Documents)", null, 400), false),
            ("open", Schema.Bool("Open it in the calendar app (default true)"), false)),
        RiskTier.LowReversible, true);

    public sealed record EventTimes(bool AllDay, DateTime Start, DateTime End, bool Utc);

    public static bool TryTimes(string start, string? end, out EventTimes times, out string error)
    {
        times = new EventTimes(false, default, default, false);
        error = "";
        var allDay = start.Length == 10;
        if (allDay)
        {
            if (!DateTime.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { error = "The start date isn't valid."; return false; }
            var e = d.AddDays(1);
            if (end is { Length: > 0 } && (!DateTime.TryParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ed) || (e = ed.AddDays(1)) <= d)) { error = "The end date must be a date on or after the start."; return false; }
            times = new EventTimes(true, d, e, false);
            return true;
        }
        var hasZone = start.EndsWith('Z') || start.Length > 16 && start[^6] is '+' or '-';
        if (!DateTimeOffset.TryParse(start, CultureInfo.InvariantCulture, hasZone ? DateTimeStyles.None : DateTimeStyles.AssumeLocal, out var s)) { error = "The start time isn't valid."; return false; }
        DateTimeOffset en = s.AddHours(1);
        if (end is { Length: > 0 })
        {
            if (end.Length == 10 || !DateTimeOffset.TryParse(end, CultureInfo.InvariantCulture, hasZone ? DateTimeStyles.None : DateTimeStyles.AssumeLocal, out en)) { error = "The end time isn't valid."; return false; }
            if (en <= s) { error = "The end must be after the start."; return false; }
            if (en - s > TimeSpan.FromDays(31)) { error = "That event is longer than a month; check the dates."; return false; }
        }
        times = hasZone ? new EventTimes(false, s.UtcDateTime, en.UtcDateTime, true) : new EventTimes(false, s.DateTime, en.DateTime, false);
        return true;
    }

    /// <summary>RFC 5545 text escaping and 75-octet line folding.</summary>
    public static string Escape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(";", "\\;", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);

    private static string Fold(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line);
        if (bytes.Length <= 75) return line;
        var sb = new StringBuilder();
        var count = 0;
        foreach (var r in line.EnumerateRunes())
        {
            var n = r.Utf8SequenceLength;
            if (count + n > 75) { sb.Append("\r\n "); count = 1; }
            sb.Append(r.ToString());
            count += n;
        }
        return sb.ToString();
    }

    public static string BuildIcs(string uid, DateTimeOffset stamp, EventTimes t, string title, string? location, string? notes)
    {
        string Fmt(DateTime d) => t.AllDay ? d.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : d.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture) + (t.Utc ? "Z" : "");
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//VoxStride//Calendar event//EN", "CALSCALE:GREGORIAN", "METHOD:PUBLISH",
            "BEGIN:VEVENT", "UID:" + uid, "DTSTAMP:" + stamp.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
            (t.AllDay ? "DTSTART;VALUE=DATE:" : "DTSTART:") + Fmt(t.Start), (t.AllDay ? "DTEND;VALUE=DATE:" : "DTEND:") + Fmt(t.End),
            "SUMMARY:" + Escape(title),
        };
        if (location is { Length: > 0 }) lines.Add("LOCATION:" + Escape(location));
        if (notes is { Length: > 0 }) lines.Add("DESCRIPTION:" + Escape(notes));
        lines.AddRange(["END:VEVENT", "END:VCALENDAR"]);
        return string.Join("\r\n", lines.Select(Fold)) + "\r\n";
    }

    /// <summary>Reads the properties of the first VEVENT back (unfolds lines, unescapes text).</summary>
    public static Dictionary<string, string> ParseIcs(string ics)
    {
        var unfolded = ics.Replace("\r\n ", "", StringComparison.Ordinal).Replace("\r\n\t", "", StringComparison.Ordinal);
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        var inEvent = false;
        foreach (var line in unfolded.Split("\r\n"))
        {
            if (line == "BEGIN:VEVENT") { inEvent = true; continue; }
            if (line == "END:VEVENT") break;
            var colon = line.IndexOf(':');
            if (!inEvent || colon <= 0) continue;
            var name = line[..colon].Split(';')[0];
            props.TryAdd(name, Unescape(line[(colon + 1)..]));
        }
        return props;
    }

    /// <summary>RFC 5545 §3.3.11 text unescaping in one pass (so "\\n" stays a backslash followed by n).</summary>
    public static string Unescape(string v)
    {
        var sb = new StringBuilder(v.Length);
        for (var i = 0; i < v.Length; i++)
        {
            if (v[i] != '\\' || i + 1 >= v.Length) { sb.Append(v[i]); continue; }
            var n = v[++i];
            sb.Append(n is 'n' or 'N' ? '\n' : n);
        }
        return sb.ToString();
    }

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var title = WebSafeLine(Str(args, "title"));
        if (title.Length == 0) return Invalid("no_title", "The event needs a title.");
        if (!TryTimes(Str(args, "start"), args["end"]?.GetValue<string>(), out var times, out var err)) return Invalid("bad_time", err);
        var folderText = args["folder"]?.GetValue<string>() is { Length: > 0 } f ? f : "Documents";
        if (!Scope.TryResolve(folderText, out var folder, out err)) return Invalid("path_not_allowed", err);
        if (!Directory.Exists(folder)) return Invalid("not_found", "That folder doesn't exist.");
        var stem = Tools.CreateFolderTool.IsReservedName(title) ? "Event" : new string(title.Where(c => "<>:\"/\\|?*".IndexOf(c) < 0).ToArray()).Trim().TrimEnd('.');
        if (stem.Length == 0) stem = "Event";
        if (stem.Length > 80) stem = stem[..80];
        var target = CreateDocumentTool.FreeName(folder, stem, "ics");
        if (!Scope.TryResolve(target, out target, out err)) return Invalid("path_not_allowed", err);
        ctx.Items["target"] = target;
        ctx.Items["times"] = times;
        ctx.Items["title"] = title;
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    private static string WebSafeLine(string s) => new string(s.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim();

    private static ValueTask<ToolValidation> Invalid(string code, string msg) => ValueTask.FromResult(ToolValidation.Invalid(code, msg));

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"];
        var times = (EventTimes)ctx.Items["times"];
        var uid = Guid.NewGuid().ToString("N") + "@voxstride.local";
        var ics = BuildIcs(uid, _time.GetUtcNow(), times, (string)ctx.Items["title"], args["location"]?.GetValue<string>(), args["notes"]?.GetValue<string>());
        ctx.Items["uid"] = uid;
        ctx.EnsureCanWrite(ct);
        await using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await fs.WriteAsync(Encoding.UTF8.GetBytes(ics), ct).ConfigureAwait(false);
        var opened = args["open"]?.GetValue<bool>() != false && handoff is not null && await handoff.OpenCalendarFileAsync(target, ct).ConfigureAwait(false);
        var when = times.AllDay ? times.Start.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture) : times.Start.ToString("ddd d MMM yyyy HH:mm", CultureInfo.InvariantCulture) + (times.Utc ? " UTC" : "");
        return ToolResult.Ok(new JsonObject { ["path"] = target, ["opened"] = opened, ["start"] = when },
            $"I created the calendar event \"{ctx.Items["title"]}\" for {when} ({Path.GetFileName(target)})" + (opened ? " and opened it; save it in your calendar app to add it." : "."), false, [target]);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"];
        try
        {
            var p = ParseIcs(File.ReadAllText(target));
            var ok = p.TryGetValue("UID", out var uid) && uid == (string)ctx.Items["uid"] && p.TryGetValue("SUMMARY", out var s) && s == (string)ctx.Items["title"] && p.ContainsKey("DTSTART") && p.ContainsKey("DTEND");
            return ValueTask.FromResult(new ToolVerification(ok, ok ? ToolOutcome.Success : ToolOutcome.Unknown, ok ? null : "The calendar file couldn't be read back."));
        }
        catch (IOException) { return ValueTask.FromResult(new ToolVerification(false, ToolOutcome.Unknown, "The calendar file couldn't be read back.")); }
    }
}
