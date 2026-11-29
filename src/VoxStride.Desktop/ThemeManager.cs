using System;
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
        ("aurora", "Aurora Glass", "Translucent dark glass with violet highlights and cyan light"),
        ("pearl", "Pearl Intelligence", "White, silver and soft lavender with gentle light"),
        ("obsidian", "Obsidian Luxe", "Charcoal and smoked glass with restrained gold light"),
        ("contrast", "High contrast", "Windows' own high-contrast colours, solid surfaces, no glass"),
        ("system", "Follow Windows", "Pearl when Windows is light, Aurora when it is dark, high contrast when Windows uses it"),
    ];

    public static event Action? Changed;
    public static string Current { get; private set; } = "aurora";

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
        "pearl" or "obsidian" or "aurora" or "contrast" => id,
        "system" => WindowsUsesLightTheme() ? "pearl" : "aurora",
        _ => "aurora",
    };

    private static string? _setting;
    private static bool _watching;

    /// <summary>The resource dictionary for a resolved theme id.</summary>
    public static ResourceDictionary Dictionary(string resolved)
    {
        if (resolved == "contrast") return HighContrastDictionary();
        var file = resolved switch { "pearl" => "Pearl", "obsidian" => "Obsidian", _ => "Aurora" };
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
        Changed?.Invoke();
    }
}
