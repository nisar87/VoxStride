"""Synthetic labelled speech for animation QA (no recorded voices): Klatt-style formant synthesis of a sentence-like
sequence of vowels, fricatives, nasal closures and pauses, with the mouth class of every segment as ground truth.
Also writes a QA script (conversation events) for tools/ArtisticQa.

    python3 -I tools/AvatarArt/qa_speech.py <out-dir> [--voice female|male] [--seed 1]
Outputs speech.wav (24 kHz 16-bit mono), labels.json and script.json. Synthetic speech checks the analysis and the
motion pipeline; it is not a substitute for listening to real voice sessions on the owner's PC."""
import argparse, json, math, os, wave
import numpy as np

RATE = 24000
# Hillenbrand et al. (1995) formants (F1, F2, F3): male / female
VOWELS = {
    "a": ([768, 1333, 2522], [936, 1551, 2815], "Open"), "ae": ([665, 1799, 2605], [860, 2050, 2850], "Open"),
    "i": ([342, 2322, 3000], [437, 2761, 3372], "Spread"), "u": ([378, 997, 2343], [459, 1105, 2735], "Round"),
    "o": ([497, 910, 2459], [555, 1035, 2828], "Round"), "e": ([476, 2089, 2691], [536, 2530, 3047], "Spread"),
}


def resonate(x, f, bw):
    r = math.exp(-math.pi * bw / RATE); c = 2 * r * math.cos(2 * math.pi * f / RATE); d = -r * r; g = 1 - c - d
    y = np.zeros_like(x); y1 = y2 = 0.0
    for i in range(len(x)):
        v = g * x[i] + c * y1 + d * y2; y2 = y1; y1 = v; y[i] = v
    return y


def norm(x, rms):
    return x / max(1e-9, np.sqrt(np.mean(x ** 2))) * rms


def vowel(formants, f0, dur, rng, rms=0.3):
    n = int(RATE * dur); src = np.zeros(n); ph = 0.0
    for i in range(n):
        ph += f0 * (1 + 0.04 * math.sin(i / RATE * 2 * math.pi * 1.5) + 0.01 * (rng.random() - 0.5)) / RATE
        if ph >= 1: ph -= 1; src[i] = 1
    a1 = a2 = 0.0
    for i in range(n): a1 = 0.97 * a1 + src[i]; a2 = 0.97 * a2 + a1; src[i] = a2
    for f, bw in zip(formants, (80, 100, 140)): src = resonate(src, f, bw)
    return norm(src, rms)


def noise(dur, rms, high, rng):
    x = rng.uniform(-1, 1, int(RATE * dur))
    if high:
        x = resonate(x, 6000, 2500); x = np.diff(x, prepend=0)
    return norm(x, rms)


def ramp(x, ms=12):
    k = min(len(x) // 2, int(RATE * ms / 1000))
    if k > 0:
        w = 0.5 - 0.5 * np.cos(np.linspace(0, math.pi, k)); x[:k] *= w; x[-k:] *= w[::-1]
    return x


def sentence(voice, seed):
    rng = np.random.default_rng(seed)
    f0 = 210 if voice == "female" else 115
    idx = 1 if voice == "female" else 0
    # "hello, I see you’re working on the old file; shall we save it?" – rough segment plan
    plan = ["pause:0.4", "soft:0.06", "e:0.12", "closed:0.07", "o:0.22", "pause:0.25", "a:0.18", "i:0.14", "teeth:0.12", "i:0.2",
            "u:0.16", "closed:0.06", "a:0.14", "teeth:0.08", "o:0.18", "pause:0.18", "soft:0.07", "a:0.2", "closed:0.08",
            "ae:0.16", "teeth:0.1", "e:0.18", "soft:0.08", "i:0.12", "pause:0.5"]
    out, labels, t = [], [], 0.0
    for k, item in enumerate(plan):
        kind, d = item.split(":"); d = float(d) * (0.9 + 0.2 * rng.random())
        if kind == "pause": seg = np.zeros(int(RATE * d)); lab = "Silence"
        elif kind == "closed": seg = norm(resonate(vowel([250], f0, d, rng, 0.3), 250, 60), 0.02); lab = "Closed"
        elif kind == "teeth": seg = noise(d, 0.08, True, rng); lab = "Teeth"
        elif kind == "soft": seg = noise(d, 0.012, False, rng); lab = "Soft"
        else:
            fm = VOWELS[kind][idx]; seg = vowel(fm, f0 * (1.1 - 0.2 * t / 4), d, rng, 0.25 + 0.1 * rng.random()); lab = VOWELS[kind][2]
        seg = ramp(seg.copy()); out.append(seg)
        labels.append({"from": round(t, 3), "to": round(t + len(seg) / RATE, 3), "shape": lab}); t += len(seg) / RATE
    return np.concatenate(out), labels


def main():
    ap = argparse.ArgumentParser(); ap.add_argument("out"); ap.add_argument("--voice", default="female"); ap.add_argument("--seed", type=int, default=1)
    a = ap.parse_args(); os.makedirs(a.out, exist_ok=True)
    parts, labels, t = [], [], 0.0
    for k in range(3):                                   # three sentences
        s, lab = sentence(a.voice, a.seed + k)
        for l in lab: labels.append({"from": round(l["from"] + t, 3), "to": round(l["to"] + t, 3), "shape": l["shape"]})
        parts.append(s); t += len(s) / RATE
    x = np.concatenate(parts); pcm = (np.clip(x, -1, 1) * 32767).astype("<i2")
    with wave.open(os.path.join(a.out, "speech.wav"), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(pcm.tobytes())
    json.dump(labels, open(os.path.join(a.out, "labels.json"), "w"), indent=0)
    start = 4.0; end = start + t
    script = {"fps": 30, "duration": round(end + 12, 2),
              "speech": {"wav": "speech.wav", "start": start, "labels": labels},
              "events": [
                  {"t": 0.5, "state": "Listening"},
                  {"t": 2.0, "state": "Hearing"}, {"t": 2.0, "userText": "hi Nova, can you save my file?"},
                  {"t": 3.2, "state": "Thinking"},
                  {"t": start, "state": "Speaking"}, {"t": start, "assistantText": "Hello! Sure, I'll save it.", "turnStart": True},
                  {"t": round(end, 2), "state": "Working"}, {"t": round(end, 2), "toolStarted": True},
                  {"t": round(end + 1.5, 2), "state": "AwaitingYes"},
                  {"t": round(end + 3.0, 2), "state": "Working"},
                  {"t": round(end + 4.0, 2), "toolFinished": {"ok": True, "changed": True}}, {"t": round(end + 4.0, 2), "state": "Listening"},
                  {"t": round(end + 6.5, 2), "poke": True},
                  {"t": round(end + 8.5, 2), "state": "Error"},
                  {"t": round(end + 10.0, 2), "state": "Listening"},
              ]}
    json.dump(script, open(os.path.join(a.out, "script.json"), "w"), indent=1)
    print(f"{t:.1f} s of {a.voice} synthetic speech, {len(labels)} labelled segments -> {a.out}")


if __name__ == "__main__":
    main()
