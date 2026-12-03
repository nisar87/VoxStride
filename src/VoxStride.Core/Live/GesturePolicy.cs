using VoxStride.Contracts;

namespace VoxStride.Core.Live;

/// <summary>
/// Which gesture may play, so body language stays purposeful: task results (only reported after verification) outrank
/// emotional reactions, which outrank greetings and acknowledgements, which outrank idle habits. A gesture never cuts off
/// a more important one, the same gesture isn't repeated within its cooldown (no robotic loops), and state changes win
/// immediately: when the user starts talking, when an approval is needed, on an error or when the companion turns off,
/// gestures that no longer fit stop at once (never celebrate during an error or a pending approval).
/// </summary>
public sealed class GesturePolicy
{
    public static int Priority(Gesture g) => g switch
    {
        Gesture.Celebrate or Gesture.ThumbsUp or Gesture.Shrug or Gesture.Hop => 3,   // task results
        Gesture.Giggle or Gesture.HeartHands or Gesture.Wink or Gesture.BlowKiss or Gesture.HandToHeart => 2,   // emotional reactions
        Gesture.Wave => 2,                                                             // greeting
        Gesture.Nod => 1,                                                              // acknowledgement
        _ => 0,                                                                        // idle habits: Yawn, Stretch, Glance, HeadTilt, Think
    };

    public static double Cooldown(Gesture g) => g switch
    {
        Gesture.Wave => 20, Gesture.Celebrate or Gesture.ThumbsUp or Gesture.Hop => 5, Gesture.Shrug => 5,
        Gesture.Giggle => 4, Gesture.HeartHands => 8, Gesture.Nod => 1.2,
        Gesture.Wink => 25, Gesture.HandToHeart => 30, Gesture.BlowKiss => 120,     // flirtatious cues stay occasional, never a loop
        Gesture.Yawn => 120, Gesture.Stretch or Gesture.Glance => 20, Gesture.HeadTilt => 15, Gesture.Think => 25, _ => 0,
    };

    private readonly Dictionary<Gesture, double> _lastStart = [];
    private readonly Queue<double> _expressive = new();
    private Gesture _lastIdle = Gesture.None;
    /// <summary>At most this many expressive gestures (not results, not nods) in any <see cref="BudgetWindow"/> seconds.</summary>
    public const int Budget = 3;
    public const double BudgetWindow = 20;

    private static bool CountsTowardBudget(Gesture g) => Priority(g) is 0 or 2;

    /// <summary>May <paramref name="next"/> start now, given what is playing?</summary>
    public bool Allow(Gesture next, Gesture playing, CompanionState state, double t, bool force = false)
    {
        if (next == Gesture.None) return false;
        if (!force && _lastStart.TryGetValue(next, out var last) && t - last < Cooldown(next)) return false;
        if (playing != Gesture.None && Priority(next) < Priority(playing)) return false;
        if (!FitsState(next, state)) return false;
        if (!force && CountsTowardBudget(next))
        {
            while (_expressive.Count > 0 && t - _expressive.Peek() >= BudgetWindow) _expressive.Dequeue();
            if (_expressive.Count >= Budget) return false;                                     // calm down: no excessive movement
        }
        if (!force && Priority(next) == 0 && next == _lastIdle) return false;                     // idle habits: never the same twice running
        return true;
    }

    public void Started(Gesture g, double t)
    {
        _lastStart[g] = t;
        if (CountsTowardBudget(g)) _expressive.Enqueue(t);
        if (Priority(g) == 0) _lastIdle = g;
    }

    /// <summary>Should a gesture that is playing stop when the companion enters <paramref name="s"/>? (Turning off stops everything;
    /// gestures can still be previewed while off, e.g. in Companion Studio.)</summary>
    public static bool StopsOnEnter(Gesture g, CompanionState s) => s == CompanionState.Off || !FitsState(g, s);

    /// <summary>Does this gesture make sense in this state?</summary>
    public static bool FitsState(Gesture g, CompanionState s) => s switch
    {
        CompanionState.Error => g is Gesture.Shrug or Gesture.Nod,
        CompanionState.AwaitingYes => g is Gesture.Nod,                                // the approval card needs attention, not a show
        CompanionState.Hearing => g is Gesture.Nod or Gesture.Wave or Gesture.Giggle or Gesture.HeartHands, // listening: no idle habits or task shows over the user's words
        _ => true,
    };
}
