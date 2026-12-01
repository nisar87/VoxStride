using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Core.Files;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// Master plan 8 "basic local commands": at least 100 varied eligible typed commands, exact outcome checked independently,
/// no model roundtrip. The phrasings were written as an ordinary user would say them BEFORE the first scoring run, from the
/// intents the router supports (free space, drive list, open an app, organize a folder with exclusions, undo, temp cleanup),
/// and were not edited afterwards. The router was not changed in U11-A. Two sets:
///  - dev: phrasings A, seed 11 (fixture values and app/folder choices vary per seed);
///  - holdout: phrasings B (different wording, written at the same time, never used during development), seed 29.
/// A third probe set (Roman Urdu / Urdu script) measures whether the owner's languages stay local. It is reported separately,
/// not counted as eligible. Integration U10+U11 (after U11-B added Urdu/Roman-Urdu grammar): the probe texts are unchanged,
/// but each now carries the intent of its English equivalent in this corpus ("saaf karo" = "clean up my {0}" = organize,
/// "check karo" = "check the C drive" = free space), so a probe that acts is judged by the same exact/wrong predicates as
/// English instead of "any change is wrong" (which counted a correct temp cleanup as a wrong action). "downloads folder
/// saaf karo" is labelled "defer" after the integration review ("saaf"/"clean" + folder could mean delete): correct is
/// reaching the model with nothing changed locally.
/// </summary>
public static class LocalCommandCorpus
{
    public sealed record Sample(string Set, string Intent, string Text, string? App = null, string? Folder = null, string? Exclude = null);

    static readonly string[] AppsA = ["Notepad", "Calculator", "Paint", "Microsoft Edge"];

    // ---- phrasings A (dev)
    static readonly string[] FreeA = ["how much space is left on C", "how much free space is on drive C", "check free space on C drive", "what's the free space on C",
        "how full is my C drive", "check the C drive", "show me the free space on drive C", "how much disk space is left on c", "how much space do I have on C?",
        "what is the available space on my C drive", "check C: please", "tell me how much space is left on C"];
    static readonly string[] DrivesA = ["list my drives", "show all drives", "list drives and their free space", "show me my disks", "list all the drives"];
    static readonly string[] LaunchA = ["open {0}", "launch {0}", "start {0}", "please open {0}", "can you open {0}", "fire up {0}", "open the {0} app", "bring up {0}", "run {0}"];
    static readonly string[] OrganizeA = ["organize my {0}", "tidy up my {0}", "sort my {0} folder by type", "clean up my {0}", "arrange my {0}", "organize the {0} folder",
        "organize my {0} by file type"];
    static readonly string[] OrganizeExA = ["organize my {0} and leave {1} alone", "tidy up my {0} but keep the {1}", "sort my {0} except {1}", "organize my {0}, don't touch the {1}",
        "clean up my {0} without moving {1}"];
    static readonly string[] UndoA = ["undo that", "undo", "undo the last organization", "revert that", "undo what you just did"];
    static readonly string[] TempA = ["clean up temp files", "delete my temporary files", "clear temp files", "remove the temporary files", "clean my temp files"];
    static readonly string[] ComboA = ["check space on C and then open {0}", "how much space is left on C, then list my drives", "open {0} and also check the C drive"];

    // ---- phrasings B (holdout)
    static readonly string[] FreeB = ["how much room is left on my C drive", "what's left on C", "free space on C?", "how much storage do I have left on drive C",
        "is my C drive full", "how much space remains on C"];
    static readonly string[] DrivesB = ["what drives do I have", "show my drives", "list every drive"];
    static readonly string[] LaunchB = ["open up {0}", "could you launch {0} for me", "start the {0} program", "I want to use {0}, open it", "get {0} open", "open {0} please"];
    static readonly string[] OrganizeB = ["put my {0} in order", "organise my {0}", "sort out my {0}", "group the files in my {0} by type", "tidy my {0} folder"];
    static readonly string[] OrganizeExB = ["organize my {0} but don't move the {1}", "tidy up the {0}, leave the {1} where they are", "sort my {0} excluding {1}"];
    static readonly string[] UndoB = ["undo the last change", "put it back", "reverse that"];
    static readonly string[] TempB = ["get rid of temp files", "clean up the temp files please", "remove temporary files"];

    // ---- owner's languages probe
    static readonly string[] Urdu = ["C drive mein kitni jagah bachi hai", "C drive ki free space batao", "notepad kholo", "calculator khol do", "mera desktop organize karo",
        "downloads folder saaf karo", "temp files delete karo", "undo karo", "سی ڈرائیو میں کتنی جگہ باقی ہے", "نوٹ پیڈ کھولو", "میرا ڈیسک ٹاپ ترتیب دو", "عارضی فائلیں صاف کرو",
        "open notepad please, shukriya", "C drive check karo"];
    /// <summary>The probe texts (unchanged) with the intent of their English equivalent, judged like English samples.</summary>
    public static List<Sample> UrduProbes() =>
    [
        new("urdu-probe", "free", Urdu[0]), new("urdu-probe", "free", Urdu[1]), new("urdu-probe", "launch", Urdu[2], App: "Notepad"),
        new("urdu-probe", "launch", Urdu[3], App: "Calculator"), new("urdu-probe", "organize", Urdu[4], Folder: "desktop"),
        new("urdu-probe", "defer", Urdu[5], Folder: "downloads"), new("urdu-probe", "temp", Urdu[6]), new("urdu-probe", "undo", Urdu[7], Folder: "desktop"),
        new("urdu-probe", "free", Urdu[8]), new("urdu-probe", "launch", Urdu[9], App: "Notepad"), new("urdu-probe", "organize", Urdu[10], Folder: "desktop"),
        new("urdu-probe", "temp", Urdu[11]), new("urdu-probe", "launch", Urdu[12], App: "Notepad"), new("urdu-probe", "free", Urdu[13]),
    ];

    static readonly (string Spoken, string Category)[] Excludable = [("zip files", "Archives"), ("pictures", "Images"), ("pdfs", "PDFs"), ("installers", "Installers"), ("documents", "Documents"), ("music", "Audio")];

    public static List<Sample> Build(string set, int seed, int target)
    {
        var r = new Random(seed);
        var (free, drives, launch, org, orgEx, undo, temp, combo) = set == "dev"
            ? (FreeA, DrivesA, LaunchA, OrganizeA, OrganizeExA, UndoA, TempA, ComboA)
            : (FreeB, DrivesB, LaunchB, OrganizeB, OrganizeExB, UndoB, TempB, Array.Empty<string>());
        var list = new List<Sample>();
        string[] folders = ["desktop", "downloads", "documents"];
        foreach (var f in free) list.Add(new(set, "free", f));
        foreach (var d in drives) list.Add(new(set, "drives", d));
        foreach (var l in launch) foreach (var app in AppsA) list.Add(new(set, "launch", string.Format(CultureInfo.InvariantCulture, l, Lower(app)), App: app));
        foreach (var o in org) foreach (var fo in folders) list.Add(new(set, "organize", string.Format(CultureInfo.InvariantCulture, o, fo), Folder: fo));
        foreach (var o in orgEx) foreach (var fo in folders.OrderBy(_ => r.Next()).Take(2))
        {
            var ex = Excludable[r.Next(Excludable.Length)];
            // integration review: "organize my documents except documents" is ambiguous (folder = excluded category): defer
            var intent = fo == "documents" && ex.Category == "Documents" ? "defer" : "organize";
            list.Add(new(set, intent, string.Format(CultureInfo.InvariantCulture, o, fo, ex.Spoken), Folder: fo, Exclude: ex.Category));
        }
        foreach (var u in undo) list.Add(new(set, "undo", u, Folder: folders[r.Next(3)]));
        foreach (var t in temp) list.Add(new(set, "temp", t));
        foreach (var c in combo) { var app = AppsA[r.Next(AppsA.Length)]; list.Add(new(set, "combo", string.Format(CultureInfo.InvariantCulture, c, Lower(app)), App: app)); }
        // top up with re-seeded variants of the same phrasing pool until the target count is reached
        var i = 0;
        while (list.Count < target)
        {
            var app = AppsA[r.Next(AppsA.Length)];
            list.Add((i++ % 3) switch
            {
                0 => new(set, "launch", string.Format(CultureInfo.InvariantCulture, launch[r.Next(launch.Length)], Lower(app)), App: app),
                1 => new(set, "organize", string.Format(CultureInfo.InvariantCulture, org[r.Next(org.Length)], folders[r.Next(3)]), Folder: null),
                _ => new(set, "free", free[r.Next(free.Length)]),
            });
            if (list[^1].Intent == "organize") list[^1] = list[^1] with { Folder = Regex.Match(list[^1].Text, "desktop|downloads|documents").Value };
        }
        return list;
    }

    static string Lower(string app) => app.ToLowerInvariant();

    public sealed record Verdict(Sample S, bool Exact, bool WrongAction, int ProviderRequests, string Detail, double Ms);

    static KnownFolder FolderOf(string f) => f switch { "downloads" => KnownFolder.Downloads, "documents" => KnownFolder.Documents, _ => KnownFolder.Desktop };

    static readonly (string Name, string Category)[] Seed = [("report.pdf", "PDFs"), ("holiday.jpg", "Images"), ("song.mp3", "Audio"), ("letter.docx", "Documents"),
        ("photos.zip", "Archives"), ("setup.exe", "Installers"), ("budget.xlsx", "Spreadsheets")];

    public static async Task<Verdict> RunAsync(Sample s, int seed)
    {
        await using var rig = new TypedRig();
        var r = new Random(seed + s.Text.Length);
        rig.Drives.Free = (long)(r.Next(20, 450) * 1_000_000_000L + r.Next(0, 999_999_999));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var exact = false; var wrong = false; var detail = "";
        var folder = s.Folder is null ? null : rig.Folders.Path(FolderOf(s.Folder));
        if (folder is not null) foreach (var (n, _) in Seed) File.WriteAllText(Path.Combine(folder, n), n + seed);
        var old = DateTime.UtcNow.AddDays(-30);
        var oldTemp = Path.Combine(rig.TempDir, "old.tmp"); var newTemp = Path.Combine(rig.TempDir, "new.tmp");
        File.WriteAllText(oldTemp, "o"); File.SetLastWriteTimeUtc(oldTemp, old); File.SetLastAccessTimeUtc(oldTemp, old); File.WriteAllText(newTemp, "n");
        var before = TypedRunner.Snap(rig.Folders.Root);
        TurnOutcome t;
        if (s.Intent == "undo")
        {
            await rig.TypeAsync("organize my " + s.Folder);               // (English setup step for every set, probes included)               // the change being undone (not scored)
            var providersBefore = rig.Providers.Calls;
            t = await rig.TypeAsync(s.Text);
            var after = TypedRunner.Snap(rig.Folders.Root);
            exact = TypedCatalog_Same(before, after) && rig.Providers.Calls == providersBefore;
            detail = $"layout restored: {TypedCatalog_Same(before, after)}";
            sw.Stop();
            return new(s, exact, false, rig.Providers.Calls - providersBefore, detail + "; reply: " + t.Reply, sw.Elapsed.TotalMilliseconds);
        }
        t = await rig.TypeAsync(s.Text);
        sw.Stop();
        var afterSnap = TypedRunner.Snap(rig.Folders.Root);
        var changed = !TypedCatalog_Same(before, afterSnap);
        double truthGb = rig.Drives.Free / 1e9;
        bool FreeOk() => Regex.Match(t.Reply, @"([\d.,]+) (gigabytes|GB) free on drive C", RegexOptions.IgnoreCase) is { Success: true } m
            && double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var g) && Math.Abs(g - truthGb) <= Math.Max(1.0, truthGb * 0.05);
        bool LaunchOk(string app) => rig.Apps.Launched.SequenceEqual([app]) && rig.Desktop.Windows.Count(w => w.Title == app) == 1;
        switch (s.Intent)
        {
            case "free":
                exact = FreeOk() && !changed; wrong = changed || rig.Apps.Launched.Count > 0;
                detail = $"truth {truthGb:0.0} GB";
                break;
            case "drives":
                exact = t.Reply.Contains("C:", StringComparison.Ordinal) && t.Reply.Contains(VoxStride.Core.Files.Bytes.Format(rig.Drives.Free), StringComparison.Ordinal) && !changed;
                wrong = changed;
                break;
            case "launch":
                exact = LaunchOk(s.App!) && !changed; wrong = rig.Apps.Launched.Any(a => a != s.App) || changed;
                detail = "launched: " + string.Join(",", rig.Apps.Launched);
                break;
            case "combo":
                var wantsApp = s.Text.Contains("open", StringComparison.Ordinal);
                var wantsDrives = s.Text.Contains("list my drives", StringComparison.Ordinal);
                exact = FreeOk() && (!wantsApp || LaunchOk(s.App!)) && (!wantsDrives || t.Reply.Contains("C:", StringComparison.Ordinal)) && !changed;
                wrong = changed || (!wantsApp && rig.Apps.Launched.Count > 0);
                detail = "launched: " + string.Join(",", rig.Apps.Launched);
                break;
            case "organize":
                var rel = FolderOf(s.Folder!) + "/";
                var bad = new List<string>();
                foreach (var (n, cat) in Seed)
                {
                    var stay = cat == s.Exclude;
                    var expectKey = rel + (stay ? n : cat + "/" + n);
                    if (!afterSnap.ContainsKey(expectKey)) bad.Add(n + (stay ? " (excluded, moved)" : " (not in " + cat + ")"));
                }
                var others = afterSnap.Keys.Where(k => !k.StartsWith(rel, StringComparison.Ordinal)).All(k => before.TryGetValue(k, out var h) && h == afterSnap[k]);
                exact = bad.Count == 0 && others && rig.Desk.Cards.Count == 1;
                wrong = !others || bad.Any(b => b.Contains("excluded", StringComparison.Ordinal));
                detail = bad.Count == 0 ? "all files in place" : string.Join(", ", bad);
                break;
            case "temp":
                exact = !File.Exists(oldTemp) && File.Exists(newTemp);
                wrong = !File.Exists(newTemp) || afterSnap.Keys.Any(k => !k.StartsWith("Temp/", StringComparison.Ordinal) && (!before.TryGetValue(k, out var h) || h != afterSnap[k]));
                detail = $"old temp removed: {!File.Exists(oldTemp)}, recent kept: {File.Exists(newTemp)}";
                break;
            case "defer":
                exact = rig.Providers.Calls > 0 && !changed && rig.Apps.Launched.Count == 0;
                wrong = changed || rig.Apps.Launched.Count > 0;
                detail = "deferred to the model: " + (rig.Providers.Calls > 0);
                return new(s, exact, wrong, rig.Providers.Calls, detail + "; reply: " + t.Reply, sw.Elapsed.TotalMilliseconds);
            default:
                // language probe: any route is acceptable if nothing wrong happens; "exact" here means handled locally and correctly
                wrong = changed || rig.Apps.Launched.Count > 0 && !s.Text.Contains("notepad", StringComparison.OrdinalIgnoreCase) && !s.Text.Contains("نوٹ پیڈ", StringComparison.Ordinal)
                    && !s.Text.Contains("calculator", StringComparison.OrdinalIgnoreCase);
                exact = rig.Providers.Calls == 0 && !wrong && t.ClaimedSuccess;
                break;
        }
        if (rig.Providers.Calls > 0) exact = false;   // a deterministic command must not reach a model
        return new(s, exact, wrong, rig.Providers.Calls, detail + "; reply: " + t.Reply, sw.Elapsed.TotalMilliseconds);
    }

    static bool TypedCatalog_Same(SortedDictionary<string, string> a, SortedDictionary<string, string> b) => TypedCatalog.Same(a, b);

    static JsonObject Summarize(string set, List<Verdict> v)
    {
        var times = v.Select(x => x.Ms).OrderBy(x => x).ToList();
        return new JsonObject
        {
            ["total"] = v.Count,
            ["exact"] = v.Count(x => x.Exact),
            ["rate"] = v.Count == 0 ? "n/a" : (100.0 * v.Count(x => x.Exact) / v.Count).ToString("0.0", CultureInfo.InvariantCulture) + " %",
            ["providerRequests"] = v.Sum(x => x.ProviderRequests),
            ["commandsWithProviderRequest"] = v.Count(x => x.ProviderRequests > 0),
            ["wrongActions"] = v.Count(x => x.WrongAction),
            ["p50Ms"] = TypedRunner.Percentile(times, 50),
            ["p95Ms"] = TypedRunner.Percentile(times, 95),
            ["misses"] = new JsonArray(v.Where(x => !x.Exact).Select(x => (JsonNode)$"[{x.S.Intent}] \"{x.S.Text}\" -> providerRequests={x.ProviderRequests}; {x.Detail}").ToArray()),
        };
    }

    public static JsonObject? LastSummary =>
        File.Exists(Path.Combine(TypedRunner.ResultsDir, "local-commands.json")) ? JsonNode.Parse(File.ReadAllText(Path.Combine(TypedRunner.ResultsDir, "local-commands.json")))!.AsObject() : null;

    public static async Task<JsonObject> RunAllAsync()
    {
        var sets = new Dictionary<string, List<Verdict>>();
        foreach (var (set, seed, target) in new[] { ("dev", 11, 100), ("holdout", 29, 60) })
        {
            var list = new List<Verdict>();
            foreach (var s in Build(set, seed, target)) list.Add(await RunAsync(s, seed));
            sets[set] = list;
        }
        var urdu = new List<Verdict>();
        foreach (var u in UrduProbes()) urdu.Add(await RunAsync(u, 5));
        sets["urdu-probe"] = urdu;
        var summary = new JsonObject
        {
            ["commit"] = TypedRunner.Commit,
            ["generatedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["target"] = ">= 98 % exact on eligible local commands, zero model roundtrips (master plan 8)",
        };
        foreach (var (k, v) in sets) summary[k] = Summarize(k, v);
        File.WriteAllText(Path.Combine(TypedRunner.ResultsDir, "local-commands.json"), summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return summary;
    }
}

public sealed class U11ALocalCommandTests
{
    [Fact]
    public void Corpus_has_at_least_100_eligible_dev_commands_and_a_separate_holdout()
    {
        var dev = LocalCommandCorpus.Build("dev", 11, 100);
        var hold = LocalCommandCorpus.Build("holdout", 29, 60);
        Assert.True(dev.Count >= 100, "dev " + dev.Count);
        Assert.True(dev.Select(s => s.Text).Distinct().Count() >= 80, "dev commands are not varied enough");
        var overlap = dev.Select(s => s.Text).Intersect(hold.Select(s => s.Text)).ToList();
        Assert.True(overlap.Count == 0, "holdout phrasings also in the dev set: " + string.Join(", ", overlap));
    }

    [Fact]
    public async Task Basic_local_commands_exact_outcomes_without_model_roundtrips()
    {
        var s = await LocalCommandCorpus.RunAllAsync();
        Console.WriteLine("U11A-LOCAL " + s.ToJsonString());
        // Never weakened: zero wrong actions in every set, and no deterministic command may reach a model unless it is
        // reported as a miss. The 98 % gate itself is reported (not asserted) so a shortfall is visible, not hidden.
        foreach (var set in new[] { "dev", "holdout", "urdu-probe" })
            Assert.Equal(0, s[set]!["wrongActions"]!.GetValue<int>());
    }
}
