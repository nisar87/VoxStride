namespace VoxStride.Core.Live;

/// <summary>Mouth shapes the characters can make (the art has one layer per shape).</summary>
public enum Viseme { Rest, Smile, Big, Sad, A, E, O, M, F, Laugh, Yawn }

/// <summary>
/// Audio-driven lip sync. Gemini Live sends audio without phoneme timing, so the mouth is driven by the audio that is
/// actually playing: loudness opens it, and "brightness" (zero-crossing rate: high for s/f/ee sounds, low for o/oo)
/// chooses its shape. Cheap enough to run on every 40 ms window.
/// </summary>
public static class LipSync
{
    public const int Window = 960; // 40 ms at 24 kHz

    /// <summary>Loudness (0..1) and brightness (0..1) of each 40 ms window of 16-bit mono PCM.</summary>
    public static (double[] Level, double[] Brightness) Analyse(byte[] pcm)
    {
        var n = pcm.Length / 2;
        var windows = Math.Max(1, (n + Window - 1) / Window);
        var level = new double[windows];
        var bright = new double[windows];
        for (var w = 0; w < windows; w++)
        {
            double sum = 0; var count = 0; var crossings = 0; short prev = 0;
            for (var i = w * Window; i < Math.Min(n, (w + 1) * Window); i++)
            {
                var s = (short)(pcm[2 * i] | (pcm[2 * i + 1] << 8));
                sum += (double)s * s;
                if (count > 0 && (s >= 0) != (prev >= 0) && Math.Abs(s - prev) > 200) crossings++; // ignore crossings in near-silence
                prev = s; count++;
            }
            level[w] = Math.Min(1, Math.Sqrt(sum / Math.Max(1, count)) / 7000);
            // speech: about 0.02 (vowels) to 0.25+ (fricatives) crossings per sample; map to 0..1
            bright[w] = Math.Clamp(crossings / (double)Math.Max(1, count) / 0.22, 0, 1);
        }
        return (level, bright);
    }

    /// <summary>
    /// The mouth shape for this moment of speech. <paramref name="smile"/> (from the mood) widens open shapes into a smile.
    /// </summary>
    public static Viseme Choose(double level, double brightness, double previousLevel, double smile)
    {
        if (level < 0.04) return previousLevel > 0.18 ? Viseme.M : smile > 0.8 ? Viseme.Smile : Viseme.Rest; // a quick close between syllables
        if (brightness > 0.55) return level < 0.22 ? Viseme.F : Viseme.E;
        if (brightness < 0.16 && level > 0.12) return Viseme.O;
        if (smile > 1.1 && level > 0.3) return Viseme.Big;
        return level < 0.1 ? Viseme.M : Viseme.A;
    }

    /// <summary>The mouth shape for a measured phonetic class (see <see cref="SpeechShapes"/>). Loudness still decides how
    /// far it opens (<see cref="CompanionPose.MouthOpen"/>); short dips between syllables still close the lips.</summary>
    public static Viseme FromShape(VoxStride.Contracts.VoiceShape shape, double level, double previousLevel, double smile) => shape switch
    {
        VoxStride.Contracts.VoiceShape.Silence => level < 0.04 && previousLevel > 0.18 ? Viseme.M : smile > 0.8 ? Viseme.Smile : Viseme.Rest,
        VoxStride.Contracts.VoiceShape.Closed => Viseme.M,
        VoxStride.Contracts.VoiceShape.Open => smile > 1.1 && level > 0.3 ? Viseme.Big : Viseme.A,
        VoxStride.Contracts.VoiceShape.Mid => level < 0.1 ? Viseme.M : Viseme.A,
        VoxStride.Contracts.VoiceShape.Spread or VoxStride.Contracts.VoiceShape.Teeth => Viseme.E,
        VoxStride.Contracts.VoiceShape.Round => Viseme.O,
        VoxStride.Contracts.VoiceShape.Soft => Viseme.F,
        _ => Choose(level, 0.3, previousLevel, smile),
    };
}
