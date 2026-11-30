using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;
using Ctl = VoxStride.Tests.Intelligence.FakeDesktop.Ctl;

namespace VoxStride.Tests.Intelligence;

/// <summary>U3 priority 2: generic operator actions (scroll, state, options, key chords, drag, window arrangement,
/// workspaces) through the real broker against a synthetic desktop. Verification always comes from reading the
/// desktop again; refusals must leave zero input.</summary>
public sealed class U3OperatorTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly FakeDesktop _d = new();
    private readonly UiSession _session;
    private readonly FakeApps _apps;
    private readonly InMemoryWorkspaceStore _store = new();

    public U3OperatorTests()
    {
        _session = new UiSession(_d, time: _h.Time);
        _apps = new FakeApps(_d);
        _h.Registry.Add(new ListWindowsTool(_session)).Add(new ObserveUiTool(_session)).Add(new ScrollUiTool(_session)).Add(new SetStateUiTool(_session))
            .Add(new SelectOptionUiTool(_session)).Add(new PressKeysUiTool(_session)).Add(new DragUiTool(_session)).Add(new ArrangeWindowsTool(_session))
            .Add(new SaveWorkspaceTool(_session, _store, _apps)).Add(new RestoreWorkspaceTool(_session, _store, _apps, _apps)).Add(new ListWorkspacesTool(_store));
    }

    public void Dispose() => _h.Dispose();

    private Task<ToolResult> Call(string tool, JsonObject args) => _h.Call(_h.Mint(), tool, args);
    private static ExecutionStatus S(ToolResult r) => ExecutionStatuses.Classify(r, true);

    /// <summary>Observes the window and returns the element id of the control with that name.</summary>
    private async Task<string> Id(FakeDesktop.Win w, string name)
    {
        var r = await Call("ui_observe", new JsonObject { ["windowId"] = w.Id });
        Assert.Null(r.ErrorCode);
        return r.ObservedState!["elements"]!.AsArray().First(e => e!["name"]!.GetValue<string>() == name)!["id"]!.GetValue<string>();
    }

    /// <summary>One observation, several element ids (ids from an older observation of the same run are replaced).</summary>
    private async Task<string[]> ElementIds(FakeDesktop.Win w, params string[] names)
    {
        var r = await Call("ui_observe", new JsonObject { ["windowId"] = w.Id });
        var els = r.ObservedState!["elements"]!.AsArray();
        return names.Select(n => els.First(e => e!["name"]!.GetValue<string>() == n)!["id"]!.GetValue<string>()).ToArray();
    }

    private static JsonObject A(FakeDesktop.Win w, params (string K, JsonNode? V)[] kv)
    {
        var o = new JsonObject { ["windowId"] = w.Id };
        foreach (var (k, v) in kv) o[k] = v;
        return o;
    }

    // ---------------- scroll ----------------

    [Fact]
    public async Task Scroll_is_verified_by_reading_the_position_back()
    {
        var w = _d.Add("notesapp", "Notes", 0x10, new Ctl("list", "Items", "scroll") { V = 0 }, new Ctl("list", "Mute", "scroll"), new Ctl("button", "Ok", "invoke"));
        var r = await Call("ui_scroll", A(w, ("elementId", await Id(w, "Items")), ("direction", "down"), ("amount", "page")));
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Equal(25, _d.Windows[0].Controls[0].V);
        Assert.Contains("0%", r.Message);

        _d.Windows[0].Controls[0].V = 100;
        var atEnd = await Call("ui_scroll", A(w, ("elementId", await Id(w, "Items")), ("direction", "down")));
        Assert.Equal(ExecutionStatus.Verified, S(atEnd));
        Assert.Contains("already", atEnd.Message);

        var silent = await Call("ui_scroll", A(w, ("elementId", await Id(w, "Mute")), ("direction", "down")));   // no position to read back
        Assert.Equal(ExecutionStatus.Unverified, S(silent));

        var wrong = await Call("ui_scroll", A(w, ("elementId", await Id(w, "Ok")), ("direction", "down")));
        Assert.Equal("action_unsupported", wrong.ErrorCode);
    }

    // ---------------- set state ----------------

    [Fact]
    public async Task Set_state_is_idempotent_reports_the_old_value_and_catches_an_app_that_ignored_it()
    {
        var dark = new Ctl("checkbox", "Dark mode", "toggle") { Toggle = "Off" };
        var sticky = new Ctl("checkbox", "Autosave", "toggle") { Toggle = "Off", StickyState = true };
        var w = _d.Add("settingsapp", "Settings", 0x10, dark, sticky, new Ctl("checkbox", "Delete history on exit", "toggle") { Toggle = "Off" }, new Ctl("treeitem", "Advanced", "expand", "collapse") { Expand = "Collapsed" });
        var on = await Call("ui_set_state", A(w, ("elementId", await Id(w, "Dark mode")), ("state", "on")));
        Assert.Equal(ExecutionStatus.Verified, S(on));
        Assert.Contains("it was off", on.Message);
        Assert.Equal("On", dark.Toggle);
        Assert.True(WebSafety.CarriesUntrustedContent(on));                                                       // old state read from the app
        var back = await Call("ui_set_state", A(w, ("elementId", await Id(w, "Dark mode")), ("state", "off")));     // put back on request
        Assert.Equal(ExecutionStatus.Verified, S(back));
        Assert.Equal("Off", dark.Toggle);

        var ignored = await Call("ui_set_state", A(w, ("elementId", await Id(w, "Autosave")), ("state", "on")));
        Assert.Equal(ExecutionStatus.Unverified, S(ignored));                                                       // never "done"

        Assert.Equal(ExecutionStatus.Verified, S(await Call("ui_set_state", A(w, ("elementId", await Id(w, "Advanced")), ("state", "expanded")))));
        Assert.Equal("action_unsupported", (await Call("ui_set_state", A(w, ("elementId", await Id(w, "Advanced")), ("state", "on")))).ErrorCode);

        _h.Approvals.Approve = false;
        var risky = await Call("ui_set_state", A(w, ("elementId", await Id(w, "Delete history on exit")), ("state", "on")));
        Assert.Equal("approval_declined", risky.ErrorCode);
        Assert.Equal("ui.irreversible_setting", _h.Approvals.Requests.Single().Operation);
        Assert.DoesNotContain(_d.Inputs, i => i.Contains("Delete history", StringComparison.Ordinal));
    }

    // ---------------- select option ----------------

    [Fact]
    public async Task Select_option_reads_the_selection_back()
    {
        var size = new Ctl("combobox", "Font size", "expand", "collapse") { Value = "11" };
        size.Options.AddRange(["10", "11", "12", "14"]);
        var mode = new Ctl("combobox", "On close", "expand") { Value = "Keep" };
        mode.Options.AddRange(["Keep", "Erase all data"]);
        var w = _d.Add("writer", "Writer", 0x10, size, mode, new Ctl("button", "Apply", "invoke"));
        var r = await Call("ui_select_option", A(w, ("elementId", await Id(w, "Font size")), ("option", "14")));
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Equal("14", size.Value);
        // the old value is the app's own text: marked untrusted, so careful mode follows (integration review)
        Assert.Equal("11", r.ObservedState!["oldValue"]!.GetValue<string>());
        Assert.True(WebSafety.CarriesUntrustedContent(r));
        Assert.Equal("no_such_option", (await Call("ui_select_option", A(w, ("elementId", await Id(w, "Font size")), ("option", "99")))).ErrorCode);
        Assert.Equal("not_a_list", (await Call("ui_select_option", A(w, ("elementId", await Id(w, "Apply")), ("option", "x")))).ErrorCode);
        _h.Approvals.Approve = false;
        Assert.Equal("approval_declined", (await Call("ui_select_option", A(w, ("elementId", await Id(w, "On close")), ("option", "Erase all data")))).ErrorCode);
        Assert.Equal("Keep", mode.Value);
    }

    // ---------------- keys ----------------

    [Theory]
    [InlineData("notepad", "win+r")]
    [InlineData("notepad", "ctrl+alt+delete")]
    [InlineData("notepad", "ctrl+shift+escape")]
    [InlineData("notepad", "alt+tab")]
    [InlineData("notepad", "ctrl+escape")]
    [InlineData("notepad", "alt+space")]
    [InlineData("notepad", "f12")]
    [InlineData("notepad", "ctrl+shift+i")]
    [InlineData("notepad", "ctrl+`")]
    [InlineData("notepad", "ctrl+alt+t")]
    [InlineData("msedge", "ctrl+l")]
    [InlineData("chrome", "alt+d")]
    [InlineData("firefox", "f6")]
    [InlineData("msedge", "ctrl+shift+delete")]
    [InlineData("explorer", "ctrl+l")]
    [InlineData("explorer", "alt+d")]
    [InlineData("explorer", "f4")]
    [InlineData("explorer", "shift+delete")]
    [InlineData("Code", "ctrl+shift+p")]
    [InlineData("Code", "ctrl+j")]
    [InlineData("powershell", "ctrl+s")]
    [InlineData("WindowsTerminal", "down")]
    [InlineData("cmd", "enter")]
    [InlineData("SearchHost", "enter")]
    [InlineData("Taskmgr", "delete")]
    [InlineData("regedit", "f2")]
    public async Task Dangerous_shortcuts_and_command_windows_are_refused_with_zero_input(string process, string shortcut)
    {
        var w = _d.Add(process, "Target", 0x10, new Ctl("edit", "Body", "setvalue", "focus"));
        var r = await Call("ui_press_keys", A(w, ("shortcut", shortcut)));
        Assert.Contains(r.ErrorCode, new[] { "key_refused", "key_unsupported" });
        Assert.Empty(_d.Inputs);
        Assert.Empty(_h.Approvals.Requests);
    }

    [Theory]
    [InlineData("notepad", "enter")]
    [InlineData("outlook", "ctrl+enter")]
    [InlineData("notepad", "alt+f4")]
    [InlineData("msedge", "ctrl+w")]
    [InlineData("explorer", "delete")]
    public async Task Shortcuts_that_may_send_close_or_delete_ask_first(string process, string shortcut)
    {
        var w = _d.Add(process, "Target", 0x10);
        _h.Approvals.Approve = false;
        var r = await Call("ui_press_keys", A(w, ("shortcut", shortcut)));
        Assert.Equal("approval_declined", r.ErrorCode);
        Assert.Equal("ui.key_chord", _h.Approvals.Requests.Single().Operation);
        Assert.Empty(_d.Inputs);
    }

    [Fact]
    public async Task The_run_box_gets_no_keys_even_without_a_control()
    {
        var run = _d.Add("explorer", "Run", 0x10);
        Assert.Equal("key_refused", (await Call("ui_press_keys", A(run, ("shortcut", "ctrl+v")))).ErrorCode);
        Assert.Equal("key_refused", (await Call("ui_press_keys", A(run, ("shortcut", "enter")))).ErrorCode);
        Assert.Empty(_d.Inputs);
    }

    [Fact]
    public async Task A_password_field_never_gets_keys_and_the_windows_key_is_never_pressed()
    {
        var w = _d.Add("bankapp", "Login", 0x10, new Ctl("edit", "PIN", "setvalue", "focus") { Password = true });
        Assert.Equal("key_refused", (await Call("ui_press_keys", A(w, ("shortcut", "ctrl+v"), ("elementId", await Id(w, "PIN"))))).ErrorCode);
        Assert.Equal("key_unsupported", (await Call("ui_press_keys", A(w, ("shortcut", "Windows+E")))).ErrorCode);
        Assert.Equal("key_unsupported", (await Call("ui_press_keys", A(w, ("shortcut", "ctrl+s"), ("repeat", 3)))).ErrorCode);   // only movement keys repeat
        Assert.Empty(_d.Inputs);
    }

    [Fact]
    public async Task A_shortcut_is_verified_only_when_the_named_control_changed()
    {
        var body = new Ctl("edit", "Body", "setvalue", "focus") { Value = "hello" };
        var w = _d.Add("writer", "Writer", 0x10, body);
        _d.OnKeys = (_, c, k) => { if (c is not null && k.Ctrl && k.Key == "b") c.Value = "**" + c.Value + "**"; };
        var bold = await Call("ui_press_keys", A(w, ("shortcut", "ctrl+b"), ("elementId", await Id(w, "Body"))));
        Assert.Equal(ExecutionStatus.Verified, S(bold));
        var nothing = await Call("ui_press_keys", A(w, ("shortcut", "ctrl+i"), ("elementId", await Id(w, "Body"))));
        Assert.Equal(ExecutionStatus.Unverified, S(nothing));                                                       // pressed, but no visible effect
        var blind = await Call("ui_press_keys", A(w, ("shortcut", "down"), ("repeat", 3)));
        Assert.Equal(ExecutionStatus.Unverified, S(blind));                                                         // nothing to check against: never "done"
        Assert.Contains(_d.Inputs, i => i == "keys writer down x3");
    }

    [Fact]
    public async Task A04_keys_are_not_sent_when_the_window_changed_during_approval_or_focus_is_stolen()
    {
        var w = _d.Add("notepad", "Untitled", 0x10);
        var other = _d.Add("chatapp", "Chat", 0x20);
        // the app restarts with the same handle while the user reads the approval
        _h.Approvals.Override = req => { w.Start = w.Start.AddMinutes(1); return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "test"); };
        var r = await Call("ui_press_keys", A(w, ("shortcut", "enter")));
        Assert.Equal("window_changed", r.ErrorCode);
        Assert.Empty(_d.Inputs);

        _h.Approvals.Override = null;
        _d.BeforeInput = () => _d.Foreground = other.Id;                                                            // the user clicks another window
        var stolen = await Call("ui_press_keys", A(w, ("shortcut", "ctrl+s")));
        Assert.Equal("focus_changed", stolen.ErrorCode);
        Assert.Empty(_d.Inputs);
    }

    // ---------------- drag ----------------

    private (FakeDesktop.Win W, Ctl Card, Ctl Done) Board()
    {
        var card = new Ctl("listitem", "Card 7", "select") { Rect = new UiRect(150, 200, 120, 30) };
        var todo = new Ctl("list", "To do", "droptarget") { Rect = new UiRect(120, 150, 200, 400) };
        var done = new Ctl("list", "Done", "droptarget") { Rect = new UiRect(500, 150, 200, 400) };
        var w = _d.Add("boardapp", "Board", 0x10, card, todo, done);
        return (w, card, done);
    }

    [Fact]
    public async Task Drag_needs_approval_and_is_verified_by_where_the_item_ended_up()
    {
        var (w, card, done) = Board();
        var ids = await ElementIds(w, "Card 7", "Done");
        var r = await Call("ui_drag", A(w, ("sourceElementId", ids[0]), ("targetElementId", ids[1])));
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Equal("ui.drag", _h.Approvals.Requests.Single().Operation);
        Assert.True(done.Rect.Contains(card.Rect.Center.X, card.Rect.Center.Y));

        // the app refuses the drop: the item stays where it was, and the result says so
        var (w2, _, _) = (_d.Add("boardapp", "Board 2", 0x30, new Ctl("listitem", "Card 8", "select") { Rect = new UiRect(150, 200, 120, 30) }, new Ctl("list", "Locked", "select") { Rect = new UiRect(500, 150, 200, 400) }), 0, 0);
        var ids2 = await ElementIds(w2, "Card 8", "Locked");
        var refused = await Call("ui_drag", A(w2, ("sourceElementId", ids2[0]), ("targetElementId", ids2[1])));
        Assert.Equal(ExecutionStatus.Unverified, S(refused));
    }

    private async Task<(string, string)> Pair(FakeDesktop.Win w) { var ids = await ElementIds(w, "Card 7", "Done"); return (ids[0], ids[1]); }

    [Fact]
    public async Task A04_drag_refuses_when_the_window_moved_or_scaling_changed_and_declined_drags_send_nothing()
    {
        var (w, _, _) = Board();
        var (src, dst) = await Pair(w);
        _h.Approvals.Approve = false;
        Assert.Equal("approval_declined", (await Call("ui_drag", A(w, ("sourceElementId", src), ("targetElementId", dst)))).ErrorCode);
        _h.Approvals.Approve = true;

        w.Frame = w.Frame with { X = w.Frame.X + 40 };                                                              // moved after the observation
        Assert.Equal("window_moved", (await Call("ui_drag", A(w, ("sourceElementId", src), ("targetElementId", dst)))).ErrorCode);

        (src, dst) = await Pair(w);
        _h.Approvals.Override = req => { w.Frame = w.Frame with { Y = w.Frame.Y + 25 }; return new Approval(Guid.NewGuid(), req.RunId, req.ManifestDigest, req.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "t"); };
        Assert.Equal("window_moved", (await Call("ui_drag", A(w, ("sourceElementId", src), ("targetElementId", dst)))).ErrorCode); // moved while approving
        _h.Approvals.Override = null;

        (src, dst) = await Pair(w);
        w.Dpi = 144;                                                                                                // moved to a 150 % display
        _d.Monitors[0] = _d.Monitors[0] with { Dpi = 144 };
        Assert.Equal("dpi_changed", (await Call("ui_drag", A(w, ("sourceElementId", src), ("targetElementId", dst)))).ErrorCode);
        Assert.Empty(_d.Inputs);
    }

    [Fact]
    public async Task Drag_only_within_one_window()
    {
        var item = new Ctl("listitem", "Photo", "select") { Rect = new UiRect(150, 200, 50, 30) };
        var outside = new Ctl("pane", "Elsewhere", "droptarget") { Rect = new UiRect(1500, 900, 100, 100) };   // reported outside the window frame
        var w = _d.Add("photos", "Photos", 0x10, item, outside);
        var ids = await ElementIds(w, "Photo", "Elsewhere");
        Assert.Equal("outside_window", (await Call("ui_drag", A(w, ("sourceElementId", ids[0]), ("targetElementId", ids[1])))).ErrorCode);
        Assert.Empty(_d.Inputs);
        Assert.Empty(_h.Approvals.Requests);
    }

    // ---------------- arrange ----------------

    private static JsonArray Ids(params FakeDesktop.Win[] ws) => new(ws.Select(w => (JsonNode)w.Id!).ToArray());

    [Fact]
    public async Task Side_by_side_puts_two_windows_on_the_work_area_halves_and_reads_them_back()
    {
        var a = _d.Add("msedge", "Browser", 0x10);
        var b = _d.Add("notepad", "Editor", 0x20);
        a.State = WindowShowState.Maximized;
        var r = await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(a, b), ["layout"] = "side_by_side" });
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Equal(new UiRect(0, 0, 960, 1040), a.Frame);
        Assert.Equal(new UiRect(960, 0, 960, 1040), b.Frame);
        Assert.Equal(WindowShowState.Normal, a.State);
        Assert.Equal("maximized", r.ObservedState!["before"]![0]!["state"]!.GetValue<string>());                       // undo information
    }

    [Fact]
    public async Task Arrangement_honours_displays_and_scaling_and_reports_an_app_that_kept_its_own_size()
    {
        _d.Monitors.Add(new UiMonitor("DISPLAY2", new UiRect(1920, 0, 2560, 1440), new UiRect(1920, 0, 2560, 1400), 144, false));
        var a = _d.Add("msedge", "Browser", 0x10);
        var r = await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(a), ["layout"] = "right", ["display"] = 2 });
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Equal(new UiRect(1920 + 1280, 0, 1280, 1400), a.Frame);
        Assert.Equal("no_such_display", (await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(a), ["layout"] = "left", ["display"] = 3 })).ErrorCode);

        var stubborn = _d.Add("calc", "Calculator", 0x20);
        stubborn.MinSize = (700, 900);
        var small = await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(stubborn), ["layout"] = "custom", ["display"] = 1, ["leftPercent"] = 0, ["topPercent"] = 0, ["widthPercent"] = 20, ["heightPercent"] = 50 });
        Assert.Equal(ExecutionStatus.Unverified, S(small));
        Assert.Contains("minimum size", small.Message);
    }

    [Fact]
    public async Task Arrangement_validates_windows_and_counts_before_touching_anything()
    {
        var a = _d.Add("notepad", "Editor", 0x10);
        var uac = _d.Add("consent", "User Account Control", 0x20);
        Assert.Equal("window_not_allowed", (await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(a, uac), ["layout"] = "side_by_side" })).ErrorCode);
        Assert.Equal("wrong_window_count", (await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(a), ["layout"] = "side_by_side" })).ErrorCode);
        Assert.Equal("outside_screen", (await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(a), ["layout"] = "custom", ["leftPercent"] = 60, ["widthPercent"] = 60 })).ErrorCode);
        Assert.Empty(_d.Inputs);
    }

    [Fact]
    public void Layouts_cover_the_work_area_without_overlap()
    {
        var work = new UiRect(0, 0, 1920, 1040);
        var tiles = WindowLayouts.Compute("tile", work, 5);
        Assert.Equal(5, tiles.Count);
        var area = tiles.Sum(t => (long)t.Frame!.Value.Width * t.Frame.Value.Height);
        Assert.Equal((long)work.Width * work.Height, area);
        Assert.All(tiles, t => Assert.True(work.Contains(t.Frame!.Value)));
        for (var i = 0; i < tiles.Count; i++)
            for (var j = i + 1; j < tiles.Count; j++)
            {
                UiRect p = tiles[i].Frame!.Value, q = tiles[j].Frame!.Value;
                Assert.False(p.X < q.Right && q.X < p.Right && p.Y < q.Bottom && q.Y < p.Bottom, $"{p} overlaps {q}");
            }
        Assert.Equal(new UiRect(192, 104, 1536, 832), WindowLayouts.Compute("custom", work, 1, (10, 10, 80, 80))[0].Frame);
        Assert.Equal(12, WindowLayouts.Tolerance(144));
    }

    // ---------------- workspaces (B01 core) ----------------

    [Fact]
    public async Task A_workspace_is_saved_without_titles_and_restored_without_duplicate_windows()
    {
        _apps.Apps.Add(new AppEntry("app-edge", "Microsoft Edge", @"C:\Program Files\Edge\msedge.exe", [], "test"));
        _apps.Apps.Add(new AppEntry("app-np", "Notepad", @"C:\Windows\notepad.exe", [], "test"));
        var browser = _d.Add("msedge", "Bank statement - private", 0x10);
        var editor = _d.Add("notepad", "diary.txt - Notepad", 0x20);
        await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(browser, editor), ["layout"] = "side_by_side" });
        var save = await Call("workspace_save", new JsonObject { ["name"] = "work", ["windowIds"] = Ids(browser, editor) });
        Assert.Equal(ExecutionStatus.Verified, S(save));
        var json = System.Text.Json.JsonSerializer.Serialize(_store.All());
        Assert.DoesNotContain("Bank statement", json);
        Assert.DoesNotContain("diary", json);

        // tomorrow: the editor was closed, the browser was moved
        editor.Gone = true;
        browser.Frame = new UiRect(300, 300, 640, 480);
        var inputsBefore = _d.Inputs.Count;
        var r = await Call("workspace_restore", new JsonObject { ["name"] = "work" });
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Equal(new UiRect(0, 0, 960, 1040), browser.Frame);                                                   // the open window is reused
        Assert.Equal("Notepad", string.Join(",", _apps.Launched));
        var reopened = _d.Windows.Single(x => x.Process == "notepad" && !x.Gone);
        Assert.Equal(new UiRect(960, 0, 960, 1040), reopened.Frame);
        Assert.Equal(1, _d.Windows.Count(x => x.Process == "msedge" && !x.Gone));                                   // no duplicate browser

        // again: everything is open now, so nothing is launched
        var again = await Call("workspace_restore", new JsonObject { ["name"] = "work" });
        Assert.Equal(ExecutionStatus.Verified, S(again));
        Assert.Single(_apps.Launched);
        Assert.True(_d.Inputs.Count > inputsBefore);
    }

    [Fact]
    public async Task Two_windows_of_one_app_are_restored_as_two_windows_never_one_moved_twice()
    {
        _apps.Apps.Add(new AppEntry("app-np", "Notepad", @"C:\Windows\notepad.exe", [], "test"));
        var left = _d.Add("notepad", "a.txt - Notepad", 0x10);
        var right = _d.Add("notepad", "b.txt - Notepad", 0x20);
        await Call("apps_arrange_windows", new JsonObject { ["windowIds"] = Ids(left, right), ["layout"] = "side_by_side" });
        Assert.Equal(ExecutionStatus.Verified, S(await Call("workspace_save", new JsonObject { ["name"] = "two notes" })));
        right.Gone = true;
        left.Frame = new UiRect(10, 10, 300, 300);
        var r = await Call("workspace_restore", new JsonObject { ["name"] = "two notes" });
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Equal("Notepad", string.Join(",", _apps.Launched));                                                  // one more window opened
        var open = _d.Windows.Where(x => x.Process == "notepad" && !x.Gone).Select(x => x.Frame).OrderBy(f => f.X).ToList();
        Assert.Equal(2, open.Count);
        Assert.Equal(new UiRect(0, 0, 960, 1040), open[0]);
        Assert.Equal(new UiRect(960, 0, 960, 1040), open[1]);
    }

    [Fact]
    public async Task Restore_maps_a_disconnected_display_to_the_main_one_and_follows_resolution_changes()
    {
        _d.Monitors.Add(new UiMonitor("DISPLAY2", new UiRect(1920, 0, 1920, 1080), new UiRect(1920, 0, 1920, 1040), 96, false));
        var a = _d.Add("msedge", "Browser", 0x10);
        a.Frame = new UiRect(1920 + 960, 0, 960, 1040);                                                             // right half of display 2
        Assert.Equal(ExecutionStatus.Verified, S(await Call("workspace_save", new JsonObject { ["name"] = "two screens" })));

        _d.Monitors.RemoveAt(1);                                                                                     // laptop undocked
        _d.Monitors[0] = new UiMonitor("DISPLAY1", new UiRect(0, 0, 2880, 1620), new UiRect(0, 0, 2880, 1560), 144, true); // and scaling/resolution changed
        var r = await Call("workspace_restore", new JsonObject { ["name"] = "two screens" });
        Assert.Equal(ExecutionStatus.Verified, S(r));
        Assert.Contains("main display", r.Message);
        Assert.Equal(new UiRect(1440, 0, 1440, 1560), a.Frame);                                                     // right half of the main display
    }

    [Fact]
    public async Task Restore_reports_what_it_could_not_do_instead_of_claiming_success()
    {
        var a = _d.Add("unknownapp", "Tool", 0x10);
        Assert.Equal(ExecutionStatus.Verified, S(await Call("workspace_save", new JsonObject { ["name"] = "tools" })));
        a.Gone = true;                                                                                              // closed, and not in the app list
        var r = await Call("workspace_restore", new JsonObject { ["name"] = "tools" });
        Assert.Equal("restore_failed", r.ErrorCode);
        Assert.Equal("no_such_workspace", (await Call("workspace_restore", new JsonObject { ["name"] = "nope" })).ErrorCode);
        Assert.Equal("bad_name", (await Call("workspace_save", new JsonObject { ["name"] = "../../evil" })).ErrorCode);
    }

    [Fact]
    public void The_workspace_file_round_trips_and_stays_bounded()
    {
        var path = Path.Combine(_h.Temp.Path, "ws", "workspaces.json");
        var store = new JsonFileWorkspaceStore(path);
        for (var i = 0; i < WorkspaceRules.MaxWorkspaces + 5; i++)
            store.Save(new Workspace("w" + i, DateTimeOffset.UnixEpoch.AddMinutes(i), [new WorkspaceWindow("notepad", "app-np", "Notepad", "DISPLAY1", 0.5, 0, 0.5, 1, WindowShowState.Maximized)]));
        Assert.Equal(WorkspaceRules.MaxWorkspaces, new JsonFileWorkspaceStore(path).All().Count);
        var back = new JsonFileWorkspaceStore(path).Get("W24");
        Assert.NotNull(back);
        Assert.Equal(WindowShowState.Maximized, back.Windows[0].State);
        Assert.Null(new JsonFileWorkspaceStore(path).Get("w0"));                                                    // the oldest went first
    }

    // ---------------- integration with tasks and locks ----------------

    [Fact]
    public void New_tools_are_mapped_for_desktop_locks_and_task_isolation()
    {
        static IEnumerable<string> Keys(string tool, JsonObject args, bool mutates) => DesktopResources.ClaimsFor(tool, args, mutates).Select(c => c.Key + ":" + c.Access);
        Assert.Contains(ResourceClaim.ForegroundInput + ":Write", Keys("ui_press_keys", new JsonObject { ["windowId"] = "w10-1" }, true));
        Assert.Contains("ui:clipboard:Write", Keys("ui_press_keys", new JsonObject { ["windowId"] = "w10-1" }, true));
        Assert.Contains(ResourceClaim.ForegroundInput + ":Write", Keys("ui_drag", new JsonObject { ["windowId"] = "w10-1" }, true));
        Assert.Contains("window:w10-1:Write", Keys("ui_scroll", new JsonObject { ["windowId"] = "w10-1" }, true));
        Assert.DoesNotContain(ResourceClaim.ForegroundInput + ":Write", Keys("ui_scroll", new JsonObject { ["windowId"] = "w10-1" }, true));
        var arrange = Keys("apps_arrange_windows", new JsonObject { ["windowIds"] = new JsonArray("w10-1", "w20-2") }, true).ToList();
        Assert.Contains("window:w10-1:Write", arrange);
        Assert.Contains("window:w20-2:Write", arrange);
        Assert.Contains("workspaces:Write", Keys("workspace_save", [], true));
        Assert.Contains("workspaces:Read", Keys("workspace_list", [], false));
        foreach (var t in new[] { "ui_scroll", "ui_set_state", "ui_select_option", "ui_press_keys", "ui_drag" })
        {
            Assert.True(TaskRunner.UsesElementIds(t), t);
            Assert.False(TaskRunner.NeverInTasks(t), t);
        }
    }
}
