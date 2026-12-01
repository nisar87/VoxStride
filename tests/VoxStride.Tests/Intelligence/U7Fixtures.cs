using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Developer;
using VoxStride.Core.Sdk;
using VoxStride.Core.Tools;

namespace VoxStride.Tests.Intelligence;

/// <summary>A pretend sandbox for tests: reports full isolation and "builds" by reading the copy it is given (never the
/// original), returning scripted compiler output. Records every call so tests can check what ran where.</summary>
public sealed class FakeIsolatedRunner(bool isolated = true) : IIsolatedBuildRunner
{
    public bool Isolated { get; set; } = isolated;
    public List<(BuildPlan Plan, string Root, IReadOnlyList<string> Files)> Runs { get; } = [];
    /// <summary>Produces the output from the copy (e.g. a scripted compiler that looks for a known defect).</summary>
    public Func<string, (int Exit, string Output)> Build { get; set; } = _ => (0, "Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n");
    public bool WriteIntoCopy { get; set; } = true;

    public IsolationReport Probe() => Isolated
        ? new IsolationReport("test-sandbox", true, true, true, true, true, true, [])
        : new UnavailableBuildRunner().Probe();

    public Task<BuildRunOutput> RunAsync(BuildPlan plan, string disposableRoot, BuildLimits limits, CancellationToken ct)
    {
        Runs.Add((plan, disposableRoot, Directory.EnumerateFiles(disposableRoot, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(disposableRoot, f).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList()));
        if (WriteIntoCopy) { Directory.CreateDirectory(Path.Combine(disposableRoot, "obj")); File.WriteAllText(Path.Combine(disposableRoot, "obj", "out.txt"), "build output"); }
        var (exit, output) = Build(disposableRoot);
        return Task.FromResult(new BuildRunOutput(exit, output, false, false));
    }
}

/// <summary>Broker harness with the U7 tools over a temporary "Desktop" (the only allowed folder).</summary>
public sealed class CodeHarness : IDisposable
{
    public Harness H { get; } = new();
    public TempDir AppData { get; } = new();
    public FileScope Scope { get; }
    public FakeIsolatedRunner Runner { get; } = new(isolated: false);
    public CodeServices Code { get; }
    public CapabilityHost Capabilities { get; }

    public CodeHarness(CodeLimits? limits = null)
    {
        Scope = new FileScope(new FixedFolders(H.Desktop.Path));
        Code = new CodeServices(Scope, new PatchProposals(H.Time), new PatchBackups(Path.Combine(AppData.Path, "patches"), H.Time), Runner, H.Time,
            Path.Combine(AppData.Path, "sandbox"), limits);
        H.Registry.Add(new CodeListFilesTool(Code)).Add(new CodeReadFileTool(Code)).Add(new CodeSearchTool(Code)).Add(new CodeFindBuildErrorsTool(Code))
            .Add(new CodeProposePatchTool(Code)).Add(new CodeApplyPatchTool(Code)).Add(new CodeUndoPatchTool(Code)).Add(new CodeBuildPlanTool(Code)).Add(new CodeBuildCheckTool(Code))
            .Add(new CreateDiagramTool(Scope)).Add(new CreateImageCompositionTool(Scope)).Add(new CreateMapTool(Scope)).Add(new CombinePdfsTool(Scope)).Add(new SplitPdfTool(Scope));
        Capabilities = new CapabilityHost(H.Registry, Scope);
        Capabilities.Register(new TemplateCapability());
    }

    public string Desk => H.Desktop.Path;
    public string Put(string rel, string text) { var p = Path.Combine(Desk, rel.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
    public string PutBytes(string rel, byte[] b) { var p = Path.Combine(Desk, rel.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, b); return p; }
    public Task<ToolResult> Call(string tool, JsonObject args) => H.Call(H.Mint(), tool, args);
    public void Dispose() { H.Dispose(); AppData.Dispose(); }

    public const string Ws = "Desktop/Calc";

    /// <summary>A small synthetic C# solution with a known compile error (CS0103: 'totl' instead of 'total').</summary>
    public void SeedCalcProject(bool withDefect = true)
    {
        Put("Calc/Calc.sln", "Microsoft Visual Studio Solution File, Format Version 12.00\r\nProject(\"{9A19103F-16F7-4668-BE54-9A1E7A4F7556}\") = \"Calc\", \"src\\Calc\\Calc.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\r\nEndProject\r\n");
        Put("Calc/src/Calc/Calc.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup>\r\n    <TargetFramework>net10.0</TargetFramework>\r\n  </PropertyGroup>\r\n</Project>\r\n");
        Put("Calc/src/Calc/Invoice.cs",
            "namespace Calc;\r\n\r\npublic static class Invoice\r\n{\r\n    public static decimal Total(decimal[] lines)\r\n    {\r\n        decimal total = 0;\r\n        foreach (var l in lines) total += l;\r\n" +
            (withDefect ? "        return totl;\r\n" : "        return total;\r\n") + "    }\r\n}\r\n");
        Put("Calc/src/Calc/Tax.cs", "namespace Calc;\r\n\r\npublic static class Tax\r\n{\r\n    public const decimal Rate = 0.17m;\r\n    public static decimal Add(decimal net) => net * (1 + Rate);\r\n}\r\n");
        Put("Calc/README.md", "# Calc\n\nA small invoice calculator.\n");
        Put("Calc/build.log",
            "  Determining projects to restore...\r\n  All projects are up-to-date for restore.\r\n" +
            $"{Path.Combine(Desk, "Calc", "src", "Calc", "Invoice.cs")}(9,16): error CS0103: The name 'totl' does not exist in the current context [{Path.Combine(Desk, "Calc", "src", "Calc", "Calc.csproj")}]\r\n" +
            "\r\nBuild FAILED.\r\n\r\n" +
            $"{Path.Combine(Desk, "Calc", "src", "Calc", "Invoice.cs")}(9,16): error CS0103: The name 'totl' does not exist in the current context [{Path.Combine(Desk, "Calc", "src", "Calc", "Calc.csproj")}]\r\n" +
            "    0 Warning(s)\r\n    1 Error(s)\r\n");
    }

    /// <summary>The scripted "compiler" for the fake sandbox: reports CS0103 if the copy still contains the defect.</summary>
    public static (int, string) ScriptedCompiler(string copyRoot)
    {
        var file = Path.Combine(copyRoot, "src", "Calc", "Invoice.cs");
        var lines = File.ReadAllLines(file);
        var i = Array.FindIndex(lines, l => l.Contains("totl", StringComparison.Ordinal));
        return i < 0 ? (0, "Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n")
            : (1, $"{file}({i + 1},16): error CS0103: The name 'totl' does not exist in the current context [{Path.Combine(copyRoot, "src", "Calc", "Calc.csproj")}]\nBuild FAILED.\n");
    }

    public static JsonObject Edit(string path, string find, string replace, string? sha = null)
    {
        var o = new JsonObject { ["path"] = path, ["edits"] = new JsonArray(new JsonObject { ["find"] = find, ["replace"] = replace }) };
        if (sha is not null) o["expectedSha256"] = sha;
        return o;
    }

    public static string Utf8(byte[] b) => Encoding.UTF8.GetString(b);
}
