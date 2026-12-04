using VoxStride.Core.Routing;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>P2 (owner report 2026-12-04): "Open MS Paint" failed with a generic error and "open computer settings" did
/// nothing. The catalogue here is built from <see cref="BuiltinApps"/> exactly as WindowsAppCatalog builds it.</summary>
public sealed class AppActivationTests
{
    private sealed class BuiltinCatalog : IAppCatalog
    {
        private readonly List<AppEntry> _apps;
        public BuiltinCatalog(params AppEntry[] extra)
        {
            _apps = BuiltinApps.All.Select(b =>
            {
                var al = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { b.Name.ToLowerInvariant() };
                foreach (var a in b.Aliases) al.Add(a);
                return new AppEntry("builtin:" + b.Name, b.Name, b.Name == "Settings" ? "ms-settings:" : b.Exe, al.ToList(), "builtin");
            }).Concat(extra).ToList();
        }
        public bool IsReady => true;
        public IReadOnlyList<AppEntry> Snapshot() => _apps;
        public AppResolution Resolve(string name) => AppResolver.Resolve(_apps, name);
    }

    private static string? Launched(string said, IAppCatalog? cat = null)
    {
        var d = new IntentRouter(cat ?? new BuiltinCatalog()).Route(said);
        return d.Kind == RouteKind.Direct && d.Recipes is [LaunchAppRecipe l] ? l.App.DisplayName : null;
    }

    [Theory]
    [InlineData("Open Paint", "Paint")]
    [InlineData("Launch MS Paint", "Paint")]
    [InlineData("Can you bring up Microsoft Paint?", "Paint")]   // failed before: no "microsoft paint"
    [InlineData("open microsoft paint", "Paint")]
    [InlineData("Start Paint for me", "Paint")]
    [InlineData("Paint kholo", "Paint")]
    [InlineData("Please open the drawing application", "Paint")]
    [InlineData("open computer settings", "Settings")]           // failed before (owner report)
    [InlineData("open my computer settings", "Settings")]
    [InlineData("open pc settings", "Settings")]
    [InlineData("open windows settings", "Settings")]
    [InlineData("settings kholo", "Settings")]
    [InlineData("open the calculator", "Calculator")]
    public void Everyday_app_phrases_launch_the_right_app(string said, string app) => Assert.Equal(app, Launched(said));

    [Theory]
    [InlineData("don't open paint")]
    [InlineData("close paint")]
    [InlineData("open computer")]               // the qualifier alone is not an app
    [InlineData("open microsoft")]
    public void Negations_and_bare_qualifiers_do_not_launch(string said) => Assert.Null(Launched(said));

    [Fact]
    public void A_qualifier_never_picks_between_two_apps()
    {
        var cat = new BuiltinCatalog(new AppEntry("x:edge", "Microsoft Edge", "msedge.exe", ["microsoft edge", "edge"], "startmenu"),
            new AppEntry("x:teams", "Teams", "teams.exe", ["teams"], "startmenu"), new AppEntry("x:teams2", "Teams Classic", "teams2.exe", ["teams"], "startmenu"));
        Assert.Equal("Microsoft Edge", AppResolver.Resolve(cat.Snapshot(), "microsoft edge").App?.DisplayName);
        var r = AppResolver.Resolve(cat.Snapshot(), "microsoft teams");
        Assert.Null(r.App);                       // two apps called "teams": ask, don't guess
        Assert.Equal(2, r.Candidates.Count);
    }

    [Fact]
    public void Paint_is_found_even_without_the_classic_program()
    {
        var paint = BuiltinApps.Find("Paint")!;
        // Windows 11 without System32\mspaint.exe: the execution alias, then the packaged identity
        var aliases = @"C:\Users\u\AppData\Local\Microsoft\WindowsApps";
        var alias = Path.Combine(aliases, "mspaint.exe");
        var t = BuiltinApps.Targets(paint, @"C:\Windows\System32", aliases, p => p == alias);
        Assert.Equal(string.Join("|", new[] { alias, @"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App" }), string.Join("|", t));
        // nothing on disk at all: still the packaged identity (never an empty list, which gave the generic error)
        Assert.Equal(string.Join("|", new[] { @"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App" }), string.Join("|", BuiltinApps.Targets(paint, @"C:\Windows\System32", null, _ => false)));
        // classic Paint present: tried first
        Assert.StartsWith(@"C:\Windows\System32", BuiltinApps.Targets(paint, @"C:\Windows\System32", null, _ => true)[0]);
        Assert.Equal(string.Join("|", new[] { "ms-settings:" }), string.Join("|", BuiltinApps.Targets(BuiltinApps.Find("Settings")!, @"C:\Windows\System32", null, _ => false)));
    }

    [Theory]
    [InlineData("Settings", "ApplicationFrameHost", "Settings", true)]     // was missed: the window belongs to the frame host
    [InlineData("Calculator", "ApplicationFrameHost", "Calculator", true)]
    [InlineData("Paint", "mspaint", "Untitled - Paint", true)]
    [InlineData("Settings", "SystemSettings", "Settings", true)]
    [InlineData("Settings", "ApplicationFrameHost", "Photos", false)]      // another framed app is not Settings
    [InlineData("Paint", "ApplicationFrameHost", "Paint 3D", false)]
    [InlineData("Paint", "notepad", "Paint notes.txt - Notepad", false)]
    public void Window_identity_for_packaged_and_framed_apps(string app, string process, string title, bool ours) =>
        Assert.Equal(ours, BuiltinApps.IsAppWindow(BuiltinApps.Find(app)!, process, title));
}
