"""Voice measures of the patient's speech (pitch, jitter, shimmer, harmonics-to-noise) with Praat via parselmouth.
Optional: without parselmouth (or on too little voiced audio) it returns nothing and the analysis simply has no acoustic columns."""
from __future__ import annotations

import numpy as np


def measure(audio: np.ndarray, sr: int = 16000) -> dict[str, float]:
    try:
        import parselmouth
        from parselmouth.praat import call
    except ImportError:
        return {}
    if len(audio) < sr * 2:
        return {}
    out: dict[str, float] = {}
    try:
        snd = parselmouth.Sound(np.asarray(audio, dtype="float64"), sampling_frequency=sr)
        f0 = snd.to_pitch(pitch_floor=75, pitch_ceiling=500).selected_array["frequency"]
        f0 = f0[f0 > 0]
        if len(f0) >= 20:
            out["f0_mean_hz"] = round(float(f0.mean()), 2)
            out["f0_std_hz"] = round(float(f0.std()), 2)
        pp = call(snd, "To PointProcess (periodic, cc)", 75, 500)
        for name, fn in (("jitter_local", lambda: call(pp, "Get jitter (local)", 0, 0, 0.0001, 0.02, 1.3)),
                         ("shimmer_local", lambda: call([snd, pp], "Get shimmer (local)", 0, 0, 0.0001, 0.02, 1.3, 1.6)),
                         ("hnr_db", lambda: call(snd.to_harmonicity(), "Get mean", 0, 0))):
            try:
                v = float(fn())
                if np.isfinite(v):
                    out[name] = round(v, 5)
            except Exception:   # not enough periodic signal for this measure
                pass
    except Exception:
        return out
    return out
