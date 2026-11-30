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

    /// <summary>True once background runs resolve to their own scopes.</summary>
    public bool Isolated => _background is not null;

    /// <summary>Installs the resolver for background runs (returns null for runs that are not background work).</summary>
    public void UseBackgroundScopes(Func<RunAuthorization, string?> resolver) => _background = resolver ?? throw new ArgumentNullException(nameof(resolver));

    public string Of(RunAuthorization auth)
    {
        var s = _background?.Invoke(auth);
        return string.IsNullOrEmpty(s) ? Conversation : s;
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

/// <summary>A small, bounded, expiring store of observations per (scope, key). Least recently stored entries are evicted
/// first when the store is full, so many short task attempts cannot grow memory without limit.</summary>
internal sealed class ScopedObservations<T>(int capacity, TimeSpan lifetime, Func<T, DateTimeOffset> stamp) where T : class
{
    private readonly Dictionary<(string Scope, string Key), T> _items = [];
    private readonly Lock _gate = new();

    public int Count { get { lock (_gate) return _items.Count; } }

    public void Put(string scope, string key, T item, DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var old in _items.Where(p => now - stamp(p.Value) > lifetime).Select(p => p.Key).ToList()) _items.Remove(old);
            _items[(scope, key)] = item;
            while (_items.Count > capacity)
                _items.Remove(_items.MinBy(p => stamp(p.Value)).Key);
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
