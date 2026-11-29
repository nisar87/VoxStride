using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VoxStride.Core.Live;

namespace VoxStride.Desktop;

/// <summary>
/// A companion character drawn from its generated art (<c>Characters/&lt;id&gt;.xaml</c>, built by
/// tools/CharacterArt/build.py) and posed from <see cref="CompanionPose"/>. The art and the motion only meet here,
/// through layer names and transforms, so either can change without the other.
/// </summary>
public sealed class CharacterRig
{
    private static readonly string[] Visemes = ["rest", "smile", "big", "sad", "a", "e", "o", "m", "f", "laugh", "yawn"];
    private static readonly string[] Hands = ["relaxed", "open", "thumb", "point", "fist"];
    private static readonly Dictionary<string, CharacterRig> Cache = [];

    public string Id { get; }
    public Canvas Visual { get; }
    private readonly Canvas _root;
    private UIElement? _shownMouth, _shownHandL, _shownHandR;

    private CharacterRig(string id, Canvas root)
    {
        Id = id;
        _root = root;
        Visual = root;
        _shownMouth = Part("mouth_rest");
        _shownHandL = Part("handL_relaxed");
        _shownHandR = Part("handR_relaxed");
    }

    /// <summary>Loads (once) and returns the character's rig. Unknown ids fall back to Nova.</summary>
    public static CharacterRig Load(string id, bool premium = false)
    {
        var key = premium ? "premium:" + id : id;
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var rig = new CharacterRig(key, LoadArt(id, premium));
        Cache[key] = rig;
        return rig;
    }

    /// <summary>A new, separate copy (for previews shown next to the live character).</summary>
    public static CharacterRig LoadCopy(string id, bool premium = false) => new(premium ? "premium:" + id : id, LoadArt(id, premium));

    /// <summary>The cache/identity key of a character in a style.</summary>
    public static string Key(string id, bool premium) => premium ? "premium:" + id : id;

    /// <summary>Forgets cached rigs other than <paramref name="keep"/> (frees memory after the user tried several characters).</summary>
    public static void Trim(string keep)
    {
        foreach (var k in new List<string>(Cache.Keys)) if (k != keep) Cache.Remove(k);
    }

    private static Canvas LoadArt(string id, bool premium = false)
    {
        foreach (var name in (string[])[id, "nova"])
        {
            try { return (Canvas)Application.LoadComponent(new Uri($"/VoxStride;component/Characters/{(premium ? "Premium/" : "")}{name}.xaml", UriKind.Relative)); }
            catch (IOException) when (name != "nova") { } // no art for this id: use Nova
        }
        throw new InvalidOperationException("The character art is missing from the build.");
    }

    private UIElement? Part(string name) => _root.FindName(name) as UIElement;
    private T? Tf<T>(string name) where T : class => _root.FindName(name) as T;

    private void Rot(string id, double deg) { if (Tf<RotateTransform>(id + "_r") is { } r && r.Angle != deg) r.Angle = deg; }
    private void Move(string id, double x, double y)
    {
        if (Tf<TranslateTransform>(id + "_t") is not { } t) return;
        if (t.X != x) t.X = x;
        if (t.Y != y) t.Y = y;
    }
    private void Scale(string id, double x, double y)
    {
        if (Tf<ScaleTransform>(id + "_s") is not { } s) return;
        if (s.ScaleX != x) s.ScaleX = x;
        if (s.ScaleY != y) s.ScaleY = y;
    }
    private static void Show(UIElement? e, bool on)
    {
        if (e is null) return;
        var v = on ? Visibility.Visible : Visibility.Collapsed;
        if (e.Visibility != v) e.Visibility = v;
    }
    private void Swap(ref UIElement? shown, string name)
    {
        var next = Part(name);
        if (next is null || ReferenceEquals(next, shown)) return;
        Show(shown, false);
        Show(next, true);
        shown = next;
    }

    /// <summary>Poses the character. <paramref name="lid"/> includes blinking; <paramref name="look"/> is where the pupils point (−4..4).</summary>
    public void Apply(CompanionPose p, double lid, Pt look, double ledPulse)
    {
        // head (and the hair behind it) tilt and nod together
        foreach (var id in (string[])["head", "hairBack"]) { Rot(id, Math.Round(p.HeadTilt, 1)); Move(id, 0, Math.Round(p.HeadNod, 1)); }

        // eyes: open, closed or happy; pupils look around; lids blink
        var closed = !p.HappyEyes && lid <= 0.15;
        foreach (var side in (string[])["L", "R"])
        {
            Show(Part("eyeOpen" + side), !p.HappyEyes && !closed);
            Show(Part("eyeHappy" + side), p.HappyEyes);
            Show(Part("eyeClosed" + side), closed);
            Scale("eyeOpen" + side, lid > 1 ? 1 + (lid - 1) * 0.4 : 1, Math.Round(Math.Clamp(lid, 0.1, 1.2), 2));
            Move("iris" + side, Math.Round(look.X * 1.3, 1), Math.Round(look.Y * 1.1, 1));
        }

        // brows: up/down and the inner ends lift when worried
        Move("browL", 0, Math.Round(p.BrowL, 1)); Rot("browL", -p.BrowTiltL);
        Move("browR", 0, Math.Round(p.BrowR, 1)); Rot("browR", p.BrowTiltR);

        // mouth: one shape at a time; talking shapes open with the real voice
        var mouth = Visemes[(int)p.Mouth];
        Swap(ref _shownMouth, "mouth_" + mouth);
        var talkOpen = p.Mouth is Viseme.A or Viseme.E or Viseme.O or Viseme.F;
        Scale("mouth_" + mouth, 1, talkOpen ? Math.Round(0.55 + 0.6 * p.MouthOpen, 2) : 1);

        if (Part("blushL") is { } bl) { var o = Math.Round(0.45 + 0.55 * p.Blush, 2); if (bl.Opacity != o) bl.Opacity = o; if (Part("blushR") is { } br && br.Opacity != o) br.Opacity = o; }

        // arms and fingers
        Rot("armL", p.ShoulderL); Rot("foreL", p.ElbowL);
        Rot("armR", p.ShoulderR); Rot("foreR", p.ElbowR);
        Swap(ref _shownHandL, "handL_" + Hands[(int)p.HandL]);
        Swap(ref _shownHandR, "handR_" + Hands[(int)p.HandR]);

        // hair follows the head with a little lag
        Rot("lockL", p.HairSway); Rot("lockR", p.HairSway * 0.9); Rot("fringe", Math.Round(p.HairSway * 0.25, 1));

        // headset lights pulse with the state
        foreach (var id in (string[])["ledL", "ledR"]) if (Part(id) is { } led && led.Opacity != ledPulse) led.Opacity = ledPulse;
    }

    /// <summary>Tints the headset lights (state colour).</summary>
    public void Tint(Color c)
    {
        var b = new SolidColorBrush(c); b.Freeze();
        foreach (var id in (string[])["ledL", "ledR"])
            if (Part(id) is Panel led)
                foreach (var child in led.Children)
                    if (child is System.Windows.Shapes.Path path && path.Stroke is SolidColorBrush) path.Stroke = b;
    }

    /// <summary>Takes the visual out of its current parent so it can be shown elsewhere.</summary>
    public void Detach()
    {
        if (VisualTreeHelper.GetParent(Visual) is ContentControl cc) cc.Content = null;
        else if (VisualTreeHelper.GetParent(Visual) is Panel p) p.Children.Remove(Visual);
    }
}
