using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ALBARQ.Core.Models;
using ALBARQ.Reports.Pdf;
using ALBARQ.Services.BalanceSheet;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase AW+ Reports ViewModel — replaces the old dropdown-based Reports tab with
/// a dedicated full-screen reports section, mirroring the Balance Sheet view pattern.
///
/// Three reports shown as full panels (no dropdown, no preview chart):
///   1. Asset Distribution       — where the business's money is sitting
///   2. Liability + Equity Distribution — who the business owes vs owner's stake
///   3. Profit &amp; Loss       — period Revenue − COGS − Expenses = Net Profit
///
/// Each panel has a "Print PDF" button for individual export, plus a master "Print All"
/// button at the bottom that generates all three PDFs in one go.
///
/// Period selector (Today / This Month / This FY / Last FY / All Time / Custom Range)
/// drives a single BalanceSheetSnapshot that all three panels read from.
/// </summary>
public partial class ReportsViewModel : ObservableObject
{
    private readonly BalanceSheetService _service;
    private readonly PdfReportService _pdf;

    [ObservableProperty] private BalanceSheetSnapshot? _snapshot;

    // Period selector
    [ObservableProperty] private string _selectedPreset = "ThisFiscalYear";
    public string[] PresetLabels { get; } = { "Today", "This Month", "This Fiscal Year", "Last Fiscal Year", "All Time", "Custom Range" };

    [ObservableProperty] private DateTime? _customFrom;
    [ObservableProperty] private DateTime? _customTo;

    // Status / messaging
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isLoading;

    // Period label
    [ObservableProperty] private string _periodLabelDisplay = "";

    // ===== Asset Distribution panel =====
    [ObservableProperty] private string _totalAssetsDisplay = "Rs. 0";
    [ObservableProperty] private string _inventoryAmountDisplay = "Rs. 0";
    [ObservableProperty] private string _inventoryPctDisplay = "0%";
    [ObservableProperty] private string _receivableAmountDisplay = "Rs. 0";
    [ObservableProperty] private string _receivablePctDisplay = "0%";
    [ObservableProperty] private string _cashAmountDisplay = "Rs. 0";
    [ObservableProperty] private string _cashPctDisplay = "0%";
    [ObservableProperty] private string _nonCurrentAmountDisplay = "Rs. 0";
    [ObservableProperty] private string _nonCurrentPctDisplay = "0%";
    [ObservableProperty] private string _assetInsight = "";

    // ===== Liability + Equity Distribution panel =====
    [ObservableProperty] private string _totalLiabilitiesPlusEquityDisplay = "Rs. 0";
    [ObservableProperty] private string _equityAmountDisplay = "Rs. 0";
    [ObservableProperty] private string _equityPctDisplay = "0%";
    [ObservableProperty] private string _payableAmountDisplay = "Rs. 0";
    [ObservableProperty] private string _payablePctDisplay = "0%";
    [ObservableProperty] private string _longTermAmountDisplay = "Rs. 0";
    [ObservableProperty] private string _longTermPctDisplay = "0%";
    [ObservableProperty] private string _balanceCheckDisplay = "✅ Balanced";
    [ObservableProperty] private string _equityInsight = "";

    // ===== Profit & Loss panel =====
    [ObservableProperty] private string _revenueDisplay = "Rs. 0";
    [ObservableProperty] private string _cogsDisplay = "Rs. 0";
    [ObservableProperty] private string _grossProfitDisplay = "Rs. 0";
    [ObservableProperty] private string _expensesDisplay = "Rs. 0";
    [ObservableProperty] private string _netProfitDisplay = "Rs. 0";
    [ObservableProperty] private string _netMarginDisplay = "0%";
    [ObservableProperty] private string _grossMarginDisplay = "0%";
    [ObservableProperty] private string _moneyInDisplay = "Rs. 0";
    [ObservableProperty] private string _moneyOutDisplay = "Rs. 0";
    [ObservableProperty] private string _netCashFlowDisplay = "Rs. 0";
    [ObservableProperty] private string _saleCountDisplay = "0";
    [ObservableProperty] private string _purchaseCountDisplay = "0";
    [ObservableProperty] private string _netProfitColor = "#6B7280";  // green/red/gray based on sign

    // Build marker — shown in title bar so user can confirm they're on the new build.
    public static readonly string BuildVersion = "Phase AW+ Reports v2 (6/26/2026 1:51 AM)";

    public ReportsViewModel(BalanceSheetService service, PdfReportService pdf)
    {
        _service = service;
        _pdf = pdf;
        _selectedPreset = "ThisFiscalYear";
    }

    partial void OnSelectedPresetChanged(string value)
    {
        if (value != "Custom Range")
            _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusMessage = "⏳ Computing reports...";
        try
        {
            // Resolve preset — note label is "Custom Range" but the enum value is Custom.
            var preset = SelectedPreset switch
            {
                "Today" => PeriodPreset.Today,
                "This Month" => PeriodPreset.ThisMonth,
                "This Fiscal Year" => PeriodPreset.ThisFiscalYear,
                "Last Fiscal Year" => PeriodPreset.LastFiscalYear,
                "All Time" => PeriodPreset.AllTime,
                _ => PeriodPreset.Custom,
            };
            var snap = await Task.Run(() => _service.Compute(preset, CustomFrom, CustomTo));
            Snapshot = snap;
            Apply(snap);
            StatusMessage = $"✅ Reports ready — period: {snap.PeriodLabel}. Pick a panel and click 'Print PDF'.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void Apply(BalanceSheetSnapshot s)
    {
        // ===== Asset Distribution =====
        TotalAssetsDisplay = $"Rs. {s.TotalAssets:N0}";
        InventoryAmountDisplay = $"Rs. {s.InventoryAtCost:N0}";
        InventoryPctDisplay = $"{s.InventoryPctOfAssets:N1}%";
        ReceivableAmountDisplay = $"Rs. {s.TotalReceivable:N0}";
        ReceivablePctDisplay = $"{s.ReceivablePctOfAssets:N1}%";
        CashAmountDisplay = $"Rs. {s.TotalCash:N0}";
        CashPctDisplay = $"{s.CashPctOfAssets:N1}%";
        NonCurrentAmountDisplay = $"Rs. {s.TotalNonCurrentAssets:N0}";
        NonCurrentPctDisplay = $"{s.NonCurrentPctOfAssets:N1}%";

        // Asset insight
        if (s.InventoryPctOfAssets >= 50)
            AssetInsight = $"⚠️ Inventory-heavy: {s.InventoryPctOfAssets:N1}% of assets tied up in stock. High exposure to demand drops.";
        else if (s.InventoryPctOfAssets >= 30)
            AssetInsight = $"📊 Balanced: Inventory at {s.InventoryPctOfAssets:N1}% of assets. Reasonable for a ceramics shop.";
        else
            AssetInsight = $"💡 Cash-rich: Only {s.InventoryPctOfAssets:N1}% of assets in stock. Consider re-investing in inventory.";

        // ===== Liability + Equity Distribution =====
        var totalLE = s.TotalEquity + s.TotalLiabilities;
        TotalLiabilitiesPlusEquityDisplay = $"Rs. {totalLE:N0}";
        EquityAmountDisplay = $"Rs. {s.TotalEquity:N0}";
        EquityPctDisplay = $"{s.EquityPct:N1}%";
        PayableAmountDisplay = $"Rs. {s.TotalPayable:N0}";
        PayablePctDisplay = $"{s.PayablePct:N1}%";
        LongTermAmountDisplay = $"Rs. {s.TotalNonCurrentLiabilities:N0}";
        LongTermPctDisplay = $"{s.LongTermPct:N1}%";

        var diff = s.AssetsMinusEquityAndLiabilities;
        if (Math.Abs(diff) < 1m)
            BalanceCheckDisplay = $"✅ Balanced — Assets ({s.TotalAssets:N0}) = Equity + Liabilities ({totalLE:N0}). Books reconcile.";
        else
            BalanceCheckDisplay = $"⚠️ Out of balance by Rs. {Math.Abs(diff):N0}. Check opening capital, cash ledger, or receivables/payables.";

        var equityRatio = totalLE > 0 ? Math.Round(s.TotalEquity / totalLE * 100m, 1) : 0m;
        if (equityRatio >= 70)
            EquityInsight = $"💪 Strong equity position: {equityRatio:N1}% owner-funded. Low financial risk.";
        else if (equityRatio >= 40)
            EquityInsight = $"📊 Moderate: {equityRatio:N1}% equity. Some reliance on supplier credit.";
        else
            EquityInsight = $"⚠️ High debt exposure: Only {equityRatio:N1}% equity. Risky if sales slow down.";

        // ===== Profit & Loss =====
        RevenueDisplay = $"Rs. {s.PeriodRevenue:N0}";
        CogsDisplay = $"- Rs. {s.PeriodCOGS:N0}";
        GrossProfitDisplay = $"Rs. {s.PeriodGrossProfit:N0}";
        ExpensesDisplay = $"- Rs. {s.PeriodExpenses:N0}";
        NetProfitDisplay = $"Rs. {s.PeriodNetProfit:N0}";
        NetProfitColor = s.PeriodNetProfit > 0 ? "#059669" : s.PeriodNetProfit < 0 ? "#DC2626" : "#6B7280";
        GrossMarginDisplay = s.PeriodRevenue > 0 ? $"{Math.Round(s.PeriodGrossProfit / s.PeriodRevenue * 100m, 1):N1}%" : "—";
        NetMarginDisplay = s.PeriodRevenue > 0 ? $"{Math.Round(s.PeriodNetProfit / s.PeriodRevenue * 100m, 1):N1}%" : "—";
        MoneyInDisplay = $"Rs. {s.PeriodMoneyIn:N0}";
        MoneyOutDisplay = $"Rs. {s.PeriodMoneyOut:N0}";
        NetCashFlowDisplay = $"Rs. {s.PeriodNetCashFlow:N0}";
        SaleCountDisplay = s.PeriodSaleCount.ToString();
        PurchaseCountDisplay = s.PeriodPurchaseCount.ToString();
        PeriodLabelDisplay = s.PeriodLabel;
    }

    private bool SavePdfForCurrent(string prefix, Action<string> generate)
    {
        if (Snapshot == null)
        {
            StatusMessage = "❌ No snapshot loaded — click Refresh first.";
            return false;
        }
        var dlg = new SaveFileDialog
        {
            Filter = "PDF Document (*.pdf)|*.pdf",
            FileName = $"{prefix}-{Snapshot.BalanceSheetDate:yyyyMMdd-HHmmss}.pdf"
        };
        if (dlg.ShowDialog() != true)
        {
            StatusMessage = "Cancelled.";
            return false;
        }
        try
        {
            generate(dlg.FileName);
            StatusMessage = $"📄 PDF saved: {Path.GetFileName(dlg.FileName)}";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ PDF failed: {ex.Message}";
            return false;
        }
    }

    [RelayCommand]
    public void PrintAssetDistributionPdf()
    {
        SavePdfForCurrent("ALBARQ-AssetDistribution", path => _pdf.GenerateAssetDistribution(path, Snapshot!));
    }

    [RelayCommand]
    public void PrintLiabEquityDistributionPdf()
    {
        SavePdfForCurrent("ALBARQ-LiabEquityDistribution", path => _pdf.GenerateLiabilityEquityDistribution(path, Snapshot!));
    }

    [RelayCommand]
    public void PrintProfitAndLossPdf()
    {
        SavePdfForCurrent("ALBARQ-ProfitAndLoss", path => _pdf.GenerateProfitAndLoss(path, Snapshot!));
    }

    [RelayCommand]
    public async Task PrintAllPdfsAsync()
    {
        if (Snapshot == null) { StatusMessage = "❌ No snapshot loaded — click Refresh first."; return; }
        var dlg = new SaveFileDialog
        {
            Filter = "PDF Document (*.pdf)|*.pdf",
            FileName = $"ALBARQ-ReportsBundle-{Snapshot.BalanceSheetDate:yyyyMMdd-HHmmss}.pdf"
        };
        if (dlg.ShowDialog() != true) { StatusMessage = "Cancelled."; return; }
        try
        {
            // Bundle = generate the Asset Distribution PDF first; for now we'll just generate
            // the master Balance Sheet which already includes all 3 reports as sections.
            _pdf.GenerateBalanceSheet(dlg.FileName, Snapshot);
            StatusMessage = $"📄 Bundle PDF saved: {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Bundle PDF failed: {ex.Message}";
        }
        await Task.CompletedTask;
    }
}