"""Soundtrack for QA videos: the script's speech clips placed on the timeline, cut where the script interrupts."""
import json, os
import numpy as np


def mix_soundtrack(script_path, duration, out):
    import wave
    sc = json.load(open(script_path)); base = os.path.dirname(os.path.abspath(script_path)); rate = 24000
    track = np.zeros(int(duration * rate) + 1, np.float32)
    cuts = sorted(e["t"] for e in sc.get("events", []) if e.get("interrupt"))
    speech = sc["speech"] if isinstance(sc["speech"], list) else [sc["speech"]]
    for c in speech:
        with wave.open(os.path.join(base, c["wav"])) as w:
            rate = w.getframerate(); x = np.frombuffer(w.readframes(w.getnframes()), "<i2").astype(np.float32) / 32768
        st = c["start"]; end = st + len(x) / rate
        cut = next((t for t in cuts if st <= t < end), end)          # barge-in: the speaker queue is cleared there
        x = x[:int((cut - st) * rate)]
        i0 = int(st * rate); track[i0:i0 + len(x)] += x[:max(0, len(track) - i0)]
    with wave.open(out, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(rate); w.writeframes((np.clip(track, -1, 1) * 32767).astype("<i2").tobytes())
    return out
