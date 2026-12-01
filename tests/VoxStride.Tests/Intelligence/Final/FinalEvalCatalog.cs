using VoxStride.Core.Tools;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>
/// The app catalog the final-router holdout (holdout-final.tsv) is labelled against: the U11-B <c>RouterEvalCatalog</c> apps
/// plus thirteen common Windows apps, so app-name generalization (English, Roman Urdu, Urdu script) is measured against a
/// realistic Start-menu list rather than the nine apps earlier versions mapped by hand. Resolution follows the same Windows
/// AppCatalog.ResolveIn rules as RouterEvalCatalog (exact alias, else a unique alias that starts with the name plus a space).
/// </summary>
public sealed class FinalEvalCatalog : IAppCatalog
{
    private static readonly List<AppEntry> Apps =
    [
        new("notepad", "Notepad", "notepad.exe", ["notepad", "note pad"], "test"),
        new("npp", "Notepad++", "notepad++.exe", ["notepad++"], "test"),
        new("calc", "Calculator", "calc.exe", ["calculator", "calc"], "test"),
        new("paint", "Paint", "mspaint.exe", ["paint", "mspaint"], "test"),
        new("edge", "Microsoft Edge", "msedge.exe", ["microsoft edge", "edge"], "test"),
        new("chrome", "Google Chrome", "chrome.exe", ["google chrome", "chrome"], "test"),
        new("word", "Word", "winword.exe", ["word", "microsoft word"], "test"),
        new("excel", "Excel", "excel.exe", ["excel", "microsoft excel"], "test"),
        new("code", "Visual Studio Code", "code.exe", ["visual studio code", "vs code", "code"], "test"),
        new("vs", "Visual Studio 2026", "devenv.exe", ["visual studio 2026", "visual studio"], "test"),
        new("spotify", "Spotify", "spotify.exe", ["spotify"], "test"),
        new("snip", "Snipping Tool", "snippingtool.exe", ["snipping tool"], "test"),
        new("whatsapp", "WhatsApp", "whatsapp.exe", ["whatsapp"], "test"),
        new("telegram", "Telegram", "telegram.exe", ["telegram", "telegram desktop"], "test"),
        new("zoom", "Zoom", "zoom.exe", ["zoom", "zoom workplace"], "test"),
        new("teams", "Microsoft Teams", "ms-teams.exe", ["microsoft teams", "teams"], "test"),
        new("outlook", "Outlook", "outlook.exe", ["outlook", "microsoft outlook"], "test"),
        new("powerpoint", "PowerPoint", "powerpnt.exe", ["powerpoint", "microsoft powerpoint"], "test"),
        new("onenote", "OneNote", "onenote.exe", ["onenote", "microsoft onenote"], "test"),
        new("vlc", "VLC media player", "vlc.exe", ["vlc media player", "vlc"], "test"),
        new("firefox", "Firefox", "firefox.exe", ["firefox", "mozilla firefox"], "test"),
        new("discord", "Discord", "discord.exe", ["discord"], "test"),
        new("skype", "Skype", "skype.exe", ["skype"], "test"),
        new("photoshop", "Photoshop", "photoshop.exe", ["photoshop", "adobe photoshop"], "test"),
        new("steam", "Steam", "steam.exe", ["steam"], "test"),
        new("wordpad", "WordPad", "wordpad.exe", ["wordpad"], "test"),
    ];

    public bool IsReady => true;
    public IReadOnlyList<AppEntry> Snapshot() => Apps;

    public AppResolution Resolve(string name)
    {
        var n = System.Text.RegularExpressions.Regex.Replace(name.Trim().ToLowerInvariant(), @"\s+", " ");
        n = System.Text.RegularExpressions.Regex.Replace(n, @"^(the|my)\s+", "");
        n = System.Text.RegularExpressions.Regex.Replace(n, @"\s+(app|application|program)$", "");
        if (n is "notepad plus plus" or "notepad plus" or "notepad ++") n = "notepad++";
        if (n.Length == 0) return new AppResolution(null, []);
        var exact = Apps.Where(a => a.Aliases.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return new AppResolution(exact[0], exact);
        if (exact.Count > 1) return new AppResolution(null, exact);
        var prefix = Apps.Where(a => a.Aliases.Any(x => x.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase))).ToList();
        return prefix.Count == 1 ? new AppResolution(prefix[0], prefix) : new AppResolution(null, prefix);
    }
}
