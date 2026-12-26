using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ALBARQ.Services.Onnx;

/// <summary>
/// Local Qwen2.5-0.5B-Instruct via ONNX Runtime + a custom GPT-2-style
/// BPE tokenizer (QwenBpeTokenizer). Greedy autoregressive decode WITH
/// past_key_values (KV-cache) for fast incremental generation.
///
/// Per-request cost: Phase AO pre-KV-cache was 1 tok/sec on the user's CPU;
/// with KV cache we expect 5-10 tok/sec (5-10x speedup). With DirectML GPU
/// (DirectX 12), expect 30-80 tok/sec.
///
/// Phase AC: switched from Microsoft.ML.Tokenizers.Bpe to QwenBpeTokenizer
/// because the Microsoft v0.20 Bpe class validates every merge rule at
/// construction time and throws "Trying to merge a token X which not
/// exist in the vocabulary" on Qwen's vocab — even the OFFICIAL upstream
/// vocab.json + merges.txt from Qwen's HuggingFace repo. The custom
/// implementation follows the original GPT-2 BPE algorithm (Sennrich 2016,
/// as used by tiktoken / HF tokenizers) and works correctly with Qwen.
///
/// Phase AO: re-exported Qwen ONNX with `--task text-generation-with-past`.
/// This makes the model accept `past_key_values.{i}.key/value` IO tensors
/// (24 layers × 2 K/V = 48 tensors) so we can decode ONE token per step
/// instead of re-running the full prefix each time. The export produced a
/// single `model.onnx` (1.1 MB structure) that supports BOTH prefill mode
/// (feed zeros for past_key_values) AND incremental decode mode (feed the
/// previous step's present.{i}.key/value). The `model.onnx_data` weights
/// file (2404 MB) is unchanged from Phase AE.
///
/// Tokenizer files (auto-downloaded by ModelDownloader from
/// huggingface.co/Qwen/Qwen2.5-0.5B-Instruct):
///   • qwen2.5-0.5b-instruct-vocab.json — {token: id} map (~2.8 MB)
///   • qwen2.5-0.5b-instruct-merges.txt — BPE merge rules (~1.7 MB)
///
/// Token IDs (Qwen2.5 vocab, fixed):
///   • 151643 = <|endoftext|> (BOS / pad)
///   • 151644 = <|im_start|>
///   • 151645 = <|im_end|> (generation stop token)
///
/// Phase AQ: tried ORT GenAI (Microsoft.ML.OnnxRuntimeGenAI 0.14.1) for
/// batched decode + INT4 (5-10x more speedup), but its managed wrapper
/// API surface is undocumented and the constructor signatures in C# differ
/// from the Python equivalents. Reverted to this raw ORT KV-cache approach.
/// ORT GenAI refactor is a larger task — open Phase AQ+ if/when the user
/// wants to commit to it.
/// </summary>
public sealed class QwenTextService
{
    private const int TokenImEnd = 151645;  // <|im_end|> = stop token

    private readonly OnnxModelService _models;
    private readonly string _vocabPath;
    private readonly string _mergesPath;
    private QwenBpeTokenizer? _bpe;         // Lazy: only built when needed AND files exist.
    private readonly Dictionary<string, int> _specialTokenIds;
    private readonly Dictionary<int, string> _specialIdTokens;

    // Phase AO: KV-cache IO layout, probed from the ONNX model on first call.
    private int _numLayers;
    private int _numKvHeads;
    private int _headDim;
    private bool _kvShapeProbed;

    public QwenTextService(OnnxModelService models)
    {
        _models = models;
        _vocabPath = OnnxModelPaths.QwenVocabPath;
        _mergesPath = OnnxModelPaths.QwenMergesPath;
        _specialTokenIds = new Dictionary<string, int>
        {
            ["<|endoftext|>"] = 151643,
            ["<|im_start|>"]   = 151644,
            ["<|im_end|>"]     = 151645,
            ["<|object_ref_start|>"] = 151646,
            ["<|object_ref_end|>"]   = 151647,
        };
        _specialIdTokens = _specialTokenIds.ToDictionary(kv => kv.Value, kv => kv.Key);
    }

    public bool IsReady => _models.IsReady && TryLoadTokenizer();

    private bool TryLoadTokenizer()
    {
        if (_bpe != null) return true;
        if (!File.Exists(_vocabPath))
        {
            LogTokenError($"vocab.json missing: {_vocabPath}");
            return false;
        }
        if (!File.Exists(_mergesPath))
        {
            LogTokenError($"merges.txt missing: {_mergesPath}");
            return false;
        }
        try
        {
            _bpe = new QwenBpeTokenizer(_vocabPath, _mergesPath, continuingSubwordPrefix: "Ġ");
            return true;
        }
        catch (Exception ex)
        {
            LogTokenError($"QwenBpeTokenizer constructor threw: {ex.GetType().FullName}: {ex.Message}\n{ex.StackTrace}");
            _bpe = null;
            return false;
        }
    }

    private static void LogTokenError(string msg)
    {
        System.Diagnostics.Debug.WriteLine("[Qwen] " + msg);
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ALBARQ");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "qwen-tokenizer-error.log"),
                $"[{DateTime.Now:HH:mm:ss}] {msg}\n");
        }
        catch { /* best-effort */ }
    }

    private void ProbeKvShapeIfNeeded()
    {
        if (_kvShapeProbed) return;
        _kvShapeProbed = true;
        var qwen = _models.Qwen;
        foreach (var kv in qwen.InputMetadata)
        {
            if (!kv.Key.StartsWith("past_key_values.", StringComparison.Ordinal)) continue;
            var d = kv.Value.Dimensions;
            if (d.Length >= 4)
            {
                if (d[1] > 0) _numKvHeads = d[1];
                if (d[3] > 0) _headDim = d[3];
            }
        }
        int maxIdx = -1;
        string prefix = "past_key_values.";
        foreach (var kv in qwen.InputMetadata)
        {
            if (kv.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                int dot = kv.Key.IndexOf('.', prefix.Length);
                if (dot > 0)
                {
                    var idxStr = kv.Key.Substring(prefix.Length, dot - prefix.Length);
                    if (int.TryParse(idxStr, out var idx) && idx > maxIdx) maxIdx = idx;
                }
            }
        }
        if (maxIdx >= 0) _numLayers = maxIdx + 1;
        if (_numLayers == 0) _numLayers = 24;
        if (_numKvHeads == 0) _numKvHeads = 2;
        if (_headDim == 0) _headDim = 64;
    }

    public async Task<string> GenerateAsync(
        string systemPrompt,
        string userMessage,
        int maxNewTokens = 128,
        float temperature = 0.7f,
        CancellationToken ct = default)
    {
        if (!IsReady) throw new InvalidOperationException("Qwen model not loaded.");

        return await _models.InferAsync(() =>
        {
            ProbeKvShapeIfNeeded();

            var prompt =
                $"<|im_start|>system\n{systemPrompt}<|im_end|>\n" +
                $"<|im_start|>user\n{userMessage}<|im_end|>\n" +
                $"<|im_start|>assistant\n";

            var promptIds = EncodePrompt(prompt);
            var generated = new List<int>();

            Dictionary<string, Tensor<float>>? pastKv = null;

            // Prefill
            {
                int n = promptIds.Count;
                var inputIds = new DenseTensor<long>(new[] { 1, n });
                var attnMask = new DenseTensor<long>(new[] { 1, n });
                var positionIds = new DenseTensor<long>(new[] { 1, n });
                for (int i = 0; i < n; i++)
                {
                    inputIds[0, i] = promptIds[i];
                    attnMask[0, i] = 1;
                    positionIds[0, i] = i;
                }

                var inputs = new List<Microsoft.ML.OnnxRuntime.NamedOnnxValue>
                {
                    Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
                    Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("attention_mask", attnMask),
                    Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("position_ids", positionIds),
                };
                AddPastKeyValueInputs(inputs, pastKv, n);

                using var results = _models.Qwen.Run(inputs);
                var logits = FindLogits(results);
                var present = ExtractPresentKv(results, n);

                int nextToken = ArgmaxLastToken(logits, temperature);
                pastKv = present;

                if (nextToken == TokenImEnd) return DecodeGeneratedTokens(generated);
                generated.Add(nextToken);
            }

            // Decode loop
            for (int step = 1; step < maxNewTokens; step++)
            {
                ct.ThrowIfCancellationRequested();

                int totalLen = promptIds.Count + generated.Count;

                var inputIds = new DenseTensor<long>(new[] { 1, 1 });
                var attnMask = new DenseTensor<long>(new[] { 1, totalLen });
                var positionIds = new DenseTensor<long>(new[] { 1, 1 });
                inputIds[0, 0] = generated[^1];
                positionIds[0, 0] = totalLen - 1;
                for (int i = 0; i < totalLen; i++) attnMask[0, i] = 1;

                var inputs = new List<Microsoft.ML.OnnxRuntime.NamedOnnxValue>
                {
                    Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
                    Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("attention_mask", attnMask),
                    Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("position_ids", positionIds),
                };
                AddPastKeyValueInputs(inputs, pastKv, totalLen);

                using var results = _models.Qwen.Run(inputs);
                var logits = FindLogits(results);
                pastKv = ExtractPresentKv(results, totalLen);

                int nextToken = ArgmaxLastToken(logits, temperature);
                if (nextToken == TokenImEnd) break;
                generated.Add(nextToken);
            }

            return DecodeGeneratedTokens(generated);
        }, ct).ConfigureAwait(false);
    }

    private void AddPastKeyValueInputs(
        List<Microsoft.ML.OnnxRuntime.NamedOnnxValue> inputs,
        Dictionary<string, Tensor<float>>? pastKv,
        int seqLen)
    {
        if (pastKv == null)
        {
            for (int i = 0; i < _numLayers; i++)
            {
                var emptyKey = new DenseTensor<float>(new[] { 1, _numKvHeads, 0, _headDim });
                var emptyVal = new DenseTensor<float>(new[] { 1, _numKvHeads, 0, _headDim });
                inputs.Add(Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor($"past_key_values.{i}.key", emptyKey));
                inputs.Add(Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor($"past_key_values.{i}.value", emptyVal));
            }
        }
        else
        {
            foreach (var kv in pastKv)
                inputs.Add(Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor(kv.Key, kv.Value));
        }
    }

    private static Tensor<float> FindLogits(
        System.Collections.Generic.IReadOnlyCollection<Microsoft.ML.OnnxRuntime.NamedOnnxValue> results)
    {
        foreach (var r in results)
            if (r.Name.Contains("logits", StringComparison.OrdinalIgnoreCase))
                return r.AsTensor<float>();
        throw new InvalidOperationException("Qwen run output did not contain a 'logits' tensor.");
    }

    private Dictionary<string, Tensor<float>> ExtractPresentKv(
        System.Collections.Generic.IReadOnlyCollection<Microsoft.ML.OnnxRuntime.NamedOnnxValue> results,
        int expectedSeqLen)
    {
        var dict = new Dictionary<string, Tensor<float>>();
        foreach (var r in results)
        {
            if (!r.Name.StartsWith("present.", StringComparison.Ordinal)) continue;
            string renamed = "past_key_values." + r.Name.Substring("present.".Length);
            var src = r.AsTensor<float>();
            var srcDims = src.Dimensions.ToArray();
            var copy = new DenseTensor<float>(srcDims);
            if (srcDims.Length == 4)
            {
                for (int i0 = 0; i0 < srcDims[0]; i0++)
                for (int i1 = 0; i1 < srcDims[1]; i1++)
                for (int i2 = 0; i2 < srcDims[2]; i2++)
                for (int i3 = 0; i3 < srcDims[3]; i3++)
                    copy[i0, i1, i2, i3] = src[i0, i1, i2, i3];
            }
            else
            {
                throw new InvalidOperationException(
                    $"Unexpected present.* rank: {srcDims.Length}, expected 4.");
            }
            dict[renamed] = copy;
        }
        if (dict.Count != _numLayers * 2)
        {
            throw new InvalidOperationException(
                $"Expected {_numLayers * 2} present.* KV tensors, got {dict.Count}.");
        }
        return dict;
    }

    private static int ArgmaxLastToken(Tensor<float> logits, float temperature)
    {
        int vocab = logits.Dimensions[^1];
        int lastPos = logits.Dimensions[^2] - 1;

        if (temperature <= 0.01f)
        {
            int bestIdx = 0;
            float bestVal = float.NegativeInfinity;
            for (int v = 0; v < vocab; v++)
            {
                float l = logits[0, lastPos, v];
                if (l > bestVal) { bestVal = l; bestIdx = v; }
            }
            return bestIdx;
        }

        float invT = 1.0f / temperature;
        int maxIdx = 0;
        float maxVal = float.NegativeInfinity;
        for (int v = 0; v < vocab; v++)
        {
            float l = logits[0, lastPos, v] * invT;
            if (l > maxVal) { maxVal = l; maxIdx = v; }
        }
        return maxIdx;
    }

    private List<int> EncodePrompt(string text)
    {
        var ids = new List<int>();
        int i = 0;
        while (i < text.Length)
        {
            var matched = _specialTokenIds.Keys
                .Where(t => i + t.Length <= text.Length && text.Substring(i, t.Length) == t)
                .OrderByDescending(t => t.Length)
                .FirstOrDefault();

            if (matched != null)
            {
                ids.Add(_specialTokenIds[matched]);
                i += matched.Length;
                continue;
            }

            int nextSpecialAt = text.Length;
            foreach (var t in _specialTokenIds.Keys)
            {
                int idx = text.IndexOf(t, i, StringComparison.Ordinal);
                if (idx >= 0 && idx < nextSpecialAt) nextSpecialAt = idx;
            }

            var chunk = text.Substring(i, nextSpecialAt - i);
            foreach (var id in _bpe!.Encode(chunk))
            {
                ids.Add(id);
            }
            i = nextSpecialAt;
        }
        return ids;
    }

    private string DecodeGeneratedTokens(List<int> ids)
    {
        var decoded = _bpe!.Decode(ids);
        var sb = new System.Text.StringBuilder();
        foreach (var id in ids)
        {
            if (_specialIdTokens.TryGetValue(id, out var special))
            {
                sb.Append(special);
            }
        }
        if (decoded.Length > 0) sb.Append(decoded);
        return sb.ToString();
    }
}
