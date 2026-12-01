using System.IO;
using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace VoxStride.FirstRunUia;

/// <summary>
/// Polls the TCP tables (IPv4 + IPv6) for connections owned by the app's process whose remote end is not loopback, i.e.
/// connections that bypass the recording proxy. Sampling (every 25 ms), so a connection shorter than that could be missed;
/// a TLS handshake plus an HTTP request takes far longer.
/// </summary>
public sealed class DirectConnectionWatch : IDisposable
{
    private readonly int _pid;
    private readonly CancellationTokenSource _cts = new();
    public ConcurrentDictionary<string, DateTime> Seen { get; } = new();
    public int Samples;

    public DirectConnectionWatch(int pid)
    {
        _pid = pid;
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try { Sample(); Interlocked.Increment(ref Samples); } catch (Exception) { }
                try { await Task.Delay(25, _cts.Token); } catch (OperationCanceledException) { return; }
            }
        });
    }

    private const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_ALL = 5;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(nint table, ref int size, bool order, int af, int tableClass, uint reserved);

    private void Sample()
    {
        foreach (var af in new[] { AF_INET, AF_INET6 })
        {
            var size = 0;
            GetExtendedTcpTable(0, ref size, false, af, TCP_TABLE_OWNER_PID_ALL, 0);
            var mem = Marshal.AllocHGlobal(size + 4096);
            try
            {
                size += 4096;
                if (GetExtendedTcpTable(mem, ref size, false, af, TCP_TABLE_OWNER_PID_ALL, 0) != 0) continue;
                var n = Marshal.ReadInt32(mem);
                // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid (6 x 4 bytes)
                // MIB_TCP6ROW_OWNER_PID: localAddr[16], localScope, localPort, remoteAddr[16], remoteScope, remotePort, state, pid (56 bytes)
                var rowSize = af == AF_INET ? 24 : 56;
                for (var i = 0; i < n; i++)
                {
                    var row = mem + 4 + i * rowSize;
                    int pid, state, rport; IPAddress remote;
                    if (af == AF_INET)
                    {
                        state = Marshal.ReadInt32(row);
                        remote = new IPAddress((uint)Marshal.ReadInt32(row + 12));
                        rport = IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(row + 16)) & 0xFFFF;
                        pid = Marshal.ReadInt32(row + 20);
                    }
                    else
                    {
                        var ra = new byte[16];
                        Marshal.Copy(row + 24, ra, 0, 16);
                        remote = new IPAddress(ra);
                        rport = IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(row + 44)) & 0xFFFF;
                        state = Marshal.ReadInt32(row + 48);
                        pid = Marshal.ReadInt32(row + 52);
                    }
                    const int LISTEN = 2;
                    if (pid != _pid || state == LISTEN || IPAddress.IsLoopback(remote) || remote.Equals(IPAddress.Any) || remote.Equals(IPAddress.IPv6Any)) continue;
                    Seen.TryAdd($"{remote}:{rport}", DateTime.UtcNow);
                }
            }
            finally { Marshal.FreeHGlobal(mem); }
        }
    }

    public void Dispose() => _cts.Cancel();
}

/// <summary>Windows Credential Manager read/delete (the driver's own P/Invoke; independent of the product's store).</summary>
public static class Vault
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags, Type; public nint TargetName, Comment; public long LastWritten;
        public uint CredentialBlobSize; public nint CredentialBlob; public uint Persist, AttributeCount;
        public nint Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out nint cred);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint cred);

    public static string? Read(string target)
    {
        if (!CredRead(target, 1, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(p);
            var bytes = new byte[c.CredentialBlobSize];
            Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.Unicode.GetString(bytes);
        }
        finally { CredFree(p); }
    }

    public static bool Delete(string target) => CredDelete(target, 1, 0);
}

/// <summary>Looks for the fake key, or any 12-character piece of it, in bytes as UTF-8/Latin-1 and UTF-16LE.</summary>
public static class KeyScan
{
    public static List<string> Find(byte[] data, string key, int window = 12)
    {
        var hits = new List<string>();
        var asText = Encoding.Latin1.GetString(data);
        var asUtf16 = data.Length >= 2 ? Encoding.Unicode.GetString(data) : "";
        var asUtf16Odd = data.Length >= 3 ? Encoding.Unicode.GetString(data, 1, data.Length - 1) : "";
        foreach (var hay in new[] { asText, asUtf16, asUtf16Odd })
        {
            if (hay.Contains(key, StringComparison.Ordinal)) { hits.Add("whole key"); continue; }
            for (var i = 0; i + window <= key.Length; i++)
                if (hay.Contains(key.AsSpan(i, window), StringComparison.Ordinal)) { hits.Add($"key fragment at {i}"); break; }
        }
        return hits;
    }

    public static List<string> FindInTree(string root, string key, List<string> scanned)
    {
        var hits = new List<string>();
        if (!Directory.Exists(root)) return hits;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            byte[] bytes;
            try
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                bytes = ms.ToArray();
            }
            catch (Exception ex) { hits.Add($"{f}: unreadable ({ex.GetType().Name})"); continue; }
            scanned.Add($"{Path.GetRelativePath(root, f)} ({bytes.Length} B)");
            if (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var z = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
                    foreach (var e in z.Entries)
                    {
                        using var es = e.Open(); using var em = new MemoryStream(); es.CopyTo(em);
                        foreach (var h in Find(em.ToArray(), key)) hits.Add($"{f}!{e.FullName}: {h}");
                    }
                }
                catch (InvalidDataException) { }
            }
            foreach (var h in Find(bytes, key)) hits.Add($"{f}: {h}");
        }
        return hits;
    }
}
