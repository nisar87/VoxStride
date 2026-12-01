using System.IO;
using System.Diagnostics;
using System.Windows.Automation;

namespace VoxStride.FirstRunUia;

/// <summary>Small UI Automation helpers: bounded raw-view searches with polling, and the standard control patterns.</summary>
public static class Uia
{
    public static AutomationElement? TopWindow(int pid, Func<AutomationElement, bool> match)
    {
        var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
        foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, cond))
        {
            if (Safe(() => match(w))) return w;
            // owned windows (the wizard is owned by the Control Center when that is visible) may be listed under their owner
            foreach (AutomationElement c in w.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)))
                if (Safe(() => match(c))) return c;
        }
        return null;
    }

    public static AutomationElement WaitWindow(int pid, Func<AutomationElement, bool> match, TimeSpan timeout, string what)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (TopWindow(pid, match) is { } w) return w;
            Thread.Sleep(250);
        }
        throw new StepFailed($"{what}: no window within {timeout.TotalSeconds:0} s");
    }

    /// <summary>Depth-first search in the raw view (includes text blocks that the control view may hide).</summary>
    public static AutomationElement? Find(AutomationElement root, Func<AutomationElement, bool> match, int maxNodes = 6000)
    {
        var walker = TreeWalker.RawViewWalker;
        var stack = new Stack<AutomationElement>();
        stack.Push(root);
        var seen = 0;
        while (stack.Count > 0 && seen++ < maxNodes)
        {
            var e = stack.Pop();
            if (!ReferenceEquals(e, root) && Safe(() => match(e))) return e;
            var kids = new List<AutomationElement>();
            try
            {
                for (var c = walker.GetFirstChild(e); c is not null; c = walker.GetNextSibling(c)) kids.Add(c);
            }
            catch (ElementNotAvailableException) { }
            for (var i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
        }
        return null;
    }

    public static List<AutomationElement> FindAll(AutomationElement root, Func<AutomationElement, bool> match, int maxNodes = 6000)
    {
        var list = new List<AutomationElement>();
        var walker = TreeWalker.RawViewWalker;
        var stack = new Stack<AutomationElement>();
        stack.Push(root);
        var seen = 0;
        while (stack.Count > 0 && seen++ < maxNodes)
        {
            var e = stack.Pop();
            if (!ReferenceEquals(e, root) && Safe(() => match(e))) list.Add(e);
            try { for (var c = walker.GetFirstChild(e); c is not null; c = walker.GetNextSibling(c)) stack.Push(c); }
            catch (ElementNotAvailableException) { }
        }
        return list;
    }

    public static AutomationElement Wait(AutomationElement root, Func<AutomationElement, bool> match, TimeSpan timeout, string what)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (Find(root, match) is { } e) return e;
            Thread.Sleep(200);
        }
        throw new StepFailed($"{what}: not found within {timeout.TotalSeconds:0} s");
    }

    public static AutomationElement ById(AutomationElement root, string id, TimeSpan? timeout = null) =>
        Wait(root, e => e.Current.AutomationId == id && !e.Current.IsOffscreen, timeout ?? TimeSpan.FromSeconds(15), "element " + id);

    public static AutomationElement? ByIdAnyState(AutomationElement root, string id) => Find(root, e => e.Current.AutomationId == id);

    public static string Name(AutomationElement e) => Safe(() => e.Current.Name) ?? "";
    public static string HelpText(AutomationElement e) => Safe(() => e.Current.HelpText) ?? "";

    public static void Invoke(AutomationElement e) => ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    public static ToggleState Toggle(AutomationElement e) => ((TogglePattern)e.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState;

    public static void SetToggle(AutomationElement e, ToggleState want)
    {
        var p = (TogglePattern)e.GetCurrentPattern(TogglePattern.Pattern);
        for (var i = 0; i < 3 && p.Current.ToggleState != want; i++) p.Toggle();
        if (p.Current.ToggleState != want) throw new StepFailed($"could not set {e.Current.AutomationId} to {want}");
    }

    public static void SetValue(AutomationElement e, string value) => ((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);

    public static string Value(AutomationElement e) => ((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    public static void Expand(AutomationElement e)
    {
        var p = (ExpandCollapsePattern)e.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        if (p.Current.ExpandCollapseState != ExpandCollapseState.Expanded) p.Expand();
    }

    public static void Collapse(AutomationElement e)
    {
        if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var o) && o is ExpandCollapsePattern p && p.Current.ExpandCollapseState == ExpandCollapseState.Expanded) p.Collapse();
    }

    public static void Select(AutomationElement item) => ((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();

    /// <summary>Polls until <paramref name="read"/> returns a value accepted by <paramref name="done"/>; returns the last value.</summary>
    public static string WaitText(Func<string> read, Func<string, bool> done, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var last = "";
        while (sw.Elapsed < timeout)
        {
            last = Safe(read) ?? "";
            if (done(last)) return last;
            Thread.Sleep(200);
        }
        return last;
    }

    public static T? Safe<T>(Func<T> f)
    {
        try { return f(); }
        catch (ElementNotAvailableException) { return default; }
        catch (InvalidOperationException) { return default; }
        catch (System.Runtime.InteropServices.COMException) { return default; }
    }
}

public sealed class StepFailed(string message) : Exception(message);
