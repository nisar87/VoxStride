using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using VoxStride.Core.Policy;

namespace VoxStride.Core.Web;

/// <summary>What the server says about a file before anything is downloaded.</summary>
public sealed record DownloadProbe(bool Ok, string? Error, string? Message, string FinalUrl, long? Length, string ContentType, string? ServerFileName, IReadOnlyList<string> Redirects);

/// <summary>What was actually received: final address, byte count, SHA-256 and the first bytes (for the type check).</summary>
public sealed record DownloadFetch(bool Ok, string? Error, string? Message, string FinalUrl, long Bytes, string Sha256, byte[] Head);

/// <summary>Fetches one file over https with redirects checked hop by hop. Implementations never execute or open anything.</summary>
public interface IWebDownloader
{
    Task<DownloadProbe> ProbeAsync(Uri url, CancellationToken ct);
    Task<DownloadFetch> FetchAsync(Uri url, Stream destination, long maxBytes, CancellationToken ct);
}

/// <summary>
/// The only HTTP client VoxStride uses for files: GET/HEAD only, https only, no cookies, no credentials, no proxy, at
/// most 5 redirects each re-checked against <see cref="WebUrlPolicy"/> (and the user's blocked sites), and every
/// connection refused unless the resolved address is on the public internet (no local network, no cloud metadata,
/// defeating DNS rebinding). Size is capped while streaming.
/// </summary>
public sealed class HttpWebDownloader : IWebDownloader, IDisposable
{
    public const int MaxRedirects = 5;
    private readonly HttpClient _http;
    private readonly UserPermissions _permissions;

    public HttpWebDownloader(UserPermissions? permissions = null, HttpMessageHandler? handler = null)
    {
        _permissions = permissions ?? UserPermissions.Default;
        _http = new HttpClient(handler ?? CreateHandler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("VoxStride/1.0 (+downloads on the user's request)");
    }

    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        Credentials = null,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
            var ip = addresses.FirstOrDefault(IpRanges.IsPublic)
                ?? throw new HttpRequestException("Refused: " + context.DnsEndPoint.Host + " does not resolve to a public internet address.");
            if (addresses.Any(a => !IpRanges.IsPublic(a))) throw new HttpRequestException("Refused: " + context.DnsEndPoint.Host + " also resolves to a private address.");
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(new IPEndPoint(ip, context.DnsEndPoint.Port), ct).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        },
    };

    private async Task<(HttpResponseMessage? Response, string Final, List<string> Hops, (string Code, string Message)? Error)> SendAsync(Uri url, HttpMethod method, bool range, CancellationToken ct)
    {
        var hops = new List<string>();
        var current = url;
        for (var i = 0; ; i++)
        {
            if (WebUrlPolicy.Check(current, _permissions, modelSupplied: false) is { } bad) return (null, current.AbsoluteUri, hops, bad);
            using var req = new HttpRequestMessage(method, current);
            if (range) req.Headers.Range = new RangeHeaderValue(0, 0);
            var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } loc)
            {
                resp.Dispose();
                if (i >= MaxRedirects) return (null, current.AbsoluteUri, hops, ("too_many_redirects", "The address redirected too many times."));
                hops.Add(current.AbsoluteUri);
                current = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                continue;
            }
            return (resp, current.AbsoluteUri, hops, null);
        }
    }

    public async Task<DownloadProbe> ProbeAsync(Uri url, CancellationToken ct)
    {
        try
        {
            var (resp, final, hops, err) = await SendAsync(url, HttpMethod.Head, false, ct).ConfigureAwait(false);
            if (err is { } e) return new DownloadProbe(false, e.Code, e.Message, final, null, "", null, hops);
            if (resp!.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented or HttpStatusCode.Forbidden)
            {
                resp.Dispose();
                (resp, final, hops, err) = await SendAsync(url, HttpMethod.Get, true, ct).ConfigureAwait(false);
                if (err is { } e2) return new DownloadProbe(false, e2.Code, e2.Message, final, null, "", null, hops);
            }
            using (resp)
            {
                if ((int)resp!.StatusCode >= 400) return new DownloadProbe(false, "http_error", $"The site answered with error {(int)resp.StatusCode}.", final, null, "", null, hops);
                var length = resp.Content.Headers.ContentRange?.Length ?? (resp.StatusCode == HttpStatusCode.PartialContent ? null : resp.Content.Headers.ContentLength);
                var cd = resp.Content.Headers.ContentDisposition;
                return new DownloadProbe(true, null, null, final, length, resp.Content.Headers.ContentType?.MediaType ?? "", cd?.FileNameStar ?? cd?.FileName?.Trim('"'), hops);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new DownloadProbe(false, "network_error", "The site couldn't be reached: " + ex.Message, url.AbsoluteUri, null, "", null, []);
        }
    }

    public async Task<DownloadFetch> FetchAsync(Uri url, Stream destination, long maxBytes, CancellationToken ct)
    {
        try
        {
            var (resp, final, _, err) = await SendAsync(url, HttpMethod.Get, false, ct).ConfigureAwait(false);
            if (err is { } e) return new DownloadFetch(false, e.Code, e.Message, final, 0, "", []);
            using (resp)
            {
                if ((int)resp!.StatusCode >= 400) return new DownloadFetch(false, "http_error", $"The site answered with error {(int)resp.StatusCode}.", final, 0, "", []);
                if (resp.Content.Headers.ContentLength is { } declared && declared > maxBytes) return new DownloadFetch(false, "too_large", "The file is larger than allowed.", final, 0, "", []);
                await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                return await CopyAsync(body, destination, maxBytes, final, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new DownloadFetch(false, "network_error", "The download failed: " + ex.Message, url.AbsoluteUri, 0, "", []);
        }
    }

    /// <summary>Streams with a hard byte cap, hashing as it goes.</summary>
    public static async Task<DownloadFetch> CopyAsync(Stream body, Stream destination, long maxBytes, string final, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        var head = new List<byte>(16);
        long total = 0;
        int read;
        while ((read = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes) return new DownloadFetch(false, "too_large", "The file is larger than allowed; the download was stopped.", final, total, "", []);
            if (head.Count < 16) head.AddRange(buffer.Take(Math.Min(read, 16 - head.Count)));
            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        return new DownloadFetch(true, null, null, final, total, Convert.ToHexString(hash.GetHashAndReset()), [.. head]);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Which files may be downloaded: an allowlist of everyday document, image, audio and archive types whose first bytes
/// must match the extension. Executables, scripts, installers, shortcuts and macro-enabled Office files are never saved.
/// </summary>
public static class DownloadTypes
{
    private static readonly Dictionary<string, Func<byte[], bool>> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = h => Starts(h, "%PDF"u8),
        [".png"] = h => Starts(h, [0x89, 0x50, 0x4E, 0x47]),
        [".jpg"] = h => Starts(h, [0xFF, 0xD8, 0xFF]),
        [".jpeg"] = h => Starts(h, [0xFF, 0xD8, 0xFF]),
        [".gif"] = h => Starts(h, "GIF8"u8),
        [".webp"] = h => Starts(h, "RIFF"u8) && h.Length >= 12 && h.AsSpan(8, 4).SequenceEqual("WEBP"u8),
        [".bmp"] = h => Starts(h, "BM"u8),
        [".zip"] = Zip, [".docx"] = Zip, [".xlsx"] = Zip, [".pptx"] = Zip, [".odt"] = Zip, [".ods"] = Zip, [".odp"] = Zip, [".epub"] = Zip,
        [".doc"] = Ole, [".xls"] = Ole, [".ppt"] = Ole,
        [".mp3"] = h => Starts(h, "ID3"u8) || h.Length >= 2 && h[0] == 0xFF && (h[1] & 0xE0) == 0xE0,
        [".mp4"] = h => h.Length >= 8 && h.AsSpan(4, 4).SequenceEqual("ftyp"u8),
        [".m4a"] = h => h.Length >= 8 && h.AsSpan(4, 4).SequenceEqual("ftyp"u8),
        [".wav"] = h => Starts(h, "RIFF"u8) && h.Length >= 12 && h.AsSpan(8, 4).SequenceEqual("WAVE"u8),
        [".ogg"] = h => Starts(h, "OggS"u8),
        [".webm"] = h => Starts(h, [0x1A, 0x45, 0xDF, 0xA3]),
        [".txt"] = Text, [".csv"] = Text, [".tsv"] = Text, [".json"] = Text, [".md"] = Text, [".ics"] = Text, [".xml"] = Text, [".log"] = Text,
    };

    private static readonly Dictionary<string, string> ByMime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/pdf"] = ".pdf", ["image/png"] = ".png", ["image/jpeg"] = ".jpg", ["image/gif"] = ".gif", ["image/webp"] = ".webp",
        ["application/zip"] = ".zip", ["text/csv"] = ".csv", ["text/plain"] = ".txt", ["application/json"] = ".json", ["text/calendar"] = ".ics",
        ["audio/mpeg"] = ".mp3", ["video/mp4"] = ".mp4", ["audio/wav"] = ".wav",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
    };

    public static IReadOnlyCollection<string> Extensions => Allowed.Keys;

    private static bool Starts(byte[] h, ReadOnlySpan<byte> sig) => h.Length >= sig.Length && h.AsSpan(0, sig.Length).SequenceEqual(sig);
    private static bool Zip(byte[] h) => Starts(h, [0x50, 0x4B, 0x03, 0x04]);
    private static bool Ole(byte[] h) => Starts(h, [0xD0, 0xCF, 0x11, 0xE0]);
    private static bool Text(byte[] h) => !h.Contains((byte)0) && !LooksExecutable(h);

    /// <summary>Windows/ELF/Mach-O executables and script shebangs, whatever the name says.</summary>
    public static bool LooksExecutable(byte[] h) =>
        Starts(h, "MZ"u8) || Starts(h, [0x7F, 0x45, 0x4C, 0x46]) || Starts(h, "#!"u8) || Starts(h, [0xCF, 0xFA, 0xED, 0xFE]) || Starts(h, [0xCA, 0xFE, 0xBA, 0xBE]);

    public static bool IsAllowedExtension(string ext) => Allowed.ContainsKey(ext);

    public static string? ExtensionForMime(string mime) => ByMime.TryGetValue(mime, out var e) ? e : null;

    /// <summary>Do the received bytes really look like the file type the name claims?</summary>
    public static bool ContentMatches(string ext, byte[] head) => !LooksExecutable(head) && Allowed.TryGetValue(ext, out var f) && f(head);

    /// <summary>
    /// A safe local file name: path parts, control and invisible characters, Windows-invalid characters, leading dots
    /// and trailing dots/spaces removed; reserved device names refused. Returns null when nothing usable is left.
    /// </summary>
    public static string? SafeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = Uri.UnescapeDataString(raw);
        s = s.Split('/', '\\').Last();
        s = WebText.Clean(s, 200);
        s = new string(s.Where(c => c >= 32 && "<>:\"/\\|?*".IndexOf(c) < 0).ToArray()).Trim().TrimEnd('.', ' ').TrimStart('.', ' ');
        if (s.Length == 0 || s is "." or "..") return null;
        var stem = Path.GetFileNameWithoutExtension(s);
        if (Tools.CreateFolderTool.IsReservedName(stem) || stem.Length == 0) return null;
        if (s.Length > 120) s = stem[..Math.Min(stem.Length, 110)] + Path.GetExtension(s)[..Math.Min(Path.GetExtension(s).Length, 10)];
        return s;
    }
}

/// <summary>A checked download waiting for the user's approval (expires after 10 minutes).</summary>
public sealed record DownloadPlan(string Id, Guid RunId, Uri Url, string FinalUrl, string FileName, long? Length, string ContentType, DateTimeOffset At, bool Probed);

public sealed class DownloadPlans(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, DownloadPlan> _plans = new(StringComparer.Ordinal);
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public DateTimeOffset Now => _time.GetUtcNow();

    public DownloadPlan Add(Guid runId, Uri url, string final, string name, long? length, string type, bool probed)
    {
        foreach (var (k, v) in _plans) if (_time.GetUtcNow() - v.At > Lifetime) _plans.TryRemove(k, out _);
        var p = new DownloadPlan("dl" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), runId, url, final, name, length, type, _time.GetUtcNow(), probed);
        _plans[p.Id] = p;
        return p;
    }

    public DownloadPlan? Get(string id) => _plans.TryGetValue(id, out var p) && _time.GetUtcNow() - p.At <= Lifetime ? p : null;
    public void Remove(string id) => _plans.TryRemove(id, out _);
}
