using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// Owner correction phase 2026-12-02, P4: an app with a desktop shortcut ("NetMerge") was never found, not even after
/// "it's on my desktop". Unfamiliar names are used on purpose: nothing here is specific to one app.
/// </summary>
public sealed class AppResolverTests
{
    private static readonly List<AppEntry> Apps =
    [
        new("1", "Notepad++", "n++.lnk", ["notepad++"], "startmenu"),
        new("2", "Notepad", "notepad.exe", ["notepad"], "builtin"),
        new("3", "Visual Studio 2026", "vs.lnk", ["visual studio 2026", "visual studio"], "startmenu"),
        new("4", "Visual Studio Code", "code.lnk", ["visual studio code"], "startmenu"),
        new("5", "NetMerge", @"C:\Users\u\Desktop\NetMerge.lnk", ["netmerge"], "desktop"),
        new("6", "Orbit Photo Editor", @"C:\Program Files\Orbit\orbit.exe", ["orbit photo editor", "orbit"], "installed"),
        new("7", "Zentrix Sync", @"D:\Tools\ZentrixSync.exe", ["zentrixsync"], "portable"),
    ];

    [Theory]
    [InlineData("NetMerge", "NetMerge")]
    [InlineData("net merge", "NetMerge")]           // spaces from speech
    [InlineData("Net-Merge", "NetMerge")]
    [InlineData("the netmerge app", "NetMerge")]
    [InlineData("photo editor orbit", "Orbit Photo Editor")]   // words in another order
    [InlineData("zentrix sync", "Zentrix Sync")]
    public void UnfamiliarNamesResolve(string said, string app) => Assert.Equal(app, AppResolver.Resolve(Apps, said).App?.DisplayName);

    [Fact]
    public void ACloseSpellingResolvesButIsMarkedApproximate()
    {
        var r = AppResolver.Resolve(Apps, "net murge");   // one letter misheard
        Assert.Equal("NetMerge", r.App?.DisplayName);
        Assert.True(r.Approximate);
    }

    [Fact]
    public void ExistingRulesAreUnchanged()
    {
        Assert.Equal("Notepad++", AppResolver.Resolve(Apps, "notepad plus plus").App?.DisplayName);
        Assert.Equal("Notepad", AppResolver.Resolve(Apps, "Notepad").App?.DisplayName);
        Assert.Equal("Visual Studio 2026", AppResolver.Resolve(Apps, "visual studio").App?.DisplayName);
        Assert.Null(AppResolver.Resolve(Apps, "excel").App);
        Assert.False(AppResolver.Resolve(Apps, "notepad").Approximate);
    }

    [Fact]
    public void TwoEquallyCloseAppsAreAskedAboutNotGuessed()
    {
        var apps = new List<AppEntry> { new("a", "Kalix", "kalix.exe", ["kalix"], "startmenu"), new("b", "Kalyx", "kalyx.exe", ["kalyx"], "startmenu") };
        var r = AppResolver.Resolve(apps, "kalex");
        Assert.Null(r.App);
        Assert.Equal(2, r.Candidates.Count);
    }

    [Fact]
    public void BlockedNamesStayBlocked() => Assert.Null(AppResolver.Resolve(Apps, "powershell", n => n == "powershell").App);

    [Fact]
    public void ShortGarbageDoesNotMatchAnything() => Assert.Null(AppResolver.Resolve(Apps, "xq").App);

    [Fact]
    public void TwoLettersOffInAShortNameIsNotGuessed() => Assert.Null(AppResolver.Resolve(Apps, "net merj").App);
}

public sealed class AppDiscoveryTests : IDisposable
{
    private readonly TempDir _desktop = new(), _tools = new();

    public void Dispose() { _desktop.Dispose(); _tools.Dispose(); }

    /// <summary>Stands in for Windows' shell-link reader: our fake .lnk files contain their target path as text.</summary>
    private static string? Target(string lnk) { try { var t = File.ReadAllText(lnk).Trim(); return t.Length > 0 ? t : null; } catch (IOException) { return null; } }
    private static bool Blocked(string name, string target, IEnumerable<string> aliases) =>
        target.Split('\\', '/')[^1].Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);   // Windows paths on any OS

    [Fact]
    public void DesktopShortcutsAndPortableProgramsAreFound()
    {
        File.WriteAllText(Path.Combine(_desktop.Path, "NetMerge.lnk"), @"C:\Program Files\NetMerge\netmerge.exe");
        File.WriteAllText(Path.Combine(_desktop.Path, "Shopping list.lnk"), @"C:\Users\u\Documents\list.docx");     // a document, not an app
        File.WriteAllText(Path.Combine(_desktop.Path, "Admin shell.lnk"), @"C:\Windows\System32\cmd.exe");          // never launchable
        File.WriteAllText(Path.Combine(_desktop.Path, "Uninstall NetMerge.lnk"), @"C:\Program Files\NetMerge\unins000.exe");
        Directory.CreateDirectory(Path.Combine(_tools.Path, "Zentrix"));
        File.WriteAllText(Path.Combine(_tools.Path, "Zentrix", "ZentrixSync.exe"), "MZ");
        File.WriteAllText(Path.Combine(_tools.Path, "run.bat"), "@echo off");

        var found = AppDiscovery.Scan([(_desktop.Path, AppDiscovery.Desktop, 1), (_tools.Path, AppDiscovery.Desktop, 3)], Target, Blocked);
        var names = found.Select(a => a.DisplayName).OrderBy(x => x).ToList();
        Assert.Equal(2, names.Count);
        Assert.Contains("NetMerge", names);
        Assert.Contains("ZentrixSync", names);
        Assert.Equal(AppDiscovery.Desktop, found.Single(a => a.DisplayName == "NetMerge").Source);
        Assert.Equal(AppDiscovery.Portable, found.Single(a => a.DisplayName == "ZentrixSync").Source);   // opened only with approval
        Assert.Equal("NetMerge", AppResolver.Resolve(found, "net merge").App?.DisplayName);
    }

    [Fact]
    public async Task APortableProgramNeedsTheUsersApprovalToOpen()
    {
        using var h = new Harness();
        var portable = new AppEntry("p", "ZentrixSync", @"D:\Tools\ZentrixSync.exe", ["zentrixsync"], AppDiscovery.Portable);
        h.Registry.Add(new LaunchAppTool(new OneAppCatalog(portable), new FakeLauncher()));
        await h.Call(h.Mint(), "apps_launch", new JsonObject { ["name"] = "zentrix sync", ["folder"] = @"D:\Tools" });
        var asked = Assert.Single(h.Approvals.Requests);
        Assert.Contains(asked.Lines, d => d.Contains("ZentrixSync.exe"));
    }

    [Fact]
    public async Task ADesktopShortcutOpensAndIsVerified()
    {
        using var h = new Harness();
        var shortcut = new AppEntry("d", "NetMerge", @"C:\Users\u\Desktop\NetMerge.lnk", ["netmerge"], AppDiscovery.Desktop);
        h.Registry.Add(new LaunchAppTool(new OneAppCatalog(shortcut), new FakeLauncher()));
        var r = await h.Call(h.Mint(), "apps_launch", new JsonObject { ["name"] = "NetMerge" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.Empty(h.Approvals.Requests);
        Assert.Equal("desktop", r.ObservedState!["foundIn"]!.GetValue<string>());
    }

    [Fact]
    public async Task NotFoundSaysWhereItLooked()
    {
        using var h = new Harness();
        h.Registry.Add(new LaunchAppTool(new OneAppCatalog(null), new FakeLauncher()));
        var r = await h.Call(h.Mint(), "apps_launch", new JsonObject { ["name"] = "Quorlex" });
        Assert.Equal("app_not_found", r.ErrorCode);
        Assert.Contains("Desktop", r.Message);
    }

    private sealed class OneAppCatalog(AppEntry? app) : IAppCatalog
    {
        public bool IsReady => true;
        public IReadOnlyList<AppEntry> Snapshot() => app is null ? [] : [app];
        public AppResolution Resolve(string name) => new(null, []);                     // the quick catalogue misses…
        public AppResolution Find(string name, string? folder = null) =>              // …the wider search finds it
            app is null ? new(null, []) : AppResolver.Resolve([app], name);
    }

    private sealed class FakeLauncher : IAppController
    {
        public Task<WindowIdentity?> LaunchAsync(AppEntry app, TimeSpan wait, CancellationToken ct) =>
            Task.FromResult<WindowIdentity?>(new WindowIdentity(42, DateTime.UtcNow, 7, app.DisplayName, app.DisplayName));
        public Task<bool> IsAliveAsync(WindowIdentity w, CancellationToken ct) => Task.FromResult(true);
    }
}
