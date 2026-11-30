using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;

namespace VoxStride.Desktop;

/// <summary>
/// G-02 idle-memory attribution (diagnostics only, read-only). Off unless asked for with <c>--memory-report</c> or the
/// VOXSTRIDE_MEMORY_REPORT environment variable (value = seconds after process start, default 90; the installer test
/// sets it so the report is taken AFTER its idle measurement). Writes logs\memory-report.txt: process counters, the
/// managed heap, JIT totals, loaded assemblies, open windows, and every resident page attributed to its module, mapped
/// file or private-memory class. It never trims or changes memory.
/// </summary>
internal static class MemoryReport
{
    public static string FilePath => Path.Combine(DiagnosticsLog.Folder, "memory-report.txt");

    private static readonly List<(string Name, long Ms, long Allocated)> Marks = [];
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Records how much managed memory was allocated by a startup milestone (one counter read; always on).</summary>
    public static void Mark(string name)
    {
        var allocated = GC.GetTotalAllocatedBytes(false);
        lock (Marks) Marks.Add((name, Clock.ElapsedMilliseconds, allocated));
    }

    /// <summary>Seconds after process start to take the report, or null when no report was asked for.</summary>
    public static int? RequestedDelay(string[] args)
    {
        var env = Environment.GetEnvironmentVariable("VOXSTRIDE_MEMORY_REPORT");
        if (!args.Contains("--memory-report") && string.IsNullOrWhiteSpace(env)) return null;
        return int.TryParse(env, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 3600 ? s : 90;
    }

    /// <summary>Takes the report once, <paramref name="afterStartSeconds"/> after the process started (window list from the UI thread).</summary>
    public static void Schedule(int afterStartSeconds, Func<string> windows)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using (var p = Process.GetCurrentProcess())
                {
                    var wait = p.StartTime.AddSeconds(afterStartSeconds) - DateTime.Now;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait);
                }
                string w;
                try { w = System.Windows.Application.Current?.Dispatcher.Invoke(windows) ?? "(no application)"; }
                catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException) { w = "(windows unavailable: " + ex.Message + ")"; }
                var text = Build(w);
                Directory.CreateDirectory(DiagnosticsLog.Folder);
                File.WriteAllText(FilePath, text);
                Log.Info("app", "memory-report written: " + text.Split('\n')[0].Trim());
            }
            catch (Exception ex) { Log.Warn("app", "memory-report failed", ex); }
        });
    }

    public static string Build(string windows)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        static long Mb(long b) => b / 1_048_576;
        sb.Append(inv, $"memory-report pid={p.Id} uptime={(DateTime.Now - p.StartTime).TotalSeconds:0}s ws={Mb(p.WorkingSet64)}MB private={Mb(p.PrivateMemorySize64)}MB peakWs={Mb(p.PeakWorkingSet64)}MB threads={p.Threads.Count} handles={p.HandleCount}").AppendLine();

        var gc = GC.GetGCMemoryInfo();
        sb.Append(inv, $"gc server={GCSettings.IsServerGC} latency={GCSettings.LatencyMode} concurrent={AppContext.GetData("System.GC.Concurrent") ?? "default"} heap={Mb(gc.HeapSizeBytes)}MB committed={Mb(gc.TotalCommittedBytes)}MB fragmented={Mb(gc.FragmentedBytes)}MB totalMemory={Mb(GC.GetTotalMemory(false))}MB collections={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
        string[] gens = ["gen0", "gen1", "gen2", "loh", "poh"];
        for (var i = 0; i < gc.GenerationInfo.Length && i < gens.Length; i++) sb.Append(inv, $" {gens[i]}={gc.GenerationInfo[i].SizeAfterBytes / 1024}KB");
        sb.AppendLine();
        sb.Append(inv, $"jit methods={System.Runtime.JitInfo.GetCompiledMethodCount()} ilBytes={System.Runtime.JitInfo.GetCompiledILBytes() / 1024}KB time={System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds:0}ms").AppendLine();
        sb.Append("windows ").Append(windows).AppendLine();
        lock (Marks)
        {
            sb.Append(inv, $"allocated {GC.GetTotalAllocatedBytes(false) / 1024}KB since start; milestones (ms after app start: KB allocated):");
            foreach (var (name, ms, allocated) in Marks) sb.Append(inv, $" {name} {ms}ms:{allocated / 1024}KB;");
            sb.AppendLine();
        }
        try { sb.Append(NativeHeaps()).AppendLine(); } catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { sb.Append("native heaps unavailable").AppendLine(); }

        var asms = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.IsDynamic ? a.GetName().Name + "(dynamic)" : a.GetName().Name ?? "?").Order(StringComparer.OrdinalIgnoreCase).ToList();
        sb.Append(inv, $"assemblies {asms.Count}: ").AppendJoin(", ", asms).AppendLine();

        try
        {
            var modules = new List<MemoryRegion>();
            foreach (ProcessModule m in p.Modules)
            {
                var start = (ulong)m.BaseAddress.ToInt64();
                modules.Add(new MemoryRegion(start, start + (ulong)m.ModuleMemorySize, MemoryRegionKind.Image, m.ModuleName));
            }
            modules.Sort((a, b) => a.Start.CompareTo(b.Start));
            sb.Append(inv, $"native modules {modules.Count}").AppendLine();
            var buckets = WorkingSetAttribution.Attribute(QueryWorkingSetEntries(p.Handle), a => Resolve(p.Handle, modules, a));
            sb.Append(WorkingSetAttribution.Format(buckets, top: 90));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { sb.Append("working-set attribution failed: ").Append(ex.Message).AppendLine(); }
        return sb.ToString();
    }

    private static MemoryRegion? Resolve(IntPtr process, List<MemoryRegion> modules, ulong address)
    {
        int lo = 0, hi = modules.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (address < modules[mid].Start) hi = mid - 1;
            else if (address >= modules[mid].End) lo = mid + 1;
            else return modules[mid];
        }
        if (VirtualQuery(new IntPtr((long)address), out var mbi, (nuint)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == 0) return null;
        var start = (ulong)mbi.BaseAddress.ToInt64();
        var end = start + mbi.RegionSize;
        if (mbi.Type == MEM_IMAGE) return new MemoryRegion(start, end, MemoryRegionKind.Image, MappedName(process, address) ?? "image (unlisted)");
        var exec = (mbi.Protect & 0xF0) != 0;  // PAGE_EXECUTE*
        var write = (mbi.Protect & 0xCC) != 0; // PAGE_READWRITE / WRITECOPY / EXECUTE_READWRITE / EXECUTE_WRITECOPY
        if (mbi.Type == MEM_MAPPED)
            return new MemoryRegion(start, end, MemoryRegionKind.Mapped, MappedName(process, address)
                ?? (exec ? "section, no file, executable (runtime W^X code view)" : write ? "section, no file, read-write (W^X data views, GPU/composition, shared memory)" : "section, no file, read-only"));
        var reserved = ReservationSize(mbi.AllocationBase);
        var size = reserved >= 1UL << 30 ? ">=1GB (GC heap)" : reserved >= 64UL << 20 ? "64MB-1GB" : reserved >= 4UL << 20 ? "4-64MB" : reserved >= 1UL << 20 ? "1-4MB" : "<1MB";
        return new MemoryRegion(start, end, MemoryRegionKind.Private, (exec ? "private executable" : write ? "private read-write" : "private read-only") + " in reservations " + size);
    }

    private static readonly Dictionary<IntPtr, ulong> Reservations = new();

    /// <summary>Total size of the reservation that starts at <paramref name="allocationBase"/> (walks its regions once).</summary>
    private static ulong ReservationSize(IntPtr allocationBase)
    {
        if (Reservations.TryGetValue(allocationBase, out var known)) return known;
        ulong total = 0;
        var at = allocationBase;
        for (var i = 0; i < 100_000; i++)
        {
            if (VirtualQuery(at, out var m, (nuint)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == 0 || m.AllocationBase != allocationBase || m.State == MEM_FREE) break;
            total += m.RegionSize;
            at = new IntPtr(m.BaseAddress.ToInt64() + (long)m.RegionSize);
        }
        Reservations[allocationBase] = total;
        return total;
    }

    /// <summary>Committed bytes per native heap (HeapSummary), largest first.</summary>
    private static string NativeHeaps()
    {
        var handles = new IntPtr[256];
        var n = GetProcessHeaps((uint)handles.Length, handles);
        var list = new List<(long Committed, long Allocated)>();
        for (var i = 0; i < Math.Min(n, (uint)handles.Length); i++)
        {
            var sum = new HEAP_SUMMARY { cb = (uint)Marshal.SizeOf<HEAP_SUMMARY>() };
            if (HeapSummary(handles[i], 0, ref sum)) list.Add(((long)sum.cbCommitted, (long)sum.cbAllocated));
        }
        list.Sort((a, b) => b.Committed.CompareTo(a.Committed));
        return string.Create(CultureInfo.InvariantCulture, $"native heaps {n}: committed {list.Sum(h => h.Committed) / 1024}KB allocated {list.Sum(h => h.Allocated) / 1024}KB; largest (committed/allocated KB) ")
            + string.Join(" ", list.Take(8).Select(h => string.Create(CultureInfo.InvariantCulture, $"{h.Committed / 1024}/{h.Allocated / 1024}")));
    }

    private static string? MappedName(IntPtr process, ulong address)
    {
        var buf = new char[520];
        var n = K32GetMappedFileNameW(process, new IntPtr((long)address), buf, (uint)buf.Length);
        return n == 0 ? null : Path.GetFileName(new string(buf, 0, (int)n));
    }

    private static ulong[] QueryWorkingSetEntries(IntPtr process)
    {
        var size = 64 * 1024;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var buffer = new ulong[size + 1];
            if (K32QueryWorkingSet(process, buffer, (uint)(buffer.Length * sizeof(ulong))))
            {
                var count = (int)Math.Min(buffer[0], (ulong)size);
                return buffer.AsSpan(1, count).ToArray();
            }
            size = (int)Math.Max((ulong)size * 2, buffer[0] + 4096);
        }
        throw new InvalidOperationException("QueryWorkingSet kept failing (error " + Marshal.GetLastWin32Error() + ")");
    }

    private const uint MEM_IMAGE = 0x1000000, MEM_MAPPED = 0x40000, MEM_FREE = 0x10000;

    [StructLayout(LayoutKind.Sequential)]
    private struct HEAP_SUMMARY
    {
        public uint cb;
        public nuint cbAllocated;
        public nuint cbCommitted;
        public nuint cbReserved;
        public nuint cbMaxReserve;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetProcessHeaps(uint numberOfHeaps, [Out] IntPtr[] processHeaps);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool HeapSummary(IntPtr hHeap, uint dwFlags, ref HEAP_SUMMARY lpSummary);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool K32QueryWorkingSet(IntPtr hProcess, [Out] ulong[] pv, uint cb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nuint VirtualQuery(IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, nuint dwLength);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern uint K32GetMappedFileNameW(IntPtr hProcess, IntPtr lpv, [Out] char[] lpFilename, uint nSize);
}
