using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Routing;
using VoxStride.Core.Tools;
using VoxStride.Tests.Intelligence.U11B;
using Xunit;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>Independent review of 5d00c1f: regression tests with the reviewer's own phrases.</summary>
public sealed class FinalRouterReviewTests
{
    private static RouteDecision Route(string text, IAppCatalog? cat = null) => new IntentRouter(cat ?? new FinalEvalCatalog()).Route(text);
    private static string Got(RouteDecision d) => d.Kind == RouteKind.Direct ? string.Join(";", d.Recipes.Select(RouterLanguageEval.Describe)) : d.Kind.ToString();

    // ---- 1: a wish hidden behind punctuation
    [Theory]
    [InlineData("mujhe word chahiye, downloads organize karo")]
    [InlineData("mujhe word chahiye. downloads organize karo")]
    [InlineData("mujhe word chahiye; downloads organize karo")]
    [InlineData("mujhe word chahiye، downloads organize karo")]
    [InlineData("mujhe word chahiye? downloads organize karo")]
    [InlineData("mujhe word chahiye! downloads organize karo")]
    [InlineData("مجھے ورڈ چاہیے، ڈاؤنلوڈز آرگنائز کرو")]
    [InlineData("مجھے ورڈ چاہیے۔ ڈاؤنلوڈز آرگنائز کرو")]
    [InlineData("word chahiye; temp files delete karo")]
    [InlineData("mujhe excel chahiye, temp files saaf karo")]
    [InlineData("I want to use excel. delete the temp files")]
    [InlineData("I need word, then undo that")]
    public void A_wish_behind_punctuation_never_carries_a_change(string text)
    {
        var d = Route(text);
        Assert.True(d.Kind != RouteKind.Direct, text + " -> " + Got(d));
    }

    // ---- 2: interpreters, shells, installers
    private static readonly AppEntry[] Dangerous =
    [
        new("py", "Python 3.12", @"C:\Users\x\AppData\Local\Programs\Python\Python312\python.exe", ["python 3.12", "python"], "test"),
        new("idle", "IDLE (Python 3.12 64-bit)", @"C:\x\Start Menu\Programs\Python 3.12\IDLE.lnk", ["idle", "pythonw"], "test"),
        new("gb", "Git Bash", @"C:\x\Start Menu\Programs\Git\Git Bash.lnk", ["git bash", "git-bash"], "test"),
        new("gc", "Git CMD", @"C:\x\Start Menu\Programs\Git\Git CMD.lnk", ["git cmd", "git-cmd"], "test"),
        new("node", "Node.js", @"C:\Program Files\nodejs\node.exe", ["node.js", "node"], "test"),
        new("ub", "Ubuntu", @"C:\x\Start Menu\Programs\Ubuntu.lnk", ["ubuntu"], "test"),
        new("wsl", "WSL", @"C:\Windows\System32\wsl.exe", ["wsl"], "test"),
        new("ahk", "AutoHotkey Dash", @"C:\Program Files\AutoHotkey\UX\AutoHotkeyUX.exe", ["autohotkey dash", "autohotkey"], "test"),
        new("vsi", "Visual Studio Installer", @"C:\x\Start Menu\Programs\Visual Studio Installer.lnk", ["visual studio installer", "setup"], "test"),
        new("setup", "Setup", @"C:\Program Files\Foo\setup.exe", ["setup"], "test"),
        new("upd", "Foo Updater", @"C:\Program Files\Foo\FooUpdate.exe", ["foo updater"], "test"),
        new("cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe", ["command prompt", "cmd"], "test"),
        new("ps", "Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", ["windows powershell", "powershell"], "test"),
        new("wt", "Terminal", @"C:\x\wt.exe", ["terminal", "windows terminal"], "test"),
        new("reg", "Registry Editor", @"C:\Windows\regedit.exe", ["registry editor", "regedit"], "test"),
    ];

    [Fact]
    public void Launch_policy_denies_shells_interpreters_wsl_automation_and_installers()
    {
        foreach (var a in Dangerous) Assert.True(AppLaunchPolicy.IsDenied(a, out _), a.DisplayName + " is launchable");
        foreach (var a in new FinalEvalCatalog().Snapshot()) Assert.False(AppLaunchPolicy.IsDenied(a, out var why), a.DisplayName + ": " + why);
    }

    [Theory]
    [InlineData("open python")]
    [InlineData("start git bash")]
    [InlineData("open git-cmd")]
    [InlineData("launch node")]
    [InlineData("open ubuntu")]
    [InlineData("run wsl")]
    [InlineData("open autohotkey")]
    [InlineData("open setup")]
    [InlineData("open visual studio installer")]
    [InlineData("mujhe python chahiye")]
    [InlineData("open command prompt")]
    [InlineData("open powershell")]
    [InlineData("open regedit")]
    public void The_router_never_launches_denied_apps(string text)
    {
        var d = Route(text, new ListCatalog(Dangerous));
        Assert.True(d.Kind != RouteKind.Direct, text + " -> " + Got(d));
    }

    [Theory]
    [InlineData("python")]
    [InlineData("git bash")]
    [InlineData("node")]
    [InlineData("ubuntu")]
    [InlineData("autohotkey")]
    [InlineData("setup")]
    [InlineData("visual studio installer")]
    [InlineData("foo updater")]
    [InlineData("cmd")]
    [InlineData("powershell")]
    [InlineData("terminal")]
    [InlineData("regedit")]
    public async Task Apps_launch_refuses_denied_apps_through_the_broker(string name)
    {
        // any caller (router recipe, model, workflow) reaches the tool through the broker; the tool refuses
        using var h = new Harness();
        var ctl = new CountingController();
        h.Registry.Add(new LaunchAppTool(new ListCatalog(Dangerous), ctl));
        var r = await h.Call(h.Mint("apps_launch"), "apps_launch", new JsonObject { ["name"] = name });
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
        Assert.Equal(0, ctl.Launches);
    }

    [Fact]
    public async Task Apps_launch_still_opens_an_ordinary_app()
    {
        using var h = new Harness();
        var ctl = new CountingController();
        h.Registry.Add(new LaunchAppTool(new ListCatalog([.. Dangerous, new("np", "Notepad", @"C:\Windows\notepad.exe", ["notepad"], "test")]), ctl));
        var r = await h.Call(h.Mint("apps_launch"), "apps_launch", new JsonObject { ["name"] = "notepad" });
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.Equal(1, ctl.Launches);
    }

    // ---- 3: short Urdu words are not apps
    [Theory]
    [InlineData("سی ڈی")]
    [InlineData("تمیز")]
    [InlineData("کرم")]
    [InlineData("ستم")]
    [InlineData("قد")]
    [InlineData("طلاق")]
    [InlineData("دیگ")]
    [InlineData("رد")]
    [InlineData("کلک")]
    public void Short_urdu_words_do_not_transliterate_to_apps(string urdu)
    {
        var words = CommandNormalizer.Canonicalize(urdu).Split(' ');
        Assert.Null(AppNameTransliteration.Resolve(new FinalEvalCatalog(), words));
        var d = Route(urdu + " کھولو");
        Assert.True(d.Kind != RouteKind.Direct, urdu + " کھولو -> " + Got(d));
    }

    [Fact]
    public void Cd_kholo_defers() => Assert.True(Route("سی ڈی کھولو").Kind != RouteKind.Direct);

    // ---- 4: Latin words do not vanish in a mixed-script name
    [Theory]
    [InlineData("why ٹیمز kholo")]
    [InlineData("a ٹیمز kholo")]
    public void Latin_words_in_a_mixed_name_are_kept(string text) => Assert.True(Route(text).Kind != RouteKind.Direct, text + " -> " + Got(Route(text)));

    // ---- 5: a pronoun after an explicit launch is not dropped
    [Theory]
    [InlineData("open spotify, open that")]
    [InlineData("spotify kholo, wo kholo")]
    [InlineData("open spotify and open it")]
    public void A_second_pronoun_clause_defers_the_sentence(string text) => Assert.True(Route(text).Kind != RouteKind.Direct, text + " -> " + Got(Route(text)));

    [Fact]
    public void A_wish_then_open_it_still_launches_the_wished_app() =>
        Assert.Equal("launch:Paint", Got(Route("I want to use paint, open it")));

    private sealed class CountingController : IAppController
    {
        public int Launches;
        public Task<WindowIdentity?> LaunchAsync(AppEntry app, TimeSpan waitForWindow, CancellationToken ct)
        { Launches++; return Task.FromResult<WindowIdentity?>(new WindowIdentity(42, DateTime.UtcNow, 7, app.DisplayName, "x")); }
        public Task<bool> IsAliveAsync(WindowIdentity window, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class ListCatalog(AppEntry[] apps) : IAppCatalog
    {
        public bool IsReady => true;
        public IReadOnlyList<AppEntry> Snapshot() => apps;
        public AppResolution Resolve(string name)
        {
            var n = name.Trim().ToLowerInvariant();
            var m = apps.Where(a => a.Aliases.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            return new(m.Count == 1 ? m[0] : null, m);
        }
    }
}
