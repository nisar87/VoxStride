using System.Runtime.InteropServices;
using System.Windows.Automation;
using VoxStride.Contracts;
using VoxStride.Core.Tools;

namespace VoxStride.Windows;

/// <summary>
/// U3 generic operator actions on top of the UI Automation worker (gap G-06): element read-back, scroll, idempotent state
/// changes, option selection, key chords, drag within one window, displays and window placement. Input rules:
/// <list type="bullet">
/// <item>nothing is sent while the user holds a modifier key or the mouse button;</item>
/// <item>the target window must be in front, and input stops the moment the user switches windows or moves the mouse;</item>
/// <item>every key chord is one atomic SendInput batch whose modifiers are released in the same batch, and anything still
/// down afterwards is released in <c>finally</c>; a drag always releases the button, also on cancel;</item>
/// <item>windows are moved without being activated, by their visible frame (DWM), and the result is read back by the tool.</item>
/// </list>
/// Elevated apps (UIPI) and secure desktops refuse input; that is reported as a hand-off, never worked around.
/// </summary>
public sealed partial class WindowsUiAutomation
{
    private static UiRect RectOf(System.Windows.Rect r) =>
        r.IsEmpty || double.IsInfinity(r.X) || double.IsInfinity(r.Y) ? default : new UiRect((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));

    private static UiElementState StateOf(AutomationElement el)
    {
        var c = el.Current;
        string? value = null, toggle = null, expand = null;
        bool? selected = null;
        double? h = null, v = null;
        if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)) { if (!c.IsPassword) value = ((ValuePattern)vp).Current.Value; }
        else if (el.TryGetCurrentPattern(SelectionPattern.Pattern, out var sp))
            value = string.Join(", ", ((SelectionPattern)sp).Current.GetSelection().Select(x => { try { return x.Current.Name ?? ""; } catch (ElementNotAvailableException) { return ""; } }).Where(n => n.Length > 0));
        if (el.TryGetCurrentPattern(TogglePattern.Pattern, out var tp)) toggle = ((TogglePattern)tp).Current.ToggleState.ToString();
        if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ep)) expand = ((ExpandCollapsePattern)ep).Current.ExpandCollapseState.ToString();
        if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sip)) selected = ((SelectionItemPattern)sip).Current.IsSelected;
        if (el.TryGetCurrentPattern(ScrollPattern.Pattern, out var scp))
        {
            var s = ((ScrollPattern)scp).Current;
            if (s.HorizontallyScrollable && s.HorizontalScrollPercent >= 0) h = s.HorizontalScrollPercent;
            if (s.VerticallyScrollable && s.VerticalScrollPercent >= 0) v = s.VerticalScrollPercent;
        }
        if (value is { Length: > 200 }) value = value[..200] + "…";
        return new UiElementState(c.Name ?? "", value, c.IsEnabled, c.IsOffscreen, RectOf(c.BoundingRectangle), toggle, expand, selected, h, v, c.HasKeyboardFocus);
    }

    /// <summary>Runs work on one element of this scope's latest observation, on the UIA worker with the usual timeout.</summary>
    private async Task<UiActionResult> OnElementAsync(string what, string scope, string windowId, string elementId, Func<AutomationElement, UiActionResult> work, CancellationToken ct)
    {
        var w = Resolve(windowId);
        if (w is null) return new UiActionResult(false, "window_gone", "That window has closed.");
        try
        {
            return await Run(what, () =>
            {
                var el = ElementOf(scope, w, elementId, out var err);
                return el is null ? new UiActionResult(false, "element_stale", err) : work(el);
            }, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new UiActionResult(false, "app_busy_after_action", "The app stopped responding right after that (maybe a dialog opened). I won't repeat it — look at the screen, or observe the window again.");
        }
        catch (UnauthorizedAccessException)
        {
            return new UiActionResult(false, "elevated", "That app runs as administrator, so Windows doesn't let me control it. You can do this one yourself.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException or ArgumentException)
        {
            return new UiActionResult(false, "action_failed", "That control didn't accept it: " + ex.Message);
        }
    }

    public async Task<UiElementState?> ReadElementAsync(string scope, string windowId, string elementId, CancellationToken ct)
    {
        var w = Resolve(windowId);
        if (w is null) return null;
        try { return await Run("read element", () => ElementOf(scope, w, elementId, out _) is { } el ? StateOf(el) : null, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ElementNotAvailableException or COMException or UnauthorizedAccessException) { return null; }
    }

    public Task<UiActionResult> ScrollAsync(string scope, string windowId, string elementId, UiScroll scroll, CancellationToken ct) =>
        OnElementAsync("scroll", scope, windowId, elementId, el =>
        {
            if (scroll.Direction == ScrollDirection.IntoView)
            {
                ((ScrollItemPattern)el.GetCurrentPattern(ScrollItemPattern.Pattern)).ScrollIntoView();
                return new UiActionResult(true, Message: "Brought it into view.");
            }
            var sp = (ScrollPattern)el.GetCurrentPattern(ScrollPattern.Pattern);
            var vertical = scroll.Direction is ScrollDirection.Up or ScrollDirection.Down;
            if (vertical ? !sp.Current.VerticallyScrollable : !sp.Current.HorizontallyScrollable)
                return new UiActionResult(false, "not_scrollable", "That doesn't scroll that way (everything already fits).");
            var forward = scroll.Direction is ScrollDirection.Down or ScrollDirection.Right;
            var amount = forward ? (scroll.Large ? ScrollAmount.LargeIncrement : ScrollAmount.SmallIncrement) : (scroll.Large ? ScrollAmount.LargeDecrement : ScrollAmount.SmallDecrement);
            for (var i = 0; i < Math.Clamp(scroll.Times, 1, 10); i++)
            {
                var pos = vertical ? sp.Current.VerticalScrollPercent : sp.Current.HorizontalScrollPercent;
                if (forward ? pos >= 100 : pos <= 0) break;                            // already at the end: Scroll would throw
                if (vertical) sp.Scroll(ScrollAmount.NoAmount, amount); else sp.Scroll(amount, ScrollAmount.NoAmount);
            }
            return new UiActionResult(true, Message: "Scrolled.");
        }, ct);

    public Task<UiActionResult> SetStateAsync(string scope, string windowId, string elementId, string state, CancellationToken ct) =>
        OnElementAsync("set state", scope, windowId, elementId, el =>
        {
            var name = el.Current.Name;
            switch (state)
            {
                case "on" or "off":
                {
                    var tp = (TogglePattern)el.GetCurrentPattern(TogglePattern.Pattern);
                    var old = tp.Current.ToggleState;
                    var want = state == "on" ? ToggleState.On : ToggleState.Off;
                    for (var i = 0; i < 3 && tp.Current.ToggleState != want; i++) tp.Toggle();   // three-state boxes cycle through Indeterminate
                    return new UiActionResult(true, Message: $"{name} is {state}.", NewValue: tp.Current.ToggleState.ToString(), OldValue: old.ToString());
                }
                case "expanded" or "collapsed":
                {
                    var ep = (ExpandCollapsePattern)el.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                    var old = ep.Current.ExpandCollapseState;
                    if (state == "expanded" && old == ExpandCollapseState.Collapsed) ep.Expand();
                    if (state == "collapsed" && old != ExpandCollapseState.Collapsed && old != ExpandCollapseState.LeafNode) ep.Collapse();
                    return new UiActionResult(true, Message: $"{name} is {state}.", NewValue: ep.Current.ExpandCollapseState.ToString(), OldValue: old.ToString());
                }
                case "selected":
                {
                    var sp = (SelectionItemPattern)el.GetCurrentPattern(SelectionItemPattern.Pattern);
                    var old = sp.Current.IsSelected;
                    if (!old) sp.Select();
                    return new UiActionResult(true, Message: $"{name} is selected.", OldValue: old ? "Selected" : "Unselected");
                }
                default: return new UiActionResult(false, "action_unsupported", "Unknown state.");
            }
        }, ct);

    public Task<UiActionResult> SelectOptionAsync(string scope, string windowId, string elementId, string option, CancellationToken ct) =>
        OnElementAsync("select option", scope, windowId, elementId, el =>
        {
            var old = StateOf(el).Value;
            var ep = el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p) ? (ExpandCollapsePattern)p : null;
            var expanded = false;
            if (ep is not null && ep.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) { ep.Expand(); expanded = true; Thread.Sleep(150); }
            try
            {
                var items = el.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsSelectionItemPatternAvailableProperty, true));
                var matches = items.Cast<AutomationElement>().Where(i => string.Equals((i.Current.Name ?? "").Trim(), option, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (matches.Count == 0) return new UiActionResult(false, "no_such_option", $"There's no \"{option}\" in that list (or it isn't loaded yet; scrolling the list may help).");
                if (matches.Count > 1) return new UiActionResult(false, "ambiguous_option", $"\"{option}\" appears more than once in that list, so I didn't choose.");
                if (matches[0].TryGetCurrentPattern(ScrollItemPattern.Pattern, out var si)) ((ScrollItemPattern)si).ScrollIntoView();
                ((SelectionItemPattern)matches[0].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                return new UiActionResult(true, Message: $"Chose {option}.", OldValue: old);
            }
            finally
            {
                if (expanded) try { ep!.Collapse(); } catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException) { }
            }
        }, ct);

    /// <summary>
    /// Key chords. Order: window to the front first, then focus on the control (so activation can't move focus back
    /// elsewhere), then before every single key: no modifier/Windows key held by the user, no user keyboard or mouse input
    /// since our last key (GetLastInputInfo), window still in front, cursor not moved, and the control that really has
    /// keyboard focus is in this window (the given control, if one was named) and passes <paramref name="focusGuard"/>.
    /// </summary>
    public async Task<UiActionResult> PressKeysAsync(string scope, string windowId, string? elementId, KeyChord chord, Func<UiElement, string?> focusGuard, CancellationToken ct)
    {
        var w = Resolve(windowId);
        if (w is null) return new UiActionResult(false, "window_gone", "That window has closed.");
        if (UiNative.AnyModifierHeld()) return new UiActionResult(false, "keys_held", "A Ctrl, Shift, Alt or Windows key is held down right now, so I didn't press anything.");
        var h = (nint)w.Hwnd;
        if (Native.GetForegroundWindow() != h && !(await FocusAsync(windowId, ct).ConfigureAwait(false)).Ok)
            return new UiActionResult(false, "not_foreground", "That window isn't in front, so I didn't press anything.");
        if (elementId is not null)
        {
            var focused = await OnElementAsync("focus for keys", scope, windowId, elementId, el =>
            {
                if (el.Current.IsPassword) return new UiActionResult(false, "password_field", "That's a password field, so I don't press keys there.");
                el.SetFocus();
                return new UiActionResult(true);
            }, ct).ConfigureAwait(false);
            if (!focused.Ok) return focused;
        }
        UiNative.GetCursorPos(out var cursor);
        var lastInput = UiNative.LastInputTick();
        var sent = 0;
        try
        {
            for (var i = 0; i < chord.Repeat; i++)
            {
                ct.ThrowIfCancellationRequested();
                string Stopped(string what) => sent == 0 ? what : $"{what} I stopped after {sent} of {chord.Repeat}.";
                if (UiNative.AnyModifierHeld()) return new UiActionResult(false, "keys_held", Stopped("A Ctrl, Shift, Alt or Windows key went down, so I stopped."));
                if (UiNative.LastInputTick() != lastInput) return new UiActionResult(false, "user_input", Stopped("You used the keyboard or mouse, so I stopped."));
                if (Native.GetForegroundWindow() != h) return new UiActionResult(false, "focus_changed", Stopped("You switched windows, so I stopped."));
                UiNative.GetCursorPos(out var now);
                if (Math.Abs(now.X - cursor.X) > 3 || Math.Abs(now.Y - cursor.Y) > 3) return new UiActionResult(false, "user_took_over", Stopped("You moved the mouse, so I stopped."));
                var check = await FocusCheckAsync(scope, w, elementId, focusGuard, ct).ConfigureAwait(false);
                if (check is not null) return sent == 0 ? check : check with { Message = Stopped(check.Message ?? "I stopped.") };
                if (!UiNative.SendChord(chord)) return new UiActionResult(false, "input_blocked", sent == 0 ? "Windows blocked the keys (the app may run as administrator)." : Stopped("Windows blocked the keys."));
                sent++;
                // let our own keys register, take that as the baseline, and only then wait: any input that arrives while
                // we wait is the user's (GetLastInputInfo has the tick-count resolution, about 16 ms)
                await Task.Delay(8, ct).ConfigureAwait(false);
                lastInput = UiNative.LastInputTick();
                if (chord.Repeat > 1 && i < chord.Repeat - 1) await Task.Delay(30, ct).ConfigureAwait(false);
            }
        }
        finally { UiNative.ReleaseStuckModifiers(); }
        Log.Info("ui", $"pressed {chord} in {w.ProcessName}");
        return new UiActionResult(true, Message: $"Pressed {chord}.");
    }

    /// <summary>Reads the control that has keyboard focus now and applies the guard; null = go ahead.</summary>
    private async Task<UiActionResult?> FocusCheckAsync(string scope, UiWindow w, string? elementId, Func<UiElement, string?> guard, CancellationToken ct)
    {
        try
        {
            return await Run("focus check", () =>
            {
                var fe = AutomationElement.FocusedElement;
                if (fe is null || fe.Current.ProcessId != w.ProcessId) return new UiActionResult(false, "focus_elsewhere", "The keyboard focus isn't in that window, so I didn't press anything.");
                if (elementId is not null)
                {
                    var el = ElementOf(scope, w, elementId, out var err);
                    if (el is null) return new UiActionResult(false, "element_stale", err);
                    if (!Automation.Compare(fe, el)) return new UiActionResult(false, "focus_elsewhere", "The keyboard focus isn't on that control, so I didn't press anything.");
                }
                var c = fe.Current;
                var role = c.ControlType.ProgrammaticName.Replace("ControlType.", "", StringComparison.Ordinal).ToLowerInvariant();
                var r = RectOf(c.BoundingRectangle);
                var described = new UiElement("focused", role, c.Name ?? "", string.IsNullOrEmpty(c.AutomationId) ? null : c.AutomationId, null, c.IsEnabled, c.IsPassword, [], r.X, r.Y, r.Width, r.Height, 0);
                return guard(described) is { } stop ? new UiActionResult(false, "focus_refused", stop) : null;
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ElementNotAvailableException or COMException or UnauthorizedAccessException)
        {
            return new UiActionResult(false, "focus_unknown", "I couldn't check which control has the keyboard focus, so I didn't press anything.");
        }
    }

    public async Task<UiActionResult> DragAsync(string scope, string windowId, string sourceId, string targetId, CancellationToken ct)
    {
        var w = Resolve(windowId);
        if (w is null) return new UiActionResult(false, "window_gone", "That window has closed.");
        if (UiNative.AnyModifierHeld() || UiNative.LeftButtonDown()) return new UiActionResult(false, "input_held", "A key or the mouse button is held down right now, so I didn't drag.");
        (UiRect S, UiRect T)? rects;
        try
        {
            rects = await Run("drag targets", () =>
            {
                var s = ElementOf(scope, w, sourceId, out _);
                var t = ElementOf(scope, w, targetId, out _);
                return s is null || t is null ? ((UiRect, UiRect)?)null : (RectOf(s.Current.BoundingRectangle), RectOf(t.Current.BoundingRectangle));
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ElementNotAvailableException or COMException) { rects = null; }
        if (rects is not { } r) return new UiActionResult(false, "element_stale", "Those controls changed since I looked. Observe the window again.");
        var h = (nint)w.Hwnd;
        UiNative.GetWindowRect(h, out var wr);
        var win = new UiRect(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top);
        var (sx, sy) = r.S.Center;
        var (tx, ty) = r.T.Center;
        if (r.S.IsEmpty || r.T.IsEmpty || !win.Contains(sx, sy) || !win.Contains(tx, ty)) return new UiActionResult(false, "outside_window", "Part of that drag would leave the window, so I didn't.");
        if (Native.GetForegroundWindow() != h && !(await FocusAsync(windowId, ct).ConfigureAwait(false)).Ok)
            return new UiActionResult(false, "not_foreground", "That window isn't in front, so I didn't drag.");
        if (UiNative.RootAt(sx, sy) != h || UiNative.RootAt(tx, ty) != h) return new UiActionResult(false, "point_covered", "Something else is covering that spot, so I didn't drag.");
        var down = false;
        try
        {
            UiNative.MoveMouse(sx, sy);
            await Task.Delay(50, ct).ConfigureAwait(false);
            UiNative.LeftButton(down: true);
            down = true;
            await Task.Delay(10, ct).ConfigureAwait(false);                            // let our own input register before taking the baseline
            var lastInput = UiNative.LastInputTick();
            const int steps = 16;
            int lx = sx, ly = sy;
            for (var i = 1; i <= steps; i++)
            {
                await Task.Delay(15, ct).ConfigureAwait(false);
                UiNative.GetCursorPos(out var at);
                if (Math.Abs(at.X - lx) > 3 || Math.Abs(at.Y - ly) > 3) return new UiActionResult(false, "user_took_over", "You moved the mouse, so I let go and stopped.");
                if (Native.GetForegroundWindow() != h) return new UiActionResult(false, "focus_changed", "The window lost focus, so I let go and stopped.");
                if (UiNative.AnyModifierHeld() || UiNative.LastInputTick() != lastInput) return new UiActionResult(false, "user_input", "You used the keyboard or mouse, so I let go and stopped.");
                lx = sx + (tx - sx) * i / steps;
                ly = sy + (ty - sy) * i / steps;
                UiNative.MoveMouse(lx, ly);
                await Task.Delay(10, ct).ConfigureAwait(false);
                lastInput = UiNative.LastInputTick();
            }
            await Task.Delay(80, ct).ConfigureAwait(false);
            UiNative.LeftButton(down: false);
            down = false;
        }
        finally
        {
            if (down) UiNative.LeftButton(down: false);                          // always released: cancel, refusal or error
        }
        Log.Info("ui", $"dragged in {w.ProcessName} from {sx},{sy} to {tx},{ty}");
        return new UiActionResult(true, Message: "Dragged.");
    }

    // ---------------- displays and window placement ----------------

    public Task<IReadOnlyList<UiMonitor>> ListMonitorsAsync(CancellationToken ct) => Task.FromResult(UiNative.Monitors());

    public Task<UiPlacement?> GetPlacementAsync(string windowId, CancellationToken ct)
    {
        var w = Resolve(windowId);
        if (w is null) return Task.FromResult<UiPlacement?>(null);
        var h = (nint)w.Hwnd;
        var state = UiNative.IsIconic(h) ? WindowShowState.Minimized : UiNative.IsZoomed(h) ? WindowShowState.Maximized : WindowShowState.Normal;
        var mon = UiNative.MonitorOfWindow(h);
        var frame = state == WindowShowState.Minimized ? UiNative.NormalFrame(h, mon) : UiNative.FrameOf(h);
        var dpi = UiNative.DpiOf(h);
        return Task.FromResult<UiPlacement?>(new UiPlacement(w.Id, frame, state, mon.Id, dpi > 0 ? dpi : mon.Dpi));
    }

    public async Task<UiActionResult> SetPlacementAsync(string windowId, UiPlacementTarget target, CancellationToken ct)
    {
        var w = Resolve(windowId);
        if (w is null) return new UiActionResult(false, "window_gone", "That window has closed.");
        var h = (nint)w.Hwnd;
        switch (target.State)
        {
            case WindowShowState.Minimized:
                Native.ShowWindow(h, UiNative.SW_SHOWMINNOACTIVE);
                break;
            case WindowShowState.Maximized:
                Native.ShowWindow(h, UiNative.SW_MAXIMIZE);
                break;
            default:
                // a minimized window that was maximized restores to maximized first: restore until it is a normal window
                for (var i = 0; i < 3 && (UiNative.IsIconic(h) || UiNative.IsZoomed(h)); i++) { Native.ShowWindow(h, SW_RESTORE_CMD); await Task.Delay(80, ct).ConfigureAwait(false); }
                if (target.Frame is { } f)
                {
                    // twice at most: moving to a display with other scaling makes the app resize itself once (WM_DPICHANGED)
                    for (var pass = 0; pass < 2; pass++)
                    {
                        if (!UiNative.MoveFrame(h, f, out var denied))
                            return new UiActionResult(false, "move_refused", denied ? "That app runs as administrator, so Windows doesn't let me move it." : "Windows didn't let me move that window.");
                        await Task.Delay(80, ct).ConfigureAwait(false);
                        if (UiNative.FrameOf(h).Near(f, 2)) break;
                    }
                }
                break;
        }
        await Task.Delay(50, ct).ConfigureAwait(false);
        Log.Info("ui", $"placed {w.ProcessName}: {target.State} {target.Frame}");
        return new UiActionResult(true, Message: "Moved.");
    }

    private const int SW_RESTORE_CMD = UiNative.SW_RESTORE;
}

internal static partial class UiNative
{
    public const int SW_SHOWMINNOACTIVE = 7, SW_MAXIMIZE = 3;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
    private const uint KEYEVENTF_EXTENDEDKEY = 1, MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_ABSOLUTE = 0x8000, MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_LBUTTON = 0x01;

    [DllImport("user32.dll")] public static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize, dwTime; }

    /// <summary>Tick of the last keyboard/mouse input in this session (ours included), to notice the user taking over.</summary>
    public static uint LastInputTick()
    {
        var i = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref i) ? i.dwTime : 0;
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint mon, ref MONITORINFOEX info);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc proc, nint data);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint h, ref WINDOWPLACEMENT p);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint mon, int type, out uint dpiX, out uint dpiY);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetWindowRect(nint h, int attr, out RECT value, int size);

    private delegate bool MonitorEnumProc(nint mon, nint hdc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT ptMin, ptMax; public RECT rcNormal; }

    private static UiRect R(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    /// <summary>The visible frame (without the invisible resize borders of Windows 10/11).</summary>
    public static UiRect FrameOf(nint h)
    {
        if (DwmGetWindowRect(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, Marshal.SizeOf<RECT>()) == 0 && r.Right > r.Left) return R(r);
        GetWindowRect(h, out var w);
        return R(w);
    }

    /// <summary>A minimized window's normal frame (workspace coordinates → screen coordinates of its display).</summary>
    public static UiRect NormalFrame(nint h, UiMonitor mon)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(h, ref p)) return default;
        var r = R(p.rcNormal);
        return r with { X = r.X + mon.WorkArea.X - mon.Bounds.X, Y = r.Y + mon.WorkArea.Y - mon.Bounds.Y };
    }

    /// <summary>Moves a window so its visible frame is <paramref name="f"/>, without activating it.</summary>
    public static bool MoveFrame(nint h, UiRect f, out bool accessDenied)
    {
        GetWindowRect(h, out var wr);
        var frame = FrameOf(h);
        int l = frame.X - wr.Left, t = frame.Y - wr.Top, r = wr.Right - frame.Right, b = wr.Bottom - frame.Bottom;   // invisible borders
        var ok = SetWindowPos(h, 0, f.X - l, f.Y - t, f.Width + l + r, f.Height + t + b, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        accessDenied = !ok && Marshal.GetLastWin32Error() == 5;
        return ok;
    }

    private static UiMonitor Describe(nint mon)
    {
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), szDevice = "" };
        if (!GetMonitorInfoW(mon, ref info)) return new UiMonitor("unknown", default, default, 96, false);
        var dpi = 96;
        try { if (GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out var dx, out _) == 0) dpi = (int)dx; } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        return new UiMonitor(info.szDevice, R(info.rcMonitor), R(info.rcWork), dpi, (info.dwFlags & 1) != 0);
    }

    public static UiMonitor MonitorOfWindow(nint h) => Describe(MonitorFromWindow(h, 2 /* MONITOR_DEFAULTTONEAREST */));

    public static IReadOnlyList<UiMonitor> Monitors()
    {
        var list = new List<UiMonitor>();
        EnumDisplayMonitors(0, 0, (m, _, _, _) => { list.Add(Describe(m)); return true; }, 0);
        return list;
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static bool AnyModifierHeld() => Down(VK_SHIFT) || Down(VK_CONTROL) || Down(VK_MENU) || Down(VK_LWIN) || Down(VK_RWIN);

    public static bool LeftButtonDown() => Down(VK_LBUTTON);

    public static nint RootAt(int x, int y) => GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), GA_ROOT);

    internal static (ushort Vk, bool Extended) VkOf(string key) => key switch
    {
        "enter" => (0x0D, false), "tab" => (0x09, false), "escape" => (0x1B, false), "space" => (0x20, false), "backspace" => (0x08, false),
        "delete" => (0x2E, true), "home" => (0x24, true), "end" => (0x23, true), "pageup" => (0x21, true), "pagedown" => (0x22, true),
        "left" => (0x25, true), "up" => (0x26, true), "right" => (0x27, true), "down" => (0x28, true),
        // numeric-keypad plus/minus: the same key on every keyboard layout (VK_OEM_PLUS/MINUS move around between layouts)
        "plus" => (0x6B, false), "minus" => (0x6D, false), "comma" => (0xBC, false), "period" => (0xBE, false),
        _ when key.Length >= 2 && key[0] == 'f' && int.TryParse(key[1..], out var n) && n is >= 1 and <= 12 => ((ushort)(0x70 + n - 1), false),
        _ when key.Length == 1 && key[0] is >= 'a' and <= 'z' => ((ushort)char.ToUpperInvariant(key[0]), false),
        _ when key.Length == 1 && key[0] is >= '0' and <= '9' => ((ushort)key[0], false),
        _ => throw new ArgumentException("unsupported key " + key),
    };

    private static INPUT KeyInput(ushort vk, bool up, bool extended) =>
        new() { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (extended ? KEYEVENTF_EXTENDEDKEY : 0) } } };

    /// <summary>One atomic batch: modifiers down, key down, key up, modifiers up (reverse order).</summary>
    public static bool SendChord(KeyChord chord)
    {
        var (vk, ext) = VkOf(chord.Key);
        var mods = new List<ushort>();
        if (chord.Ctrl) mods.Add(VK_CONTROL);
        if (chord.Shift) mods.Add(VK_SHIFT);
        if (chord.Alt) mods.Add(VK_MENU);
        var inputs = new List<INPUT>();
        inputs.AddRange(mods.Select(m => KeyInput(m, false, false)));
        inputs.Add(KeyInput(vk, false, ext));
        inputs.Add(KeyInput(vk, true, ext));
        inputs.AddRange(Enumerable.Reverse(mods).Select(m => KeyInput(m, true, false)));
        return SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>()) == inputs.Count;
    }

    /// <summary>Releases any modifier that still reads as down after our input (only those: a lone key-up for one that
    /// isn't down could reach the app as a keystroke).</summary>
    public static void ReleaseStuckModifiers()
    {
        foreach (var vk in new[] { VK_CONTROL, VK_SHIFT, VK_MENU })
            if (Down(vk)) SendInput(1, [KeyInput(vk, true, false)], Marshal.SizeOf<INPUT>());
    }

    /// <summary>Moves the pointer with a real mouse-move input (so drag-and-drop loops see it), in virtual-desktop pixels.</summary>
    public static void MoveMouse(int x, int y)
    {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = Math.Max(2, GetSystemMetrics(78)), vh = Math.Max(2, GetSystemMetrics(79));
        var nx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
        var ny = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
        var input = new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = nx, dy = ny, dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK } } };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
        SetCursorPos(x, y);                                                    // exact landing point (rounding of the normalised move)
    }

    public static void LeftButton(bool down)
    {
        var input = new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP } } };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }
}
