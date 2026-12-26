using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ALBARQ.Services.Onnx;

/// <summary>
/// Resolves paths to ONNX model files relative to the application's executing
/// directory. Two locations are checked:
///
///   1. <c>%LOCALAPPDATA%\ALBARQ\Models\</c>  (writable, per-user) — the
///      default target for new downloads (Qwen model + tokenizer files).
///      Always writable even when the app is installed under
///      <c>C:\Program Files\</c> where the install dir is read-only for
///      standard users (Windows UAC).
///   2. <c>{exeDir}\Models\</c>  (bundled, installer-shipped) — the
///      installer copies PaddleOCR model files here at install time. Read
///      for the running user, even though UAC would block writes.
///
/// Each <c>XxxPath</c> property checks the per-user dir first (so a user
/// who manually dropped a newer model there takes precedence), then falls
/// back to the bundled install dir. The installer therefore only needs to
/// bundle the PaddleOCR files; Qwen files are downloaded on demand to the
/// per-user location where every user has full write access.
///
/// USB-portability contract (when running from a USB stick, not installed):
///   ./ALBARQ.exe
///   ./Models/ch_PP-OCRv4_det_infer.onnx       (PaddleOCR DB text detector, mobile, ~4.5 MB)
///   ./Models/ch_ppocr_mobile_v2.0_cls_infer.onnx  (PaddleOCR text-angle classifier, ~0.6 MB)
///   ./Models/ch_PP-OCRv4_rec_infer.onnx       (PaddleOCR CRNN recognition, multilingual, ~10 MB)
///   ./Models/ppocr_keys_v1.txt                (recognition dictionary, 6623 tokens incl. English + digits)
///   ./Models/arabic_PP-OCRv3_rec_infer.onnx   (Urdu/Arabic recognition, OPTIONAL, ~10 MB)
///   ./Models/arabic_dict.txt                  (Urdu dictionary, OPTIONAL)
///   ./Models/model.onnx                       (Qwen2.5-0.5B-Instruct structure, 1.1 MB)
///   ./Models/model.onnx_data                  (Qwen2.5-0.5B-Instruct FP16 weights, 2403.9 MB)
///   ./Models/qwen2.5-0.5b-instruct-vocab.json
///   ./Models/qwen2.5-0.5b-instruct-merges.txt
///   ./Models/qwen2.5-0.5b-instruct-config.json
///
/// Phase AZ (this rewrite): per-user Models folder for write support under
/// Program Files. PaddleOCR still loads from the bundled dir for
/// backwards-compat; the per-user dir takes precedence when the file
/// exists there (so a user can swap in a newer model without re-installing).
///
/// Phase AN: PaddleOCR uses the official PaddleOCR/SWHL-RapidOCR file names
/// (e.g. ch_PP-OCRv4_det_infer.onnx, not paddleocr_detection.onnx). Anyone can
/// re-download these from huggingface.co/SWHL/RapidOCR/tree/main/PP-OCRv4 and
/// drop them into ./Models/ — no rename needed. Urdu/Arabic files are OPTIONAL;
/// missing them logs a warning but doesn't break English/Roman-Urdu OCR.
///
/// Phase AE: we resolve Models/ next to the actual ALBARQ.exe (via
/// Process.GetCurrentProcess().MainModule.FileName), NOT via
/// AppContext.BaseDirectory. The .NET single-file publish extracts
/// native libs to %LOCALAPPDATA%\Temp\.net\ALBARQ\&lt;hash&gt;\ at runtime,
/// so AppContext.BaseDirectory points to that temp folder — not the
/// real install location. Falling back to the EXE path fixes the
/// "Models folder not found" issue when running the .cmd launcher.
/// </summary>
public static class OnnxModelPaths
{
    /// <summary>Per-user WRITABLE Models folder. Default download target.
    /// Always under %LOCALAPPDATA% so it's writable even when the app is
    /// installed under C:\Program Files\.</summary>
    public static string UserModelsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ALBARQ", "Models");

    /// <summary>Bundled Models folder next to the running .exe. Read-only
    /// for standard users when installed under Program Files; the installer
    /// copies PaddleOCR files here at install time.</summary>
    public static string BundledModelsDirectory { get; } = ResolveBundledModelsDirectory();

    /// <summary>Default Models folder for new writes/downloads. Always the
    /// per-user location so downloads never hit a read-only Program Files dir.</summary>
    public static string ModelsDirectory => UserModelsDirectory;

    private static string ResolveBundledModelsDirectory()
    {
        // Try the directory of the running .exe first — works for:
        //   • Framework-dependent (ALBARQ.exe + Models\ side by side)
        //   • Self-extracting single-file (the launcher .cmd extracts the
        //     .zip to e.g. %LOCALAPPDATA%\ALBARQ\publish-singlefile-new\ and
        //     runs ALBARQ.exe from there; MainModule.FileName points to
        //     the actual .exe on disk, not the .NET temp extraction).
        try
        {
            var exePath = Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exePath))
            {
                var exeDir = Path.GetDirectoryName(exePath);
                if (!string.IsNullOrEmpty(exeDir))
                {
                    return Path.Combine(exeDir, "Models");
                }
            }
        }
        catch
        {
            // Process.MainModule can throw in some hosted contexts
            // (e.g. unit tests with shadow copying). Fall through.
        }

        // Fallback: AppContext.BaseDirectory. This is the .NET temp
        // extraction folder for single-file apps — usually wrong,
        // but better than crashing if the above fails.
        return Path.Combine(AppContext.BaseDirectory, "Models");
    }

    /// <summary>Resolves a model file's absolute path. Returns the per-user
    /// copy if it exists (so users can drop in newer models without
    /// re-installing), otherwise the bundled install-dir copy.</summary>
    private static string ResolveFile(string fileName)
    {
        var userPath = Path.Combine(UserModelsDirectory, fileName);
        if (File.Exists(userPath)) return userPath;
        return Path.Combine(BundledModelsDirectory, fileName);
    }

    // ─── PaddleOCR ───────────────────────────────────────────────────────────
    // Phase AN: use the official PaddleOCR/SWHL-RapidOCR file names so anyone
    // can re-download these from huggingface.co/SWHL/RapidOCR/tree/main/PP-OCRv4
    // and drop them into ./Models/ — no rename needed. The ch_ family is
    // language-agnostic for detection and multilingual for recognition
    // (English + digits + symbols + 6623-token ppocr_keys_v1.txt dictionary).
    // Urdu script needs the separate arabic_PP-OCRv3_rec_infer.onnx model
    // (OPTIONAL — Roman Urdu invoices don't need it).
    public const string PaddleDetectionFileName        = "ch_PP-OCRv4_det_infer.onnx";
    public const string PaddleClassificationFileName   = "ch_ppocr_mobile_v2.0_cls_infer.onnx";
    public const string PaddleRecognitionEnFileName    = "ch_PP-OCRv4_rec_infer.onnx";
    public const string PaddleDictEnFileName           = "ppocr_keys_v1.txt";
    // Urdu/Arabic model is OPTIONAL — drop in only if you scan Urdu-script slips.
    public const string PaddleRecognitionUrFileName    = "arabic_PP-OCRv3_rec_infer.onnx";
    public const string PaddleDictUrFileName           = "arabic_dict.txt";

    public static string PaddleDetectionPath       => ResolveFile(PaddleDetectionFileName);
    public static string PaddleClassificationPath  => ResolveFile(PaddleClassificationFileName);
    public static string PaddleRecognitionEnPath  => ResolveFile(PaddleRecognitionEnFileName);
    public static string PaddleDictEnPath          => ResolveFile(PaddleDictEnFileName);
    public static string PaddleRecognitionUrPath  => ResolveFile(PaddleRecognitionUrFileName);
    public static string PaddleDictUrPath          => ResolveFile(PaddleDictUrFileName);

    // ─── Qwen2.5-0.5B-Instruct ────────────────────────────────────────────────
    // Phase AE: optimum exports as `model.onnx` + `model.onnx_data` (the
    // structure file + 2.4 GB external weights file). The .onnx file has
    // 292 hardcoded references to "model.onnx_data" so we keep those exact
    // names — trying to rename + rewrite the references breaks the protobuf
    // length prefixes inside the .onnx file. The tokenizer files are
    // downloaded from the upstream repo with our own names.
    public const string QwenModelFileName         = "model.onnx";
    public const string QwenModelDataFileName     = "model.onnx_data";
    public const string QwenTokenizerFileName     = "qwen2.5-0.5b-instruct-tokenizer.json";
    public const string QwenVocabFileName         = "qwen2.5-0.5b-instruct-vocab.json";
    public const string QwenMergesFileName        = "qwen2.5-0.5b-instruct-merges.txt";
    public const string QwenConfigFileName        = "qwen2.5-0.5b-instruct-config.json";

    // Phase AZ: all XxxPath properties go through ResolveFile() so the
    // per-user Models folder is checked first and the bundled install
    // dir is the fallback. The Qwen download UI writes to UserModelsDirectory
    // (always writable) but reads can come from either location transparently.
    public static string QwenModelPath     => ResolveFile(QwenModelFileName);
    public static string QwenModelDataPath => ResolveFile(QwenModelDataFileName);
    public static string QwenTokenizerPath => ResolveFile(QwenTokenizerFileName);
    public static string QwenVocabPath     => ResolveFile(QwenVocabFileName);
    public static string QwenMergesPath    => ResolveFile(QwenMergesFileName);
    public static string QwenConfigPath    => ResolveFile(QwenConfigFileName);

    /// <summary>True if the ./Models/ folder exists at all. Checks BOTH the
    /// per-user folder and the bundled install dir.</summary>
    public static bool ModelsDirectoryExists =>
        Directory.Exists(UserModelsDirectory) || Directory.Exists(BundledModelsDirectory);

    /// <summary>List of missing files (relative names) the operator needs to drop in.
    /// Required files only — Urdu/Arabic are listed separately by
    /// FindOptionalMissingFiles() since they're warnings, not errors.
    /// Phase AZ: a file is "present" if it exists in EITHER the per-user
    /// Models dir or the bundled install dir.</summary>
    public static string[] FindMissingFiles()
    {
        // Phase AE: include QwenModelDataFileName in the missing list — it's
        // required for the ONNX runtime to load the FP16 weights (the .onnx
        // file has 292 hardcoded references to "model.onnx_data").
        // Phase AN: PaddleOCR uses ch_ family names + the official ppocr_keys_v1.txt.
        var expected = new[]
        {
            PaddleDetectionFileName,
            PaddleClassificationFileName,
            PaddleRecognitionEnFileName,
            PaddleDictEnFileName,
            QwenModelFileName,
            QwenModelDataFileName,
            QwenVocabFileName,
            QwenMergesFileName,
            QwenConfigFileName,
        };
        return expected
            .Where(f => !File.Exists(Path.Combine(UserModelsDirectory, f))
                     && !File.Exists(Path.Combine(BundledModelsDirectory, f)))
            .ToArray();
    }

    /// <summary>Optional Urdu/Arabic files — missing ones log a warning but
    /// don't break OCR (English + Roman Urdu still work via the ch_ family).</summary>
    public static string[] FindOptionalMissingFiles()
    {
        var optional = new[] { PaddleRecognitionUrFileName, PaddleDictUrFileName };
        return optional
            .Where(f => !File.Exists(Path.Combine(UserModelsDirectory, f))
                     && !File.Exists(Path.Combine(BundledModelsDirectory, f)))
            .ToArray();
    }

    /// <summary>Total size in bytes of every model file on disk, or 0 if missing.</summary>
    public static long TotalModelsSizeBytes
    {
        get
        {
            long total = 0;
            foreach (var f in new[] {
                PaddleDetectionPath, PaddleClassificationPath, PaddleRecognitionEnPath, PaddleRecognitionUrPath,
                PaddleDictEnPath, PaddleDictUrPath,
                QwenModelPath, QwenModelDataPath, QwenVocabPath, QwenMergesPath, QwenConfigPath
            })
            {
                if (File.Exists(f)) total += new FileInfo(f).Length;
            }
            return total;
        }
    }
}
