using System.Diagnostics;
using System.Globalization;

namespace VoxStride.Core.Diagnostics;

/// <summary>One process's measured use over the sampling window.</summary>
public sealed record ProcessUsage(int Id, string ImageName, double CpuPercent, long WorkingSetBytes, long PrivateBytes, double? DiskBytesPerSecond, bool? Responding, bool HasWindow, bool CpuKnown = true);

/// <summary>Usage summed over every process of one program (a browser runs many processes).</summary>
public sealed record AppUsage(string Name, string ImageName, int Processes, double CpuPercent, long WorkingSetBytes, double? DiskBytesPerSecond, bool AnyNotResponding);

/// <summary>Measured machine state over one window. Every value was read from the OS; null means not measurable here.</summary>
public sealed record PerformanceSample(
    DateTimeOffset MeasuredAt,
    TimeSpan Window,
    double? CpuBusyPercent,
    long? TotalMemoryBytes,
    long? AvailableMemoryBytes,
    double? DiskActivePercent,
    int LogicalCores,
    TimeSpan? Uptime,
    string OsDescription,
    IReadOnlyList<ProcessUsage> Processes)
{
    /// <summary>Processor use Windows counted as busy but that no readable process accounts for (protected or elevated
    /// processes, kernel work, processes that started and ended inside the window). Null when overall use is unknown.</summary>
    public double? UnattributedCpuPercent => CpuBusyPercent is { } busy ? Math.Round(Math.Max(0, busy - Processes.Where(p => p.CpuKnown).Sum(p => p.CpuPercent)), 1) : null;
    public int ProcessesWithoutCpu => Processes.Count(p => !p.CpuKnown);

    public double? MemoryUsedPercent => TotalMemoryBytes is > 0 && AvailableMemoryBytes is { } a ? Math.Round(100.0 * (TotalMemoryBytes.Value - a) / TotalMemoryBytes.Value, 1) : null;
}

/// <summary>
/// Takes two readings a short window apart and computes rates from the differences (the way Task Manager does).
/// Runs only when asked; nothing is kept afterwards.
/// </summary>
public sealed class PerformanceSampler(IPerformanceSource source, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public static readonly TimeSpan MinWindow = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan MaxWindow = TimeSpan.FromSeconds(5);

    public async Task<PerformanceSample> SampleAsync(TimeSpan window, CancellationToken ct)
    {
        if (window < MinWindow) window = MinWindow;
        if (window > MaxWindow) window = MaxWindow;
        using var disk = source.StartDiskActivity();
        var a = source.Take();
        await (delay ?? Task.Delay)(window, ct).ConfigureAwait(false);
        var b = source.Take();
        var diskActive = disk?.ActivePercent();
        return Compute(a, b, diskActive);
    }

    /// <summary>Pure computation from two readings (tested directly).</summary>
    public static PerformanceSample Compute(PerfSnapshot a, PerfSnapshot b, double? diskActivePercent)
    {
        var tps = b.TicksPerSecond > 0 ? b.TicksPerSecond : Stopwatch.Frequency;
        var elapsed = TimeSpan.FromSeconds(Math.Max(0, b.MonotonicTicks - a.MonotonicTicks) / (double)tps);
        var cores = Math.Max(1, b.System.LogicalCores);
        double? cpuBusy = null;
        if (a.System is { CpuIdle: { } i1, CpuKernel: { } k1, CpuUser: { } u1 } && b.System is { CpuIdle: { } i2, CpuKernel: { } k2, CpuUser: { } u2 })
        {
            var total = (k2 - k1) + (u2 - u1);
            if (total > TimeSpan.Zero) cpuBusy = Clamp(100.0 * (1 - (i2 - i1).TotalMilliseconds / total.TotalMilliseconds));
        }
        var before = new Dictionary<(int, DateTime?), ProcessCounters>();
        foreach (var p in a.Processes) before.TryAdd((p.Id, p.StartUtc), p);
        var list = new List<ProcessUsage>();
        foreach (var p in b.Processes)
        {
            double cpu = 0; double? io = null;
            var known = p.CpuTime is not null;
            if (before.TryGetValue((p.Id, p.StartUtc), out var q) && elapsed > TimeSpan.Zero)
            {
                known &= q.CpuTime is not null;
                if (known) cpu = Clamp(100.0 * Math.Max(0, (p.CpuTime!.Value - q.CpuTime!.Value).TotalMilliseconds) / (elapsed.TotalMilliseconds * cores));
                if (p.IoReadBytes is { } r2 && p.IoWriteBytes is { } w2 && q.IoReadBytes is { } r1 && q.IoWriteBytes is { } w1)
                    io = Math.Max(0, (r2 - r1) + (w2 - w1)) / elapsed.TotalSeconds;
            }
            list.Add(new ProcessUsage(p.Id, p.ImageName, Math.Round(cpu, 1), p.WorkingSetBytes, p.PrivateBytes, io, p.Responding, p.HasWindow, known));
        }
        return new PerformanceSample(b.At, elapsed, cpuBusy is { } c ? Math.Round(c, 1) : null, b.System.TotalMemoryBytes, b.System.AvailableMemoryBytes,
            diskActivePercent is { } d ? Math.Round(Clamp(d), 1) : null, cores, b.System.Uptime, b.System.OsDescription, list);
    }

    private static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Min(100, Math.Max(0, v));
}

/// <summary>Plain-language names for common Windows and app processes. Anything else uses the program's own file
/// description (from the Windows adapter) or, failing that, its file name.</summary>
public static class FriendlyNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System"] = "Windows kernel (System)",
        ["Idle"] = "System idle",
        ["Memory Compression"] = "Windows memory compression",
        ["Registry"] = "Windows registry (System)",
        ["svchost"] = "Windows services (Service Host)",
        ["dwm"] = "Desktop Window Manager (draws the screen)",
        ["explorer"] = "File Explorer and the taskbar",
        ["MsMpEng"] = "Microsoft Defender Antivirus",
        ["MpDefenderCoreService"] = "Microsoft Defender core service",
        ["NisSrv"] = "Microsoft Defender network inspection",
        ["SearchIndexer"] = "Windows Search indexer",
        ["SearchHost"] = "Windows Search",
        ["TiWorker"] = "Windows Update installer (Modules Installer Worker)",
        ["TrustedInstaller"] = "Windows Modules Installer",
        ["MoUsoCoreWorker"] = "Windows Update",
        ["wuauserv"] = "Windows Update",
        ["csrss"] = "Windows client/server runtime",
        ["lsass"] = "Windows sign-in and security (LSA)",
        ["services"] = "Windows service manager",
        ["wininit"] = "Windows start-up process",
        ["winlogon"] = "Windows sign-in",
        ["smss"] = "Windows session manager",
        ["audiodg"] = "Windows audio engine",
        ["spoolsv"] = "Print spooler",
        ["RuntimeBroker"] = "Windows app permissions (Runtime Broker)",
        ["ShellExperienceHost"] = "Windows shell experience",
        ["StartMenuExperienceHost"] = "Start menu",
        ["TextInputHost"] = "Windows text input",
        ["ctfmon"] = "Windows text input (CTF loader)",
        ["sihost"] = "Windows shell infrastructure host",
        ["taskhostw"] = "Windows task host",
        ["WmiPrvSE"] = "Windows Management Instrumentation",
        ["CompPkgSrv"] = "Windows component package support",
        ["msedge"] = "Microsoft Edge",
        ["msedgewebview2"] = "Microsoft Edge WebView2 (used inside apps)",
        ["chrome"] = "Google Chrome",
        ["firefox"] = "Mozilla Firefox",
        ["brave"] = "Brave browser",
        ["opera"] = "Opera browser",
        ["Teams"] = "Microsoft Teams", ["ms-teams"] = "Microsoft Teams",
        ["OUTLOOK"] = "Microsoft Outlook", ["olk"] = "Microsoft Outlook (new)",
        ["WINWORD"] = "Microsoft Word", ["EXCEL"] = "Microsoft Excel", ["POWERPNT"] = "Microsoft PowerPoint",
        ["OneDrive"] = "Microsoft OneDrive",
        ["Code"] = "Visual Studio Code",
        ["devenv"] = "Visual Studio",
        ["Discord"] = "Discord",
        ["Spotify"] = "Spotify",
        ["steam"] = "Steam", ["steamwebhelper"] = "Steam",
        ["Zoom"] = "Zoom",
        ["WhatsApp"] = "WhatsApp",
        ["VoxStride"] = "VoxStride (this assistant)",
    };

    public static string For(string imageName, string? description)
    {
        var stem = Stem(imageName);
        if (Known.TryGetValue(stem, out var k)) return k;
        if (!string.IsNullOrWhiteSpace(description)) return Clean(description);
        return stem.Length > 0 ? stem : "(unnamed process)";
    }

    public static bool IsKnown(string imageName) => Known.ContainsKey(Stem(imageName));

    public static string Stem(string imageName) =>
        imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? imageName[..^4] : imageName;

    /// <summary>Process names, file descriptions, app names and registry text are untrusted: one line, no control or
    /// bidirectional-override characters (which can make a path read differently on screen), bounded length.</summary>
    public static string Clean(string s, int max = 80)
    {
        var chars = s.Where(c => !char.IsControl(c) && !UninstallCommandParser.IsBidiControl(c)).ToArray();
        var t = new string(chars).Trim();
        return t.Length > max ? t[..max] : t;
    }
}

public enum FindingKind { Measured, Possible, Suggestion }

/// <summary>A statement in a diagnosis. <see cref="FindingKind.Measured"/> is a number read from the OS;
/// <see cref="FindingKind.Possible"/> is an explanation that fits the measurement but was not proven;
/// <see cref="FindingKind.Suggestion"/> is something the user can do themselves.</summary>
public sealed record Finding(FindingKind Kind, string Topic, string Text);

public sealed record PerformanceDiagnosis(PerformanceSample Sample, IReadOnlyList<AppUsage> TopByCpu, IReadOnlyList<AppUsage> TopByMemory, IReadOnlyList<AppUsage> TopByDisk,
    IReadOnlyList<AppUsage> NotResponding, IReadOnlyList<Finding> Findings, double? SystemDriveFreePercent);

/// <summary>Turns measurements into findings. Only measured numbers are stated as facts; explanations are labelled as
/// possible; there are no health, security or malware verdicts and no promises that a change will speed things up.</summary>
public static class PerformanceAnalyzer
{
    public const double HighCpu = 80, HighMemory = 85, HighDisk = 80, LowDiskFreePercent = 10, BusyAppCpu = 25, UnattributedNote = 10;

    /// <summary>An app is named as "the" load only when it accounts for a real share of the busy time and at least as
    /// much as the part no readable program accounts for (review U6-7: no 3 % app named on a 90 % busy machine).</summary>
    public static bool NamesTheLoad(AppUsage top, double busy, double unattributed) =>
        top.CpuPercent >= Math.Max(5, busy * 0.25) && top.CpuPercent >= unattributed;
    public static readonly TimeSpan LongUptime = TimeSpan.FromDays(7);

    public static PerformanceDiagnosis Analyze(PerformanceSample s, Func<int, string?> describe, double? systemDriveFreePercent, int top = 5)
    {
        var groups = s.Processes.Where(p => p.Id != 0 && !string.Equals(p.ImageName, "Idle", StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => FriendlyNames.Stem(p.ImageName), StringComparer.OrdinalIgnoreCase).ToList();
        // describe only the biggest consumers (reading file descriptions is not free)
        var candidates = groups.OrderByDescending(g => g.Sum(p => p.CpuPercent)).Take(top * 2)
            .Concat(groups.OrderByDescending(g => g.Sum(p => p.WorkingSetBytes)).Take(top * 2))
            .Concat(groups.Where(g => g.Any(p => p.Responding == false))).Distinct().ToList();
        var apps = new List<AppUsage>();
        foreach (var g in groups)
        {
            var name = candidates.Contains(g) && !FriendlyNames.IsKnown(g.Key) ? FriendlyNames.For(g.Key, SafeDescribe(describe, g.First().Id)) : FriendlyNames.For(g.Key, null);
            double? io = g.All(p => p.DiskBytesPerSecond is null) ? null : g.Sum(p => p.DiskBytesPerSecond ?? 0);
            apps.Add(new AppUsage(FriendlyNames.Clean(name), FriendlyNames.Clean(g.Key), g.Count(), Math.Round(g.Sum(p => p.CpuPercent), 1), g.Sum(p => p.WorkingSetBytes), io, g.Any(p => p.Responding == false)));
        }
        // the same friendly name can come from different image names: merge for display
        apps = apps.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Count() == 1 ? g.First() : new AppUsage(g.Key, g.First().ImageName, g.Sum(a => a.Processes),
            Math.Round(g.Sum(a => a.CpuPercent), 1), g.Sum(a => a.WorkingSetBytes), g.All(a => a.DiskBytesPerSecond is null) ? null : g.Sum(a => a.DiskBytesPerSecond ?? 0), g.Any(a => a.AnyNotResponding))).ToList();

        var byCpu = apps.Where(a => a.CpuPercent > 0).OrderByDescending(a => a.CpuPercent).ThenBy(a => a.Name, StringComparer.Ordinal).Take(top).ToList();
        var byMem = apps.OrderByDescending(a => a.WorkingSetBytes).ThenBy(a => a.Name, StringComparer.Ordinal).Take(top).ToList();
        var byDisk = apps.Where(a => a.DiskBytesPerSecond > 0).OrderByDescending(a => a.DiskBytesPerSecond).ThenBy(a => a.Name, StringComparer.Ordinal).Take(top).ToList();
        var hung = apps.Where(a => a.AnyNotResponding).OrderBy(a => a.Name, StringComparer.Ordinal).ToList();

        var f = new List<Finding>();
        var secs = s.Window.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);
        if (s.CpuBusyPercent is { } cpu)
        {
            f.Add(new Finding(FindingKind.Measured, "cpu", $"The processor was {cpu:0}% busy over {secs} seconds."));
            var unattributed = s.UnattributedCpuPercent ?? 0;
            if (unattributed >= UnattributedNote)
                f.Add(new Finding(FindingKind.Measured, "cpu", $"{unattributed:0}% of the processor's busy time couldn't be matched to a program I can read (protected Windows processes, programs running as administrator, or very short-lived programs)."));
            if (cpu >= HighCpu)
                f.Add(byCpu.Count > 0 && NamesTheLoad(byCpu[0], cpu, unattributed)
                    ? new Finding(FindingKind.Possible, "cpu", $"A busy processor makes everything feel slow. {byCpu[0].Name} used the most ({byCpu[0].CpuPercent:0}% of the whole processor).")
                    : new Finding(FindingKind.Possible, "cpu", $"A busy processor makes everything feel slow, but no single program I can see explains it: {unattributed:0}% couldn't be attributed. Task Manager (run as administrator) can show protected processes."));
        }
        else f.Add(new Finding(FindingKind.Measured, "cpu", "Overall processor use could not be measured on this computer."));
        foreach (var a in byCpu.Where(a => a.CpuPercent >= BusyAppCpu))
            f.Add(new Finding(FindingKind.Measured, "cpu", $"{a.Name} used {a.CpuPercent:0}% of the processor."));
        if (s.MemoryUsedPercent is { } mem)
        {
            f.Add(new Finding(FindingKind.Measured, "memory", $"Memory is {mem:0}% in use ({Gb(s.TotalMemoryBytes!.Value - s.AvailableMemoryBytes!.Value)} of {Gb(s.TotalMemoryBytes.Value)})."));
            if (mem >= HighMemory && byMem.Count > 0)
                f.Add(new Finding(FindingKind.Possible, "memory", $"When memory is this full, Windows moves data to the disk, which slows things down. The biggest user is {byMem[0].Name} ({Gb(byMem[0].WorkingSetBytes)}). Closing apps you aren't using would free memory."));
        }
        else f.Add(new Finding(FindingKind.Measured, "memory", "Overall memory use could not be measured on this computer."));
        if (s.DiskActivePercent is { } disk)
        {
            f.Add(new Finding(FindingKind.Measured, "disk", $"The disk was busy {disk:0}% of the time."));
            if (disk >= HighDisk)
                f.Add(new Finding(FindingKind.Possible, "disk", byDisk.Count > 0 ? $"A disk this busy makes apps slow to open. {byDisk[0].Name} read and wrote the most." : "A disk this busy makes apps slow to open."));
        }
        if (systemDriveFreePercent is { } free)
        {
            f.Add(new Finding(FindingKind.Measured, "storage", $"The system drive has {free:0}% free space."));
            if (free < LowDiskFreePercent)
                f.Add(new Finding(FindingKind.Possible, "storage", "Very little free space can slow Windows down and block updates. I can show you what could be removed."));
        }
        foreach (var h in hung)
        {
            f.Add(new Finding(FindingKind.Measured, "responding", $"{h.Name} is not responding."));
            f.Add(new Finding(FindingKind.Suggestion, "responding", $"If {h.Name} stays frozen, you can close it yourself from Task Manager (Ctrl+Shift+Esc). I don't end programs."));
        }
        if (s.Uptime is { } up && up >= LongUptime)
            f.Add(new Finding(FindingKind.Possible, "uptime", $"The computer has been running for {up.TotalDays:0} days without a restart. A restart sometimes helps, but I can't promise it will."));
        if (!f.Any(x => x.Kind == FindingKind.Possible) && hung.Count == 0)
            f.Add(new Finding(FindingKind.Possible, "none", "Nothing stood out in this measurement. If the slowness comes and goes, ask me again while it is happening."));
        return new PerformanceDiagnosis(s, byCpu, byMem, byDisk, hung, f, systemDriveFreePercent);
    }

    private static string? SafeDescribe(Func<int, string?> describe, int id)
    {
        try { return describe(id); } catch (Exception) { return null; }
    }

    public static string Gb(long bytes) => bytes >= 1_000_000_000 ? (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB" : (bytes / 1e6).ToString("0", CultureInfo.InvariantCulture) + " MB";
}

/// <summary>Per-process counters through the cross-platform .NET process API. The Windows adapter adds disk I/O and
/// "not responding" on top. Processes that refuse access are reported with what could be read.</summary>
public static class PortableProcessReader
{
    public static IReadOnlyList<ProcessCounters> Read(Func<Process, ProcessCounters, ProcessCounters>? enrich = null)
    {
        var list = new List<ProcessCounters>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    string name; try { name = p.ProcessName; } catch (Exception) { continue; } // exited
                    DateTime? start = null; try { start = p.StartTime.ToUniversalTime(); } catch (Exception) { }
                    TimeSpan? cpu = null; try { cpu = p.TotalProcessorTime; } catch (Exception) { } // unknown, not zero
                    long ws = 0, priv = 0; try { ws = p.WorkingSet64; priv = p.PrivateMemorySize64; } catch (Exception) { }
                    var c = new ProcessCounters(p.Id, name, start, cpu, ws, priv);
                    if (enrich is not null) { try { c = enrich(p, c); } catch (Exception) { } }
                    list.Add(c);
                }
                catch (Exception) { /* the process exited while being read */ }
            }
        }
        return list;
    }
}
