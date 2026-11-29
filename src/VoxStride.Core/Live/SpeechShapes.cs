using VoxStride.Contracts;

namespace VoxStride.Core.Live;

/// <summary>
/// Local, lightweight acoustic analysis of the speech VoxStride is about to play, so the mouth makes the right kind of
/// shape instead of only opening with loudness. Per 40 ms window: loudness, voicing (pitch autocorrelation), the first two
/// vowel formants (LPC spectral envelope peaks) and frication. These pick a phonetic class (<see cref="VoiceShape"/>):
/// open / mid / spread / rounded vowels, lip closures, sibilants and weak fricatives.
///
/// What it is not: a phoneme recogniser. It cannot tell "p" from "b" or read words; it classifies the sound. It costs well
/// under 1 % of one core in real time, runs when audio is queued (not when it plays), needs no model, network or API, and
/// never delays playback. Formant boundaries come from published vowel measurements (Peterson & Barney 1952; Hillenbrand
/// et al. 1995) widened to cover adult male and female voices.
/// </summary>
public static class SpeechShapes
{
    public const double WindowSeconds = 0.04;
    public const double SilenceLevel = 0.035;
    /// <summary>Spectral tilt (dB, 1.5–3.5 kHz over 0.15–1 kHz) above which an unvoiced sound counts as a sibilant.</summary>
    public const double SibilantTiltDb = 17;   // measured: breathy h ≈ 12 dB, s ≈ 22 dB (after pre-emphasis)

    /// <summary>Loudness, brightness (zero-crossing rate) and phonetic class of each 40 ms window of 16-bit mono PCM.</summary>
    public static (double[] Level, double[] Brightness, VoiceShape[] Shape) Analyse(byte[] pcm, int sampleRate)
    {
        var n = pcm.Length / 2;
        var win = Math.Max(160, (int)Math.Round(sampleRate * WindowSeconds));
        var windows = Math.Max(1, (n + win - 1) / win);
        var level = new double[windows];
        var bright = new double[windows];
        var shape = new VoiceShape[windows];
        var x = new float[win];
        var work = new Workspace(win);
        for (var w = 0; w < windows; w++)
        {
            var start = w * win; var count = Math.Min(win, n - start);
            double sum = 0; var crossings = 0; short prev = 0;
            for (var i = 0; i < count; i++)
            {
                var s = (short)(pcm[2 * (start + i)] | (pcm[2 * (start + i) + 1] << 8));
                x[i] = s / 32768f;
                sum += (double)s * s;
                if (i > 0 && (s >= 0) != (prev >= 0) && Math.Abs(s - prev) > 200) crossings++;
                prev = s;
            }
            level[w] = Math.Min(1, Math.Sqrt(sum / Math.Max(1, count)) / 7000);
            bright[w] = Math.Clamp(crossings / (double)Math.Max(1, count) / 0.22, 0, 1);
            shape[w] = count < win / 2 ? (level[w] < SilenceLevel ? VoiceShape.Silence : VoiceShape.Mid)
                : Classify(x.AsSpan(0, count), sampleRate, level[w], bright[w], work);
        }
        return (level, bright, shape);
    }

    /// <summary>Measured features of one window (exposed for tests and the QA tool).</summary>
    public readonly record struct Features(double Level, double Brightness, bool Voiced, double Periodicity, double F1, double F2, double TiltDb);

    public static VoiceShape Classify(ReadOnlySpan<float> x, int sampleRate, double level, double brightness) =>
        Classify(x, sampleRate, level, brightness, new Workspace(x.Length));

    public static Features Measure(ReadOnlySpan<float> x, int sampleRate, double level, double brightness)
    {
        var ws = new Workspace(x.Length);
        Measure(x, sampleRate, level, brightness, ws, out var f);
        return f;
    }

    private static VoiceShape Classify(ReadOnlySpan<float> x, int sampleRate, double level, double brightness, Workspace ws)
    {
        if (level < SilenceLevel) return VoiceShape.Silence;
        Measure(x, sampleRate, level, brightness, ws, out var f);
        return Decide(f);
    }

    /// <summary>The class for measured features (pure rules; see the type summary for the sources).</summary>
    public static VoiceShape Decide(in Features f)
    {
        if (f.Level < SilenceLevel) return VoiceShape.Silence;
        if (!f.Voiced)
            // sibilants (s, sh) concentrate their energy high up (rising spectral tilt); breathy h and f/th are flat and weak
            return f.Brightness >= 0.6 && f.Level >= 0.06 && f.TiltDb >= SibilantTiltDb ? VoiceShape.Teeth : f.Brightness >= 0.35 || f.Level < 0.1 ? VoiceShape.Soft : VoiceShape.Mid;
        if (f.Brightness >= 0.7) return VoiceShape.Teeth;                                     // voiced sibilant (z, zh)
        if (f.Level < 0.14 && f.F1 < 380 && f.TiltDb < -30) return VoiceShape.Closed;          // nasal murmur / closure (m, n, b)
        if (f.F1 >= 640) return VoiceShape.Open;
        if (f.F1 < 500 && f.F2 >= 1750) return VoiceShape.Spread;
        if (f.F2 < 1250 || (f.TiltDb < -28 && f.F2 < 1600)) return VoiceShape.Round;
        return VoiceShape.Mid;
    }

    private sealed class Workspace(int n)
    {
        public readonly double[] D = new double[n];
        public readonly double[] R = new double[32];
        public readonly double[] A = new double[32];
        public readonly double[] Tmp = new double[32];
    }

    private static void Measure(ReadOnlySpan<float> x, int sampleRate, double level, double brightness, Workspace ws, out Features f)
    {
        // 1. decimate to 10–16 kHz (boxcar low-pass): formants below 4 kHz are all that matter
        var factor = Math.Max(1, sampleRate / 11000);
        var fs = sampleRate / (double)factor;
        var m = x.Length / factor;
        var d = ws.D;
        double mean = 0;
        for (var i = 0; i < m; i++)
        {
            double s = 0;
            for (var k = 0; k < factor; k++) s += x[i * factor + k];
            d[i] = s / factor; mean += d[i];
        }
        mean /= Math.Max(1, m);
        for (var i = 0; i < m; i++) d[i] -= mean;

        // 2. voicing: normalised autocorrelation peak for pitch 70–400 Hz
        double r0 = 0;
        for (var i = 0; i < m; i++) r0 += d[i] * d[i];
        double best = 0;
        var lo = (int)(fs / 400); var hi = Math.Min(m / 2, (int)(fs / 70));
        for (var lag = lo; lag <= hi; lag++)
        {
            double r = 0, e = 0;
            for (var i = 0; i + lag < m; i++) { r += d[i] * d[i + lag]; e += d[i + lag] * d[i + lag]; }
            var nr = r / Math.Sqrt(Math.Max(1e-12, r0 * e));
            if (nr > best) best = nr;
        }
        var voiced = best > 0.45;

        // 3. LPC spectral envelope (pre-emphasis, Hamming window, autocorrelation + Levinson–Durbin)
        var p = Math.Clamp((int)(fs / 1000) + 2, 8, 18);
        var prevS = 0.0;
        for (var i = 0; i < m; i++)
        {
            var s = d[i];
            var y = s - 0.94 * prevS; prevS = s;
            d[i] = y * (0.54 - 0.46 * Math.Cos(2 * Math.PI * i / Math.Max(1, m - 1)));
        }
        var R = ws.R; var A = ws.A; var T = ws.Tmp;
        for (var k = 0; k <= p; k++) { double r = 0; for (var i = 0; i + k < m; i++) r += d[i] * d[i + k]; R[k] = r; }
        R[0] *= 1.0001;
        Array.Clear(A); A[0] = 1; var err = R[0];
        for (var i = 1; i <= p && err > 1e-12; i++)
        {
            var acc = R[i];
            for (var j = 1; j < i; j++) acc += A[j] * R[i - j];
            var kk = -acc / err;
            Array.Copy(A, T, i);
            for (var j = 1; j < i; j++) A[j] = T[j] + kk * T[i - j];
            A[i] = kk;
            err *= 1 - kk * kk;
        }
        // envelope 150–3800 Hz every 25 Hz: peaks = formants; low/high band balance = spectral tilt
        double f1 = 0, f2 = 0, prevE = 0, prevPrev = 0, low = 0, high = 0; int nl = 0, nh = 0;
        for (var hz = 150.0; hz <= 3800 + 1e-6; hz += 25)
        {
            var w = 2 * Math.PI * hz / fs;
            double re = 1, im = 0;
            for (var k = 1; k <= p; k++) { re += A[k] * Math.Cos(w * k); im -= A[k] * Math.Sin(w * k); }
            var e = 1 / Math.Max(1e-12, re * re + im * im);
            if (hz <= 1000) { low += e; nl++; } else if (hz >= 1500 && hz <= 3500) { high += e; nh++; }
            if (hz > 175 && prevE > prevPrev && prevE >= e)
            {
                var peak = hz - 25;
                if (f1 == 0 && peak >= 200) f1 = peak;
                else if (f1 > 0 && f2 == 0 && peak >= f1 + 200) f2 = peak;
            }
            prevPrev = prevE; prevE = e;
        }
        if (f1 == 0) f1 = 500;
        if (f2 == 0) f2 = Math.Max(f1 + 300, 1500);
        var tilt = 10 * Math.Log10(Math.Max(1e-12, high / Math.Max(1, nh)) / Math.Max(1e-12, low / Math.Max(1, nl)));
        f = new Features(level, brightness, voiced, best, f1, f2, tilt);
    }
}
