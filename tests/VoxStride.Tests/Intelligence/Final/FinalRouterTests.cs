using VoxStride.Core.Routing;
using VoxStride.Tests.Intelligence.U11B;
using Xunit;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>
/// Final router generalization (desire/need constructions for reads and launches only, "get X open" frames, Urdu-script
/// app names by transliteration against the catalog). The fresh holdout (holdout-final.tsv) was committed with its hash
/// (SEALED-final.sha256) before any router change and is scored here; precision first: no wrong local action anywhere.
/// </summary>
public sealed class FinalRouterTests
{
    [Fact]
    public void Fresh_final_holdout_is_sealed_and_reported()
    {
        var sealedHash = File.ReadAllText(RouterLanguageEval.SetPath("SEALED-final.sha256")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        Assert.Equal(sealedHash, RouterLanguageEval.Sha256("holdout-final.tsv"));
        var (v, s) = RouterLanguageEval.Run("holdout-final.tsv", catalog: new FinalEvalCatalog());
        RouterLanguageEval.Write("holdout-final", s, v, includeMisses: true);
        var pos = v.Where(x => x.Sample.Expected != "defer").ToList();
        var def = v.Where(x => x.Sample.Expected == "defer").ToList();
        Console.WriteLine($"U12F-ROUTER-HOLDOUT {RouterLanguageEval.Line(s)} | positives {pos.Count(x => x.Exact)}/{pos.Count}, must-defer {def.Count(x => x.Exact)}/{def.Count}");
        foreach (var g in v.GroupBy(x => x.Sample.Lang))
            Console.WriteLine($"U12F-ROUTER-LANG-{g.Key.ToUpperInvariant()} holdout-final.tsv: positives {g.Count(x => x.Sample.Expected != "defer" && x.Exact)}/{g.Count(x => x.Sample.Expected != "defer")}, must-defer {g.Count(x => x.Sample.Expected == "defer" && x.Exact)}/{g.Count(x => x.Sample.Expected == "defer")}");
        if (Environment.GetEnvironmentVariable("FINAL_SHOW_HOLDOUT_MISSES") == "1")
            foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U12F-ROUTER-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got}: {m.Sample.Text}");
        Assert.True(v.Count >= 120, "fresh holdout has fewer than 120 phrasings");
        Assert.True(s["wrongActions"]!.GetValue<int>() == 0, "wrong local actions: " + string.Join("; ", v.Where(x => x.WrongAction).Select(x => x.Sample.Text + " -> " + x.Got)));
    }

    [Fact]
    public void Final_dev_set_routes_without_wrong_actions()
    {
        var (v, s) = RouterLanguageEval.Run("dev-final.tsv", catalog: new FinalEvalCatalog());
        RouterLanguageEval.Write("dev-final", s, v, includeMisses: true);
        Console.WriteLine("U12F-ROUTER-DEV " + RouterLanguageEval.Line(s));
        foreach (var m in v.Where(x => !x.Exact)) Console.WriteLine($"U12F-DEV-MISS [{m.Sample.Lang}] expected {m.Sample.Expected} got {m.Got} ({m.Reason}): {m.Sample.Text}");
        Assert.Equal(0, (int)s["wrongActions"]!);
        Assert.All(v, x => Assert.True(x.Exact, $"{x.Sample.Text} expected {x.Sample.Expected} got {x.Got}"));
    }

    [Theory]
    [InlineData("negative-u11b.tsv")]
    [InlineData("dev-u11b.tsv")]
    [InlineData("dev-u11d.tsv")]
    [InlineData("holdout-u11b.tsv")]
    [InlineData("holdout-u11c.tsv")]
    [InlineData("holdout-u11d.tsv")]
    [InlineData("crosscheck-u11a.tsv")]
    public void Earlier_sets_with_the_larger_catalog_have_no_wrong_actions(string file)
    {
        // The larger catalog must not turn any earlier phrasing into a wrong action (more apps = more room for a bad match).
        var (v, s) = RouterLanguageEval.Run(file, catalog: new FinalEvalCatalog());
        Console.WriteLine("U12F-CATALOG-RERUN " + RouterLanguageEval.Line(s));
        Assert.Equal(0, (int)s["wrongActions"]!);
    }

    [Theory]
    [InlineData("I want to delete my temp files")]
    [InlineData("i'd like to organize the desktop")]
    [InlineData("mujhe downloads tarteeb deni hai")]
    [InlineData("temp files saaf karni hain")]
    [InlineData("I need to undo that")]
    [InlineData("let me clear the temporary files")]
    [InlineData("مجھے ڈاؤن لوڈز ترتیب دینے ہیں")]
    public void A_wish_for_a_change_never_runs_locally(string text)
    {
        var d = new IntentRouter(new FinalEvalCatalog()).Route(text);
        Assert.True(d.Kind != RouteKind.Direct, text + " routed locally: " + string.Join(";", d.Recipes.Select(RouterLanguageEval.Describe)));
    }

    [Theory]
    [InlineData("my sister wants to use excel")]
    [InlineData("mere bhai ko excel chahiye")]
    [InlineData("kya mujhe excel chahiye")]
    [InlineData("excel chahiye tha")]
    [InlineData("I wanted to use excel")]
    [InlineData("I need excel to be closed")]
    [InlineData("I don't need excel")]
    [InlineData("I need excel or word")]
    [InlineData("I need help")]
    [InlineData("I need space on C")]
    [InlineData("I need to delete chrome")]
    [InlineData("I need zoom uninstalled")]
    [InlineData("mujhe teams band karna hai")]
    [InlineData("مجھے ٹیمز بند کرنی ہے")]
    [InlineData("word mein report likhni hai")]
    [InlineData("excel mein kaam karna hai aur temp files delete karo")]
    [InlineData("I need you to close zoom")]
    [InlineData("get excel")]
    public void Desire_only_launches_the_speakers_own_plain_request(string text)
    {
        var d = new IntentRouter(new FinalEvalCatalog()).Route(text);
        Assert.True(d.Kind != RouteKind.Direct, text + " routed locally: " + string.Join(";", d.Recipes.Select(RouterLanguageEval.Describe)));
    }

    [Theory]
    [InlineData("ٹیلیگرام", "Telegram")]
    [InlineData("پاور پوائنٹ", "PowerPoint")]
    [InlineData("فائر فاکس", "Firefox")]
    [InlineData("ٹیمز", "Microsoft Teams")]
    [InlineData("اسٹیم", "Steam")]
    [InlineData("وی ایل سی", "VLC media player")]
    [InlineData("فوٹو شاپ", "Photoshop")]
    [InlineData("ورڈ پیڈ", "WordPad")]
    [InlineData("ون نوٹ", "OneNote")]      // two words with the same consonant at the join (n + n): not one sound
    public void Urdu_script_app_names_resolve_by_transliteration(string urdu, string app)
    {
        var hit = AppNameTransliteration.Resolve(new FinalEvalCatalog(), urdu.Split(' '));
        Assert.NotNull(hit);
        Assert.Equal(app, hit!.DisplayName);
    }

    [Theory]
    [InlineData("انسٹاگرام")]     // not installed
    [InlineData("سم")]            // "SIM": a short word that must not become Zoom (z ≠ s)
    [InlineData("سلیک")]          // Slack: not installed
    [InlineData("کتاب")]          // an ordinary word
    public void Urdu_words_that_name_no_installed_app_stay_unresolved(string urdu) =>
        Assert.Null(AppNameTransliteration.Resolve(new FinalEvalCatalog(), urdu.Split(' ')));

    [Fact]
    public void Two_apps_that_sound_alike_defer_instead_of_guessing()
    {
        var cat = new ListCatalog(
            new("a", "Teams", "a.exe", ["teams"], "test"),
            new("b", "Teems", "b.exe", ["teems"], "test"));
        Assert.Null(AppNameTransliteration.Resolve(cat, ["ٹیمز"]));
        Assert.True(new IntentRouter(cat).Route("ٹیمز کھولو").Kind != RouteKind.Direct);
    }

    private sealed class ListCatalog(params VoxStride.Core.Tools.AppEntry[] apps) : VoxStride.Core.Tools.IAppCatalog
    {
        public bool IsReady => true;
        public IReadOnlyList<VoxStride.Core.Tools.AppEntry> Snapshot() => apps;
        public VoxStride.Core.Tools.AppResolution Resolve(string name)
        {
            var m = apps.Where(a => a.Aliases.Contains(name)).ToList();
            return new(m.Count == 1 ? m[0] : null, m);
        }
    }
}
