using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using VoxStride.Contracts;

namespace VoxStride.Desktop;

/// <summary>
/// Switches between VoxStride's themes (Aurora Glass, Pearl Intelligence, Obsidian Luxe, or following Windows).
/// Every surface uses the theme's <c>Vx.*</c> brushes through DynamicResource, so a switch repaints everything at once.
/// </summary>
public static class ThemeManager
{
    public static readonly (string Id, string Name, string Description)[] Themes =
    [
        ("signature-dark", "Signature Dark", "Graphite and smoked glass with amethyst light and champagne-gold details (default)"),
        ("signature-light", "Signature Light", "Pearl and frosted glass with amethyst and champagne-gold accents"),
        ("aurora", "Aurora Glass", "Translucent dark glass with violet highlights and cyan light"),
        ("pearl", "Pearl Intelligence", "White, silver and soft lavender with gentle light"),
        ("obsidian", "Obsidian Luxe", "Charcoal and smoked glass with restrained gold light"),
        ("contrast", "High contrast", "Windows' own high-contrast colours, solid surfaces, no glass"),
        ("system", "Follow Windows", "Signature Light when Windows is light, Signature Dark when it is dark, high contrast when Windows uses it"),
    ];

    public static event Action? Changed;
    public static string Current { get; private set; } = "signature-dark";

    /// <summary>Reads (never writes) the Windows light/dark setting.</summary>
    public static bool WindowsUsesLightTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }

    /// <summary>Windows high contrast always wins: the user turned it on for a reason.</summary>
    public static string Resolve(string? id) => SystemParameters.HighContrast ? "contrast" : id switch
    {
        "signature-dark" or "signature-light" or "pearl" or "obsidian" or "aurora" or "contrast" => id,
        "system" => WindowsUsesLightTheme() ? "signature-light" : "signature-dark",
        _ => "signature-dark",
    };

    private static string? _setting;
    private static bool _watching;

    /// <summary>The resource dictionary for a resolved theme id.</summary>
    public static ResourceDictionary Dictionary(string resolved)
    {
        if (resolved == "contrast") return HighContrastDictionary();
        var file = resolved switch { "pearl" => "Pearl", "obsidian" => "Obsidian", "aurora" => "Aurora", "signature-light" => "SignatureLight", _ => "SignatureDark" };
        return new ResourceDictionary { Source = new Uri($"/VoxStride;component/Themes/{file}.xaml", UriKind.Relative) };
    }

    /// <summary>
    /// Builds the high-contrast theme from the Windows system colours (all solid, no translucency or gradients),
    /// so it follows whichever contrast theme (Aquatic, Desert, Dusk, Night sky) the user picked.
    /// </summary>
    public static ResourceDictionary HighContrastDictionary()
    {
        static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        var window = SystemColors.WindowColor; var text = SystemColors.WindowTextColor;
        var hi = SystemColors.HighlightColor; var hiText = SystemColors.HighlightTextColor;
        var button = SystemColors.ControlColor; var hot = SystemColors.HotTrackColor;
        var light = 0.2126 * window.R + 0.7152 * window.G + 0.0722 * window.B > 128;
        var d = new ResourceDictionary
        {
            ["Vx.ThemeName"] = "HighContrast",
            ["Vx.ThemeMode"] = light ? "Light" : "Dark",
            ["Vx.AccentColor"] = hi, ["Vx.Accent2Color"] = hot,
            ["Vx.Accent"] = B(hi), ["Vx.Accent2"] = B(hot), ["Vx.AccentGradient"] = B(hi),
            ["Vx.OnAccent"] = B(hiText), ["Vx.AccentButton"] = B(hi),
            ["Vx.Text"] = B(text), ["Vx.SubtleText"] = B(text),
            ["Vx.Surface"] = B(window), ["Vx.SurfaceStrong"] = B(window), ["Vx.Card"] = B(window),
            ["Vx.CardGloss"] = B(window), ["Vx.CardEdge"] = B(window),
            ["Vx.Border"] = B(text), ["Vx.Sheen"] = B(Colors.Transparent),
            ["Vx.Button"] = B(button), ["Vx.ButtonHover"] = B(hi), ["Vx.Input"] = B(window),
            ["Vx.Nav"] = B(window), ["Vx.NavSelected"] = B(hi),
            ["Vx.Ok"] = B(text), ["Vx.Warn"] = B(text), ["Vx.Bad"] = B(text),
            ["Vx.Glow"] = B(Colors.Transparent), ["Vx.Shadow"] = B(Colors.Transparent),
            ["Vx.MicOrb"] = B(hi), ["Vx.WindowBackground"] = B(window),
        };
        return d;
    }

    public static void Apply(string? id)
    {
        if (Application.Current is not { } app) return;
        _setting = id;
        if (!_watching)
        {
            _watching = true;
            // follow Windows when high contrast is switched on or off while VoxStride runs (we only read it)
            SystemParameters.StaticPropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SystemParameters.HighContrast)) app.Dispatcher.BeginInvoke(() => Apply(_setting));
            };
        }
        var resolved = Resolve(id);
        var dict = Dictionary(resolved);
        var merged = app.Resources.MergedDictionaries;
        var old = merged.FirstOrDefault(d => d.Contains("Vx.ThemeName"));
        if (old is not null) merged[merged.IndexOf(old)] = dict; else merged.Add(dict);
#pragma warning disable WPF0001 // ThemeMode is the supported way to switch the Fluent controls between light and dark
        // set once at startup (App.xaml sets none), so only one set of control styles is ever loaded
        var mode = dict["Vx.ThemeMode"] as string == "Light" ? ThemeMode.Light : ThemeMode.Dark;
        if (app.ThemeMode != mode) app.ThemeMode = mode;
#pragma warning restore WPF0001
        Current = resolved;
        Log.Info("ui", $"theme {resolved} (setting {id ?? "default"})");
        ApplyCharacterAccent(_accentCharacter);       // the character's accents stay on top of the new theme
    }

    // ---------------- character-adaptive accents (Signature UI) ----------------

    /// <summary>Accent palettes per Signature character: (accent, second accent, metal). Status colours (ok, warning,
    /// error, muted, disconnected) are never part of these, so they read the same with every character.</summary>
    public static readonly IReadOnlyDictionary<string, (Color Accent, Color Accent2, Color Metal)> CharacterAccents = new Dictionary<string, (Color, Color, Color)>(StringComparer.OrdinalIgnoreCase)
    {
        ["nova-celestia"] = (C("#A78BFA"), C("#F2EFF9"), C("#D9BD94")),     // amethyst, pearl, champagne gold
        ["zara-kitty"] = (C("#F27BB0"), C("#F7E6EF"), C("#E3A88E")),        // rose pink, pearl, rose gold
        ["ayaan-vector"] = (C("#1FA6A6"), C("#5CE1E6"), C("#C9D1D9")),      // deep teal, cyan, metallic silver
        ["kai-scout"] = (C("#2FBF71"), C("#B8E04A"), C("#9AA3AD")),         // emerald, lime, graphite
        ["sage-oracle"] = (C("#8E5CE6"), C("#B06AB3"), C("#D4AF61")),       // royal purple, plum, refined gold
        ["rehan-regent"] = (C("#B23A5A"), C("#6B3A6E"), C("#D9BD94")),      // burgundy, midnight plum, champagne gold
        ["vela-prism"] = (C("#9F7CFF"), C("#4FD3F0"), C("#EDE9F7")),        // violet, cyan, pearl
        ["scarlett-velvet"] = (C("#E0314F"), C("#F27BA0"), C("#E3A88E")),   // ruby red, rose pink, rose gold
    };

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static string? _accentCharacter;
    private const string AccentMarker = "Vx.CharacterAccent";

    /// <summary>
    /// Lays the selected character's accents over the theme (null = the theme's own accents). Only accent brushes change;
    /// text, surfaces and every status colour stay the theme's, so readability and warnings are the same for everyone.
    /// High contrast is never coloured.
    /// </summary>
    public static void ApplyCharacterAccent(string? characterId)
    {
        _accentCharacter = characterId;
        if (Application.Current is not { } app) return;
        var merged = app.Resources.MergedDictionaries;
        var old = merged.FirstOrDefault(d => d.Contains(AccentMarker));
        if (old is not null) merged.Remove(old);
        if (characterId is null || Current == "contrast" || !CharacterAccents.TryGetValue(characterId, out var p)) { Changed?.Invoke(); return; }
        var light = Current is "signature-light" or "pearl";
        var button = AccentButton(p.Accent);
        var d = new ResourceDictionary
        {
            [AccentMarker] = characterId,
            ["Vx.AccentColor"] = p.Accent, ["Vx.Accent2Color"] = p.Metal,
            ["Vx.Accent"] = Solid(light ? Shade(p.Accent, 0.8) : p.Accent), ["Vx.Accent2"] = Solid(light ? Shade(p.Metal, 0.7) : p.Metal),
            ["Vx.AccentGradient"] = new LinearGradientBrush(new GradientStopCollection { new(p.Accent, 0), new(p.Accent2, 0.55), new(p.Metal, 1) }, new Point(0, 0), new Point(1, 1)),
            ["Vx.AccentButton"] = Solid(button),
            ["Vx.NavSelected"] = Solid(Color.FromArgb(light ? (byte)0x2E : (byte)0x4D, p.Accent.R, p.Accent.G, p.Accent.B)),
            ["Vx.Glow"] = Solid(Color.FromArgb(0x55, p.Accent.R, p.Accent.G, p.Accent.B)),
            ["Vx.MicOrb"] = new RadialGradientBrush(new GradientStopCollection { new(Lighten(p.Accent, 0.25), 0), new(button, 0.72), new(p.Metal, 1) }) { GradientOrigin = new Point(0.35, 0.3), RadiusX = 0.6, RadiusY = 0.6 },
        };
        foreach (var v in d.Values) if (v is Freezable f && f.CanFreeze) f.Freeze();
        merged.Add(d);
        Changed?.Invoke();
    }

    /// <summary>The solid colour of text-on-accent buttons: a deeper shade of the accent, so white text keeps at least 4.5:1
    /// for every character (checked by the companion self-test).</summary>
    public static Color AccentButton(Color accent) => Shade(accent, 0.62);

    private static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Color Shade(Color c, double k) => Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
    private static Color Lighten(Color c, double k) => Color.FromRgb((byte)(c.R + (255 - c.R) * k), (byte)(c.G + (255 - c.G) * k), (byte)(c.B + (255 - c.B) * k));
}
