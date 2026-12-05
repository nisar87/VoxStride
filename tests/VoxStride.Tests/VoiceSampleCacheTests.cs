using VoxStride.Providers;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Saved voice samples (owner request 2026-12-05: picking a voice took 6–10 s). Made once, then instant; shared
/// when asked twice at once; a new speaking style makes a new sample; background making is paced and gives up politely.</summary>
public sealed class VoiceSampleCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vx-samples-" + Guid.NewGuid().ToString("N"));

    private sealed class FakeVoice(bool works = true, int delayMs = 0) : ICloudVoice
    {
        public int Calls;
        public async Task<byte[]?> SynthesizeAsync(string text, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (delayMs > 0) await Task.Delay(delayMs, ct);
            return works ? new byte[2000] : null;
        }
    }

    [Fact]
    public async Task A_sample_is_made_once_saved_and_then_played_from_disk()
    {
        var cache = new VoiceSampleCache(_dir);
        var voice = new FakeVoice();
        var key = VoiceSampleCache.Key("gemini", "Despina", "warm");
        Assert.False(cache.Has(key));
        Assert.NotNull(await cache.GetOrCreateAsync(voice, key, CancellationToken.None));
        Assert.True(cache.Has(key));
        Assert.NotNull(await new VoiceSampleCache(_dir).GetOrCreateAsync(voice, key, CancellationToken.None));   // a new run reads the file
        Assert.Equal(1, voice.Calls);
    }

    [Fact]
    public async Task Two_requests_for_the_same_sample_share_one_synthesis()
    {
        var cache = new VoiceSampleCache(_dir);
        var voice = new FakeVoice(delayMs: 100);
        var key = VoiceSampleCache.Key("openai", "marin", null);
        var a = cache.GetOrCreateAsync(voice, key, CancellationToken.None);
        var b = cache.GetOrCreateAsync(voice, key, CancellationToken.None);
        await Task.WhenAll(a, b);
        Assert.Equal(1, voice.Calls);
    }

    [Fact]
    public void The_key_changes_with_the_speaking_style_and_voice_but_is_a_safe_file_name()
    {
        var a = VoiceSampleCache.Key("gemini", "Despina", "warm");
        Assert.NotEqual(a, VoiceSampleCache.Key("gemini", "Despina", "flirty"));
        Assert.NotEqual(a, VoiceSampleCache.Key("gemini", "Aoede", "warm"));
        Assert.Equal(a, VoiceSampleCache.Key("Gemini", "Despina", "warm"));
        Assert.DoesNotContain("/", VoiceSampleCache.Key("gemini", "../evil\\name", null));
        Assert.EndsWith(".wav", a);
    }

    [Fact]
    public async Task Background_making_skips_saved_samples_and_stops_after_three_failures()
    {
        var cache = new VoiceSampleCache(_dir);
        var good = new FakeVoice();
        var keys = new[] { "g-a", "g-b", "g-c" }.Select(k => VoiceSampleCache.Key("gemini", k, null)).ToList();
        await cache.GetOrCreateAsync(good, keys[0], CancellationToken.None);
        var made = await cache.PrefetchAsync(keys.Select(k => ((ICloudVoice)good, k)), TimeSpan.Zero, TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(2, made);
        Assert.Equal(3, good.Calls);
        var bad = new FakeVoice(works: false);
        var more = Enumerable.Range(0, 6).Select(i => ((ICloudVoice)bad, VoiceSampleCache.Key("openai", "v" + i, null)));
        Assert.Equal(0, await cache.PrefetchAsync(more, TimeSpan.Zero, TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(3, bad.Calls);                                                                  // gave up after 3 in a row
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
}
