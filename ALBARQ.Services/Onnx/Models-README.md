# Local ONNX Models

This folder is the drop-zone for the offline OCR + LLM models. AL-BARQ looks
for the files listed below at startup; if any are missing the app gracefully
falls back to cloud OCR/AI (Groq) and shows a friendly message.

## Files you need to drop in

| Filename                                  | Approx size  | Source                                                              |
|-------------------------------------------|--------------|---------------------------------------------------------------------|
| `ch_PP-OCRv4_det_infer.onnx`              | ~4.5 MB      | SWHL/RapidOCR PP-OCRv4 folder — DB text detector (mobile)           |
| `ch_ppocr_mobile_v2.0_cls_infer.onnx`     | ~0.6 MB      | SWHL/RapidOCR PP-OCRv1 folder — text-angle classifier (OPTIONAL)    |
| `ch_PP-OCRv4_rec_infer.onnx`              | ~10 MB       | SWHL/RapidOCR PP-OCRv4 folder — multilingual CRNN (English + 6623 tokens) |
| `ppocr_keys_v1.txt`                       | ~26 KB       | PaddleOCR repo `ppocr/utils/ppocr_keys_v1.txt` — recognition dict   |
| `arabic_PP-OCRv3_rec_infer.onnx`          | ~10 MB       | OPTIONAL — only needed for Urdu-script slips                        |
| `arabic_dict.txt`                         | ~26 KB       | OPTIONAL — Urdu/Arabic glyph dictionary                             |
| `model.onnx`                              | ~1.1 MB      | Local AI export — Qwen2.5-0.5B-Instruct ONNX structure              |
| `model.onnx_data`                         | ~2404 MB     | Local AI export — Qwen2.5-0.5B-Instruct FP16 weights                |
| `qwen2.5-0.5b-instruct-vocab.json`        | ~2.6 MB      | Qwen tokenizer vocab (downloaded from HuggingFace CDN)              |
| `qwen2.5-0.5b-instruct-merges.txt`        | ~1.6 MB      | Qwen BPE merges (downloaded from HuggingFace CDN)                   |
| `qwen2.5-0.5b-instruct-config.json`       | ~1 KB        | Qwen model config (downloaded from HuggingFace CDN)                 |

Total for **OCR only**: **~16 MB**.
Total for **OCR + local AI chat**: **~2420 MB**.

## Where to download

### PaddleOCR detection + multilingual recognition (REQUIRED for OCR)
All 3 ONNX files + the dict are pre-converted and hosted on HuggingFace:
- `https://huggingface.co/SWHL/RapidOCR/tree/main/PP-OCRv4`
- Click each filename to download directly, or use `huggingface-cli download`:
  ```bash
  pip install huggingface_hub
  huggingface-cli download SWHL/RapidOCR --include "PP-OCRv4/*" --local-dir ./Models
  ```

Or the smaller Kreuzberg mirror (only has the cls + en_rec):
- `https://huggingface.co/Kreuzberg/paddleocr-onnx-models/tree/main`

### PaddleOCR Urdu/Arabic recognition (OPTIONAL)
For Urdu-script slips, also download from the SWHL/RapidOCR Arabic folder.
The ch_PP-OCRv4_rec model already handles English + Roman Urdu + digits +
symbols via the 6623-token ppocr_keys_v1.txt dictionary — only drop in the
Arabic model if your invoices have actual Urdu/Arabic script.

### Qwen2.5-0.5B-Instruct (OPTIONAL — for local AI chat)
The 2404 MB of Qwen weights is too much for low-spec PCs. Skip it for the
client install and use `ai_provider=auto` (Groq cloud + offline keyword
fallback via LocalAiService) instead. Only needed for offline chat without
internet.

If you DO want it, install Optimum + Python ≥3.10:
```bash
pip install optimum optimum-onnx onnx onnxruntime
python -m optimum.exporters.onnx \
  --model Qwen/Qwen2.5-0.5B-Instruct \
  --task text-generation \
  --dtype fp16 \
  --output ./qwen-export
```
Then copy `model.onnx`, `model.onnx_data`, `vocab.json`, `merges.txt`, and
`config.json` from the export folder into `./Models/`.

## Verification

After copying, the ./Models/ folder should look like:
```
ALBARQ.exe
Models/
  ch_PP-OCRv4_det_infer.onnx
  ch_ppocr_mobile_v2.0_cls_infer.onnx   (optional)
  ch_PP-OCRv4_rec_infer.onnx
  ppocr_keys_v1.txt
  arabic_PP-OCRv3_rec_infer.onnx       (optional)
  arabic_dict.txt                       (optional)
  model.onnx                            (optional, for AI chat)
  model.onnx_data                       (optional, for AI chat)
  qwen2.5-0.5b-instruct-vocab.json      (optional)
  qwen2.5-0.5b-instruct-merges.txt      (optional)
  qwen2.5-0.5b-instruct-config.json     (optional)
```

Restart AL-BARQ. The Serilog log will show `[ONNX] Loaded N model(s)`. If any
required files are missing, you'll see the missing file names listed in a
warning — drop them in and restart.

## Performance expectations

- **PaddleOCR detection** on a 1024×1024 invoice: ~150 ms CPU, ~30 ms DirectML GPU
- **Recognition per text region**: ~25 ms CPU, ~5 ms DirectML GPU
- **Qwen 0.5B generation** (CPU, no KV cache): ~1 tok/sec — too slow for chat
- **LocalAiService keyword search**: <50 ms (no model files needed)

These match cloud-side Groq latency for short invoices. For longer texts,
cloud is faster — keep cloud as the default for high-volume batches.

## Troubleshooting

**"PaddleOCR detection model missing (OCR will be unavailable)"**
The 3 ONNX + 1 dict file are not in `./Models/`. Drop them in and restart.

**"Crop rectangle should be smaller than the source bounds"**
OLD bug from Phase AN initial integration — was fixed by clipping boxes to
image bounds in `PaddleOcrService.ExtractBoxesFromProbMap`. If you see this,
your build is from before the fix; rebuild and re-publish.

**OCR runs but produces garbled text**
Check the dictionary file: it must match `ppocr_keys_v1.txt` from
`PaddlePaddle/PaddleOCR/main` on GitHub. Don't use the truncated 63-token
copy at `ppocr/utils/en_dict.txt` — that's only Latin characters.

**Qwen produces nonsense output**
Make sure `model.onnx` and `model.onnx_data` are siblings and both exported
together. The .onnx file has 292 hardcoded length-prefixed references to
`model.onnx_data` — don't try to rename.
