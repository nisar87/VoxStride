"""Measurement-only patch for the baseline checkout in the CI job startup-series: makes the baseline smoke test report
the same startup split (logger / AppHost / app catalogue) and loaded assemblies as the current one, so the matched
series can say where the difference is. Changes nothing else; refuses to run if the expected lines are not there.

  python3 -I scripts/patch_baseline_smoke.py <baseline checkout>/src/VoxStride.Desktop/SmokeTest.cs
"""
import sys

path = sys.argv[1]
s = open(path, encoding="utf-8").read()
old = """            await using var host = new AppHost(settings, new DenyApprovals(), enableSpeech: false);
            await host.Apps.BuildAsync();
            var startupMs = sw.Elapsed.TotalMilliseconds;
"""
new = """            var beforeHost = sw.Elapsed.TotalMilliseconds;
            await using var host = new AppHost(settings, new DenyApprovals(), enableSpeech: false);
            var hostBuilt = sw.Elapsed.TotalMilliseconds;
            await host.Apps.BuildAsync();
            var startupMs = sw.Elapsed.TotalMilliseconds;
            var startupSplit = new { loggerMs = Math.Round(beforeHost, 2), hostMs = Math.Round(hostBuilt - beforeHost, 2), catalogMs = Math.Round(startupMs - hostBuilt, 2) };
            var assembliesAtReady = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name ?? "?").OrderBy(n => n, StringComparer.Ordinal).ToArray();
"""
if s.count(old) != 1 or s.count("                startupMs,\n") != 1:
    sys.exit("baseline SmokeTest.cs does not have the expected lines; not patched")
s = s.replace(old, new).replace("                startupMs,\n", "                startupMs,\n                startupSplit,\n                assembliesAtReady,\n")
open(path, "w", encoding="utf-8").write(s)
print("patched", path)
