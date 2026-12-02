using System.Text;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Packages;
using VoxStride.Core.Tools;

namespace VoxStride.Tests.Intelligence;

/// <summary>
/// A fake winget for G-2 tests: records every argument vector it is given, answers search/show/list from an in-memory
/// catalogue in winget's own text format, and "installs" only when a test lets a job finish. It has no way to run
/// anything: there is no process here at all.
/// </summary>
public sealed class FakeWinget : IWingetHost
{
    public sealed class Pkg
    {
        public required string Id;
        public required string Name;
        public string Version = "1.0.0";
        public string? Publisher = "Example Publisher";
        public string? License = "MIT";
        public string? Description = "A free example app.";
        public string? Sha = new('a', 64);
        public string InstallerUrl = "https://downloads.example.org/app/setup.exe";
        public List<string> Agreements = [];
        public List<string> Dependencies = [];
        public string? Pricing;
        /// <summary>Older versions winget can still show by --version.</summary>
        public HashSet<string> OtherVersions = new(StringComparer.Ordinal);
        /// <summary>A different installer per scope (winget selects by --scope); missing = same installer.</summary>
        public Dictionary<string, string> ScopeSha = new(StringComparer.Ordinal);
        /// <summary>Name/publisher Windows registers (default: Name/Publisher).</summary>
        public string? RegisteredName;
        public string? RegisteredPublisher;
    }

    public Dictionary<string, Pkg> Catalogue { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What winget's list says is installed (id → version).</summary>
    public Dictionary<string, string> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WingetCommand> Commands { get; } = [];
    public List<FakeJob> Jobs { get; } = [];
    public bool Available { get; set; } = true;
    /// <summary>Raw search output override (parser tests).</summary>
    public string? SearchOutput { get; set; }
    public Func<WingetCommand, WingetRun?>? Intercept { get; set; }
    public int Locates { get; private set; }
    /// <summary>What happens when a job starts (deterministic: finish it, make the wait throw, or leave it running).</summary>
    public Action<FakeJob>? OnStart { get; set; }

    public WingetLocation? Locate(out string reason)
    {
        Locates++;
        reason = Available ? "" : "The Windows Package Manager (App Installer) isn't installed or isn't signed by Microsoft, so I can't install apps. You can get App Installer from the Microsoft Store yourself.";
        return Available ? new WingetLocation(@"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.0.0.0_x64__8wekyb3d8bbwe\winget.exe", "1.0.0.0", ["fake"]) : null;
    }

    public Task<WingetRun> RunAsync(WingetLocation winget, WingetCommand command, TimeSpan timeout, CancellationToken ct)
    {
        lock (Commands) Commands.Add(command);
        if (Intercept?.Invoke(command) is { } r) return Task.FromResult(r);
        var a = command.Arguments;
        string Arg(string flag) { var i = a.ToList().IndexOf(flag); return i >= 0 && i + 1 < a.Count ? a[i + 1] : ""; }
        return Task.FromResult(command.Verb switch
        {
            "search" => Search(Arg("--query")),
            "show" => Show(Arg("--id"), a.Contains("--version") ? Arg("--version") : null, a.Contains("--scope") ? Arg("--scope") : null),
            "list" => List(Arg("--id")),
            _ => new WingetRun(0, "v1.0.0", false),
        });
    }

    private int _pid = 1000;

    public IWingetJob Reattach(int processId, DateTime processStartUtc)
    {
        Reattached++;
        var live = Jobs.FirstOrDefault(j => j.ProcessId == processId && j.ProcessStartUtc == processStartUtc);
        return live is { HasExited: false } ? live : new GoneJob(processId, processStartUtc);
    }
    public int Reattached { get; private set; }

    private sealed class GoneJob(int pid, DateTime start) : IWingetJob
    {
        public bool HasExited => true;
        public int? ExitCode => null;
        public Task<bool> WaitAsync(TimeSpan max, CancellationToken ct) => Task.FromResult(true);
        public string OutputTail => "";
        public int? ProcessId => pid;
        public DateTime? ProcessStartUtc => start;
    }

    public IWingetJob? Start(WingetLocation winget, WingetCommand command)
    {
        lock (Commands) Commands.Add(command);
        var job = new FakeJob(this, command) { ProcessId = ++_pid, ProcessStartUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc).AddSeconds(_pid) };
        Jobs.Add(job);
        OnStart?.Invoke(job);
        return job;
    }

    private WingetRun Search(string q)
    {
        if (SearchOutput is not null) return new WingetRun(0, SearchOutput, false);
        var hits = Catalogue.Values.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 0) return new WingetRun(WingetCodes.NoApplicationsFound, "No package found matching input criteria.", false);
        return new WingetRun(0, Table(["Name", "Id", "Version"], hits.Select(h => new[] { h.Name, h.Id, h.Version }).ToList()), false);
    }

    private WingetRun Show(string id, string? version, string? scope)
    {
        if (!Catalogue.TryGetValue(id, out var p)) return new WingetRun(WingetCodes.NoApplicationsFound, "No package found matching input criteria.", false);
        if (version is not null && version != p.Version && !p.OtherVersions.Contains(version)) return new WingetRun(WingetCodes.NoManifestFound, "No version found matching: " + version, false);
        var v = version ?? p.Version;
        var sb = new StringBuilder();
        sb.Append("\r-\r\\\r|\r/\r \r");                                 // winget's spinner, redrawn with \r
        sb.Append($"Found {p.Name} [{p.Id}]\n");
        sb.Append($"Version: {v}\n");
        if (p.Publisher is not null) sb.Append($"Publisher: {p.Publisher}\nPublisher Url: https://example.org/\n");
        if (p.Description is not null) sb.Append($"Description: {p.Description}\n");
        sb.Append("Homepage: https://example.org/app\n");
        if (p.License is not null) sb.Append($"License: {p.License}\nLicense Url: https://example.org/license\n");
        sb.Append("Tags:\n  example\n  tool\n");
        if (p.Agreements.Count > 0 || p.Pricing is not null)
        {
            sb.Append("Agreements:\n");
            if (p.Pricing is not null) sb.Append($"  Pricing: {p.Pricing}\n");
            foreach (var ag in p.Agreements) sb.Append("  " + ag + "\n");
        }
        if (p.Dependencies.Count > 0) { sb.Append("Dependencies:\n"); foreach (var d in p.Dependencies) sb.Append("  " + d + "\n"); }
        sb.Append("Installer:\n  Installer Type: inno\n");
        sb.Append($"  Installer Url: {p.InstallerUrl}\n");
        var sha = scope is not null && p.ScopeSha.TryGetValue(scope, out var ss) ? ss : p.Sha;
        if (sha is not null) sb.Append($"  Installer SHA256: {sha}\n");
        return new WingetRun(0, sb.ToString(), false);
    }

    private WingetRun List(string id)
    {
        if (!Installed.TryGetValue(id, out var v)) return new WingetRun(WingetCodes.NoApplicationsFound, "No installed package found matching input criteria.", false);
        var name = Catalogue.TryGetValue(id, out var p) ? p.Name : id;
        var avail = p is not null && PackageVersions.Compare(p.Version, v) > 0 ? p.Version : "";
        return new WingetRun(0, Table(["Name", "Id", "Version", "Available", "Source"], [[name, id, v, avail, "winget"]]), false);
    }

    /// <summary>A winget-style table: padded columns, a dash line under the header.</summary>
    public static string Table(string[] header, List<string[]> rows)
    {
        var widths = header.Select((h, i) => Math.Max(h.Length, rows.Count == 0 ? 0 : rows.Max(r => r[i].Length)) + 1).ToArray();
        string Line(string[] cells) => string.Concat(cells.Select((c, i) => i == cells.Length - 1 ? c : c.PadRight(widths[i]))).TrimEnd();
        var sb = new StringBuilder();
        sb.Append(Line(header)).Append('\n').Append(new string('-', widths.Sum())).Append('\n');
        foreach (var r in rows) sb.Append(Line(r)).Append('\n');
        return sb.ToString();
    }

    /// <summary>What the PC looks like after a job finishes: winget's list and Windows' registrations.</summary>
    public FakeInstalledApps? Inventory { get; set; }

    public sealed class FakeJob(FakeWinget w, WingetCommand cmd) : IWingetJob
    {
        private readonly TaskCompletionSource<int> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WingetCommand Command { get; } = cmd;
        public bool HasExited => _done.Task.IsCompleted;
        public int? ExitCode => _done.Task.IsCompleted ? _done.Task.Result : null;
        public string OutputTail => "";
        public bool ThrowOnWait { get; set; }
        public int? ProcessId { get; init; }
        public DateTime? ProcessStartUtc { get; init; }

        /// <summary>Ends the job. <paramref name="register"/> = what the installer did to the PC.</summary>
        public void Finish(int code, bool register = true, bool wingetSees = true, string? registeredVersion = null)
        {
            var a = Command.Arguments.ToList();
            var id = a[a.IndexOf("--id") + 1];
            var v = a.Contains("--version") ? a[a.IndexOf("--version") + 1] : "0";
            if (wingetSees) w.Installed[id] = v;
            if (register && w.Inventory is { } inv)
            {
                var p = w.Catalogue.TryGetValue(id, out var pk) ? pk : null;
                var name = p?.RegisteredName ?? p?.Name ?? id;
                inv.Apps.RemoveAll(x => x.Name == name);
                inv.Apps.Add(new InstalledApp("app-" + Math.Abs(id.GetHashCode() % 1_000_000_000_000).ToString("x12"), name, p?.RegisteredPublisher ?? p?.Publisher, registeredVersion ?? v, null, 1000, "user", null, null, false));
            }
            _done.TrySetResult(code);
        }

        public async Task<bool> WaitAsync(TimeSpan max, CancellationToken ct)
        {
            if (ThrowOnWait) throw new OperationCanceledException(ct);
            // tests decide through OnStart: an unfinished job reports "still running" at once (no wall-clock wait)
            await Task.CompletedTask;
            return _done.Task.IsCompleted;
        }
    }
}

/// <summary>Harness for package tools over the fake winget and the U6 fake inventory.</summary>
public sealed class PackageHarness : IDisposable
{
    public Harness H { get; } = new();
    public FakeWinget Winget { get; } = new();
    public FakeInstalledApps Apps { get; } = new();
    public PackageServices Services { get; }

    public MemoryAttemptStore Store { get; } = new();

    public PackageHarness(IReadOnlySet<string>? sources = null)
    {
        Winget.Inventory = Apps;
        Services = new PackageServices(Winget, Apps, H.Time) { AllowedSources = sources ?? new HashSet<string> { PackagePolicy.WingetSource }, Store = Store };
        H.Registry.Add(new AppsSearchPackagesTool(Services)).Add(new AppsInstallPackageTool(Services)).Add(new AppsUpdatePackageTool(Services)).Add(new AppsCheckPackageTool(Services));
        Winget.Catalogue["VideoLAN.VLC"] = new FakeWinget.Pkg { Id = "VideoLAN.VLC", Name = "VLC media player", Version = "3.0.21", Publisher = "VideoLAN", License = "GPL-2.0-or-later", Description = "Free and open source multimedia player.", OtherVersions = { "3.0.20" } };
        Winget.Catalogue["Example.Shotcut"] = new FakeWinget.Pkg { Id = "Example.Shotcut", Name = "Shotcut", Version = "24.11.17", Publisher = "Meltytech", License = "GPL-3.0" };
        Winget.Catalogue["Example.ProCut"] = new FakeWinget.Pkg { Id = "Example.ProCut", Name = "ProCut Video Editor", Version = "9.1", Publisher = "ProCut Inc", License = "Proprietary", Description = "Professional editor, 30-day trial." };
    }

    public void Dispose() => H.Dispose();
}

/// <summary>In-memory attempt store (stands in for the JSON file across a simulated restart).</summary>
public sealed class MemoryAttemptStore : IPackageAttemptStore
{
    public List<PersistedPackageAttempt> Items { get; set; } = [];
    public int Loads;
    public IReadOnlyList<PersistedPackageAttempt> Load() { Loads++; return Items.ToList(); }
    public void Save(IReadOnlyList<PersistedPackageAttempt> attempts) => Items = attempts.ToList();
}

/// <summary>Records Store links opened; reports the Store window as opened now unless told otherwise.</summary>
public sealed class FakeStoreLauncher : VoxStride.Core.Packages.IStoreLauncher
{
    public List<string> Opened { get; } = [];
    public bool Refuse { get; set; }
    public VoxStride.Core.Diagnostics.SettingsWindowCheck Check { get; set; } = VoxStride.Core.Diagnostics.SettingsWindowCheck.OpenedNow;
    public bool Open(string storeUri) { if (Refuse) return false; Opened.Add(storeUri); return true; }
    public Task<VoxStride.Core.Diagnostics.SettingsWindowCheck> CheckAsync(DateTime launchedUtc, CancellationToken ct) => Task.FromResult(Check);
}
