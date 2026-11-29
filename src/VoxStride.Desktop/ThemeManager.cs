using System;
using System.Linq;
using System.Windows;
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
        ("system", "Follow Windows", "Pearl when Windows is light, Aurora when it is dark"),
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

    public static string Resolve(string? id) => id switch
    {
        "pearl" or "obsidian" or "aurora" => id,
        "system" => WindowsUsesLightTheme() ? "pearl" : "aurora",
        _ => "aurora",
    };

    public static void Apply(string? id)
    {
        if (Application.Current is not { } app) return;
        var resolved = Resolve(id);
        var file = resolved switch { "pearl" => "Pearl", "obsidian" => "Obsidian", _ => "Aurora" };
        var dict = new ResourceDictionary { Source = new Uri($"/VoxStride;component/Themes/{file}.xaml", UriKind.Relative) };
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
