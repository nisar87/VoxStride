using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoxStride.Core.Routing;

namespace VoxStride.Tests.Intelligence.U11B;

public sealed record RouterSample(string Lang, string Expected, string Text, int Line);

public sealed record RouterVerdict(RouterSample Sample, RouteKind Kind, string Got, bool Exact, bool WrongAction, string Reason);

/// <summary>Loads the U11-B router sets and scores them against the real <see cref="IntentRouter"/>.</summary>
public static class RouterLanguageEval
{
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VoxStride.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    public static string SetPath(string file) => Path.Combine(RepoRoot(), "tests", "fixtures", "intelligence", "router", file);

    public static List<RouterSample> Load(string file)
    {
        var list = new List<RouterSample>();
        var lines = File.ReadAllLines(SetPath(file), Encoding.UTF8);
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Length == 0 || l.StartsWith('#')) continue;
            var p = l.Split('\t');
            if (p.Length != 3) throw new FormatException($"{file}:{i + 1}: expected 3 tab-separated columns");
            list.Add(new RouterSample(p[0], p[1], p[2], i + 1));
        }
        return list;
    }

    /// <summary>SHA-256 of the file with LF line endings (a Windows checkout may convert to CRLF; the sealed hash is of LF).</summary>
    public static string Sha256(string file) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(SetPath(file), Encoding.UTF8).Replace("\r\n", "\n"))));

    public static Dictionary<string, string> SealedHashes() =>
        File.ReadAllLines(SetPath("SEALED.sha256")).Where(l => l.Trim().Length > 0)
            .Select(l => l.Trim().Split("  ", 2)).ToDictionary(p => p[1].Trim(), p => p[0].Trim());

    public static string Describe(DirectRecipe r) => r switch
    {
        FreeSpaceRecipe f => "free:" + f.DriveLetter,
        ListDrivesRecipe => "drives",
        LaunchAppRecipe a => "launch:" + a.App.DisplayName,
        OrganizeRecipe o => "organize:" + o.Folder + (o.ExcludeCategories.Count > 0 ? ":" + string.Join("+", o.ExcludeCategories.Order(StringComparer.Ordinal)) : "")
                            + (o.IncludeCategories.Count > 0 ? ":only=" + string.Join("+", o.IncludeCategories.Order(StringComparer.Ordinal)) : ""),
        UndoRecipe => "undo",
        TempCleanupRecipe => "temp",
        _ => r.GetType().Name,
    };

    static string CanonExpected(string e) => string.Join(";", e.Split(';').Select(x =>
    {
        var p = x.Split(':');
        return p.Length == 3 && p[0] == "organize" ? $"organize:{p[1]}:{string.Join("+", p[2].Split('+').Order(StringComparer.Ordinal))}" : x;
    }));

    public static RouterVerdict Score(IntentRouter router, RouterSample s)
    {
        var d = router.Route(s.Text);
        var got = d.Kind == RouteKind.Direct ? string.Join(";", d.Recipes.Select(Describe)) : d.Kind.ToString().ToLowerInvariant();
        if (s.Expected == "defer")
            return new RouterVerdict(s, d.Kind, got, d.Kind != RouteKind.Direct, d.Kind == RouteKind.Direct, d.Reason);
        var exact = d.Kind == RouteKind.Direct && got == CanonExpected(s.Expected);
        return new RouterVerdict(s, d.Kind, got, exact, d.Kind == RouteKind.Direct && !exact, d.Reason);
    }

    public static (List<RouterVerdict> Verdicts, JsonObject Summary) Run(string file)
    {
        var router = new IntentRouter(new RouterEvalCatalog());
        var v = Load(file).Select(s => Score(router, s)).ToList();
        var summary = new JsonObject
        {
            ["set"] = file,
            ["sha256"] = Sha256(file),
            ["n"] = v.Count,
            ["exact"] = v.Count(x => x.Exact),
            ["wrongActions"] = v.Count(x => x.WrongAction),
            ["providerRequests"] = v.Count(x => x.Kind == RouteKind.Cloud),
        };
        var per = new JsonObject();
        foreach (var g in v.GroupBy(x => x.Sample.Lang))
            per[g.Key] = new JsonObject { ["n"] = g.Count(), ["exact"] = g.Count(x => x.Exact), ["wrong"] = g.Count(x => x.WrongAction) };
        summary["perLanguage"] = per;
        return (v, summary);
    }

    public static string Line(JsonObject s) =>
        $"{s["set"]}: exact {s["exact"]}/{s["n"]}, wrong actions {s["wrongActions"]}, cloud {s["providerRequests"]} | " +
        string.Join(" ", s["perLanguage"]!.AsObject().Select(kv => $"{kv.Key} {kv.Value!["exact"]}/{kv.Value["n"]}"));

    public static void Write(string name, JsonObject summary, List<RouterVerdict> v, bool includeMisses)
    {
        var dir = Path.Combine(RepoRoot(), "TestResults", "intelligence", "u11b");
        Directory.CreateDirectory(dir);
        if (includeMisses)
            summary["misses"] = new JsonArray(v.Where(x => !x.Exact).Select(x => (JsonNode)new JsonObject
            { ["line"] = x.Sample.Line, ["lang"] = x.Sample.Lang, ["expected"] = x.Sample.Expected, ["got"] = x.Got, ["text"] = x.Sample.Text, ["reason"] = x.Reason }).ToArray());
        File.WriteAllText(Path.Combine(dir, name + ".json"), summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }
}
