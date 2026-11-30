using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;

namespace VoxStride.Windows;

// U6 Windows adapters. All read-only except the two user hand-offs at the end (open a fixed Settings page, start an
// approved app's own uninstaller), which are reached only through ToolBroker with the user's approval. Nothing here runs
// unless a tool asks: no timers, no background threads, no cached state.

internal static class PcNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessIoCounters(nint process, out IO_COUNTERS counters);

    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref int size);

    public delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc cb, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint GetWindow(nint hwnd, int cmd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsHungAppWindow(nint hwnd);

    [StructLayout(LayoutKind.Explicit)]
    public struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    public const uint PDH_FMT_DOUBLE = 0x00000200, PDH_FMT_NOCAP100 = 0x00008000;

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
    public static extern uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
    public static extern uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);

    [DllImport("pdh.dll")]
    public static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll")]
    public static extern uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [DllImport("pdh.dll")]
    public static extern uint PdhCloseQuery(nint query);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    public static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);
}

/// <summary>Processor, memory, disk and per-process counters (GetSystemTimes, GlobalMemoryStatusEx, PDH, process API).</summary>
public sealed class WindowsPerformanceSource : IPerformanceSource
{
    public PerfSnapshot Take()
    {
        var windows = TopLevelWindowsByProcess();
        var processes = PortableProcessReader.Read((p, c) =>
        {
            long? read = null, write = null;
            var h = PcNative.OpenProcess(PcNative.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (h != 0)
            {
                try { if (PcNative.GetProcessIoCounters(h, out var io)) { read = (long)io.ReadTransferCount; write = (long)io.WriteTransferCount; } }
                finally { PcNative.CloseHandle(h); }
            }
            bool? responding = null;
            var hasWindow = windows.TryGetValue(p.Id, out var hwnds);
            if (hasWindow) responding = !hwnds!.Any(PcNative.IsHungAppWindow);
            return c with { IoReadBytes = read, IoWriteBytes = write, Responding = responding, HasWindow = hasWindow };
        });
        long? total = null, avail = null;
        var mem = new PcNative.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<PcNative.MEMORYSTATUSEX>() };
        if (PcNative.GlobalMemoryStatusEx(ref mem)) { total = (long)mem.ullTotalPhys; avail = (long)mem.ullAvailPhys; }
        TimeSpan? idle = null, kernel = null, user = null;
        if (PcNative.GetSystemTimes(out var i, out var k, out var u)) { idle = TimeSpan.FromTicks(i); kernel = TimeSpan.FromTicks(k); user = TimeSpan.FromTicks(u); }
        var system = new SystemCounters(total, avail, idle, kernel, user, Environment.ProcessorCount, TimeSpan.FromMilliseconds(Environment.TickCount64), RuntimeInformation.OSDescription);
        return new PerfSnapshot(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp(), Stopwatch.Frequency, system, processes);
    }

    /// <summary>One pass over visible, unowned top-level windows (Process.MainWindowHandle would enumerate once per process).</summary>
    private static Dictionary<int, List<nint>> TopLevelWindowsByProcess()
    {
        var map = new Dictionary<int, List<nint>>();
        PcNative.EnumWindows((hwnd, _) =>
        {
            if (PcNative.IsWindowVisible(hwnd) && PcNative.GetWindow(hwnd, 4 /* GW_OWNER */) == 0)
            {
                PcNative.GetWindowThreadProcessId(hwnd, out var pid);
                if (!map.TryGetValue(pid, out var l)) map[pid] = l = [];
                l.Add(hwnd);
            }
            return true;
        }, 0);
        return map;
    }

    public IDiskActivityMeasurement? StartDiskActivity()
    {
        try
        {
            if (PcNative.PdhOpenQuery(null, 0, out var q) != 0) return null;
            if (PcNative.PdhAddEnglishCounter(q, @"\PhysicalDisk(_Total)\% Idle Time", 0, out var c) != 0 || PcNative.PdhCollectQueryData(q) != 0)
            {
                PcNative.PdhCloseQuery(q);
                return null;
            }
            return new PdhDiskActivity(q, c);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("pc", "disk activity counter unavailable", ex);
            return null;
        }
    }

    private sealed class PdhDiskActivity(nint query, nint counter) : IDiskActivityMeasurement
    {
        private nint _query = query;

        public double? ActivePercent()
        {
            if (_query == 0 || PcNative.PdhCollectQueryData(_query) != 0) return null;
            if (PcNative.PdhGetFormattedCounterValue(counter, PcNative.PDH_FMT_DOUBLE | PcNative.PDH_FMT_NOCAP100, out _, out var v) != 0 || v.CStatus > 1) return null;
            return Math.Max(0, Math.Min(100, 100 - v.DoubleValue));
        }

        public void Dispose()
        {
            if (_query != 0) { PcNative.PdhCloseQuery(_query); _query = 0; }
        }
    }

    public string? Describe(int processId)
    {
        var path = ImagePath(processId);
        if (path is null) return null;
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            return string.IsNullOrWhiteSpace(v.FileDescription) ? v.ProductName : v.FileDescription;
        }
        catch (Exception) { return null; }
    }

    internal static string? ImagePath(int processId)
    {
        var h = PcNative.OpenProcess(PcNative.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (h == 0) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return PcNative.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { PcNative.CloseHandle(h); }
    }
}

/// <summary>
/// The narrow, read-only registry adapter U6 uses. It can only open an allow-listed set of keys, only with
/// <c>writable: false</c>, and only exposes sub-key names and values. There is no write, delete or create path.
/// </summary>
public sealed class ReadOnlyRegistry
{
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    public const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    public const string StartupApprovedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    /// <summary>Per-volume Recycle Bin settings (read to avoid a silent permanent delete).</summary>
    public const string BitBucketKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";

    private static readonly string[] Allowed = [UninstallKey, RunKey, StartupApprovedKey, BitBucketKey];

    private static bool IsAllowed(string path) =>
        Allowed.Any(a => string.Equals(path, a, StringComparison.OrdinalIgnoreCase) || path.StartsWith(a + @"\", StringComparison.OrdinalIgnoreCase))
        && !path.Contains("..", StringComparison.Ordinal);

    private static RegistryKey? Open(RegistryHive hive, RegistryView view, string path)
    {
        if (hive is not (RegistryHive.CurrentUser or RegistryHive.LocalMachine) || !IsAllowed(path)) throw new InvalidOperationException("Registry location not allowed: " + path);
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            return root.OpenSubKey(path, writable: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    public IReadOnlyList<string> SubKeyNames(RegistryHive hive, RegistryView view, string path)
    {
        using var k = Open(hive, view, path);
        try { return k?.GetSubKeyNames() ?? []; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }

    public IReadOnlyDictionary<string, object?> Values(RegistryHive hive, RegistryView view, string path)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        using var k = Open(hive, view, path);
        if (k is null) return d;
        try
        {
            foreach (var n in k.GetValueNames())
            {
                try { d[n] = k.GetValue(n, null, RegistryValueOptions.None); }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return d;
    }
}

/// <summary>Programs that start with Windows: Run keys (current user, all users 64/32-bit) and both Startup folders,
/// with the on/off state Windows keeps under StartupApproved. Read-only.</summary>
public sealed class WindowsStartupInventory(ReadOnlyRegistry registry) : IStartupInventory
{
    public IReadOnlyList<StartupItem> Read()
    {
        var items = new List<StartupItem>();
        AddRun(items, RegistryHive.CurrentUser, RegistryView.Default, "Registry: current user (Run)", "Run");
        AddRun(items, RegistryHive.LocalMachine, RegistryView.Registry64, "Registry: all users (Run)", "Run");
        AddRun(items, RegistryHive.LocalMachine, RegistryView.Registry32, "Registry: all users, 32-bit (Run)", "Run32");
        AddFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Startup folder: current user");
        AddFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Startup folder: all users");
        return items;
    }

    private void AddRun(List<StartupItem> items, RegistryHive hive, RegistryView view, string source, string approvedSub)
    {
        var approved = registry.Values(hive, hive == RegistryHive.LocalMachine ? RegistryView.Registry64 : RegistryView.Default, ReadOnlyRegistry.StartupApprovedKey + @"\" + approvedSub);
        foreach (var (name, value) in registry.Values(hive, view, ReadOnlyRegistry.RunKey))
        {
            if (value is not string cmd || name.Length == 0) continue;
            var exe = ResolveExe(cmd);
            items.Add(Item(name, source, cmd, exe, Enabled(approved, name), exe is not null && File.Exists(exe) ? File.GetLastWriteTimeUtc(exe) : null));
        }
    }

    private void AddFolder(List<StartupItem> items, string folder, RegistryHive hive, string source)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        var approved = registry.Values(hive, hive == RegistryHive.LocalMachine ? RegistryView.Registry64 : RegistryView.Default, ReadOnlyRegistry.StartupApprovedKey + @"\StartupFolder");
        foreach (var f in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { IgnoreInaccessible = true }))
        {
            var file = Path.GetFileName(f);
            if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShellLink.ResolveTarget(f) : f;
            var exe = target is not null && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : null;
            items.Add(Item(Path.GetFileNameWithoutExtension(f), source, null, exe, Enabled(approved, file), File.GetLastWriteTimeUtc(f)));
        }
    }

    private static StartupItem Item(string name, string source, string? cmd, string? exe, bool? enabled, DateTime? modified)
    {
        var exists = exe is not null && File.Exists(exe);
        string? publisher = null;
        if (exists) { try { publisher = FileVersionInfo.GetVersionInfo(exe!).CompanyName; } catch (Exception) { } }
        return new StartupItem(name, source, cmd, exe, enabled, string.IsNullOrWhiteSpace(publisher) ? null : publisher.Trim(), modified, exists);
    }

    /// <summary>StartupApproved values: first byte even = on, odd = off; no value = on.</summary>
    private static bool? Enabled(IReadOnlyDictionary<string, object?> approved, string name) =>
        approved.TryGetValue(name, out var v) && v is byte[] { Length: > 0 } b ? (b[0] & 1) == 0 : true;

    private static string? ResolveExe(string command)
    {
        var exe = CommandLines.Executable(command, Environment.ExpandEnvironmentVariables);
        if (exe is not null) return exe;
        // a bare program name ("ctfmon.exe ...") is looked up in System32 only
        var s = Environment.ExpandEnvironmentVariables(command.Trim()).Trim('"');
        var at = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (at <= 0) return null;
        var bare = s[..(at + 4)];
        if (bare.IndexOfAny(['\\', '/', ':']) >= 0) return null;
        var sys = Path.Combine(Environment.SystemDirectory, bare);
        return File.Exists(sys) ? sys : null;
    }
}

/// <summary>Installed desktop programs from the three uninstall registrations (all users 64/32-bit, current user).</summary>
public sealed class WindowsInstalledAppInventory(ReadOnlyRegistry registry) : IInstalledAppInventory
{
    public IReadOnlyList<InstalledApp> Read()
    {
        var list = new List<InstalledApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view, scope) in new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64, "all users"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "all users (32-bit)"),
            (RegistryHive.CurrentUser, RegistryView.Default, "current user"),
        })
        {
            foreach (var sub in registry.SubKeyNames(hive, view, ReadOnlyRegistry.UninstallKey))
            {
                var v = registry.Values(hive, view, ReadOnlyRegistry.UninstallKey + @"\" + sub);
                if (S(v, "DisplayName") is not { Length: > 0 } name) continue;
                if (D(v, "SystemComponent") == 1 || S(v, "ParentKeyName") is { Length: > 0 }) continue;
                if (S(v, "ReleaseType") is "Update" or "Hotfix" or "Security Update") continue;
                var version = S(v, "DisplayVersion");
                if (!seen.Add(name + "|" + version)) continue;
                DateOnly? date = S(v, "InstallDate") is { Length: 8 } ds && DateOnly.TryParseExact(ds, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
                long? size = D(v, "EstimatedSize") is { } kb and > 0 ? kb * 1024L : null;
                list.Add(new InstalledApp(InstalledAppIds.For(hive.ToString(), view.ToString(), sub), name, S(v, "Publisher"), version, date, size, scope,
                    S(v, "UninstallString"), S(v, "InstallLocation") is { Length: > 0 } loc ? Environment.ExpandEnvironmentVariables(loc.Trim('"')) : null, D(v, "WindowsInstaller") == 1, sub));
            }
        }
        return list;
    }

    private static string? S(IReadOnlyDictionary<string, object?> v, string n) => v.TryGetValue(n, out var o) && o is string s ? s.Trim() : null;
    private static int? D(IReadOnlyDictionary<string, object?> v, string n) => v.TryGetValue(n, out var o) && o is int i ? i : null;
}

/// <summary>Adapters, default-gateway ping, DNS lookup and the fixed Windows connectivity test page.</summary>
public sealed class WindowsNetworkProbe : INetworkProbe
{
    public IReadOnlyList<NetworkAdapterInfo> Adapters()
    {
        var list = new List<NetworkAdapterInfo>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties? ip = null;
            try { ip = n.GetIPProperties(); } catch (NetworkInformationException) { }
            var kind = n.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "Ethernet",
                NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "Mobile broadband",
                var t => t.ToString(),
            };
            long? speed = null; try { speed = n.Speed > 0 ? n.Speed : null; } catch (Exception) { }
            list.Add(new NetworkAdapterInfo(n.Name, kind, n.OperationalStatus == OperationalStatus.Up, speed,
                ip?.UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork) ?? false,
                Gateway(n) is not null, ip?.DnsAddresses.Count ?? 0));
        }
        return list;
    }

    private static IPAddress? Gateway(NetworkInterface n)
    {
        try
        {
            return n.OperationalStatus != OperationalStatus.Up ? null
                : n.GetIPProperties().GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        }
        catch (NetworkInformationException) { return null; }
    }

    public async Task<ProbeResult> PingGatewayAsync(TimeSpan timeout, CancellationToken ct)
    {
        var gw = NetworkInterface.GetAllNetworkInterfaces().Select(Gateway).FirstOrDefault(g => g is not null);
        if (gw is null) return ProbeResult.NotRun("no default gateway");
        using var ping = new Ping();
        try
        {
            var r = await ping.SendPingAsync(gw, timeout, null, null, ct).ConfigureAwait(false);
            return r.Status switch
            {
                IPStatus.Success => new ProbeResult(ProbeStatus.Ok, r.RoundtripTime),
                IPStatus.TimedOut => new ProbeResult(ProbeStatus.TimedOut, null, "no answer in time"),
                var s => new ProbeResult(ProbeStatus.Failed, null, s.ToString()),
            };
        }
        catch (PingException ex) { return new ProbeResult(ProbeStatus.Failed, null, ex.InnerException?.GetType().Name ?? "ping failed"); }
    }

    public async Task<ProbeResult> ResolveConnectTestHostAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var sw = Stopwatch.StartNew();
        try
        {
            var a = await Dns.GetHostAddressesAsync(NetworkDiagnosis.ConnectTestHost, cts.Token).ConfigureAwait(false);
            return a.Length > 0 ? new ProbeResult(ProbeStatus.Ok, sw.Elapsed.TotalMilliseconds) : new ProbeResult(ProbeStatus.Failed, null, "no addresses");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new ProbeResult(ProbeStatus.TimedOut, null, "no answer in time"); }
        catch (SocketException ex) { return new ProbeResult(ProbeStatus.Failed, null, ex.SocketErrorCode.ToString()); }
    }

    public async Task<ProbeResult> FetchConnectTestAsync(TimeSpan timeout, CancellationToken ct)
    {
        // fixed URL only; no redirects followed (a redirect means a sign-in page or a filter)
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = timeout };
        var sw = Stopwatch.StartNew();
        try
        {
            using var resp = await http.GetAsync(NetworkDiagnosis.ConnectTestUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new ProbeResult(ProbeStatus.Unexpected, sw.Elapsed.TotalMilliseconds, "HTTP " + (int)resp.StatusCode);
            var buf = new byte[256];
            await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var n = await s.ReadAtLeastAsync(buf, buf.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            var body = Encoding.ASCII.GetString(buf, 0, n).Trim();
            return body == NetworkDiagnosis.ConnectTestBody ? new ProbeResult(ProbeStatus.Ok, sw.Elapsed.TotalMilliseconds) : new ProbeResult(ProbeStatus.Unexpected, sw.Elapsed.TotalMilliseconds, "unexpected content");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new ProbeResult(ProbeStatus.TimedOut, null, "no answer in time"); }
        catch (HttpRequestException ex) { return new ProbeResult(ProbeStatus.Failed, null, ex.HttpRequestError.ToString()); }
    }
}

public sealed class WindowsPowerStatusSource : IPowerStatusSource
{
    public PowerStatus Read()
    {
        if (!PcNative.GetSystemPowerStatus(out var s)) return new PowerStatus(null, false, null, null, null, null);
        var noBattery = s.BatteryFlag == 128 || s.BatteryFlag == 255 && s.BatteryLifePercent == 255;
        return new PowerStatus(
            s.ACLineStatus switch { 0 => false, 1 => true, _ => null },
            !noBattery,
            noBattery || s.BatteryLifePercent > 100 ? null : s.BatteryLifePercent,
            noBattery || s.BatteryFlag == 255 ? null : (s.BatteryFlag & 8) != 0,
            s.BatteryLifeTime > 0 ? TimeSpan.FromSeconds(s.BatteryLifeTime) : null,
            (s.SystemStatusFlag & 1) != 0);
    }
}

/// <summary>Recycle Bin size across all drives (SHQueryRecycleBin). VoxStride only reports it; it never empties it.</summary>
public sealed class WindowsRecycleBinInfo : IRecycleBinInfo
{
    public RecycleBinUsage? Query()
    {
        var info = new PcNative.SHQUERYRBINFO { cbSize = Marshal.SizeOf<PcNative.SHQUERYRBINFO>() };
        return PcNative.SHQueryRecycleBin(null, ref info) == 0 ? new RecycleBinUsage(info.i64Size, info.i64NumItems) : null;
    }
}

/// <summary>Opens one of the fixed Settings pages in <see cref="SettingsPages"/> (nothing else).</summary>
public sealed class WindowsSettingsLauncher : ISettingsLauncher
{
    public bool Open(string settingsUri)
    {
        if (!SettingsPages.Pages.Values.Any(p => p.Uri == settingsUri)) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(settingsUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Log.Warn("pc", "settings page did not open", ex); return false; }
    }

    /// <summary>Read-back without blocking a thread: a Settings process that started at or after the request (waits up
    /// to 3 s with Task.Delay); otherwise whether one was already running.</summary>
    public async Task<SettingsWindowCheck> CheckAsync(DateTime launchedUtc, CancellationToken ct)
    {
        var until = Stopwatch.StartNew();
        while (true)
        {
            var (any, fresh) = Scan(launchedUtc - TimeSpan.FromSeconds(1));
            if (fresh) return SettingsWindowCheck.OpenedNow;
            if (until.Elapsed > TimeSpan.FromSeconds(3)) return any ? SettingsWindowCheck.AlreadyOpen : SettingsWindowCheck.NotRunning;
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }

    private static (bool Any, bool Fresh) Scan(DateTime sinceUtc)
    {
        var ps = Process.GetProcessesByName("SystemSettings");
        var fresh = false;
        foreach (var p in ps)
        {
            try { if (p.StartTime.ToUniversalTime() >= sinceUtc) fresh = true; } catch (Exception) { }
            p.Dispose();
        }
        return (ps.Length > 0, fresh);
    }
}

/// <summary>Starts an approved app's own uninstaller exactly as approved. No shell, no "runas": if the uninstaller needs
/// administrator rights, Windows shows its own permission prompt to the user.</summary>
public sealed class WindowsUninstallLauncher : IUninstallLauncher
{
    public int? Start(string executable, string arguments)
    {
        if (!File.Exists(executable)) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(executable, arguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(executable) ?? "" });
            return p?.Id;
        }
        catch (Win32Exception ex) { Log.Warn("pc", $"uninstaller did not start (error {ex.NativeErrorCode})"); return null; }
        catch (InvalidOperationException ex) { Log.Warn("pc", "uninstaller did not start", ex); return null; }
    }
}

/// <summary>Where uninstallers may live on this PC, with 8.3 short names resolved and drive types checked, and the
/// product names Windows Installer knows (review U6-1, U6-2).</summary>
public static class WindowsUninstallEnvironment
{
    public static UninstallEnvironment Create() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.SystemDirectory,
        UninstallEnvironment.DefaultRoots(),
        File.Exists,
        LongPath,
        IsFixedLocalDrive);

    /// <summary>The long form of a path (resolves 8.3 short names), or null if Windows can't resolve it.</summary>
    public static string? LongPath(string path)
    {
        var sb = new StringBuilder(1024);
        var n = WindowsPathNative.GetLongPathName(path, sb, sb.Capacity);
        if (n <= 0) return null;
        if (n > sb.Capacity) { sb = new StringBuilder(n + 1); n = WindowsPathNative.GetLongPathName(path, sb, sb.Capacity); if (n <= 0 || n > sb.Capacity) return null; }
        return sb.ToString(0, n);
    }

    public static bool IsFixedLocalDrive(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(root) && !root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception) { return false; }
    }

    /// <summary>ProductName Windows Installer reports for a product code ({GUID}), or null if it doesn't know it.</summary>
    public static string? MsiProductName(string productCode)
    {
        try
        {
            var len = 512;
            var sb = new StringBuilder(len);
            var rc = WindowsPathNative.MsiGetProductInfo(productCode, "ProductName", sb, ref len);
            return rc == 0 && len > 0 ? sb.ToString(0, Math.Min(len, sb.Length)) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }
}
