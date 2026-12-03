"""LoRA fine-tune of Whisper on the corrected transcripts (NOT run yet: needs roughly 5+ hours of corrected speech and a GPU).

1. Download the dataset from the Model page ("Eğitim verisi (ses+metin)") and unzip it: audio/ + manifest.jsonl.
   Each line: {"audio": ..., "text": patient-only corrected text, "exclude": [[start, end], ...] doctor ranges to cut from the audio}.
2. pip install transformers peft datasets accelerate librosa soundfile jiwer
3. python finetune_whisper.py DATASET_DIR OUT_DIR [--base openai/whisper-large-v3]
4. Evaluate on held-out speakers FIRST (eval/evaluate.py) and only then switch the engine:
   merge the adapter, convert (ct2-transformers-converter) and set STT_MODEL=<ct2 folder>, or set STT_ENGINE=transformers STT_MODEL_ID=<merged folder>.
Split by participant, never by recording; otherwise the score only measures memorised voices."""
import argparse, json, random
from pathlib import Path

import librosa
import numpy as np
import torch
from peft import LoraConfig, get_peft_model
from transformers import (Seq2SeqTrainer, Seq2SeqTrainingArguments, WhisperForConditionalGeneration, WhisperProcessor)

SR = 16000


def patient_audio(path: Path, exclude):
    y, _ = librosa.load(path, sr=SR)
    keep = np.ones(len(y), bool)
    for s, e in exclude:
        keep[int(s * SR):int(e * SR)] = False
    return y[keep]


def chunks(y, text, sec=28):
    """Whisper takes 30 s windows: cut the audio, split the text by the same proportion on word boundaries (coarse; fine for a first pass)."""
    words = text.split()
    n = max(1, int(np.ceil(len(y) / (sec * SR))))
    for i in range(n):
        a, b = len(y) * i // n, len(y) * (i + 1) // n
        yield y[a:b], " ".join(words[len(words) * i // n:len(words) * (i + 1) // n])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("dataset"); ap.add_argument("out"); ap.add_argument("--base", default="openai/whisper-large-v3"); ap.add_argument("--epochs", type=int, default=3)
    a = ap.parse_args()
    proc = WhisperProcessor.from_pretrained(a.base, language="turkish", task="transcribe")
    model = WhisperForConditionalGeneration.from_pretrained(a.base, torch_dtype=torch.float16 if torch.cuda.is_available() else torch.float32)
    model = get_peft_model(model, LoraConfig(r=32, lora_alpha=64, target_modules=["q_proj", "v_proj"], lora_dropout=0.05))
    rows = []
    for line in Path(a.dataset, "manifest.jsonl").read_text(encoding="utf-8").splitlines():
        m = json.loads(line)
        y = patient_audio(Path(a.dataset, m["audio"]), m["exclude"])
        for part, txt in chunks(y, m["text"]):
            rows.append({"input_features": proc.feature_extractor(part, sampling_rate=SR).input_features[0], "labels": proc.tokenizer(txt).input_ids})
    random.Random(0).shuffle(rows)

    def collate(batch):
        feats = torch.tensor(np.stack([b["input_features"] for b in batch]))
        lab = proc.tokenizer.pad({"input_ids": [b["labels"] for b in batch]}, return_tensors="pt")
        return {"input_features": feats, "labels": lab["input_ids"].masked_fill(lab["attention_mask"].ne(1), -100)}

    args = Seq2SeqTrainingArguments(output_dir=a.out, per_device_train_batch_size=4, gradient_accumulation_steps=4, learning_rate=1e-4,
                                    num_train_epochs=a.epochs, fp16=torch.cuda.is_available(), logging_steps=10, save_strategy="epoch", remove_unused_columns=False)
    Seq2SeqTrainer(model=model, args=args, train_dataset=rows, data_collator=collate).train()
    model.save_pretrained(a.out); proc.save_pretrained(a.out)


if __name__ == "__main__":
    main()
