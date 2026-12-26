using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data;
using Dapper;

namespace ALBARQ.Services;

/// <summary>
/// FR-AI 001-004: Smart Insights — profit suggestions, demand forecast, anomaly detection,
/// customer insights. All deterministic (no API cost) so it runs locally and offline.
/// Optional IAiService can be used to narrate the findings in plain English.
/// </summary>
public interface IInsightsService
{
    List<ProfitSuggestion> GetProfitSuggestions(int lookbackDays = 30, int topN = 10);
    List<StockoutForecast> GetStockoutForecasts(int lookbackDays = 30, int warnWithinDays = 7);
    List<ExpenseAnomaly> GetExpenseAnomalies(int lookbackDays = 30, decimal spikeMultiple = 3m);
    List<CustomerInsight> GetCustomerInsights(int overdueDays = 30);
    InsightsSummary BuildSummary();
}

public class ProfitSuggestion
{
    public int ItemId { get; set; }
    public string ItemName { get; set; } = "";
    public decimal CurrentSaleRate { get; set; }
    public decimal CurrentCost { get; set; }
    public decimal CurrentMarginPercent { get; set; }
    public decimal SuggestedSaleRate { get; set; }
    public decimal SuggestedMarginPercent { get; set; }
    public decimal UnitsSoldInWindow { get; set; }
    public decimal EstimatedExtraProfitPerUnit { get; set; }
    public string Rationale { get; set; } = "";
}

public class StockoutForecast
{
    public int ItemId { get; set; }
    public string ItemName { get; set; } = "";
    public decimal CurrentStock { get; set; }
    public int Grade { get; set; }
    public decimal AvgDailySales { get; set; }
    public decimal DaysOfStockRemaining { get; set; }
    public string Urgency { get; set; } = "OK";   // OK | WATCH | CRITICAL
    public string Rationale { get; set; } = "";
}

public class ExpenseAnomaly
{
    public int ExpenseId { get; set; }
    public string Voucher { get; set; } = "";
    public DateTime Date { get; set; }
    public int CategoryId { get; set; }
    public string Description { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal CategoryAvg { get; set; }
    public decimal SpikeMultiple { get; set; }
    public string Rationale { get; set; } = "";
}

public class CustomerInsight
{
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public decimal CurrentBalance { get; set; }
    public DateTime? LastPaymentDate { get; set; }
    public int DaysSinceLastPayment { get; set; }
    public int StatusId { get; set; }
    public string Flag { get; set; } = "";   // OVERDUE | TOP | NEW_LOSS
    public string Rationale { get; set; } = "";
}

public class InsightsSummary
{
    public List<ProfitSuggestion> ProfitSuggestions { get; set; } = new();
    public List<StockoutForecast> Stockouts { get; set; } = new();
    public List<ExpenseAnomaly> Anomalies { get; set; } = new();
    public List<CustomerInsight> Customers { get; set; } = new();
    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
    public int TotalFindings => ProfitSuggestions.Count + Stockouts.Count + Anomalies.Count + Customers.Count;
}

public class InsightsService : IInsightsService
{
    private readonly DbContext _db;
    private readonly IDashboardRepository _dashboard;
    private readonly IItemRepository _items;

    public InsightsService(DbContext db, IDashboardRepository dashboard, IItemRepository items)
    {
        _db = db;
        _dashboard = dashboard;
        _items = items;
    }

    public List<ProfitSuggestion> GetProfitSuggestions(int lookbackDays = 30, int topN = 10)
    {
        var from = DateTime.UtcNow.AddDays(-lookbackDays);
        var to = DateTime.UtcNow;
        var profit = _dashboard.GetProfitPerItem(from, to).ToList();
        var itemsById = _items.GetAll().ToDictionary(i => i.Id);

        var suggestions = new List<ProfitSuggestion>();
        foreach (var row in profit)
        {
            if (!itemsById.TryGetValue(row.ItemId, out var item)) continue;
            var currentRate = item.SaleRateA;
            var currentCost = item.WeightedCostA;
            var currentMargin = currentRate > 0 ? ((currentRate - currentCost) / currentRate) * 100 : 0;

            // If margin < 20%, suggest raising to cost + 25% target margin
            if (currentMargin < 20m && currentRate > 0)
            {
                var suggested = Math.Round(currentCost / 0.75m, 0);  // 25% target margin
                var extra = suggested - currentRate;
                var extraTotal = extra * row.TotalQtySold;
                suggestions.Add(new ProfitSuggestion
                {
                    ItemId = item.Id,
                    ItemName = item.Name,
                    CurrentSaleRate = currentRate,
                    CurrentCost = currentCost,
                    CurrentMarginPercent = Math.Round(currentMargin, 1),
                    SuggestedSaleRate = suggested,
                    SuggestedMarginPercent = 25m,
                    UnitsSoldInWindow = row.TotalQtySold,
                    EstimatedExtraProfitPerUnit = extra,
                    Rationale = $"Current margin {currentMargin:N1}% is below 20%. Suggest Rs.{suggested:N0} (target 25% margin). " +
                              $"Sold {row.TotalQtySold} units in {lookbackDays}d — could earn Rs.{extraTotal:N0} extra."
                });
            }
            // If margin > 60%, suggest lowering to be more competitive (lose a little margin, gain volume)
            else if (currentMargin > 60m && currentRate > 0 && row.TotalQtySold > 0)
            {
                var suggested = Math.Round(currentCost / 0.55m, 0);  // 45% target margin
                var delta = currentRate - suggested;
                suggestions.Add(new ProfitSuggestion
                {
                    ItemId = item.Id,
                    ItemName = item.Name,
                    CurrentSaleRate = currentRate,
                    CurrentCost = currentCost,
                    CurrentMarginPercent = Math.Round(currentMargin, 1),
                    SuggestedSaleRate = suggested,
                    SuggestedMarginPercent = 45m,
                    UnitsSoldInWindow = row.TotalQtySold,
                    EstimatedExtraProfitPerUnit = -delta,
                    Rationale = $"Margin {currentMargin:N1}% is high — could drop to Rs.{suggested:N0} (45% margin) to be more competitive and grow volume."
                });
            }
        }
        return suggestions.OrderByDescending(s => s.EstimatedExtraProfitPerUnit * s.UnitsSoldInWindow).Take(topN).ToList();
    }

    public List<StockoutForecast> GetStockoutForecasts(int lookbackDays = 30, int warnWithinDays = 7)
    {
        var from = DateTime.UtcNow.AddDays(-lookbackDays);
        var to = DateTime.UtcNow;
        var items = _items.GetAll().ToList();
        var forecasts = new List<StockoutForecast>();

        using var conn = _db.OpenConnection();
        // Per item, sum quantity sold in window and per grade
        var salesByItemGrade = conn.Query<(int ItemId, int GradeId, decimal Qty)>(@"
            SELECT si.item_id AS ItemId, si.grade_id AS GradeId, SUM(si.quantity) AS Qty
            FROM sale_items si
            JOIN sales s ON s.id = si.sale_id
            WHERE date(s.sale_date) BETWEEN @from AND @to AND s.status_id = 1
            GROUP BY si.item_id, si.grade_id",
            new { from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") }).ToList();

        var qtyByItemGrade = salesByItemGrade
            .GroupBy(x => (x.ItemId, x.GradeId))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));

        foreach (var item in items)
        {
            for (int g = 1; g <= 2; g++)
            {
                var stock = g == 1 ? item.StockQtyA : item.StockQtyB;
                var key = (item.Id, g);
                if (!qtyByItemGrade.TryGetValue(key, out var totalSold) || totalSold <= 0) continue;
                if (stock <= 0) continue;

                var avgDaily = totalSold / lookbackDays;
                if (avgDaily <= 0) continue;
                var daysLeft = stock / avgDaily;
                string urgency = daysLeft < warnWithinDays ? "CRITICAL"
                              : daysLeft < warnWithinDays * 2 ? "WATCH"
                              : "OK";
                if (urgency == "OK") continue;   // only return warnings
                forecasts.Add(new StockoutForecast
                {
                    ItemId = item.Id,
                    ItemName = item.Name + (g == 2 ? " (B-grade)" : ""),
                    CurrentStock = stock,
                    Grade = g,
                    AvgDailySales = Math.Round(avgDaily, 2),
                    DaysOfStockRemaining = Math.Round(daysLeft, 1),
                    Urgency = urgency,
                    Rationale = $"Selling {avgDaily:N1}/day. Stock {stock} will run out in ~{daysLeft:N0}d. " +
                              (urgency == "CRITICAL" ? "ORDER NOW." : "Reorder within a week.")
                });
            }
        }
        return forecasts.OrderBy(f => f.DaysOfStockRemaining).ToList();
    }

    public List<ExpenseAnomaly> GetExpenseAnomalies(int lookbackDays = 30, decimal spikeMultiple = 3m)
    {
        var from = DateTime.UtcNow.AddDays(-lookbackDays);
        var to = DateTime.UtcNow;
        using var conn = _db.OpenConnection();
        var rows = conn.Query(@"
            SELECT id, voucher_number AS VoucherNumber, expense_date AS Date, category_id AS CategoryId,
                   description AS Description, amount AS Amount
            FROM expenses
            WHERE is_deleted = 0 AND date(expense_date) BETWEEN @from AND @to
            ORDER BY expense_date DESC",
            new { from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") }).ToList();

        // Compute per-category average
        var byCat = rows.GroupBy(r => (int)(long)r.CategoryId)
                        .ToDictionary(g => g.Key, g => g.Average(x => (decimal)(double)x.Amount));
        var anomalies = new List<ExpenseAnomaly>();
        foreach (var r in rows)
        {
            var catId = (int)(long)r.CategoryId;
            if (!byCat.TryGetValue(catId, out var avg) || avg <= 0) continue;
            var amt = (decimal)(double)r.Amount;
            var multiple = amt / avg;
            if (multiple >= spikeMultiple)
            {
                anomalies.Add(new ExpenseAnomaly
                {
                    ExpenseId = (int)(long)r.id,
                    Voucher = (string)r.VoucherNumber,
                    Date = DateTime.Parse((string)r.Date),
                    CategoryId = catId,
                    Description = (string)r.Description,
                    Amount = amt,
                    CategoryAvg = Math.Round(avg, 2),
                    SpikeMultiple = Math.Round(multiple, 1),
                    Rationale = $"{multiple:N1}x the {lookbackDays}-day category average (Rs.{avg:N0}). Verify receipt."
                });
            }
        }
        return anomalies.OrderByDescending(a => a.SpikeMultiple).ToList();
    }

    public List<CustomerInsight> GetCustomerInsights(int overdueDays = 30)
    {
        using var conn = _db.OpenConnection();
        var rows = conn.Query<(int Id, string Name, decimal Balance, string LastPay, int StatusId)>(@"
            SELECT c.id AS Id, c.name AS Name,
                   (c.opening_balance
                    + COALESCE((SELECT SUM(s.balance_due) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1), 0)
                    - COALESCE((SELECT SUM(p.amount) FROM customer_payments p WHERE p.customer_id = c.id), 0)
                    - COALESCE((SELECT SUM(bd.amount) FROM bad_debts bd WHERE bd.customer_id = c.id), 0)) AS Balance,
                   (SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = c.id) AS LastPay,
                   CASE
                       WHEN (c.opening_balance
                            + COALESCE((SELECT SUM(s.balance_due) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1), 0)
                            - COALESCE((SELECT SUM(p.amount) FROM customer_payments p WHERE p.customer_id = c.id), 0)
                            - COALESCE((SELECT SUM(bd.amount) FROM bad_debts bd WHERE bd.customer_id = c.id), 0)) = 0 THEN 0
                       WHEN CAST(julianday('now') - julianday((SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = c.id)) AS INTEGER) >
                            COALESCE((SELECT CAST(value AS INTEGER) FROM settings WHERE key = 'overdue_days_threshold'), 30) THEN 2
                       WHEN c.payment_cycle_id = 2 THEN 3
                       ELSE 1
                   END AS StatusId
            FROM customers c WHERE c.is_inactive = 0
            ORDER BY Balance DESC").ToList();

        var insights = new List<CustomerInsight>();
        foreach (var r in rows)
        {
            if (r.Balance <= 0) continue;
            int? daysSince = null;
            if (!string.IsNullOrEmpty(r.LastPay) && DateTime.TryParse(r.LastPay, out var lp))
                daysSince = (int)(DateTime.UtcNow - lp).TotalDays;
            string flag = "";
            if (daysSince.HasValue && daysSince.Value > overdueDays) flag = "OVERDUE";
            else if (r.Balance > 100000) flag = "TOP";   // >1L
            else flag = "WATCH";
            insights.Add(new CustomerInsight
            {
                CustomerId = r.Id,
                CustomerName = r.Name,
                CurrentBalance = r.Balance,
                LastPaymentDate = string.IsNullOrEmpty(r.LastPay) ? null : DateTime.Parse(r.LastPay),
                DaysSinceLastPayment = daysSince ?? -1,
                StatusId = r.StatusId,
                Flag = flag,
                Rationale = flag == "OVERDUE"
                    ? $"No payment in {daysSince}d. Follow up today."
                    : flag == "TOP"
                    ? $"Large balance Rs.{r.Balance:N0}. Consider a partial collection."
                    : "Watch list."
            });
        }
        return insights.Take(15).ToList();
    }

    public InsightsSummary BuildSummary()
    {
        return new InsightsSummary
        {
            ProfitSuggestions = GetProfitSuggestions(),
            Stockouts = GetStockoutForecasts(),
            Anomalies = GetExpenseAnomalies(),
            Customers = GetCustomerInsights()
        };
    }
}
