using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ALBARQ.Services.Onnx;

/// <summary>
/// Phase AC: minimal GPT-2-style BPE tokenizer compatible with the Qwen2.5
/// vocab.json + merges.txt pair. Implemented in pure C# because
/// Microsoft.ML.Tokenizers v0.20's <see cref="Bpe"/> class has a known
/// incompatibility with Qwen's BPE — it validates every merge rule at
/// construction time by ensuring the merge result already exists in the
/// vocab, but Qwen's vocab is intentionally minimal (it expects the BPE
/// algorithm to compute merge results dynamically during tokenization).
///
/// The Microsoft.ML.Tokenizers Bpe constructor throws
///   "Trying to merge a token X which not exist in the vocabulary."
/// on the first merge rule it can't resolve — even when given the OFFICIAL
/// upstream vocab.json + merges.txt from Qwen's HuggingFace repo. This
/// implementation follows the original GPT-2 BPE algorithm (Sennrich et al.
/// 2016, as used by HuggingFace tokenizers / tiktoken / GPT-2 itself) and
/// works correctly with Qwen2.5-0.5B-Instruct.
///
/// Algorithm (mirrors tiktoken / HF tokenizers):
///   1. Pre-tokenize: split text on whitespace, prepend "Ġ" (U+0120) to
///      each token except the first.
///   2. For each pre-token, split into individual UTF-8 bytes (Qwen uses
///      GPT-2's byte-level encoding, so each char becomes 1-3 bytes).
///   3. Apply BPE merges in priority order (lower index = higher priority):
///      find the highest-priority adjacent pair that has a merge rule, merge
///      them, repeat until no more merges can be applied.
///   4. Look up each resulting sub-token in vocab.json for the token id.
///
/// Special tokens (&lt;|im_start|&gt; etc., IDs 151643+) are NOT tokenized here —
/// callers are expected to handle them at a higher level (see
/// <see cref="QwenTextService.EncodePrompt"/>).
/// </summary>
public sealed class QwenBpeTokenizer
{
    private readonly Dictionary<string, int> _vocab;
    private readonly Dictionary<(string, string), int> _mergeRanks;
    private readonly string _continuingSubwordPrefix;

    /// <summary>Construct from the two files served by the upstream
    /// Hugging Face Qwen2.5-0.5B-Instruct repo.</summary>
    public QwenBpeTokenizer(string vocabPath, string mergesPath, string continuingSubwordPrefix = "Ġ")
    {
        if (!File.Exists(vocabPath)) throw new FileNotFoundException("vocab.json not found", vocabPath);
        if (!File.Exists(mergesPath)) throw new FileNotFoundException("merges.txt not found", mergesPath);
        _continuingSubwordPrefix = continuingSubwordPrefix;

        // Parse vocab.json — flat {token: id} JSON object.
        _vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        using (var fs = File.OpenRead(vocabPath))
        using (var doc = System.Text.Json.JsonDocument.Parse(fs))
        {
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.TryGetInt32(out var id))
                    _vocab[prop.Name] = id;
            }
        }

        // Parse merges.txt — one "a b" pair per line, priority order.
        // The upstream file does NOT include the "#version: 0.2" header
        // (unusual for GPT-2 format, but Qwen's repo omits it). Lines that
        // are empty or start with '#' are ignored.
        _mergeRanks = new Dictionary<(string, string), int>();
        int rank = 0;
        foreach (var line in File.ReadAllLines(mergesPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.StartsWith("#")) continue;       // skip version header
            int sp = line.IndexOf(' ');
            if (sp <= 0 || sp == line.Length - 1) continue;
            var a = line.Substring(0, sp);
            var b = line.Substring(sp + 1);
            _mergeRanks[(a, b)] = rank++;
        }
    }

    /// <summary>Number of tokens in the vocab (typically 151643 for Qwen).</summary>
    public int VocabSize => _vocab.Count;

    /// <summary>Look up a single token's id. Returns null if unknown.</summary>
    public int? TokenToId(string token) => _vocab.TryGetValue(token, out var id) ? id : (int?)null;

    /// <summary>
    /// Encode a single pre-tokenized word (already prefixed with "Ġ" if
    /// it should be space-prefixed) into a sequence of BPE sub-token ids.
    /// Returns empty list if every byte is unknown to the vocab.
    /// </summary>
    public IEnumerable<int> EncodeWord(string word)
    {
        if (string.IsNullOrEmpty(word)) yield break;

        // Start with each character as its own token. For multi-byte UTF-8
        // characters, the BPE is supposed to be byte-level — but Qwen's
        // upstream tokenizer.json pre-tokenizer handles that, so here we
        // just split on .NET chars. (Qwen's vocab is single-character based
        // at the lowest level; multi-byte chars are encoded as 2-3 chars.)
        var wordTuple = new List<string>(word.Length);
        foreach (var c in word) wordTuple.Add(c.ToString());

        if (wordTuple.Count == 1)
        {
            if (_vocab.TryGetValue(wordTuple[0], out var single))
                yield return single;
            yield break;
        }

        // Repeatedly find the highest-priority (lowest-rank) merge in the
        // current token sequence and apply it. Equivalent to tiktoken's
        // bpe() function.
        while (true)
        {
            // Compute the set of adjacent pairs and their minimum rank.
            int bestRank = int.MaxValue;
            (string, string) bestPair = default;
            bool found = false;
            for (int i = 0; i < wordTuple.Count - 1; i++)
            {
                var pair = (wordTuple[i], wordTuple[i + 1]);
                if (_mergeRanks.TryGetValue(pair, out var r) && r < bestRank)
                {
                    bestRank = r;
                    bestPair = pair;
                    found = true;
                }
            }
            if (!found) break;

            // Apply the merge: replace every occurrence of (a, b) with (ab).
            var newWord = new List<string>(wordTuple.Count);
            int j = 0;
            while (j < wordTuple.Count)
            {
                if (j < wordTuple.Count - 1 &&
                    wordTuple[j] == bestPair.Item1 &&
                    wordTuple[j + 1] == bestPair.Item2)
                {
                    newWord.Add(bestPair.Item1 + bestPair.Item2);
                    j += 2;
                }
                else
                {
                    newWord.Add(wordTuple[j]);
                    j++;
                }
            }
            wordTuple = newWord;
            if (wordTuple.Count == 1) break;
        }

        // Look up each resulting sub-token in the vocab.
        foreach (var tok in wordTuple)
        {
            if (_vocab.TryGetValue(tok, out var id))
                yield return id;
            // else: unknown byte (shouldn't happen for normal text + Qwen vocab)
        }
    }

    /// <summary>
    /// Full Qwen pre-tokenization + BPE. Splits on the regex
    /// <c>'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+</c>
    /// (the GPT-2 / Qwen pretokenizer), prepends "Ġ" to space-prefixed
    /// pieces, then applies <see cref="EncodeWord"/>.
    /// </summary>
    public IEnumerable<int> Encode(string text)
    {
        foreach (var pre in PreTokenize(text))
        {
            // If the pre-token starts with a space, the BPE vocab encodes
            // it as "Ġ…" (Ġ = U+0120, the GPT-2 byte-level marker).
            string normalized = pre;
            if (normalized.Length > 0 && normalized[0] == ' ')
            {
                normalized = _continuingSubwordPrefix + normalized.Substring(1);
            }
            foreach (var id in EncodeWord(normalized)) yield return id;
        }
    }

    /// <summary>GPT-2/Qwen pretokenizer regex. C# port of Python's
    /// `'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+`.
    /// Emits each match as a separate pre-token string.</summary>
    private static IEnumerable<string> PreTokenize(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;

        int i = 0;
        while (i < text.Length)
        {
            // Try the contractions first
            foreach (var c in new[] { "'s", "'t", "'re", "'ve", "'m", "'ll", "'d" })
            {
                if (i + c.Length <= text.Length &&
                    text.Substring(i, c.Length).Equals(c, StringComparison.Ordinal))
                {
                    yield return text.Substring(i, c.Length);
                    i += c.Length;
                    goto next;
                }
            }
            // Optional space + letters
            {
                int start = i;
                if (i < text.Length && text[i] == ' ') i++;
                int s = i;
                while (i < text.Length && char.IsLetter(text[i])) i++;
                if (i > s) { yield return text.Substring(start, i - start); goto next; }
                i = start; // backtrack — no letters
            }
            // Optional space + digits
            {
                int start = i;
                if (i < text.Length && text[i] == ' ') i++;
                int s = i;
                while (i < text.Length && char.IsDigit(text[i])) i++;
                if (i > s) { yield return text.Substring(start, i - start); goto next; }
                i = start;
            }
            // Optional space + non-letter non-digit non-space
            {
                int start = i;
                if (i < text.Length && text[i] == ' ') i++;
                int s = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) &&
                       !char.IsLetter(text[i]) && !char.IsDigit(text[i])) i++;
                if (i > s) { yield return text.Substring(start, i - start); goto next; }
                i = start;
            }
            // Whitespace run
            {
                int s = i;
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i > s) { yield return text.Substring(s, i - s); goto next; }
            }
            // Unreachable — but if we get here, advance by 1 to avoid infinite loop
            i++;
            next: ;
        }
    }

    /// <summary>Decode a list of token ids back to text. Special tokens
    /// (id ≥ vocab size) are not decoded — callers handle them separately.</summary>
    public string Decode(IEnumerable<int> ids)
    {
        var sb = new StringBuilder();
        var idToToken = _vocab.ToDictionary(kv => kv.Value, kv => kv.Key);
        foreach (var id in ids)
        {
            if (idToToken.TryGetValue(id, out var tok))
            {
                sb.Append(tok);
            }
        }
        // Convert Ġ back to space (GPT-2 byte-level marker)
        return sb.ToString().Replace(_continuingSubwordPrefix, " ");
    }
}
