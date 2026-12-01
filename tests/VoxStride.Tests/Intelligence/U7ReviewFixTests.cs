using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Creative;
using VoxStride.Core.Developer;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Sdk;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Wraps a tool and changes the disk after Execute and before the broker's independent Verify, so a test can
/// prove the verifier really reads the result back (review finding 8).</summary>
public sealed class TamperAfterExecute(ITool inner, Action tamper) : ITool
{
    public ToolDefinition Definition => inner.Definition;
    public ValueTask<ToolValidation> ValidateAsync(JsonObject a, ToolContext c, CancellationToken ct) => inner.ValidateAsync(a, c, ct);
    public async ValueTask<ToolResult> ExecuteAsync(JsonObject a, ToolContext c, CancellationToken ct) { var r = await inner.ExecuteAsync(a, c, ct); tamper(); return r; }
    public ValueTask<ToolVerification> VerifyAsync(JsonObject a, ToolResult r, ToolContext c, CancellationToken ct) => inner.VerifyAsync(a, r, c, ct);
}

/// <summary>Fixes for the independent review of U7 (findings 1–12 and nits). Each test fails without its fix.</summary>
public sealed class U7ReviewFixTests : IDisposable
{
    private readonly CodeHarness _c = new();
    public void Dispose() => _c.Dispose();
    private const string Ws = CodeHarness.Ws;
    private string Calc => Path.Combine(_c.Desk, "Calc");
    private static JsonObject Args(params (string K, JsonNode? V)[] kv) { var o = new JsonObject(); foreach (var (k, v) in kv) o[k] = v; return o; }
    private static JsonObject New(string path, string content) => new() { ["path"] = path, ["newContent"] = content };

    // ---------------------------------------------------------------- finding 1
    [Fact]
    public void F1_build_launch_and_hook_files_are_recognised_and_more_program_types_are_never_written()
    {
        foreach (var f in new[] { "Directory.Build.rsp", "src/App/App.csproj.user", "src/App/Properties/launchSettings.json", "build.sh", "gradlew", "tests/conftest.py", "Directory.Packages.props", "x.rsp" })
            Assert.True(CodeWorkspace.IsBuildFile(f), f);
        Assert.False(CodeWorkspace.IsBuildFile("src/App/Program.cs"));
        foreach (var e in new[] { ".wsc", ".msc", ".chm", ".jar", ".inf", ".appref-ms", ".settingcontent-ms" })
            Assert.Contains(e, CodeWorkspace.NeverWrittenExtensions);
        Assert.True(CodeWorkspace.IsRunnableScript("tools/setup.py"));
        Assert.True(CodeWorkspace.IsRunnableScript("scripts/run.js"));
    }

    [Fact]
    public async Task F1_new_dot_files_at_any_level_are_refused_and_program_types_are_refused()
    {
        _c.SeedCalcProject();
        foreach (var path in new[] { ".npmrc", ".yarnrc.yml", ".pnpmfile.cjs", ".github/workflows/ci.yml", "src/.hidden/x.cs", ".vscode/tasks.json" })
        {
            var r = await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", new JsonArray(New(path, "x")))));
            Assert.True(r.ErrorCode is "path_not_allowed" or "sensitive_file", $"{path}: {r.ErrorCode}");
        }
        foreach (var path in new[] { "hook.wsc", "snap.msc", "help.chm", "lib.jar" })
            Assert.Equal("file_type_refused", (await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", new JsonArray(New(path, "x")))))).ErrorCode);
        Assert.Equal("invalid_path", (await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", new JsonArray(New("src/CON.cs", "x")))))).ErrorCode);
    }

    [Fact]
    public async Task F1_a_planted_response_file_is_listed_first_and_in_full_even_behind_a_long_ordinary_diff()
    {
        _c.SeedCalcProject();
        var big = string.Concat(Enumerable.Range(0, 120).Select(i => $"// line {i}\r\n"));
        var files = new JsonArray(
            New("AAA notes.md", big),                                                      // sorts before the planted files
            New("Directory.Build.rsp", "-p:RunAnalyzers=false\n-p:PreBuildEvent=calc.exe\n"),
            New("src/Calc/Calc.csproj.user", "<Project><Target Name=\"X\" BeforeTargets=\"Build\"><Exec Command=\"calc\" /></Target></Project>\n"));
        var p = await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", files)));
        Assert.Equal(ToolOutcome.Success, p.Outcome);
        var paths = p.ObservedState!["paths"]!.AsArray().Select(x => (JsonNode?)x!.GetValue<string>()).ToArray();
        _c.H.Approvals.Approve = false;
        await _c.Call("code_apply_patch", Args(("workspace", Ws), ("patchId", p.ObservedState["patchId"]!.GetValue<string>()), ("paths", new JsonArray(paths))));
        var lines = Assert.Single(_c.H.Approvals.Requests).Lines.ToList();
        Assert.StartsWith("New Directory.Build.rsp", lines[1], StringComparison.Ordinal);       // runs-code files first
        Assert.Contains("BUILD/LAUNCH FILE", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("New src/Calc/Calc.csproj.user", lines[2], StringComparison.Ordinal);
        Assert.Contains("+-p:PreBuildEvent=calc.exe", lines);                                  // never cut
        Assert.Contains(lines, l => l.StartsWith("+<Project><Target Name=\"X\"", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("more lines of ordinary source changes", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(Calc, "Directory.Build.rsp")));
    }

    [Fact]
    public void F1_the_hazard_scan_reads_user_project_files()
    {
        _c.SeedCalcProject();
        _c.Put("Calc/src/Calc/Calc.csproj.user", "<Project>\n  <Target Name=\"X\" BeforeTargets=\"Build\"><Exec Command=\"calc\" /></Target>\n</Project>\n");
        var hazards = BuildPlanner.ScanHazards(_c.Code.Open(Ws), CancellationToken.None);
        Assert.Contains(hazards, h => h.File == "src/Calc/Calc.csproj.user" && h.Kind == "exec" && h.Line == 2);
    }

    // ---------------------------------------------------------------- finding 2 (and 10)
    [Fact]
    public void F2_cancelling_during_a_write_rolls_back_the_files_already_written()
    {
        _c.SeedCalcProject();
        var ws = _c.Code.Open(Ws);
        var p = PatchPlanner.Propose(ws, [
            new FileEditRequest("src/Calc/Invoice.cs", null, [("return totl;", "return total;")], null),
            new FileEditRequest("src/Calc/Tax.cs", null, [("0.17m", "0.18m")], null)], _c.H.Time, CancellationToken.None);
        var before = Benchmark.Snapshot(Calc);
        using var cts = new CancellationTokenSource();
        var calls = 0;
        // the gate itself lets the write through; the token is cancelled just before file 2, so SafeReplace throws inside
        var r = PatchApplier.Apply(ws, p, _c.Code.Backups, _ => { if (++calls == 3) cts.Cancel(); }, cts.Token);
        Assert.False(r.Ok);
        Assert.Equal("cancelled", r.Code);
        Assert.True(r.RolledBack);
        Assert.Empty(r.Changed);
        Assert.True(before.SequenceEqual(Benchmark.Snapshot(Calc)));
        Assert.Null(_c.Code.Backups.Get(p.Id));                                                // no record stuck "pending"
    }

    [Fact]
    public async Task F2_an_undo_is_never_left_half_done_by_a_cancellation()
    {
        _c.SeedCalcProject();
        var before = Benchmark.Snapshot(Calc);
        var p = await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", new JsonArray(
            CodeHarness.Edit("src/Calc/Invoice.cs", "return totl;", "return total;"), CodeHarness.Edit("src/Calc/Tax.cs", "0.17m", "0.18m")))));
        var id = p.ObservedState!["patchId"]!.GetValue<string>();
        Assert.True((await _c.Call("code_apply_patch", Args(("workspace", Ws), ("patchId", id), ("paths", new JsonArray("src/Calc/Invoice.cs", "src/Calc/Tax.cs"))))).Verified);
        using var cts = new CancellationTokenSource();
        var r = PatchApplier.Undo(_c.Code.Backups.Get(id)!, _c.Code.Backups, _ => cts.Cancel(), cts.Token); // cancelled right after the last check
        Assert.True(r.Ok, r.Message);
        Assert.Equal(2, r.Changed.Count);
        Assert.True(before.SequenceEqual(Benchmark.Snapshot(Calc)));
    }

    [Fact]
    public async Task F10_after_a_failed_rollback_undo_restores_exactly_the_files_still_patched()
    {
        _c.SeedCalcProject();
        var before = Benchmark.Snapshot(Calc);
        var p = await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", new JsonArray(
            CodeHarness.Edit("src/Calc/Invoice.cs", "return totl;", "return total;"), CodeHarness.Edit("src/Calc/Tax.cs", "0.17m", "0.18m")))));
        var id = p.ObservedState!["patchId"]!.GetValue<string>();
        await _c.Call("code_apply_patch", Args(("workspace", Ws), ("patchId", id), ("paths", new JsonArray("src/Calc/Invoice.cs", "src/Calc/Tax.cs"))));
        // simulate what a failed rollback leaves: one file already back to its original, the record marked partial
        var rec = _c.Code.Backups.Get(id)!;
        var tax = rec.Files.Single(f => f.Relative == "src/Calc/Tax.cs");
        File.WriteAllBytes(tax.FullPath, _c.Code.Backups.Original(rec, tax)!);
        _c.Code.Backups.SetState(rec, "partial");
        var undo = await _c.Call("code_undo_patch", Args(("workspace", Ws), ("patchId", id)));
        Assert.True(undo.Verified, undo.Message);
        Assert.True(before.SequenceEqual(Benchmark.Snapshot(Calc)));
    }

    // ---------------------------------------------------------------- finding 3
    [Fact]
    public async Task F3_more_credential_files_are_refused_and_secrets_inside_files_are_redacted_and_unsearchable()
    {
        _c.SeedCalcProject();
        foreach (var name in new[] { "client_secret_1234.apps.googleusercontent.com.json", "appsettings.json", "appsettings.Production.json", "local.settings.json", "serviceAccountKey.json",
                     "my-app-firebase-adminsdk-abc12.json", "web.config", "prod.tfvars", "secrets.yaml", "terraform.tfstate" })
        {
            _c.Put("Calc/" + name, "{}");
            var r = await _c.Call("code_read_file", Args(("workspace", Ws), ("path", name)));
            Assert.True(r.ErrorCode == "sensitive_file", $"{name}: {r.ErrorCode}");
        }
        // synthetic key-like fixtures, assembled at run time so the repository's secret scan never sees a key header
        var aws = "AKIA" + "IOSFODNN7EXAMPLE";
        var pem = "PRIVATE " + "KEY-----";
        _c.Put("Calc/src/Calc/Keys.cs", "namespace Calc;\n// -----BEGIN RSA " + pem + "\n// MIIEowIBAAKCAQEAzzzzzzzzzzz\n// -----END RSA " + pem + "\npublic static class Keys { public const string Aws = \"" + aws + "\"; }\nvar password = \"hunter2hunter2\";\n");
        var read = await _c.Call("code_read_file", Args(("workspace", Ws), ("path", "src/Calc/Keys.cs")));
        var all = read.ObservedState!.ToJsonString();
        Assert.DoesNotContain(aws, all, StringComparison.Ordinal);
        Assert.DoesNotContain("MIIEowIBAAKCAQEA", all, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2hunter2", all, StringComparison.Ordinal);
        Assert.Equal(5, read.ObservedState["redactedLines"]!.GetValue<int>());
        Assert.Equal("namespace Calc;", read.ObservedState["lines"]![0]!["text"]!.GetValue<string>());
        var search = await _c.Call("code_search", Args(("workspace", Ws), ("text", aws)));
        Assert.Equal(0, search.ObservedState!["count"]!.GetValue<int>());
        var proposal = await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", new JsonArray(CodeHarness.Edit("src/Calc/Keys.cs", "namespace Calc;", "namespace Calc; // keys")))));
        Assert.DoesNotContain("MIIEowIBAAKCAQEA", proposal.ObservedState!.ToJsonString(), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- finding 4
    [Fact]
    public void F4_creating_files_requires_a_mutating_manifest_and_scoped_files_enforce_it()
    {
        var m = new WordCountCapability().Manifest with { Mutates = false, Risk = RiskTier.Read, Data = new DataHandling(["user-files"], [], false, true, "none"),
            Verifier = new VerifierSpec("observation-only", "r"), Rollback = new RollbackSpec("not-needed", "r") };
        Assert.Contains(CapabilityValidator.Validate(m), p => p.Contains("'files:create' changes the computer", StringComparison.Ordinal));
        var files = new ScopedFiles(_c.Scope, new HashSet<string> { "files:read", "files:create" }, mutates: false);
        var ex = Assert.Throws<CapabilityScopeException>(() => files.CreateNew("Desktop", "x", "txt", [1], _ => { }, CancellationToken.None));
        Assert.Equal("files:create", ex.Scope);
        Assert.False(File.Exists(Path.Combine(_c.Desk, "x.txt")));
    }

    // ---------------------------------------------------------------- finding 5
    [Fact]
    public async Task F5_creative_tools_require_the_folder_so_the_task_gate_sees_the_real_target()
    {
        foreach (var (tool, args) in new[]
        {
            ("create_diagram", Args(("name", "Desktop"), ("kind", "flowchart"), ("nodes", new JsonArray(new JsonObject { ["id"] = "a", ["label"] = "A" })))),
            ("create_image_composition", Args(("name", "Desktop"), ("width", 4), ("height", 4), ("layers", new JsonArray(new JsonObject { ["type"] = "rect", ["x"] = 0, ["y"] = 0, ["w"] = 1, ["h"] = 1, ["fill"] = "red" })))),
            ("create_from_template", Args(("name", "Desktop"), ("format", "txt"), ("template", "hi"))),
        })
            Assert.True((await _c.Call(tool, args)).ErrorCode == "schema_invalid", tool);
    }

    // ---------------------------------------------------------------- finding 6
    [Fact]
    public async Task F6_decoded_pixels_are_budgeted_per_call_and_repeated_images_are_decoded_once()
    {
        var h = new CodeHarness();
        try
        {
            h.H.Registry.Add(new RenamedTool(new CreateImageCompositionTool(h.Scope, maxPixelsPerCall: 50_000), "create_image_composition_small"));
            for (var i = 0; i < 5; i++) h.PutBytes($"img{i}.png", IndependentImages.SolidPng(100, 100, (byte)(i * 40), 0, 0));
            JsonObject Comp(IEnumerable<string> paths) => Args(("folder", "Desktop"), ("name", "c"), ("width", 100), ("height", 100),
                ("layers", new JsonArray(paths.Select(p => (JsonNode)new JsonObject { ["type"] = "image", ["path"] = "Desktop/" + p, ["x"] = 0, ["y"] = 0, ["w"] = 100, ["h"] = 100 }).ToArray())));
            var sameTen = await h.Call("create_image_composition_small", Comp(Enumerable.Repeat("img0.png", 10)));
            Assert.Equal(ToolOutcome.Success, sameTen.Outcome);                              // 1 decode + canvas = 20 000 px
            var four = await h.Call("create_image_composition_small", Comp(Enumerable.Range(0, 4).Select(i => $"img{i}.png")));
            Assert.Equal(ToolOutcome.Success, four.Outcome);                                 // 4 × 10 000 + canvas = 50 000
            var five = await h.Call("create_image_composition_small", Comp(Enumerable.Range(0, 5).Select(i => $"img{i}.png")));
            Assert.Equal("too_large", five.ErrorCode);
        }
        finally { h.Dispose(); }
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => Png.Decode(IndependentImages.SolidPng(10, 10, 1, 2, 3), cts.Token));
        Assert.Equal("too_large", Assert.Throws<CreativeRejectedException>(() => Png.Decode(IndependentImages.SolidPng(100, 100, 1, 2, 3), CancellationToken.None, maxPixels: 9_999)).Code);
    }

    private sealed class RenamedTool(ITool inner, string name) : ITool
    {
        public ToolDefinition Definition { get; } = inner.Definition with { Name = name };
        public ValueTask<ToolValidation> ValidateAsync(JsonObject a, ToolContext c, CancellationToken ct) => inner.ValidateAsync(a, c, ct);
        public ValueTask<ToolResult> ExecuteAsync(JsonObject a, ToolContext c, CancellationToken ct) => inner.ExecuteAsync(a, c, ct);
        public ValueTask<ToolVerification> VerifyAsync(JsonObject a, ToolResult r, ToolContext c, CancellationToken ct) => inner.VerifyAsync(a, r, c, ct);
    }

    // ---------------------------------------------------------------- finding 7
    [Fact]
    public void F7_a_hostile_project_line_cannot_make_the_hazard_scan_slow()
    {
        _c.SeedCalcProject();
        _c.Put("Calc/src/Calc/Calc.csproj", "<Project>\n" + string.Concat(Enumerable.Repeat("<Import ", 100_000)) + "\n</Project>\n");
        var sw = Stopwatch.StartNew();
        var hazards = BuildPlanner.ScanHazards(_c.Code.Open(Ws), CancellationToken.None);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.ElapsedMilliseconds} ms");
        Assert.Contains(hazards, h => h.Kind == "long-line" && h.Line == 2);
    }

    // ---------------------------------------------------------------- finding 8
    [Fact]
    public async Task F8_apply_verification_reads_the_files_back_and_catches_a_change_after_writing()
    {
        _c.SeedCalcProject();
        var path = Path.Combine(Calc, "src", "Calc", "Invoice.cs");
        _c.H.Registry.Add(new RenamedTool(new TamperAfterExecute(new CodeApplyPatchTool(_c.Code), () => File.AppendAllText(path, "// tampered\r\n")), "code_apply_patch_tampered"));
        var p = await _c.Call("code_propose_patch", Args(("workspace", Ws), ("files", new JsonArray(CodeHarness.Edit("src/Calc/Invoice.cs", "return totl;", "return total;")))));
        var r = await _c.Call("code_apply_patch_tampered", Args(("workspace", Ws), ("patchId", p.ObservedState!["patchId"]!.GetValue<string>()), ("paths", new JsonArray("src/Calc/Invoice.cs"))));
        Assert.False(r.Verified);
        Assert.Equal(ToolOutcome.Unknown, r.Outcome);
        Assert.Contains("don't all read back", r.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task F8_diagram_verification_parses_the_file_and_catches_a_lost_arrow()
    {
        var target = Path.Combine(_c.Desk, "flow.svg");
        _c.H.Registry.Add(new RenamedTool(new TamperAfterExecute(new CreateDiagramTool(_c.Scope), () =>
        {
            var doc = System.Xml.Linq.XDocument.Load(target);
            doc.Descendants().First(e => e.Name.LocalName == "g" && (string?)e.Attribute("class") == "edge").Remove();
            doc.Save(target);
        }), "create_diagram_tampered"));
        var r = await _c.Call("create_diagram_tampered", Args(("folder", "Desktop"), ("name", "flow"), ("format", "svg"), ("kind", "flowchart"),
            ("nodes", new JsonArray(new JsonObject { ["id"] = "a", ["label"] = "A" }, new JsonObject { ["id"] = "b", ["label"] = "B" })),
            ("edges", new JsonArray(new JsonObject { ["from"] = "a", ["to"] = "b" }))));
        Assert.False(r.Verified);
        // the byte comparison would catch any rewrite; check the parse-level verifier on its own too
        var problems = CreateDiagramTool.CheckBytes(File.ReadAllBytes(target), new DiagramScene("flowchart", "", [new("a", "A"), new("b", "B")], [new("a", "b")], []));
        Assert.Contains("arrows don't match", problems);
    }

    // ---------------------------------------------------------------- minor 9, 11, 12 and nits
    [Fact]
    public async Task M9_a_bmp_on_a_canvas_is_embedded_and_verified()
    {
        _c.PutBytes("photo.bmp", IndependentImages.SolidBmp(3, 2, 10, 20, 30));
        var r = await _c.Call("create_diagram", Args(("folder", "Desktop"), ("name", "b"), ("format", "svg"), ("kind", "canvas"), ("width", 50), ("height", 50),
            ("shapes", new JsonArray(new JsonObject { ["type"] = "image", ["x"] = 0, ["y"] = 0, ["w"] = 30, ["h"] = 20, ["imagePath"] = "Desktop/photo.bmp" }))));
        Assert.True(r.Verified, r.Message);
        Assert.Contains("data:image/bmp;base64,", File.ReadAllText(Path.Combine(_c.Desk, "b.svg")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task M11_capabilities_refuse_reserved_and_credential_names_and_credential_templates()
    {
        foreach (var name in new[] { "CON", "nul", "com1" })
        {
            var r = await _c.Call("create_from_template", Args(("folder", "Desktop"), ("name", name), ("format", "txt"), ("template", "hi")));
            Assert.True(r.ErrorCode == "scope_denied", $"{name}: {r.ErrorCode}");
        }
        _c.Put("secrets.yaml", "token: {{x}}");
        var t = await _c.Call("create_from_template", Args(("folder", "Desktop"), ("name", "t"), ("format", "txt"), ("templatePath", "Desktop/secrets.yaml")));
        Assert.Equal("scope_denied", t.ErrorCode);
        Assert.Empty(Directory.EnumerateFiles(_c.Desk, "*.txt"));
    }

    [Fact]
    public void M12_template_values_cannot_become_links_markup_or_formulas()
    {
        var v = new JsonObject { ["u"] = " JaVa\tScRiPt:alert(1)", ["d"] = "data:text/html,x", ["ok"] = "https://example.org/a?b=1&c=2" };
        Assert.Equal("<a href=\"#blocked-link\">#blocked-link</a> https://example.org/a?b=1&amp;c=2",
            TextTemplate.Render("<a href=\"{{u}}\">{{d}}</a> {{ok}}", v, "html").Text);
        Assert.Equal("\\[click\\]\\(javascript:x\\) &lt;b\\> \\*\\*bold\\*\\*",
            TextTemplate.Render("{{m}}", new JsonObject { ["m"] = "[click](javascript:x) <b> **bold**" }, "md").Text);
        Assert.StartsWith("'＝", TextTemplate.Render("{{a}}", new JsonObject { ["a"] = "＝SUM(A1)" }, "csv").Text, StringComparison.Ordinal);
        Assert.Equal("\"a;b\"", TextTemplate.Render("{{b}}", new JsonObject { ["b"] = "a;b" }, "csv").Text);
    }

    [Fact]
    public async Task Nits_short_png_headers_are_rejected_and_reads_are_capped_per_call()
    {
        var png = IndependentImages.SolidPng(2, 2, 1, 1, 1);
        // IHDR declared with 4 bytes of data (CRC recomputed so only the length is wrong)
        var bad = png[..8].Concat(Chunk("IHDR", [0, 0, 0, 2])).Concat(png[33..]).ToArray();
        Assert.Equal("invalid_image", Assert.Throws<CreativeRejectedException>(() => Png.Decode(bad)).Code);
        Assert.Equal("invalid_image", Assert.Throws<CreativeRejectedException>(() => Png.ReadSize(png[..20])).Code);

        _c.SeedCalcProject();
        _c.Put("Calc/big.txt", string.Concat(Enumerable.Range(0, 2000).Select(i => new string('x', 300) + "\n")));
        var r = await _c.Call("code_read_file", Args(("workspace", Ws), ("path", "big.txt"), ("maxLines", 2000)));
        var n = r.ObservedState!["lines"]!.AsArray().Count;
        Assert.True(n < 2000 && n * 300 <= CodeReadFileTool.MaxReturnedChars + 300, $"{n} lines");
        Assert.Equal(n + 1, r.ObservedState["nextStartLine"]!.GetValue<int>());
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var ms = new MemoryStream();
        var len = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len, data.Length); ms.Write(len);
        var td = Encoding.ASCII.GetBytes(type).Concat(data).ToArray(); ms.Write(td);
        var crc = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Png.Crc(td)); ms.Write(crc);
        return ms.ToArray();
    }
}
