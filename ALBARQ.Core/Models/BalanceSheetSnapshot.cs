using System;
using System.Collections.Generic;

namespace ALBARQ.Core.Models;

/// <summary>
/// Phase AW: vertical balance sheet data. Pure read model (no DB writes).
/// Computed on demand by BalanceSheetService.
///
/// Two layouts are supported from the same snapshot:
///   1. Operational dashboard (on-screen BalanceSheetView): KPI cards,
///      P&amp;L, money-flow infographic, top-stock table. Uses PeriodRevenue/
///      COGS/Expenses for the chosen range.
///   2. Formal accounting balance sheet (PDF for FBR): the classic
///      Assets = Equity + Liabilities layout with sub-section headers
///      (Non-current, Current, etc.) matching the textbook format.
///
/// ASSETS = Non-current + Current.
/// CURRENT ASSETS = Inventory + Receivable + Cash.
/// EQUITY + LIABILITIES = Shareholders' equity + Non-current liabilities +
///                      Current liabilities.
/// (Net Worth — used by the operational dashboard — is just a rough
///  proxy; the formal Net Worth is Total Equity + Total Liabilities — Total
///  Liabilities = -Total Payable.)
/// </summary>
public class BalanceSheetSnapshot
{
    // ---- Period ----
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public string PeriodLabel { get; set; } = "";
    public DateTime BalanceSheetDate { get; set; } = DateTime.Today;  // "As at" / "For year ended"

    // ---- ASSETS (point-in-time) ----
    // Non-current (fixed) assets
    public decimal NonCurrentAssetsTrucks { get; set; }    // Phase AW+: trucks fleet value (currently 0 unless tracked)
    public decimal NonCurrentAssetsOther { get; set; }    // shop fixtures, equipment (currently 0 unless tracked)
    public decimal TotalNonCurrentAssets => NonCurrentAssetsTrucks + NonCurrentAssetsOther;

    // Current assets
    public decimal InventoryAtCost { get; set; }          // Σ WeightedCost × Qty
    public decimal InventoryAtSale { get; set; }          // Σ SaleRate × Qty (potential revenue)
    public decimal TotalReceivable { get; set; }          // Σ customer balance due
    public decimal TotalCash { get; set; }                // CashPosition.CashInHand
    public decimal TotalCurrentAssets => InventoryAtCost + TotalReceivable + TotalCash;

    public decimal TotalAssets => TotalNonCurrentAssets + TotalCurrentAssets;

    // ---- EQUITY & LIABILITIES ----
    // Equity (Owner's stake)
    public decimal OpeningCapital { get; set; }           // one-time from settings
    public decimal CapitalInjections { get; set; }        // SUM cash_ledger entry_type=3
    public decimal OwnerDrawings { get; set; }            // SUM cash_ledger entry_type=7
    public decimal TotalOwnersCapital =>
        OpeningCapital + CapitalInjections - OwnerDrawings;

    public decimal RetainedEarnings { get; set; }         // cumulative profit since opening (all-time)
    public decimal TotalEquity => TotalOwnersCapital + RetainedEarnings;

    // Non-current liabilities (long-term debt — typically 0 for this shop)
    public decimal LongTermDebt { get; set; }             // bank loan, etc. (not tracked yet — defaults 0)
    public decimal TotalNonCurrentLiabilities => LongTermDebt;

    // Current liabilities
    public decimal TotalPayable { get; set; }             // Σ supplier balance owed
    public decimal ShortTermDebt { get; set; }            // currently 0 (not tracked)
    public decimal TotalCurrentLiabilities => TotalPayable + ShortTermDebt;

    public decimal TotalLiabilities => TotalNonCurrentLiabilities + TotalCurrentLiabilities;

    /// <summary>Accounting identity: Total Assets MUST equal Total Equity + Total Liabilities.
    /// Imbalance usually means missing capital/drawings tracking — surfaces in the PDF.</summary>
    public decimal AssetsMinusEquityAndLiabilities => TotalAssets - (TotalEquity + TotalLiabilities);

    // ---- Operational dashboard fields (for on-screen view, not PDF) ----
    public CashPosition Cash { get; set; } = new();
    public decimal StockValueAtCost => InventoryAtCost;
    public decimal StockValueAtSale => InventoryAtSale;
    public List<StockValuationRow> TopStockItems { get; set; } = new();
    public int StockItemCount { get; set; }

    public decimal NetCurrentAssets => TotalAssets - TotalPayable;
    public decimal NetWorth => TotalAssets - TotalPayable;  // alias used by old dashboard

    // ---- Period P&L (within FromDate..ToDate) ----
    public decimal PeriodRevenue { get; set; }
    public decimal PeriodCOGS { get; set; }
    public decimal PeriodGrossProfit => PeriodRevenue - PeriodCOGS;
    public decimal PeriodExpenses { get; set; }
    public decimal PeriodNetProfit => PeriodGrossProfit - PeriodExpenses;

    // ---- Period Money Flow (within FromDate..ToDate) ----
    public decimal PeriodMoneyIn => Cash.PeriodInflows + PeriodRevenue;
    public decimal PeriodMoneyOut => Cash.PeriodOutflows + PeriodExpenses;
    public decimal PeriodNetCashFlow => PeriodMoneyIn - PeriodMoneyOut;

    // ---- Customer / Supplier counts ----
    public int ActiveCustomerCount { get; set; }
    public int OverdueCustomerCount { get; set; }
    public int ActiveSupplierCount { get; set; }
    public int PeriodSaleCount { get; set; }
    public int PeriodPurchaseCount { get; set; }

    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
    public string BusinessName { get; set; } = "AL-BARQ Ceramics & Sanitary";

    // ---- Distribution percentages (computed) ----
    // Asset side: % of Total Assets
    public decimal InventoryPctOfAssets   => TotalAssets > 0 ? Math.Round(InventoryAtCost / TotalAssets * 100m, 1) : 0m;
    public decimal ReceivablePctOfAssets  => TotalAssets > 0 ? Math.Round(TotalReceivable / TotalAssets * 100m, 1) : 0m;
    public decimal CashPctOfAssets        => TotalAssets > 0 ? Math.Round(TotalCash / TotalAssets * 100m, 1) : 0m;
    public decimal NonCurrentPctOfAssets => TotalAssets > 0 ? Math.Round(TotalNonCurrentAssets / TotalAssets * 100m, 1) : 0m;

    // Equity + Liabilities side: % of Total Equity+Liabilities
    public decimal EquityPct => (TotalEquity + TotalLiabilities) > 0
        ? Math.Round(TotalEquity / (TotalEquity + TotalLiabilities) * 100m, 1) : 0m;
    public decimal PayablePct => (TotalEquity + TotalLiabilities) > 0
        ? Math.Round(TotalPayable / (TotalEquity + TotalLiabilities) * 100m, 1) : 0m;
    public decimal LongTermPct => (TotalEquity + TotalLiabilities) > 0
        ? Math.Round(TotalNonCurrentLiabilities / (TotalEquity + TotalLiabilities) * 100m, 1) : 0m;
}