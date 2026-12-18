import importlib
import sys
from pathlib import Path

import pytest
from fastapi.testclient import TestClient

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))


@pytest.fixture()
def app_module(tmp_path, monkeypatch):
    monkeypatch.setenv("NEUROVOX_AUDIO_ROOT", str(tmp_path))
    monkeypatch.setenv("NEUROVOX_AI_API_KEY", "secret")
    import app
    return importlib.reload(app)


def test_analyze_requires_api_key(app_module):
    c = TestClient(app_module.app)
    assert c.post("/analyze", json={"audio_path": "a.wav"}).status_code == 401
    assert c.post("/analyze", json={"audio_path": "a.wav"}, headers={"X-Api-Key": "wrong"}).status_code == 401


def test_path_traversal_is_confined_to_audio_root(app_module, tmp_path):
    outside = tmp_path.parent / "outside.wav"
    outside.write_bytes(b"x")
    c = TestClient(app_module.app)
    r = c.post("/analyze", json={"audio_path": "../outside.wav"}, headers={"X-Api-Key": "secret"})
    assert r.status_code == 404  # basename is looked up inside the root only


def test_missing_key_config_fails_closed(tmp_path, monkeypatch):
    monkeypatch.setenv("NEUROVOX_AUDIO_ROOT", str(tmp_path))
    monkeypatch.delenv("NEUROVOX_AI_API_KEY", raising=False)
    import app
    app = importlib.reload(app)
    assert TestClient(app.app).post("/analyze", json={"audio_path": "a.wav"}, headers={"X-Api-Key": ""}).status_code == 401


def test_lexical_metrics(app_module):
    m = app_module.lexical_metrics("bir bir iki üç")
    assert m["total_words"] == 4
    assert m["ttr"] == 0.75


def test_word_access_counts_repetition_and_vague(app_module):
    class Seg:
        def __init__(self, s, e): self.start, self.end = s, e
    r = app_module.word_access_candidates("şey şey ev", [Seg(0, 1), Seg(3, 4)])
    assert r["repetition_candidates"] == 1.0
    assert r["anomia_candidate_pauses"] == 1.0
    assert r["circumlocution_candidates"] == 1.0


def test_predict_without_model_is_503(app_module, tmp_path, monkeypatch):
    monkeypatch.setenv("NEUROVOX_MODEL_DIR", str(tmp_path / "none"))
    r = TestClient(app_module.app).post("/predict", json={"features": {"a": 1.0}}, headers={"X-Api-Key": "secret"})
    assert r.status_code == 503


def test_analyze_upload_requires_key_and_rejects_garbage(app_module):
    c = TestClient(app_module.app)
    f = {"file": ("a.wav", b"not audio")}
    assert c.post("/analyze-upload", files=f).status_code == 401
    assert c.post("/analyze-upload", files=f, headers={"X-Api-Key": "secret"}).status_code == 422


def test_train_endpoint_returns_artifact_zip(app_module, monkeypatch):
    pytest.importorskip("pandas")
    pytest.importorskip("sklearn")
    import io, zipfile
    sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "neurovox_pipeline"))
    rows = ["participant_code,visit_id,visit_type,outcome_label,f1,f2"]
    for p in range(12):
        for v in range(2):
            rows.append(f"P{p},{p}-{v},Baseline,{p % 2},{(p % 2) + v * 0.1},{p * 0.3}")
    c = TestClient(app_module.app)
    f = {"file": ("t.csv", "\n".join(rows).encode())}
    assert c.post("/train", files=f).status_code == 401
    r = c.post("/train", files=f, headers={"X-Api-Key": "secret"})
    assert r.status_code == 200, r.text
    assert {"report.json", "feature_order.json", "logistic_regression.joblib"} <= set(zipfile.ZipFile(io.BytesIO(r.content)).namelist())
    bad = c.post("/train", files={"file": ("t.csv", b"a,b\n1,2\n")}, headers={"X-Api-Key": "secret"})


def test_predict_imputes_missing_features_but_needs_at_least_half(app_module, tmp_path, monkeypatch):
    pytest.importorskip("sklearn")
    pd = pytest.importorskip("pandas")
    sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "neurovox_pipeline"))
    import numpy as np
    import train
    rng = np.random.default_rng(1)
    rows = [{"participant_code": f"P{p}", "outcome_label": p % 2, "f1": rng.normal(p % 2), "f2": rng.normal(), "ace_total": rng.normal(-(p % 2))}
            for p in range(16) for _ in range(2)]
    train.train_models(pd.DataFrame(rows), str(tmp_path / "art"))
    monkeypatch.setenv("NEUROVOX_MODEL_DIR", str(tmp_path / "art"))
    c = TestClient(app_module.app)
    h = {"X-Api-Key": "secret"}
    ok = c.post("/predict", json={"features": {"f1": 1.0, "f2": 0.0, "ace_total": -1.0}}, headers=h)
    assert ok.status_code == 200 and 0 <= ok.json()["model_estimated_risk"] <= 1
    partial = c.post("/predict", json={"features": {"f1": 1.0, "ace_total": -1.0}}, headers=h)   # 2 of 3 -> imputed
    assert partial.status_code == 200
    assert c.post("/predict", json={"features": {"f1": 1.0}}, headers=h).status_code == 422       # 1 of 3 -> refused


def test_analyze_labels_words_and_measures_only_patient(app_module, monkeypatch):
    import numpy as np
    from types import SimpleNamespace as NS
    app = app_module
    w = lambda s, e, t: NS(start=s, end=e, word=f" {t}")
    segs = [NS(start=0, end=3, text="", words=[w(0, 1, "Anlat"), w(1, 2, "bakalım")]),   # doctor, 0-3 s
            NS(start=4, end=7, text="", words=[w(4, 5, "Çocuk"), w(5, 6, "bahçede")])]
    monkeypatch.setattr(app, "decode_audio_16k", lambda p: np.zeros(16000 * 8, dtype=np.float32))
    monkeypatch.setattr(app, "get_whisper", lambda: NS(transcribe=lambda *a, **k: (iter(segs), None)))
    r = app._analyze(Path("x.wav"), app.AnalyzeRequest(audio_path="x.wav", exclude_segments=[[0, 3]]))
    assert r["transcript"] == "Çocuk bahçede"
    assert [x["w"] for x in r["words"]] == ["Anlat", "bakalım", "Çocuk", "bahçede"]


def test_eval_wer_counts_word_edits():
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "eval"))
    import evaluate
    ref, hyp = evaluate.norm("Çocuk bahçede, oynuyor."), evaluate.norm("çocuk bahçede koşuyor")
    assert evaluate.edits(ref, hyp) == 1 and len(ref) == 3


def test_analyze_uses_corrected_text_for_measures_but_keeps_asr_text(app_module, monkeypatch):
    import numpy as np
    from types import SimpleNamespace as NS
    app = app_module
    segs = [NS(start=0, end=3, text="", words=[NS(start=0, end=1, word=" kaza", probability=.9), NS(start=1, end=2, word=" olmuş", probability=.9)])]
    monkeypatch.setattr(app, "decode_audio_16k", lambda p: np.zeros(16000 * 4, dtype=np.float32))
    monkeypatch.setattr(app, "get_whisper", lambda: NS(transcribe=lambda *a, **k: (iter(segs), None)))
    r = app._analyze(Path("x.wav"), app.AnalyzeRequest(audio_path="x.wav", transcript_override="araba düşmüş kaza olmuş yerde"))
    m = {x["feature_name"]: x for x in r["measurements"]}
    assert r["asr_transcript"] == "kaza olmuş" and m["total_words"]["numeric_value"] == 5   # measured on the corrected text
    assert m["text_source"]["text_value"] == "manual" and r["stt_model_version"].startswith("faster-whisper/")


def test_asr_groups_words_into_segments_and_rejects_unknown_engine(monkeypatch):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    import asr
    from types import SimpleNamespace as NS
    w = lambda s, e, t: NS(start=s, end=e, word=" " + t, probability=1.0)
    segs = asr.group_words([w(0, .5, "bir"), w(.6, 1, "iki"), w(4, 4.5, "üç")])
    assert [s.text for s in segs] == ["bir iki", "üç"]
    monkeypatch.setenv("NEUROVOX_STT_ENGINE", "nope")
    with pytest.raises(ValueError):
        asr.transcribe(None, "tr", None, "small", {})


def test_acoustic_measures_a_voiced_tone_and_is_optional():
    pytest.importorskip("parselmouth")
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    import numpy as np
    import acoustic
    t = np.arange(16000 * 3) / 16000
    tone = (0.3 * np.sin(2 * np.pi * 150 * t) * (1 + 0.1 * np.sin(2 * np.pi * 4 * t))).astype("float32")
    m = acoustic.measure(tone)
    assert 140 < m["f0_mean_hz"] < 160 and acoustic.measure(tone[:1000]) == {}


def test_level_audio_raises_quiet_patient_speech_but_not_the_doctor(app_module):
    import numpy as np
    app = app_module
    t = np.arange(16000 * 6) / 16000
    quiet = (0.02 * np.sin(2 * np.pi * 220 * t)).astype("float32")   # about -37 dBFS
    out, gain = app.level_audio(quiet, [(0.0, 2.0)])
    assert 10 < gain <= 18 and np.allclose(out[:16000 * 2], quiet[:16000 * 2]) and out[16000 * 3:].std() > 4 * quiet[16000 * 3:].std() and np.abs(out).max() <= 1.0
    loud = (0.3 * np.sin(2 * np.pi * 220 * t)).astype("float32")
    assert app.level_audio(loud)[1] == 0.0


def test_segment_returns_only_words_inside_the_range(app_module, monkeypatch):
    import numpy as np
    from types import SimpleNamespace as NS
    app = app_module
    segs = [NS(start=0, end=3, text="", words=[NS(start=0.0, end=0.4, word=" önce", probability=.9), NS(start=1.0, end=1.4, word=" sigara", probability=.8), NS(start=2.8, end=3.1, word=" sonra", probability=.9)])]
    monkeypatch.setattr(app, "decode_audio_16k", lambda p: np.zeros(16000 * 10, dtype=np.float32))
    monkeypatch.setattr(app, "get_whisper", lambda: NS(transcribe=lambda *a, **k: (iter(segs), None)))
    r = app._segment(Path("x.wav"), 4.5, 6.5, "tr")   # clip starts at 4.0 s: word times are shifted back into recording time
    assert r["text"] == "sigara" and r["words"][0]["s"] == 5.0
