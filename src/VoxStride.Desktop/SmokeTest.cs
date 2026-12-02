using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VoxStride.Contracts;
using VoxStride.Core.Documents;

namespace VoxStride.Desktop;

/// <summary>
/// Headless end-to-end check used by CI after installation: builds the real composition root (SQLite, policy,
/// broker, tools, router), runs typed commands through the same commit → route → broker → verify path the UI uses,
/// and writes a JSON evidence file. Never touches the user's Desktop (no organize commands) and makes no network calls.
/// </summary>
public static class SmokeTest
{
    private sealed class DenyApprovals : IUserApproval
    {
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult<Approval?>(null);
    }

    /// <summary>A 16x16 white PNG (no text), for the OCR component check.</summary>
    private static readonly byte[] WhitePng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAFElEQVR42mP4TyJgGNUwqmH4agAAr639H23ooMoAAAAASUVORK5CYII=");

    public static async Task<int> RunAsync(string[] args)
    {
        var outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "voxstride-smoke.json");
        var results = new System.Collections.Generic.List<object>();
        var ok = true;
        var settings = new AppSettings { ActiveProvider = null, SpeakResults = false, WakeWordEnabled = false };
        var sw = Stopwatch.StartNew();
        DiagnosticsLog.Start(includeContent: true); // exercises the real file logger on the installed build
        Log.Info("app", "smoke test starting");
        try
        {
            var beforeHost = sw.Elapsed.TotalMilliseconds;
            await using var host = new AppHost(settings, new DenyApprovals(), enableSpeech: false);
            var hostBuilt = sw.Elapsed.TotalMilliseconds;
            await host.Apps.BuildAsync();
            var startupMs = sw.Elapsed.TotalMilliseconds;
            // where startupMs goes: logger start, AppHost (its own phases; the rest is field initializers and type loading
            // before its stopwatch), and the app catalogue
            var phases = new System.Collections.Generic.Dictionary<string, double> { ["logger"] = Math.Round(beforeHost, 2) };
            foreach (var (phase, ms) in host.StartupPhases) phases["host:" + phase] = ms;
            phases["host:unattributed"] = Math.Round(hostBuilt - beforeHost - host.StartupPhases.Sum(x => x.Ms), 2);
            phases["app-catalog"] = Math.Round(startupMs - hostBuilt, 2);
            // finding 1: inside the catalogue (launch-policy is also counted inside add-startmenu; the rest of app-catalog
            // beyond catalog:total is thread-pool start and first-call JIT)
            foreach (var (k, v) in host.Apps.BuildStats) phases[k] = v;
            var startupSplit = new { loggerMs = Math.Round(beforeHost, 2), hostMs = Math.Round(hostBuilt - beforeHost, 2), catalogMs = Math.Round(startupMs - hostBuilt, 2) };
            // what was loaded by the time the app was ready (the matched series compares this with the baseline build)
            var assembliesAtReady = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name ?? "?").OrderBy(n => n, StringComparer.Ordinal).ToArray();
            foreach (var (text, expectSuccess) in new[] { ("how much space is left on C", true), ("list my drives", true), ("write a poem about rain", false) })
            {
                var t = Stopwatch.StartNew();
                var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), text, Core.Execution.RunAuthority.HashTranscript(text), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null);
                var r = await host.Runs.RunAsync(cmd, CancellationToken.None);
                var pass = r.Success == expectSuccess;
                ok &= pass;
                results.Add(new { text, r.Success, r.SpokenSummary, ms = t.Elapsed.TotalMilliseconds, pass });
            }
            // Section 11 latency: commit → verified result for a direct native command, 30 runs, p50/p95.
            var samples = new System.Collections.Generic.List<double>();
            for (var i = 0; i < 30; i++)
            {
                const string text = "how much space is left on C";
                var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), text, Core.Execution.RunAuthority.HashTranscript(text), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null);
                var t = Stopwatch.StartNew();
                var r = await host.Runs.RunAsync(cmd, CancellationToken.None);
                t.Stop();
                if (r.Success) samples.Add(t.Elapsed.TotalMilliseconds);
                if (host.Runs.LastLatency?.Between("t_commit", "t_verified") is { } v) samples[^1] = v;
            }
            samples.Sort();
            double P(double q) => samples.Count == 0 ? double.NaN : samples[Math.Min(samples.Count - 1, (int)Math.Ceiling(q * samples.Count) - 1)];
            var latency = new { runs = samples.Count, p50Ms = Math.Round(P(0.50), 1), p95Ms = Math.Round(P(0.95), 1), maxMs = Math.Round(samples.LastOrDefault(), 1), targetP95Ms = 2000 };
            ok &= samples.Count == 30 && P(0.95) < 2000;

            // Cancellation: a hard stop must take effect quickly (target 500 ms).
            var slow = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "write a long poem about rain", Core.Execution.RunAuthority.HashTranscript("write a long poem about rain"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null);
            var running = host.Runs.RunAsync(slow, CancellationToken.None);
            var cancelWatch = Stopwatch.StartNew();
            await host.Runs.CancelActiveAsync("smoke-test");
            await running;
            var cancelMs = Math.Round(cancelWatch.Elapsed.TotalMilliseconds, 1);
            ok &= cancelMs < 500;

            // The real diagnostics file must contain the full trail of those runs.
            DiagnosticsLog.Flush(TimeSpan.FromSeconds(5));
            string logText;
            using (var fs = new FileStream(DiagnosticsLog.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs)) logText = reader.ReadToEnd();
            var logChecks = new
            {
                session = logText.Contains("smoke test starting", StringComparison.Ordinal),
                route = logText.Contains("route=Direct", StringComparison.Ordinal),
                toolStep = logText.Contains("system_get_free_space -> outcome=Success", StringComparison.Ordinal),
                runEnd = logText.Contains("end success=True", StringComparison.Ordinal),
                noProvider = logText.Contains("provider=NONE", StringComparison.Ordinal),
                format = System.Text.RegularExpressions.Regex.IsMatch(logText, @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} [+-]\d\d:\d\d (DBG|INF|WRN|ERR) ", System.Text.RegularExpressions.RegexOptions.Multiline),
            };
            var logOk = logChecks.session && logChecks.route && logChecks.toolStep && logChecks.runEnd && logChecks.noProvider && logChecks.format;
            ok &= logOk;
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var workingSetMb = proc.WorkingSet64 / 1048576.0;   // before the OCR check below loads its component
            // the OCR component loads from the installed "ocr" folder on first use (not at startup) and reads a picture
            var ocrAtReady = assembliesAtReady.Any(n => n is "Microsoft.Windows.SDK.NET" or "WinRT.Runtime" or "VoxStride.Ocr");
            string ocrCheck;
            try
            {
                var page = await new OcrComponent().RecognizeImageAsync(WhitePng, CancellationToken.None);
                ocrCheck = page.Problem is null ? "loaded" : "loaded; picture problem: " + page.Problem;
            }
            catch (OcrUnavailableException ex) when (!ex.Message.Contains("Reinstalling", StringComparison.Ordinal)) { ocrCheck = "no OCR language on this PC"; }
            catch (Exception ex) { ocrCheck = "failed: " + ex.GetType().Name + ": " + ex.Message; }
            var ocrOk = !ocrAtReady && !ocrCheck.StartsWith("failed", StringComparison.Ordinal) && !ocrCheck.Contains("problem", StringComparison.Ordinal);
            ok &= ocrOk;
            var evidence = new
            {
                caseId = "SMOKE-01",
                os = Environment.OSVersion.ToString(),
                dotnet = Environment.Version.ToString(),
                startupMs,
                startupPhases = phases,
                startupSplit,
                assembliesAtReady,
                workingSetMb,
                ocr = new { loadedAtStartup = ocrAtReady, check = ocrCheck, passed = ocrOk },
                apps = host.Apps.Snapshot().Count,
                hasNotepad = host.Apps.Resolve("notepad").App is not null,
                results,
                latency,
                cancelMs,
                log = new { path = DiagnosticsLog.FilePath, bytes = logText.Length, checks = logChecks, passed = logOk },
                status = ok ? "passed" : "failed",
            };
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(new { status = "error", error = ex.ToString() }));
            return 2;
        }
    }
}
