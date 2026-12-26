using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class SettingsRepository : ISettingsRepository
{
    private readonly DbContext _db;
    /// <summary>Keys whose values must be DPAPI-encrypted at rest (NFR-SEC-002).</summary>
    public static readonly HashSet<string> SecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "groq_api_key",
        "ocr_api_key",
        "fbr_api_key"
    };
    private const string EncryptedPrefix = "dpapi:";

    public SettingsRepository(DbContext db) => _db = db;

    public string? Get(string key)
    {
        using var conn = _db.OpenConnection();
        var raw = conn.QueryFirstOrDefault<string?>(
            "SELECT value FROM settings WHERE key = @k", new { k = key });
        if (raw == null) return null;
        if (SecretKeys.Contains(key) && raw.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
            return DpapiProtect.Unprotect(raw.Substring(EncryptedPrefix.Length));
        return raw;
    }

    public void Set(string key, string value)
    {
        // Always encrypt secret keys on write. Store with prefix so the schema is unchanged.
        var toStore = value;
        if (SecretKeys.Contains(key) && !string.IsNullOrEmpty(value) && !value.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
            toStore = EncryptedPrefix + DpapiProtect.Protect(value);
        using var conn = _db.OpenConnection();
        conn.Execute(@"
            INSERT INTO settings (key, value, updated_at)
            VALUES (@k, @v, datetime('now'))
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = datetime('now')",
            new { k = key, v = toStore });
    }

    public IEnumerable<Setting> GetAll()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Setting>("SELECT * FROM settings");
    }
}

/// <summary>
/// NFR-SEC-002: Windows DPAPI — encrypt secrets tied to the current Windows user / machine.
/// No key management: DPAPI uses the user's Windows credentials as the encryption scope.
/// "CurrentUser" scope: only the same user account on the same machine can decrypt.
/// "LocalMachine" scope: any user on the same machine can decrypt (used as fallback if user scope fails).
/// </summary>
public static class DpapiProtect
{
    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var enc = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(enc);
        }
        catch
        {
            // If CurrentUser scope is unavailable (e.g. headless test under SYSTEM),
            // fall back to LocalMachine scope so the test suite can still read keys.
            var enc = ProtectedData.Protect(bytes, null, DataProtectionScope.LocalMachine);
            return Convert.ToBase64String(enc);
        }
    }

    public static string Unprotect(string base64Cipher)
    {
        if (string.IsNullOrEmpty(base64Cipher)) return "";
        var bytes = Convert.FromBase64String(base64Cipher);
        try
        {
            var dec = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(dec);
        }
        catch
        {
            var dec = ProtectedData.Unprotect(bytes, null, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(dec);
        }
    }
}

public class AuditLogRepository : IAuditLogRepository
{
    private readonly DbContext _db;
    public AuditLogRepository(DbContext db) => _db = db;

    public void Log(AuditLogEntry entry, System.Data.IDbConnection? externalConn = null, System.Data.IDbTransaction? externalTx = null)
    {
        var sql = @"
            INSERT INTO audit_log (timestamp, table_name, record_id, action, old_values_json, new_values_json, user_context)
            VALUES (@Timestamp, @TableName, @RecordId, @Action, @OldValuesJson, @NewValuesJson, @UserContext)";
        var param = new
        {
            entry.Timestamp,
            entry.TableName,
            entry.RecordId,
            entry.Action,
            entry.OldValuesJson,
            entry.NewValuesJson,
            entry.UserContext
        };
        if (externalConn != null)
        {
            externalConn.Execute(sql, param, externalTx);
            return;
        }
        using var conn = _db.OpenConnection();
        conn.Execute(sql, param);
    }

    public IEnumerable<AuditLogEntry> GetRecent(int take = 100)
    {
        using var conn = _db.OpenConnection();
        return conn.Query<AuditLogEntry>(
            "SELECT * FROM audit_log ORDER BY timestamp DESC LIMIT @take", new { take });
    }
}

public class DashboardRepository : IDashboardRepository
{
    private readonly DbContext _db;
    public DashboardRepository(DbContext db) => _db = db;

    public DashboardSummary GetTodaySummary()
    {
        using var conn = _db.OpenConnection();
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var yesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd");

        var todaySales = conn.ExecuteScalar<decimal?>(
            "SELECT COALESCE(SUM(total), 0) FROM sales WHERE date(sale_date) = @d AND status_id = 1", new { d = today }) ?? 0;
        var yesterdaySales = conn.ExecuteScalar<decimal?>(
            "SELECT COALESCE(SUM(total), 0) FROM sales WHERE date(sale_date) = @d AND status_id = 1", new { d = yesterday }) ?? 0;
        var totalReceivable = conn.ExecuteScalar<decimal?>(@"
            SELECT COALESCE(SUM(balance_due), 0) FROM sales WHERE status_id = 1 AND customer_id IS NOT NULL") ?? 0;
        var overdue = conn.ExecuteScalar<decimal?>(@"
            SELECT COALESCE(SUM(balance_due), 0)
            FROM sales s
            WHERE s.status_id = 1
              AND s.customer_id IS NOT NULL
              AND s.balance_due > 0
              AND julianday('now') - julianday(COALESCE((SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = s.customer_id), s.sale_date)) >
                  COALESCE((SELECT CAST(value AS INTEGER) FROM settings WHERE key = 'overdue_days_threshold'), 30)") ?? 0;
        var lowStock = conn.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM items WHERE is_active = 1 AND stock_qty_a <= reorder_level");
        var todaySalesCount = conn.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM sales WHERE date(sale_date) = @d AND status_id = 1", new { d = today });
        var todayPurchases = conn.ExecuteScalar<decimal?>(
            "SELECT COALESCE(SUM(grand_total), 0) FROM purchases WHERE date(purchase_date) = @d AND status_id = 1", new { d = today }) ?? 0;
        var todayExpenses = conn.ExecuteScalar<decimal?>(
            "SELECT COALESCE(SUM(amount), 0) FROM expenses WHERE date(expense_date) = @d", new { d = today }) ?? 0;

        // Q8: today profit uses SNAPSHOTTED cost from sale_items (never restated)
        var todayProfit = conn.ExecuteScalar<decimal?>(
            "SELECT COALESCE(SUM(line_profit), 0) FROM sale_items si JOIN sales s ON s.id = si.sale_id WHERE date(s.sale_date) = @d AND s.status_id = 1", new { d = today }) ?? 0;

        return new DashboardSummary
        {
            TodaySales = todaySales,
            YesterdaySales = yesterdaySales,
            TotalKhataReceivable = totalReceivable,
            OverdueAmount = overdue,
            CashInHand = todaySales - todayExpenses,  // simplified
            BankBalance = 0,
            LowStockItemCount = lowStock,
            TodaySalesCount = todaySalesCount,
            TodayPurchases = todayPurchases,
            TodayExpenses = todayExpenses,
            TodayProfit = todayProfit
        };
    }

    public IEnumerable<SalesTrendPoint> Get30DaySalesTrend()
    {
        using var conn = _db.OpenConnection();
        var from = DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd");
        var sql = @"
            SELECT date(sale_date) AS Date, business_unit_id AS BusinessUnitId, SUM(total) AS Amount
            FROM sales
            WHERE date(sale_date) >= @from AND status_id = 1
            GROUP BY date(sale_date), business_unit_id
            ORDER BY date(sale_date)";
        return conn.Query<SalesTrendPoint>(sql, new { from });
    }

    public IEnumerable<TopCustomerBalance> GetTopCustomers(int top = 5)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT s.customer_id AS CustomerId, c.name AS CustomerName, SUM(s.balance_due) AS Balance, 0 AS StatusId
            FROM sales s
            JOIN customers c ON c.id = s.customer_id
            WHERE s.status_id = 1 AND s.balance_due > 0
            GROUP BY s.customer_id, c.name
            ORDER BY Balance DESC
            LIMIT @top";
        return conn.Query<TopCustomerBalance>(sql, new { top });
    }

    public IEnumerable<ExpenseBreakdown> GetExpenseBreakdown(DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT category_id AS CategoryId,
                   CASE category_id
                       WHEN 1 THEN 'Mazdoori'
                       WHEN 2 THEN 'Parali'
                       WHEN 3 THEN 'Transport'
                       WHEN 4 THEN 'Damaged Goods'
                       WHEN 5 THEN 'Rent'
                       WHEN 6 THEN 'Utilities'
                       WHEN 7 THEN 'Salaries'
                       ELSE 'Other'
                   END AS CategoryName,
                   SUM(amount) AS TotalAmount
             FROM expenses
             WHERE date(expense_date) BETWEEN @from AND @to
             GROUP BY category_id
             ORDER BY TotalAmount DESC";
        return conn.Query<ExpenseBreakdown>(sql, new { from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") });
    }

    // ============ Additional report queries (Q1 reports module) ============

    /// <summary>Daily summary for a single day — sales, purchases, expenses, profit, top customer.</summary>
    public DailySummaryReport GetDailySummary(DateTime date)
    {
        using var conn = _db.OpenConnection();
        var d = date.ToString("yyyy-MM-dd");
        return new DailySummaryReport
        {
            Date = date,
            TotalSales = conn.ExecuteScalar<decimal?>("SELECT COALESCE(SUM(total), 0) FROM sales WHERE date(sale_date) = @d AND status_id = 1", new { d }) ?? 0,
            SaleCount = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM sales WHERE date(sale_date) = @d AND status_id = 1", new { d }),
            TotalPurchases = conn.ExecuteScalar<decimal?>("SELECT COALESCE(SUM(grand_total), 0) FROM purchases WHERE date(purchase_date) = @d AND status_id = 1", new { d }) ?? 0,
            TotalExpenses = conn.ExecuteScalar<decimal?>("SELECT COALESCE(SUM(amount), 0) FROM expenses WHERE date(expense_date) = @d", new { d }) ?? 0,
            TotalProfit = conn.ExecuteScalar<decimal?>(
                "SELECT COALESCE(SUM(line_profit), 0) FROM sale_items si JOIN sales s ON s.id = si.sale_id WHERE date(s.sale_date) = @d AND s.status_id = 1", new { d }) ?? 0,
            TopCustomer = conn.QueryFirstOrDefault<string>(@"
                SELECT c.name FROM sales s JOIN customers c ON c.id = s.customer_id
                WHERE date(s.sale_date) = @d AND s.status_id = 1 AND s.customer_id IS NOT NULL
                GROUP BY c.name ORDER BY SUM(s.total) DESC LIMIT 1", new { d }) ?? "(none)"
        };
    }

    /// <summary>Stock valuation — total stock at cost and at sale price, by category and grade.</summary>
    public IEnumerable<StockValuationRow> GetStockValuation()
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT
                i.id AS ItemId, i.sku AS SKU, i.name AS Name, c.name AS Category, i.color AS Color,
                i.stock_qty_a AS StockQtyA, i.weighted_cost_a AS CostA, i.sale_rate_a AS SaleRateA,
                (i.stock_qty_a * i.weighted_cost_a) AS ValueAtCostA, (i.stock_qty_a * i.sale_rate_a) AS ValueAtSaleA,
                i.stock_qty_b AS StockQtyB, i.weighted_cost_b AS CostB, i.sale_rate_b AS SaleRateB,
                (i.stock_qty_b * i.weighted_cost_b) AS ValueAtCostB, (i.stock_qty_b * i.sale_rate_b) AS ValueAtSaleB
            FROM items i
            LEFT JOIN categories c ON c.id = i.category_id
            WHERE i.is_active = 1 AND (i.stock_qty_a > 0 OR i.stock_qty_b > 0)
            ORDER BY c.name, i.name";
        return conn.Query<StockValuationRow>(sql);
    }

    /// <summary>Profit per item — uses snapshotted cost (Q8) on sale_items. Returns item + cumulative profit.</summary>
    public IEnumerable<ProfitPerItemRow> GetProfitPerItem(DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT
                si.item_id AS ItemId, i.sku AS SKU, i.name AS Name, c.name AS Category,
                SUM(si.quantity) AS TotalQtySold,
                SUM(si.line_total) AS TotalRevenue,
                SUM(si.line_total - si.line_profit) AS TotalCost,
                SUM(si.line_profit) AS TotalProfit,
                CASE WHEN SUM(si.line_total) > 0
                     THEN (SUM(si.line_profit) * 100.0 / SUM(si.line_total))
                     ELSE 0 END AS MarginPercent
            FROM sale_items si
            JOIN sales s ON s.id = si.sale_id
            JOIN items i ON i.id = si.item_id
            LEFT JOIN categories c ON c.id = i.category_id
            WHERE date(s.sale_date) BETWEEN @from AND @to AND s.status_id = 1
            GROUP BY si.item_id, i.sku, i.name, c.name
            ORDER BY TotalProfit DESC";
        return conn.Query<ProfitPerItemRow>(sql, new { from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") });
    }

    /// <summary>Weekly P&L — sales, expenses, profit per day for the last 7 days.</summary>
    public IEnumerable<DailySummaryReport> GetWeeklyPnl(DateTime weekStart)
    {
        var result = new List<DailySummaryReport>();
        for (int i = 0; i < 7; i++)
        {
            result.Add(GetDailySummary(weekStart.AddDays(i)));
        }
        return result;
    }

    /// <summary>Monthly P&L — single aggregated DailySummaryReport for the whole month.
    /// Sums sales/purchases/expenses/profit across every day in [monthStart, monthEnd].</summary>
    public DailySummaryReport GetMonthlySummary(DateTime monthStart)
    {
        var from = new DateTime(monthStart.Year, monthStart.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        var agg = new DailySummaryReport
        {
            Date = from,
            TopCustomer = ""
        };
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var day = GetDailySummary(d);
            agg.TotalSales += day.TotalSales;
            agg.SaleCount += day.SaleCount;
            agg.TotalPurchases += day.TotalPurchases;
            agg.TotalExpenses += day.TotalExpenses;
            agg.TotalProfit += day.TotalProfit;
        }
        return agg;
    }
}

// DTOs moved to ALBARQ.Core.Models.DashboardDtos (DailySummaryReport, StockValuationRow, ProfitPerItemRow).
