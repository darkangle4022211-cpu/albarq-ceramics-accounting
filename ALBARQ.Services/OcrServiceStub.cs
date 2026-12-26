using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Services.Onnx;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// OCR service — supports two modes:
/// 1. Tesseract (offline, free, requires Tesseract binary alongside the exe)
/// 2. Groq Vision (online, smart parse, requires API key)
/// FR-OCR-008: ALWAYS require human review of OCR results before commit.
/// </summary>
/// <summary>
/// Phase T: AI provider mode keys (shared between OCR + AI services).
///   • "auto"  (default) — cloud-first, fall back to local on Groq failure
///   • "local" — force local ONNX only, never call Groq
///   • "groq"  — force Groq cloud only, fail if no key / quota exhausted
/// Read from the `ai_provider` setting key.
/// </summary>
public static class AiProviderMode
{
    public const string Groq  = "groq";
    public const string Local = "local";
    public const string Auto  = "auto";
}

public interface IOcrService
{
    Task<OcrResult> ExtractTextAsync(string imagePath, OcrEngine engine = OcrEngine.Tesseract);

    /// <summary>
    /// Phase B6+ (OCR Scanner refactor): the user picks an invoice mode, the AI extracts
    /// fields appropriate to that mode, and the OcrScanViewModel routes the result to
    /// the matching form (NewSaleView or NewPurchaseView).
    ///   General  — AI classifies the invoice first (sale vs purchase), then extracts
    ///              in the matching shape. <see cref="OcrResult.DetectedMode"/> holds
    ///              the classification so the UI can show the right preview.
    ///   Sale     — extracts customer + sale line items.
    ///   Purchase — extracts supplier + purchase line items (the historical behaviour).
    /// </summary>
    Task<OcrResult> SmartParseAsync(string imagePath, OcrMode mode = OcrMode.Purchase);

    /// <summary>
    /// Phase AW+ Vision-only escape hatch: skip the local PaddleOCR detour
    /// entirely and send the image directly to Groq Vision. Use this when the
    /// PaddleOCR text extraction returned garbled output (e.g. handwritten
    /// Urdu that the multilingual model can't read) and the user wants to try
    /// again with the vision model that actually looks at the pixels.
    /// </summary>
    Task<OcrResult> SmartParseVisionAsync(string imagePath, OcrMode mode = OcrMode.Purchase);

    /// <summary>
    /// Phase AW+ blank-result helper: returns an empty OcrResult pre-populated
    /// with sensible defaults. Use this when OCR fails completely and the user
    /// wants to open the destination form empty and type everything by hand.
    /// </summary>
    OcrResult CreateBlankResult(OcrMode mode = OcrMode.Purchase);
}

public enum OcrEngine
{
    Tesseract = 1,
    GroqVision = 2
}

/// <summary>
/// Phase B6+: which kind of invoice the user is scanning. General = let the AI
/// figure it out; Sale/Purchase force the extraction shape and skip classification.
/// </summary>
public enum OcrMode
{
    General = 0,
    Sale = 1,
    Purchase = 2,
    // Phase AW+ extension: handwritten parchi slips for two more workflows.
    // Khata = customer/supplier payment receipt (a small slip saying "محمد نے
    // 5000 روپے ادا کیے"). The extracted amount + party name pre-fill the
    // Record Payment dialog. Stock = informal stock intake (a delivery slip with
    // item names + quantities but no proper invoice, GST, or supplier bill).
    // Routes to a lightweight QuickStockView that just adds stock.
    Khata = 3,
    Stock = 4
}

public class OcrResult
{
    public bool Success { get; set; }
    public string RawText { get; set; } = string.Empty;
    public decimal Confidence { get; set; }
    public string? SupplierName { get; set; }
    public string? BillNumber { get; set; }
    public DateTime? BillDate { get; set; }
    public decimal? GrandTotal { get; set; }
    public System.Collections.Generic.List<OcrLineItem> LineItems { get; set; } = new();

    /// <summary>Phase B6+: for sale invoices — the customer/buyer name.</summary>
    public string? CustomerName { get; set; }

    /// <summary>Phase B6+: for sale invoices — the invoice number we sold under.</summary>
    public string? SaleInvoiceNumber { get; set; }

    /// <summary>Phase B6+: General-mode classification result. Set to Sale or Purchase
    /// by the AI; ignored when the user picked Sale or Purchase mode explicitly.</summary>
    public OcrMode? DetectedMode { get; set; }

    public string? ErrorMessage { get; set; }

    // Phase AW+ Khata mode: a payment receipt (customer paying us or us paying
    // a supplier). The handwritten slip usually has just the party name and
    // the amount — no line items, no GST, no bill number. We extract the
    // amount + a free-form party name + the date.
    public decimal? KhataAmount { get; set; }
    public string? KhataPartyName { get; set; }
    /// <summary>"customer" or "supplier" — who is the money flowing between?
    /// Null if the LLM couldn't tell.</summary>
    public string? KhataPartyType { get; set; }
    public string? KhataReference { get; set; }   // optional — cheque #, note, etc.

    // Phase AX+ fields extracted by ALL modes (sale, purchase, khata, stock).
    // The destination form fills in as much as the LLM could read; the user
    // fills the rest. Reduces the post-OCR typing burden.
    public decimal? DiscountAmount { get; set; }
    public decimal? DiscountPercent { get; set; }
    public string? PaymentMethod { get; set; }   // "cash", "bank", "cheque", "jazzcash", etc.
    public decimal? AmountPaid { get; set; }
    public string? Notes { get; set; }
}

public class OcrLineItem
{
    public string Name { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "pcs";
    public decimal Rate { get; set; }
    public decimal Total { get; set; }
    public decimal Confidence { get; set; }
}

/// <summary>
/// OCR service that:
///
/// 1) Tries Tesseract via the `tesseract` binary on PATH.
///    If not present, falls back to file metadata + "manual review" result.
///
/// 2) For SmartParse, posts the image to Groq Vision
///    (default: meta-llama/llama-4-scout-17b-16e-instruct) and asks it to
///    extract structured fields. The model ID is configurable via the
///    `groq_vision_model` setting; defaults to the current production
///    recommendation if not set.
///
/// Either way, the result is always returned with Success=false if no engine ran,
/// and the UI must require human review before any data is committed.
/// </summary>
public class OcrService : IOcrService
{
    private readonly ILogger<OcrService> _log;
    private readonly ISettingsRepository _settings;
    private const string TesseractExe = "tesseract";

    /// <summary>
    /// Phase E: Groq decommissioned `llama-3.2-90b-vision-preview` on 2026-04-14.
    /// The current supported vision model is `meta-llama/llama-4-scout-17b-16e-instruct`
    /// (recommended replacement per https://console.groq.com/docs/deprecations).
    /// This constant is the fallback when the user hasn't set `groq_vision_model`
    /// in Settings. Update it here when the next deprecation arrives.
    /// </summary>
    private const string DefaultGroqVisionModel = "meta-llama/llama-4-scout-17b-16e-instruct";

    /// <summary>
    /// Phase T: optional local OCR. Set via DI (resolved lazily, may be null
    /// if operator hasn't dropped the PaddleOCR weights in). When set AND the
    /// user picks "local" mode, OCR routes here instead of Groq Vision.
    /// </summary>
    public ALBARQ.Services.Onnx.PaddleOcrService? LocalFallback { get; set; }

    public OcrService(ILogger<OcrService> log, ISettingsRepository settings)
    {
        _log = log;
        _settings = settings;
    }

    private string GetVisionModel()
    {
        var m = _settings.Get("groq_vision_model");
        return string.IsNullOrWhiteSpace(m) ? DefaultGroqVisionModel : m;
    }

    public async Task<OcrResult> ExtractTextAsync(string imagePath, OcrEngine engine = OcrEngine.Tesseract)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return new OcrResult { Success = false, ErrorMessage = $"Image not found: {imagePath}" };
        }

        // Phase AV++: detect PDFs and extract text from the text layer first.
        // Tesseract and PaddleOCR cannot read PDFs directly — they would fail
        // silently or hang. The user's common case is a QuestPDF-generated
        // invoice (has a text layer), so we read it directly and skip OCR.
        // Scanned PDFs (no text layer) fall through to OCR after rendering.
        var ext = Path.GetExtension(imagePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            var pdfResult = await TryExtractPdfTextAsync(imagePath);
            if (pdfResult.Success) return pdfResult;
            // pdfResult.Success==false could mean: (a) no text layer (scanned PDF),
            // (b) PdfPig parse error. For (a), fall through to OCR. For (b), return error.
            if (pdfResult.ErrorMessage != null && pdfResult.ErrorMessage.Contains("no text layer", StringComparison.OrdinalIgnoreCase))
            {
                _log.LogInformation("[OCR] PDF has no text layer; falling through to render+OCR");
                // continue to the OCR engine below
            }
            else
            {
                return pdfResult; // hard error
            }
        }

        if (engine == OcrEngine.Tesseract)
        {
            return await RunTesseractAsync(imagePath);
        }
        return await SmartParseAsync(imagePath);
    }

    /// <summary>
    /// Phase AV++: extract text from a PDF's text layer using PdfPig.
    /// Returns Success=true with extracted text if the PDF has a text layer.
    /// Returns Success=false with ErrorMessage="no text layer" if it's a scanned PDF
    /// (so the caller can fall through to OCR after rendering the page to an image).
    /// </summary>
    private async Task<OcrResult> TryExtractPdfTextAsync(string pdfPath)
    {
        try
        {
            return await Task.Run(() =>
            {
                using var document = UglyToad.PdfPig.PdfDocument.Open(pdfPath);
                var sb = new System.Text.StringBuilder();
                int pageCount = 0;
                foreach (var page in document.GetPages())
                {
                    pageCount++;
                    var text = page.Text ?? "";
                    sb.AppendLine(text);
                    sb.AppendLine();  // blank line between pages
                }
                var extracted = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(extracted) || extracted.Length < 10)
                {
                    return new OcrResult
                    {
                        Success = false,
                        ErrorMessage = "PDF has no text layer (likely a scanned image PDF). " +
                                      "Render the first page to an image and OCR that."
                    };
                }
                _log.LogInformation("[OCR] PDF text layer extracted: {Chars} chars from {Pages} page(s)", extracted.Length, pageCount);
                return new OcrResult
                {
                    Success = true,
                    RawText = extracted,
                    Confidence = 1.0m              // text layer = perfect accuracy
                };
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PdfPig failed to read {Path}", pdfPath);
            return new OcrResult
            {
                Success = false,
                ErrorMessage = $"PDF parse error: {ex.Message}. Try converting to JPG/PNG and re-attaching."
            };
        }
    }

    private async Task<OcrResult> RunTesseractAsync(string imagePath)
    {
        try
        {
            var tesseractPath = _settings.Get("tesseract_path") ?? TesseractExe;
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = tesseractPath,
                Arguments = $"\"{imagePath}\" stdout -l eng",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null)
            {
                return new OcrResult
                {
                    Success = false,
                    ErrorMessage = "Tesseract not found. Install it or set path in Settings, or use Groq Vision instead."
                };
            }
            var text = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return new OcrResult
            {
                Success = true,
                RawText = text,
                Confidence = 0.7m,
                // Heuristic: if Tesseract found a number, try to grab it as grand total
                GrandTotal = ExtractGrandTotalHeuristic(text)
            };
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Tesseract failed");
            return new OcrResult
            {
                Success = false,
                ErrorMessage = $"Tesseract error: {ex.Message}. Use Groq Vision or enter data manually."
            };
        }
    }

    public async Task<OcrResult> SmartParseAsync(string imagePath, OcrMode mode = OcrMode.Purchase)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return new OcrResult { Success = false, ErrorMessage = $"Image not found: {imagePath}" };
        }

        // Phase AV++: PDF text-layer short-circuit. Same logic as ExtractTextAsync.
        var ext = Path.GetExtension(imagePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            var pdfResult = await TryExtractPdfTextAsync(imagePath);
            if (pdfResult.Success)
            {
                _log.LogInformation("[OCR] PDF text layer extracted: {Chars} chars — running AI text extraction for structured fields (mode={Mode})",
                    pdfResult.RawText?.Length ?? 0, mode);
                // Phase AW+ fix: don't return early with raw text only — also run
                // AI extraction so the form's structured fields (SupplierName,
                // LineItems, GrandTotal, etc.) get populated. Old behavior was
                // to skip AI entirely for text-layer PDFs, which left the form
                // empty for AL-BARQ's own invoices (which always have a text layer).
                var aiResult = await ExtractStructuredFromTextAsync(pdfResult.RawText ?? "", mode);
                if (aiResult != null)
                {
                    aiResult.RawText = pdfResult.RawText;
                    aiResult.Confidence = pdfResult.Confidence;
                    aiResult.DetectedMode = pdfResult.DetectedMode ?? (mode == OcrMode.General ? OcrMode.Purchase : mode);
                    // If user picked General, let AI classify.
                    if (mode == OcrMode.General && aiResult.DetectedMode == null)
                        aiResult.DetectedMode = OcrMode.Purchase;   // safe default
                    return aiResult;
                }
                // AI failed — fall back to heuristic extraction from raw text.
                _log.LogWarning("[OCR] AI text extraction failed for PDF; applying heuristic grand-total + name parsing");
                ApplyTextHeuristics(pdfResult);
                return pdfResult;
            }
            if (pdfResult.ErrorMessage != null && pdfResult.ErrorMessage.Contains("no text layer", StringComparison.OrdinalIgnoreCase))
            {
                _log.LogInformation("[OCR] PDF has no text layer; falling through to render+OCR");
                // continue to OCR engine below
            }
            else
            {
                return pdfResult; // hard parse error
            }
        }

        // Phase T: provider-mode routing. Default = "auto" preserves the old
        // Groq-first / local-fallback behavior. Setting `ai_provider=local`
        // forces local ONNX only. Setting `ai_provider=groq` forces Groq
        // and fails fast if not configured.
        var provider = (_settings.Get("ai_provider") ?? AiProviderMode.Auto).ToLowerInvariant();

        // Phase AW+ OCR Fix: Try local PaddleOCR FIRST regardless of provider mode
        // (when the model is available). The old behavior skipped it in `auto`
        // mode and went straight to Groq, which meant a slow / failed Groq call
        // blocked OCR even though PaddleOCR could have extracted text offline
        // in 2-3 seconds. The user gets a usable result immediately, and we
        // only ask Groq to interpret the text for structured fields.
        if (provider != AiProviderMode.Groq && LocalFallback != null && LocalFallback.IsReady)
        {
            try
            {
                _log.LogInformation("[OCR] {Provider} → trying PaddleOCR first ({Bytes} bytes, mode={Mode})",
                    provider, new FileInfo(imagePath).Length, mode);
                var pageResult = await LocalFallback.RecognizeAsync(imagePath, mode == OcrMode.General ? Onnx.OcrLanguage.Auto : Onnx.OcrLanguage.English);
                _log.LogInformation("[OCR] PaddleOCR done: lines={Lines}, conf={Conf:F3}, chars={Chars}",
                    pageResult.LineCount, pageResult.AverageConfidence, pageResult.FullText.Length);

                // Build result from local OCR text
                var localResult = new OcrResult
                {
                    Success = pageResult.LineCount > 0 || !string.IsNullOrEmpty(pageResult.FullText),
                    RawText = pageResult.FullText,
                    Confidence = (decimal)pageResult.AverageConfidence,
                    DetectedMode = mode == OcrMode.General ? OcrMode.Purchase : mode,
                };
                // Phase AW+ OCR Fix: also try to extract structured fields from
                // the OCR'd text via Groq text-mode (much cheaper than vision).
                // If that fails, fall back to heuristics.
                if (!string.IsNullOrWhiteSpace(pageResult.FullText))
                {
                    var aiResult = await ExtractStructuredFromTextAsync(pageResult.FullText, mode);
                    if (aiResult != null)
                    {
                        aiResult.RawText = pageResult.FullText;
                        aiResult.Confidence = (decimal)pageResult.AverageConfidence;
                        aiResult.DetectedMode = localResult.DetectedMode;
                        return aiResult;
                    }
                    ApplyTextHeuristics(localResult);
                }
                return localResult;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "[OCR] PaddleOCR failed; falling through to Groq");
                // fall through to Groq below
            }
        }

        // Phase AP: log when LocalFallback is null but provider=local, so the
        // "no PaddleOCR model files are loaded" error below is explainable.
        if (provider == AiProviderMode.Local)
        {
            if (LocalFallback == null)
                _log.LogWarning("[OCR] ai_provider=local but LocalFallback is null — App.xaml.cs failed to wire PaddleOcrService");
            else if (!LocalFallback.IsReady)
                _log.LogWarning("[OCR] ai_provider=local but LocalFallback.IsReady=false (model files missing or failed to load)");
        }

        // Phase U: if user explicitly chose Local mode but local OCR isn't
        // ready, return an actionable error instead of silently falling
        // through to Groq (which would defeat the whole point of choosing
        // Local). Same promise as AgentService: Local = zero internet.
        if (provider == AiProviderMode.Local)
        {
            return new OcrResult
            {
                Success = false,
                ErrorMessage =
                    "OCR is set to Local mode, but no PaddleOCR model files are loaded.\n\n" +
                    "To enable offline OCR:\n" +
                    "  1. Download PaddleOCR ONNX weights + dictionary files " +
                    "(see Models/README.md in the app folder).\n" +
                    "  2. Drop them into the ./Models/ folder next to ALBARQ.exe.\n" +
                    "  3. Restart AL-BARQ.\n\n" +
                    "Or: switch AI provider to 'auto' or 'groq' in Settings → AI Configuration to use Groq Vision (needs API key + internet)."
            };
        }

        var apiKey = _settings.Get("groq_api_key");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new OcrResult
            {
                Success = false,
                ErrorMessage = "No Groq API key configured. Add it in Settings → AI Configuration, or set AI provider to Local."
            };
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(imagePath);
            var base64 = Convert.ToBase64String(bytes);
            var extForMime = Path.GetExtension(imagePath).TrimStart('.').ToLowerInvariant();
            // Phase P: PDFs were silently failing because the fallback case sent
            // them as image/jpeg to Groq Vision. PDFs need application/pdf.
            // Groq's llama-4-scout vision model accepts PDFs as base64 over the
            // image_url field with the right MIME type.
            var mime = extForMime switch
            {
                "jpg" or "jpeg" => "image/jpeg",
                "png" => "image/png",
                "webp" => "image/webp",
                "gif" => "image/gif",
                "pdf" => "application/pdf",
                _ => "image/jpeg"
            };

            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");

            // Phase B6+: prompt varies by mode. The Sale prompt asks for the customer
            // (who we sold TO); the Purchase prompt asks for the supplier (who we bought
            // FROM); the General prompt asks for classification FIRST then extracts in
            // the matching shape.
            var (systemText, jsonSchema) = BuildPromptForMode(mode);

            var payload = new
            {
                model = GetVisionModel(),
                messages = new[]
                {
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = systemText + " " + jsonSchema + " Reply with JSON only, no markdown." },
                            new { type = "image_url", image_url = new { url = $"data:{mime};base64,{base64}" } }
                        }
                    }
                },
                max_tokens = 1024,
                temperature = 0.1
            };

            var resp = await http.PostAsJsonAsync("https://api.groq.com/openai/v1/chat/completions", payload);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                // Phase S: surface friendly messages instead of raw Groq JSON.
                // The user gets a clear explanation of WHY and WHAT to do.
                var status = (int)resp.StatusCode;
                string friendly;
                if (status == 429)
                {
                    friendly = "Groq daily/per-minute token limit hit. Free tier is 100k tokens/day or 12k/min. " +
                                "Wait ~30 min for the minute limit to reset, or upgrade to Dev Tier. " +
                                "Local OCR (PaddleOCR via ONNX) is available if you drop weights into ./Models/.";
                }
                else if (status == 401 || status == 403)
                {
                    friendly = "Groq API key invalid or revoked. Update it in Settings → AI Configuration.";
                }
                else
                {
                    friendly = $"Groq Vision error {status}: {body.Substring(0, Math.Min(200, body.Length))}";
                }
                return new OcrResult
                {
                    Success = false,
                    ErrorMessage = friendly
                };
            }
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var answerText = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            // Strip markdown fences if present
            answerText = answerText.Trim();
            if (answerText.StartsWith("```")) answerText = answerText.Substring(answerText.IndexOf('\n') + 1);
            if (answerText.EndsWith("```")) answerText = answerText.Substring(0, answerText.LastIndexOf("```"));
            answerText = answerText.Trim();

            using var parsed = System.Text.Json.JsonDocument.Parse(answerText);
            var root = parsed.RootElement;
            var result = ParseGroqJsonResponse(root, mode, answerText);
            return result;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Groq Vision OCR failed");
            return new OcrResult { Success = false, ErrorMessage = $"OCR error: {ex.Message}" };
        }
    }

    /// <summary>
    /// Parse a Groq (vision or text-mode) JSON response into an OcrResult.
    /// Shared between the standard SmartParseAsync and the vision-only
    /// SmartParseVisionAsync paths so they have identical extraction logic.
    /// </summary>
    private static OcrResult ParseGroqJsonResponse(System.Text.Json.JsonElement root, OcrMode mode, string rawText)
    {
        var result = new OcrResult
        {
            Success = true,
            RawText = rawText,
            Confidence = 0.85m
        };

        // General mode: classify first. Look for `"type":"sale"` or `"type":"purchase"`
        // in the LLM's response. If the LLM didn't include it, default to purchase.
        if (mode == OcrMode.General)
        {
            if (root.TryGetProperty("type", out var tEl) && tEl.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var t = (tEl.GetString() ?? "").Trim().ToLowerInvariant();
                result.DetectedMode = t.StartsWith("sale") ? OcrMode.Sale : OcrMode.Purchase;
            }
            else
            {
                // Heuristic fallback: if the response mentions customer (no supplier),
                // assume it's a sale. Otherwise default to purchase.
                bool hasSupplier = root.TryGetProperty("supplier_name", out var snEl) && !string.IsNullOrWhiteSpace(snEl.GetString());
                bool hasCustomer = root.TryGetProperty("customer_name", out var cnEl) && !string.IsNullOrWhiteSpace(cnEl.GetString());
                result.DetectedMode = (hasCustomer && !hasSupplier) ? OcrMode.Sale : OcrMode.Purchase;
            }
        }
        else
        {
            result.DetectedMode = mode;
        }

        // Extract fields based on detected mode.
        var extractMode = result.DetectedMode ?? mode;
        if (extractMode == OcrMode.Sale)
        {
            if (root.TryGetProperty("customer_name", out var cn)) result.CustomerName = cn.GetString();
            if (root.TryGetProperty("sale_invoice_number", out var sin)) result.SaleInvoiceNumber = sin.GetString();
            if (root.TryGetProperty("bill_number", out var bn)) result.BillNumber = bn.GetString();
            if (root.TryGetProperty("bill_date", out var bd) && DateTime.TryParse(bd.GetString(), out var dt)) result.BillDate = dt;
            if (root.TryGetProperty("grand_total", out var gt) && gt.ValueKind == System.Text.Json.JsonValueKind.Number) result.GrandTotal = gt.GetDecimal();
            // Phase AX+ extended fields: discount, payment, notes
            if (root.TryGetProperty("discount_amount", out var da) && da.ValueKind == System.Text.Json.JsonValueKind.Number) result.DiscountAmount = da.GetDecimal();
            if (root.TryGetProperty("discount_percent", out var dp) && dp.ValueKind == System.Text.Json.JsonValueKind.Number) result.DiscountPercent = dp.GetDecimal();
            if (root.TryGetProperty("payment_method", out var pm)) result.PaymentMethod = pm.GetString();
            if (root.TryGetProperty("amount_paid", out var ap) && ap.ValueKind == System.Text.Json.JsonValueKind.Number) result.AmountPaid = ap.GetDecimal();
            if (root.TryGetProperty("notes", out var nt)) result.Notes = nt.GetString();
            if (root.TryGetProperty("line_items", out var items) && items.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    result.LineItems.Add(new OcrLineItem
                    {
                        Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        Quantity = item.TryGetProperty("quantity", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.Number ? q.GetDecimal() : 0,
                        Unit = item.TryGetProperty("unit", out var u) ? u.GetString() ?? "pcs" : "pcs",
                        Rate = item.TryGetProperty("rate", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.Number ? r.GetDecimal() : 0,
                        Total = item.TryGetProperty("total", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.Number ? t.GetDecimal() : 0,
                        Confidence = 0.85m
                    });
                }
            }
        }
        else if (extractMode == OcrMode.Purchase)
        {
            if (root.TryGetProperty("supplier_name", out var sn)) result.SupplierName = sn.GetString();
            if (root.TryGetProperty("bill_number", out var bn)) result.BillNumber = bn.GetString();
            if (root.TryGetProperty("bill_date", out var bd) && DateTime.TryParse(bd.GetString(), out var dt)) result.BillDate = dt;
            if (root.TryGetProperty("grand_total", out var gt) && gt.ValueKind == System.Text.Json.JsonValueKind.Number) result.GrandTotal = gt.GetDecimal();
            // Phase AX+ extended fields: discount, payment, notes
            if (root.TryGetProperty("discount_amount", out var da) && da.ValueKind == System.Text.Json.JsonValueKind.Number) result.DiscountAmount = da.GetDecimal();
            if (root.TryGetProperty("discount_percent", out var dp) && dp.ValueKind == System.Text.Json.JsonValueKind.Number) result.DiscountPercent = dp.GetDecimal();
            if (root.TryGetProperty("payment_method", out var pm)) result.PaymentMethod = pm.GetString();
            if (root.TryGetProperty("amount_paid", out var ap) && ap.ValueKind == System.Text.Json.JsonValueKind.Number) result.AmountPaid = ap.GetDecimal();
            if (root.TryGetProperty("notes", out var nt)) result.Notes = nt.GetString();
            if (root.TryGetProperty("line_items", out var items) && items.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    result.LineItems.Add(new OcrLineItem
                    {
                        Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        Quantity = item.TryGetProperty("quantity", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.Number ? q.GetDecimal() : 0,
                        Unit = item.TryGetProperty("unit", out var u) ? u.GetString() ?? "pcs" : "pcs",
                        Rate = item.TryGetProperty("rate", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.Number ? r.GetDecimal() : 0,
                        Total = item.TryGetProperty("total", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.Number ? t.GetDecimal() : 0,
                        Confidence = 0.85m
                    });
                }
            }
        }
        else if (extractMode == OcrMode.Khata)
        {
            // Phase AW+ khata extraction. Party name + amount + date + reference.
            if (root.TryGetProperty("khata_party_name", out var pn)) result.KhataPartyName = pn.GetString();
            if (root.TryGetProperty("khata_party_type", out var pt)) result.KhataPartyType = pt.GetString();
            if (root.TryGetProperty("khata_amount", out var ka) && ka.ValueKind == System.Text.Json.JsonValueKind.Number) result.KhataAmount = ka.GetDecimal();
            if (root.TryGetProperty("khata_date", out var kd) && DateTime.TryParse(kd.GetString(), out var kdt)) result.BillDate = kdt;
            if (root.TryGetProperty("khata_reference", out var kr)) result.KhataReference = kr.GetString();
        }
        else if (extractMode == OcrMode.Stock)
        {
            // Phase AW+ stock intake. Just line items + date + optional note.
            // No supplier, no GST, no grand total. Phase AX+: also pull the
            // generic notes + payment fields (some delivery slips have them).
            if (root.TryGetProperty("stock_date", out var sd) && DateTime.TryParse(sd.GetString(), out var sdt)) result.BillDate = sdt;
            if (root.TryGetProperty("stock_note", out var sn)) result.Notes = sn.GetString();
            if (root.TryGetProperty("notes", out var sn2)) result.Notes = sn2.GetString();
            if (root.TryGetProperty("payment_method", out var spm)) result.PaymentMethod = spm.GetString();
            if (root.TryGetProperty("line_items", out var items) && items.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    // Stock items default rate to 0 — this is "received N units", not a priced invoice.
                    result.LineItems.Add(new OcrLineItem
                    {
                        Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        Quantity = item.TryGetProperty("quantity", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.Number ? q.GetDecimal() : 0,
                        Unit = item.TryGetProperty("unit", out var u) ? u.GetString() ?? "pcs" : "pcs",
                        Rate = 0m,
                        Total = 0m,
                        Confidence = 0.85m
                    });
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Phase AW+ vision-only escape hatch: skip the local PaddleOCR detour and
    /// send the IMAGE directly to Groq Vision. The PaddleOCR path tries to
    /// extract text first, then asks Groq (text-mode) to STRUCTURE that text.
    /// That works great for clean printed invoices but fails on messy
    /// handwritten Urdu parchi slips — the local OCR returns garbled tokens
    /// and the structuring LLM can't make sense of them. This method skips
    /// the local step entirely and lets the vision model look at the pixels.
    /// </summary>
    public async Task<OcrResult> SmartParseVisionAsync(string imagePath, OcrMode mode = OcrMode.Purchase)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return new OcrResult { Success = false, ErrorMessage = $"Image not found: {imagePath}" };

        var apiKey = _settings.Get("groq_api_key");
        if (string.IsNullOrWhiteSpace(apiKey))
            return new OcrResult
            {
                Success = false,
                ErrorMessage = "No Groq API key configured. Add it in Settings → AI Configuration, or set AI provider to Local."
            };

        try
        {
            _log.LogInformation("[OCR-Vision] Direct vision re-try: path={Path} mode={Mode}", imagePath, mode);
            var bytes = await File.ReadAllBytesAsync(imagePath);
            var base64 = Convert.ToBase64String(bytes);
            var extForMime = Path.GetExtension(imagePath).TrimStart('.').ToLowerInvariant();
            var mime = extForMime switch
            {
                "jpg" or "jpeg" => "image/jpeg",
                "png" => "image/png",
                "webp" => "image/webp",
                "gif" => "image/gif",
                "pdf" => "application/pdf",
                _ => "image/jpeg"
            };
            var (systemText, jsonSchema) = BuildPromptForMode(mode);
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
            var payload = new
            {
                model = GetVisionModel(),
                messages = new[]
                {
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = systemText + " " + jsonSchema + " Reply with JSON only, no markdown." },
                            new { type = "image_url", image_url = new { url = $"data:{mime};base64,{base64}" } }
                        }
                    }
                },
                temperature = 0.0,
                response_format = new { type = "json_object" }
            };
            var resp = await http.PostAsync("https://api.groq.com/openai/v1/chat/completions",
                new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(payload),
                    System.Text.Encoding.UTF8, "application/json"));
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                _log.LogError("[OCR-Vision] Groq {Status}: {Body}", resp.StatusCode, body.Substring(0, Math.Min(500, body.Length)));
                return new OcrResult { Success = false, ErrorMessage = $"Groq Vision error {resp.StatusCode}: {body.Substring(0, Math.Min(200, body.Length))}" };
            }
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            _log.LogInformation("[OCR-Vision] Got response, {Len} chars", content?.Length ?? 0);
            using var visDoc = System.Text.Json.JsonDocument.Parse(content ?? "{}");
            var result = ParseGroqJsonResponse(visDoc.RootElement, mode, content ?? "");
            _log.LogInformation("[OCR-Vision] Parsed: detected={Mode} supplier={Supplier} customer={Customer} lines={Lines} total={Total}",
                result.DetectedMode, result.SupplierName, result.CustomerName, result.LineItems.Count, result.GrandTotal);
            return result;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[OCR-Vision] Direct vision call failed");
            return new OcrResult { Success = false, ErrorMessage = $"Vision OCR error: {ex.Message}" };
        }
    }

    /// <summary>
    /// Phase AW+ blank-result helper: returns an empty OcrResult pre-populated
    /// with sensible defaults. Use this when OCR fails completely and the user
    /// wants to open the destination form empty and type everything by hand.
    /// </summary>
    public OcrResult CreateBlankResult(OcrMode mode = OcrMode.Purchase)
    {
        return new OcrResult
        {
            Success = true,
            DetectedMode = mode == OcrMode.General ? OcrMode.Purchase : mode,
            Confidence = 1.0m,
            LineItems = new List<OcrLineItem>()
        };
    }

    /// <summary>
    /// Build the (instruction, schema) pair for the requested mode. Phase B6+ supports
    /// General (classify + extract), Sale (customer/items), and Purchase (supplier/items).
    /// </summary>
    private static (string systemText, string schema) BuildPromptForMode(OcrMode mode)
    {
        // Phase AW+ stronger-prompt: previous version said "If a field is not
        // visible, use null" and the LLM was returning null/empty for line items
        // on handwritten Urdu parchi slips. The shop owner needs *something* to
        // land in the form even when OCR is partial — they can correct mistakes
        // but cannot start from a blank form. New rules: convert Urdu-Indic
        // numerals, demand line items even if uncertain, prefer partial over empty.
        var numeralsHint = "Numerals may be Western (0-9) or Urdu-Indic (۰۱۲۳۴۵۶۷۸۹ / ٠١٢٣٤٥٦٧٨٩). " +
                           "Convert ALL numerals to Western (0-9) in your JSON output. " +
                           "Item quantities and totals are usually at the right side of each row; " +
                           "the grand total is the last big number on the slip. ";
        return mode switch
        {
            OcrMode.General => (
                "You are an OCR + extraction engine for a Pakistani ceramics/sanitary wholesale shop. " +
                "The image may be a printed invoice OR a handwritten parchi / ledger page in Urdu / Roman Urdu, OR a mix. " +
                "Handwritten Urdu is the MOST COMMON case — read it carefully even if confidence is low. " +
                "First decide: SALE invoice (we sold to the customer on the slip) or PURCHASE bill (we bought from the supplier). " +
                "Reply with `\"type\":\"sale\"` or `\"type\":\"purchase\"` plus the matching fields. " +
                "If the image is a customer ledger showing amounts owed/received, treat as SALE. " +
                "If the image is a supplier ledger showing amounts we owe, treat as PURCHASE. " +
                "If unsure, default to PURCHASE. " +
                "CRITICAL: even if you can only read part of the slip, return whatever you CAN read — partial data is better than empty fields. " +
                "The shop owner can correct mistakes; they cannot start from blank. " +
                numeralsHint +
                "Sale invoices: customer_name, sale_invoice_number, bill_date, grand_total, line_items. " +
                "Purchase invoices: supplier_name, bill_number, bill_date, grand_total, line_items. " +
                "Item names may be Urdu script OR transliterated Roman Urdu — preserve them as written. " +
                "If a field is genuinely not visible (not just unclear), use null or 0 — do not invent values.",
                "{\"type\":\"sale|purchase\",\"customer_name\":\"\",\"supplier_name\":\"\",\"sale_invoice_number\":\"\"," +
                "\"bill_number\":\"\",\"bill_date\":\"YYYY-MM-DD\",\"grand_total\":0.0," +
                "\"line_items\":[{\"name\":\"\",\"quantity\":0,\"unit\":\"pcs\",\"rate\":0.0,\"total\":0.0}]}"
            ),
            OcrMode.Sale => (
                "You are an OCR + extraction engine for a Pakistani ceramics/sanitary wholesale shop. " +
                "Extract from this SALE invoice (we sold goods to the customer shown on it). " +
                "The image may be printed OR handwritten, in English, Urdu, or Roman Urdu. Handwritten Urdu parchi slips are the most common case. " +
                "CRITICAL: even if you can only read part of the slip, return whatever you CAN read — partial data is better than empty fields. " +
                "The shop owner will correct mistakes in the review screen; they cannot start from blank. " +
                numeralsHint +
                "Phase AX+ Sale fields to extract: " +
                "  • customer_name (Urdu or transliterated, preserve as written) " +
                "  • sale_invoice_number (printed on the slip) " +
                "  • bill_date in YYYY-MM-DD format (convert Urdu-Indic numerals) " +
                "  • grand_total (the TOTAL the customer owes / paid) " +
                "  • line_items: each {name, quantity, unit, rate, total} " +
                "  • discount_amount: any number written after 'discount', 'less', 'کمی', 'رعایت' " +
                "  • discount_percent: any % written after 'disc%', '%' " +
                "  • payment_method: 'cash', 'bank', 'cheque', 'jazzcash', 'easypaisa', 'card', etc. " +
                "  • amount_paid: any amount written as 'paid', 'received', 'ادا', 'وصول' " +
                "  • notes: anything else on the slip that's relevant (delivery notes, balance, remarks) " +
                "Reply as JSON. If a field is genuinely not visible (not just unclear), use null or 0. " +
                "Preserve item names as written (Urdu script or transliterated).",
                "{\"customer_name\":\"\",\"sale_invoice_number\":\"\",\"bill_date\":\"YYYY-MM-DD\"," +
                "\"grand_total\":0.0,\"discount_amount\":0.0,\"discount_percent\":0.0," +
                "\"payment_method\":\"\",\"amount_paid\":0.0,\"notes\":\"\"," +
                "\"line_items\":[{\"name\":\"\",\"quantity\":0,\"unit\":\"pcs\",\"rate\":0.0,\"total\":0.0}]}"
            ),
            OcrMode.Purchase => (
                "You are an OCR + extraction engine for a Pakistani ceramics/sanitary wholesale shop. " +
                "Extract from this PURCHASE bill (we bought goods from the supplier shown on it). " +
                "The image may be printed OR handwritten, in English, Urdu, or Roman Urdu. Handwritten Urdu parchi slips are the most common case. " +
                "CRITICAL: even if you can only read part of the slip, return whatever you CAN read — partial data is better than empty fields. " +
                "The shop owner will correct mistakes in the review screen; they cannot start from blank. " +
                numeralsHint +
                "Phase AX+ Purchase fields to extract: " +
                "  • supplier_name (Urdu or transliterated, preserve as written) " +
                "  • bill_number (printed bill/invoice number) " +
                "  • bill_date in YYYY-MM-DD format (convert Urdu-Indic numerals) " +
                "  • grand_total (the TOTAL we owe the supplier) " +
                "  • line_items: each {name, quantity, unit, rate, total} " +
                "  • discount_amount: any number written after 'discount', 'less', 'کمی' " +
                "  • discount_percent: any % written " +
                "  • payment_method: 'cash', 'bank', 'cheque', 'credit', etc. " +
                "  • amount_paid: any amount written as 'paid', 'ادا', already paid at the time of bill " +
                "  • balance_due: any amount written as 'balance', 'due', 'باقی' " +
                "  • notes: anything else (delivery terms, remarks, vehicle #, etc.) " +
                "Reply as JSON. If a field is genuinely not visible (not just unclear), use null or 0. " +
                "Preserve item names as written (Urdu script or transliterated).",
                "{\"supplier_name\":\"\",\"bill_number\":\"\",\"bill_date\":\"YYYY-MM-DD\"," +
                "\"grand_total\":0.0,\"discount_amount\":0.0,\"discount_percent\":0.0," +
                "\"payment_method\":\"\",\"amount_paid\":0.0,\"balance_due\":0.0,\"notes\":\"\"," +
                "\"line_items\":[{\"name\":\"\",\"quantity\":0,\"unit\":\"pcs\",\"rate\":0.0,\"total\":0.0}]}"
            ),
            // Phase AW+ Khata mode: a payment receipt. The slip is usually a one-line
            // handwritten note ("محمد احمد نے 5000 روپے ادا کیے" = Muhammad Ahmad paid
            // Rs 5,000). Extract the party name, amount, date, and any reference
            // (cheque no, "balance clearance", etc). party_type is "customer" if
            // they're paying us (money coming in) or "supplier" if we're paying them.
            OcrMode.Khata => (
                "You are an OCR + extraction engine for a Pakistani ceramics/sanitary shop's handwritten KHATA (payment) receipt. " +
                "The image is a short handwritten slip in Urdu or Roman Urdu recording a single payment — usually just a name, amount, and date. " +
                "There are NO line items and NO GST on a khata slip. " +
                "Extract the PARTY NAME (the person or business the slip is about, written in Urdu script or transliterated Roman Urdu), the AMOUNT in rupees (convert Urdu-Indic numerals ۰۱۲۳۴۵۶۷۸۹ to Western 0-9), the DATE if shown, and any reference/notes (cheque number, \"balance cleared\", etc). " +
                "Also decide the party_type: " +
                "  - \"customer\" if the slip records a customer paying US money we received (a receipt we give them) " +
                "  - \"supplier\" if the slip records US paying a supplier (a payment voucher) " +
                "  - null if the slip is ambiguous and the user should decide " +
                "Even if you can only read the amount and not the name, return what you CAN read. " +
                "The shop owner can correct mistakes in the review screen; they cannot start from blank. " +
                "Reply as JSON. If a field is genuinely not visible (not just unclear), use null or 0.",
                "{\"khata_party_name\":\"\",\"khata_party_type\":\"customer|supplier\",\"khata_amount\":0.0," +
                "\"khata_date\":\"YYYY-MM-DD\",\"khata_reference\":\"\"}"
            ),
            // Phase AW+ Stock mode: an informal stock-intake slip. The shop owner
            // gets a delivery without a proper invoice — just a handwritten note
            // listing items received + quantities. No supplier bill, no GST, no
            // payment terms. Extract the line items + date.
            OcrMode.Stock => (
                "You are an OCR + extraction engine for a Pakistani ceramics/sanitary shop's handwritten STOCK INTAKE slip. " +
                "The image is a handwritten note (Urdu or Roman Urdu) listing items received — item names + quantities. " +
                "There is NO supplier bill, NO GST, NO grand total — just items and quantities. " +
                "Extract each line item with its name (preserve Urdu or transliterated Roman Urdu), quantity, and unit (default \"pcs\"). " +
                "If a date is written at the top, extract it. Convert Urdu-Indic numerals (۰۱۲۳۴۵۶۷۸۹) to Western (0-9). " +
                "Even partial data is better than empty — return whatever you can read. " +
                "The shop owner can correct mistakes in the review screen. " +
                "Reply as JSON. If a field is genuinely not visible, use null or 0.",
                "{\"stock_date\":\"YYYY-MM-DD\",\"stock_note\":\"\"," +
                "\"line_items\":[{\"name\":\"\",\"quantity\":0,\"unit\":\"pcs\",\"rate\":0.0,\"total\":0.0}]}"
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    private static decimal? ExtractGrandTotalHeuristic(string text)
    {
        // Look for "Total: 1234.56" or "Grand Total" lines
        var lines = text.Split('\n');
        foreach (var line in lines)
        {
            var l = line.ToLowerInvariant();
            if (l.Contains("grand total") || l.Contains("total:") || l.Contains("net amount") || l.Contains("amount payable"))
            {
                var sb = new System.Text.StringBuilder();
                foreach (var c in line)
                    sb.Append(char.IsDigit(c) || c == '.' ? c : ' ');
                var tokens = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                decimal max = 0;
                foreach (var t in tokens)
                    if (decimal.TryParse(t, out var v) && v > max) max = v;
                if (max > 0) return max;
            }
        }
        return null;
    }

    // ====================================================================
    // Phase AW+ OCR fix: text-layer PDFs need structured extraction too
    // ====================================================================

    /// <summary>
    /// Phase AW+ fix: when a PDF (or any image) already has OCR'd text, send it to
    /// Groq (text-only, no image) to extract structured invoice fields. The old
    /// code returned early with just raw text and left the form fields empty
    /// for AL-BARQ's own generated invoices (which always have a text layer).
    /// </summary>
    private async Task<OcrResult?> ExtractStructuredFromTextAsync(string rawText, OcrMode mode)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            _log.LogWarning("[OCR] ExtractStructuredFromText: empty raw text, skipping AI extraction");
            return null;
        }

        // Phase AW+ Urdu OCR fix: detect Urdu-script input and translate the
        // common-label words to English BEFORE sending to Groq. Proper nouns
        // (محمد احمد, علی ٹریڈرز, etc.) stay in Urdu because we don't have a
        // transliteration dictionary, but the user's structured form will at
        // least show the labels in English (Supplier / Customer / Total etc.)
        var preprocessedText = rawText;
        var isUrdu = UrduInvoiceTerms.IsUrdu(rawText);
        if (isUrdu)
        {
            _log.LogInformation("[OCR] Urdu-script detected in invoice text — translating common terms to English for structured extraction");
            preprocessedText = UrduInvoiceTerms.TranslateLine(rawText);
        }

        var apiKey = _settings.Get("groq_api_key");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _log.LogWarning("[OCR] ExtractStructuredFromText: no Groq API key, skipping AI extraction (will use heuristic fallback)");
            // Phase AW+ Urdu OCR fix: if no Groq, build a heuristic result from the
            // Urdu→English-translated text so the form isn't empty. The user still
            // gets Supplier/Customer/Total filled in (labels in English, names in Urdu).
            if (isUrdu)
            {
                var heuristic = BuildUrduHeuristicResult(preprocessedText, mode);
                return heuristic;
            }
            return null;
        }

        try
        {
            // Use llama-3.3-70b-versatile for text-only extraction (faster + cheaper than vision).
            // Truncate text to keep prompt under 8k tokens — invoices are usually <500 lines.
            var truncated = preprocessedText.Length > 12000 ? preprocessedText.Substring(0, 12000) : preprocessedText;
            var (systemText, jsonSchema) = BuildPromptForMode(mode);

            // Phase AW+ Urdu OCR fix: add a stronger prompt prefix when input is
            // Urdu, telling the LLM to translate any remaining Urdu words to
            // English in the extracted JSON values.
            string urduHint = "";
            if (isUrdu)
            {
                urduHint = " The invoice text contains Urdu (Arabic script). Translate ALL field values " +
                            "(supplier_name, customer_name, line item names) from Urdu to ENGLISH roman-script " +
                            "(e.g., محمد احمد → 'Muhammad Ahmed', علی ٹریڈرز → 'Ali Traders'). " +
                            "Proper nouns may be transliterated; use your knowledge of common Urdu names and " +
                            "Pakistani business names. Use latin-script digits (0-9, not Urdu digits). ";
            }

            var payload = new
            {
                model = "llama-3.3-70b-versatile",
                messages = new[]
                {
                    new
                    {
                        role = "system",
                        content = "You are an invoice parser. Extract structured fields from the invoice text. " +
                                  "Reply with JSON only, no markdown, no commentary." + urduHint
                    },
                    new
                    {
                        role = "user",
                        content = systemText + " " + jsonSchema + "\n\n--- INVOICE TEXT ---\n" + truncated +
                                  "\n\n--- END INVOICE ---\nReply with JSON only."
                    }
                },
                max_tokens = 1024,
                temperature = 0.1
            };

            _log.LogInformation("[OCR] Text extraction Groq call: mode={Mode} chars={Chars}", mode, truncated.Length);
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
            var resp = await http.PostAsJsonAsync("https://api.groq.com/openai/v1/chat/completions", payload);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("[OCR] Text extraction Groq failed: {Status} {Body}", (int)resp.StatusCode,
                    body.Substring(0, Math.Min(300, body.Length)));
                return null;
            }
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var answerText = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            answerText = answerText.Trim();
            if (answerText.StartsWith("```")) answerText = answerText.Substring(answerText.IndexOf('\n') + 1);
            if (answerText.EndsWith("```")) answerText = answerText.Substring(0, answerText.LastIndexOf("```"));
            answerText = answerText.Trim();

            var result = new OcrResult { Success = true, Confidence = 0.85m, RawText = answerText };

            using var parsed = System.Text.Json.JsonDocument.Parse(answerText);
            var root = parsed.RootElement;

            // Mode classification (general mode = classify first)
            if (mode == OcrMode.General)
            {
                if (root.TryGetProperty("type", out var tEl) && tEl.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var t = (tEl.GetString() ?? "").Trim().ToLowerInvariant();
                    result.DetectedMode = t.StartsWith("sale") ? OcrMode.Sale : OcrMode.Purchase;
                }
                else
                {
                    bool hasSupplier = root.TryGetProperty("supplier_name", out var snEl) && !string.IsNullOrWhiteSpace(snEl.GetString());
                    bool hasCustomer = root.TryGetProperty("customer_name", out var cnEl) && !string.IsNullOrWhiteSpace(cnEl.GetString());
                    if (hasCustomer && !hasSupplier) result.DetectedMode = OcrMode.Sale;
                    else result.DetectedMode = OcrMode.Purchase;
                }
            }
            else
            {
                result.DetectedMode = mode;
            }

            // Field extraction (works for either Sale or Purchase — same JSON shape)
            if (root.TryGetProperty("supplier_name", out var supEl)) result.SupplierName = supEl.GetString();
            if (root.TryGetProperty("customer_name", out var custEl)) result.CustomerName = custEl.GetString();
            if (root.TryGetProperty("bill_number", out var bnEl)) result.BillNumber = bnEl.GetString();
            if (root.TryGetProperty("bill_date", out var bdEl) && DateTime.TryParse(bdEl.GetString(), out var dt)) result.BillDate = dt;
            if (root.TryGetProperty("grand_total", out var gtEl) && gtEl.ValueKind == System.Text.Json.JsonValueKind.Number)
                result.GrandTotal = gtEl.GetDecimal();

            // Line items
            if (root.TryGetProperty("line_items", out var liEl) && liEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in liEl.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    decimal qty = item.TryGetProperty("quantity", out var qEl) && qEl.ValueKind == System.Text.Json.JsonValueKind.Number ? qEl.GetDecimal() : 0m;
                    string unit = item.TryGetProperty("unit", out var uEl) ? uEl.GetString() ?? "pcs" : "pcs";
                    decimal rate = item.TryGetProperty("rate", out var rEl) && rEl.ValueKind == System.Text.Json.JsonValueKind.Number ? rEl.GetDecimal() : 0m;
                    decimal total = item.TryGetProperty("total", out var tEl) && tEl.ValueKind == System.Text.Json.JsonValueKind.Number ? tEl.GetDecimal() : 0m;
                    if (!string.IsNullOrWhiteSpace(name))
                        result.LineItems.Add(new OcrLineItem { Name = name, Quantity = qty, Unit = unit, Rate = rate, Total = total });
                }
            }

            _log.LogInformation("[OCR] Text extraction success: detected={Mode} supplier={Supplier} customer={Customer} lines={Lines} total={Total}",
                result.DetectedMode, result.SupplierName, result.CustomerName, result.LineItems.Count, result.GrandTotal);
            return result;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[OCR] ExtractStructuredFromText threw");
            return null;
        }
    }

    /// <summary>
    /// Phase AW+ fallback: when Groq is unavailable or text extraction fails for a PDF,
    /// apply regex heuristics to the raw text so the form isn't completely empty.
    /// Pulls GrandTotal + supplier/customer names from common invoice patterns.
    /// </summary>
    private static OcrResult BuildUrduHeuristicResult(string translatedText, OcrMode mode)
    {
        // Phase AW+ Urdu OCR fix: build a structured OcrResult from Urdu-translated
        // text using simple regex + line-position heuristics. Used when Groq is
        // unavailable. Labels are already in English (from UrduInvoiceTerms);
        // names stay in original Urdu where they weren't translated.
        var result = new OcrResult
        {
            Success = true,
            Confidence = 0.6m,
            DetectedMode = mode == OcrMode.General ? OcrMode.Purchase : mode,
            RawText = translatedText,
        };
        ApplyTextHeuristics(result);

        // Phase AW+ Urdu OCR fix: also translate common Urdu field LABELS in the
        // result so the form headers show English (e.g., "گاہک" → "Customer").
        // Names (proper nouns) stay as-is — we don't transliterate without Groq.
        result.SupplierName = TranslateUrduLabel(result.SupplierName);
        result.CustomerName = TranslateUrduLabel(result.CustomerName);
        return result;
    }

    /// <summary>
    /// Phase AW+ Urdu OCR fix: pull a leading Urdu label out of a line (e.g.,
    /// "گاہک محمد احمد" → "Customer محمد احمد"). Already-translated lines
    /// pass through unchanged.
    /// </summary>
    private static string TranslateUrduLabel(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return line ?? "";
        return UrduInvoiceTerms.TranslateLine(line);
    }

    private static void ApplyTextHeuristics(OcrResult result)
    {
        if (string.IsNullOrWhiteSpace(result.RawText)) return;

        // Grand total via the existing heuristic
        var gt = ExtractGrandTotalHeuristic(result.RawText);
        if (gt.HasValue) result.GrandTotal = gt.Value;

        // Look for a "Bill To" or "Customer:" line — grab the first non-empty line that follows
        var lines = result.RawText.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var low = l.ToLowerInvariant();
            if (low.StartsWith("bill to") || low.StartsWith("customer:") || low.StartsWith("sold to:"))
            {
                // The name is usually on the NEXT non-empty line, or the rest of THIS line.
                var name = l.Substring(l.IndexOf(':') + 1).Trim();
                if (string.IsNullOrWhiteSpace(name) && i + 1 < lines.Count)
                    name = lines[i + 1];
                if (!string.IsNullOrWhiteSpace(name) && name.Length < 80)
                    result.CustomerName = name;
                break;
            }
            if (low.StartsWith("supplier:") || low.StartsWith("from:") || low.StartsWith("vendor:"))
            {
                var name = l.Substring(l.IndexOf(':') + 1).Trim();
                if (string.IsNullOrWhiteSpace(name) && i + 1 < lines.Count)
                    name = lines[i + 1];
                if (!string.IsNullOrWhiteSpace(name) && name.Length < 80)
                    result.SupplierName = name;
                break;
            }
        }
    }
}
