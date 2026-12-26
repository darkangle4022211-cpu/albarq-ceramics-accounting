using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ALBARQ.Services;

/// <summary>
/// Phase AW+ OCR Fix: Urdu/Arabic → English dictionary for common invoice terms.
/// Used as an OFFLINE heuristic fallback when the user has scanned an Urdu-script
/// invoice and wants the structured fields shown in English (so the NewPurchase/NewSale
/// form can populate even when Groq cloud is unavailable).
///
/// The dictionary is intentionally small (a few hundred tokens) — just the words
/// that appear on Pakistani invoices/bills. For names (supplier name, customer
/// name) and product names we keep the original Urdu text as-is (the user reads
/// Urdu; proper nouns shouldn't be transliterated).
///
/// Script coverage: Arabic + Urdu. We don't distinguish Arabic from Urdu at this
/// layer — both use the same Perso-Arabic script. Translations work for both.
/// </summary>
public static class UrduInvoiceTerms
{
    // Phase labels
    private static readonly Dictionary<string, string> Map = new()
    {
        // === Document / section headings ===
        ["انوائس"] = "Invoice",
        ["بل"] = "Bill",
        ["رسید"] = "Receipt",
        ["خریداری"] = "Purchase",
        ["فروخت"] = "Sale",
        ["حساب"] = "Account",
        ["گاہک"] = "Customer",
        ["سپلائر"] = "Supplier",
        ["بیچنے والا"] = "Seller",
        ["خریدنے والا"] = "Buyer",
        ["پتہ"] = "Address",
        ["فون"] = "Phone",
        ["نمبر"] = "Number",
        ["نام"] = "Name",
        ["تاریخ"] = "Date",
        ["وقت"] = "Time",
        ["دکان"] = "Shop",
        ["شاپ"] = "Shop",
        ["کمپنی"] = "Company",
        ["فرم"] = "Firm",

        // === Money / quantity ===
        ["کل"] = "Total",
        ["کل رقم"] = "Grand Total",
        ["رقم"] = "Amount",
        ["قیمت"] = "Price",
        ["ریٹ"] = "Rate",
        ["فی عدد"] = "Per Piece",
        ["فی"] = "Per",
        ["تعداد"] = "Quantity",
        ["مقدار"] = "Quantity",
        ["رقم"] = "Amount",
        ["ادائیگی"] = "Payment",
        ["جمع"] = "Subtotal",
        ["کل ملا کر"] = "Total",
        ["بیلنس"] = "Balance",
        ["ٹوٹل"] = "Total",
        ["رعایت"] = "Discount",
        ["چھوٹ"] = "Discount",
        ["ٹیکس"] = "Tax",
        ["سیلز ٹیکس"] = "Sales Tax",
        ["جی ایس ٹی"] = "GST",
        ["وی اے ٹی"] = "VAT",
        ["کرایہ"] = "Shipping",
        ["مالیہ"] = "Amount",

        // === Units ===
        ["عدد"] = "Pcs",
        ["ٹکڑا"] = "Piece",
        ["سیٹ"] = "Set",
        ["ڈبہ"] = "Box",
        ["پیکٹ"] = "Packet",
        ["کلو"] = "Kg",
        ["گرام"] = "Gram",
        ["لیٹر"] = "Liter",
        ["میٹر"] = "Meter",
        ["فٹ"] = "Feet",
        ["فی مربع فٹ"] = "Per Sq Ft",

        // === Action verbs ===
        ["ادا کیا"] = "Paid",
        ["وصول"] = "Received",
        ["باقی"] = "Remaining",
        ["وصول شدہ"] = "Received",
        ["مستلم"] = "Received",
        ["واپسی"] = "Return",
        ["ریٹرن"] = "Return",

        // === Item categories (common ceramics / sanitary) ===
        ["ٹائل"] = "Tiles",
        ["ٹائلز"] = "Tiles",
        ["سرامک"] = "Ceramic",
        ["سیرامک"] = "Ceramic",
        ["کمود"] = "Commode",
        ["بیسن"] = "Basin",
        ["ٹب"] = "Tub",
        ["شاور"] = "Shower",
        ["پلومبنگ"] = "Plumbing",
        ["پائپ"] = "Pipe",
        ["ٹوٹی"] = "Tap",
        ["مرتبہ"] = "Grade",
        ["گریڈ"] = "Grade",
        ["سائز"] = "Size",
        ["رنگ"] = "Color",
        ["سفید"] = "White",
        ["ہلکا"] = "Light",
        ["گہرا"] = "Dark",

        // === Common Urdu quantity/number words ===
        ["ایک"] = "One",
        ["دو"] = "Two",
        ["تین"] = "Three",
        ["چار"] = "Four",
        ["پانچ"] = "Five",
        ["چھ"] = "Six",
        ["سات"] = "Seven",
        ["آٹھ"] = "Eight",
        ["نو"] = "Nine",
        ["دس"] = "Ten",
    };

    /// <summary>Detect whether the given text contains Urdu/Arabic script characters.
    /// Urdu uses the Arabic script block (U+0600–U+06FF) plus extended Arabic for
    /// Urdu-specific letters (U+0679–U+06FF, plus U+0688 etc.). We test for any
    /// codepoint in the Arabic block.</summary>
    public static bool IsUrdu(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var ch in text)
        {
            // Arabic block + Arabic Supplement + Arabic Extended-A
            if ((ch >= '\u0600' && ch <= '\u06FF') ||
                (ch >= '\u0750' && ch <= '\u077F') ||
                (ch >= '\u08A0' && ch <= '\u08FF') ||
                (ch >= '\uFB50' && ch <= '\uFDFF') ||
                (ch >= '\uFE70' && ch <= '\uFEFF'))
                return true;
        }
        return false;
    }

    /// <summary>Translate a single Urdu word/phrase to English. Returns the
    /// original word if no translation is found (so proper nouns stay as-is).</summary>
    public static string Translate(string urduWord)
    {
        if (string.IsNullOrWhiteSpace(urduWord)) return urduWord;
        // Strip whitespace for lookup; preserve in output
        var trimmed = urduWord.Trim();
        return Map.TryGetValue(trimmed, out var en) ? en : urduWord;
    }

    /// <summary>
    /// Phase AW+ OCR Fix: translate Urdu-script line items to English-mixed text.
    /// Translates every Urdu word in the line individually (preserves numbers,
    /// Latin characters, and proper nouns). "گاہک محمد احمد" → "Customer محمد احمد"
    /// (proper noun "محمد احمد" stays as-is).
    /// </summary>
    public static string TranslateLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return line ?? "";
        if (!IsUrdu(line)) return line;

        // Tokenize by Unicode word boundaries. We split on whitespace and common
        // punctuation while preserving the original separators in output.
        var tokens = line.Split(new[] { ' ', '\t', '\r', '\n' }, System.StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        foreach (var tok in tokens)
        {
            if (sb.Length > 0) sb.Append(' ');
            // Strip trailing punctuation for lookup, preserve it in output
            string prefix = "", suffix = "";
            string core = tok;
            while (core.Length > 0 && char.IsPunctuation(core[0])) { prefix += core[0]; core = core.Substring(1); }
            while (core.Length > 0 && char.IsPunctuation(core[core.Length - 1])) { suffix = core[core.Length - 1] + suffix; core = core.Substring(0, core.Length - 1); }
            sb.Append(prefix);
            sb.Append(Translate(core));
            sb.Append(suffix);
        }
        return sb.ToString();
    }

    /// <summary>Translate all Urdu-script fields in an OcrResult to English.
    /// Doesn't translate names (proper nouns like محمد احمد stay as-is; only the
    /// dictionary-known labels like "گاہک" get mapped).</summary>
    public static OcrResult TranslateResult(OcrResult r)
    {
        if (r == null) return r!;
        r.SupplierName = TranslateLine(r.SupplierName);
        r.CustomerName = TranslateLine(r.CustomerName);
        if (r.LineItems != null)
        {
            foreach (var li in r.LineItems)
            {
                li.Name = TranslateLine(li.Name);
                li.Unit = TranslateLine(li.Unit);
            }
        }
        return r;
    }
}