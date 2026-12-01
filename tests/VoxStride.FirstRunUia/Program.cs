using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Microsoft.Win32;
using VoxStride.FirstRunUia;

// B48 first-run walkthrough of the INSTALLED app on a clean Windows CI runner, through the real UI only (UI Automation).
// Usage: VoxStride.FirstRunUia --exe <installed VoxStride.exe> --variant v01|v02|v03 --out <evidence.json>
// No product code, flag or hook is involved: the app is started exactly as a user would (no arguments); the only
// environment difference is HTTPS_PROXY/HTTP_PROXY pointing at this driver's recording proxy.

var argv = Environment.GetCommandLineArgs().Skip(1).ToList();
string Arg(string name) => argv.IndexOf(name) is var i and >= 0 && i + 1 < argv.Count ? argv[i + 1] : throw new ArgumentException("missing " + name);
var exe = Arg("--exe");
var variant = Arg("--variant");
var outPath = Arg("--out");
if (!string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.Ordinal) && Environment.GetEnvironmentVariable("VOXSTRIDE_ALLOW_MACHINE_CHANGES") != "1")
{
    Console.WriteLine("B48-UI skipped: runs only on the disposable CI runner (GITHUB_ACTIONS=true) — it installs, writes a credential and uninstalls.");
    return 0;
}

var v = variant switch
{
    // same provider per variant as the Core B48 case (v01 seed 2 = Claude, v02 seed 1 = Gemini, v03 seed 3 = OpenAI)
    "v01" => new Variant("v01", "Claude", "Claude (Anthropic)", "api.anthropic.com:443", true, "platform.claude.com", @"rejected", "online to the provider host only (tunnel), everything else refused"),
    "v02" => new Variant("v02", "Gemini", "Gemini (Google)", "generativelanguage.googleapis.com:443", false, "aistudio.google.com", @"internet|connect|firewall", "offline: the proxy refuses every connection"),
    "v03" => new Variant("v03", "OpenAI", "OpenAI", "api.openai.com:443", true, "platform.openai.com", @"rejected", "online to the provider host only (tunnel), everything else refused"),
    _ => throw new ArgumentException("variant must be v01, v02 or v03"),
};
var credTarget = "VoxStride/provider/" + v.Kind.ToLowerInvariant();
var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride");
var settingsPath = Path.Combine(dataDir, "settings.json");
// A FAKE key, assembled at run time (never a committed literal, not shaped like any real provider key).
var fakeKey = "vxs-fake-" + Guid.NewGuid().ToString("N") + "-" + Guid.NewGuid().ToString("N")[..12];

var preds = new JsonObject();
var notes = new JsonArray();
void P(string id, bool ok, string detail)
{
    preds[id] = new JsonObject { ["ok"] = ok, ["detail"] = detail };
    Console.WriteLine($"B48-UI {v.Id} {(ok ? "PASS" : "FAIL")} {id}: {detail}");
}
void Note(string s) { notes.Add(s); Console.WriteLine($"B48-UI {v.Id} note: {s}"); }

var cleanBefore = !File.Exists(settingsPath) && Vault.Read(credTarget) is null;
P("clean-install", cleanBefore, $"settings.json present: {File.Exists(settingsPath)}; credential {credTarget} present: {Vault.Read(credTarget) is not null}");

using var proxy = new RecordingProxy(v.Tunnel ? [v.ProviderHost] : []);
var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
foreach (var k in new[] { "HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY", "https_proxy", "http_proxy", "all_proxy" }) psi.Environment[k] = proxy.Url;
psi.Environment.Remove("NO_PROXY"); psi.Environment.Remove("no_proxy");
var sw = Stopwatch.StartNew();
using var app = Process.Start(psi)!;
using var watch = new DirectConnectionWatch(app.Id);
string? failure = null;
var timeline = new JsonArray();
void T(string s) { timeline.Add($"{sw.Elapsed.TotalSeconds:0.0}s {s}"); Console.WriteLine($"B48-UI {v.Id} [{sw.Elapsed.TotalSeconds:0.0}s] {s}"); }

try
{
    // ---------------------------------------------------------------- step 1: privacy, microphone, live consent
    var wiz = Uia.WaitWindow(app.Id, w => w.Current.Name == "Set up VoxStride", TimeSpan.FromSeconds(120), "setup wizard");
    T("wizard window open");
    P("wizard-opens-on-first-run", true, $"'Set up VoxStride' shown {sw.Elapsed.TotalSeconds:0.0} s after a plain start (no arguments)");
    var label = Uia.ById(wiz, "StepLabel");
    var live = Uia.ById(wiz, "LiveAudioConsentBox");
    var liveDefault = Uia.Toggle(live);
    var mic = Uia.ById(wiz, "MicConsentBox");
    var micDefault = Uia.Toggle(mic);
    Uia.SetToggle(mic, ToggleState.Off);
    P("step1-consents", Uia.Name(label) == "Step 1 of 4" && liveDefault == ToggleState.Off && Uia.Toggle(mic) == ToggleState.Off && Uia.Toggle(live) == ToggleState.Off,
        $"{Uia.Name(label)}; live-audio consent default {liveDefault} (left off); microphone consent default {micDefault}, turned off; live text: {Trunc(Uia.Name(Uia.ById(wiz, "LiveConsentText")), 120)}");
    Uia.Invoke(Uia.ById(wiz, "NextButton"));

    // ---------------------------------------------------------------- step 2: provider guide, key, test connection
    Uia.WaitText(() => Uia.Name(label), s => s == "Step 2 of 4", TimeSpan.FromSeconds(10));
    var what = Uia.Name(Uia.ById(wiz, "WhatIsKeyText"));
    P("explains-what-a-key-is", Uia.Name(label) == "Step 2 of 4" && what.Contains("API key", StringComparison.Ordinal) && what.Length > 80 && Regex.IsMatch(what, "no shared key|doesn't charge", RegexOptions.IgnoreCase),
        Trunc(what, 200));
    var box = Uia.ById(wiz, "ProviderBox");
    Uia.Expand(box);
    var item = Uia.Wait(box, e => e.Current.ControlType == ControlType.ListItem && e.Current.Name == v.Label, TimeSpan.FromSeconds(10), "provider item " + v.Label);
    Uia.Select(item);
    Uia.Collapse(box);
    T("provider chosen: " + v.Label);
    var keyPage = Uia.Wait(wiz, e => e.Current.ControlType == ControlType.Button && e.Current.Name == "Open the API key page", TimeSpan.FromSeconds(10), "API key page link");
    var links = Uia.FindAll(wiz, e => e.Current.ControlType == ControlType.Button && Uia.HelpText(e).StartsWith("Opens https://", StringComparison.Ordinal))
        .Select(e => $"{e.Current.Name} -> {Uia.HelpText(e)["Opens ".Length..].Replace(" in your browser", "", StringComparison.Ordinal)}").ToList();
    var steps = Uia.FindAll(wiz, e => Regex.IsMatch(Uia.Name(e), @"^[1-3]\. ")).Select(Uia.Name).Distinct().ToList();
    P("provider-guide-official-links", Uia.HelpText(keyPage).Contains("https://" + v.KeyDomain, StringComparison.Ordinal) && links.Count >= 3 && links.Count(l => l.Contains("https://" + v.KeyDomain, StringComparison.Ordinal)) >= 3 && steps.Count >= 3,
        $"key page: {Uia.HelpText(keyPage)}; links: {string.Join(" | ", links)}; steps shown: {steps.Count} (not clicked: no browser opened)");
    var expander = Uia.Wait(wiz, e => e.Current.Name.StartsWith("How your key is kept", StringComparison.Ordinal) && e.Current.ControlType != ControlType.Text, TimeSpan.FromSeconds(10), "key help expander");
    Uia.Expand(expander);
    string[] heads = ["Where your key is kept", "Costs and limits", "If the test fails", "Without a key"];
    var helpTexts = Uia.FindAll(wiz, e => e.Current.ControlType == ControlType.Text).Select(Uia.Name).ToList();
    var missingHeads = heads.Where(h => !helpTexts.Contains(h)).ToList();
    var storage = helpTexts.FirstOrDefault(t => t.Contains("Credential Manager", StringComparison.Ordinal)) ?? "";
    var budget = helpTexts.FirstOrDefault(t => t.Contains("spending limit", StringComparison.OrdinalIgnoreCase)) ?? "";
    var fallback = helpTexts.FirstOrDefault(t => t.StartsWith("No key?", StringComparison.Ordinal)) ?? "";
    P("key-storage-budget-and-fallback-explained", missingHeads.Count == 0 && storage.Length > 0 && budget.Length > 0 && fallback.Length > 0,
        $"missing headings: [{string.Join(", ", missingHeads)}]; storage: {Trunc(storage, 100)}; budget: {Trunc(budget, 80)}; fallback: {Trunc(fallback, 80)}");
    var keyBox = Uia.ById(wiz, "KeyBox");
    var isPassword = Uia.Safe(() => keyBox.Current.IsPassword);
    Uia.SetValue(keyBox, fakeKey);
    Note($"fake key of {fakeKey.Length} chars typed into the API key box through ValuePattern (password field: {isPassword})");
    var result = Uia.ById(wiz, "Step2Result");
    var fix = Uia.ById(wiz, "Step2Fix");
    var beforeTest = proxy.Log.Count;
    Uia.Invoke(Uia.ById(wiz, "TestKeyButton"));
    T("Save and test connection pressed");
    var resultText = Uia.WaitText(() => Uia.Name(result), s => s.Length > 0 && s != "Testing…" && !s.StartsWith("Testing", StringComparison.Ordinal), TimeSpan.FromSeconds(60));
    var fixText = Uia.WaitText(() => Uia.Name(fix), s => s.Length > 0, TimeSpan.FromSeconds(5));
    T("test result: " + resultText);
    P("test-connection-fails-honestly", resultText.StartsWith("✖", StringComparison.Ordinal) && !resultText.Contains('✔') && !resultText.Contains("active provider", StringComparison.Ordinal),
        $"result: {resultText}");
    P("failure-recovery-shown", fixText.Length > 20 && Regex.IsMatch(fixText, v.FixPattern, RegexOptions.IgnoreCase), $"fix ({v.FixPattern}): {fixText}");
    var testEntries = proxy.Log.Skip(beforeTest).ToList();
    P("provider-attempt-observed-via-proxy", testEntries.Any(e => e.Target == v.ProviderHost),
        $"{v.Mode}; requests during the test: {string.Join(", ", testEntries.Select(e => $"{e.Target}{(e.Tunnelled ? $" (tunnel {e.BytesUp}/{e.BytesDown} B)" : " (refused)")}"))}");

    Uia.Invoke(Uia.ById(wiz, "NextButton"));
    // ---------------------------------------------------------------- step 3: permission tutorial
    Uia.WaitText(() => Uia.Name(label), s => s == "Step 3 of 4", TimeSpan.FromSeconds(10));
    var tutorial = Uia.Name(Uia.ById(wiz, "TutorialText"));
    var folderBoxes = Uia.FindAll(wiz, e => e.Current.ControlType == ControlType.CheckBox && !e.Current.IsOffscreen).Select(e => $"{e.Current.Name}={Uia.Toggle(e)}").ToList();
    var startup = Uia.Toggle(Uia.ById(wiz, "StartupBox"));
    P("permission-tutorial-shown", Uia.Name(label) == "Step 3 of 4" && Regex.IsMatch(tutorial, "asks first", RegexOptions.IgnoreCase) && Regex.IsMatch(tutorial, "approval", RegexOptions.IgnoreCase) && folderBoxes.Count >= 5 && startup == ToggleState.Off,
        $"{Trunc(tutorial, 140)}; choices: {string.Join(", ", folderBoxes)}");
    Uia.Invoke(Uia.ById(wiz, "NextButton"));   // the wizard saves here (before the demo)

    // ---------------------------------------------------------------- step 4: local fallback (no key needed)
    Uia.WaitText(() => Uia.Name(label), s => s == "Step 4 of 4", TimeSpan.FromSeconds(10));
    var beforeDemo = proxy.Log.Count;
    var directBeforeDemo = watch.Seen.Count;
    Uia.Invoke(Uia.ById(wiz, "DemoButton"));
    T("demo pressed: How much space is left on C?");
    var demo = Uia.WaitText(() => Uia.Name(Uia.ById(wiz, "Step4Result")), s => s.StartsWith("✔", StringComparison.Ordinal) || s.StartsWith("✖", StringComparison.Ordinal), TimeSpan.FromSeconds(60));
    var demoEntries = proxy.Log.Skip(beforeDemo).ToList();
    var providerHosts = new[] { "generativelanguage.googleapis.com:443", "api.anthropic.com:443", "api.openai.com:443" };
    P("local-fallback-works-without-a-key", demo.StartsWith("✔", StringComparison.Ordinal) && Regex.IsMatch(demo, @"\d") && !demoEntries.Any(e => providerHosts.Contains(e.Target)) && watch.Seen.Count == directBeforeDemo,
        $"demo reply: {Trunc(demo, 160)}; requests during the demo: [{string.Join(", ", demoEntries.Select(e => e.Target))}]");
    Uia.Invoke(Uia.ById(wiz, "NextButton"));   // Finish
    var closed = Uia.WaitText(() => Uia.TopWindow(app.Id, w => w.Current.Name == "Set up VoxStride") is null ? "closed" : "open", s => s == "closed", TimeSpan.FromSeconds(15));
    P("wizard-finishes", closed == "closed", "wizard " + closed + " after Finish");
    T("finished");

    // ---------------------------------------------------------------- settings persisted
    var settingsText = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : "";
    var sj = settingsText.Length > 0 ? JsonNode.Parse(settingsText)!.AsObject() : new JsonObject();
    bool B(string k) => sj[k] is JsonValue jv && jv.TryGetValue<bool>(out var b) && b;
    int I(string k) => sj[k] is JsonValue jv && jv.TryGetValue<int>(out var n) ? n : -1;
    var active = sj["ActiveProvider"]?.ToJsonString() ?? "null";
    using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
    var runValue = run?.GetValue("VoxStride") as string;
    P("settings-persisted", B("FirstRunCompleted") && !B("MicrophoneConsent") && I("LiveAudioConsentVersion") == 0 && B("LiveAudioConsentAsked") && active == "null" && !B("LaunchAtLogon") && runValue is null,
        $"FirstRunCompleted={B("FirstRunCompleted")} MicrophoneConsent={B("MicrophoneConsent")} LiveAudioConsentVersion={I("LiveAudioConsentVersion")} LiveAudioConsentAsked={B("LiveAudioConsentAsked")} ActiveProvider={active} (failed test does not activate) LaunchAtLogon={B("LaunchAtLogon")} RunValue={(runValue is null ? "none" : "present")}");
    var vaultKey = Vault.Read(credTarget);
    P("key-in-credential-vault", vaultKey == fakeKey, $"Credential Manager {credTarget}: {(vaultKey is null ? "absent" : vaultKey == fakeKey ? "holds the typed key" : "holds a different value")}");

    // ---------------------------------------------------------------- diagnostics view and exported report (real UI)
    var main = Uia.WaitWindow(app.Id, w => w.Current.Name == "VoxStride" && w.Current.ControlType == ControlType.Window, TimeSpan.FromSeconds(20), "Control Center");
    var nav = Uia.ById(main, "Nav");
    Uia.Select(Uia.Wait(nav, e => e.Current.ControlType == ControlType.ListItem && e.Current.Name == "System and diagnostics", TimeSpan.FromSeconds(10), "System and diagnostics"));
    var diag = Uia.WaitText(() => Uia.Value(Uia.ById(main, "DiagnosticsText")), s => s.Length > 200, TimeSpan.FromSeconds(20));
    var diagHits = KeyScan.Find(System.Text.Encoding.UTF8.GetBytes(diag), fakeKey);
    P("diagnostics-view-has-no-key", diag.Length > 200 && diagHits.Count == 0, $"{diag.Length} chars shown; key hits: [{string.Join(", ", diagHits)}]");
    var zipDir = Path.Combine(Path.GetTempPath(), $"vx-diag-{v.Id}-{Guid.NewGuid():N}");
    Directory.CreateDirectory(zipDir);
    var zip = Path.Combine(zipDir, "voxstride-diagnostics.zip");
    string exportDetail;
    try
    {
        var save = Uia.Wait(main, e => e.Current.ControlType == ControlType.Button && e.Current.Name == "Save diagnostics report" && !e.Current.IsOffscreen, TimeSpan.FromSeconds(10), "Save diagnostics report");
        _ = Task.Run(() => Uia.Invoke(save));   // opens a modal save dialog
        var dlg = Uia.WaitWindow(app.Id, w => w.Current.ClassName == "#32770", TimeSpan.FromSeconds(20), "save dialog");
        var nameBox = Uia.Wait(dlg, e => e.Current.AutomationId == "1001" && e.Current.ControlType == ControlType.Edit, TimeSpan.FromSeconds(10), "file name box");
        var clickedAt = DateTime.UtcNow.AddSeconds(-2);
        Uia.SetValue(nameBox, zip);
        Note("save dialog file name box now reads: " + Uia.Safe(() => Uia.Value(nameBox)));
        Uia.Invoke(Uia.Wait(dlg, e => e.Current.AutomationId == "1" && e.Current.ControlType == ControlType.Button, TimeSpan.FromSeconds(10), "Save button"));
        // The dialog may keep its own default name/folder (Desktop) when the box is set programmatically: accept the
        // report wherever the dialog wrote it, as long as it is a new zip, and say where.
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string? Written() => File.Exists(zip) && new FileInfo(zip).Length > 0 ? zip
            : Directory.Exists(desktop) ? Directory.EnumerateFiles(desktop, "*.zip").Select(f => new FileInfo(f)).Where(f => f.LastWriteTimeUtc >= clickedAt && f.Length > 0).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).FirstOrDefault() : null;
        var ok = Uia.WaitText(() => Written() ?? "", s => s.Length > 0, TimeSpan.FromSeconds(30)).Length > 0;
        Thread.Sleep(1000);
        if (ok && Written() is { } w && w != zip) { File.Copy(w, zip, true); Note("report written by the dialog to " + w); File.Delete(w); }
        var scanned = new List<string>();
        var zipHits = ok ? KeyScan.FindInTree(zipDir, fakeKey, scanned) : [];
        var entries = new List<string>();
        if (ok) { using var za = System.IO.Compression.ZipFile.OpenRead(zip); entries = za.Entries.Select(e => e.FullName).ToList(); }
        exportDetail = ok ? $"report saved through the Save dialog: {new FileInfo(zip).Length} B, entries [{string.Join(", ", entries)}]; key hits: [{string.Join(", ", zipHits)}]" : "report file not written";
        P("diagnostics-report-has-no-key", ok && zipHits.Count == 0 && entries.Count >= 2, exportDetail);
    }
    catch (StepFailed ex) { P("diagnostics-report-has-no-key", false, "export not driven: " + ex.Message); }
    finally { try { Directory.Delete(zipDir, true); } catch (IOException) { } }
}
catch (Exception ex)
{
    failure = ex.GetType().Name + ": " + ex.Message;
    Console.WriteLine($"B48-UI {v.Id} STOPPED: {failure}");
    try
    {
        foreach (var w in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id)).Cast<AutomationElement>())
            Console.WriteLine($"B48-UI {v.Id} window: '{w.Current.Name}' class={w.Current.ClassName}");
    }
    catch (Exception) { }
}
finally
{
    try { if (!app.HasExited) app.Kill(entireProcessTree: true); app.WaitForExit(15000); } catch (Exception) { }
    watch.Dispose();
}

// ---------------------------------------------------------------- after exit: files, network, cleanup
Thread.Sleep(1000);
var scannedFiles = new List<string>();
var fileHits = KeyScan.FindInTree(dataDir, fakeKey, scannedFiles);
P("no-key-in-app-data", fileHits.Count == 0 && scannedFiles.Any(f => f.StartsWith("logs", StringComparison.OrdinalIgnoreCase)) && scannedFiles.Any(f => f.StartsWith("settings.json", StringComparison.Ordinal)),
    $"{scannedFiles.Count} files scanned under %LOCALAPPDATA%\\VoxStride (logs, settings, databases; UTF-8/UTF-16, whole key or any 12-char piece): hits [{string.Join("; ", fileHits)}]");
var all = proxy.Log.ToList();
var plainHits = all.SelectMany(e => KeyScan.Find(System.Text.Encoding.Latin1.GetBytes(e.Head), fakeKey).Select(h => e.Target + ": " + h)).ToList();
var tunnels = all.Where(e => e.Tunnelled).Select(e => e.Target).Distinct().ToList();
P("network-key-only-to-provider", plainHits.Count == 0 && tunnels.All(t => t == v.ProviderHost) && (v.Tunnel || tunnels.Count == 0) && watch.Seen.IsEmpty && watch.Samples > 100,
    $"{v.Mode}; proxy saw {all.Count} requests: {string.Join(", ", all.GroupBy(e => (e.Target, e.Tunnelled)).Select(g => $"{g.Key.Target}{(g.Key.Tunnelled ? " tunnel" : " refused")} x{g.Count()}"))}; " +
    $"key in clear text to the proxy: {plainHits.Count}; direct (non-proxy) connections seen: {watch.Seen.Count} [{string.Join(", ", watch.Seen.Keys)}] in {watch.Samples} samples");
var deleted = Vault.Delete(credTarget);
Note($"cleanup: fake credential deleted: {deleted}; still present: {Vault.Read(credTarget) is not null}");

string[] required = ["clean-install", "wizard-opens-on-first-run", "step1-consents", "explains-what-a-key-is", "provider-guide-official-links", "key-storage-budget-and-fallback-explained",
    "test-connection-fails-honestly", "failure-recovery-shown", "provider-attempt-observed-via-proxy", "permission-tutorial-shown", "local-fallback-works-without-a-key", "wizard-finishes",
    "settings-persisted", "key-in-credential-vault", "diagnostics-view-has-no-key", "diagnostics-report-has-no-key", "no-key-in-app-data", "network-key-only-to-provider"];
var missingPreds = required.Where(r => preds[r] is null).ToList();
var failed = required.Where(r => preds[r] is JsonObject o && !o["ok"]!.GetValue<bool>()).ToList();
var verdict = failure is null && missingPreds.Count == 0 && failed.Count == 0 ? "pass" : "fail";
var evidence = new JsonObject
{
    ["caseId"] = "B48.variant." + v.Id[1..],
    ["suite"] = "b48-firstrun-uia",
    ["variant"] = v.Id,
    ["provider"] = v.Kind,
    ["network"] = v.Mode,
    ["verdict"] = verdict,
    ["stoppedAt"] = failure,
    ["notRun"] = new JsonArray(missingPreds.Select(m => (JsonNode)m).ToArray()),
    ["failed"] = new JsonArray(failed.Select(m => (JsonNode)m).ToArray()),
    ["predicates"] = preds,
    ["requiredPredicates"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
    ["blockedOwner"] = new JsonArray("a successful connection test with a real key (provider becomes active)", "a real AI request after setup", "a fresh-user walkthrough by a person who doesn't know what an API key is"),
    ["notes"] = notes,
    ["timeline"] = timeline,
    ["elapsedSeconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1),
    ["os"] = Environment.OSVersion.VersionString,
    ["runId"] = Environment.GetEnvironmentVariable("GITHUB_RUN_ID"),
    ["sha"] = Environment.GetEnvironmentVariable("GITHUB_SHA"),
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
File.WriteAllText(outPath, evidence.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"B48-UI {v.Id} VERDICT {verdict} ({required.Length - failed.Count - missingPreds.Count}/{required.Length} predicates){(failure is null ? "" : " stopped: " + failure)}");
return verdict == "pass" ? 0 : 1;

static string Trunc(string s, int n) => s.Length > n ? s[..n] + "…" : s;

internal sealed record Variant(string Id, string Kind, string Label, string ProviderHost, bool Tunnel, string KeyDomain, string FixPattern, string Mode);
