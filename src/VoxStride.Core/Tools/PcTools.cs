using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Json;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Tools;

/// <summary>
/// U6 services. Every source is read-only and runs only inside a tool call: nothing polls in the background and nothing
/// is cached beyond the short-lived cleanup previews, so idle cost is a few small objects.
/// </summary>
public sealed class PcServices(
    IPerformanceSource performance,
    IStartupInventory startup,
    IInstalledAppInventory apps,
    INetworkProbe network,
    IPowerStatusSource power,
    IRecycleBinInfo recycleBin,
    ISettingsLauncher settings,
    IUninstallLauncher uninstaller,
    IDriveInfoSource drives,
    TimeProvider time)
{
    public IPerformanceSource Performance { get; } = performance;
    public IStartupInventory Startup { get; } = startup;
    public IInstalledAppInventory Apps { get; } = apps;
    public INetworkProbe Network { get; } = network;
    public IPowerStatusSource Power { get; } = power;
    public IRecycleBinInfo RecycleBin { get; } = recycleBin;
    public ISettingsLauncher Settings { get; } = settings;
    public IUninstallLauncher Uninstaller { get; } = uninstaller;
    public IDriveInfoSource Drives { get; } = drives;
    public TimeProvider Time { get; } = time;
    /// <summary>Waits between the two performance readings (tests replace it so no wall-clock wait is needed).</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }
    public Func<string, bool> DirectoryExists { get; init; } = Directory.Exists;
    /// <summary>Where an uninstaller may live and how paths are resolved (the Windows adapter supplies long-path
    /// resolution and drive types; the defaults refuse anything they can't confirm).</summary>
    public UninstallEnvironment Uninstall { get; init; } = new(
        OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : @"C:\Windows",
        OperatingSystem.IsWindows() ? Environment.SystemDirectory : @"C:\Windows\System32",
        UninstallEnvironment.DefaultRoots(), File.Exists, p => p, _ => false);
    /// <summary>Product name Windows Installer reports for a product code, or null if it doesn't know the code.</summary>
    public Func<string, string?> MsiProductName { get; init; } = _ => null;
    /// <summary>Size and last write time of a program file, to bind an approval to the exact file.</summary>
    public Func<string, (long Length, DateTime WrittenUtc)?> FileFingerprint { get; init; } =
        p => File.Exists(p) ? (new FileInfo(p).Length, File.GetLastWriteTimeUtc(p)) : null;
    /// <summary>VoxStride's own install folder (self-uninstall guard).</summary>
    public string SelfInstallDirectory { get; init; } = AppContext.BaseDirectory;
    /// <summary>Re-hash budget per cleanup apply (duplicate re-checks).</summary>
    public long RehashMaxBytes { get; init; } = 4L * 1024 * 1024 * 1024;
    public TimeSpan RehashMaxTime { get; init; } = TimeSpan.FromSeconds(30);
    public PcCleanupStore Cleanups { get; } = new(time);

    private readonly ConcurrentDictionary<string, InstalledApp> _uninstallAttempts = new(StringComparer.Ordinal);
    internal void RememberUninstall(InstalledApp app)
    {
        if (_uninstallAttempts.Count >= 16) _uninstallAttempts.Clear();
        _uninstallAttempts[app.Id] = app;
    }
    internal InstalledApp? UninstallAttempt(string id) => _uninstallAttempts.TryGetValue(id, out var a) ? a : null;

    public string SystemDriveLetter => PreviewTempCleanupTool.DriveLetterOf(OperatingSystem.IsWindows() ? Environment.SystemDirectory : "C");

    internal static string Stamp(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
    internal static string Iso(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Replaces the user's profile folder in paths so a user name is not repeated into logs or provider calls.</summary>
    internal static string? Redact(string? path)
    {
        if (path is null) return null;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length > 3 && path.StartsWith(profile, StringComparison.OrdinalIgnoreCase) ? "%USERPROFILE%" + path[profile.Length..] : path;
    }
}

// ============================ read-only diagnosis ============================

/// <summary>pc_check_performance — "why is my PC slow / what is using my memory": measured CPU, memory, disk and per-app use.</summary>
public sealed class PcCheckPerformanceTool(PcServices s) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "pc_check_performance",
        "Measure the PC right now over a short window (default 2 s): overall processor, memory and disk activity, system-drive free space, uptime, the apps using the most processor/memory/disk (grouped, plain names) and apps that are not responding. Returns measured facts and clearly labelled possible explanations. No changes.",
        Schema.Object(
            ("seconds", Schema.Int("Measuring window in seconds (1-5, default 2)", 1, 5), false),
            ("top", Schema.Int("How many apps per list (default 5)", 1, 15), false)),
        RiskTier.Read, false);

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var window = TimeSpan.FromSeconds(Int(args, "seconds", 2));
        var sample = await new PerformanceSampler(s.Performance, s.Delay).SampleAsync(window, ct).ConfigureAwait(false);
        var drive = s.Drives.Get(s.SystemDriveLetter);
        double? freePct = drive is { Ready: true, TotalBytes: > 0 } ? Math.Round(100.0 * drive.AvailableToUserBytes / drive.TotalBytes, 1) : null;
        var d = PerformanceAnalyzer.Analyze(sample, s.Performance.Describe, freePct, Int(args, "top", 5));
        var state = new JsonObject
        {
            ["measuredAt"] = PcServices.Iso(sample.MeasuredAt),
            ["windowSeconds"] = Math.Round(sample.Window.TotalSeconds, 2),
            ["cpuBusyPercent"] = sample.CpuBusyPercent,
            ["cpuUnattributedPercent"] = sample.UnattributedCpuPercent,
            ["processesWithoutCpuReading"] = sample.ProcessesWithoutCpu,
            ["memory"] = new JsonObject { ["totalBytes"] = sample.TotalMemoryBytes, ["availableBytes"] = sample.AvailableMemoryBytes, ["usedPercent"] = sample.MemoryUsedPercent },
            ["diskActivePercent"] = sample.DiskActivePercent,
            ["systemDrive"] = drive is null ? null : new JsonObject { ["drive"] = s.SystemDriveLetter + ":", ["freeBytes"] = drive.AvailableToUserBytes, ["totalBytes"] = drive.TotalBytes, ["freePercent"] = freePct },
            ["logicalCores"] = sample.LogicalCores,
            ["uptimeHours"] = sample.Uptime is { } u ? Math.Round(u.TotalHours, 1) : null,
            ["os"] = sample.OsDescription,
            ["processesSeen"] = sample.Processes.Count,
            ["topByCpu"] = Apps(d.TopByCpu),
            ["topByMemory"] = Apps(d.TopByMemory),
            ["topByDisk"] = Apps(d.TopByDisk),
            ["notResponding"] = Apps(d.NotResponding),
            ["findings"] = Findings(d.Findings),
            ["untrusted"] = true,
            ["note"] = "Only 'measured' findings are facts. 'possible' findings are explanations that fit the numbers, not proven causes; 'suggestion' is something the user can do. Memory is working set (can include shared memory). Nothing was changed.",
        };
        return ToolResult.Ok(state, Speak(d), verified: true);
    }

    internal static JsonArray Apps(IEnumerable<AppUsage> list) => new(list.Select(a => (JsonNode)new JsonObject
    {
        ["name"] = a.Name, ["program"] = a.ImageName, ["processes"] = a.Processes, ["cpuPercent"] = a.CpuPercent,
        ["memoryBytes"] = a.WorkingSetBytes, ["memoryReadable"] = PerformanceAnalyzer.Gb(a.WorkingSetBytes),
        ["diskBytesPerSecond"] = a.DiskBytesPerSecond is { } io ? Math.Round(io) : null, ["notResponding"] = a.AnyNotResponding,
    }).ToArray());

    internal static JsonArray Findings(IEnumerable<Finding> list) => new(list.Select(f => (JsonNode)new JsonObject
    { ["kind"] = f.Kind switch { FindingKind.Measured => "measured", FindingKind.Possible => "possible", _ => "suggestion" }, ["topic"] = f.Topic, ["text"] = f.Text }).ToArray());

    private static string Speak(PerformanceDiagnosis d)
    {
        var s = d.Sample;
        var parts = new List<string>();
        var overall = new List<string>();
        if (s.CpuBusyPercent is { } c) overall.Add($"the processor was {c:0}% busy");
        if (s.MemoryUsedPercent is { } m) overall.Add($"memory is {m:0}% in use");
        if (s.DiskActivePercent is { } dk) overall.Add($"the disk was {dk:0}% busy");
        parts.Add($"I measured for {s.Window.TotalSeconds:0.#} seconds at {PcServices.Stamp(s.MeasuredAt)}: " + (overall.Count > 0 ? string.Join(", ", overall) : "overall numbers weren't available") + ".");
        if (d.TopByCpu.FirstOrDefault() is { CpuPercent: >= 5 } top && PerformanceAnalyzer.NamesTheLoad(top, s.CpuBusyPercent ?? top.CpuPercent, s.UnattributedCpuPercent ?? 0))
            parts.Add($"{top.Name} is using the most processor ({top.CpuPercent:0}%).");
        else if (s.UnattributedCpuPercent is >= PerformanceAnalyzer.UnattributedNote and var un)
            parts.Add($"{un:0}% of the processor use couldn't be matched to a program I can read.");
        if (d.TopByMemory.FirstOrDefault() is { } mem) parts.Add($"{mem.Name} is using the most memory ({PerformanceAnalyzer.Gb(mem.WorkingSetBytes)}).");
        foreach (var h in d.NotResponding.Take(2)) parts.Add($"{h.Name} isn't responding.");
        var possible = d.Findings.Where(f => f.Kind == FindingKind.Possible).Take(2).Select(f => f.Text);
        parts.AddRange(possible);
        return string.Join(" ", parts);
    }
}

/// <summary>pc_folder_sizes — which folders use the space, inside the allowed folders only.</summary>
public sealed class PcFolderSizesTool(FileScope scope, TimeProvider time) : FileOpsToolBase(scope)
{
    public override ToolDefinition Definition { get; } = new(
        "pc_folder_sizes",
        "Measure how much disk space each sub-folder of one allowed folder uses (Desktop, Documents, Downloads, Pictures, Music, Videos or a folder inside them), largest first. Bounded scan; hidden, system and linked items are skipped. No changes.",
        Schema.Object(
            ("path", Schema.Str("Folder, e.g. 'Downloads' or 'Documents\\\\Projects'", null, 400), true),
            ("max", Schema.Int("Maximum sub-folders to list (default 10)", 1, 50), false)),
        RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!Scope.TryResolve(Str(args, "path"), out var dir, out var err)) return ValueTask.FromResult(ToolResult.Fail("path_not_allowed", err));
        if (!Directory.Exists(dir)) return ValueTask.FromResult(ToolResult.Fail("not_found", $"I couldn't find the folder {Path.GetFileName(dir)}."));
        var r = FolderSizer.Measure(dir, Scope.Policy(), time, ct);
        var max = Int(args, "max", 10);
        var state = new JsonObject
        {
            ["folder"] = dir,
            ["measuredAt"] = PcServices.Iso(r.MeasuredAt),
            ["totalBytes"] = r.TotalBytes, ["totalReadable"] = Bytes.Format(r.TotalBytes), ["totalFiles"] = r.TotalFiles,
            ["looseFiles"] = r.LooseFiles, ["looseFileBytes"] = r.LooseFileBytes,
            ["folders"] = new JsonArray(r.Children.Take(max).Select(c => (JsonNode)new JsonObject
            { ["name"] = c.Name, ["bytes"] = c.Bytes, ["readable"] = Bytes.Format(c.Bytes), ["files"] = c.Files, ["incomplete"] = c.Incomplete }).ToArray()),
            ["moreFolders"] = Math.Max(0, r.Children.Count - max),
            ["incomplete"] = r.Incomplete,
            ["skippedEntries"] = r.SkippedEntries,
            ["untrusted"] = true,
        };
        var name = Path.GetFileName(dir);
        var msg = r.TotalFiles == 0 ? $"{name} has no files I can measure." :
            $"{name} uses {Bytes.Spoken(r.TotalBytes)}" + (r.Children.FirstOrDefault(c => c.Bytes > 0) is { } big ? $"; the biggest folder is {big.Name} with {Bytes.Spoken(big.Bytes)}." : ".")
            + (r.Incomplete ? " The folder is large, so I stopped counting part-way; the real total is higher." : "");
        return ValueTask.FromResult(ToolResult.Ok(state, msg, true));
    }
}

/// <summary>pc_list_startup_apps — read-only listing of what starts with Windows, with current memory use where running.</summary>
public sealed class PcListStartupAppsTool(PcServices s) : ToolBase
{
    public const string HowToChange = "To stop an app starting with Windows, open Settings › Apps › Startup and switch it off (or Task Manager › Startup apps). You can switch it back on any time. VoxStride doesn't change startup settings itself.";

    public override ToolDefinition Definition { get; } = new(
        "pc_list_startup_apps",
        "List the programs that start with Windows (registry Run keys and Startup folders, read-only): name, where it is registered, on/off, publisher, whether it is running now and its current memory. Flags unknown items. Never changes startup settings; explains how the user can.",
        Schema.Object(), RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var items = s.Startup.Read();
        var at = s.Time.GetUtcNow();
        var snap = s.Performance.Take();
        var mem = snap.Processes.GroupBy(p => FriendlyNames.Stem(p.ImageName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Bytes: g.Sum(p => p.WorkingSetBytes), Count: g.Count()), StringComparer.OrdinalIgnoreCase);
        var arr = new JsonArray();
        var unknown = new List<string>();
        var running = new List<(string Name, long Bytes)>();
        foreach (var i in items.OrderByDescending(i => i.Enabled != false).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = FriendlyNames.Clean(i.Name);
            var exeStem = i.ExecutablePath is { } p ? FriendlyNames.Stem(p.Split('\\', '/').Last()) : null;
            var live = exeStem is not null && mem.TryGetValue(exeStem, out var m) ? m : ((long Bytes, int Count)?)null;
            var why = UnknownReason(i);
            if (why is not null) unknown.Add(name);
            if (live is { } l) running.Add((name, l.Bytes));
            arr.Add(new JsonObject
            {
                ["name"] = name, ["source"] = i.Source, ["enabled"] = i.Enabled,
                ["publisher"] = i.Publisher is { } pub ? FriendlyNames.Clean(pub) : null,
                ["executable"] = PcServices.Redact(i.ExecutablePath), ["executableExists"] = i.ExecutableExists,
                ["fileModified"] = i.ModifiedUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["runningNow"] = live is not null, ["memoryBytesNow"] = live?.Bytes, ["memoryReadableNow"] = live is { } x ? PerformanceAnalyzer.Gb(x.Bytes) : null,
                ["unknown"] = why is not null, ["unknownReason"] = why,
            });
        }
        var enabled = items.Count(i => i.Enabled != false);
        var state = new JsonObject
        {
            ["measuredAt"] = PcServices.Iso(at), ["count"] = items.Count, ["enabled"] = enabled, ["items"] = arr,
            ["howToChange"] = HowToChange,
            ["note"] = "Memory is what each app uses right now, not its effect on start-up time (Windows' own start-up impact rating isn't available here). Nothing was changed.",
            ["untrusted"] = true,
        };
        var msg = items.Count == 0 ? "I didn't find any apps set to start with Windows." : $"{items.Count} app{(items.Count == 1 ? "" : "s")} are set to start with Windows ({enabled} switched on).";
        if (running.OrderByDescending(r => r.Bytes).FirstOrDefault() is { Name: not null } top) msg += $" Of those running now, {top.Name} uses the most memory ({PerformanceAnalyzer.Gb(top.Bytes)}).";
        if (unknown.Count > 0) msg += $" I couldn't identify {unknown.Count}: {string.Join(", ", unknown.Take(3))}.";
        msg += " If you want one to stop starting automatically, switch it off in Settings › Apps › Startup; I can open that page for you.";
        return ValueTask.FromResult(ToolResult.Ok(state, msg, true));
    }

    internal static string? UnknownReason(StartupItem i) =>
        i.ExecutablePath is null ? "the command doesn't name a program file"
        : !i.ExecutableExists ? "its program file is missing"
        : string.IsNullOrWhiteSpace(i.Publisher) ? "the program has no publisher information"
        : null;
}

/// <summary>pc_list_installed_apps — read-only inventory from the uninstall registrations.</summary>
public sealed class PcListInstalledAppsTool(PcServices s) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "pc_list_installed_apps",
        "List installed desktop programs (read-only, from Windows' uninstall registrations): name, publisher, version, install date, size, and an appId for pc_uninstall_app. Optional name filter and sort. Store apps may not appear. No changes.",
        Schema.Object(
            ("query", Schema.Str("Optional name or publisher fragment", null, 80), false),
            ("sort", Schema.Str("Sort order (default name)", null, 10, "name", "size", "recent"), false),
            ("max", Schema.Int("Maximum apps to return (default 25)", 1, 100), false)),
        RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var all = s.Apps.Read();
        var q = Str(args, "query").Trim();
        IEnumerable<InstalledApp> hits = all;
        if (q.Length > 0) hits = hits.Where(a => a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (a.Publisher?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        hits = Str(args, "sort", "name") switch
        {
            "size" => hits.OrderByDescending(a => a.EstimatedSizeBytes ?? -1),
            "recent" => hits.OrderByDescending(a => a.InstallDate ?? DateOnly.MinValue),
            _ => hits.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
        };
        var list = hits.ToList();
        var max = Int(args, "max", 25);
        var arr = new JsonArray(list.Take(max).Select(a => (JsonNode)new JsonObject
        {
            ["appId"] = a.Id, ["name"] = FriendlyNames.Clean(a.Name), ["publisher"] = a.Publisher is { } p ? FriendlyNames.Clean(p) : null,
            ["version"] = a.Version is { } v ? FriendlyNames.Clean(v) : null, ["installDate"] = a.InstallDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["sizeBytes"] = a.EstimatedSizeBytes, ["sizeReadable"] = a.EstimatedSizeBytes is { } b ? Bytes.Format(b) : null, ["scope"] = a.Scope,
            ["canUninstallHere"] = UninstallCommandParser.LooksSupported(a, s.Uninstall) && !PcUninstallAppTool.IsSelf(a, s),
        }).ToArray());
        var state = new JsonObject
        {
            ["measuredAt"] = PcServices.Iso(s.Time.GetUtcNow()), ["total"] = all.Count, ["matches"] = list.Count, ["returned"] = arr.Count, ["apps"] = arr,
            ["note"] = "Sizes are the publisher's own estimate from the registration, not measured. Microsoft Store apps may be missing; see Settings › Apps › Installed apps.",
            ["untrusted"] = true,
        };
        var msg = q.Length > 0
            ? list.Count == 0 ? $"I didn't find an installed app matching {q}." : $"I found {list.Count} installed app{(list.Count == 1 ? "" : "s")} matching {q}" + (list.Count <= 3 ? ": " + string.Join(", ", list.Select(a => FriendlyNames.Clean(a.Name))) + "." : ".")
            : $"There are {all.Count} desktop programs installed.";
        return ValueTask.FromResult(ToolResult.Ok(state, msg, true));
    }
}

/// <summary>pc_check_network — local, fixed-endpoint connectivity diagnosis.</summary>
public sealed class PcCheckNetworkTool(PcServices s) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "pc_check_network",
        "Check why the internet is slow or disconnected: connected adapters, the router (default gateway), name lookup and a fixed Windows connectivity test page, each with a timeout. Separates measured results from possible explanations. No speed test and no changes to network settings.",
        Schema.Object(), RiskTier.Read, false);

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var r = await new NetworkDiagnosis(s.Network, s.Time).RunAsync(ct).ConfigureAwait(false);
        static JsonObject P(ProbeResult p) => new() { ["status"] = p.Status.ToString().ToLowerInvariant(), ["ms"] = p.Milliseconds is { } m ? Math.Round(m) : null, ["detail"] = p.Detail };
        var state = new JsonObject
        {
            ["measuredAt"] = PcServices.Iso(r.MeasuredAt),
            ["verdict"] = r.Verdict.ToString(),
            ["adapters"] = new JsonArray(r.Adapters.Select(a => (JsonNode)new JsonObject
            { ["name"] = FriendlyNames.Clean(a.Name), ["kind"] = a.Kind, ["up"] = a.Up, ["linkBitsPerSecond"] = a.SpeedBitsPerSecond, ["hasAddress"] = a.HasIpv4Address, ["hasGateway"] = a.HasGateway, ["dnsServers"] = a.DnsServers }).ToArray()),
            ["gateway"] = P(r.Gateway), ["nameLookup"] = P(r.Dns), ["internetTestPage"] = P(r.Internet),
            ["endpointsContacted"] = new JsonArray("default gateway (ping)", NetworkDiagnosis.ConnectTestHost + " (DNS)", NetworkDiagnosis.ConnectTestUrl),
            ["findings"] = PcCheckPerformanceTool.Findings(r.Findings),
            ["note"] = "Only 'measured' findings are facts. No speed test was run and no network setting was changed.",
            ["untrusted"] = true,
        };
        var lead = r.Verdict switch
        {
            NetworkVerdict.Ok => "Your internet connection is working right now.",
            NetworkVerdict.OkButSlow => "Your internet is connected, but it answered slowly.",
            NetworkVerdict.NoAdapter => "You're not connected to any network.",
            NetworkVerdict.NoGateway => "You're connected to a network, but it hasn't given this PC a router address.",
            NetworkVerdict.GatewayUnreachable => "This PC can't reach your router.",
            NetworkVerdict.DnsFailure => "Your router is reachable, but website names can't be looked up.",
            NetworkVerdict.InternetUnreachable => "Your network is up, but the internet isn't reachable.",
            _ => "The network answered, but not the way the internet should; it may need a sign-in page.",
        };
        var next = r.Findings.FirstOrDefault(f => f.Kind == FindingKind.Possible)?.Text;
        return ToolResult.Ok(state, $"{lead} (checked at {PcServices.Stamp(r.MeasuredAt)})" + (next is null ? "" : " " + next), true);
    }
}

/// <summary>pc_power_status — battery and power source.</summary>
public sealed class PcPowerStatusTool(PcServices s) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "pc_power_status",
        "Read the battery and power state: plugged in or on battery, battery percent, charging, estimated time left and whether battery saver is on. No changes.",
        Schema.Object(), RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var p = s.Power.Read();
        var at = s.Time.GetUtcNow();
        var state = new JsonObject
        {
            ["measuredAt"] = PcServices.Iso(at), ["onAcPower"] = p.OnAcPower, ["batteryPresent"] = p.BatteryPresent, ["batteryPercent"] = p.BatteryPercent,
            ["charging"] = p.Charging, ["remainingMinutes"] = p.Remaining is { } r ? (int)r.TotalMinutes : null, ["batterySaverOn"] = p.BatterySaverOn,
        };
        string msg;
        if (!p.BatteryPresent) msg = "This PC has no battery" + (p.OnAcPower == true ? "; it's running on mains power." : ".");
        else
        {
            msg = p.BatteryPercent is { } pct ? $"The battery is at {pct}%" : "The battery level isn't available";
            msg += p.OnAcPower == true ? (p.Charging == true ? " and charging." : " and plugged in.") : p.OnAcPower == false ? " and running on battery." : ".";
            if (p.OnAcPower == false && p.Remaining is { } rem && rem > TimeSpan.Zero) msg += $" Windows estimates about {(rem.TotalHours >= 1 ? $"{rem.TotalHours:0.#} hours" : $"{rem.TotalMinutes:0} minutes")} left.";
            if (p.BatterySaverOn == true) msg += " Battery saver is on, which can make the PC slower.";
        }
        return ValueTask.FromResult(ToolResult.Ok(state, msg, true));
    }
}

// ============================ scoped cleanup (Recycle Bin only) ============================

/// <summary>pc_cleanup_preview — byte-counted candidates from well-known safe places, plus the Recycle Bin's size.</summary>
public sealed class PcCleanupPreviewTool(PcServices s, FileScope scope, IKnownFolders folders, PcCleanupPlanner planner) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "pc_cleanup_preview",
        "Show what could safely be removed to free space, measured in bytes: old temporary files, old installer files in Downloads, exact duplicate copies in Downloads (the original is kept), and how much the Recycle Bin holds. Returns a manifestId for pc_cleanup_apply. No changes.",
        Schema.Object(("installerMinAgeDays", Schema.Int("Only installers not changed for this many days (default 30)", 1, 3650), false)),
        RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        string? downloads = scope.TryResolve("Downloads", out var dl, out _) ? dl : null;
        var bin = s.RecycleBin.Query();
        var m = planner.Plan(folders.Resolve(KnownFolder.Temp), downloads, scope.Policy(), Int(args, "installerMinAgeDays", 30), bin, ct);
        s.Cleanups.Put(m);
        var cats = new JsonObject();
        foreach (var c in CleanupCategories.All)
        {
            if (m.UnavailableCategories.Contains(c)) { cats[c] = new JsonObject { ["available"] = false, ["reason"] = c == CleanupCategories.Temp ? "temp folder not found" : "Downloads isn't one of the folders VoxStride may use" }; continue; }
            var items = m.Items.Where(i => i.Category == c).ToList();
            cats[c] = new JsonObject
            {
                ["available"] = true, ["files"] = items.Count, ["bytes"] = items.Sum(i => i.Length), ["readable"] = Bytes.Format(items.Sum(i => i.Length)),
                ["examples"] = new JsonArray(items.OrderByDescending(i => i.Length).Take(10).Select(i => (JsonNode)new JsonObject
                { ["name"] = Path.GetFileName(i.Path), ["bytes"] = i.Length, ["reason"] = i.Reason, ["keptCopy"] = i.KeptCopyPath is { } k ? Path.GetFileName(k) : null }).ToArray()),
            };
        }
        var total = m.Items.Sum(i => i.Length);
        var state = new JsonObject
        {
            ["manifestId"] = m.ManifestId, ["measuredAt"] = PcServices.Iso(m.CreatedAt), ["categories"] = cats,
            ["totalFiles"] = m.Items.Count, ["totalBytes"] = total, ["totalReadable"] = Bytes.Format(total),
            ["recycleBin"] = bin is null ? null : new JsonObject { ["bytes"] = bin.Bytes, ["items"] = bin.Items, ["readable"] = Bytes.Format(bin.Bytes) },
            ["scanIncomplete"] = m.Truncated,
            ["note"] = "Sizes are measured from the files now. Chosen files go to the Recycle Bin (restorable); space is freed only when the user empties the Recycle Bin, which VoxStride never does. 'Old installers' are judged by file type and age only, so a portable program the user runs straight from Downloads can be listed: show the list before removing. Browser caches are cleared with the browser's own 'clear browsing data' option.",
            ["untrusted"] = true,
        };
        var parts = CleanupCategories.All.Where(c => !m.UnavailableCategories.Contains(c))
            .Select(c => (c, n: m.Items.Count(i => i.Category == c), b: m.Items.Where(i => i.Category == c).Sum(i => i.Length))).Where(x => x.n > 0)
            .Select(x => $"{CleanupCategories.Describe(x.c)}: {x.n} file{(x.n == 1 ? "" : "s")}, {Bytes.Spoken(x.b)}").ToList();
        var msg = parts.Count == 0 ? "I didn't find anything that's safe to remove in your temp and Downloads folders." : "Here's what could go: " + string.Join("; ", parts) + ". Tell me which of these to move to the Recycle Bin.";
        if (m.Items.Any(i => i.Category == CleanupCategories.OldInstallers)) msg += " The old installers are judged by type and age only, so check none of them is a program you run directly from Downloads.";
        if (bin is { Bytes: > 0 }) msg += $" Your Recycle Bin already holds {Bytes.Spoken(bin.Bytes)}; emptying it yourself frees that space.";
        return ValueTask.FromResult(ToolResult.Ok(state, msg, true));
    }
}

/// <summary>pc_cleanup_apply — moves the user's chosen categories of a preview to the Recycle Bin (never deletes).</summary>
public sealed class PcCleanupApplyTool(PcServices s, FileScope scope, IFileRemover remover) : ToolBase
{
    public const string Operation = "pc.cleanup_recycle";

    public override ToolDefinition Definition { get; } = new(
        "pc_cleanup_apply",
        "Move the chosen categories from a pc_cleanup_preview to the Recycle Bin (never a permanent delete). The user approves the exact file list. Each file is re-checked first; changed, in-use or no-longer-duplicate files are left alone. Reports bytes moved, measured.",
        Schema.Object(
            ("manifestId", Schema.Str("manifestId from pc_cleanup_preview", "^pc-[0-9a-f]{12}$", 15), true),
            ("categories", Schema.Array("Categories the user chose", Schema.Str("Category", null, 24, CleanupCategories.All), 3), true),
            ("excludeFiles", Schema.Array("File names or paths the user wants kept", Schema.Str("File", null, 400), 100), false)),
        RiskTier.Moderate, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!remover.SupportsRecycle) return ValueTask.FromResult(ToolValidation.Invalid("recycle_unavailable", "The Recycle Bin isn't available, and I don't delete files permanently."));
        var m = s.Cleanups.Get(Str(args, "manifestId"));
        if (m is null) return ValueTask.FromResult(ToolValidation.Invalid("manifest_unknown", "That preview expired. Let me look again first."));
        var cats = (args["categories"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).Distinct(StringComparer.Ordinal).ToList();
        if (cats.Count == 0) return ValueTask.FromResult(ToolValidation.Invalid("no_category", "Say which kind of files to remove."));
        var exclude = (args["excludeFiles"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToList();
        bool Excluded(string p) => exclude.Any(e => string.Equals(e, p, StringComparison.OrdinalIgnoreCase) || string.Equals(e, Path.GetFileName(p), StringComparison.OrdinalIgnoreCase));
        var chosen = m.Items.Where(i => cats.Contains(i.Category) && !Excluded(i.Path)).ToList();
        var leftAlone = new List<string>();
        // never remove every copy: a duplicate whose kept copy is also chosen (e.g. as an old installer) stays
        var chosenPaths = new HashSet<string>(chosen.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var d in chosen.Where(i => i.KeptCopyPath is { } k && chosenPaths.Contains(k)).ToList())
        { chosen.Remove(d); leftAlone.Add($"Kept: {Path.GetFileName(d.Path)} (its original is also chosen, so this copy stays)"); }
        // never a silent permanent delete: items too big for the Recycle Bin, or on a drive without one, stay (review U6-3)
        foreach (var i in chosen.ToList())
            if (!remover.CanRecycle(i.Path, i.Length, out var why)) { chosen.Remove(i); leftAlone.Add($"Kept: {Path.GetFileName(i.Path)} ({why}, so it would be deleted permanently)"); }
        if (chosen.Count == 0) return ValueTask.FromResult(ToolValidation.Invalid("nothing_to_do", leftAlone.Count > 0 ? "Nothing there can go to the Recycle Bin: " + string.Join("; ", leftAlone.Take(3)) : "There's nothing in those categories to remove."));
        ctx.Items["manifest"] = m;
        ctx.Items["chosen"] = chosen;
        var lines = new List<string>();
        foreach (var g in chosen.GroupBy(i => i.Category))
            lines.Add($"{CleanupCategories.Describe(g.Key)}: {g.Count()} file(s), {Bytes.Format(g.Sum(i => i.Length))}");
        lines.AddRange(chosen.Take(30).Select(i => i.Path + (i.KeptCopyPath is { } k ? $"  (copy of {Path.GetFileName(k)}, which stays)" : "")));
        if (chosen.Count > 30) lines.Add($"…and {chosen.Count - 30} more");
        lines.AddRange(leftAlone.Take(10));
        lines.Add("They go to the Recycle Bin, where you can restore them. Disk space is freed only when you empty the Recycle Bin yourself.");
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, Operation, PcCleanupPlanner.Digest(chosen),
            $"Move {chosen.Count} file{(chosen.Count == 1 ? "" : "s")} ({Bytes.Format(chosen.Sum(i => i.Length))}) to the Recycle Bin", lines, RiskTier.Moderate)));
    }

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var m = (PcCleanupManifest)ctx.Items["manifest"];
        var chosen = (List<PcCleanupItem>)ctx.Items["chosen"];
        if (ctx.Approval is null || ctx.Approval.ManifestDigest != PcCleanupPlanner.Digest(chosen)) return ValueTask.FromResult(ToolResult.Fail("approval_mismatch", "The approval doesn't match this list."));
        s.Cleanups.Consume(m.ManifestId);
        var binBefore = s.RecycleBin.Query();
        var letter = PreviewTempCleanupTool.DriveLetterOf(chosen[0].Path);
        var freeBefore = s.Drives.Get(letter)?.AvailableToUserBytes;
        var userPolicy = scope.Policy();
        var done = new List<string>();
        long bytes = 0;
        var problems = new JsonArray();
        var keptChecked = new List<string>();
        var budget = new HashBudget(s.RehashMaxBytes, s.RehashMaxTime);
        foreach (var i in chosen)
        {
            ctx.EnsureCanWrite(ct);
            var policy = i.Category == CleanupCategories.Temp && m.CategoryRoots.TryGetValue(CleanupCategories.Temp, out var t) ? PcCleanupPlanner.TempPolicy(t) : userPolicy;
            var why = Recheck(i, policy, budget, ct);
            if (why is null && !remover.CanRecycle(i.Path, i.Length, out var nope)) why = nope + ", so it would be deleted permanently";
            if (why is not null) { problems.Add(new JsonObject { ["path"] = i.Path, ["reason"] = why }); continue; }
            try
            {
                remover.Remove(i.Path, recycle: true);
                if (File.Exists(i.Path)) { problems.Add(new JsonObject { ["path"] = i.Path, ["reason"] = "still in place after the Recycle Bin call" }); continue; }
                done.Add(i.Path); bytes += i.Length;
                if (i.KeptCopyPath is { } k) keptChecked.Add(k);
            }
            catch (RecycleRefusedException ex) { problems.Add(new JsonObject { ["path"] = i.Path, ["reason"] = ex.Message }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { problems.Add(new JsonObject { ["path"] = i.Path, ["reason"] = ex is UnauthorizedAccessException ? "access denied" : "in use or locked" }); }
        }
        ctx.Items["kept"] = keptChecked;
        ctx.Items["recycledBytes"] = bytes;
        var binAfter = s.RecycleBin.Query();
        var freeAfter = s.Drives.Get(letter)?.AvailableToUserBytes;
        var state = new JsonObject
        {
            ["recycledFiles"] = done.Count, ["recycledBytes"] = bytes, ["recycledReadable"] = Bytes.Format(bytes), ["planned"] = chosen.Count,
            ["leftAlone"] = problems,
            ["recycleBinBytesBefore"] = binBefore?.Bytes, ["recycleBinBytesAfter"] = binAfter?.Bytes,
            ["recycleBinGrowthBytes"] = binBefore is not null && binAfter is not null ? binAfter.Bytes - binBefore.Bytes : null,
            ["driveFreeBefore"] = freeBefore, ["driveFreeAfter"] = freeAfter,
            ["note"] = "Recycled files still use disk space until the Recycle Bin is emptied. recycledBytes counts only files confirmed gone from their folder.",
        };
        var outcome = done.Count == chosen.Count ? ToolOutcome.Success : done.Count > 0 ? ToolOutcome.Partial : ToolOutcome.Failure;
        var msg = done.Count == 0 ? "I couldn't move any of those files; they changed or were in use, so I left them." :
            $"I moved {done.Count} file{(done.Count == 1 ? "" : "s")} ({Bytes.Spoken(bytes)}) to the Recycle Bin. The space comes back when you empty the Recycle Bin; until then you can restore them."
            + (problems.Count > 0 ? $" {problems.Count} were left alone because they changed or were in use." : "");
        return ValueTask.FromResult(new ToolResult(outcome, state, done.Count == 0 ? "nothing_recycled" : null, msg, false, false, done, null, TimeSpan.Zero));
    }

    /// <summary>S-06 re-check immediately before each effect: still allowed, unchanged, not a link, and for duplicates
    /// the kept copy still exists with identical content (so the last copy is never recycled).</summary>
    internal static string? Recheck(PcCleanupItem i, PathPolicy policy, HashBudget budget, CancellationToken ct)
    {
        if (policy.Check(i.Path, out _) != PathDecision.Allowed) return "no longer in an allowed folder";
        var f = new FileInfo(i.Path);
        if (!f.Exists) return "already gone";
        if ((f.Attributes & FileAttributes.ReparsePoint) != 0 || f.LinkTarget is not null) return "became a link";
        if (f.Length != i.Length || f.LastWriteTimeUtc != i.LastWriteUtc) return "changed since the preview";
        if (i.Category == CleanupCategories.Duplicates)
        {
            if (i.KeptCopyPath is not { } k || i.Sha256 is null) return "no kept copy recorded";
            var kept = new FileInfo(k);
            if (!kept.Exists || kept.Length != i.Length || (kept.Attributes & FileAttributes.ReparsePoint) != 0) return "the original copy changed or is gone";
            var hk = PcCleanupPlanner.Hash(k, budget, ct);
            var hi = hk is null ? null : PcCleanupPlanner.Hash(i.Path, budget, ct);
            if (budget.Exhausted) return "too large to re-check in time; left in place";
            if (!string.Equals(hk, i.Sha256, StringComparison.Ordinal) || !string.Equals(hi, i.Sha256, StringComparison.Ordinal))
                return "no longer an identical copy";
        }
        return null;
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var gone = result.ChangedResources.All(p => !File.Exists(p));
        var kept = ctx.Items.TryGetValue("kept", out var k) ? ((List<string>)k).All(File.Exists) : true;
        // the files must have arrived in the Recycle Bin, not just disappeared (a permanent delete looks the same from
        // the folder): the bin grew by at least the bytes recycled
        var recycled = ctx.Items.TryGetValue("recycledBytes", out var rb) ? (long)rb : 0;
        var before = result.ObservedState?["recycleBinBytesBefore"]?.GetValue<long?>();
        var after = s.RecycleBin.Query()?.Bytes;
        var inBin = before is not null && after is not null && after.Value - before.Value >= recycled;
        var ok = gone && kept && inBin && result.ChangedResources.Count > 0;
        return ValueTask.FromResult(new ToolVerification(ok, ok ? result.Outcome : ToolOutcome.Partial,
            ok ? null : !gone ? "Some files are still in their folder." : !kept ? "An original copy is missing."
            : !inBin ? "I couldn't confirm the files are in the Recycle Bin (its size didn't grow by the amount moved)." : null));
    }
}

// ============================ hand-offs: settings and uninstallers ============================

/// <summary>pc_open_settings_page — opens one fixed Windows Settings page so the user can make a change themselves.</summary>
public sealed class PcOpenSettingsPageTool(PcServices s) : ToolBase
{
    public const string Operation = "pc.open_settings";

    public override ToolDefinition Definition { get; } = new(
        "pc_open_settings_page",
        "Open a Windows Settings page (startup apps, installed apps, storage, power, battery saver, network, Wi-Fi, Windows Update, default apps, about) so the USER can make a change. VoxStride never changes the setting itself. The user approves opening it.",
        Schema.Object(("page", Schema.Str("Which page", null, 24, SettingsPages.Keys), true)),
        RiskTier.LowReversible, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!SettingsPages.Pages.TryGetValue(Str(args, "page"), out var page)) return ValueTask.FromResult(ToolValidation.Invalid("unknown_page", "I can't open that page."));
        ctx.Items["page"] = page;
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, Operation, RunAuthority.HashTranscript(page.Uri),
            $"Open {page.Title}", [$"Windows Settings opens on {page.Title}.", "I won't change anything there; you make any change yourself."], RiskTier.LowReversible)));
    }

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var (uri, title) = ((string, string))ctx.Items["page"];
        ctx.EnsureCanWrite(ct);
        ctx.Items["launchedUtc"] = s.Time.GetUtcNow().UtcDateTime;
        if (!s.Settings.Open(uri)) return ValueTask.FromResult(ToolResult.Fail("open_failed", $"Windows didn't open {title}. You can open it from the Start menu: {title}."));
        return ValueTask.FromResult(ToolResult.Ok(new JsonObject { ["page"] = title }, $"I've opened {title}. Make the change there yourself; I won't touch it.", false));
    }

    /// <summary>Verified only when a Settings window started after the request (review U6-6): if Settings was already
    /// open, Windows switches its page but that can't be confirmed, so the result stays unverified.</summary>
    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var check = await s.Settings.CheckAsync((DateTime)ctx.Items["launchedUtc"], ct).ConfigureAwait(false);
        return check switch
        {
            SettingsWindowCheck.OpenedNow => new ToolVerification(true, result.Outcome),
            SettingsWindowCheck.AlreadyOpen => new ToolVerification(false, ToolOutcome.Partial, "Settings was already open; I asked it to show the page but couldn't confirm it switched."),
            _ => new ToolVerification(false, ToolOutcome.Unknown, "The Settings window didn't appear."),
        };
    }
}

/// <summary>pc_uninstall_app — starts an installed app's OWN uninstaller after explicit approval, then checks the inventory.</summary>
public sealed class PcUninstallAppTool(PcServices s) : ToolBase
{
    public const string Operation = "pc.uninstall_app";

    public override ToolDefinition Definition { get; } = new(
        "pc_uninstall_app",
        "Start an installed app's own uninstaller (appId from pc_list_installed_apps) after the user approves the exact app and program. The user completes the uninstaller's steps; Windows may ask for permission. Afterwards check with pc_check_uninstall. Never silent, never elevated by VoxStride, never removes other apps or dependencies.",
        Schema.Object(("appId", Schema.Str("appId from pc_list_installed_apps", "^app-[0-9a-f]{12}$", 16), true)),
        RiskTier.High, true);

    /// <summary>VoxStride itself: by name, install folder or an uninstaller inside its own folder (review U6-11).</summary>
    internal static bool IsSelf(InstalledApp app, PcServices s)
    {
        if (app.Name.Contains("VoxStride", StringComparison.OrdinalIgnoreCase)) return true;
        var self = s.SelfInstallDirectory.TrimEnd('\\', '/');
        if (self.Length < 4) return false;
        bool Under(string? p) => p is { Length: > 3 } && UninstallCommandParser.IsUnder(p.Trim().Trim('"').TrimEnd('\\', '/'), self);
        return Under(app.InstallLocation) || Under(CommandLines.Executable(app.UninstallCommand));
    }

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var app = s.Apps.Read().FirstOrDefault(a => a.Id == Str(args, "appId"));
        if (app is null) return ValueTask.FromResult(ToolValidation.Invalid("app_not_found", "That app isn't in the installed list any more. Let me list the apps again."));
        if (IsSelf(app, s))
            return ValueTask.FromResult(ToolValidation.Invalid("self_uninstall", "I can't uninstall myself. You can remove VoxStride from Settings › Apps › Installed apps."));
        if (!UninstallCommandParser.TryPlan(app, s.Uninstall, out var plan, out var reason))
            return ValueTask.FromResult(ToolValidation.Invalid("uninstall_unsupported", reason + " You can remove it from Settings › Apps › Installed apps; I can open that page for you."));
        string? msiName = null;
        if (plan.WindowsInstaller)
        {
            msiName = s.MsiProductName(plan.ProductCode!);
            if (string.IsNullOrWhiteSpace(msiName))
                return ValueTask.FromResult(ToolValidation.Invalid("uninstall_unsupported", "Windows Installer doesn't recognise this app's product code, so I won't run it. You can remove it from Settings › Apps › Installed apps."));
        }
        var print = s.FileFingerprint(plan.Executable);
        if (print is null) return ValueTask.FromResult(ToolValidation.Invalid("uninstall_unsupported", "The uninstaller file couldn't be read."));
        ctx.Items["app"] = app;
        ctx.Items["plan"] = plan;
        ctx.Items["print"] = print.Value;
        var name = FriendlyNames.Clean(app.Name);
        var lines = new List<string>
        {
            $"App: {name}" + (app.Version is { } v ? $" {FriendlyNames.Clean(v)}" : ""),
            $"Publisher: {(app.Publisher is { } p ? FriendlyNames.Clean(p) : "unknown")}",
            app.EstimatedSizeBytes is { } b ? $"Size (publisher's estimate): {Bytes.Format(b)}" : "Size: unknown",
        };
        if (msiName is not null) lines.Add($"Windows Installer product: {FriendlyNames.Clean(msiName)} {plan.ProductCode}");
        lines.Add(FriendlyNames.Clean($"Starts: {plan.Executable} {plan.Arguments}".TrimEnd(), 600));
        lines.AddRange((plan.Notes ?? []).Select(n => FriendlyNames.Clean(n, 300)));
        lines.Add("The app's own uninstaller opens; follow its steps. Windows may ask for permission. Its settings may be removed with it; other apps are not touched.");
        lines.Add("Afterwards I'll check whether it's really gone.");
        var digest = RunAuthority.HashTranscript($"{app.Id}|{app.Name}|{app.Version}|{plan.Executable}|{plan.Arguments}|{print.Value.Length}|{print.Value.WrittenUtc.Ticks}|{msiName}");
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, Operation, digest, $"Uninstall {name}?", lines, RiskTier.High)));
    }

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var app = (InstalledApp)ctx.Items["app"];
        var plan = (UninstallPlan)ctx.Items["plan"];
        var print = ((long Length, DateTime WrittenUtc))ctx.Items["print"];
        // re-read just before starting: the registration and the program file must still be exactly what was approved
        var now = s.Apps.Read().FirstOrDefault(a => a.Id == app.Id);
        if (now is null || now != app || !UninstallCommandParser.TryPlan(now, s.Uninstall, out var again, out _) || again.Executable != plan.Executable || again.Arguments != plan.Arguments
            || s.FileFingerprint(plan.Executable) != print)
            return ValueTask.FromResult(ToolResult.Fail("changed_since_approved", "The app's registration or its uninstaller changed after you approved, so I didn't start anything."));
        ctx.EnsureCanWrite(ct);
        var pid = s.Uninstaller.Start(plan.Executable, plan.Arguments);
        if (pid is null) return ValueTask.FromResult(ToolResult.Fail("launch_failed", $"Windows didn't start the uninstaller. You can remove {FriendlyNames.Clean(app.Name)} from Settings › Apps › Installed apps."));
        s.RememberUninstall(app);
        var name = FriendlyNames.Clean(app.Name);
        return ValueTask.FromResult(new ToolResult(ToolOutcome.Success, new JsonObject { ["appId"] = app.Id, ["app"] = name, ["uninstallerStarted"] = true },
            null, $"I started {name}'s uninstaller. Follow its steps; when you're done, ask me to check that it's gone.", false, false, [app.Id], null, TimeSpan.Zero));
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        var app = (InstalledApp)ctx.Items["app"];
        var gone = s.Apps.Read().All(a => a.Id != app.Id);
        return ValueTask.FromResult(gone
            ? new ToolVerification(true, ToolOutcome.Success)
            : new ToolVerification(false, ToolOutcome.Partial, "The uninstaller is running; the app stays installed until its steps are finished."));
    }
}

/// <summary>pc_check_uninstall — read-only: is the app gone, and did it leave its folder behind?</summary>
public sealed class PcCheckUninstallTool(PcServices s) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "pc_check_uninstall",
        "Check whether an app (appId from pc_list_installed_apps or pc_uninstall_app) is still installed, and whether its install folder was left behind. No changes.",
        Schema.Object(("appId", Schema.Str("appId", "^app-[0-9a-f]{12}$", 16), true)),
        RiskTier.Read, false);

    public override ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var id = Str(args, "appId");
        var now = s.Apps.Read().FirstOrDefault(a => a.Id == id);
        var known = now ?? s.UninstallAttempt(id);
        if (known is null) return ValueTask.FromResult(ToolResult.Fail("app_unknown", "I don't know that app. List the installed apps first."));
        var name = FriendlyNames.Clean(known.Name);
        var leftover = now is null && known.InstallLocation is { Length: > 3 } loc && s.DirectoryExists(loc);
        var state = new JsonObject
        {
            ["measuredAt"] = PcServices.Iso(s.Time.GetUtcNow()), ["app"] = name, ["stillInstalled"] = now is not null,
            ["installFolderLeftBehind"] = leftover, ["installFolder"] = leftover ? PcServices.Redact(known.InstallLocation) : null, ["untrusted"] = true,
        };
        var msg = now is not null ? $"{name} is still installed."
            : leftover ? $"{name} is no longer in the installed apps list, but its folder is still there. That's leftover files, not a failed uninstall; you can delete the folder in File Explorer if you don't need it."
            : $"{name} is uninstalled; it's gone from the installed apps list and I found no leftover install folder.";
        return ValueTask.FromResult(ToolResult.Ok(state, msg, true));
    }
}
