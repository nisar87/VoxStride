using VoxStride.Core.Tools;

namespace VoxStride.Tests.Intelligence.U11B;

/// <summary>
/// The app catalog the U11-B router sets are defined against. Resolution follows the Windows AppCatalog.ResolveIn rules
/// (exact alias, else a unique alias that starts with the name plus a space; "the"/"my" and "app/application/program" trimmed).
/// </summary>
public sealed class RouterEvalCatalog : IAppCatalog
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
