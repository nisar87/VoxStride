using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;

namespace VoxStride.Core.Web;

/// <summary>What the server says about a file before anything is downloaded.</summary>
public sealed record DownloadProbe(bool Ok, string? Error, string? Message, string FinalUrl, long? Length, string ContentType, string? ServerFileName, IReadOnlyList<string> Redirects);

/// <summary>What was actually received: final address, byte count, SHA-256 and the first bytes (for the type check).</summary>
public sealed record DownloadFetch(bool Ok, string? Error, string? Message, string FinalUrl, long Bytes, string Sha256, byte[] Head);

/// <summary>Fetches one file over https with redirects checked hop by hop. Implementations never execute or open anything.</summary>
public interface IWebDownloader
{
    Task<DownloadProbe> ProbeAsync(Uri url, CancellationToken ct);
    /// <param name="hopAllowed">Rule every address (first and each redirect) must pass BEFORE it is requested; returns a refusal or null.</param>
    Task<DownloadFetch> FetchAsync(Uri url, Stream destination, long maxBytes, Func<Uri, string?>? hopAllowed, CancellationToken ct);
}

/// <summary>Downloads through <see cref="SafeHttp"/> (public addresses only, every redirect hop checked first). Size is capped while streaming.</summary>
public sealed class HttpWebDownloader(SafeHttp http) : IWebDownloader
{
    public async Task<DownloadProbe> ProbeAsync(Uri url, CancellationToken ct)
    {
        var r = await http.SendAsync(url, HttpMethod.Head, ct).ConfigureAwait(false);
        try
        {
            if (r.Ok && r.Response!.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented or HttpStatusCode.Forbidden)
            {
                r.Dispose();
                r = await http.SendAsync(url, HttpMethod.Get, ct, rangeFirstByte: true).ConfigureAwait(false);
            }
            if (!r.Ok) return new DownloadProbe(false, r.Error, r.Message, r.FinalUrl, null, "", null, r.Hops);
            var resp = r.Response!;
            if ((int)resp.StatusCode >= 400) return new DownloadProbe(false, "http_error", $"The site answered with error {(int)resp.StatusCode}.", r.FinalUrl, null, "", null, r.Hops);
            var length = resp.Content.Headers.ContentRange?.Length ?? (resp.StatusCode == HttpStatusCode.PartialContent ? null : resp.Content.Headers.ContentLength);
            var cd = resp.Content.Headers.ContentDisposition;
            return new DownloadProbe(true, null, null, r.FinalUrl, length, resp.Content.Headers.ContentType?.MediaType ?? "", cd?.FileNameStar ?? cd?.FileName?.Trim('"'), r.Hops);
        }
        finally { r.Dispose(); }
    }

    public async Task<DownloadFetch> FetchAsync(Uri url, Stream destination, long maxBytes, Func<Uri, string?>? hopAllowed, CancellationToken ct)
    {
        using var r = await http.SendAsync(url, HttpMethod.Get, ct, hopAllowed: hopAllowed).ConfigureAwait(false);
        if (!r.Ok) return new DownloadFetch(false, r.Error, r.Message, r.FinalUrl, 0, "", []);
        var resp = r.Response!;
        if ((int)resp.StatusCode >= 400) return new DownloadFetch(false, "http_error", $"The site answered with error {(int)resp.StatusCode}.", r.FinalUrl, 0, "", []);
        if (resp.Content.Headers.ContentLength is { } declared && declared > maxBytes) return new DownloadFetch(false, "too_large", "The file is larger than allowed.", r.FinalUrl, 0, "", []);
        try
        {
            await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return await CopyAsync(body, destination, maxBytes, r.FinalUrl, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new DownloadFetch(false, "network_error", "The download failed: " + ex.Message, r.FinalUrl, 0, "", []);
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
}

/// <summary>
/// Which files may be downloaded: an allowlist of everyday document, image, audio and archive types whose first bytes
/// must match the extension. Executables, scripts, installers, shortcuts, macro-enabled and legacy binary Office files
/// (.doc/.xls/.ppt, which can carry macros) are never saved. Archive (.zip) contents are not inspected: nothing is
/// extracted or opened, and Windows marks the file as downloaded (Mark of the Web) so its contents get the same checks.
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

/// <summary>A checked download waiting for the user's approval (expires after 10 minutes). RunId is recorded for the audit
/// log only: the plan id is random and unguessable, and the download itself is always approved on screen.</summary>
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
