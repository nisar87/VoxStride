using VoxStride.Core.Execution;

namespace VoxStride.Core.Tools;

/// <summary>
/// Which run an on-screen observation belongs to (U3). Element ids such as <c>e12</c> (UI Automation) or <c>b12</c>
/// (web page) are only meaningful inside the observation that produced them, so observations are kept per scope:
/// <list type="bullet">
/// <item>the conversation (every classic or live turn) shares one scope, <see cref="Conversation"/>, so an element
/// observed in one turn can still be used in the next, as before;</item>
/// <item>each background task attempt gets its own scope from the task runner, so a task observing a window can never
/// replace the conversation's observation, and an id from one can never be resolved in the other.</item>
/// </list>
/// Until a background resolver is installed every run is in the conversation scope, and the task runner keeps on-screen
/// element tools out of tasks (see <c>TaskRunner.IsolateElementSessions</c>).
/// </summary>
public sealed class ElementScopes
{
    public const string Conversation = "conversation";
    private volatile Func<RunAuthorization, string?>? _background;
    private volatile Func<RunAuthorization, bool>? _isConversation;

    /// <summary>True once background runs resolve to their own scopes.</summary>
    public bool Isolated => _background is not null;

    /// <summary>
    /// Installs the resolvers: <paramref name="background"/> gives a background run's scope (null if it isn't one),
    /// <paramref name="isConversation"/> recognises conversation runs positively. From then on a run that is neither (a
    /// task run whose attempt already ended, an unknown authority) gets a scope of its own that nothing else can see:
    /// resolution fails closed, never into the conversation's observations.
    /// </summary>
    public void UseBackgroundScopes(Func<RunAuthorization, string?> background, Func<RunAuthorization, bool> isConversation)
    {
        _isConversation = isConversation ?? throw new ArgumentNullException(nameof(isConversation));
        _background = background ?? throw new ArgumentNullException(nameof(background));
    }

    public string Of(RunAuthorization auth)
    {
        if (_background is not { } background) return Conversation;          // not isolated: element tools are kept out of tasks
        if (background(auth) is { Length: > 0 } s) return s;
        return _isConversation?.Invoke(auth) == true ? Conversation : "unscoped:" + auth.RunId.ToString("N");
    }

    /// <summary>The scope of this dispatch, resolved once and kept for validate/execute/verify of the same step, so a
    /// run that ends mid-step can never switch to another scope halfway through.</summary>
    public string Of(ToolContext ctx)
    {
        if (ctx.Items.TryGetValue("elementScope", out var s) && s is string scope) return scope;
        var resolved = Of(ctx.Auth);
        ctx.Items["elementScope"] = resolved;
        return resolved;
    }
}

/// <summary>A small, bounded, expiring store of observations per (scope, key). Each scope keeps at most
/// <c>perScope</c> entries (its own oldest go first), and when the whole store is full the oldest entry of a background
/// scope goes before any of the conversation's, so a task that observes many windows can't push out what the user is
/// working with.</summary>
internal sealed class ScopedObservations<T>(int capacity, TimeSpan lifetime, Func<T, DateTimeOffset> stamp, int perScope = 16) where T : class
{
    private readonly Dictionary<(string Scope, string Key), T> _items = [];
    private readonly Lock _gate = new();

    public int Count { get { lock (_gate) return _items.Count; } }
    public int CountOf(string scope) { lock (_gate) return _items.Keys.Count(k => k.Scope == scope); }

    public void Put(string scope, string key, T item, DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var old in _items.Where(p => now - stamp(p.Value) > lifetime).Select(p => p.Key).ToList()) _items.Remove(old);
            _items[(scope, key)] = item;
            while (_items.Keys.Count(k => k.Scope == scope) > perScope)
                _items.Remove(_items.Where(p => p.Key.Scope == scope).MinBy(p => stamp(p.Value)).Key);
            while (_items.Count > capacity)
            {
                var background = _items.Where(p => p.Key.Scope != ElementScopes.Conversation).ToList();
                _items.Remove((background.Count > 0 ? background : _items.ToList()).MinBy(p => stamp(p.Value)).Key);
            }
        }
    }

    public T? Get(string scope, string key, DateTimeOffset now)
    {
        lock (_gate)
            return _items.TryGetValue((scope, key), out var v) && now - stamp(v) <= lifetime ? v : null;
    }

    public void RemoveScope(string scope)
    {
        lock (_gate)
            foreach (var k in _items.Keys.Where(k => k.Scope == scope).ToList()) _items.Remove(k);
    }
}
