// Capability inventory (master plan U0): every ITool in VoxStride.Core, read from its own ToolDefinition, plus which
// test files exercise it and whether the desktop composition root registers it. Output is deterministic JSON.
//   dotnet run --project tools/CapabilityInventory -- <repo-root> <out.json>
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Core.Execution;
using VoxStride.Contracts;
using VoxStride.Core.Tools;

var root = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
var outPath = args.Length > 1 ? args[1] : Path.Combine(root, "docs", "intelligence", "capabilities.json");

string Read(string rel) => File.Exists(Path.Combine(root, rel)) ? File.ReadAllText(Path.Combine(root, rel)) : "";
var appHost = Read("src/VoxStride.Desktop/AppHost.cs");
// Tools built on first use: AppHost registers a DeferredToolGroups group (AddDeferred(DeferredToolGroups.XTools, ...)); the
// group's factory (DeferredToolGroups.X) constructs the tools. A tool counts as registered when AppHost registers the group
// whose factory constructs it.
var deferredSource = Read("src/VoxStride.Core/Tools/DeferredToolGroups.cs");
var deferredRegistered = new System.Text.StringBuilder();
foreach (Match g in Regex.Matches(appHost, @"AddDeferred\(DeferredToolGroups\.(\w+)Tools\s*,"))
{
    var factory = Regex.Match(deferredSource, $@"public static IReadOnlyList<ITool> {g.Groups[1].Value}s?\((?<body>.*?)\n    \}}", RegexOptions.Singleline);
    if (factory.Success) deferredRegistered.Append(factory.Groups["body"].Value).Append('\n');
}
var appRegistrations = appHost + "\n" + deferredRegistered;
var testFiles = new Dictionary<string, string>();
foreach (var dir in new[] { "tests/VoxStride.Tests", "tests/VoxStride.Tests.Windows", "tests/VoxStride.Tests.Persistence" })
{
    var d = Path.Combine(root, dir);
    if (!Directory.Exists(d)) continue;
    foreach (var f in Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
        if (!f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            testFiles[Path.GetRelativePath(root, f).Replace('\\', '/')] = File.ReadAllText(f);
}
var selfTest = Read("src/VoxStride.Desktop/CompanionSelfTest.cs") + Read("scripts/Test-Installer.ps1");

static object? Dummy(Type t) => t.IsValueType ? Activator.CreateInstance(t) : null;

var tools = new List<JsonObject>();
var Selector = new VoxStride.Core.Agent.ToolSelector();
var asm = typeof(ITool).Assembly;
foreach (var type in asm.GetTypes().Where(t => typeof(ITool).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface).OrderBy(t => t.FullName))
{
    if (type == typeof(VoxStride.Core.Sdk.CapabilityTool)) continue; // SDK capabilities: added below, one per bundled adapter
    AddTool(type, type, null);
}

// SDK capabilities (U7): every bundled ICapabilityAdapter, registered through the real CapabilityHost the way AppHost does.
foreach (var adapterType in asm.GetTypes().Where(t => typeof(VoxStride.Core.Sdk.ICapabilityAdapter).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface).OrderBy(t => t.FullName))
{
    ITool? built = null;
    try
    {
        var reg = new ToolRegistry();
        var adapter = (VoxStride.Core.Sdk.ICapabilityAdapter)Activator.CreateInstance(adapterType)!;
        var r = new VoxStride.Core.Sdk.CapabilityHost(reg, new FileScope(new InventoryFolders())).Register(adapter);
        if (r.Enabled && reg.TryGet(r.ToolName, out var t)) built = t;
    }
    catch (Exception) { built = null; }
    AddTool(typeof(VoxStride.Core.Sdk.CapabilityTool), adapterType, built);
}

void AddTool(Type type, Type sourceType, ITool? prebuilt)
{
    ToolDefinition? def = prebuilt?.Definition; string? error = null;
    foreach (var ctor in prebuilt is not null ? Enumerable.Empty<ConstructorInfo>() : type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).OrderBy(c => c.GetParameters().Length))
    {
        try { def = ((ITool)ctor.Invoke(ctor.GetParameters().Select(p => Dummy(p.ParameterType)).ToArray())).Definition; break; }
        catch (Exception ex) { error = (ex.InnerException ?? ex).GetType().Name; }
    }
    var name = def?.Name ?? "?";
    var tests = testFiles.Where(kv => kv.Value.Contains($"\"{name}\"") || Regex.IsMatch(kv.Value, $@"\b{sourceType.Name}\b"))
                         .Select(kv => kv.Key).OrderBy(x => x).ToList();
    var windowsTests = tests.Where(t => t.StartsWith("tests/VoxStride.Tests.Windows/")).ToList();
    bool overridesVerify = type.GetMethod("VerifyAsync", BindingFlags.Public | BindingFlags.Instance)?.DeclaringType is { } dv && dv != typeof(ToolBase) && dv.IsAssignableTo(typeof(ToolBase)); // inherited overrides count (e.g. ManifestMoveToolBase)
    bool overridesValidate = type.GetMethod("ValidateAsync", BindingFlags.Public | BindingFlags.Instance)?.DeclaringType is { } dl && dl != typeof(ToolBase) && dl.IsAssignableTo(typeof(ToolBase));
    var props = def?.ParametersSchema["properties"] as JsonObject;
    var status = windowsTests.Count > 0 || selfTest.Contains($"\"{name}\"") ? "verified_windows"
               : tests.Count > 0 ? "verified_fixture" : "implemented_unverified";
    tools.Add(new JsonObject
    {
        ["name"] = name,
        ["type"] = sourceType.FullName,
        ["source"] = FindSource(sourceType.Name),
        ["family"] = Family(name),
        ["risk"] = def?.Risk.ToString(),
        ["mutates"] = def?.Mutates,
        ["parameters"] = props is null ? new JsonArray() : new JsonArray(props.Select(p => (JsonNode)JsonValue.Create(p.Key)!).ToArray()),
        ["ownValidation"] = overridesValidate,
        ["separateVerifyStep"] = overridesVerify,
        ["registeredInApp"] = Regex.IsMatch(appRegistrations, $@"new (\w+\.)*{sourceType.Name}\("),
        ["tests"] = new JsonArray(tests.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
        ["status"] = def is null ? "unknown" : status,
        // U12-B final package: execution policy facts read from the product's own policy code (not from prose)
        ["selectionFamily"] = Selector.FamilyOf(name),
        ["neverInTasks"] = VoxStride.Core.Tasks.TaskRunner.NeverInTasks(name),
        ["usesElementIds"] = VoxStride.Core.Tasks.TaskRunner.UsesElementIds(name),
        ["desktopClaims"] = def is null ? new JsonArray() : new JsonArray(VoxStride.Core.Tasks.DesktopResources.ClaimsFor(name, new JsonObject(), def.Mutates).Select(c => (JsonNode)JsonValue.Create($"{c.Key}:{c.Access}")!).ToArray()),
        ["requestsApprovalInSource"] = RequestsApproval(sourceType),
        ["liveAutoApprovedMove"] = typeof(ManifestMoveToolBase).IsAssignableFrom(type) && VoxStride.Core.Live.LiveApproval.AutoInLive.Contains(ManifestMoveToolBase.Operation),
        ["description"] = def?.Description,
        ["inspectionError"] = error is not null && def is null ? error : null,
    });
}

// Does the tool's own class (or a base class in Core) ask the broker for an approval (NeedsApproval)?
bool RequestsApproval(Type t)
{
    for (var x = t; x is not null && x != typeof(object); x = x.BaseType)
    {
        var src = FindSource(x.Name);
        if (src == "?") continue;
        var text = Read(src);
        var m = Regex.Match(text, $@"class {Regex.Escape(x.Name)}\b");
        if (!m.Success) continue;
        var next = Regex.Match(text[(m.Index + m.Length)..], @"\n(public |internal |sealed |file )?(sealed |abstract )?(partial )?class \w+");
        var body = next.Success ? text.Substring(m.Index, m.Length + next.Index) : text[m.Index..];
        if (body.Contains("NeedsApproval(")) return true;
    }
    return false;
}

string FindSource(string typeName)
{
    foreach (var f in Directory.EnumerateFiles(Path.Combine(root, "src", "VoxStride.Core"), "*.cs", SearchOption.AllDirectories))
        if (Regex.IsMatch(File.ReadAllText(f), $@"class {typeName}\b")) return Path.GetRelativePath(root, f).Replace('\\', '/');
    return "?";
}

static string Family(string n) => n.Split('_')[0] switch
{
    "files" => "files", "system" => "system", "apps" or "app" => "apps", "ui" => "windows-ui", "web" => "browser",
    "browser" => "browser", "memory" => "memory", "screen" => "screen", "editor" => "apps", var x => x,
};

var doc = new JsonObject
{
    ["generatedBy"] = "tools/CapabilityInventory (reflection over VoxStride.Core ITool types)",
    ["toolCount"] = tools.Count,
    ["registeredInApp"] = tools.Count(t => t["registeredInApp"]!.GetValue<bool>()),
    ["statusLegend"] = "verified_windows: exercised by Windows integration tests or the installed-app self-test; verified_fixture: exercised by cross-platform tests with fixtures/fakes; implemented_unverified: no test references it",
    ["tools"] = new JsonArray(tools.ToArray()),
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
File.WriteAllText(outPath, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
Console.WriteLine($"{tools.Count} tools ({doc["registeredInApp"]} registered in the app) -> {outPath}");
foreach (var t in tools) Console.WriteLine($"  {t["name"],-28} {t["risk"],-14} mut={t["mutates"],-5} verify={t["separateVerifyStep"],-5} tests={((JsonArray)t["tests"]!).Count,2} {t["status"]}{(t["inspectionError"] is null ? "" : " ERR " + t["inspectionError"])}");

/// <summary>Known folders for building SDK capabilities offline (only their definitions are read).</summary>
sealed class InventoryFolders : VoxStride.Core.Files.IKnownFolders
{
    public string? Resolve(VoxStride.Core.Files.KnownFolder folder) => folder == VoxStride.Core.Files.KnownFolder.Desktop ? Path.GetTempPath() : null;
}
