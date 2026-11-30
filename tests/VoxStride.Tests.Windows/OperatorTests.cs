using System.Diagnostics;
using VoxStride.Core.Tools;
using VoxStride.Windows;
using Xunit;
using Xunit.Abstractions;

namespace VoxStride.Tests.Windows;

/// <summary>
/// U3 on a real Windows desktop (CI runner): per-run element scopes, scroll, idempotent state, option selection, key
/// chords, drag and drop between two lists, display and window placement, all against the fixture app and checked by
/// reading UI Automation / window state back. Each test writes an "E2E-U3" line so CI logs show what ran.
/// </summary>
[Collection("Desktop")]
public sealed class OperatorTests(ITestOutputHelper output) : IDisposable
{
    private readonly WindowsUiAutomation _ui = new();
    private readonly List<Process> _started = [];
    private const string Task1 = "task:test:1";

    private async Task<UiWindow> Start(string title, bool alt = false)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        var exe = Directory.GetFiles(Path.Combine(dir!.FullName, "tests", "VoxStride.UiFixture", "bin"), "VoxStride.UiFixture.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
        var p = Process.Start(new ProcessStartInfo(exe, $"\"{title}\"" + (alt ? " alt" : "")) { UseShellExecute = false })!;
        _started.Add(p);
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 30000)
        {
            await Task.Delay(150);
            var w = (await _ui.ListWindowsAsync(CancellationToken.None)).FirstOrDefault(x => x.ProcessId == p.Id && x.Title == title);
            if (w is null) continue;
            var snap = await _ui.ObserveAsync(w.Id, null, 200, CancellationToken.None);
            if (snap is not null && snap.Elements.Any(e => e.Name == "Card A") && snap.Elements.Any(e => e.Name == "Notes")) return w;
        }
        throw new TimeoutException($"fixture \"{title}\" did not become ready");
    }

    private static UiElement Find(UiSnapshot s, string name, string? role = null) =>
        s.Elements.FirstOrDefault(e => e.Name == name && (role is null || e.Role == role))
        ?? throw new InvalidOperationException($"'{name}' not found in: " + string.Join(", ", s.Elements.Select(e => $"{e.Role}:{e.Name}[{string.Join("/", e.Actions)}]")));

    private Task<UiSnapshot?> Observe(string scope, UiWindow w) => _ui.ObserveAsync(scope, w.Id, null, 300, CancellationToken.None);

    [Fact]
    public async Task Two_scopes_keep_their_own_element_references()
    {
        var w = await Start("Scopes " + Guid.NewGuid().ToString("N")[..6]);
        var conv = (await Observe(ElementScopes.Conversation, w))!;
        var task = (await Observe(Task1, w))!;                                         // the task observes after the conversation
        var convBox = Find(conv, "Subscribe");
        var taskBox = Find(task, "Subscribe");
        Assert.NotEqual(convBox.Id, taskBox.Id);                                         // ids are never shared between observations
        var a = await _ui.InvokeAsync(ElementScopes.Conversation, w.Id, convBox.Id, "toggle", CancellationToken.None);
        Assert.True(a.Ok && a.Verified, a.Message);                                      // the conversation's ids survived the task's observation
        var b = await _ui.InvokeAsync(Task1, w.Id, convBox.Id, "toggle", CancellationToken.None);
        Assert.Equal("element_stale", b.Error);                                          // ...and are not valid in the task's scope
        _ui.ReleaseScope(Task1);
        Assert.Equal("element_stale", (await _ui.InvokeAsync(Task1, w.Id, taskBox.Id, "toggle", CancellationToken.None)).Error);
        output.WriteLine("E2E-U3: ran — conversation and task scopes kept separate element references");
    }

    [Fact]
    public async Task Scroll_state_and_option_are_read_back()
    {
        var w = await Start("Ops " + Guid.NewGuid().ToString("N")[..6]);
        var s = (await Observe(Task1, w))!;
        var list = Find(s, "Long list");
        Assert.Contains("scroll", list.Actions);
        var before = await _ui.ReadElementAsync(Task1, w.Id, list.Id, CancellationToken.None);
        var scrolled = await _ui.ScrollAsync(Task1, w.Id, list.Id, new UiScroll(ScrollDirection.Down, true, 1), CancellationToken.None);
        Assert.True(scrolled.Ok, scrolled.Message);
        var after = await _ui.ReadElementAsync(Task1, w.Id, list.Id, CancellationToken.None);
        Assert.True(after!.ScrollVerticalPercent > before!.ScrollVerticalPercent, $"scroll {before.ScrollVerticalPercent} -> {after.ScrollVerticalPercent}");

        var box = Find(s, "Subscribe");
        Assert.True((await _ui.SetStateAsync(Task1, w.Id, box.Id, "on", CancellationToken.None)).Ok);
        Assert.Equal("On", (await _ui.ReadElementAsync(Task1, w.Id, box.Id, CancellationToken.None))!.Toggle);
        var again = await _ui.SetStateAsync(Task1, w.Id, box.Id, "on", CancellationToken.None);
        Assert.Equal("On", again.OldValue);                                              // idempotent
        Assert.Equal("On", (await _ui.ReadElementAsync(Task1, w.Id, box.Id, CancellationToken.None))!.Toggle);

        var tree = s.Elements.First(e => e.Name == "Advanced" && e.Actions.Contains("expand"));
        Assert.True((await _ui.SetStateAsync(Task1, w.Id, tree.Id, "expanded", CancellationToken.None)).Ok);
        Assert.Equal("Expanded", (await _ui.ReadElementAsync(Task1, w.Id, tree.Id, CancellationToken.None))!.Expand);

        var size = Find(s, "Size");
        var chosen = await _ui.SelectOptionAsync(Task1, w.Id, size.Id, "Large", CancellationToken.None);
        Assert.True(chosen.Ok, chosen.Message);
        var read = await _ui.ReadElementAsync(Task1, w.Id, size.Id, CancellationToken.None);
        Assert.Contains("Large", read!.Value);
        output.WriteLine($"E2E-U3: ran — scrolled {before.ScrollVerticalPercent:0}%→{after.ScrollVerticalPercent:0}%, checkbox on (idempotent), tree expanded, drop-down = {read.Value}");
    }

    [Fact]
    public async Task A_key_chord_reaches_the_control_and_leaves_no_key_held()
    {
        var w = await Start("Keys " + Guid.NewGuid().ToString("N")[..6]);
        Assert.True((await _ui.FocusAsync(w.Id, CancellationToken.None)).Ok);
        var s = (await Observe(Task1, w))!;
        var notes = Find(s, "Notes", "edit");
        Assert.True((await _ui.SetValueAsync(Task1, w.Id, notes.Id, "quiet words", CancellationToken.None)).Ok);
        var guardSaw = new List<string>();
        var r = await _ui.PressKeysAsync(Task1, w.Id, notes.Id, new KeyChord(true, false, false, "u"), f => { guardSaw.Add(f.Name); return null; }, CancellationToken.None);
        Assert.Contains("Notes", guardSaw);                                              // the guard saw the control that really had focus
        Assert.True(r.Ok, r.Message);
        string? value = null;
        for (var i = 0; i < 20 && value != "QUIET WORDS"; i++) { await Task.Delay(50); value = (await _ui.ReadElementAsync(Task1, w.Id, notes.Id, CancellationToken.None))?.Value; }
        Assert.Equal("QUIET WORDS", value);
        Assert.False(UiNative.AnyModifierHeld(), "a modifier is still held after the chord");
        output.WriteLine("E2E-U3: ran — ctrl+u reached the Notes box (app shortcut verified by read-back), no modifier left down");
    }

    [Fact]
    public async Task Drag_moves_a_card_between_lists_and_always_releases_the_button()
    {
        var w = await Start("Drag " + Guid.NewGuid().ToString("N")[..6]);
        Assert.True((await _ui.FocusAsync(w.Id, CancellationToken.None)).Ok);
        var s = (await Observe(Task1, w))!;
        var card = s.Elements.First(e => e.Name == "Card A" && e.Role == "listitem");
        var done = Find(s, "Done", "list");
        var r = await _ui.DragAsync(Task1, w.Id, card.Id, done.Id, CancellationToken.None);
        Assert.True(r.Ok, r.Message);
        Assert.False(UiNative.LeftButtonDown(), "mouse button still down");
        UiSnapshot? after = null;
        var doneRect = new UiRect(done.X, done.Y, done.Width, done.Height);
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(100);
            after = await _ui.ObserveAsync("verify", w.Id, "Card A", 50, CancellationToken.None);
            if (after?.Elements.Any(e => doneRect.Contains(e.X + e.Width / 2, e.Y + e.Height / 2)) == true) break;
        }
        Assert.Contains(after!.Elements, e => doneRect.Contains(e.X + e.Width / 2, e.Y + e.Height / 2));

        // cancelled half-way: the button is released and nothing is left held
        var s2 = (await Observe(Task1, w))!;
        var cardB = s2.Elements.First(e => e.Name == "Card B" && e.Role == "listitem");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        try { await _ui.DragAsync(Task1, w.Id, cardB.Id, Find(s2, "Done", "list").Id, cts.Token); } catch (OperationCanceledException) { }
        Assert.False(UiNative.LeftButtonDown(), "mouse button still down after cancel");
        output.WriteLine("E2E-U3: ran — dragged Card A to Done (verified by re-observation); cancelled drag released the button");
    }

    [Fact]
    public async Task Windows_are_placed_by_their_visible_frame_and_read_back()
    {
        var w = await Start("Place " + Guid.NewGuid().ToString("N")[..6]);
        var monitors = await _ui.ListMonitorsAsync(CancellationToken.None);
        Assert.NotEmpty(monitors);
        var main = monitors.Single(m => m.Primary);
        Assert.True(main.Dpi >= 96 && !main.WorkArea.IsEmpty);
        var target = WindowLayouts.Compute("left", main.WorkArea, 1)[0];
        Assert.True((await _ui.SetPlacementAsync(w.Id, target, CancellationToken.None)).Ok);
        var p = await _ui.GetPlacementAsync(w.Id, CancellationToken.None);
        Assert.True(WindowLayouts.Matches(p!, target), $"frame {p!.Frame} vs {target.Frame}");
        Assert.Equal(main.Id, p.MonitorId);

        Assert.True((await _ui.SetPlacementAsync(w.Id, new UiPlacementTarget(WindowShowState.Maximized, null), CancellationToken.None)).Ok);
        Assert.Equal(WindowShowState.Maximized, (await _ui.GetPlacementAsync(w.Id, CancellationToken.None))!.State);
        Assert.True((await _ui.SetPlacementAsync(w.Id, new UiPlacementTarget(WindowShowState.Minimized, null), CancellationToken.None)).Ok);
        Assert.Equal(WindowShowState.Minimized, (await _ui.GetPlacementAsync(w.Id, CancellationToken.None))!.State);
        var centre = WindowLayouts.Compute("center", main.WorkArea, 1)[0];
        Assert.True((await _ui.SetPlacementAsync(w.Id, centre, CancellationToken.None)).Ok);
        var back = await _ui.GetPlacementAsync(w.Id, CancellationToken.None);
        Assert.True(WindowLayouts.Matches(back!, centre), $"frame {back!.Frame} vs {centre.Frame}");
        output.WriteLine($"E2E-U3: ran — {monitors.Count} display(s), main {main.WorkArea} at {main.Dpi} dpi; left half, maximize, minimize, centre all read back");
    }

    [Fact]
    public async Task The_held_out_layout_is_operated_by_names_not_positions()
    {
        var w = await Start("Alt " + Guid.NewGuid().ToString("N")[..6], alt: true);
        var s = (await Observe(Task1, w))!;
        var name = Find(s, "Your name", "edit");
        Assert.True((await _ui.SetValueAsync(Task1, w.Id, name.Id, "Ada", CancellationToken.None)).Ok);
        Assert.True((await _ui.InvokeAsync(Task1, w.Id, Find(s, "Say hello", "button").Id, "invoke", CancellationToken.None)).Ok);
        Assert.True((await _ui.SelectOptionAsync(Task1, w.Id, Find(s, "Text size").Id, "Medium", CancellationToken.None)).Ok);
        Assert.True((await _ui.SetStateAsync(Task1, w.Id, Find(s, "Newsletter").Id, "on", CancellationToken.None)).Ok);
        await Task.Delay(200);
        var after = (await _ui.ObserveAsync("verify", w.Id, null, 300, CancellationToken.None))!;
        Assert.Contains(after.Elements, e => e.Name == "Hello, Ada!");
        Assert.Contains("Medium", (await _ui.ReadElementAsync(Task1, w.Id, Find(s, "Text size").Id, CancellationToken.None))!.Value);
        output.WriteLine("E2E-U3: ran — relabelled/moved layout completed by control names and patterns");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);

    [Fact]
    public async Task Keys_go_only_where_the_guard_allows_and_stop_when_the_user_types_or_holds_a_modifier()
    {
        var w = await Start("Guard " + Guid.NewGuid().ToString("N")[..6]);
        Assert.True((await _ui.FocusAsync(w.Id, CancellationToken.None)).Ok);
        var s = (await Observe(Task1, w))!;
        var notes = Find(s, "Notes", "edit");
        Assert.True((await _ui.SetValueAsync(Task1, w.Id, notes.Id, "abc", CancellationToken.None)).Ok);
        Assert.True((await _ui.PressKeysAsync(Task1, w.Id, notes.Id, new KeyChord(false, false, false, "end"), _ => null, CancellationToken.None)).Ok);

        // no control named: the guard sees the focused control (Notes) and can refuse; nothing is typed then
        var seen = new List<string>();
        var refused = await _ui.PressKeysAsync(Task1, w.Id, null, new KeyChord(true, false, false, "u"), f => { seen.Add(f.Name); return "refused by test"; }, CancellationToken.None);
        Assert.Equal("focus_refused", refused.Error);
        Assert.Contains("Notes", seen);
        await Task.Delay(150);
        Assert.Equal("abc", (await _ui.ReadElementAsync(Task1, w.Id, notes.Id, CancellationToken.None))!.Value);   // Ctrl+U never arrived

        // the user presses a key in the middle of a repeated key: we stop
        var typing = _ui.PressKeysAsync(Task1, w.Id, notes.Id, new KeyChord(false, false, false, "left", 20), _ => null, CancellationToken.None);
        var before = UiNative.LastInputTick();
        for (var k = 0; k < 6 && !typing.IsCompleted; k++)                              // a user typing a few keys
        {
            await Task.Delay(60);
            keybd_event(0x87 /* F24: harmless */, 0, 0, 0); keybd_event(0x87, 0, 2, 0);
        }
        var stopped = await typing;
        output.WriteLine($"E2E-U3: last-input tick {before} -> {UiNative.LastInputTick()}, result {stopped.Error ?? "ok"}: {stopped.Message}");
        Assert.Contains(stopped.Error, new[] { "user_input", "keys_held" });

        // the user holds Shift in the middle: we stop (Win key would turn our next key into a Win+ shortcut)
        var held = _ui.PressKeysAsync(Task1, w.Id, notes.Id, new KeyChord(false, false, false, "right", 20), _ => null, CancellationToken.None);
        await Task.Delay(120);
        keybd_event(0x10, 0, 0, 0);
        UiActionResult heldResult;
        try { heldResult = await held; } finally { keybd_event(0x10, 0, 2, 0); }
        Assert.Contains(heldResult.Error, new[] { "keys_held", "user_input" });
        await Task.Delay(50);
        Assert.False(UiNative.AnyModifierHeld(), "a modifier is still held");
        output.WriteLine($"E2E-U3: ran — focus guard saw [{string.Join(", ", seen)}] and blocked Ctrl+U; user key stopped a repeat ({stopped.Message}); held Shift stopped a repeat ({heldResult.Message})");
    }

    [Fact]
    public void Plus_and_minus_use_the_layout_independent_keypad_keys()
    {
        Assert.Equal((ushort)0x6B, UiNative.VkOf("plus").Vk);
        Assert.Equal((ushort)0x6D, UiNative.VkOf("minus").Vk);
        Assert.Equal((ushort)'S', UiNative.VkOf("s").Vk);
    }

    public void Dispose()
    {
        foreach (var p in _started) { try { if (!p.HasExited) p.Kill(); } catch (Exception) { } p.Dispose(); }
        _ui.Dispose();
    }
}
