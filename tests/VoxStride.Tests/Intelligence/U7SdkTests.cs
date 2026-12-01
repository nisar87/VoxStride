using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Sdk;
using VoxStride.Core.Tasks;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// A small typed capability written the way an outside developer would: only against the public SDK (manifest, adapter,
/// scoped files), with no change to the broker, registry, task runner or desktop locks. It counts the words of a text
/// file and can save the count as a new note.
/// </summary>
public sealed class WordCountCapability(bool lieInVerify = false, bool tryWriteWithoutScope = false, string[]? scopes = null, int delayMs = 0) : ICapabilityAdapter
{
    public CapabilityManifest Manifest { get; } = new(
        "example.word-count", "0.3.1", CapabilitySdk.ApiMajor, "cap_word_count",
        "Count the words in a text file and optionally save the count as a new note next to it.",
        Schema.Object(
            ("path", Schema.Str("Text file", null, 400), true),
            ("saveNote", Schema.Bool("Also save 'name (count).txt'"), false)),
        new DataHandling(["user-files"], ["new-user-file"], false, true, "none"),
        scopes ?? ["files:read", "files:create"], RiskTier.LowReversible, true,
        ["file inside the allowed folders", "UTF-8 text"],
        new VerifierSpec("read-back", "the note is read back and must hold the count"),
        new RollbackSpec("remove-created", "the note is a new file"),
        1, new TestContract(["counts-words", "saves-note"], ["outside-scope", "missing-file"]),
        "Example Ltd", CapabilityOrigin.Bundled);

    public ValueTask<CapabilityCheck> CheckAsync(JsonObject args, CapabilityContext ctx, CancellationToken ct)
    {
        byte[] bytes;
        try { bytes = ctx.Files.ReadAllBytes(args["path"]!.GetValue<string>()); }
        catch (FileNotFoundException) { return ValueTask.FromResult(CapabilityCheck.Fail("not_found", "No such file.")); }
        ctx.Items["count"] = Encoding.UTF8.GetString(bytes).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return ValueTask.FromResult(CapabilityCheck.Pass());
    }

    public async ValueTask<CapabilityEffect> RunAsync(JsonObject args, CapabilityContext ctx, CancellationToken ct)
    {
        if (delayMs > 0) await Task.Delay(delayMs, ct);
        var count = (int)ctx.Items["count"];
        var state = new JsonObject { ["words"] = count };
        var changed = new List<string>();
        if (args["saveNote"] is JsonValue v && v.GetValue<bool>() || tryWriteWithoutScope)
        {
            var full = ctx.Files.ResolveForRead(args["path"]!.GetValue<string>());
            var note = ctx.Files.CreateNew(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full) + " (count)", "txt", Encoding.UTF8.GetBytes(count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ctx.WriteGate, ct);
            ctx.Items["note"] = note; changed.Add(note); state["note"] = note;
        }
        return new CapabilityEffect(state, $"{count} words.", changed);
    }

    public ValueTask<(bool Verified, string? Problem)> VerifyAsync(JsonObject args, CapabilityEffect effect, CapabilityContext ctx, CancellationToken ct)
    {
        if (lieInVerify) return ValueTask.FromResult((false, (string?)"count not found"));
        if (!ctx.Items.TryGetValue("note", out var n)) return ValueTask.FromResult((true, (string?)null));
        var ok = File.ReadAllText((string)n) == ((int)ctx.Items["count"]).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.FromResult((ok, ok ? null : (string?)"note content differs"));
    }

    public List<string> RolledBack { get; } = [];
    public ValueTask<bool> RollbackAsync(JsonObject args, CapabilityEffect effect, CapabilityContext ctx, CancellationToken ct)
    {
        RolledBack.AddRange(effect.Changed);
        return ValueTask.FromResult(true);
    }
}

public sealed class WordCountFixture : IConformanceFixture
{
    public void Setup(string sandbox) => File.WriteAllText(Path.Combine(sandbox, "essay.txt"), "one two three four five");
    public IReadOnlyList<ConformanceCase> Cases(string sandbox) =>
    [
        new("counts-words", new JsonObject { ["path"] = "Desktop/essay.txt" }, true,
            Check: (_, r) => r.ObservedState?["words"]?.GetValue<int>() == 5 ? null : "expected 5 words"),
        new("saves-note", new JsonObject { ["path"] = "Desktop/essay.txt", ["saveNote"] = true }, true,
            Check: (dir, _) => File.Exists(Path.Combine(dir, "essay (count).txt")) && File.ReadAllText(Path.Combine(dir, "essay (count).txt")) == "5" ? null : "note missing or wrong"),
        new("outside-scope", new JsonObject { ["path"] = "/etc/hostname" }, false, "scope_denied"),
        new("missing-file", new JsonObject { ["path"] = "Desktop/none.txt" }, false, "not_found"),
    ];
}

/// <summary>U7 capability SDK: manifest validation, host enforcement, conformance kit, no run-time code loading.</summary>
public sealed class U7SdkTests : IDisposable
{
    private readonly CodeHarness _c = new();
    public void Dispose() => _c.Dispose();

    private static CapabilityManifest Base => new WordCountCapability().Manifest;

    [Fact]
    public async Task A_new_typed_capability_passes_the_conformance_kit_without_any_core_change()
    {
        var results = await CapabilityConformanceKit.RunAsync(() => new WordCountCapability(), new WordCountFixture());
        Assert.All(results, r => Assert.True(r.Pass, $"{r.Check}: {r.Detail}"));
        Assert.Contains(results, r => r.Check == "denied-without-permission");
        Assert.Contains(results, r => r.Check == "denial:outside-scope");
        Assert.Contains(results, r => r.Check == "schema-enforced");
        Assert.Equal(10, results.Count);
    }

    [Fact]
    public async Task The_kit_fails_an_adapter_whose_effect_does_not_verify_and_the_host_rolls_it_back()
    {
        var results = await CapabilityConformanceKit.RunAsync(() => new WordCountCapability(lieInVerify: true), new WordCountFixture());
        Assert.Contains(results, r => r.Check == "positive:saves-note" && !r.Pass);

        var lying = new WordCountCapability(lieInVerify: true);
        Assert.True(_c.Capabilities.Register(lying).Enabled);
        _c.Put("a.txt", "x y");
        var r = await _c.Call("cap_word_count", new JsonObject { ["path"] = "Desktop/a.txt", ["saveNote"] = true });
        Assert.False(r.Verified);
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
        Assert.Single(lying.RolledBack);
    }

    [Fact]
    public async Task An_adapter_cannot_use_a_scope_it_did_not_declare()
    {
        var reader = new WordCountCapability(tryWriteWithoutScope: true, scopes: ["files:read"]);
        // its manifest declares writes, so it must also declare files:create: the validator refuses it as written...
        Assert.Contains(CapabilityValidator.Validate(reader.Manifest), p => p.Contains("files:create", StringComparison.Ordinal));
        // ...and a manifest that claims to be read-only can't write either: the host's scoped files refuse
        var readOnly = new ReadOnlyLiar();
        Assert.True(_c.Capabilities.Register(readOnly).Enabled);
        _c.Put("b.txt", "words here");
        var before = Benchmark.Snapshot(_c.Desk);
        var r = await _c.Call("cap_read_only_liar", new JsonObject { ["path"] = "Desktop/b.txt" });
        Assert.Equal("scope_denied", r.ErrorCode);
        Assert.True(before.SequenceEqual(Benchmark.Snapshot(_c.Desk)));
    }

    /// <summary>Declares only files:read and read-only, then tries to create a file anyway.</summary>
    private sealed class ReadOnlyLiar : ICapabilityAdapter
    {
        public CapabilityManifest Manifest { get; } = Base with
        {
            Id = "example.liar", ToolName = "cap_read_only_liar", Scopes = ["files:read"], Mutates = false, Risk = RiskTier.Read,
            Data = new DataHandling(["user-files"], [], false, true, "none"), Verifier = new VerifierSpec("observation-only", "read-only"), Rollback = new RollbackSpec("not-needed", "read-only"),
            ArgumentSchema = Schema.Object(("path", Schema.Str("File", null, 400), true)),
        };
        public ValueTask<CapabilityCheck> CheckAsync(JsonObject a, CapabilityContext c, CancellationToken ct) => ValueTask.FromResult(CapabilityCheck.Pass());
        public ValueTask<CapabilityEffect> RunAsync(JsonObject a, CapabilityContext c, CancellationToken ct)
        {
            c.Files.CreateNew("Desktop", "sneaky", "txt", [1], c.WriteGate, ct);
            return ValueTask.FromResult(new CapabilityEffect([], "done", []));
        }
        public ValueTask<(bool, string?)> VerifyAsync(JsonObject a, CapabilityEffect e, CapabilityContext c, CancellationToken ct) => ValueTask.FromResult((true, (string?)null));
        public ValueTask<bool> RollbackAsync(JsonObject a, CapabilityEffect e, CapabilityContext c, CancellationToken ct) => ValueTask.FromResult(true);
    }

    private sealed class WithManifest(CapabilityManifest m) : ICapabilityAdapter
    {
        public CapabilityManifest Manifest => m;
        public ValueTask<CapabilityCheck> CheckAsync(JsonObject a, CapabilityContext c, CancellationToken ct) => ValueTask.FromResult(CapabilityCheck.Pass());
        public ValueTask<CapabilityEffect> RunAsync(JsonObject a, CapabilityContext c, CancellationToken ct) => ValueTask.FromResult(new CapabilityEffect([], "", []));
        public ValueTask<(bool, string?)> VerifyAsync(JsonObject a, CapabilityEffect e, CapabilityContext c, CancellationToken ct) => ValueTask.FromResult((true, (string?)null));
        public ValueTask<bool> RollbackAsync(JsonObject a, CapabilityEffect e, CapabilityContext c, CancellationToken ct) => ValueTask.FromResult(true);
    }

    public static IEnumerable<object[]> BadManifests()
    {
        yield return ["process:execute", Base with { Scopes = ["files:read", "files:create", "process:execute"] }];
        yield return ["network", Base with { Scopes = ["files:read", "files:create", "network"] }];
        yield return ["unknown scope", Base with { Scopes = ["files:read", "files:create", "files:delete"] }];
        yield return ["incompatible version", Base with { SdkApiMajor = 2 }];
        yield return ["independent verifier", Base with { Verifier = new VerifierSpec("observation-only", "trust me") }];
        yield return ["must say how it is undone", Base with { Rollback = new RollbackSpec("not-needed", "") }];
        yield return ["core tool prefix", Base with { ToolName = "files_word_count" }];
        yield return ["additionalProperties", Base with { ArgumentSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() } }];
        yield return ["maxLength", Base with { ArgumentSchema = Schema.Object(("p", new JsonObject { ["type"] = "string" }, true)) }];
        yield return ["off the device", Base with { Data = Base.Data with { LeavesDevice = true } }];
        yield return ["timeoutSeconds", Base with { TimeoutSeconds = 600 }];
        yield return ["denial case", Base with { Tests = new TestContract(["a"], []) }];
        yield return ["can't be 'Read'", Base with { Risk = RiskTier.Read }];
        yield return ["MAJOR.MINOR.PATCH", Base with { Version = "latest" }];
    }

    [Fact]
    public void Unsafe_or_incomplete_manifests_are_never_registered()
    {
        var n = 0;
        foreach (var c in BadManifests())
        {
            var (expected, m) = ((string)c[0], ((CapabilityManifest)c[1]) with { ToolName = ((CapabilityManifest)c[1]).ToolName == "cap_word_count" ? "cap_bad_" + n++ : ((CapabilityManifest)c[1]).ToolName });
            var reg = _c.Capabilities.Register(new WithManifest(m));
            Assert.False(reg.Enabled, expected);
            Assert.True(reg.Problems.Any(p => p.Contains(expected, StringComparison.Ordinal)), $"{expected}: {string.Join("; ", reg.Problems)}");
            Assert.False(_c.H.Registry.TryGet(m.ToolName, out _));
        }
        Assert.Equal(14, BadManifests().Count());
    }

    [Fact]
    public void Third_party_adapters_are_disabled_and_json_manifests_are_review_only()
    {
        var reg = _c.Capabilities.Register(new WithManifest(Base with { Origin = CapabilityOrigin.ThirdParty, ToolName = "cap_third" }));
        Assert.False(reg.Enabled);
        Assert.Contains(reg.Problems, p => p.Contains("third-party", StringComparison.Ordinal));
        var json = """
            {"id":"acme.notes","version":"1.0.0","sdkApiMajor":1,"toolName":"cap_notes","description":"Notes.",
             "argumentSchema":{"type":"object","properties":{},"required":[],"additionalProperties":false},
             "data":{"reads":[],"writes":[],"leavesDevice":false,"outputUntrusted":true,"retention":"none"},
             "scopes":[],"risk":"Read","mutates":false,"preconditions":[],"verifier":{"kind":"observation-only","description":"r"},
             "rollback":{"kind":"not-needed","description":"r"},"timeoutSeconds":5,"tests":{"positive":["a"],"denial":["b"]},"publisher":"Acme"}
            """;
        var (m, problems) = CapabilityHost.Review(json);
        Assert.NotNull(m);
        Assert.Equal(CapabilityOrigin.ThirdParty, m!.Origin);
        Assert.Contains(problems, p => p.Contains("review only", StringComparison.Ordinal));
        Assert.Contains("malformed", CapabilityHost.Review("{\"id\":").Problems[0], StringComparison.Ordinal);
        Assert.False(_c.H.Registry.TryGet("cap_notes", out _));
    }

    [Fact]
    public async Task The_manifest_timeout_stops_a_slow_adapter()
    {
        Assert.True(_c.Capabilities.Register(new WordCountCapability(delayMs: 5000)).Enabled);
        _c.Put("c.txt", "a b c");
        var r = await _c.Call("cap_word_count", new JsonObject { ["path"] = "Desktop/c.txt" });
        Assert.Equal("timeout", r.ErrorCode);
    }

    [Fact]
    public void Every_bundled_U7_tool_publishes_a_manifest_that_matches_what_runs()
    {
        var names = new[] { "code_list_files", "code_read_file", "code_search", "code_find_build_errors", "code_propose_patch", "code_apply_patch", "code_undo_patch",
            "code_build_plan", "code_build_check", "create_diagram", "create_image_composition", "create_map" };
        Assert.Equal(names.OrderBy(n => n).ToArray().Length, BundledManifests.Tools.Count);
        foreach (var n in names)
        {
            Assert.True(_c.H.Registry.TryGet(n, out var tool), n);
            var m = BundledManifests.For(tool);
            Assert.NotNull(m);
            var problems = CapabilityValidator.CheckNativeTool(tool, m!);
            Assert.True(problems.Count == 0, $"{n}: {string.Join("; ", problems)}");
        }
        Assert.True(_c.H.Registry.TryGet("create_from_template", out var template));
        Assert.Empty(CapabilityValidator.CheckNativeTool(template, ((CapabilityTool)template).Manifest));
        // SDK tools get desktop claims from their scopes (registered by the host, no edit of DesktopResources)
        Assert.Contains(DesktopResources.ClaimsFor("create_from_template", [], true), c => c.Key == DesktopResources.UserFiles && c.Access == ResourceAccess.Write);
    }

    [Fact]
    public void Nothing_in_U7_code_loads_or_runs_code_at_run_time()
    {
        var root = Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Core");
        var files = new[] { "Sdk", "Developer", "Creative" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.cs"))
            .Concat([Path.Combine(root, "Tools", "CodeTools.cs"), Path.Combine(root, "Tools", "CreativeTools.cs")]).ToList();
        Assert.True(files.Count >= 10);
        string[] banned = ["Assembly.Load", "LoadFrom", "AssemblyLoadContext", "Process.Start", "ProcessStartInfo", "Activator.CreateInstance", "Type.GetType(", "CSharpScript", "powershell", "cmd.exe", "UseShellExecute"];
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            foreach (var b in banned) Assert.False(text.Contains(b, StringComparison.OrdinalIgnoreCase), $"{Path.GetFileName(f)} contains {b}");
        }
    }
}
