"""Speech recognition behind one seam, so the engine can change without touching the analysis.

Every engine returns segments shaped like faster-whisper's: .start .end .text .words[(.start .end .word .probability)].
  faster-whisper (default)  NEUROVOX_STT_MODEL = size name or a local CTranslate2 folder (e.g. a fine-tuned Whisper converted with
                            ct2-transformers-converter).
  transformers              NEUROVOX_STT_MODEL_ID = any Hugging Face ASR model id or local folder: a fine-tuned Whisper, a Turkish
                            wav2vec2/CTC model, ... (word timestamps come from the pipeline; confidence is not available = 1.0).
Select with NEUROVOX_STT_ENGINE; the engine and model are reported in stt_model_version, so every analysis says what produced it.
"""
from __future__ import annotations

import os
from types import SimpleNamespace as NS

SR = 16000
GAP_S = 1.0   # a pause this long starts a new segment for engines that only give words


def group_words(words: list, gap: float = GAP_S) -> list:
    """Words -> segments (a new one after a pause of `gap` seconds), like Whisper's segments."""
    out: list = []
    for w in words:
        if out and w.start - out[-1].end < gap:
            out[-1].words.append(w); out[-1].end = w.end; out[-1].text += " " + w.word.strip()
        else:
            out.append(NS(start=w.start, end=w.end, text=w.word.strip(), words=[w]))
    return out


_pipe = None


def _transformers(audio, language: str, model_id: str):
    global _pipe
    import torch
    from transformers import pipeline
    if _pipe is None:
        device = 0 if os.environ.get("NEUROVOX_DEVICE") == "cuda" and torch.cuda.is_available() else -1
        _pipe = pipeline("automatic-speech-recognition", model=model_id, device=device)
    kw = {"generate_kwargs": {"language": language, "task": "transcribe"}} if "whisper" in model_id.lower() else {}
    res = _pipe({"raw": audio, "sampling_rate": SR}, return_timestamps="word", chunk_length_s=30, **kw)
    words = []
    for c in res.get("chunks", []):
        s, e = c.get("timestamp") or (None, None)
        if not str(c.get("text", "")).strip() or s is None:
            continue
        words.append(NS(start=float(s), end=float(e if e is not None else s), word=" " + c["text"].strip(), probability=1.0))
    return group_words(words)


def engine_name() -> str:
    return os.environ.get("NEUROVOX_STT_ENGINE", "faster-whisper")


def transcribe(audio, language: str, whisper_getter, whisper_size: str, opts: dict) -> tuple[list, str]:
    """-> (segments, version string for stt_model_version)."""
    eng = engine_name()
    if eng == "transformers":
        model_id = os.environ["NEUROVOX_STT_MODEL_ID"]
        return _transformers(audio, language, model_id), f"transformers/{model_id}"
    if eng != "faster-whisper":
        raise ValueError(f"unknown NEUROVOX_STT_ENGINE '{eng}' (faster-whisper | transformers)")
    return list(whisper_getter().transcribe(audio, language=language, **opts)[0]), f"faster-whisper/{whisper_size}"
