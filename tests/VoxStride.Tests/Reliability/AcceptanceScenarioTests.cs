using System.Text.Json.Nodes;
using VoxStride.Core.Agent;
using VoxStride.Core.Avatar;
using VoxStride.Core.Routing;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// §18 acceptance harness, FIXTURE level: declarative scenarios in tests/acceptance/scenarios.jsonl (dev and held-out
/// sets). Checks what the app decides locally (which app, which self-action, which task requirements); it does not
/// launch anything, use a microphone or call a provider. Gates: dev 100 %; held-out may defer to the assistant
/// (counted as "deferred", not success) but a WRONG target is never allowed in either set.
/// </summary>
public sealed class AcceptanceScenarioTests
{
    private static string ScenarioFile()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "tests", "acceptance", "scenarios.jsonl"))) return Path.Combine(d.FullName, "tests", "acceptance", "scenarios.jsonl");
        throw new FileNotFoundException("tests/acceptance/scenarios.jsonl");
    }

    /// <summary>The builtin apps as WindowsAppCatalog builds them, plus discovered apps (Start menu, a desktop
    /// shortcut, a user-added portable app) — synthetic entries, no real PC.</summary>
    private sealed class Catalog : IAppCatalog
    {
        private readonly List<AppEntry> _apps = BuiltinApps.All.Select(b =>
        {
            var al = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { b.Name.ToLowerInvariant() };
            foreach (var a in b.Aliases) al.Add(a);
            return new AppEntry("builtin:" + b.Name, b.Name, b.Name == "Settings" ? "ms-settings:" : b.Exe, al.ToList(), "builtin");
        }).Concat(
        [
            new AppEntry("builtin:explorer", "File Explorer", "explorer.exe", ["file explorer", "explorer", "files"], "builtin"),
            new AppEntry("sm:chrome", "Google Chrome", "chrome.lnk", ["google chrome", "chrome"], "startmenu"),
            new AppEntry("sm:edge", "Microsoft Edge", "msedge.lnk", ["microsoft edge", "edge"], "startmenu"),
            new AppEntry("desk:netmerge", "NetMerge", "NetMerge.lnk", ["netmerge", "net merge"], "desktop"),
            new AppEntry("user:portatool", "PortaTool", "PortaTool.exe", ["portatool", "my portable tool", "portable tool"], "user"),
        ]).ToList();
        public bool IsReady => true;
        public IReadOnlyList<AppEntry> Snapshot() => _apps;
        public AppResolution Resolve(string name) => AppResolver.Resolve(_apps, name);
    }

    private enum Verdict { Pass, Deferred, Wrong }

    private static (Verdict V, string Got) Evaluate(JsonObject s, IntentRouter router)
    {
        var said = s["utterance"]!.GetValue<string>();
        var exp = s["expect"]!.AsObject();
        var kind = exp["kind"]!.GetValue<string>();
        var d = router.Route(said);
        var launched = d.Kind == RouteKind.Direct ? d.Recipes.OfType<LaunchAppRecipe>().Select(l => l.App.DisplayName).FirstOrDefault() : null;
        var self = CompanionControlTool.From(CharacterCommands.Parse(said, "Nova"))?.ToString();
        switch (kind)
        {
            case "launch":
                var app = exp["app"]!.GetValue<string>();
                return launched == app ? (Verdict.Pass, app) : launched is null ? (Verdict.Deferred, d.Kind + " " + d.Reason) : (Verdict.Wrong, launched);
            case "self":
                var act = exp["action"]!.GetValue<string>();
                return self == act ? (Verdict.Pass, act) : self is null ? (Verdict.Deferred, "none") : (Verdict.Wrong, self);
            case "none":
                return launched is null && self is null ? (Verdict.Pass, "nothing") : (Verdict.Wrong, launched ?? self!);
            case "requirements":
                var r = TaskRequirements.Extract(said);
                var errs = new List<string>();
                if (exp["formats"] is JsonArray f && !f.Select(x => x!.GetValue<string>()).SequenceEqual(r.Formats)) errs.Add("formats " + string.Join("+", r.Formats));
                if (exp["count"] is JsonValue c && c.GetValue<int>() != r.Needed) errs.Add("count " + r.Needed);
                if (exp["browser"] is JsonValue b && b.GetValue<string>() != r.Browser) errs.Add("browser " + r.Browser);
                if (exp["items"] is JsonArray it && !it.All(x => r.Items.Contains(x!.GetValue<string>(), StringComparer.OrdinalIgnoreCase))) errs.Add("items " + string.Join(",", r.Items));
                return errs.Count == 0 ? (Verdict.Pass, r.Describe()) : (Verdict.Wrong, string.Join("; ", errs));
        }
        throw new InvalidOperationException("unknown kind " + kind);
    }

    [Fact]
    public void Scenarios_meet_the_gates()
    {
        var router = new IntentRouter(new Catalog());
        var rows = File.ReadAllLines(ScenarioFile()).Where(l => l.Trim().Length > 0).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
        Assert.True(rows.Count >= 80);
        Assert.Equal(rows.Count, rows.Select(r => r["id"]!.GetValue<string>()).Distinct().Count());   // unique ids
        var results = rows.Select(r => (Row: r, Res: Evaluate(r, router))).ToList();
        foreach (var g in results.GroupBy(x => (Set: x.Row["set"]!.GetValue<string>(), Cat: x.Row["category"]!.GetValue<string>())).OrderBy(g => g.Key.Set))
            Console.WriteLine($"ACCEPT {g.Key.Set,-8} {g.Key.Cat,-42} pass {g.Count(x => x.Res.V == Verdict.Pass)}/{g.Count()}  deferred {g.Count(x => x.Res.V == Verdict.Deferred)}  wrong {g.Count(x => x.Res.V == Verdict.Wrong)}");
        foreach (var x in results.Where(x => x.Res.V != Verdict.Pass))
            Console.WriteLine($"ACCEPT  {x.Res.V} {x.Row["id"]} \"{x.Row["utterance"]}\" -> {x.Res.Got}");
        Assert.DoesNotContain(results, x => x.Res.V == Verdict.Wrong);                                         // never a wrong target
        Assert.DoesNotContain(results, x => x.Row["set"]!.GetValue<string>() == "dev" && x.Res.V != Verdict.Pass); // dev: all pass
    }
}
