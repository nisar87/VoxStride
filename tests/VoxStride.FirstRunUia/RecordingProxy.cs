using System.IO;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace VoxStride.FirstRunUia;

/// <summary>
/// Local HTTP proxy the app is started behind (HTTPS_PROXY / HTTP_PROXY, honoured by .NET's default HttpClient proxy).
/// It records every request head it receives in clear text (CONNECT host:port, or a whole plain-HTTP request) and opens a
/// tunnel only to the hosts in <c>allowed</c>; everything else gets 403 and nothing leaves the runner. With an empty
/// allow-list the app is effectively offline.
/// </summary>
public sealed class RecordingProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly HashSet<string> _allowed;
    private readonly CancellationTokenSource _cts = new();
    public ConcurrentQueue<Entry> Log { get; } = new();
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string Url => $"http://127.0.0.1:{Port}";

    public sealed class Entry(DateTime at, string head, string target)
    {
        public DateTime At { get; } = at;
        public string Head { get; } = head;
        public string Target { get; } = target;
        public bool Tunnelled { get; set; }
        public long BytesUp { get; set; }
        public long BytesDown { get; set; }
    }

    public RecordingProxy(IEnumerable<string> allowedHostPorts)
    {
        _allowed = new HashSet<string>(allowedHostPorts, StringComparer.OrdinalIgnoreCase);
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch (Exception) { return; }
            _ = Task.Run(() => Handle(c));
        }
    }

    private async Task Handle(TcpClient client)
    {
        using var _ = client;
        var s = client.GetStream();
        var buf = new byte[65536];
        var used = 0;
        try
        {
            while (used < buf.Length)
            {
                var n = await s.ReadAsync(buf.AsMemory(used), _cts.Token);
                if (n == 0) break;
                used += n;
                if (IndexOf(buf, used, "\r\n\r\n"u8) >= 0) break;
            }
        }
        catch (Exception) { return; }
        var headEnd = IndexOf(buf, used, "\r\n\r\n"u8);
        var head = Encoding.Latin1.GetString(buf, 0, headEnd < 0 ? used : headEnd + 4);
        var first = head.Split("\r\n")[0];
        var parts = first.Split(' ');
        var isConnect = parts.Length >= 2 && parts[0] == "CONNECT";
        var target = parts.Length >= 2 ? parts[1] : "";
        var entry = new Entry(DateTime.UtcNow, Encoding.Latin1.GetString(buf, 0, used), target);
        if (!isConnect || !_allowed.Contains(target))
        {
            Log.Enqueue(entry);
            try { await s.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), _cts.Token); } catch (Exception) { }
            return;
        }
        entry.Tunnelled = true;
        Log.Enqueue(entry);
        var hp = target.Split(':');
        using var upstream = new TcpClient();
        try { await upstream.ConnectAsync(hp[0], int.Parse(hp[1], System.Globalization.CultureInfo.InvariantCulture), _cts.Token); }
        catch (Exception)
        {
            try { await s.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), _cts.Token); } catch (Exception) { }
            return;
        }
        await s.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), _cts.Token);
        var u = upstream.GetStream();
        var extra = used - (headEnd + 4);
        if (extra > 0) await u.WriteAsync(buf.AsMemory(headEnd + 4, extra), _cts.Token);
        var up = Pump(s, u, n => entry.BytesUp += n);
        var down = Pump(u, s, n => entry.BytesDown += n);
        await Task.WhenAny(up, down);
    }

    private async Task Pump(NetworkStream from, NetworkStream to, Action<long> count)
    {
        var b = new byte[16384];
        try
        {
            while (true)
            {
                var n = await from.ReadAsync(b, _cts.Token);
                if (n == 0) return;
                count(n);
                await to.WriteAsync(b.AsMemory(0, n), _cts.Token);
            }
        }
        catch (Exception) { }
    }

    private static int IndexOf(byte[] b, int len, ReadOnlySpan<byte> pat) => b.AsSpan(0, len).IndexOf(pat);

    public void Dispose() { _cts.Cancel(); _listener.Stop(); }
}
