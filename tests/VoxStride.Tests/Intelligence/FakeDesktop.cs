using System.Collections.Concurrent;
using VoxStride.Core.Tools;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// A synthetic desktop for U3 tests: windows with controls that have real state (toggles, expansion, selection, scroll
/// positions, values, positions), displays with work areas and scaling, and per-(scope, window) element references with
/// ids that are never reused for a window (as the Windows implementation does). Every input that actually reaches an
/// "app" is logged in <see cref="Inputs"/>, so tests can prove zero input on refusals. Apps react through small rules
/// (<see cref="OnKeys"/>), never through anything the tool under test reports.
/// </summary>
public sealed class FakeDesktop : IUiAutomation
{
    public sealed class Ctl(string role, string name, params string[] actions)
    {
        public string Role { get; set; } = role;
        public string Name { get; set; } = name;
        public string[] Actions { get; set; } = actions;
        public string? Value { get; set; }
        public bool Enabled { get; set; } = true;
        public bool Password { get; set; }
        public string? AutomationId { get; set; }
        public bool Offscreen { get; set; }
        public UiRect Rect { get; set; } = new(0, 0, 40, 20);
        public string? Toggle { get; set; }
        public string? Expand { get; set; }
        public bool? Selected { get; set; }
        public double? V { get; set; }
        public double? H { get; set; }
        public List<string> Options { get; } = [];
        public bool StickyState { get; set; }               // an app that ignores state changes (read-back must catch it)
    }

    public sealed class Win(string proc, string title, long hwnd)
    {
        public string Process { get; set; } = proc;
        public string Title { get; set; } = title;
        public long Hwnd { get; } = hwnd;
        public int Pid { get; set; } = 1000 + (int)hwnd;
        public DateTime Start { get; set; } = new(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
        public UiRect Frame { get; set; } = new(100, 100, 800, 600);
        public WindowShowState State { get; set; } = WindowShowState.Normal;
        public int Dpi { get; set; } = 96;
        public string Id => $"w{Hwnd:x}-{Pid}";
        public string? Class { get; set; }
        public List<Ctl> Controls { get; } = [];
        public (int W, int H) MinSize { get; set; } = (120, 80);
        public bool Gone { get; set; }
    }

    public List<Win> Windows { get; } = [];
    /// <summary>False: a press reports no read-back of its own, like a real button through UI Automation (U11-A F-7).</summary>
    public bool InvokeVerifies { get; set; } = true;
    public List<UiMonitor> Monitors { get; } = [new("DISPLAY1", new UiRect(0, 0, 1920, 1080), new UiRect(0, 0, 1920, 1040), 96, true)];
    public ConcurrentQueue<string> Inputs { get; } = new();
    /// <summary>The window every input went to (same order as <see cref="Inputs"/>).</summary>
    public ConcurrentQueue<string> InputWindows { get; } = new();
    /// <summary>App behaviour when a control is pressed (e.g. Save writes the form to a file).</summary>
    public Action<Win, Ctl>? OnInvoke { get; set; }
    /// <summary>App behaviour after a state change (e.g. expanding a section shows its settings).</summary>
    public Action<Win, Ctl, string>? OnState { get; set; }
    private void Input(string windowId, string what) { Inputs.Enqueue(what); InputWindows.Enqueue(windowId); }
    public string? Foreground { get; set; }
    /// <summary>App behaviour for a key chord on a window/control (e.g. ctrl+b makes the text bold).</summary>
    public Action<Win, Ctl?, KeyChord>? OnKeys { get; set; }
    /// <summary>Runs just before input would be sent: tests use it to change the world at the worst moment.</summary>
    public Action? BeforeInput { get; set; }
    /// <summary>Runs before every observation: tests use it for content that changes by itself (a ticking clock).</summary>
    public Action? BeforeObserve { get; set; }

    private readonly ConcurrentDictionary<(string Scope, string Win), Dictionary<string, Ctl>> _maps = new();
    private readonly ConcurrentDictionary<string, int> _next = new();

    public Win Add(string proc, string title, long hwnd, params Ctl[] controls)
    {
        var w = new Win(proc, title, hwnd);
        w.Controls.AddRange(controls);
        Windows.Add(w);
        Foreground ??= w.Id;
        return w;
    }

    private Win? Find(string id) => Windows.FirstOrDefault(w => w.Id == id && !w.Gone);
    private UiWindow Describe(Win w) => new(w.Id, w.Hwnd, w.Pid, w.Start, w.Title, w.Process, Foreground == w.Id, w.Frame.X, w.Frame.Y, w.Frame.Width, w.Frame.Height, w.Class);
    public UiMonitor MonitorOf(Win w) => Monitors.FirstOrDefault(m => m.Bounds.Contains(w.Frame.Center.X, w.Frame.Center.Y)) ?? Monitors[0];

    public Task<IReadOnlyList<UiWindow>> ListWindowsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UiWindow>>(Windows.Where(w => !w.Gone).Select(Describe).ToList());
    public Task<UiWindow?> GetWindowAsync(string id, CancellationToken ct) => Task.FromResult(Find(id) is { } w ? Describe(w) : null);
    public Task<UiActionResult> FocusAsync(string id, CancellationToken ct) { if (Find(id) is null) return Task.FromResult(new UiActionResult(false, "window_gone")); Foreground = id; return Task.FromResult(new UiActionResult(true, Verified: true)); }
    public Task<UiCapture?> CaptureAsync(string id, CancellationToken ct) =>
        Task.FromResult<UiCapture?>(Find(id) is { } w ? new UiCapture("cap-" + Guid.NewGuid().ToString("N")[..12], id, [0x89, 0x50], w.Frame.Width, w.Frame.Height, DateTimeOffset.UtcNow) : null);
    public Task<UiActionResult> ClickAsync(string w, UiCapture c, int x, int y, CancellationToken ct)
    {
        if (Find(w) is null) return Task.FromResult(new UiActionResult(false, "window_gone"));
        BeforeInput?.Invoke();
        Input(w, $"click {x},{y}");
        return Task.FromResult(new UiActionResult(true));
    }

    public Task<UiSnapshot?> ObserveAsync(string id, string? f, int max, CancellationToken ct) => ObserveAsync(ElementScopes.Conversation, id, f, max, ct);
    public Task<UiActionResult> InvokeAsync(string w, string e, string a, CancellationToken ct) => InvokeAsync(ElementScopes.Conversation, w, e, a, ct);
    public Task<UiActionResult> SetValueAsync(string w, string e, string t, CancellationToken ct) => SetValueAsync(ElementScopes.Conversation, w, e, t, ct);
    public Task<UiActionResult> TypeTextAsync(string w, string e, string t, CancellationToken ct) => SetValueAsync(ElementScopes.Conversation, w, e, t, ct);

    public Task<UiSnapshot?> ObserveAsync(string scope, string id, string? filter, int max, CancellationToken ct)
    {
        BeforeObserve?.Invoke();
        if (Find(id) is not { } w) return Task.FromResult<UiSnapshot?>(null);
        var map = new Dictionary<string, Ctl>(StringComparer.Ordinal);
        var list = new List<UiElement>();
        foreach (var c in w.Controls)
        {
            if (filter is not null && !c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var n = _next.AddOrUpdate(id, 1, (_, v) => v + 1);
            var eid = "e" + n;
            map[eid] = c;
            list.Add(new UiElement(eid, c.Role, c.Name, c.AutomationId, c.Password ? null : c.Value, c.Enabled, c.Password, c.Actions, c.Rect.X, c.Rect.Y, c.Rect.Width, c.Rect.Height, 1));
        }
        _maps[(scope, id)] = map;
        return Task.FromResult<UiSnapshot?>(new UiSnapshot(id, w.Title, list, false, DateTimeOffset.UtcNow, w.Frame, w.Dpi));
    }

    public void ReleaseScope(string scope) { foreach (var k in _maps.Keys.Where(k => k.Scope == scope).ToList()) _maps.TryRemove(k, out _); }

    private Ctl? C(string scope, string w, string e) => Find(w) is not null && _maps.TryGetValue((scope, w), out var m) && m.TryGetValue(e, out var c) && Find(w)!.Controls.Contains(c) ? c : null;

    public Task<UiElementState?> ReadElementAsync(string scope, string w, string e, CancellationToken ct)
    {
        var c = C(scope, w, e);
        var value = c?.Value ?? (c is { Options.Count: > 0 } ? null : null);
        return Task.FromResult(c is null ? null : new UiElementState(c.Name, value, c.Enabled, c.Offscreen, c.Rect, c.Toggle, c.Expand, c.Selected, c.H, c.V, false));
    }

    public Task<UiActionResult> InvokeAsync(string scope, string w, string e, string a, CancellationToken ct)
    {
        if (C(scope, w, e) is not { } c) return Task.FromResult(new UiActionResult(false, "element_stale"));
        BeforeInput?.Invoke();
        Input(w, $"invoke {c.Name}");
        OnInvoke?.Invoke(Find(w)!, c);
        return Task.FromResult(new UiActionResult(true, Verified: InvokeVerifies));
    }

    public Task<UiActionResult> SetValueAsync(string scope, string w, string e, string text, CancellationToken ct)
    {
        if (C(scope, w, e) is not { } c) return Task.FromResult(new UiActionResult(false, "element_stale"));
        BeforeInput?.Invoke();
        Input(w, $"set {c.Name}={text}");
        c.Value = text;
        return Task.FromResult(new UiActionResult(true, NewValue: text));
    }

    public Task<UiActionResult> TypeTextAsync(string scope, string w, string e, string text, CancellationToken ct) => SetValueAsync(scope, w, e, text, ct);

    public Task<UiActionResult> ScrollAsync(string scope, string w, string e, UiScroll s, CancellationToken ct)
    {
        if (C(scope, w, e) is not { } c) return Task.FromResult(new UiActionResult(false, "element_stale"));
        BeforeInput?.Invoke();
        Input(w, $"scroll {c.Name} {s.Direction}");
        var step = (s.Large ? 25 : 5) * s.Times;
        switch (s.Direction)
        {
            case ScrollDirection.Down when c.V is { } v: c.V = Math.Min(100, v + step); break;
            case ScrollDirection.Up when c.V is { } v: c.V = Math.Max(0, v - step); break;
            case ScrollDirection.Right when c.H is { } h: c.H = Math.Min(100, h + step); break;
            case ScrollDirection.Left when c.H is { } h: c.H = Math.Max(0, h - step); break;
            case ScrollDirection.IntoView: c.Offscreen = false; break;
        }
        return Task.FromResult(new UiActionResult(true));
    }

    public Task<UiActionResult> SetStateAsync(string scope, string w, string e, string state, CancellationToken ct)
    {
        if (C(scope, w, e) is not { } c) return Task.FromResult(new UiActionResult(false, "element_stale"));
        var old = c.Toggle ?? c.Expand ?? (c.Selected == true ? "Selected" : "Unselected");
        BeforeInput?.Invoke();
        Input(w, $"state {c.Name} {state}");
        if (!c.StickyState)
            switch (state)
            {
                case "on": c.Toggle = "On"; break;
                case "off": c.Toggle = "Off"; break;
                case "expanded": c.Expand = "Expanded"; break;
                case "collapsed": c.Expand = "Collapsed"; break;
                case "selected": c.Selected = true; break;
            }
        OnState?.Invoke(Find(w)!, c, state);
        return Task.FromResult(new UiActionResult(true, OldValue: old));
    }

    public Task<UiActionResult> SelectOptionAsync(string scope, string w, string e, string option, CancellationToken ct)
    {
        if (C(scope, w, e) is not { } c) return Task.FromResult(new UiActionResult(false, "element_stale"));
        var match = c.Options.FirstOrDefault(o => o.Equals(option, StringComparison.OrdinalIgnoreCase));
        if (match is null) return Task.FromResult(new UiActionResult(false, "no_such_option", $"There's no \"{option}\" in that list."));
        var old = c.Value;
        BeforeInput?.Invoke();
        Input(w, $"select {c.Name}={match}");
        if (!c.StickyState) c.Value = match;
        return Task.FromResult(new UiActionResult(true, OldValue: old));
    }

    /// <summary>Which control of a window has keyboard focus (null: the window itself).</summary>
    public Dictionary<string, Ctl?> Focus { get; } = [];
    /// <summary>App behaviour that moves focus when the window is activated (e.g. back to the last focused control).</summary>
    public Func<Win, Ctl?>? FocusOnActivate { get; set; }
    public List<string> GuardSaw { get; } = [];

    private static UiElement Describe(Ctl? c) => c is null
        ? new UiElement("focused", "window", "", null, null, true, false, [], 0, 0, 0, 0, 0)
        : new UiElement("focused", c.Role, c.Name, c.AutomationId, null, c.Enabled, c.Password, c.Actions, c.Rect.X, c.Rect.Y, c.Rect.Width, c.Rect.Height, 0);

    public Task<UiActionResult> PressKeysAsync(string scope, string w, string? e, KeyChord chord, Func<UiElement, string?> guard, CancellationToken ct)
    {
        if (Find(w) is not { } win) return Task.FromResult(new UiActionResult(false, "window_gone"));
        Ctl? c = null;
        if (e is not null && (c = C(scope, w, e)) is null) return Task.FromResult(new UiActionResult(false, "element_stale"));
        Foreground ??= w;
        if (Foreground != w) { Foreground = w; if (FocusOnActivate?.Invoke(win) is { } moved) Focus[w] = moved; }   // window focused first
        if (c is not null) Focus[w] = c;                                                                                // then the control
        BeforeInput?.Invoke();
        if (Foreground != w) return Task.FromResult(new UiActionResult(false, "focus_changed", "You switched windows, so I stopped.")); // the guard the real implementation applies
        var focused = Focus.GetValueOrDefault(w);
        if (c is not null && focused != c) return Task.FromResult(new UiActionResult(false, "focus_elsewhere", "The keyboard focus isn't on that control, so I didn't press anything."));
        GuardSaw.Add(focused?.Name ?? "(window)");
        if (guard(Describe(focused)) is { } stop) return Task.FromResult(new UiActionResult(false, "focus_refused", stop));
        Input(w, $"keys {win.Process} {chord}");
        OnKeys?.Invoke(win, c, chord);
        return Task.FromResult(new UiActionResult(true));
    }

    /// <summary>Drag: the source control moves into the target container (re-laid out inside the target's rectangle).</summary>
    public Task<UiActionResult> DragAsync(string scope, string w, string s, string t, CancellationToken ct)
    {
        if (Find(w) is not { } win) return Task.FromResult(new UiActionResult(false, "window_gone"));
        if (C(scope, w, s) is not { } src || C(scope, w, t) is not { } dst) return Task.FromResult(new UiActionResult(false, "element_stale"));
        Foreground = w;                                                      // the implementation focuses the window first
        BeforeInput?.Invoke();
        if (Foreground != w) return Task.FromResult(new UiActionResult(false, "focus_changed", "You switched windows, so I stopped (button released)."));
        Input(w, $"drag {src.Name}->{dst.Name}");
        if (dst.Actions.Contains("droptarget")) src.Rect = new UiRect(dst.Rect.X + 4, dst.Rect.Y + 4, src.Rect.Width, src.Rect.Height);
        return Task.FromResult(new UiActionResult(true));
    }

    public Task<IReadOnlyList<UiMonitor>> ListMonitorsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UiMonitor>>(Monitors.ToList());

    public Task<UiPlacement?> GetPlacementAsync(string id, CancellationToken ct) =>
        Task.FromResult(Find(id) is { } w ? new UiPlacement(w.Id, w.Frame, w.State, MonitorOf(w).Id, MonitorOf(w).Dpi) : null);

    public Task<UiActionResult> SetPlacementAsync(string id, UiPlacementTarget t, CancellationToken ct)
    {
        if (Find(id) is not { } w) return Task.FromResult(new UiActionResult(false, "window_gone"));
        BeforeInput?.Invoke();
        Input(id, $"place {w.Process} {t.State} {t.Frame}");
        w.State = t.State;
        if (t.State == WindowShowState.Normal && t.Frame is { } f) w.Frame = f with { Width = Math.Max(f.Width, w.MinSize.W), Height = Math.Max(f.Height, w.MinSize.H) };
        if (t.State == WindowShowState.Maximized) w.Frame = MonitorOf(w).WorkArea;
        return Task.FromResult(new UiActionResult(true));
    }
}

/// <summary>Installed apps for workspace tests: launching one opens a new window on the fake desktop.</summary>
public sealed class FakeApps(FakeDesktop desktop) : IAppCatalog, IAppController
{
    public List<AppEntry> Apps { get; } = [];
    public List<string> Launched { get; } = [];
    private long _hwnd = 0x900;
    public bool IsReady => true;
    public IReadOnlyList<AppEntry> Snapshot() => Apps;
    public AppResolution Resolve(string name) => new(Apps.FirstOrDefault(a => a.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase)), []);

    public Task<WindowIdentity?> LaunchAsync(AppEntry app, TimeSpan wait, CancellationToken ct)
    {
        Launched.Add(app.DisplayName);
        var w = desktop.Add(WorkspaceRules.ExeName(app.LaunchTarget), app.DisplayName, ++_hwnd);
        return Task.FromResult<WindowIdentity?>(new WindowIdentity(w.Pid, w.Start, w.Hwnd, w.Title, w.Process));
    }

    public Task<bool> IsAliveAsync(WindowIdentity window, CancellationToken ct) => Task.FromResult(true);
}
