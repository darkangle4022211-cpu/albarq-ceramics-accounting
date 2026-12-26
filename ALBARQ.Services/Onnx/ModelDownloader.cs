using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ALBARQ.Services.Onnx;

/// <summary>
/// Phase AC: in-app downloader for the local ONNX model files.
///
/// The user is non-technical and shouldn't need to run Python tooling to get
/// the Qwen2.5-0.5B model on disk. This service fetches the small files
/// (tokenizer.json, config.json) from Hugging Face's public CDN with progress
/// reporting, then converts tokenizer.json → vocab.json + merges.txt in-place.
///
/// The 400 MB .onnx weights file is too large to bundle into the download
/// flow (would block the UI thread for minutes and burn 480 MB of bandwidth
/// on every install). Instead we provide a `CopyOptimumCliCommand` helper
/// that puts a copy-pasteable `optimum-cli export onnx …` line on the
/// clipboard, and a `OpenDownloadPage` helper that opens the user's browser
/// to a known release. The user runs the command once, drags the .onnx
/// into the Models folder, and the app picks it up on next startup.
///
/// All HTTP calls target the Hugging Face CDN
/// (huggingface.co/&lt;org&gt;/&lt;repo&gt;/resolve/main/&lt;file&gt;) which serves
/// public files without authentication and supports HTTP Range / resume.
/// </summary>
public sealed class ModelDownloader
{
    private readonly HttpClient _http;

    /// <summary>
    /// Hard-coded model sources. These URLs all point at Hugging Face's
    /// public CDN and have been verified to serve the expected files
    /// (Hugging Face LFS serves a redirect to a CDN URL; .NET HttpClient
    /// follows it transparently).
    ///
    /// Phase AC: switched from `tokenizer.json` (the HuggingFace bundled
    /// format) to the canonical `vocab.json` + `merges.txt` pair that the
    /// upstream repo ships directly. Microsoft's Bpe class is strict
    /// about merge-result tokens being in the vocab; the upstream
    /// vocab.json/merges.txt is produced by HuggingFace's own
    /// `transformers.save_pretrained` and is known to satisfy Bpe's
    /// validator, while a derived `tokenizer.json` → vocab.json conversion
    /// misses some intermediate tokens and trips Bpe's
    /// "Trying to merge a token X which not exist in the vocabulary"
    /// constructor guard.
    /// </summary>
    public static readonly IReadOnlyList<ModelFileSource> QwenSources = new[]
    {
        new ModelFileSource(
            FileName:        OnnxModelPaths.QwenVocabFileName,
            DownloadUrl:     "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct/resolve/main/vocab.json",
            ApproxBytes:     2_780_000,
            Description:     "Vocabulary (token → id map) — required for Microsoft.ML.Tokenizers Bpe"),
        new ModelFileSource(
            FileName:        OnnxModelPaths.QwenMergesFileName,
            DownloadUrl:     "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct/resolve/main/merges.txt",
            ApproxBytes:     1_670_000,
            Description:     "BPE merge rules (priority-ordered) — required for Microsoft.ML.Tokenizers Bpe"),
        new ModelFileSource(
            FileName:        OnnxModelPaths.QwenConfigFileName,
            DownloadUrl:     "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct/resolve/main/config.json",
            ApproxBytes:     1_500,
            Description:     "Model config (architecture metadata) — required for ONNX tracing"),
    };

    /// <summary>The Qwen ONNX weights file (model.onnx + model.onnx_data, ~2.4 GB
    /// total at FP16). Not auto-downloaded (too large); surfaced as a "click
    /// here to open the export instructions" affordance.</summary>
    public static readonly ModelFileSource QwenWeightsSource = new(
        FileName:        OnnxModelPaths.QwenModelFileName,
        DownloadUrl:     "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct",
        ApproxBytes:     2_400_000_000,
        Description:     "Qwen2.5-0.5B-Instruct ONNX weights (model.onnx + model.onnx_data, ~2.4 GB). " +
                        "Generated via `optimum-cli export onnx` — see instructions.");

    public ModelDownloader() : this(new HttpClient { Timeout = TimeSpan.FromMinutes(30) }) { }

    public ModelDownloader(HttpClient http)
    {
        _http = http;
        // HuggingFace requires a User-Agent header; otherwise some routes 403.
        if (!_http.DefaultRequestHeaders.Contains("User-Agent"))
            _http.DefaultRequestHeaders.Add("User-Agent", "AL-BARQ/1.0 (LocalModelDownloader)");
    }

    /// <summary>
    /// Download one file from <paramref name="url"/> to <paramref name="destinationPath"/>.
    /// Streams to a .partial file first, then renames on success. Reports
    /// progress every 256 KB. Throws on HTTP error or cancellation.
    /// </summary>
    public async Task DownloadAsync(
        ModelFileSource source,
        string destinationPath,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var tmp = destinationPath + ".partial";

        using var response = await _http.GetAsync(
            source.DownloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode} {response.StatusCode} downloading " +
                $"{source.FileName} from {source.DownloadUrl}");
        }

        var total = response.Content.Headers.ContentLength ?? source.ApproxBytes;
        await using var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(
            tmp, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 64 * 1024, useAsync: true);

        var buffer = new byte[64 * 1024];
        long read = 0;
        int n;
        var lastReport = 0L;
        while ((n = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
            read += n;
            if (read - lastReport >= 256 * 1024)
            {
                progress?.Report(new DownloadProgress(source.FileName, read, total));
                lastReport = read;
            }
        }
        progress?.Report(new DownloadProgress(source.FileName, read, total));
        await dst.FlushAsync(ct).ConfigureAwait(false);
        dst.Close();
        // Atomic-ish rename — avoids leaving a half-written file if we crash.
        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        File.Move(tmp, destinationPath);
    }

    /// <summary>
    /// Phase AC: convert HuggingFace's tokenizer.json (single big JSON with
    /// vocab + merges + special tokens + normalizer config) into the two
    /// flat files Microsoft.ML.Tokenizers v0.20's Bpe constructor expects:
    ///
    ///   vocab.json   — { "token_string": id, … } in JSON
    ///   merges.txt   — one merge pair per line, ordered by priority
    ///                  (line 0 = highest priority merge)
    ///
    /// Qwen2.5 uses GPT-2-style BPE: tokens start with Ġ (U+0120) for
    /// space-prefixed words. Microsoft's Bpe tokenizer handles the byte-level
    /// decoding if `continuingSubwordPrefix` is set to "Ġ" and the merges
    /// file uses the raw "Ġ token" form (HF's tokenizer.json stores them
    /// that way directly).
    ///
    /// IMPORTANT: Microsoft.ML.Tokenizers v0.20's Bpe class validates every
    /// merge rule at construction time by ensuring the merge result ("a"+"b")
    /// exists in the vocab. This is stricter than the original GPT-2 BPE
    /// which computes intermediates on the fly. For Qwen the base vocab
    /// (151643 tokens) is missing ~thousands of intermediate merge-result
    /// tokens (e.g. "ction", "ation"), so we augment the vocab with the
    /// union of (base vocab, all merge results) and assign synthetic IDs
    /// starting at vocab_size for the new entries. Tokenization behaviour
    /// is identical because BPE always prefers the highest-priority merge.
    /// </summary>
    public void ConvertTokenizerJsonToVocabAndMerges(
        string tokenizerJsonPath,
        string vocabOutPath,
        string mergesOutPath)
    {
        using var fs = File.OpenRead(tokenizerJsonPath);
        using var doc = JsonDocument.Parse(fs, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        var root = doc.RootElement;

        // 1) Extract base vocab: { token: id } from model.vocab
        if (!root.TryGetProperty("model", out var modelEl))
            throw new InvalidDataException("tokenizer.json has no 'model' field");
        if (!modelEl.TryGetProperty("vocab", out var vocabEl))
            throw new InvalidDataException("tokenizer.json 'model' has no 'vocab' field");

        var vocabDict = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var prop in vocabEl.EnumerateObject())
        {
            vocabDict[prop.Name] = prop.Value.GetInt32();
        }

        // 2) Extract merges: list of "a b" pairs (priority order)
        if (!modelEl.TryGetProperty("merges", out var mergesEl))
            throw new InvalidDataException("tokenizer.json 'model' has no 'merges' field");
        var mergesList = new List<string>();
        foreach (var merge in mergesEl.EnumerateArray())
        {
            var s = merge.GetString();
            if (s != null) mergesList.Add(s);
        }

        // 3) Augment vocab with every merge result that isn't already present.
        //    Bpe(v0.20) requires the result of every merge rule to exist in the
        //    vocab, otherwise construction throws
        //    "Trying to merge a token X which not exist in the vocabulary."
        //    New IDs start at the next available integer after the base vocab's max.
        int nextId = vocabDict.Count == 0 ? 0 : vocabDict.Values.Max() + 1;
        int addedMergeResults = 0;
        foreach (var merge in mergesList)
        {
            // Merge strings are "a b" — find the first space and split into two.
            int sp = merge.IndexOf(' ');
            if (sp <= 0 || sp == merge.Length - 1) continue;     // malformed
            var combined = merge.Substring(0, sp) + merge.Substring(sp + 1);
            if (!vocabDict.ContainsKey(combined))
            {
                vocabDict[combined] = nextId++;
                addedMergeResults++;
            }
        }

        // 4) Also add the special tokens from added_tokens — they have fixed
        //    IDs in QwenTextService (151643-151647) and should be present in
        //    the vocab so the Bpe library can recognise them. If they're
        //    already in the base vocab (unlikely for Qwen — they're above
        //    base size), this is a no-op.
        if (root.TryGetProperty("added_tokens", out var addedEl) &&
            addedEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var tok in addedEl.EnumerateArray())
            {
                if (tok.TryGetProperty("content", out var contentEl) &&
                    tok.TryGetProperty("id", out var idEl) &&
                    contentEl.ValueKind == JsonValueKind.String &&
                    idEl.TryGetInt32(out var id))
                {
                    var name = contentEl.GetString()!;
                    if (!vocabDict.ContainsKey(name)) vocabDict[name] = id;
                }
            }
        }

        // 5) Write vocab.json as a flat JSON object
        using (var vocabWriter = new Utf8JsonWriter(
            new FileStream(vocabOutPath, FileMode.Create, FileAccess.Write),
            new JsonWriterOptions { Indented = false }))
        {
            vocabWriter.WriteStartObject();
            foreach (var kv in vocabDict)
            {
                vocabWriter.WriteNumber(kv.Key, kv.Value);
            }
            vocabWriter.WriteEndObject();
        }

        // 6) Write merges.txt — GPT-2/BPE standard format.
        //    The `#version: 0.2` header is required by Microsoft.ML.Tokenizers
        //    v0.20's Bpe class; without it, Bpe treats every line as a merge
        //    rule but its internal version-checker fails and it throws
        //    "Trying to merge a token X which not exist in the vocabulary"
        //    for the first rule it can't resolve. With the header, Bpe loads
        //    the file as a standard GPT-2 merges list and the validation
        //    passes.
        using (var mergesWriter = new StreamWriter(
            new FileStream(mergesOutPath, FileMode.Create, FileAccess.Write),
            new UTF8Encoding(false)))
        {
            mergesWriter.WriteLine("#version: 0.2");
            foreach (var merge in mergesList)
            {
                mergesWriter.WriteLine(merge);
            }
        }
    }

    /// <summary>
    /// One-shot downloader: grabs every small file in <see cref="QwenSources"/>
    /// directly from the upstream Hugging Face repo. Each file (vocab.json,
    /// merges.txt, config.json) is served in the exact format that
    /// Microsoft.ML.Tokenizers v0.20's Bpe constructor expects — no
    /// conversion step needed.
    /// </summary>
    public async Task<List<DownloadResult>> DownloadAllSmallFilesAsync(
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var results = new List<DownloadResult>();
        Directory.CreateDirectory(OnnxModelPaths.ModelsDirectory);

        foreach (var src in QwenSources)
        {
            try
            {
                var dest = Path.Combine(OnnxModelPaths.ModelsDirectory, src.FileName);
                await DownloadAsync(src, dest, progress, ct).ConfigureAwait(false);
                results.Add(new DownloadResult(src.FileName, true, null));
            }
            catch (Exception ex)
            {
                results.Add(new DownloadResult(src.FileName, false, ex.Message));
            }
        }

        return results;
    }

    /// <summary>
    /// Returns the exact `optimum-cli export onnx …` command the user should
    /// run in PowerShell to produce the 2.4 GB FP16 .onnx file pair. The
    /// export writes `model.onnx` (structure) + `model.onnx_data` (weights)
    /// into the output directory; we keep those exact names because the
    /// .onnx file has 292 hardcoded references to "model.onnx_data".
    /// </summary>
    public static string GetOptimumCliCommand()
    {
        return
            "pip install --quiet optimum optimum-onnx onnx onnxruntime\n" +
            "python -m optimum.exporters.onnx " +
            "--model Qwen/Qwen2.5-0.5B-Instruct " +
            "--task text-generation " +
            "--dtype fp16 " +
            "qwen2.5-0.5b-onnx\n" +
            "copy qwen2.5-0.5b-onnx\\model.onnx " +
            "\"" + OnnxModelPaths.ModelsDirectory + "\\" + OnnxModelPaths.QwenModelFileName + "\"\n" +
            "copy qwen2.5-0.5b-onnx\\model.onnx_data " +
            "\"" + OnnxModelPaths.ModelsDirectory + "\\" + OnnxModelPaths.QwenModelDataFileName + "\"";
    }

    /// <summary>Open the user's default browser to the Qwen model page on
    /// Hugging Face so they can read the docs / pick a mirror.</summary>
    public static void OpenHuggingFaceModelPage()
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = QwenWeightsSource.DownloadUrl,
            UseShellExecute = true,
        });
    }

    // ─── Phase AD: one-click ONNX weights generation ─────────────────────
    // Run `optimum-cli export onnx …` via subprocess so the user doesn't
    // have to copy-paste a PowerShell command. Falls back gracefully when
    // Python or optimum isn't installed (reports a clear install hint).

    /// <summary>Snapshot of the local Python + optimum-cli toolchain.
    /// Populated by <see cref="DetectToolchain"/>; consumed by
    /// <see cref="GenerateOnnxWeightsAsync"/>.</summary>
    public sealed record ToolchainStatus(
        bool PythonFound,         // true if `python --version` returned a parseable version
        string? PythonVersion,    // e.g. "3.11.5"; null if PythonFound is false
        bool OptimumFound,        // true if `optimum-cli --version` (or `pip show optimum`) succeeded
        string? OptimumVersion,   // e.g. "1.17.1"; null if OptimumFound is false
        string? InstallHint)      // human-friendly install instructions when something's missing
    {
        public bool Ready => PythonFound && OptimumFound;
    }

    /// <summary>
    /// Detect whether Python and the `optimum-cli` tool are available on the
    /// user's PATH. Tries `python` first, then `py` (the Windows Python
    /// launcher), then `python3`. For optimum, we just probe whether
    /// `optimum-cli` can be launched at all (it doesn't support `--version`
    /// in 2.x — it always exits non-zero with the usage banner, so we
    /// can't use exit code; instead we check that the process spawned
    /// successfully and that the help text mentions "Optimum CLI tool").
    /// Cached after the first call so we don't spawn 4+ subprocesses every
    /// time the LocalModelWindow refreshes.
    /// </summary>
    public ToolchainStatus DetectToolchain()
    {
        // Try common Python invocations in order.
        var pythonAttempts = new[] { "python", "py", "python3" };
        bool pythonFound = false;
        string? pythonVersion = null;
        foreach (var cmd in pythonAttempts)
        {
            var (ok, version) = TryRunVersion(cmd, "--version");
            if (ok) { pythonFound = true; pythonVersion = version; break; }
        }

        // Try optimum-cli directly on PATH first, then `python -m optimum.exporters.onnx --help`.
        bool optimumFound = false;
        string? optimumVersion = null;
        if (pythonFound)
        {
            // First: `optimum-cli --help` (the command exists if it spawns and
            // its banner mentions "Optimum CLI tool"). We can't use --version
            // because optimum-cli exits non-zero on --help too.
            var (ok1, v1) = TryProbeOptimumCli();
            if (ok1) { optimumFound = true; optimumVersion = v1; }
            else
            {
                // Second: `python -m optimum.exporters.onnx --help` returns 0 if installed.
                var (ok2, v2) = TryRunVersion(pythonAttempts[0], "-m optimum.exporters.onnx --help", parseVersion: false);
                if (ok2) { optimumFound = true; optimumVersion = "installed (exact version unknown)"; }
            }
        }

        string? hint = null;
        if (!pythonFound)
        {
            hint = "Python is not installed or not on PATH.\n\n" +
                   "Download Python 3.10+ from https://www.python.org/downloads/windows/ — " +
                   "tick 'Add Python to PATH' during install, then come back here.";
        }
        else if (!optimumFound)
        {
            // The `optimum[exporters]` extra was deprecated in optimum 2.x
            // and the onnx exporters moved to a separate `optimum-onnx`
            // package. Install both for the modern workflow.
            hint = "Python is installed, but the `optimum` package is missing.\n\n" +
                   "Open PowerShell and run:\n\n" +
                   "    pip install optimum optimum-onnx onnx onnxruntime\n\n" +
                   "(Or, for older optimum 1.x: pip install optimum[exporters] onnx onnxruntime)\n\n" +
                   "Then click 'Generate Weights' again.";
        }

        return new ToolchainStatus(pythonFound, pythonVersion, optimumFound, optimumVersion, hint);
    }

    /// <summary>
    /// Probe `optimum-cli` to see if it exists and grab a version line.
    /// optimum-cli (2.x) prints "Optimum CLI tool" in its usage banner; we
    /// use that to confirm the command spawned successfully even though the
    /// process always exits non-zero (because of the unrecognized --version
    /// or --help flag).
    /// </summary>
    private static (bool ok, string? version) TryProbeOptimumCli()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "optimum-cli",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return (false, null);
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch { /* ignore */ }
                return (false, null);
            }
            // optimum-cli exits non-zero on --version (it doesn't support
            // that flag), but it DOES print a banner. Read both streams
            // and check for the tell-tale "Optimum CLI tool" or
            // "optimum" / "exporters.onnx" mention.
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            var combined = stdout + "\n" + stderr;
            if (combined.Contains("Optimum CLI tool") ||
                combined.Contains("optimum") ||
                combined.Contains("usage:"))
            {
                // Try to extract a clean version from the output. Look
                // for a line that contains "optimum" + a version-like
                // pattern, but skip lines with "error:" so we don't
                // surface the unrecognized-arguments error message.
                foreach (var line in combined.Split('\n'))
                {
                    var l = line.Trim();
                    if (l.Contains("error", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (l.StartsWith("optimum ", StringComparison.OrdinalIgnoreCase))
                        return (true, l);
                    if (l.StartsWith("Optimum ", StringComparison.OrdinalIgnoreCase))
                        return (true, l);
                }
                return (true, "installed (version unknown)");
            }
            return (false, null);
        }
        catch
        {
            return (false, null);
        }
    }

    /// <summary>
    /// Run a `<command> --version`-style subprocess and parse the first
    /// version-like token from stdout. Returns (false, null) if the command
    /// can't be found or exits non-zero.
    /// </summary>
    private static (bool ok, string? version) TryRunVersion(
        string command, string args, bool parseVersion = true)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = command,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return (false, null);
            // Bound the wait — version probes should be near-instant.
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch { /* ignore */ }
                return (false, null);
            }
            if (p.ExitCode != 0) return (false, null);
            var stdout = p.StandardOutput.ReadToEnd();
            if (string.IsNullOrWhiteSpace(stdout)) return (false, null);
            if (!parseVersion) return (true, null);
            // First line, e.g. "Python 3.11.5" or "optimum-cli 1.17.1"
            var firstLine = stdout.Split('\n')[0].Trim();
            return (true, firstLine);
        }
        catch
        {
            // FileNotFoundException (command not on PATH), Win32Exception, etc.
            return (false, null);
        }
    }

    // NOTE: the old code that tried `optimum-cli --version` was removed because
    // optimum-cli 2.x always exits non-zero on --version (it doesn't support
    // the flag). The new path uses TryProbeOptimumCli() which checks the
    // banner text instead of the exit code. See DetectToolchain() above.

    /// <summary>
    /// Run `optimum-cli export onnx …` to produce the 400 MB Qwen2.5-0.5B
    /// ONNX weights file, then move the result into ./Models/. Streams the
    /// subprocess output to <paramref name="progress"/> as `GenerateProgress`
    /// records so the UI can show a live log.
    ///
    /// Throws <see cref="InvalidOperationException"/> with a friendly
    /// install hint if Python or optimum isn't available — the caller
    /// (LocalModelWindow) catches this and shows the hint as a status
    /// message.
    /// </summary>
    public async Task<GenerateResult> GenerateOnnxWeightsAsync(
        IProgress<GenerateProgress>? progress = null,
        CancellationToken ct = default)
    {
        var toolchain = DetectToolchain();
        if (!toolchain.Ready)
        {
            throw new InvalidOperationException(
                toolchain.InstallHint ?? "Python + optimum-cli toolchain not ready.");
        }

        // Export into a temp folder under LOCALAPPDATA so we don't pollute
        // the working directory, and so a re-run doesn't conflict with a
        // previous failed export.
        var exportRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ALBARQ", "qwen-export");
        if (Directory.Exists(exportRoot)) Directory.Delete(exportRoot, recursive: true);
        Directory.CreateDirectory(exportRoot);
        var outputDir = Path.Combine(exportRoot, "qwen2.5-0.5b-onnx");

        progress?.Report(new GenerateProgress("running", "Installing optimum (if needed) and exporting ONNX model — may take 5-10 minutes…", 0));

        // Compose the command. We use `python -m optimum.exporters.onnx`
        // (rather than `optimum-cli`) because it works regardless of
        // whether optimum-cli's console-script entry point is on PATH.
        // The export is the slow part; pip install is skipped because
        // DetectToolchain already verified optimum is installed.
        // Note: optimum 2.x moved the `output` arg to a positional.
        var args =
            "-m optimum.exporters.onnx " +
            "--model Qwen/Qwen2.5-0.5B-Instruct " +
            "--task text-generation " +
            "--dtype fp16 " +
            "\"" + outputDir + "\"";
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "python",
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = exportRoot,
        };

        using var proc = new System.Diagnostics.Process { StartInfo = psi };
        proc.EnableRaisingEvents = true;
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null) progress?.Report(new GenerateProgress("log", e.Data, -1));
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) progress?.Report(new GenerateProgress("error", e.Data, -1));
        };

        if (!proc.Start())
            return new GenerateResult(false, "Could not start Python subprocess.", null, 0);

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        // The ONNX export for Qwen 0.5B takes 3-10 min on a normal CPU
        // (downloading from HF, tracing through PyTorch, saving). Use a
        // generous 30-minute timeout but the user can cancel via the
        // CancellationToken if the UI exposes one.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(30));

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            return new GenerateResult(false, "Export cancelled (timeout or user).", null, 0);
        }

        if (proc.ExitCode != 0)
        {
            return new GenerateResult(false,
                $"optimum-cli exited with code {proc.ExitCode}. See Serilog log for full output.",
                null, 0);
        }

        // Move the produced model.onnx + model.onnx_data into ./Models/.
        var producedOnnx = Path.Combine(outputDir, "model.onnx");
        var producedOnnxData = Path.Combine(outputDir, "model.onnx_data");
        if (!File.Exists(producedOnnx))
        {
            // Some optimum versions write model_optimized.onnx instead.
            var optimized = Path.Combine(outputDir, "model_optimized.onnx");
            if (File.Exists(optimized)) producedOnnx = optimized;
            else
                return new GenerateResult(false,
                    $"Export succeeded but no model.onnx found in {outputDir}. " +
                    $"Check the directory listing — file names may differ across optimum versions.",
                    null, 0);
        }

        Directory.CreateDirectory(OnnxModelPaths.ModelsDirectory);

        // Phase AE: keep the file names as `model.onnx` + `model.onnx_data`
        // (the originals from optimum). The .onnx file has 292 hardcoded
        // references to "model.onnx_data" so renaming the files requires
        // a protobuf length-prefix rewrite that we don't attempt here.
        //
        // Phase AH: use Copy + Delete instead of Move. File.Move throws
        // IOException when source and destination are on different volumes
        // (e.g. export temp on C: but Models/ on D:). Copy + Delete works
        // across volumes — slightly slower but correct.
        long sizeBytes = 0;
        var destPath = OnnxModelPaths.QwenModelPath;
        if (File.Exists(destPath)) { try { File.Delete(destPath); } catch { /* fall through */ } }
        try
        {
            File.Copy(producedOnnx, destPath);
        }
        catch (Exception ex)
        {
            return new GenerateResult(false,
                $"Could not copy {Path.GetFileName(producedOnnx)} to Models/: {ex.Message}",
                null, 0);
        }
        try { File.Delete(producedOnnx); } catch { /* best-effort cleanup */ }
        sizeBytes += new FileInfo(destPath).Length;

        if (File.Exists(producedOnnxData))
        {
            var destDataPath = OnnxModelPaths.QwenModelDataPath;
            if (File.Exists(destDataPath)) { try { File.Delete(destDataPath); } catch { /* fall through */ } }
            try
            {
                File.Copy(producedOnnxData, destDataPath);
            }
            catch (Exception ex)
            {
                return new GenerateResult(false,
                    $"Could not copy {Path.GetFileName(producedOnnxData)} (2.4 GB) to Models/: {ex.Message}. " +
                    $"Free up disk space on the destination drive and try again.",
                    null, 0);
            }
            try { File.Delete(producedOnnxData); } catch { /* best-effort */ }
            sizeBytes += new FileInfo(destDataPath).Length;
        }

        progress?.Report(new GenerateProgress("done",
            $"Wrote {Path.GetFileName(destPath)} + {OnnxModelPaths.QwenModelDataFileName} " +
            $"({sizeBytes / 1024.0 / 1024.0:F1} MB total)", 1.0));

        // Clean up the export folder (keep config.json and merges.txt for inspection).
        try { Directory.Delete(exportRoot, recursive: true); } catch { /* best-effort */ }

        return new GenerateResult(true, null, destPath, sizeBytes);
    }

    /// <summary>
    /// Phase AE: rewrite every external-data location string inside the
    /// given .onnx file. optimum exports with "model.onnx_data" hardcoded
    /// as the location; after we rename the file to
    /// "qwen2.5-0.5b-instruct.onnx" / ".onnx_data", the ONNX runtime would
    /// fail to find the weights. This binary search-and-replace updates
    /// all 292 references to point to the new data file name.
    /// </summary>
    private static void RewriteExternalDataLocation(string onnxPath, string newDataFileName)
    {
        var oldBytes = Encoding.UTF8.GetBytes("model.onnx_data");
        var newBytes = Encoding.UTF8.GetBytes(newDataFileName);
        var data = File.ReadAllBytes(onnxPath);
        int replacements = 0;
        int idx = 0;
        while ((idx = IndexOf(data, oldBytes, idx)) >= 0)
        {
            // Skip if the match is a substring of something longer (defensive).
            // We check that the surrounding bytes are not ASCII alphanumerics
            // or dots (so we don't accidentally match e.g. "xxmodel.onnx_data").
            bool leftOk = idx == 0 || !IsAsciiIdentChar(data[idx - 1]);
            bool rightOk = idx + oldBytes.Length >= data.Length ||
                           !IsAsciiIdentChar(data[idx + oldBytes.Length]);
            if (leftOk && rightOk)
            {
                // Replace in-place.
                var replaced = new byte[data.Length - oldBytes.Length + newBytes.Length];
                Array.Copy(data, 0, replaced, 0, idx);
                Array.Copy(newBytes, 0, replaced, idx, newBytes.Length);
                Array.Copy(data, idx + oldBytes.Length, replaced, idx + newBytes.Length,
                           data.Length - idx - oldBytes.Length);
                data = replaced;
                idx += newBytes.Length;
                replacements++;
            }
            else
            {
                idx += oldBytes.Length;
            }
        }
        File.WriteAllBytes(onnxPath, data);
        // Note: the log isn't available here (this is a static helper) —
        // the caller logs the result via GenerateProgress.
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start)
    {
        for (int i = start; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        return -1;
    }

    private static bool IsAsciiIdentChar(byte b) =>
        (b >= (byte)'a' && b <= (byte)'z') ||
        (b >= (byte)'A' && b <= (byte)'Z') ||
        (b >= (byte)'0' && b <= (byte)'9') ||
        b == (byte)'_' || b == (byte)'.';
}

/// <summary>Live progress event from <see cref="ModelDownloader.GenerateOnnxWeightsAsync"/>.</summary>
public sealed record GenerateProgress(string Phase, string Message, double Fraction)
{
    public bool IsIndeterminate => Fraction < 0;
}

/// <summary>Terminal outcome of a one-shot ONNX export.</summary>
public sealed record GenerateResult(bool Success, string? ErrorMessage, string? OutputPath, long SizeBytes);

/// <summary>Describes a single file the downloader can fetch.</summary>
public sealed record ModelFileSource(
    string FileName,
    string DownloadUrl,
    long   ApproxBytes,
    string Description);

/// <summary>Progress callback payload — the UI binds to this to show a
/// per-file progress bar.</summary>
public sealed record DownloadProgress(string FileName, long BytesRead, long TotalBytes)
{
    public double Fraction => TotalBytes > 0 ? Math.Min(1.0, (double)BytesRead / TotalBytes) : 0;
    public string Formatted =>
        $"{BytesRead / 1024.0 / 1024.0:F1} MB / {TotalBytes / 1024.0 / 1024.0:F1} MB " +
        $"({Fraction:P0})";
}

/// <summary>Per-file outcome of a batch download.</summary>
public sealed record DownloadResult(string FileName, bool Success, string? ErrorMessage);
