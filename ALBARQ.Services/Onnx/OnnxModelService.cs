using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;

namespace ALBARQ.Services.Onnx;

/// <summary>
/// Centralized ONNX Runtime session manager for AL-BARQ. Initializes the
/// PaddleOCR (detection + EN/Urdu recognition) and Qwen2.5-0.5B-Instruct
/// sessions in a single lazy-loaded singleton. All sessions are thread-safe to
/// share across the WPF UI and background workers (InferenceSession.Run is
/// documented thread-safe in ORT).
///
/// Concurrency model:
///   • One InferenceSession per model file (3 sessions for PaddleOCR + 1 for Qwen)
///   • SemaphoreSlim gate limits concurrent inferences to 4 so the WPF UI
///     stays responsive when the user fires a burst of OCR jobs.
///   • All public methods are async (Task.Run for offload to thread pool).
///
/// GPU:
///   Tries DirectML EP first (works on any DirectX 12 GPU on Windows 10+);
///   silently falls back to CPU if DirectML isn't available. CPU inference for
///   Qwen 0.5B is slow (~5-15 tok/sec) but works on any laptop.
/// </summary>
public sealed class OnnxModelService : IDisposable
{
    private readonly object _initLock = new();
    private InferenceSession? _paddleDetection;
    private InferenceSession? _paddleClassification;
    private InferenceSession? _paddleRecognitionEn;
    private InferenceSession? _paddleRecognitionUr;
    private InferenceSession? _qwen;
    private SessionOptions? _sessionOptions;
    private bool _initialized;
    private bool _disposed;

    private readonly SemaphoreSlim _inferGate = new(initialCount: 4, maxCount: 4);

    public OnnxStartupReport StartupReport { get; private set; } = new();
    public bool IsReady => _initialized && !_disposed;

    public InferenceSession PaddleDetection =>
        _paddleDetection ?? throw new InvalidOperationException(
            "PaddleOCR detection model not loaded. Call InitializeAsync() first.");

    public InferenceSession PaddleRecognitionEn =>
        _paddleRecognitionEn ?? throw new InvalidOperationException(
            "PaddleOCR English recognition model not loaded.");

    /// <summary>True only if the OPTIONAL Urdu/Arabic model is loaded.
    /// English + Roman Urdu still work without this — it's only needed
    /// for Urdu-script slip scanning.</summary>
    public bool PaddleRecognitionUrReady => _paddleRecognitionUr != null;

    /// <summary>May throw if Urdu model wasn't loaded — check PaddleRecognitionUrReady first.</summary>
    public InferenceSession PaddleRecognitionUr =>
        _paddleRecognitionUr ?? throw new InvalidOperationException(
            "PaddleOCR Urdu recognition model not loaded (OPTIONAL — needed only for Urdu script).");

    public InferenceSession Qwen =>
        _qwen ?? throw new InvalidOperationException(
            "Qwen model not loaded.");

    /// <summary>
    /// Initialize all ONNX sessions. Idempotent (returns cached result on
    /// second call). If models are missing, records the missing files in
    /// StartupReport and returns false WITHOUT throwing — the operator can
    /// copy weights in and retry.
    /// </summary>
    public async Task<bool> InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return StartupReport.IsHealthy;
        if (_disposed) throw new ObjectDisposedException(nameof(OnnxModelService));

        return await Task.Run(() =>
        {
            lock (_initLock)
            {
                if (_initialized) return StartupReport.IsHealthy;

                StartupReport = new OnnxStartupReport();

                if (!OnnxModelPaths.ModelsDirectoryExists)
                {
                    StartupReport.AddFatal(
                        $"Models folder not found at {OnnxModelPaths.ModelsDirectory}. " +
                        "Create a 'Models' folder next to ALBARQ.exe and drop the .onnx weights in.");
                    return false;
                }

                var missing = OnnxModelPaths.FindMissingFiles();
                if (missing.Length > 0)
                {
                    // Phase AE: be lenient. The user might have only the Qwen
                    // files (for AI chat) and not the PaddleOCR files (for
                    // receipt OCR). The pre-flight check is now a warning,
                    // not a fatal — the per-model load logic below will
                    // succeed for Qwen and warn for PaddleOCR.
                    StartupReport.AddWarning(
                        $"{missing.Length} optional model file(s) missing from ./Models/ " +
                        $"(PaddleOCR will be unavailable; AI chat will still work): " +
                        string.Join(", ", missing));
                }

                _sessionOptions = BuildSessionOptions();

                // Phase AE: load Qwen first (the model the user actually needs
                // for offline AI chat). If it succeeds, mark _initialized = true
                // and IsReady will return true even without PaddleOCR (the user
                // doesn't need OCR for chat). PaddleOCR files are loaded on a
                // best-effort basis below — if they're missing or fail, we just
                // log a warning and continue. This way dropping only the Qwen
                // model files into Models/ is enough to get local AI working,
                // and the OCR section gracefully reports "PaddleOCR unavailable".
                //
                // Phase AW+ OCR Fix: Qwen is also best-effort now. The OLD code
                // returned false (and skipped PaddleOCR entirely) when Qwen was
                // missing — which meant a user who only needed OCR couldn't get
                // PaddleOCR loaded even though the ch_*.onnx files were right
                // there. Now we log + continue either way.
                InferenceSession? qwenSession = null;
                try
                {
                    qwenSession = new InferenceSession(OnnxModelPaths.QwenModelPath, _sessionOptions);
                    _qwen = qwenSession;
                    StartupReport.LoadedModels.Add("Qwen2.5-0.5B-Instruct");
                }
                catch (Exception ex)
                {
                    StartupReport.AddWarning(
                        $"Qwen ONNX model not loaded (offline AI chat will fall back to Groq cloud): {ex.Message}");
                    // Continue — PaddleOCR below still works.
                }

                // Best-effort PaddleOCR — don't fail the whole init if it's missing.
                TryLoadPaddleOcr(qwenSession);

                _initialized = true;
                return true;
            }
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Phase AE: load PaddleOCR sessions on a best-effort basis. If any
    /// paddle file is missing or fails to load, we just log a warning and
    /// continue — the user's Qwen chat still works. The PaddleOcrService
    /// checks its own dependencies (paddle + dicts) before calling Run on
    /// the sessions, so a half-loaded PaddleOCR is a safe state.
    ///
    /// Phase AN: the required set is now (det + rec_en + dict). The
    /// classification model is OPTIONAL (we don't use it in the pipeline
    /// yet — invoice/receipt text is upright). Urdu model is OPTIONAL too.
    /// </summary>
    private void TryLoadPaddleOcr(InferenceSession _)
    {
        if (File.Exists(OnnxModelPaths.PaddleDetectionPath))
        {
            try
            {
                _paddleDetection = new InferenceSession(OnnxModelPaths.PaddleDetectionPath, _sessionOptions);
                StartupReport.LoadedModels.Add($"PaddleOCR detection ({OnnxModelPaths.PaddleDetectionFileName})");
            }
            catch (Exception ex)
            {
                StartupReport.AddWarning($"PaddleOCR detection load failed (OCR will be unavailable): {ex.Message}");
            }
        }
        else
        {
            StartupReport.AddWarning("PaddleOCR detection model missing (OCR will be unavailable; AI chat still works).");
        }

        if (File.Exists(OnnxModelPaths.PaddleRecognitionEnPath))
        {
            try
            {
                _paddleRecognitionEn = new InferenceSession(OnnxModelPaths.PaddleRecognitionEnPath, _sessionOptions);
                StartupReport.LoadedModels.Add($"PaddleOCR recognition (English + Roman Urdu, {OnnxModelPaths.PaddleRecognitionEnFileName})");
            }
            catch (Exception ex)
            {
                StartupReport.AddWarning($"PaddleOCR English recognition load failed: {ex.Message}");
            }
        }
        else
        {
            StartupReport.AddWarning("PaddleOCR English recognition model missing.");
        }

        // OPTIONAL: orientation classifier (0° vs 180°). We don't run it
        // in the pipeline yet (invoice text is upright). Listing as loaded
        // only if present so the operator sees it's available for future use.
        if (File.Exists(OnnxModelPaths.PaddleClassificationPath))
        {
            try
            {
                _paddleClassification = new InferenceSession(OnnxModelPaths.PaddleClassificationPath, _sessionOptions);
                StartupReport.LoadedModels.Add($"PaddleOCR text-angle classifier (optional, {OnnxModelPaths.PaddleClassificationFileName})");
            }
            catch
            {
                // Silently skip — classification is optional.
            }
        }

        // OPTIONAL: Urdu/Arabic recognition. Only needed for Urdu-script slips.
        if (File.Exists(OnnxModelPaths.PaddleRecognitionUrPath))
        {
            try
            {
                _paddleRecognitionUr = new InferenceSession(OnnxModelPaths.PaddleRecognitionUrPath, _sessionOptions);
                StartupReport.LoadedModels.Add($"PaddleOCR recognition (Urdu/Arabic, {OnnxModelPaths.PaddleRecognitionUrFileName})");
            }
            catch (Exception ex)
            {
                StartupReport.AddWarning($"PaddleOCR Urdu recognition load failed (English-only OCR still works): {ex.Message}");
            }
        }
        else
        {
            StartupReport.AddWarning("PaddleOCR Urdu recognition model missing (OPTIONAL — only needed for Urdu-script slips; English + Roman Urdu still work).");
        }
    }

    /// <summary>
    /// Run an inference inside the concurrency gate. Use this from any code
    /// that calls Run() on a session. Protects against thread-pool starvation
    /// during burst loads.
    /// </summary>
    public async Task<T> InferAsync<T>(Func<T> inference, CancellationToken ct = default)
    {
        if (!IsReady) throw new InvalidOperationException("OnnxModelService not initialized.");
        await _inferGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(inference, ct).ConfigureAwait(false);
        }
        finally
        {
            _inferGate.Release();
        }
    }

    private static SessionOptions BuildSessionOptions()
    {
        var so = new SessionOptions
        {
            // Enable all graph optimizations (constant folding, fusion, etc.)
            // Saves ~20-30% inference time for both PaddleOCR and Qwen.
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_PARALLEL,
            InterOpNumThreads = Math.Min(Environment.ProcessorCount, 8),
            IntraOpNumThreads = Math.Min(Environment.ProcessorCount, 8),
        };

        // Try DirectML GPU first; silently fall back to CPU if unavailable.
        // DirectML works on any DirectX 12 GPU on Windows 10+ and is bundled
        // with the Microsoft.ML.OnnxRuntime.DirectML NuGet (no separate install).
        try
        {
            so.AppendExecutionProvider_DML(deviceId: 0);
        }
        catch
        {
            // DirectML EP not available or no GPU detected. CPU is fine.
        }

        return so;
    }

    private void DisposeSessions()
    {
        _paddleDetection?.Dispose();
        _paddleClassification?.Dispose();
        _paddleRecognitionEn?.Dispose();
        _paddleRecognitionUr?.Dispose();
        _qwen?.Dispose();
        _sessionOptions?.Dispose();
        _paddleDetection       = null;
        _paddleClassification  = null;
        _paddleRecognitionEn   = null;
        _paddleRecognitionUr   = null;
        _qwen                  = null;
        _sessionOptions        = null;
        _initialized           = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeSessions();
        _inferGate.Dispose();
    }
}

/// <summary>Lightweight report of what happened at startup. Used to display a friendly UI message.</summary>
public sealed class OnnxStartupReport
{
    public List<string> LoadedModels { get; } = new();
    public List<string> FatalErrors  { get; } = new();
    public List<string> Warnings     { get; } = new();
    public bool IsHealthy => FatalErrors.Count == 0;
    public void AddFatal(string msg)   => FatalErrors.Add(msg);
    public void AddWarning(string msg) => Warnings.Add(msg);
}
