using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using VoxStride.Contracts;

namespace VoxStride.Providers;

/// <summary>
/// Saved voice samples, so picking a voice plays at once (owner request 2026-12-05: 6–10 s per voice was far too slow).
/// A sample is made once per voice and speaking style with the user's own key, stored on this PC
/// (%LocalAppData%\VoxStride\voice-samples), and reused. Samples for the voice list are made in the background at a pace
/// that stays inside the provider's per-minute limit (Gemini TTS allows 10 requests a minute); a voice the user picks
/// jumps the queue. Two requests for the same sample share one synthesis.
/// </summary>
public sealed class VoiceSampleCache(string folder)
{
    public const string SampleText = "Hi! This is how I sound. I'd love to talk with you.";

    private readonly ConcurrentDictionary<string, Task<byte[]?>> _inFlight = new(StringComparer.Ordinal);

    /// <summary>File name for one voice of one provider in one speaking style (a changed style makes a new sample).</summary>
    public static string Key(string provider, string voice, string? delivery)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SampleText + "\n" + (delivery ?? ""))))[..10].ToLowerInvariant();
        var safeVoice = new string(voice.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return $"{provider.ToLowerInvariant()}-{safeVoice}-{hash}.wav";
    }

    private string PathOf(string key) => Path.Combine(folder, key);

    public bool Has(string key) => File.Exists(PathOf(key));

    public byte[]? TryLoad(string key)
    {
        try { return File.Exists(PathOf(key)) ? File.ReadAllBytes(PathOf(key)) is { Length: >= 100 } b ? b : null : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>The saved sample, or a new one made with <paramref name="voice"/> and saved. Null when the voice service failed.</summary>
    public Task<byte[]?> GetOrCreateAsync(ICloudVoice voice, string key, CancellationToken ct)
    {
        if (TryLoad(key) is { } saved) return Task.FromResult<byte[]?>(saved);
        return _inFlight.GetOrAdd(key, k => CreateAsync(voice, k, ct));
    }

    private async Task<byte[]?> CreateAsync(ICloudVoice voice, string key, CancellationToken ct)
    {
        try
        {
            var wav = await voice.SynthesizeAsync(SampleText, ct).ConfigureAwait(false);
            if (wav is not { Length: >= 100 }) return null;
            try
            {
                Directory.CreateDirectory(folder);
                var tmp = PathOf(key) + ".tmp";
                await File.WriteAllBytesAsync(tmp, wav, CancellationToken.None).ConfigureAwait(false);
                File.Move(tmp, PathOf(key), overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Debug("tts", "voice sample not saved: " + ex.Message); }
            return wav;
        }
        catch (OperationCanceledException) { return null; }
        finally { _inFlight.TryRemove(key, out _); }
    }

    /// <summary>
    /// Makes the missing samples one at a time, at most one request per <paramref name="spacing"/> (stays inside the
    /// provider's per-minute limit), pausing <paramref name="backoff"/> after a failure and stopping after three failures in
    /// a row (no key, no quota, offline). Returns how many were made.
    /// </summary>
    public async Task<int> PrefetchAsync(IEnumerable<(ICloudVoice Voice, string Key)> items, TimeSpan spacing, TimeSpan backoff, CancellationToken ct)
    {
        int made = 0, failures = 0;
        foreach (var (voice, key) in items)
        {
            if (ct.IsCancellationRequested) break;
            if (Has(key)) continue;
            var started = DateTime.UtcNow;
            var wav = await GetOrCreateAsync(voice, key, ct).ConfigureAwait(false);
            if (wav is null)
            {
                if (ct.IsCancellationRequested || ++failures >= 3) break;
                try { await Task.Delay(backoff, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                continue;
            }
            failures = 0; made++;
            var wait = spacing - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero) { try { await Task.Delay(wait, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; } }
        }
        return made;
    }
}
