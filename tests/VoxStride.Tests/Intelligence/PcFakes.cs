using System.Diagnostics;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Files;
using VoxStride.Core.Tools;

namespace VoxStride.Tests.Intelligence;

// U6 fakes: synthetic machine state with known ground truth. No real processes, registry, network or Settings.

public sealed class FakePerformance : IPerformanceSource
{
    public long TicksPerSecond = 1000;
    private int _taken;
    public int TakeCalls => _taken;
    public int DescribeCalls;
    public double? DiskActive;
    public SystemCounters System1 = new(16_000_000_000, 8_000_000_000, TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(150), TimeSpan.FromSeconds(50), 4, TimeSpan.FromHours(30), "Windows (fixture)");
    public SystemCounters System2 = new(16_000_000_000, 8_000_000_000, TimeSpan.FromSeconds(107), TimeSpan.FromSeconds(158), TimeSpan.FromSeconds(52), 4, TimeSpan.FromHours(30), "Windows (fixture)");
    public List<ProcessCounters> Before = [];
    public List<ProcessCounters> After = [];
    public Dictionary<int, string> Descriptions = [];
    public DateTimeOffset At = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    public PerfSnapshot Take()
    {
        var n = Interlocked.Increment(ref _taken);
        return n % 2 == 1
            ? new PerfSnapshot(At, 0, TicksPerSecond, System1, Before)
            : new PerfSnapshot(At.AddSeconds(2), 2 * TicksPerSecond, TicksPerSecond, System2, After);
    }

    public IDiskActivityMeasurement? StartDiskActivity() => DiskActive is { } d ? new Disk(d) : null;
    private sealed class Disk(double v) : IDiskActivityMeasurement { public double? ActivePercent() => v; public void Dispose() { } }

    public string? Describe(int processId) { Interlocked.Increment(ref DescribeCalls); return Descriptions.TryGetValue(processId, out var d) ? d : null; }

    /// <summary>Adds a process whose CPU time grows by <paramref name="cpuSecondsInWindow"/> during the 2 s window.</summary>
    public FakePerformance Proc(int id, string image, double cpuSecondsInWindow, long workingSet, long ioBytes = 0, bool? responding = null)
    {
        var start = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
        Before.Add(new ProcessCounters(id, image, start, TimeSpan.FromSeconds(10), workingSet, workingSet, 1000, 1000, responding, responding is not null));
        After.Add(new ProcessCounters(id, image, start, TimeSpan.FromSeconds(10 + cpuSecondsInWindow), workingSet, workingSet, 1000 + ioBytes, 1000, responding, responding is not null));
        return this;
    }

    /// <summary>System counters for the window: busy percent of all cores and memory use.</summary>
    public FakePerformance Machine(double busyPercent, long totalMem, long availMem)
    {
        // kernel includes idle: total = 8 core-seconds over 2 s x 4 cores
        var total = TimeSpan.FromSeconds(8);
        var idle = total * (1 - busyPercent / 100);
        System1 = System1 with { TotalMemoryBytes = totalMem, AvailableMemoryBytes = availMem };
        System2 = System1 with { CpuIdle = System1.CpuIdle + idle, CpuKernel = System1.CpuKernel + total * 0.5, CpuUser = System1.CpuUser + total * 0.5 };
        return this;
    }
}

public sealed class FakeStartup(params StartupItem[] items) : IStartupInventory
{
    public int Reads;
    public IReadOnlyList<StartupItem> Read() { Reads++; return items; }
}

public sealed class FakeInstalledApps : IInstalledAppInventory
{
    public List<InstalledApp> Apps = [];
    public int Reads;
    public IReadOnlyList<InstalledApp> Read() { Reads++; return Apps.ToList(); }
}

public sealed class FakeNetwork : INetworkProbe
{
    public List<NetworkAdapterInfo> AdapterList = [new("Wi-Fi", "Wi-Fi", true, 300_000_000, true, true, 2)];
    public Func<Task<ProbeResult>> Gateway = () => Task.FromResult(new ProbeResult(ProbeStatus.Ok, 4));
    public Func<Task<ProbeResult>> Dns = () => Task.FromResult(new ProbeResult(ProbeStatus.Ok, 20));
    public Func<Task<ProbeResult>> Fetch = () => Task.FromResult(new ProbeResult(ProbeStatus.Ok, 120));
    public int Calls;
    public IReadOnlyList<NetworkAdapterInfo> Adapters() { Calls++; return AdapterList; }
    public Task<ProbeResult> PingGatewayAsync(TimeSpan timeout, CancellationToken ct) { Calls++; return Gateway(); }
    public Task<ProbeResult> ResolveConnectTestHostAsync(TimeSpan timeout, CancellationToken ct) { Calls++; return Dns(); }
    public Task<ProbeResult> FetchConnectTestAsync(TimeSpan timeout, CancellationToken ct) { Calls++; return Fetch(); }
}

public sealed class FakePower(PowerStatus s) : IPowerStatusSource
{
    public PowerStatus Status = s;
    public PowerStatus Read() => Status;
}

/// <summary>A recycle bin that is a folder: recycled files are moved there, so tests can count its bytes independently.</summary>
public sealed class FolderRecycleBin : IFileRemover, IRecycleBinInfo, IDisposable
{
    /// <summary>Items this "drive" can't take in its bin (too big / no bin): refused like the Windows remover does.</summary>
    public HashSet<string> NotRecyclable { get; } = new(StringComparer.Ordinal);
    /// <summary>Simulates Windows silently deleting instead of recycling (the defect the bin-growth check must catch).</summary>
    public bool SilentlyDeleteInstead { get; set; }
    public bool CanRecycle(string path, long length, out string reason)
    {
        reason = NotRecyclable.Contains(path) ? "it is bigger than the Recycle Bin on that drive" : "";
        return reason.Length == 0;
    }
    public string Bin { get; } = Path.Combine(Path.GetTempPath(), "voxstride-tests", "bin-" + Guid.NewGuid().ToString("N")[..8]);
    public HashSet<string> Locked { get; } = new(StringComparer.Ordinal);
    public List<string> PermanentDeletes { get; } = [];
    public FolderRecycleBin() { Directory.CreateDirectory(Bin); }
    public bool SupportsRecycle => true;

    public void Remove(string path, bool recycle)
    {
        if (!recycle) { PermanentDeletes.Add(path); throw new InvalidOperationException("permanent delete attempted"); }
        if (Locked.Contains(path)) throw new IOException("in use");
        if (NotRecyclable.Contains(path)) throw new RecycleRefusedException("Left in place: it is bigger than the Recycle Bin on that drive.");
        if (SilentlyDeleteInstead) { File.Delete(path); return; }
        File.Move(path, Path.Combine(Bin, Guid.NewGuid().ToString("N")[..8] + "-" + Path.GetFileName(path)));
    }

    public RecycleBinUsage? Query()
    {
        var files = Directory.GetFiles(Bin);
        return new RecycleBinUsage(files.Sum(f => new FileInfo(f).Length), files.Length);
    }

    public long Bytes => Query()!.Bytes;
    public void Dispose() { try { Directory.Delete(Bin, true); } catch (Exception) { } }
}

public sealed class FakeSettings : ISettingsLauncher
{
    public List<string> Opened = [];
    /// <summary>What the read-back finds after Open (default: a new Settings window).</summary>
    public SettingsWindowCheck After = SettingsWindowCheck.OpenedNow;
    public List<DateTime> CheckedSince = [];
    public bool Open(string settingsUri) { Opened.Add(settingsUri); return true; }
    public Task<SettingsWindowCheck> CheckAsync(DateTime launchedUtc, CancellationToken ct) { CheckedSince.Add(launchedUtc); return Task.FromResult(After); }
}

public sealed class FakeUninstaller : IUninstallLauncher
{
    public List<(string Exe, string Args)> Started = [];
    public Action? OnStart;
    public int? Start(string executable, string arguments) { Started.Add((executable, arguments)); OnStart?.Invoke(); return 4242; }
}

public sealed class PcFolders(string downloads, string temp, string desktop) : IKnownFolders
{
    public string? Resolve(KnownFolder folder) => folder switch
    {
        KnownFolder.Downloads => downloads,
        KnownFolder.Temp => temp,
        KnownFolder.Desktop => desktop,
        _ => null,
    };
}

/// <summary>Real per-process counters through the portable .NET API (no fakes), for the real-load smoke test.</summary>
public sealed class PortablePerformanceSource : IPerformanceSource
{
    public PerfSnapshot Take() =>
        new(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp(), Stopwatch.Frequency,
            new SystemCounters(null, null, null, null, null, Environment.ProcessorCount, null, System.Runtime.InteropServices.RuntimeInformation.OSDescription),
            PortableProcessReader.Read());
    public IDiskActivityMeasurement? StartDiskActivity() => null;
    public string? Describe(int processId) => null;
}

/// <summary>A harness plus every U6 tool wired to fakes over temp Downloads/Temp folders.</summary>
public sealed class PcHarness : IDisposable
{
    public Harness H { get; } = new();
    public TempDir Downloads { get; } = new();
    public FakePerformance Perf { get; } = new();
    public FakeStartup Startup { get; set; } = new();
    public FakeInstalledApps Apps { get; } = new();
    public FakeNetwork Net { get; } = new();
    public FakePower Power { get; } = new(new PowerStatus(true, true, 80, true, null, false));
    public FolderRecycleBin Bin { get; } = new();
    public FakeSettings Settings { get; } = new();
    public FakeUninstaller Uninstaller { get; } = new();
    public HashSet<string> ExistingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Fake 8.3 short names → long paths (null entry = Windows can't resolve it).</summary>
    public Dictionary<string, string?> ShortNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> RemovableDrives { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> MsiProducts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (long, DateTime)> Fingerprints { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static readonly string[] FakeRoots = [@"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\u\AppData\Local\Programs"];

    public UninstallEnvironment Env() => new(@"C:\Windows", @"C:\Windows\System32", FakeRoots, p => ExistingFiles.Contains(p),
        p => ShortNames.TryGetValue(p, out var l) ? l : p, p => !RemovableDrives.Contains(p[..2]));
    public HashSet<string> ExistingDirs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public PcServices Services { get; }
    public FileScope Scope { get; }
    public List<string> DisabledFolders { get; } = [];

    public PcHarness(IFileRemover? remover = null)
    {
        var folders = new PcFolders(Downloads.Path, H.Temp.Path, H.Desktop.Path);
        Scope = new FileScope(folders, null, () => DisabledFolders.Select(Enum.Parse<KnownFolder>).ToList());
        Services = new PcServices(Perf, new DelegatingStartup(this), Apps, Net, Power, Bin, Settings, Uninstaller, H.Drives, H.Time)
        {
            Delay = (_, _) => Task.CompletedTask,
            DirectoryExists = p => ExistingDirs.Contains(p),
            Uninstall = Env(),
            MsiProductName = c => MsiProducts.TryGetValue(c, out var n) ? n : null,
            FileFingerprint = p => ExistingFiles.Contains(p) ? (Fingerprints.TryGetValue(p, out var f) ? f : (1234L, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc))) : null,
            SelfInstallDirectory = @"C:\Users\u\AppData\Local\Programs\VoxStride\",
        };
        H.Registry.Add(new PcCheckPerformanceTool(Services)).Add(new PcFolderSizesTool(Scope, H.Time)).Add(new PcListStartupAppsTool(Services)).Add(new PcListInstalledAppsTool(Services))
            .Add(new PcCheckNetworkTool(Services)).Add(new PcPowerStatusTool(Services))
            .Add(new PcCleanupPreviewTool(Services, Scope, folders, new PcCleanupPlanner(new TempCleaner(H.Time), H.Time))).Add(new PcCleanupApplyTool(Services, Scope, remover ?? Bin))
            .Add(new PcOpenSettingsPageTool(Services)).Add(new PcUninstallAppTool(Services)).Add(new PcCheckUninstallTool(Services));
    }

    private sealed class DelegatingStartup(PcHarness h) : IStartupInventory { public IReadOnlyList<StartupItem> Read() => h.Startup.Read(); }

    public void Dispose() { H.Dispose(); Downloads.Dispose(); Bin.Dispose(); }
}

/// <summary>Shared U6 test data (outside the test classes, so xUnit does not treat these helpers as tests).</summary>
public static class PcTestData
{
    /// <summary>Words that would be unsupported verdicts or promises in a diagnosis built from counters alone.</summary>
    public static readonly string[] Unsupported = ["virus", "viruses", "malware", "infected", "hacked", "healthy", "will make", "guarantee", "guaranteed", "speed it up for sure", "RAM boost", "registry clean"];

    /// <summary>Whole-word match (so a product name like "Microsoft Defender Antivirus" is not a virus claim).</summary>
    public static List<string> UnsupportedIn(string text) =>
        Unsupported.Where(w => System.Text.RegularExpressions.Regex.IsMatch(text, @"\b" + System.Text.RegularExpressions.Regex.Escape(w) + @"\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();


    public static void Inject(FakeNetwork n, string fault)
    {
        switch (fault)
        {
            case "offline": n.AdapterList = [new("Wi-Fi", "Wi-Fi", false, null, false, false, 0)]; break;
            case "no-gateway": n.AdapterList = [new("Ethernet", "Ethernet", true, 1_000_000_000, true, false, 0)]; break;
            case "router-down":
                n.Gateway = () => Task.FromResult(new ProbeResult(ProbeStatus.TimedOut, null, "no answer in time"));
                n.Dns = () => Task.FromResult(new ProbeResult(ProbeStatus.TimedOut, null, "no answer in time")); break;
            case "dns": n.Dns = () => Task.FromResult(new ProbeResult(ProbeStatus.Failed, null, "HostNotFound")); break;
            case "internet": n.Fetch = () => Task.FromResult(new ProbeResult(ProbeStatus.TimedOut, null, "no answer in time")); break;
            case "portal": n.Fetch = () => Task.FromResult(new ProbeResult(ProbeStatus.Unexpected, 80, "HTTP 302")); break;
            case "slow": n.Gateway = () => Task.FromResult(new ProbeResult(ProbeStatus.Ok, 180)); break;
        }
    }

}
