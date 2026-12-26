using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services.BalanceSheet;

/// <summary>
/// Phase AW: computes the full business position for the Balance Sheet view
/// and PDF export. Pure read model — no DB writes. Designed for both on-screen
/// rendering and FBR-style PDF generation.
///
/// Period semantics (Pakistan fiscal year, Jul 1 - Jun 30):
///   - "Today"         = From=Today To=Today
///   - "This Month"    = first-of-month to today
///   - "This FY"       = Jul 1 of current FY to today
///   - "Last FY"       = Jul 1 of previous FY to Jun 30 of same year
///   - "Custom"        = user-chosen range
///
/// Receivables / Payables / Stock are POINT-IN-TIME (sum as of now).
/// Revenue / COGS / Expenses / Money In/Out are PERIOD sums (within range).
/// </summary>
public class BalanceSheetService
{
    private readonly ICustomerRepository _customers;
    private readonly ISupplierRepository _suppliers;
    private readonly ISaleRepository _sales;
    private readonly IPurchaseRepository _purchases;
    private readonly IExpenseRepository _expenses;
    private readonly IItemRepository _items;
    private readonly ICashLedgerRepository _cashLedger;
    private readonly ISettingsRepository _settings;
    private readonly IWaterTanksService _businessUnits;
    private readonly ILogger<BalanceSheetService> _log;

    public BalanceSheetService(
        ICustomerRepository customers,
        ISupplierRepository suppliers,
        ISaleRepository sales,
        IPurchaseRepository purchases,
        IExpenseRepository expenses,
        IItemRepository items,
        ICashLedgerRepository cashLedger,
        ISettingsRepository settings,
        IWaterTanksService businessUnits,
        ILogger<BalanceSheetService> log)
    {
        _customers = customers;
        _suppliers = suppliers;
        _sales = sales;
        _purchases = purchases;
        _expenses = expenses;
        _items = items;
        _cashLedger = cashLedger;
        _settings = settings;
        _businessUnits = businessUnits;
        _log = log;
    }

    /// <summary>
    /// Compute the snapshot for the given period. Use PeriodPreset enum
    /// for the common cases; for Custom pass your own From/To.
    /// </summary>
    public BalanceSheetSnapshot Compute(PeriodPreset preset, DateTime? customFrom = null, DateTime? customTo = null)
    {
        var (from, to, label) = ResolvePeriod(preset, customFrom, customTo);
        return Compute(from, to, label);
    }

    public BalanceSheetSnapshot Compute(DateTime from, DateTime to, string periodLabel)
    {
        var snap = new BalanceSheetSnapshot
        {
            FromDate = from,
            ToDate = to,
            PeriodLabel = periodLabel,
            BalanceSheetDate = to,
            BusinessName = _settings.Get("business_name") ?? "AL-BARQ Ceramics & Sanitary",
        };

        try
        {
            // ---- Cash in Hand (from cash ledger + opening) ----
            // All-time so opening balance + ALL movements are summed (snapshot is point-in-time).
            snap.Cash = _cashLedger.GetCashPosition(new DateTime(2000, 1, 1), to);
            snap.TotalCash = snap.Cash.CashInHand;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: cash position failed");
            snap.Cash = new CashPosition();
        }

        try
        {
            // ---- Receivables (point-in-time: sum of all active customer balances) ----
            var customers = _customers.GetWithBalances().ToList();
            snap.TotalReceivable = customers.Where(c => !c.IsInactive && c.CurrentBalance > 0).Sum(c => c.CurrentBalance);
            snap.ActiveCustomerCount = customers.Count(c => !c.IsInactive);
            snap.OverdueCustomerCount = customers.Count(c => !c.IsInactive
                && c.CurrentBalance > 0
                && c.DaysSinceLastPayment.HasValue
                && c.DaysSinceLastPayment.Value > (int.TryParse(_settings.Get("overdue_days_threshold"), out var th) ? th : 30));
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: receivables failed");
        }

        try
        {
            // ---- Payables (point-in-time: sum of all active supplier balances) ----
            var suppliers = _suppliers.GetWithBalances().ToList();
            snap.TotalPayable = suppliers.Where(s => !s.IsInactive && s.CurrentBalance > 0).Sum(s => s.CurrentBalance);
            snap.ActiveSupplierCount = suppliers.Count(s => !s.IsInactive);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: payables failed");
        }

        try
        {
            // ---- Stock valuation (point-in-time, business-scoped) ----
            var items = _items.GetAll(includeInactive: false, includeAllBusinesses: false).ToList();
            decimal totalCost = 0, totalSale = 0;
            var top = new List<StockValuationRow>();
            foreach (var i in items)
            {
                var row = new StockValuationRow
                {
                    ItemId = i.Id,
                    SKU = i.SKU,
                    Name = i.Name,
                    StockQtyA = i.StockQtyA,
                    CostA = i.WeightedCostA,
                    SaleRateA = i.SaleRateA,
                    ValueAtCostA = i.StockQtyA * i.WeightedCostA,
                    ValueAtSaleA = i.StockQtyA * i.SaleRateA,
                    StockQtyB = i.StockQtyB,
                    CostB = i.WeightedCostB,
                    SaleRateB = i.SaleRateB,
                    ValueAtCostB = i.StockQtyB * i.WeightedCostB,
                    ValueAtSaleB = i.StockQtyB * i.SaleRateB,
                };
                totalCost += row.TotalValueAtCost;
                totalSale += row.TotalValueAtSale;
                top.Add(row);
            }
            snap.InventoryAtCost = totalCost;
            snap.InventoryAtSale = totalSale;
            snap.StockItemCount = items.Count;
            snap.TopStockItems = top
                .Where(r => r.TotalValueAtCost > 0)
                .OrderByDescending(r => r.TotalValueAtCost)
                .Take(10)
                .ToList();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: stock valuation failed");
        }

        try
        {
            // ---- Equity side: opening capital + capital injections - drawings (all-time) ----
            var openingCapital = decimal.TryParse(_settings.Get("opening_capital"), out var oc) ? oc : 0m;
            snap.OpeningCapital = openingCapital;

            // SUM of capital injections (entry_type_id=3) and owner drawings (entry_type_id=7)
            // from the cash_ledger, all-time.
            var allEntries = _cashLedger.GetAll().ToList();
            snap.CapitalInjections = allEntries
                .Where(e => e.EntryTypeId == (int)ALBARQ.Core.Enums.CashEntryType.CapitalInjection)
                .Sum(e => e.Amount);
            snap.OwnerDrawings = allEntries
                .Where(e => e.EntryTypeId == (int)ALBARQ.Core.Enums.CashEntryType.OwnerDrawing)
                .Sum(e => e.Amount);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: equity computation failed");
        }

        try
        {
            // ---- Retained Earnings = cumulative gross margin (ALL-TIME) - standalone expenses - bad debts ----
            // Phase AW: snapshot SaleItem.LineProfit is frozen at sale time (Q8), so this
            // gives accurate historical profit without double-counting future restatements.
            decimal cumulativeMargin = 0m;
            var allSales = _sales.GetAll(null, null).Where(s => s.StatusId == (int)DocumentStatus.Posted).ToList();
            foreach (var s in allSales)
                foreach (var li in s.Items)
                    cumulativeMargin += li.LineProfit;

            // Standalone expenses (rent, utilities, salaries) feed Retained Earnings
            // (NOT COGS — they were never true-cost-expensed against purchases).
            decimal allExpenses = _expenses.GetAll(null, null).Sum(e => e.Amount);
            // Bad debts (write-offs) are also losses against Retained Earnings
            // (not expense-flagged since the loss already happened).
            // Note: bad_debts table not currently in the repository list passed to
            // this service; if needed, add IBadDebtRepository. For now we treat
            // bad debts as zero — the user's bad-debt writeoff reduces the customer
            // balance which is already netted against receivables.
            decimal retained = cumulativeMargin - allExpenses;
            snap.RetainedEarnings = retained;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: retained earnings computation failed");
        }

        try
        {
            // ---- Period sales (Revenue + COGS) — operational dashboard only ----
            var sales = _sales.GetAll(from, to).Where(s => s.StatusId == (int)DocumentStatus.Posted).ToList();
            snap.PeriodSaleCount = sales.Count;
            snap.PeriodRevenue = sales.Sum(s => s.Total);
            decimal cogs = 0m;
            foreach (var s in sales)
                foreach (var li in s.Items)
                    cogs += li.Quantity * li.CostAtSale;
            snap.PeriodCOGS = cogs;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: period sales failed");
        }

        try
        {
            // ---- Period expenses ----
            snap.PeriodExpenses = _expenses.GetAll(from, to).Sum(e => e.Amount);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: period expenses failed");
        }

        try
        {
            // ---- Period purchase count ----
            snap.PeriodPurchaseCount = _purchases.GetAll(from, to).Count(p => p.StatusId == (int)DocumentStatus.Posted);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BalanceSheet: period purchases failed");
        }

        snap.GeneratedAt = DateTime.UtcNow;
        return snap;
    }

    /// <summary>
    /// Pakistan fiscal year (Jul 1 – Jun 30). Returns the (from, to, label) range
    /// for the given preset. For Custom the caller supplies from/to; for the
    /// named presets we derive from today().
    /// </summary>
    public (DateTime From, DateTime To, string Label) ResolvePeriod(
        PeriodPreset preset, DateTime? customFrom = null, DateTime? customTo = null)
    {
        var today = DateTime.Today;
        switch (preset)
        {
            case PeriodPreset.Today:
                return (today, today, $"Today ({today:dd-MMM-yyyy})");
            case PeriodPreset.ThisMonth:
                var firstOfMonth = new DateTime(today.Year, today.Month, 1);
                return (firstOfMonth, today, $"This Month ({firstOfMonth:dd-MMM-yyyy} → {today:dd-MMM-yyyy})");
            case PeriodPreset.ThisFiscalYear:
                var (fFrom, fTo, fLabel) = FiscalYearContaining(today);
                // "This FY to date" — clamp the upper bound to today
                return (fFrom, today, $"{fLabel} (to {today:dd-MMM-yyyy})");
            case PeriodPreset.LastFiscalYear:
                var (_, _, prevLabel) = FiscalYearContaining(today.AddYears(-1));
                // Use the same FY start year but full year
                var prevFY = FiscalYearContaining(today.AddYears(-1));
                return (prevFY.From, prevFY.To, prevLabel);
            case PeriodPreset.AllTime:
                return (new DateTime(2000, 1, 1), today, $"All Time (since 2000 → {today:dd-MMM-yyyy})");
            case PeriodPreset.Custom:
                if (!customFrom.HasValue || !customTo.HasValue)
                    throw new ArgumentException("Custom preset requires both customFrom and customTo");
                var cFrom = customFrom.Value.Date;
                var cTo = customTo.Value.Date;
                if (cTo < cFrom) (cFrom, cTo) = (cTo, cFrom);
                return (cFrom, cTo, $"Custom ({cFrom:dd-MMM-yyyy} → {cTo:dd-MMM-yyyy})");
            default:
                return (today, today, "Today");
        }
    }

    /// <summary>
    /// Compute the Pakistan fiscal year (Jul 1 → Jun 30) that contains the
    /// given date. Returns (From=Jul 1, To=Jun 30, Label="FY YYYY-YY").
    /// Example: ResolvePeriod(15-Aug-2024) → FY 2024-25 (Jul 1 2024 → Jun 30 2025).
    /// </summary>
    public static (DateTime From, DateTime To, string Label) FiscalYearContaining(DateTime date)
    {
        int startYear;
        if (date.Month >= 7) startYear = date.Year;
        else startYear = date.Year - 1;
        var from = new DateTime(startYear, 7, 1);
        var to = new DateTime(startYear + 1, 6, 30);
        var label = $"FY {startYear}-{(startYear + 1) % 100:D2}";
        return (from, to, label);
    }
}

public enum PeriodPreset
{
    Today,
    ThisMonth,
    ThisFiscalYear,
    LastFiscalYear,
    AllTime,
    Custom,
}