using System;
using System.Collections.Generic;

namespace ALBARQ.Core.Models;

/// <summary>
/// DTO for dashboard top-row cards.
/// </summary>
public class DashboardSummary
{
    public decimal TodaySales { get; set; }
    public decimal YesterdaySales { get; set; }
    public decimal TotalKhataReceivable { get; set; }
    public decimal OverdueAmount { get; set; }
    public decimal CashInHand { get; set; }
    public decimal BankBalance { get; set; }
    public int LowStockItemCount { get; set; }
    public int TodaySalesCount { get; set; }
    public decimal TodayPurchases { get; set; }
    public decimal TodayExpenses { get; set; }
    public decimal TodayProfit { get; set; }
}

/// <summary>
/// DTO for sales trend chart (30-day series, separated by business unit).
/// </summary>
public class SalesTrendPoint
{
    public DateTime Date { get; set; }
    public int BusinessUnitId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// DTO for top customers by balance.
/// </summary>
public class TopCustomerBalance
{
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public decimal Balance { get; set; }
    public int StatusId { get; set; }
}

/// <summary>
/// DTO for expense breakdown pie chart.
/// </summary>
public class ExpenseBreakdown
{
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
}

/// <summary>FR-EXP-006: single data-point on the daily expense trend line.</summary>
public class ExpenseDailyTotal
{
    public DateTime Day { get; set; }
    public decimal TotalAmount { get; set; }
}

/// <summary>
/// P&L line item (for monthly P&L report).
/// </summary>
public class ProfitAndLossLine
{
    public string Category { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public bool IsHeader { get; set; } = false;
    public bool IsTotal { get; set; } = false;
}

/// <summary>
/// DTO for Friday recovery list. Q11: customer.payment_cycle = Friday AND balance > 0.
/// </summary>
public class FridayRecoveryItem
{
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public decimal Balance { get; set; }
    public DateTime? LastPaymentDate { get; set; }
    public int DaysSinceLastPayment { get; set; }
}

/// <summary>
/// DTO for A/R aging report.
/// </summary>
public class AgingBucket
{
    public string Bucket { get; set; } = string.Empty;     // "Current", "1-30", "31-60", "61-90", "90+"
    public int CustomerCount { get; set; }
    public decimal TotalAmount { get; set; }
}

/// <summary>
/// DTO for customer ledger statement (printed/PDF).
/// Phase BI Plus v15: now carries the per-row item breakdown so the
/// CustomerDetailView can show "what the customer bought on this date"
/// when a Sale-type row is selected. Items is lazily populated by
/// CustomerRepository.GetLedger for Sale entries; empty for Opening /
/// Payment / Bad Debt rows.
/// </summary>
public class LedgerEntry
{
    public int Id { get; set; }             // underlying doc id (Sale.Id, CustomerPayment.Id, etc.) — used to drill into items
    public DateTime Date { get; set; }
    public string DocumentType { get; set; } = string.Empty;       // "Sale", "Payment", "Bad Debt", "Opening"
    public string DocumentRef { get; set; } = string.Empty;
    public decimal Debit { get; set; }      // increases balance (credit sale)
    public decimal Credit { get; set; }     // decreases balance (payment received)
    public decimal RunningBalance { get; set; }
    public string? Notes { get; set; }
    public List<LedgerEntryItem> Items { get; set; } = new();
}

/// <summary>
/// Phase BI Plus v15: per-item breakdown of what the customer bought on a
/// specific Sale document. Matches the columns the client asked for in the
/// voice note: item name, quantity ("50 pieces"), rate, line total.
/// </summary>
public class LedgerEntryItem
{
    public string ItemName { get; set; } = string.Empty;
    public string? Color { get; set; }
    public string? Grade { get; set; }       // "A" / "B" if applicable
    public string Unit { get; set; } = "pcs";
    public decimal Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal LineTotal { get; set; }    // Quantity * Rate
}

/// <summary>Daily P&L summary for a single day — used by Reports (Daily/Weekly/Monthly).</summary>
public class DailySummaryReport
{
    public DateTime Date { get; set; }
    public decimal TotalSales { get; set; }
    public int SaleCount { get; set; }
    public decimal TotalPurchases { get; set; }
    public decimal TotalExpenses { get; set; }
    public decimal TotalProfit { get; set; }
    public string TopCustomer { get; set; } = "";
    public decimal NetCashFlow => TotalSales - TotalPurchases - TotalExpenses;
}

/// <summary>One row per SKU in the stock valuation report.</summary>
public class StockValuationRow
{
    public int ItemId { get; set; }
    public string SKU { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string? Color { get; set; }
    public decimal StockQtyA { get; set; }
    public decimal CostA { get; set; }
    public decimal SaleRateA { get; set; }
    public decimal ValueAtCostA { get; set; }
    public decimal ValueAtSaleA { get; set; }
    public decimal StockQtyB { get; set; }
    public decimal CostB { get; set; }
    public decimal SaleRateB { get; set; }
    public decimal ValueAtCostB { get; set; }
    public decimal ValueAtSaleB { get; set; }
    public decimal TotalValueAtCost => ValueAtCostA + ValueAtCostB;
    public decimal TotalValueAtSale => ValueAtSaleA + ValueAtSaleB;
    public decimal PotentialProfit => TotalValueAtSale - TotalValueAtCost;
}

/// <summary>One row per SKU in the profit-per-item report.</summary>
public class ProfitPerItemRow
{
    public int ItemId { get; set; }
    public string SKU { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public decimal TotalQtySold { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal TotalCost { get; set; }
    public decimal TotalProfit { get; set; }
    public decimal MarginPercent { get; set; }
}
