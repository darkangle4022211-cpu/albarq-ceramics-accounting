using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace ALBARQ.Services.Onnx;

/// <summary>
/// Local PaddleOCR via ONNX Runtime. Pipeline: DB text detection →
/// per-region cropping → CRNN recognition → CTC decode → language dict lookup.
/// Pure CPU/GPU inference — no Python, no PaddlePaddle runtime, no Docker.
///
/// Pipeline runs end-to-end inside InferAsync() so the WPF UI doesn't freeze.
/// Per-stage InferenceSessions are shared via OnnxModelService.
///
/// Honest caveats:
///   • Detection post-processing here is a simplified horizontal-projection
///     box extractor (fast, works for invoices). For dense multi-column docs,
///     swap in OpenCV cv2.findContours or a proper DB algorithm.
///   • For Urdu we expect a model trained on Arabic script — character set
///     must match ur_dict.txt. Verify with: head ur_dict.txt to confirm
///     the chars are Urdu/Arabic glyphs (not Latin).
///   • All preprocessing uses ImageNet mean/std (PaddleOCR v3 default).
/// </summary>
public sealed class PaddleOcrService
{
    private readonly OnnxModelService _models;
    private readonly string[]? _dictEn;
    private readonly string[]? _dictUr;

    public PaddleOcrService(OnnxModelService models)
    {
        _models = models;
        _dictEn = LoadDict(OnnxModelPaths.PaddleDictEnPath);
        _dictUr = LoadDict(OnnxModelPaths.PaddleDictUrPath);
    }

    /// <summary>English OCR is the minimum viable state — Urdu/Arabic is OPTIONAL.
    /// Phase AN: the ch_ family models + ppocr_keys_v1.txt cover English +
    /// Roman Urdu + digits + symbols (~6623 tokens). Arabic/Urdu script needs
    /// the separate arabic_PP-OCRv3_rec_infer.onnx model which is bundled only
    /// if explicitly requested.</summary>
    public bool IsReady => _models.IsReady && _dictEn != null;

    /// <summary>True only if both English AND Urdu models are present (for
    /// Urdu-script slip scanning). Phones home to OnnxModelService.</summary>
    public bool IsUrduReady => IsReady && _models.PaddleRecognitionUrReady && _dictUr != null;

    /// <summary>
    /// Run full OCR on an image file (jpg/png/bmp/tiff/pdf first-page).
    /// Returns lines sorted top-to-bottom, left-to-right.
    /// </summary>
    public async Task<OcrPageResult> RecognizeAsync(
        string imagePath,
        OcrLanguage language = OcrLanguage.Auto,
        CancellationToken ct = default)
    {
        if (!IsReady) throw new InvalidOperationException(
            "PaddleOcrService not ready — models or dictionaries missing.");

        var detectResult = await _models.InferAsync(
            () => DetectTextBoxes(imagePath), ct).ConfigureAwait(false);

        if (detectResult.Boxes.Count == 0)
            return new OcrPageResult { FullText = "" };

        var lines = new List<OcrLine>();
        foreach (var box in detectResult.Boxes)
        {
            var chosenLang = language == OcrLanguage.Auto ? OcrLanguage.English : language;
            var (text, conf) = await _models.InferAsync(
                () => CropAndRecognize(imagePath, box, chosenLang), ct).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(text))
            {
                lines.Add(new OcrLine
                {
                    Box = box.Box,
                    Text = text,
                    Confidence = conf,
                    Language = chosenLang
                });
            }
        }

        // Sort top-to-bottom, then left-to-right for stable line ordering.
        lines = lines
            .OrderBy(l => l.Box.Length > 0 ? l.Box.Min(p => p.Y) : 0)
            .ThenBy(l => l.Box.Length > 0 ? l.Box.Min(p => p.X) : 0)
            .ToList();

        return new OcrPageResult
        {
            FullText = string.Join("\n", lines.Select(l => l.Text)),
            Lines = lines
        };
    }

    // ─── Detection ───────────────────────────────────────────────────────────

    private OcrDetectResult DetectTextBoxes(string imagePath)
    {
        using var img = Image.Load<Rgb24>(imagePath);
        int origW = img.Width, origH = img.Height;

        // Phase AN: ch_PP-OCRv4_det_infer.onnx (mobile, DB net).
        // Per RapidOCR's PP-OCRv4 config (config.yaml):
        //   limit_side_len = 736, limit_type = "min"
        //   mean = std = [0.5, 0.5, 0.5]
        // "min" means: scale so that MIN(width,height) == limit_side_len if
        // currently larger; otherwise leave as-is. Then pad to multiple of 32.
        const int limitSideLen = 736;
        int maxSide = Math.Max(origW, origH);
        float scale;
        if (maxSide <= limitSideLen)
            scale = 1.0f;  // don't upscale small images
        else
            scale = (float)limitSideLen / maxSide;
        int newW = RoundUpTo((int)(origW * scale), 32);
        int newH = RoundUpTo((int)(origH * scale), 32);

        img.Mutate(c => c.Resize(newW, newH));

        // NCHW float32 tensor, normalized with [0.5, 0.5, 0.5] mean/std
        // (NOT ImageNet — that's a common mistake. PaddleOCR det uses 0.5).
        var input = new DenseTensor<float>(new[] { 1, 3, newH, newW });
        FillNormalisedNchw(img, input, mean: new[] { 0.5f, 0.5f, 0.5f },
                                     std:  new[] { 0.5f, 0.5f, 0.5f });

        var inputName = _models.PaddleDetection.InputMetadata.Keys.First();
        var inputs = new List<Microsoft.ML.OnnxRuntime.NamedOnnxValue>
        {
            Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor(inputName, input)
        };
        using var results = _models.PaddleDetection.Run(inputs);
        var probMap = results.First().AsTensor<float>();

        return ExtractBoxesFromProbMap(probMap, newW, newH, origW, origH);
    }

    private static OcrDetectResult ExtractBoxesFromProbMap(
        Tensor<float> probMap, int inputW, int inputH, int origW, int origH)
    {
        // DB-net output: [1, 1, h, w] probability map at the SAME resolution
        // as the input tensor (ch_PP-OCRv4 mobile det doesn't downsample the
        // output prob map by 4 — that's a different PaddleOCR export setting).
        // So to map a prob-map coord back to ORIGINAL image coords:
        //   original_x = prob_x * (origW / inputW)
        //   original_y = prob_y * (origH / inputH)
        var dims = probMap.Dimensions.ToArray();
        int ph = dims[2], pw = dims[3];
        float scaleX = (float)origW / inputW;
        float scaleY = (float)origH / inputH;
        const float threshold = 0.3f;

        // Step 1: binarize the prob map into a [ph, pw] bool mask.
        var mask = new bool[ph, pw];
        for (int y = 0; y < ph; y++)
        for (int x = 0; x < pw; x++)
            mask[y, x] = probMap[0, 0, y, x] > threshold;

        // Step 2: per-row horizontal-projection. Each contiguous run of pixels
        // in a row seeds a box; we extend vertically while the next row keeps
        // ≥50% overlap. Then clip to image bounds so the crop never throws.
        var boxes = new List<OcrBox>();
        for (int y = 0; y < ph; y++)
        {
            int x = 0;
            while (x < pw)
            {
                if (!mask[y, x]) { x++; continue; }
                int xStart = x;
                while (x < pw && mask[y, x]) x++;
                int xEnd = x;

                int yStart = y, yEnd = y;
                while (true)
                {
                    int nextY = yEnd + 1;
                    if (nextY >= ph) break;
                    int overlap = 0;
                    for (int xx = xStart; xx < xEnd && xx < pw; xx++)
                        if (mask[nextY, xx]) overlap++;
                    if (overlap * 2 < (xEnd - xStart)) break;
                    yEnd = nextY;
                }

                // Map back to original image coords (1:1 with prob map, then
                // scale to original-image space). Clip to image bounds.
                float ox1 = Math.Max(0f, xStart * scaleX);
                float oy1 = Math.Max(0f, yStart * scaleY);
                float ox2 = Math.Min(origW, xEnd * scaleX);
                float oy2 = Math.Min(origH, yEnd * scaleY);
                if (ox2 - ox1 < 4 || oy2 - oy1 < 4) continue;  // skip tiny boxes
                boxes.Add(new OcrBox
                {
                    Box = new[]
                    {
                        new PointF(ox1, oy1),
                        new PointF(ox2, oy1),
                        new PointF(ox2, oy2),
                        new PointF(ox1, oy2),
                    },
                    Confidence = 0.85f
                });
            }
        }

        return new OcrDetectResult { Boxes = boxes };
    }

    // ─── Recognition ─────────────────────────────────────────────────────────

    private (string text, float confidence) CropAndRecognize(
        string imagePath, OcrBox box, OcrLanguage language)
    {
        using var img = Image.Load<Rgb24>(imagePath);
        var c = box.Box;
        float minX = c.Min(p => p.X), maxX = c.Max(p => p.X);
        float minY = c.Min(p => p.Y), maxY = c.Max(p => p.Y);
        int w = Math.Max(1, (int)Math.Round(maxX - minX));
        int h = Math.Max(1, (int)Math.Round(maxY - minY));

        // Phase AN: ch_PP-OCRv4_rec_infer.onnx (mobile, CRNN).
        // Per RapidOCR's PP-OCRv4 config (config.yaml):
        //   rec_img_shape = [3, 48, 320]  (channels, target_height, max_width)
        //   mean = std = [0.5, 0.5, 0.5]
        // The CRNN resizes to height=48, width=aspect-ratio-preserved (clamped
        // at 320), then zero-pads the right side up to 320. Different aspect
        // ratios per text region — width is dynamic up to the max.
        const int recHeight = 48;
        const int recMaxWidth = 320;
        float ratio = (float)w / h;
        int resizedW = (int)Math.Ceiling(recHeight * ratio);
        if (resizedW > recMaxWidth) resizedW = recMaxWidth;
        if (resizedW < 1) resizedW = 1;

        img.Mutate(ctx => ctx.Crop(new Rectangle((int)minX, (int)minY, w, h))
                           .Resize(resizedW, recHeight));

        // NCHW float32 tensor [1, 3, 48, 320] with right-side zero padding.
        var input = new DenseTensor<float>(new[] { 1, 3, recHeight, recMaxWidth });
        FillNormalisedNchwPadded(img, input, recHeight, recMaxWidth,
                                 mean: new[] { 0.5f, 0.5f, 0.5f },
                                 std:  new[] { 0.5f, 0.5f, 0.5f });

        var session = language == OcrLanguage.Urdu
            ? _models.PaddleRecognitionUr
            : _models.PaddleRecognitionEn;
        var dict = language == OcrLanguage.Urdu ? _dictUr! : _dictEn!;

        var inputName = session.InputMetadata.Keys.First();
        var inputs = new List<Microsoft.ML.OnnxRuntime.NamedOnnxValue>
        {
            Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor(inputName, input)
        };
        using var results = session.Run(inputs);
        var logits = results.First().AsTensor<float>();
        return DecodeCtc(logits, dict);
    }

    private static (string text, float confidence) DecodeCtc(
        Tensor<float> logits, string[] dict)
    {
        // CRNN logits shape: [1, T, vocab_size]. CTC blank = index 0.
        // dict[0] is the FIRST CHARACTER (index 1 in logits), so we offset by 1.
        //
        // Phase AN: ch_PP-OCRv4_rec output is `softmax_11.tmp_0` — the ONNX
        // model has a softmax built in, so the output is ALREADY probabilities
        // summing to 1 along the V axis. Confidence = bestVal directly.
        // (If we ever swap to a raw-logits model, switch to softmax normalisation.)
        var dims = logits.Dimensions.ToArray();
        int T = dims[1], V = dims[2];

        var sb = new StringBuilder();
        int prevIdx = -1;
        float totalConf = 0;
        int confSteps = 0;

        for (int t = 0; t < T; t++)
        {
            int bestIdx = 0;
            float bestVal = logits[0, t, 0];
            for (int v = 1; v < V; v++)
            {
                float val = logits[0, t, v];
                if (val > bestVal) { bestVal = val; bestIdx = v; }
            }

            if (bestIdx != 0 && bestIdx != prevIdx)
            {
                int charIdx = bestIdx - 1;
                if (charIdx >= 0 && charIdx < dict.Length)
                    sb.Append(dict[charIdx]);
            }
            prevIdx = bestIdx;

            // bestVal is the softmax probability of the chosen token.
            // (Verify with: sum_t sum_v bestVal ~= 1 for a confident token.)
            totalConf += bestVal;
            confSteps++;
        }

        float avgConf = confSteps > 0 ? totalConf / confSteps : 0;
        return (sb.ToString(), avgConf);
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static string[]? LoadDict(string path)
    {
        if (!File.Exists(path)) return null;
        // PaddleOCR dict format: one character per line. We offset by 1 in
        // DecodeCtc because index 0 in logits is the CTC blank token.
        return File.ReadAllLines(path)
            .Where(l => !string.IsNullOrEmpty(l))
            .ToArray();
    }

    private static int RoundUpTo(int n, int multiple)
        => (n + multiple - 1) / multiple * multiple;

    private static void FillNormalisedNchw(
        Image<Rgb24> img, DenseTensor<float> tensor, float[] mean, float[] std)
    {
        int targetH = tensor.Dimensions[2];
        int targetW = tensor.Dimensions[3];
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < targetH; y++)
            {
                var row = accessor.GetRowSpan(Math.Min(y, accessor.Height - 1));
                for (int x = 0; x < targetW; x++)
                {
                    var px = row[Math.Min(x, row.Length - 1)];
                    tensor[0, 0, y, x] = ((px.R / 255f) - mean[0]) / std[0];
                    tensor[0, 1, y, x] = ((px.G / 255f) - mean[1]) / std[1];
                    tensor[0, 2, y, x] = ((px.B / 255f) - mean[2]) / std[2];
                }
            }
        });
    }

    /// <summary>
    /// Phase AN: like FillNormalisedNchw but the source image may be narrower
    /// than targetW (we Resize()'d to resizedW, then zero-pad right up to
    /// targetW). The padded columns stay at zero — which after the
    /// (x - 0.5) / 0.5 normalization becomes -1.0 (pure "background black"
    /// signal, matching PaddleOCR's zero-pad convention).
    /// </summary>
    private static void FillNormalisedNchwPadded(
        Image<Rgb24> img, DenseTensor<float> tensor,
        int targetH, int targetW, float[] mean, float[] std)
    {
        // The tensor is already zero-initialized by DenseTensor<float>.
        // Only fill columns [0, img.Width) — the rest stays at 0.
        int srcW = img.Width;
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < targetH; y++)
            {
                var row = accessor.GetRowSpan(Math.Min(y, accessor.Height - 1));
                for (int x = 0; x < srcW && x < targetW; x++)
                {
                    var px = row[Math.Min(x, row.Length - 1)];
                    tensor[0, 0, y, x] = ((px.R / 255f) - mean[0]) / std[0];
                    tensor[0, 1, y, x] = ((px.G / 255f) - mean[1]) / std[1];
                    tensor[0, 2, y, x] = ((px.B / 255f) - mean[2]) / std[2];
                }
            }
        });
    }
}
