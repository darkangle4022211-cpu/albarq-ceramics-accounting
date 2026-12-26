using System;
using System.IO;
using System.Threading.Tasks;

namespace ALBARQ.Services.Onnx;

/// <summary>
/// Startup-time check that ./Models/ contains everything the local services
/// need. Designed for the first-launch UX:
///   1. App starts, services are registered in DI.
///   2. App.xaml.cs calls ValidateAsync() during OnStartup.
///   3. If models are missing, log a friendly warning to Serilog AND show a
///      MessageBox with the missing file list and where to drop them.
///   4. Cloud OCR/AI (Groq) keeps working as a fallback — the app degrades
///      gracefully, never crashes the UI.
///
/// The validator never throws. It only logs and returns false.
/// </summary>
public static class OnnxStartupValidator
{
    public static async Task<bool> ValidateAsync(
        OnnxModelService models,
        Action<string> logInfo,
        Action<string> logWarn,
        Action<string> logError,
        Func<string, string, bool>? showYesNo = null)
    {
        logInfo($"[ONNX] Looking for models in: {OnnxModelPaths.ModelsDirectory}");

        // 1) Models folder missing entirely
        if (!OnnxModelPaths.ModelsDirectoryExists)
        {
            var msg =
                "[ONNX] Models folder not found.\n\n" +
                "To enable offline OCR + AI:\n" +
                $"  1. Create the folder: {OnnxModelPaths.ModelsDirectory}\n" +
                "  2. Drop in the .onnx weights and tokenizer JSON (see README.md).\n" +
                "  3. Restart AL-BARQ.\n\n" +
                "Falling back to cloud OCR/AI (Groq) for now.";
            logError(msg);
            showYesNo?.Invoke(msg, "OK");
            return false;
        }

        // 2) Some files missing — Phase AK: be lenient. The user might have
        // only the Qwen files (for AI chat) and not the PaddleOCR files
        // (for receipt OCR). Log a warning but DON'T return false — the
        // per-model load logic in OnnxModelService.InitializeAsync will
        // succeed for Qwen and warn-skip for PaddleOCR.
        //
        // Phase AN: split required vs optional. Required = PaddleOCR (det+rec+dict)
        // + Qwen (model+weights+tokenizer). Optional = Urdu/Arabic files.
        var missing = OnnxModelPaths.FindMissingFiles();
        if (missing.Length > 0)
        {
            logWarn(
                $"[ONNX] {missing.Length} required model file(s) missing from ./Models/ " +
                $"(PaddleOCR and/or Qwen will be unavailable): " +
                string.Join(", ", missing));
        }

        var optionalMissing = OnnxModelPaths.FindOptionalMissingFiles();
        if (optionalMissing.Length > 0)
        {
            logInfo(
                $"[ONNX] {optionalMissing.Length} OPTIONAL model file(s) missing (Urdu/Arabic OCR only — English + Roman Urdu still work): " +
                string.Join(", ", optionalMissing));
        }

        // 3) Try to load
        logInfo("[ONNX] All model files present. Initializing ONNX sessions...");
        var ok = await models.InitializeAsync().ConfigureAwait(false);
        if (!ok)
        {
            var msg = "[ONNX] Initialization failed: " +
                      string.Join("; ", models.StartupReport.FatalErrors);
            logError(msg);
            showYesNo?.Invoke(msg, "OK");
            return false;
        }

        var sizeMb = OnnxModelPaths.TotalModelsSizeBytes / 1024.0 / 1024.0;
        logInfo($"[ONNX] Loaded {models.StartupReport.LoadedModels.Count} model(s) " +
                $"({sizeMb:F0} MB). Local OCR + AI ready.");
        foreach (var m in models.StartupReport.LoadedModels)
            logInfo($"[ONNX]   ✓ {m}");
        return true;
    }
}
