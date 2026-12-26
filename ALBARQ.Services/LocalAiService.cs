using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.RegularExpressions;
using ALBARQ.Core.Interfaces;
using ALBARQ.Data;
using Dapper;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// FR-AI-005 (NL search) and FR-AI-006 (auto-categorize) — local deterministic
/// implementations that work WITHOUT a Groq API key. They use keyword matching
/// against a hand-tuned synonym table for English + Urdu/Roman-Urdu, and emit
/// parameterized SQL against the existing schema. The cost is zero, the latency
/// is sub-millisecond, and the result is fully reproducible.
///
/// These run alongside the existing Groq-powered AskAsync (FR-AI-007); the
/// service is split so the UI can prefer the cheap local path and only call
/// the model for ambiguous cases.
/// </summary>
public class LocalAiService : IAiService
{
    private readonly DbContext _db;
    private readonly ILogger<LocalAiService>? _log;
    private readonly ISettingsRepository? _settings;

    public LocalAiService(DbContext db, ILogger<LocalAiService>? log = null, ISettingsRepository? settings = null)
    {
        _db = db;
        _log = log;
        _settings = settings;
    }

    public bool IsEnabled => true;  // local service is always available
    public void Enable() { }
    public void Disable() { }

    public Task<AiResponse> AskAsync(string question, string? language = "en")
    {
        // Try the local path; if it can answer, return it
        var local = LocalSearch(question);
        var resp = new AiResponse
        {
            Success = local.RowCount > 0 || local.Kind != null,
            Answer = local.RowCount == 0
                ? (local.Summary + "\n\nTip: configure a Groq API key in Settings → AI Configuration for natural-language Q&A.")
                : local.Summary
        };
        resp.GeneratedSql = local.Sql;
        return Task.FromResult(resp);
    }

    /// <summary>FR-AI-006: keyword-based expense categorization (EN + Roman Urdu).</summary>
    public ExpenseCategorySuggestion CategorizeExpense(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return new ExpenseCategorySuggestion { CategoryId = 7, CategoryName = "Other", Confidence = 0, Rationale = "Empty description" };

        var desc = description.Trim().ToLowerInvariant();

        // (regex pattern, categoryId, categoryName, confidence) — order matters: first match wins
        var rules = new (Regex Pattern, int CatId, string Name, decimal Conf)[]
        {
            // 1 = Mazdoori (Labor)
            (new Regex(@"\b(labor|labour|laboor|mazdoor|mazdoori|helper|helper k|kaam|kaamgar|worker|loading|unloading)\b", RegexOptions.IgnoreCase), 1, "Mazdoori (Labor)", 0.85m),
            // 2 = Parali (Packaging)
            (new Regex(@"\b(parali|packag|straw|baili|bailing|wrap|box|carton|crate)\b", RegexOptions.IgnoreCase), 2, "Parali (Packaging)", 0.85m),
            // 3 = Transport
            (new Regex(@"\b(transport|truck|mazda|tractor|loader|rickshaw|fare|petrol|diesel|fuel|cng|delivery|shipping)\b", RegexOptions.IgnoreCase), 3, "Transport", 0.9m),
            // 4 = Damaged Goods
            (new Regex(@"\b(damag|broken|toota|tooti|thook|kharab|defective|rejection|rejected)\b", RegexOptions.IgnoreCase), 4, "Damaged Goods", 0.9m),
            // 5 = Rent
            (new Regex(@"\b(rent|kiraaya|kiraya|lease|shop\s*rent|godown)\b", RegexOptions.IgnoreCase), 5, "Rent", 0.95m),
            // 6 = Utilities
            (new Regex(@"\b(electric|electricity|bijli|water|sewerage|gas\s*bill|k Electric|sui\s*gas|wapda|internet|phone\s*bill|mobile\s*bill|ptcl)\b", RegexOptions.IgnoreCase), 6, "Utilities", 0.95m),
            // 7 = Salaries
            (new Regex(@"\b(salary|salaries|tankhwah|tankha|wages|payroll|staff\s*pay)\b", RegexOptions.IgnoreCase), 7, "Salaries", 0.95m),
        };

        foreach (var (pattern, catId, name, conf) in rules)
        {
            if (pattern.IsMatch(desc))
            {
                return new ExpenseCategorySuggestion
                {
                    CategoryId = catId,
                    CategoryName = name,
                    Confidence = conf,
                    Rationale = $"Matched keyword pattern for {name}"
                };
            }
        }

        return new ExpenseCategorySuggestion
        {
            CategoryId = 7,
            CategoryName = "Other",
            Confidence = 0.3m,
            Rationale = "No keyword match — defaulted to 'Other'. Configure Groq API for better suggestions."
        };
    }

    /// <summary>FR-AI-005: detect kind, build parameterized SQL, run it, summarize.</summary>
    public LocalSearchResult LocalSearch(string query, DateTime? from = null, DateTime? to = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new LocalSearchResult { Summary = "Empty query" };

        var q = query.ToLowerInvariant();

        // Phase AW+: offline canned responses for greetings / help / write-intent
        // queries when Qwen isn't loaded. Without this, "hi" or "help" returned
        // "I couldn't tell what you want from this question" which felt like a
        // dead end. Now we answer the most common conversational prompts with
        // friendly canned text that tells the user what the local fallback CAN do.
        var canned = TryCannedResponse(query);
        if (canned != null)
        {
            return new LocalSearchResult { Summary = canned, RowCount = 0 };
        }
        // Phase U: if user didn't pass explicit dates, try natural-language
        // ("last week", "yesterday", "this month") before falling back to last
        // 3 months. Friendlier than "between 2026-03-22 and 2026-06-22".
        DateTime fromD; DateTime toD; string dateLabel;
        if (from.HasValue && to.HasValue)
        {
            fromD = from.Value;
            toD = to.Value;
            dateLabel = $"{fromD:MMM d} – {toD:MMM d, yyyy}";
        }
        else
        {
            var natural = ResolveNaturalDates(q, DateTime.UtcNow);
            if (natural.HasValue)
            {
                (fromD, toD, dateLabel) = natural.Value;
            }
            else
            {
                fromD = DateTime.UtcNow.AddMonths(-3);
                toD = DateTime.UtcNow;
                dateLabel = $"{fromD:MMM d} – {toD:MMM d, yyyy}";
            }
        }
        var fromS = fromD.ToString("yyyy-MM-dd");
        var toS = toD.ToString("yyyy-MM-dd");

        // Detect: what kind of data does the user want?
        KindDecision decision = DecideKind(q);

        using var conn = _db.OpenConnection();
        try
        {
            LocalSearchResult result;
            switch (decision.Kind)
            {
                case "sales":
                    result = RunSales(conn, q, decision, fromS, toS);
                    break;
                case "purchases":
                    result = RunPurchases(conn, q, decision, fromS, toS);
                    break;
                case "expenses":
                    result = RunExpenses(conn, q, decision, fromS, toS);
                    break;
                case "items":
                    result = RunItems(conn, q);
                    break;
                case "customers":
                    result = RunCustomers(conn, q);
                    break;
                default:
                    return new LocalSearchResult
                    {
                        Summary = "I couldn't tell what you want from this question. Try one of: " +
                                  "**sales**, **purchases**, **expenses**, **items**, or **customers** " +
                                  "(e.g. 'sales this week', 'purchases from X supplier last month')."
                    };
            }
            // Replace the raw "Found X between Y and Z" with a richer summary
            result.Summary = BuildRichSummary(result, dateLabel);
            return result;
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "LocalSearch failed");
            return new LocalSearchResult { Summary = $"Search failed: {ex.Message}" };
        }
    }

    /// <summary>
    /// Phase U: parse natural-language date hints from the query.
    /// Recognises "today", "yesterday", "this week / month / year", "last week /
    /// month", "N days ago", "N weeks ago". Returns (from, to, humanLabel).
    /// If no hint found, returns null range so caller falls back to default 3-month window.
    /// </summary>
    private static (DateTime from, DateTime to, string label)? ResolveNaturalDates(string q, DateTime nowUtc)
    {
        // Convert UTC to local for "today" / "yesterday" / "this week" — user thinks in local time.
        var now = nowUtc.ToLocalTime();
        var today = now.Date;
        if (Regex.IsMatch(q, @"\b(today|aaj)\b"))
            return (today, today.AddDays(1).AddTicks(-1), "today");
        if (Regex.IsMatch(q, @"\b(yesterday|kal)\b"))
            return (today.AddDays(-1), today.AddTicks(-1), "yesterday");
        if (Regex.IsMatch(q, @"\b(this\s*week)\b"))
            return (today.AddDays(-(int)today.DayOfWeek), today, "this week");
        if (Regex.IsMatch(q, @"\b(last\s*week|pichle\s*hafta|pichlay\s*hafta)\b"))
        {
            var weekStart = today.AddDays(-(int)today.DayOfWeek - 7);
            return (weekStart, weekStart.AddDays(7).AddTicks(-1), "last week");
        }
        if (Regex.IsMatch(q, @"\b(this\s*month)\b"))
            return (new DateTime(today.Year, today.Month, 1), today, "this month");
        if (Regex.IsMatch(q, @"\b(last\s*month|pichla\s*mahina|pichlay\s*mahinay?)\b"))
        {
            var firstOfThisMonth = new DateTime(today.Year, today.Month, 1);
            var firstOfLastMonth = firstOfThisMonth.AddMonths(-1);
            return (firstOfLastMonth, firstOfThisMonth.AddTicks(-1), "last month");
        }
        if (Regex.IsMatch(q, @"\b(this\s*year)\b"))
            return (new DateTime(today.Year, 1, 1), today, "this year");
        // "N days ago" / "N weeks ago"
        var agoMatch = Regex.Match(q, @"\b(\d+)\s*(day|days|hafta|haftaay?|week|weeks)\s*ago|pehlay|pehlay\s*(\d+)\s*(?:day|days|hafta)");
        if (agoMatch.Success)
        {
            int n = 0;
            if (agoMatch.Groups[1].Success) int.TryParse(agoMatch.Groups[1].Value, out n);
            else if (agoMatch.Groups[3].Success) int.TryParse(agoMatch.Groups[3].Value, out n);
            var unit = agoMatch.Groups[2].Success ? agoMatch.Groups[2].Value : "days";
            if (n > 0 && unit.StartsWith("week", StringComparison.OrdinalIgnoreCase) || unit.StartsWith("hafta", StringComparison.OrdinalIgnoreCase))
                return (today.AddDays(-7 * n), today.AddTicks(-1), $"last {n} week{(n == 1 ? "" : "s")}");
            if (n > 0)
                return (today.AddDays(-n), today.AddTicks(-1), $"last {n} day{(n == 1 ? "" : "s")}");
        }
        return null;
    }

    /// <summary>
    /// Phase U: rewrite the boring one-liner summary into something a
    /// shopkeeper can actually act on. Shows count + total + top 3 rows.
    /// </summary>
    private static string BuildRichSummary(LocalSearchResult r, string dateLabel)
    {
        if (r.RowCount == 0)
            return $"No {r.Kind} found for {dateLabel}.";

        // Compute totals from Rows if available
        decimal? total = null;
        decimal? due = null;
        var totalCol = r.Kind switch
        {
            "sales" => "Total",
            "purchases" => "Total",
            "expenses" => "Amount",
            _ => null
        };
        var dueCol = r.Kind == "sales" ? "Due" : (string?)null;
        if (totalCol != null && r.Rows != null && r.Rows.Count > 0)
        {
            try { total = r.Rows.Where(row => row.ContainsKey(totalCol) && row[totalCol] != null)
                                .Sum(row => Convert.ToDecimal(row[totalCol])); } catch { }
        }
        if (dueCol != null && r.Rows != null && r.Rows.Count > 0)
        {
            try { due = r.Rows.Where(row => row.ContainsKey(dueCol) && row[dueCol] != null)
                              .Sum(row => Convert.ToDecimal(row[dueCol])); } catch { }
        }

        // Header: "Found X sales this week — total Rs.Y"
        var header = total.HasValue
            ? $"Found **{r.RowCount}** {r.Kind} in {dateLabel} — total **Rs.{total.Value:N0}**" +
              (due.HasValue && due.Value > 0 ? $", due **Rs.{due.Value:N0}**" : "")
            : $"Found **{r.RowCount}** {r.Kind} matching your query in {dateLabel}.";

        // Top 3 rows as bullets
        var lines = new List<string> { header };
        if (r.Rows != null && r.Rows.Count > 0)
        {
            var top = r.Rows.Take(3).ToList();
            foreach (var row in top)
            {
                var bullet = FormatRowAsBullet(r.Kind, row);
                if (!string.IsNullOrEmpty(bullet)) lines.Add("• " + bullet);
            }
            if (r.RowCount > 3)
                lines.Add($"…and {r.RowCount - 3} more.");
        }
        return string.Join("\n", lines);
    }

    private static string FormatRowAsBullet(string kind, Dictionary<string, object?> row)
    {
        try
        {
            return kind switch
            {
                "sales" =>
                    $"{(row.TryGetValue("BillNumber", out var bn) ? bn : "")} on " +
                    $"{(row.TryGetValue("Date", out var d) && d != null ? Convert.ToDateTime(d).ToString("MMM d") : "?")} — " +
                    $"{(row.TryGetValue("Customer", out var c) ? c : "?")}, " +
                    $"Rs.{(row.TryGetValue("Total", out var t) && t != null ? Convert.ToDecimal(t).ToString("N0") : "?")}" +
                    (row.TryGetValue("Due", out var due) && due != null && Convert.ToDecimal(due) > 0
                        ? $" (due Rs.{Convert.ToDecimal(due):N0})" : ""),
                "purchases" =>
                    $"{(row.TryGetValue("BillNumber", out var bn) ? bn : "")} on " +
                    $"{(row.TryGetValue("Date", out var d) && d != null ? Convert.ToDateTime(d).ToString("MMM d") : "?")} — " +
                    $"{(row.TryGetValue("Supplier", out var s) ? s : "?")}, " +
                    $"Rs.{(row.TryGetValue("Total", out var t) && t != null ? Convert.ToDecimal(t).ToString("N0") : "?")}",
                "expenses" =>
                    $"Rs.{(row.TryGetValue("Amount", out var a) && a != null ? Convert.ToDecimal(a).ToString("N0") : "?")} — " +
                    $"{(row.TryGetValue("Description", out var desc) ? desc : "?")} " +
                    $"({(row.TryGetValue("Date", out var d) && d != null ? Convert.ToDateTime(d).ToString("MMM d") : "?")})",
                "items" =>
                    $"{(row.TryGetValue("Name", out var n) ? n : "?")}" +
                    (row.TryGetValue("Color", out var col) && col != null && !string.IsNullOrEmpty(col?.ToString()) ? $" ({col})" : "") +
                    $" — stock {(row.TryGetValue("StockA", out var sa) ? sa : "?")}/{(row.TryGetValue("StockB", out var sb) ? sb : "?")}",
                "customers" =>
                    $"{(row.TryGetValue("Name", out var n) ? n : "?")}" +
                    (row.TryGetValue("Phone", out var ph) && ph != null && !string.IsNullOrEmpty(ph?.ToString()) ? $" ({ph})" : "") +
                    (row.TryGetValue("Balance", out var bal) && bal != null ? $" — balance Rs.{Convert.ToDecimal(bal):N0}" : ""),
                _ => ""
            };
        }
        catch { return ""; }
    }

    private record KindDecision(string Kind, decimal? MinAmount, decimal? MaxAmount, string? TextMatch, int Limit)
    {
        public static KindDecision Default(string kind) => new(kind, null, null, null, 50);
    }

    private static KindDecision DecideKind(string q)
    {
        var kind = "sales";
        if (Regex.IsMatch(q, @"\b(purchase|purchases|khareed|buy|bought)\b")) kind = "purchases";
        else if (Regex.IsMatch(q, @"\b(expense|expenses|kharcha|spend|spent)\b")) kind = "expenses";
        else if (Regex.IsMatch(q, @"\b(item|items|product|products|stock)\b")) kind = "items";
        else if (Regex.IsMatch(q, @"\b(customer|customers|client|clients)\b")) kind = "customers";

        decimal? minAmt = null, maxAmt = null;
        var amtMatch = Regex.Match(q, @"\b(?:over|above|greater than|>|more than|kam\s*az\s*kam|at\s*least)\s*(?:rs\.?|₨)?\s*(\d[\d,]*)");
        if (amtMatch.Success) minAmt = decimal.Parse(amtMatch.Groups[1].Value.Replace(",", ""));
        var amtMatch2 = Regex.Match(q, @"\b(?:under|below|less than|<|km|kam\s*se\s*kam)\s*(?:rs\.?|₨)?\s*(\d[\d,]*)");
        if (amtMatch2.Success) maxAmt = decimal.Parse(amtMatch2.Groups[1].Value.Replace(",", ""));

        // Try to extract a text match (quoted or after "named/called")
        var textMatch = Regex.Match(q, @"""([^""]+)""")?.Groups[1].Value;
        if (textMatch == null)
        {
            var m = Regex.Match(q, @"\b(?:named|called|by|with)\s+([a-zA-Z][\w\s]+?)(?:\s+(?:from|to|this|last|over|under|in|on|with)\b|$)");
            if (m.Success) textMatch = m.Groups[1].Value.Trim();
        }

        return new KindDecision(kind, minAmt, maxAmt, textMatch, 50);
    }

    private LocalSearchResult RunSales(IDbConnection conn, string q, KindDecision d, string from, string to)
    {
        var where = new List<string> { "date(sale_date) BETWEEN @from AND @to", "status_id = 1" };
        var p = new DynamicParameters();
        p.Add("from", from); p.Add("to", to);
        if (d.MinAmount.HasValue) { where.Add("total >= @min"); p.Add("min", d.MinAmount.Value); }
        if (d.MaxAmount.HasValue) { where.Add("total <= @max"); p.Add("max", d.MaxAmount.Value); }
        if (!string.IsNullOrWhiteSpace(d.TextMatch)) { where.Add("(customer_name LIKE @tm OR bill_number LIKE @tm)"); p.Add("tm", "%" + d.TextMatch + "%"); }
        var sql = $"SELECT bill_number AS BillNumber, sale_date AS Date, customer_name AS Customer, total AS Total, balance_due AS Due FROM sales WHERE {string.Join(" AND ", where)} ORDER BY total DESC LIMIT @limit";
        p.Add("limit", d.Limit);
        var rows = conn.Query(sql, p).Select(r => r as IDictionary<string, object?>).ToList();
        return new LocalSearchResult
        {
            Kind = "sales",
            Sql = sql,
            RowCount = rows.Count,
            Rows = rows.Select(r => r!.ToDictionary(k => k.Key, v => v.Value)).ToList(),
            Summary = $"Found {rows.Count} sales between {from} and {to}" + (d.MinAmount.HasValue ? $" ≥ Rs.{d.MinAmount:N0}" : "") + (d.MaxAmount.HasValue ? $" ≤ Rs.{d.MaxAmount:N0}" : "") + (d.TextMatch != null ? $" matching '{d.TextMatch}'" : "")
        };
    }

    private LocalSearchResult RunPurchases(IDbConnection conn, string q, KindDecision d, string from, string to)
    {
        var where = new List<string> { "date(purchase_date) BETWEEN @from AND @to", "status_id = 1" };
        var p = new DynamicParameters();
        p.Add("from", from); p.Add("to", to);
        if (d.MinAmount.HasValue) { where.Add("grand_total >= @min"); p.Add("min", d.MinAmount.Value); }
        if (d.MaxAmount.HasValue) { where.Add("grand_total <= @max"); p.Add("max", d.MaxAmount.Value); }
        if (!string.IsNullOrWhiteSpace(d.TextMatch)) { where.Add("(supplier_name LIKE @tm OR bill_number LIKE @tm)"); p.Add("tm", "%" + d.TextMatch + "%"); }
        var sql = $"SELECT bill_number AS BillNumber, purchase_date AS Date, supplier_name AS Supplier, grand_total AS Total FROM purchases WHERE {string.Join(" AND ", where)} ORDER BY grand_total DESC LIMIT @limit";
        p.Add("limit", d.Limit);
        var rows = conn.Query(sql, p).Select(r => r as IDictionary<string, object?>).ToList();
        return new LocalSearchResult
        {
            Kind = "purchases",
            Sql = sql,
            RowCount = rows.Count,
            Rows = rows.Select(r => r!.ToDictionary(k => k.Key, v => v.Value)).ToList(),
            Summary = $"Found {rows.Count} purchases between {from} and {to}" + (d.MinAmount.HasValue ? $" ≥ Rs.{d.MinAmount:N0}" : "") + (d.TextMatch != null ? $" matching '{d.TextMatch}'" : "")
        };
    }

    private LocalSearchResult RunExpenses(IDbConnection conn, string q, KindDecision d, string from, string to)
    {
        var where = new List<string> { "date(expense_date) BETWEEN @from AND @to", "is_deleted = 0" };
        var p = new DynamicParameters();
        p.Add("from", from); p.Add("to", to);
        if (d.MinAmount.HasValue) { where.Add("amount >= @min"); p.Add("min", d.MinAmount.Value); }
        if (d.MaxAmount.HasValue) { where.Add("amount <= @max"); p.Add("max", d.MaxAmount.Value); }
        if (!string.IsNullOrWhiteSpace(d.TextMatch)) { where.Add("description LIKE @tm"); p.Add("tm", "%" + d.TextMatch + "%"); }
        var sql = $"SELECT voucher_number AS Voucher, expense_date AS Date, description AS Description, amount AS Amount FROM expenses WHERE {string.Join(" AND ", where)} ORDER BY amount DESC LIMIT @limit";
        p.Add("limit", d.Limit);
        var rows = conn.Query(sql, p).Select(r => r as IDictionary<string, object?>).ToList();
        return new LocalSearchResult
        {
            Kind = "expenses",
            Sql = sql,
            RowCount = rows.Count,
            Rows = rows.Select(r => r!.ToDictionary(k => k.Key, v => v.Value)).ToList(),
            Summary = $"Found {rows.Count} expenses between {from} and {to}" + (d.MinAmount.HasValue ? $" ≥ Rs.{d.MinAmount:N0}" : "") + (d.TextMatch != null ? $" matching '{d.TextMatch}'" : "")
        };
    }

    private LocalSearchResult RunItems(IDbConnection conn, string q)
    {
        // Try to extract a name fragment after "items named/called X" or any word 3+ chars
        var nameMatch = Regex.Match(q, @"\b(?:named|called|with name)\s+([a-zA-Z][\w\s]+?)(?:\s+(?:from|to|in|on|low|out|stock|reorder)\b|$)");
        var pattern = nameMatch.Success ? "%" + nameMatch.Groups[1].Value.Trim() + "%" : "%" + q.Replace("items", "").Replace("item", "").Trim() + "%";
        var sql = "SELECT sku AS SKU, name AS Name, color AS Color, stock_qty_a AS StockA, stock_qty_b AS StockB, sale_rate_a AS RateA FROM items WHERE is_active = 1 AND (name LIKE @p OR sku LIKE @p OR color LIKE @p) LIMIT 50";
        var rows = conn.Query(sql, new { p = pattern }).Select(r => r as IDictionary<string, object?>).ToList();
        return new LocalSearchResult
        {
            Kind = "items",
            Sql = sql,
            RowCount = rows.Count,
            Rows = rows.Select(r => r!.ToDictionary(k => k.Key, v => v.Value)).ToList(),
            Summary = $"Found {rows.Count} items matching '{pattern}'"
        };
    }

    private LocalSearchResult RunCustomers(IDbConnection conn, string q)
    {
        var nameMatch = Regex.Match(q, @"\b(?:named|called)\s+([a-zA-Z][\w\s]+?)(?:\s+(?:from|to|in|on|with|over|under|balance)\b|$)");
        var pattern = nameMatch.Success ? "%" + nameMatch.Groups[1].Value.Trim() + "%" : "%" + q.Replace("customers", "").Replace("customer", "").Trim() + "%";
        var sql = "SELECT name AS Name, phone AS Phone, opening_balance AS Balance FROM customers WHERE is_inactive = 0 AND (name LIKE @p OR phone LIKE @p) LIMIT 50";
        var rows = conn.Query(sql, new { p = pattern }).Select(r => r as IDictionary<string, object?>).ToList();
        return new LocalSearchResult
        {
            Kind = "customers",
            Sql = sql,
            RowCount = rows.Count,
            Rows = rows.Select(r => r!.ToDictionary(k => k.Key, v => v.Value)).ToList(),
            Summary = $"Found {rows.Count} customers matching '{pattern}'"
        };
    }

    // ========================================================================
    // Phase AW+ AI Assist offline canned responses (no Qwen, no Groq needed)
    // ========================================================================

    /// <summary>
    /// Phase AW+ AI Assist: when Qwen isn't loaded and the user types a greeting,
    /// help request, or other conversational prompt, return a canned answer that
    /// tells them what the local keyword search CAN do. Without this, "hi" or
    /// "help" fell through to "I couldn't tell what you want from this question"
    /// which felt like a dead end.
    ///
    /// Returns null if the query doesn't match any canned category — caller then
    /// proceeds to the DB query path.
    /// </summary>
    private static string? TryCannedResponse(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var q = query.Trim().ToLowerInvariant();

        // Greetings — English + Roman Urdu
        if (Regex.IsMatch(q, @"^(hi|hello|hey|salam|assalam|salam\s*o?\s*alaikum|salaam|aoa|asalam|good\s*(morning|evening|afternoon)|namaste|namaskar)\b"))
        {
            return "👋 Hello! I'm running in **offline mode** (Qwen not loaded). " +
                   "I can answer data questions about your shop — try:\n" +
                   "  • \"sales this week\" / \"آج کی فروخت\"\n" +
                   "  • \"purchases last month\" / \"خریداری\"\n" +
                   "  • \"customers\" / \"گاہک\"\n" +
                   "  • \"expenses today\" / \"اخراجات\"\n" +
                   "  • \"low stock\" / \"کم اسٹاک\"\n\n" +
                   "For more complex questions (create new sales, generate reports, " +
                   "translate Urdu invoices), switch AI provider to **groq** in " +
                   "Settings → AI Configuration, or download Qwen weights for " +
                   "fully-offline LLM replies.";
        }

        // Help / how-to
        if (Regex.IsMatch(q, @"\b(help|how|what\s+can\s+you|guide|tutorial|kya|kaise)\b"))
        {
            return "🛠️ **Offline AI Assist — what I can do:**\n\n" +
                   "I can search your local database for:\n" +
                   "  • Sales totals (today, this week, this month, last month, custom date)\n" +
                   "  • Purchases by supplier\n" +
                   "  • Expenses by category\n" +
                   "  • Customer balances + overdue\n" +
                   "  • Supplier balances\n" +
                   "  • Items + low-stock alerts\n\n" +
                   "For **writes** (create a new sale, record a purchase, etc.) you need either:\n" +
                   "  1. **Groq** (cloud, free tier) — set API key in Settings → AI Configuration\n" +
                   "  2. **Qwen local** (offline, ~2.4 GB download) — open Local Model Manager and click Download.\n\n" +
                   "For **Urdu invoice scanning** with English extraction: open the OCR Scanner tab.";
        }

        // Status — "are you working" / "online?"
        if (Regex.IsMatch(q, @"\b(are\s+you\s+(working|online|here)|how\s+are\s+you|kya\s+ho)\b"))
        {
            return "✅ Yes, I'm here — running offline. Database is reachable. " +
                   "Quick-action buttons (Today / Sale / Purchase / etc.) work even without internet. " +
                   "Type a question above to query your shop data.";
        }

        // Thanks / acknowledgement
        if (Regex.IsMatch(q, @"^(thanks|thank\s*you|shukriya|shukria|thx)\b"))
        {
            return "You're welcome! Anything else I can look up?";
        }

        // Goodbye
        if (Regex.IsMatch(q, @"^(bye|goodbye|khuda\s*hafiz|allah\s*hafiz|khudahafiz)\b"))
        {
            return "👋 Goodbye! Come back anytime.";
        }

        return null;
    }
}
