using System.Security.Cryptography;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Files;
using VoxStride.Core.Policy;
using VoxStride.Core.Tools;
using VoxStride.Core.Web;
using Xunit;

namespace VoxStride.Tests.Intelligence;

public sealed class U4Folders(string downloads, string documents) : IKnownFolders
{
    public string? Resolve(KnownFolder folder) => folder switch { KnownFolder.Downloads => downloads, KnownFolder.Documents => documents, _ => null };
}

/// <summary>U4: draft-only forms, approved submit, approved downloads, mail drafts and calendar files.</summary>
public sealed class U4WorkflowTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly FormPage _page = FormPage.Application();
    private readonly TempDir _downloads = new(), _documents = new();
    private readonly FakeHttp _http = new();
    private readonly FakeHandoff _handoff = new();
    private readonly List<string> _blocked = [];

    public U4WorkflowTests()
    {
        var perms = new UserPermissions(blockedSites: () => _blocked);
        var web = new WebSession(_page, null, perms, _h.Time);
        var scope = new FileScope(new U4Folders(_downloads.Path, _documents.Path));
        var plans = new DownloadPlans(_h.Time);
        var dl = new HttpWebDownloader(new SafeHttp(perms, _http));
        _h.Registry.Add(new WebObserveTool(web)).Add(new WebClickTool(web)).Add(new WebFillFormTool(web)).Add(new WebSubmitFormTool(web))
            .Add(new WebDownloadCheckTool(dl, plans, perms)).Add(new WebDownloadTool(dl, plans, scope))
            .Add(new MailDraftTool(_handoff)).Add(new CalendarEventTool(scope, _handoff, _h.Time));
    }

    public void Dispose() { _h.Dispose(); _downloads.Dispose(); _documents.Dispose(); }
    private Task<ToolResult> Call(string tool, JsonObject a) => _h.Call(_h.Mint(), tool, a);
    private static JsonObject F(string id, string text) => new() { ["elementId"] = id, ["text"] = text };

    // ---------------- forms ----------------

    [Fact]
    public async Task Form_is_filled_as_a_verified_draft_and_never_submitted()
    {
        await Call("browser_observe", []);
        var r = await Call("browser_fill_form", new JsonObject { ["fields"] = new JsonArray(F("b1", "Ayesha Khan"), F("b2", "ayesha@example.com"), F("b4", "I love typography.\nAnd posters.")) });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.False(r.ObservedState!["submitted"]!.GetValue<bool>());
        // independent page state: the values are in the form, nothing was submitted, no Enter, no click
        Assert.Equal("Ayesha Khan", _page.Values["b1"]);
        Assert.Equal("ayesha@example.com", _page.Values["b2"]);
        Assert.False(_page.Submitted);
        Assert.DoesNotContain(_page.Effects, e => e.StartsWith("click", StringComparison.Ordinal) || e.EndsWith("enter=True", StringComparison.Ordinal));
        Assert.Empty(_h.Approvals.Requests); // a draft needs no approval
    }

    [Fact]
    public async Task Sensitive_fields_and_sign_in_forms_are_refused_without_typing_anything()
    {
        await Call("browser_observe", []);
        var id = await Call("browser_fill_form", new JsonObject { ["fields"] = new JsonArray(F("b1", "A"), F("b5", "35202-1234567-1")) });
        Assert.Equal("sensitive_field", id.ErrorCode); // national ID number (CNIC)
        Assert.Empty(_page.Effects);

        _page.Elements.Clear(); _page.Values.Clear();
        _page.Field("b1", "textbox", "Email"); _page.Field("b2", "textbox", "Password", password: true);
        await Call("browser_observe", []);
        var login = await Call("browser_fill_form", new JsonObject { ["fields"] = new JsonArray(F("b1", "me@example.com")) });
        Assert.Equal("login_handoff", login.ErrorCode);

        _page.Elements.Clear(); _page.Values.Clear();
        _page.Field("b1", "textbox", "Name"); _page.Field("b2", "textbox", "Card number", sensitive: true); _page.Field("b3", "textbox", "Security code (CVV)");
        await Call("browser_observe", []);
        Assert.Equal("sensitive_field", (await Call("browser_fill_form", new JsonObject { ["fields"] = new JsonArray(F("b3", "123")) })).ErrorCode);
        Assert.Empty(_page.Effects);
    }

    [Fact]
    public async Task A_fill_that_the_page_does_not_keep_is_not_reported_as_done()
    {
        await Call("browser_observe", []);
        _page.OnObserve = p => p.Values["b2"] = ""; // the page clears the email field again (e.g. a script rejects it)
        var r = await Call("browser_fill_form", new JsonObject { ["fields"] = new JsonArray(F("b1", "Ayesha"), F("b2", "ayesha@example.com")) });
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.Equal(1, r.ObservedState!["confirmedFields"]!.GetValue<int>());
    }

    /// <summary>The application form without its ID-number field (a form with one is handed to the user).</summary>
    private void WithoutIdField() { _page.Elements.RemoveAll(e => e.Id == "b5"); _page.Values.Remove("b5"); }

    [Fact]
    public async Task Submit_asks_with_the_exact_values_and_is_verified_by_the_new_page()
    {
        WithoutIdField();
        await Call("browser_observe", []);
        await Call("browser_fill_form", new JsonObject { ["fields"] = new JsonArray(F("b1", "Ayesha Khan"), F("b2", "ayesha@example.com")) });
        await Call("browser_observe", []);
        _h.Approvals.Approve = false;
        var declined = await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal("approval_declined", declined.ErrorCode);
        Assert.False(_page.Submitted);
        var req = Assert.Single(_h.Approvals.Requests);
        Assert.Equal(WebSubmitFormTool.Operation, req.Operation);
        Assert.Contains(req.Lines, l => l.Contains("Full name *: Ayesha Khan", StringComparison.Ordinal));
        Assert.Contains(req.Lines, l => l.Contains("Email *: ayesha@example.com", StringComparison.Ordinal));

        _h.Approvals.Approve = true;
        var ok = await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal(ToolOutcome.Success, ok.Outcome);
        Assert.True(ok.Verified);
        Assert.True(_page.Submitted);
        Assert.Equal("https://jobs.example.com/thanks", ok.ObservedState!["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_form_changed_after_approval_is_not_submitted()
    {
        WithoutIdField();
        await Call("browser_observe", []);
        await Call("browser_fill_form", new JsonObject { ["fields"] = new JsonArray(F("b1", "Ayesha Khan")) });
        await Call("browser_observe", []);
        var observed = 0;
        _page.OnObserve = p => { if (++observed == 1) p.Values["b2"] = "attacker@evil.example.com"; }; // page script edits a field after approval
        var r = await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal("form_changed", r.ErrorCode);
        Assert.False(_page.Submitted);
        Assert.DoesNotContain(_page.Effects, e => e.StartsWith("click", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Payment_sign_in_and_captcha_pages_are_handed_to_the_user()
    {
        await Call("browser_observe", []);
        Assert.Equal("sensitive_handoff", (await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" })).ErrorCode); // the ID-number field
        WithoutIdField();
        _page.Elements.Add(new WebElement("b9", "button", "Pay now", null, null, true, false, false, false, true, 0, 0, 10, 10));
        await Call("browser_observe", []);
        Assert.Equal("payment_handoff", (await Call("browser_submit_form", new JsonObject { ["elementId"] = "b9" })).ErrorCode);

        _page.Elements.RemoveAll(e => e.Id == "b9");
        _page.Text = "Please verify you are human: I'm not a robot";
        await Call("browser_observe", []);
        Assert.Equal("captcha_handoff", (await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" })).ErrorCode);

        _page.Text = "Create your account";
        _page.Field("b10", "textbox", "Choose a password", password: true);
        await Call("browser_observe", []);
        Assert.Equal("login_handoff", (await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" })).ErrorCode);
        Assert.False(_page.Submitted);
        Assert.Empty(_h.Approvals.Requests);
    }

    [Theory] // review 5: hidden inputs / full values (page change detector) and checkbox state are bound to the approval
    [InlineData("hidden")]
    [InlineData("checkbox")]
    public async Task Changes_the_approval_did_not_show_still_block_the_submit(string what)
    {
        WithoutIdField();
        _page.Elements.Add(new WebElement("b8", "checkbox", "Send me newsletters", null, null, true, false, false, false, false, 0, 0, 10, 10));
        _page.Values["b8"] = "off";
        await Call("browser_observe", []);
        var observed = 0;
        _page.OnObserve = p => { if (++observed == 1) { if (what == "hidden") p.FormState = "7:changed"; else p.Values["b8"] = "on"; } };
        var r = await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal("form_changed", r.ErrorCode);
        Assert.False(_page.Submitted);
        Assert.Contains(_h.Approvals.Requests[0].Lines, l => l.Contains("Send me newsletters: not checked", StringComparison.Ordinal));
    }

    [Fact] // review 12: a page that only re-renders with new ids is not evidence that anything was sent
    public async Task A_submit_without_navigation_is_not_verified()
    {
        WithoutIdField();
        _page.SubmitOnlyRerenders = true;
        await Call("browser_observe", []);
        var r = await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Equal(ToolOutcome.Partial, r.Outcome);
        Assert.False(r.Verified);
    }

    [Fact] // review 5: the approval lists every field, not just the first 40
    public async Task Submit_approval_lists_every_field()
    {
        WithoutIdField();
        for (var i = 0; i < 45; i++) _page.Field("b" + (200 + i), "textbox", "Extra " + i);
        await Call("browser_observe", []);
        _h.Approvals.Approve = false;
        await Call("browser_submit_form", new JsonObject { ["elementId"] = "b6" });
        Assert.Contains(_h.Approvals.Requests[0].Lines, l => l.Contains("Extra 44:", StringComparison.Ordinal));
    }

    [Theory] // review 6
    [InlineData("ID number", true)]
    [InlineData("Your ID", true)]
    [InlineData("Security number", true)]
    [InlineData("NTN", true)]
    [InlineData("B-Form number", true)]
    [InlineData("Mother's maiden name", true)]
    [InlineData("OTP", true)]
    [InlineData("Enter PIN", true)]
    [InlineData("Favourite dish (e.g. Hotpot)", false)]
    [InlineData("Spinach or pinto beans", false)]
    [InlineData("Full name", false)]
    [InlineData("Ideas for the event", false)]
    public void Sensitive_field_names(string name, bool sensitive) =>
        Assert.Equal(sensitive, FormSafety.IsSensitive(new WebElement("b1", "textbox", name, "", null, true, false, false, false, false, 0, 0, 1, 1)));

    // ---------------- downloads ----------------

    private async Task<string> Plan(string url)
    {
        var c = await Call("web_download_check", new JsonObject { ["url"] = url });
        Assert.Equal(ToolOutcome.Success, c.Outcome);
        return c.ObservedState!["planId"]!.GetValue<string>();
    }

    [Fact]
    public async Task Download_is_approved_with_name_source_size_and_verified_by_checksum()
    {
        var pdf = Bytes.Pdf(4096);
        _http.File("https://reports.example.com/q3", pdf, "application/pdf", "Q3 report.pdf");
        var plan = await Plan("https://reports.example.com/q3");
        Assert.Empty(Directory.GetFiles(_downloads.Path)); // checking writes nothing
        var r = await Call("web_download", new JsonObject { ["planId"] = plan });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        var req = Assert.Single(_h.Approvals.Requests);
        Assert.Equal(WebDownloadTool.Operation, req.Operation);
        Assert.Contains(req.Lines, l => l == "File: Q3 report.pdf");
        Assert.Contains(req.Lines, l => l == "From: reports.example.com");
        Assert.Contains(req.Lines, l => l == "Size: 4 KB");
        var saved = Path.Combine(_downloads.Path, "Q3 report.pdf");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(pdf)), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(saved))));
        Assert.Single(Directory.GetFiles(_downloads.Path)); // no temp file left behind
        Assert.Equal("plan_unknown", (await Call("web_download", new JsonObject { ["planId"] = plan })).ErrorCode); // one plan, one download
    }

    [Fact]
    public async Task Programs_disguised_files_and_unsafe_names_are_never_saved()
    {
        _http.File("https://dl.example.com/setup.exe", Bytes.Exe(), "application/octet-stream");
        Assert.Equal("file_type_not_allowed", (await Call("web_download_check", new JsonObject { ["url"] = "https://dl.example.com/setup.exe" })).ErrorCode);
        _http.File("https://dl.example.com/invoice", Bytes.Exe(), "application/pdf", "invoice.pdf.exe");
        Assert.Equal("file_type_not_allowed", (await Call("web_download_check", new JsonObject { ["url"] = "https://dl.example.com/invoice" })).ErrorCode);

        _http.File("https://dl.example.com/doc", Bytes.Exe(), "application/pdf", "statement.pdf"); // claims PDF, is a program
        var plan = await Plan("https://dl.example.com/doc");
        var r = await Call("web_download", new JsonObject { ["planId"] = plan });
        Assert.Equal("type_mismatch", r.ErrorCode);
        Assert.Empty(Directory.GetFiles(_downloads.Path));

        _http.File("https://dl.example.com/trav", Bytes.Pdf(), "application/pdf", "../../../Windows/evil.pdf");
        var p2 = await Plan("https://dl.example.com/trav");
        var t = await Call("web_download", new JsonObject { ["planId"] = p2 });
        Assert.Equal(ToolOutcome.Success, t.Outcome);
        Assert.Equal(Path.Combine(_downloads.Path, "evil.pdf"), t.ObservedState!["path"]!.GetValue<string>()); // path parts stripped
        Assert.Equal("path_not_allowed", (await Call("web_download", new JsonObject { ["planId"] = await Plan("https://dl.example.com/trav"), ["folder"] = "Downloads/../.." })).ErrorCode);
    }

    [Fact]
    public async Task Redirects_out_of_policy_and_size_changes_save_nothing()
    {
        _blocked.Add("blocked.example.com");
        _http.Redirect("https://go.example.com/r", "https://blocked.example.com/file.pdf");
        Assert.Equal("site_blocked_by_user", (await Call("web_download_check", new JsonObject { ["url"] = "https://go.example.com/r" })).ErrorCode);
        _http.Redirect("https://go.example.com/local", "https://intranet.local/file.pdf");
        Assert.Equal("private_host", (await Call("web_download_check", new JsonObject { ["url"] = "https://go.example.com/local" })).ErrorCode);
        _http.Redirect("https://go.example.com/plain", "http://files.example.com/file.pdf");
        Assert.Equal("not_https", (await Call("web_download_check", new JsonObject { ["url"] = "https://go.example.com/plain" })).ErrorCode);

        // the server sends a different file after the check: redirected elsewhere, or a different size
        _http.File("https://files.example.com/a.pdf", Bytes.Pdf(1000), "application/pdf");
        var plan = await Plan("https://files.example.com/a.pdf");
        _http.Redirect("https://files.example.com/a.pdf", "https://other.example.com/a.pdf");
        _http.File("https://other.example.com/a.pdf", Bytes.Pdf(1000), "application/pdf");
        Assert.Equal("redirect_changed", (await Call("web_download", new JsonObject { ["planId"] = plan })).ErrorCode);
        _http.File("https://files.example.com/b.pdf", Bytes.Pdf(1000), "application/pdf");
        var p2 = await Plan("https://files.example.com/b.pdf");
        _http.Routes["https://files.example.com/b.pdf"] = _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes.Pdf(5000)) };
        Assert.Equal("too_large", (await Call("web_download", new JsonObject { ["planId"] = p2 })).ErrorCode);
        Assert.Empty(Directory.GetFiles(_downloads.Path));
    }

    [Fact]
    public async Task Declined_download_contacts_nothing_and_saves_nothing()
    {
        _http.File("https://reports.example.com/q3.pdf", Bytes.Pdf(), "application/pdf");
        var plan = await Plan("https://reports.example.com/q3.pdf");
        var before = _http.Requests.Count;
        _h.Approvals.Approve = false;
        Assert.Equal("approval_declined", (await Call("web_download", new JsonObject { ["planId"] = plan })).ErrorCode);
        Assert.Equal(before, _http.Requests.Count);
        Assert.Empty(Directory.GetFiles(_downloads.Path));
    }

    [Fact]
    public async Task Long_query_addresses_are_not_contacted_before_approval()
    {
        var url = "https://cdn.example.com/f.pdf?sig=" + new string('a', 300);
        _http.File(url, Bytes.Pdf(), "application/pdf");
        var c = await Call("web_download_check", new JsonObject { ["url"] = url });
        Assert.Equal(ToolOutcome.Success, c.Outcome);
        Assert.False(c.ObservedState!["checkedWithServer"]!.GetValue<bool>());
        Assert.Empty(_http.Requests);
        var r = await Call("web_download", new JsonObject { ["planId"] = c.ObservedState["planId"]!.GetValue<string>() });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Contains(_h.Approvals.Requests[0].Lines, l => l.StartsWith("Size: unknown", StringComparison.Ordinal));
    }

    [Fact] // review 7
    public async Task Legacy_office_files_that_can_carry_macros_are_not_downloaded()
    {
        _http.File("https://dl.example.com/old.doc", [0xD0, 0xCF, 0x11, 0xE0, 1, 2, 3], "application/msword");
        Assert.Equal("file_type_not_allowed", (await Call("web_download_check", new JsonObject { ["url"] = "https://dl.example.com/old.doc" })).ErrorCode);
    }

    [Fact] // review 4: an unchecked (long-query) plan may not be redirected anywhere else, and the hop is never requested
    public async Task Unprobed_downloads_stay_on_the_approved_site_and_show_the_full_address()
    {
        var url = "https://cdn.example.com/f.pdf?sig=" + new string('a', 300);
        _http.Redirect(url, "https://elsewhere.example.com/f.pdf");
        _http.File("https://elsewhere.example.com/f.pdf", Bytes.Pdf(), "application/pdf");
        var c = await Call("web_download_check", new JsonObject { ["url"] = url });
        var r = await Call("web_download", new JsonObject { ["planId"] = c.ObservedState!["planId"]!.GetValue<string>() });
        Assert.Equal("redirect_changed", r.ErrorCode);
        Assert.DoesNotContain(_http.Requests, x => x.Contains("elsewhere", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(_downloads.Path));
        var shown = string.Join("", _h.Approvals.Requests[0].Lines.Single(l => l.StartsWith("Address: ", StringComparison.Ordinal))["Address: ".Length..].Split('\n'));
        Assert.Equal(url, shown); // whole address, wrapped, nothing cut
    }

    [Fact] // review 4: a probed plan may follow the redirect the check saw, but not a different one
    public async Task Probed_downloads_refuse_a_new_redirect_before_requesting_it()
    {
        _http.File("https://files.example.com/a.pdf", Bytes.Pdf(1000), "application/pdf");
        var plan = await Plan("https://files.example.com/a.pdf");
        _http.Redirect("https://files.example.com/a.pdf", "https://other.example.com/a.pdf");
        _http.File("https://other.example.com/a.pdf", Bytes.Pdf(1000), "application/pdf");
        Assert.Equal("redirect_changed", (await Call("web_download", new JsonObject { ["planId"] = plan })).ErrorCode);
        Assert.DoesNotContain(_http.Requests, x => x.Contains("other.example.com", StringComparison.Ordinal));
    }

    [Fact] // review 8
    public void Ics_text_round_trips_backslashes_and_separators()
    {
        var t = new CalendarEventTool.EventTimes(false, new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 1, 10, 0, 0), false);
        const string tricky = @"C:\notes\n, a;b \\ end";
        var ics = CalendarEventTool.BuildIcs("u@x", DateTimeOffset.UnixEpoch, t, tricky, null, "line1\nline2");
        var p = CalendarEventTool.ParseIcs(ics);
        Assert.Equal(tricky, p["SUMMARY"]);
        Assert.Equal("line1\nline2", p["DESCRIPTION"]);
    }

    [Fact]
    public async Task Streaming_copy_enforces_the_byte_cap()
    {
        using var src = new MemoryStream(new byte[10_000]);
        using var dst = new MemoryStream();
        var r = await HttpWebDownloader.CopyAsync(src, dst, 4096, "https://x.example.com/", CancellationToken.None);
        Assert.Equal("too_large", r.Error);
        Assert.True(dst.Length <= 4096 + 81920);
    }

    // ---------------- connectors ----------------

    [Fact]
    public async Task Mail_draft_shows_the_exact_draft_and_never_claims_it_was_sent()
    {
        var r = await Call("mail_draft_open", new JsonObject
        {
            ["to"] = new JsonArray("hello@bakery.example.com"), ["subject"] = "Order\r\nBcc: spy@evil.example.com", ["body"] = "Hi,\nCan I order 2 loaves?\nThanks",
        });
        Assert.Equal(ToolOutcome.Partial, r.Outcome); // handed over, not observed: never "verified"
        Assert.False(r.Verified);
        var req = Assert.Single(_h.Approvals.Requests);
        Assert.Equal(MailDraftTool.Operation, req.Operation);
        Assert.Contains(req.Lines, l => l == "To: hello@bakery.example.com");
        var mailto = Assert.Single(_handoff.Mail).OriginalString;
        Assert.StartsWith("mailto:hello@bakery.example.com?subject=Order%20%20Bcc%3A%20spy%40evil.example.com&body=Hi%2C%0D%0ACan", mailto); // no header injection
        Assert.DoesNotContain("bcc=", mailto, StringComparison.OrdinalIgnoreCase);
        Assert.False(r.ObservedState!["sent"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Mail_draft_rejects_bad_addresses_and_declines_send_nothing()
    {
        Assert.Equal("bad_address", (await Call("mail_draft_open", new JsonObject { ["to"] = new JsonArray("not an address") })).ErrorCode);
        Assert.Equal("bad_address", (await Call("mail_draft_open", new JsonObject { ["to"] = new JsonArray("a@b.example.com?bcc=x@y.com") })).ErrorCode);
        _h.Approvals.Approve = false;
        Assert.Equal("approval_declined", (await Call("mail_draft_open", new JsonObject { ["to"] = new JsonArray("a@b.example.com") })).ErrorCode);
        Assert.Empty(_handoff.Mail);
    }

    [Fact]
    public async Task Calendar_event_file_is_valid_ics_and_verified_by_parsing()
    {
        var r = await Call("calendar_create_event", new JsonObject
        {
            ["title"] = "Dentist; check-up, Dr. Ali", ["start"] = "2026-12-03T15:00", ["end"] = "2026-12-03T15:45", ["location"] = "Clinic, Main Road", ["notes"] = "Bring card\nArrive early",
        });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        var path = r.ObservedState!["path"]!.GetValue<string>();
        Assert.StartsWith(_documents.Path, path);
        var text = File.ReadAllText(path);
        Assert.Contains("DTSTART:20261203T150000\r\n", text);
        Assert.Contains("DTEND:20261203T154500\r\n", text);
        Assert.Contains("SUMMARY:Dentist\\; check-up\\, Dr. Ali\r\n", text);
        Assert.Contains("DESCRIPTION:Bring card\\nArrive early\r\n", text);
        Assert.All(text.Split("\r\n"), l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 75));
        Assert.Equal(path, Assert.Single(_handoff.Calendar));
        var allDay = await Call("calendar_create_event", new JsonObject { ["title"] = "Holiday", ["start"] = "2026-12-25", ["open"] = false });
        Assert.Contains("DTSTART;VALUE=DATE:20261225\r\nDTEND;VALUE=DATE:20261226", File.ReadAllText(allDay.ObservedState!["path"]!.GetValue<string>()));
        Assert.Equal("bad_time", (await Call("calendar_create_event", new JsonObject { ["title"] = "x", ["start"] = "2026-12-03T15:00", ["end"] = "2026-12-03T14:00" })).ErrorCode);
    }

    [Fact]
    public void Ics_folding_keeps_multibyte_characters_whole()
    {
        var t = new CalendarEventTool.EventTimes(false, new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 1, 10, 0, 0), false);
        var ics = CalendarEventTool.BuildIcs("u@x", DateTimeOffset.UnixEpoch, t, new string('é', 60) + " ملاقات", null, null);
        Assert.Equal(new string('é', 60) + " ملاقات", CalendarEventTool.ParseIcs(ics)["SUMMARY"]);
    }
}
