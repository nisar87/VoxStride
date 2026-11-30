using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// A UI Automation fake that behaves like the real one where it matters for U3: it keeps element references per
/// (scope, window) and resolves an id only in the scope that observed it. To make aliasing visible it reuses ids on every
/// observation (e1, e2… each time, the worst case), and the window's controls can change between observations.
/// </summary>
public sealed class ScopedFakeUi : IUiAutomation
{
    public UiWindow Window { get; } = FakeUi.Win("fixtureapp", "Fixture", 0x50);
    public List<(string Role, string Name, string[] Actions)> Controls { get; } = [];
    public ConcurrentQueue<string> Acted { get; } = new();
    public ConcurrentQueue<string> Released { get; } = new();
    private readonly ConcurrentDictionary<(string Scope, string Window), Dictionary<string, string>> _maps = new();

    public Task<IReadOnlyList<UiWindow>> ListWindowsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UiWindow>>([Window]);
    public Task<UiWindow?> GetWindowAsync(string id, CancellationToken ct) => Task.FromResult(id == Window.Id ? Window : null);
    public Task<UiActionResult> FocusAsync(string id, CancellationToken ct) => Task.FromResult(new UiActionResult(true, Verified: true));
    public Task<UiCapture?> CaptureAsync(string id, CancellationToken ct) => Task.FromResult<UiCapture?>(null);
    public Task<UiActionResult> ClickAsync(string w, UiCapture c, int x, int y, CancellationToken ct) => Task.FromResult(new UiActionResult(false, "unsupported"));

    public Task<UiSnapshot?> ObserveAsync(string id, string? f, int max, CancellationToken ct) => ObserveAsync(ElementScopes.Conversation, id, f, max, ct);
    public Task<UiActionResult> InvokeAsync(string w, string e, string a, CancellationToken ct) => InvokeAsync(ElementScopes.Conversation, w, e, a, ct);
    public Task<UiActionResult> SetValueAsync(string w, string e, string t, CancellationToken ct) => SetValueAsync(ElementScopes.Conversation, w, e, t, ct);
    public Task<UiActionResult> TypeTextAsync(string w, string e, string t, CancellationToken ct) => TypeTextAsync(ElementScopes.Conversation, w, e, t, ct);

    public Task<UiSnapshot?> ObserveAsync(string scope, string id, string? f, int max, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var els = new List<UiElement>();
        var n = 0;
        foreach (var (role, name, actions) in Controls)
        {
            var eid = "e" + ++n;
            map[eid] = name;
            els.Add(new UiElement(eid, role, name, null, null, true, false, actions, 10 * n, 10, 50, 20, 1));
        }
        _maps[(scope, id)] = map;
        return Task.FromResult<UiSnapshot?>(new UiSnapshot(id, Window.Title, els, false, DateTimeOffset.UtcNow));
    }

    private string? Target(string scope, string w, string e) => _maps.TryGetValue((scope, w), out var m) && m.TryGetValue(e, out var name) ? name : null;

    public Task<UiActionResult> InvokeAsync(string scope, string w, string e, string a, CancellationToken ct)
    {
        var t = Target(scope, w, e);
        if (t is null) return Task.FromResult(new UiActionResult(false, "element_stale", "Observe again."));
        Acted.Enqueue($"{scope}|{a}|{t}");
        return Task.FromResult(new UiActionResult(true, Verified: true));
    }

    public Task<UiActionResult> SetValueAsync(string scope, string w, string e, string text, CancellationToken ct)
    {
        var t = Target(scope, w, e);
        if (t is null) return Task.FromResult(new UiActionResult(false, "element_stale", "Observe again."));
        Acted.Enqueue($"{scope}|set|{t}");
        return Task.FromResult(new UiActionResult(true, NewValue: text));
    }

    public Task<UiActionResult> TypeTextAsync(string scope, string w, string e, string text, CancellationToken ct) => SetValueAsync(scope, w, e, text, ct);

    public void ReleaseScope(string scope) { Released.Enqueue(scope); foreach (var k in _maps.Keys.Where(k => k.Scope == scope).ToList()) _maps.TryRemove(k, out _); }
}

/// <summary>A browser fake that, like the real page script, numbers elements b1, b2… afresh on every observation and
/// resolves an action by (observation nonce, id).</summary>
public sealed class ScopedFakeWeb : IWebAutomation
{
    public string Name => "fake browser";
    public bool IsAvailable => true;
    public List<(string Role, string Name)> Page { get; } = [];
    public ConcurrentQueue<string> Clicked { get; } = new();
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _byNonce = new();
    private int _n;

    public Task<WebObservation?> ObserveAsync(string? tabId, int max, CancellationToken ct)
    {
        var nonce = "n" + Interlocked.Increment(ref _n).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var els = Page.Select((p, i) => { map["b" + (i + 1)] = p.Name; return new WebElement("b" + (i + 1), p.Role, p.Name, null, null, true, false, false, false, false, 0, 0, 10, 10); }).ToList();
        _byNonce[nonce] = map;
        return Task.FromResult<WebObservation?>(new WebObservation("p0", "https://example.test/", "https://example.test", "Example", els, "", false, DateTimeOffset.UtcNow, Name, nonce));
    }

    public Task<WebActionResult> ClickAsync(WebObservation o, string id, CancellationToken ct)
    {
        if (o.Nonce is null || !_byNonce.TryGetValue(o.Nonce, out var m) || !m.TryGetValue(id, out var name)) return Task.FromResult(new WebActionResult(false, "element_gone"));
        Clicked.Enqueue(name);
        return Task.FromResult(new WebActionResult(true, Verified: true));
    }

    public Task<WebActionResult> NavigateAsync(string? tabId, Uri url, CancellationToken ct) => Task.FromResult(new WebActionResult(true, Verified: true));
    public Task<WebActionResult> FillAsync(WebObservation o, string id, string text, bool enter, CancellationToken ct) => Task.FromResult(new WebActionResult(false, "unsupported"));
    public Task<WebActionResult> BackAsync(string? tabId, CancellationToken ct) => Task.FromResult(new WebActionResult(false, "unsupported"));
}

/// <summary>U3 priority 1: on-screen observations and element ids are scoped to the run that made them (the conversation,
/// or one background task attempt), bounded and expiring; on-screen tools are allowed in tasks only with that isolation,
/// and careful mode still asks before every change after an untrusted read.</summary>
public sealed class U3ScopedSessionTests : IAsyncDisposable
{
    private readonly Harness _h = new();
    private readonly RunAuthority _taskAuthority;
    private readonly ElementScopes _scopes = new();
    private readonly ScopedFakeUi _ui = new();
    private readonly ScopedFakeWeb _web = new();
    private readonly UiSession _session;
    private readonly WebSession _webSession;

    public U3ScopedSessionTests()
    {
        _taskAuthority = new RunAuthority(_h.Time) { Exclusive = false };
        _session = new UiSession(_ui, time: _h.Time) { Scopes = _scopes };
        _webSession = new WebSession(_web, time: _h.Time) { Scopes = _scopes };
        _h.Registry.Add(new ObserveUiTool(_session)).Add(new InvokeUiTool(_session)).Add(new SetValueUiTool(_session))
            .Add(new WebObserveTool(_webSession)).Add(new WebClickTool(_webSession));
        _ui.Controls.AddRange([("button", "Save", ["invoke"]), ("edit", "Name", ["setvalue"])]);
        _web.Page.AddRange([("button", "Search"), ("link", "Help")]);
    }

    public ValueTask DisposeAsync() { _h.Dispose(); return ValueTask.CompletedTask; }

    private RunAuthorization Turn() => _h.Mint();

    private RunAuthorization TaskRun()
    {
        const string text = "background attempt";
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", [], _h.Time.GetUtcNow(), InputMode.Typed, null, null);
        return _taskAuthority.Mint(cmd, _h.Registry.Definitions.Select(d => d.Name), TimeSpan.FromMinutes(10));
    }

    /// <summary>Background runs resolve to their own scope, as the task runner does (one scope per attempt).</summary>
    private void Isolate() => _scopes.UseBackgroundScopes(a => _taskAuthority.CommandOf(a.RunId) is not null ? "task:" + a.RunId.ToString("N") : null,
                                                          a => _h.Authority.CommandOf(a.RunId) is not null);

    private ToolBroker TaskBroker() => new(_h.Registry, _taskAuthority, _h.Journal, _h.Approvals, _h.Rules, _h.Events, _h.Time);

    private int _n;
    private Task<ToolResult> Run(ToolBroker broker, RunAuthorization auth, string tool, JsonObject args) =>
        broker.DispatchAsync(new ToolRequest(auth.RunId, "s" + ++_n, Guid.NewGuid().ToString("N"), 1, tool, args), auth, CancellationToken.None);

    private JsonObject W(string? elementId = null) =>
        elementId is null ? new JsonObject { ["windowId"] = _ui.Window.Id } : new JsonObject { ["windowId"] = _ui.Window.Id, ["elementId"] = elementId };

    [Fact]
    public async Task A_task_observation_never_replaces_the_conversations_and_ids_resolve_only_in_their_own_run()
    {
        Isolate();
        var taskBroker = TaskBroker();
        Assert.Equal(ExecutionStatus.Completed, ExecutionStatuses.Classify(await Run(_h.Broker, Turn(), "ui_observe", W()), false));   // conversation: e1 = Save
        _ui.Controls[0] = ("button", "Delete all", ["invoke"]);                                                                       // the window changes
        var task = TaskRun();
        Assert.Equal(ExecutionStatus.Completed, ExecutionStatuses.Classify(await Run(taskBroker, task, "ui_observe", W()), false));   // task: e1 = Delete all

        // the conversation presses its e1: it is still "Save" (no approval needed), and Save is what gets pressed
        var press = await Run(_h.Broker, Turn(), "ui_invoke", W("e1"));
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(press, true));
        Assert.Empty(_h.Approvals.Requests);
        Assert.Equal("conversation|invoke|Save", string.Join(",", _ui.Acted));

        // the task's e1 is "Delete all": its own observation decides, so the user is asked first
        _h.Approvals.Approve = false;
        var taskPress = await Run(taskBroker, task, "ui_invoke", W("e1"));
        Assert.Equal("approval_declined", taskPress.ErrorCode);
        Assert.Contains("Delete all", _h.Approvals.Requests.Single().Title);
        Assert.Single(_ui.Acted);                                                                                                       // nothing more pressed
    }

    [Fact]
    public async Task An_element_id_the_run_never_observed_is_refused_even_if_another_run_has_it()
    {
        Isolate();
        await Run(_h.Broker, Turn(), "ui_observe", W());
        var r = await Run(TaskBroker(), TaskRun(), "ui_invoke", W("e1"));                                                              // the task never observed
        Assert.Equal("observe_first", r.ErrorCode);
        Assert.Empty(_ui.Acted);
        // and two task attempts are isolated from each other as well
        var first = TaskRun();
        await Run(TaskBroker(), first, "ui_observe", W());
        var second = await Run(TaskBroker(), TaskRun(), "ui_set_value", new JsonObject { ["windowId"] = _ui.Window.Id, ["elementId"] = "e2", ["text"] = "x" });
        Assert.Equal("observe_first", second.ErrorCode);
        Assert.Empty(_ui.Acted);
    }

    [Fact]
    public async Task Conversation_turns_keep_sharing_one_scope_as_before()
    {
        Isolate();
        await Run(_h.Broker, Turn(), "ui_observe", W());
        var r = await Run(_h.Broker, Turn(), "ui_set_value", new JsonObject { ["windowId"] = _ui.Window.Id, ["elementId"] = "e2", ["text"] = "Ada" });   // next turn
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(r, true));
        Assert.Equal("conversation|set|Name", string.Join(",", _ui.Acted));
    }

    [Fact]
    public async Task Web_ids_are_bound_to_the_observation_that_produced_them()
    {
        Isolate();
        await Run(_h.Broker, Turn(), "browser_observe", []);                                                                            // conversation: b1 = Search
        _web.Page[0] = ("button", "Delete account");
        await Run(TaskBroker(), TaskRun(), "browser_observe", []);                                                                      // task: b1 = Delete account
        var click = await Run(_h.Broker, Turn(), "browser_click", new JsonObject { ["elementId"] = "b1" });
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(click, true));
        Assert.Empty(_h.Approvals.Requests);
        Assert.Equal("Search", string.Join(",", _web.Clicked));
    }

    [Fact]
    public async Task Observations_are_bounded_expire_and_are_dropped_when_a_scope_ends()
    {
        Isolate();
        for (var i = 0; i < UiSession.MaxSnapshots + 30; i++) await Run(TaskBroker(), TaskRun(), "ui_observe", W());
        Assert.True(_session.SnapshotCount <= UiSession.MaxSnapshots, "snapshots: " + _session.SnapshotCount);

        var task = TaskRun();
        await Run(TaskBroker(), task, "ui_observe", W());
        var scope = "task:" + task.RunId.ToString("N");
        Assert.NotNull(_session.FreshSnapshot(scope, _ui.Window.Id));
        _session.EndScope(scope);
        Assert.Null(_session.FreshSnapshot(scope, _ui.Window.Id));
        Assert.Contains(scope, _ui.Released);
        _session.EndScope(ElementScopes.Conversation);                                                                                  // the conversation's scope is never ended
        Assert.DoesNotContain(ElementScopes.Conversation, _ui.Released);

        await Run(_h.Broker, Turn(), "ui_observe", W());
        _h.Time.Advance(UiSession.SnapshotLifetime + TimeSpan.FromSeconds(1));                                                         // observations expire
        Assert.Equal("observe_first", (await Run(_h.Broker, Turn(), "ui_invoke", W("e1"))).ErrorCode);
        Assert.Empty(_ui.Acted);
    }

    [Fact]
    public void Until_a_resolver_is_installed_every_run_is_the_conversation()
    {
        Assert.False(_scopes.Isolated);
        Assert.Equal(ElementScopes.Conversation, _scopes.Of(TaskRun()));
        Isolate();
        Assert.True(_scopes.Isolated);
        Assert.Equal(ElementScopes.Conversation, _scopes.Of(Turn()));
        Assert.StartsWith("task:", _scopes.Of(TaskRun()));
    }
}
