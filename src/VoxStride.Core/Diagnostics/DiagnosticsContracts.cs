namespace VoxStride.Core.Diagnostics;

// U6: read-only PC diagnosis. Every source below is read-only and runs only when a tool asks for it (no background
// polling, no caches that outlive the call). Windows implementations live in VoxStride.Windows; tests use fakes.

/// <summary>Raw, cumulative counters of one process at one instant. <c>CpuTime</c> is null when Windows refused to tell
/// (protected or elevated processes), so its use is reported as unattributed rather than as zero.</summary>
public sealed record ProcessCounters(
    int Id,
    string ImageName,
    DateTime? StartUtc,
    TimeSpan? CpuTime,
    long WorkingSetBytes,
    long PrivateBytes,
    long? IoReadBytes = null,
    long? IoWriteBytes = null,
    bool? Responding = null,
    bool HasWindow = false);

/// <summary>Raw, machine-wide counters at one instant. CPU times are cumulative (kernel time includes idle time, as
/// Windows reports it). Null means "not available on this machine", never zero.</summary>
public sealed record SystemCounters(
    long? TotalMemoryBytes,
    long? AvailableMemoryBytes,
    TimeSpan? CpuIdle,
    TimeSpan? CpuKernel,
    TimeSpan? CpuUser,
    int LogicalCores,
    TimeSpan? Uptime,
    string OsDescription);

/// <summary>One consistent reading: system counters, every process, and a monotonic timestamp for the interval.</summary>
public sealed record PerfSnapshot(DateTimeOffset At, long MonotonicTicks, long TicksPerSecond, SystemCounters System, IReadOnlyList<ProcessCounters> Processes);

/// <summary>Disk busy time measured over an interval (Windows: PDH "% Idle Time" of all physical disks).</summary>
public interface IDiskActivityMeasurement : IDisposable
{
    /// <summary>Percent of the interval since the measurement started that the disks were busy, or null if unknown.</summary>
    double? ActivePercent();
}

public interface IPerformanceSource
{
    PerfSnapshot Take();
    /// <summary>Starts measuring disk activity, or returns null when it cannot be measured here.</summary>
    IDiskActivityMeasurement? StartDiskActivity();
    /// <summary>Plain-language description of a process's program (file description), or null. Called only for the
    /// few top consumers, never for every process.</summary>
    string? Describe(int processId);
}

// ---- startup items and installed software (read-only inventories) ----

public sealed record StartupItem(
    string Name,
    string Source,
    string? Command,
    string? ExecutablePath,
    bool? Enabled,
    string? Publisher,
    DateTime? ModifiedUtc,
    bool ExecutableExists);

public interface IStartupInventory
{
    IReadOnlyList<StartupItem> Read();
}

public sealed record InstalledApp(
    string Id,
    string Name,
    string? Publisher,
    string? Version,
    DateOnly? InstallDate,
    long? EstimatedSizeBytes,
    string Scope,
    string? UninstallCommand,
    string? InstallLocation,
    bool WindowsInstaller,
    string? RegistryKey = null);

public interface IInstalledAppInventory
{
    IReadOnlyList<InstalledApp> Read();
}

// ---- network ----

public enum ProbeStatus { Ok, Failed, TimedOut, NotRun, Unexpected }

public sealed record ProbeResult(ProbeStatus Status, double? Milliseconds = null, string? Detail = null)
{
    public static ProbeResult NotRun(string why) => new(ProbeStatus.NotRun, null, why);
}

public sealed record NetworkAdapterInfo(string Name, string Kind, bool Up, long? SpeedBitsPerSecond, bool HasIpv4Address, bool HasGateway, int DnsServers);

/// <summary>Local network checks against fixed endpoints only (<see cref="NetworkDiagnosis.ConnectTestHost"/>,
/// <see cref="NetworkDiagnosis.ConnectTestUrl"/>) and the computer's own default gateway, each with a timeout.</summary>
public interface INetworkProbe
{
    IReadOnlyList<NetworkAdapterInfo> Adapters();
    Task<ProbeResult> PingGatewayAsync(TimeSpan timeout, CancellationToken ct);
    Task<ProbeResult> ResolveConnectTestHostAsync(TimeSpan timeout, CancellationToken ct);
    Task<ProbeResult> FetchConnectTestAsync(TimeSpan timeout, CancellationToken ct);
}

// ---- power ----

public sealed record PowerStatus(bool? OnAcPower, bool BatteryPresent, int? BatteryPercent, bool? Charging, TimeSpan? Remaining, bool? BatterySaverOn);

public interface IPowerStatusSource
{
    PowerStatus Read();
}

// ---- recycle bin (size report only; VoxStride never empties it) ----

public sealed record RecycleBinUsage(long Bytes, long Items);

public interface IRecycleBinInfo
{
    RecycleBinUsage? Query();
}

// ---- hand-offs: Windows Settings pages and an app's own uninstaller ----

public enum SettingsWindowCheck { OpenedNow, AlreadyOpen, NotRunning }

public interface ISettingsLauncher
{
    /// <summary>Opens one fixed ms-settings: page from <see cref="SettingsPages"/>. Returns false if Windows refused.</summary>
    bool Open(string settingsUri);
    /// <summary>Independent read-back without blocking a thread: did a Settings process start at or after
    /// <paramref name="launchedUtc"/> (waits briefly), was one already running before, or is none running?</summary>
    Task<SettingsWindowCheck> CheckAsync(DateTime launchedUtc, CancellationToken ct);
}

public interface IUninstallLauncher
{
    /// <summary>Starts the exact, approved program with the exact arguments (no shell, never elevated by VoxStride).
    /// Returns the process id, or null if it could not be started.</summary>
    int? Start(string executable, string arguments);
}
