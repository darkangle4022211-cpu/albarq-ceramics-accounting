using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Reports.Pdf;
using ALBARQ.Services.BalanceSheet;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase AW: Balance Sheet view model. Computes a full BalanceSheetSnapshot
/// via BalanceSheetService for the selected period (Today / This Month /
/// This Fiscal Year / Last Fiscal Year / All Time / Custom), exposes it
/// as observable properties, and lets the user print a PDF for FBR filing.
///
/// Money-In/Money-Out infographic values are exposed as two numbers
/// (MoneyInSeries, MoneyOutSeries) the XAML binds to LiveCharts.
/// </summary>
public partial class BalanceSheetViewModel : ObservableObject
{
    private readonly BalanceSheetService _service;
    private readonly PdfReportService _pdf;

    [ObservableProperty] private BalanceSheetSnapshot? _snapshot;

    // Period selector
    [ObservableProperty] private string _selectedPreset = "ThisFiscalYear";
    public string[] PresetOptions { get; } = { "Today", "ThisMonth", "ThisFiscalYear", "LastFiscalYear", "AllTime", "Custom" };
    public string[] PresetLabels { get; } = { "Today", "This Month", "This Fiscal Year", "Last Fiscal Year", "All Time", "Custom Range" };

    [ObservableProperty] private DateTime? _customFrom;
    [ObservableProperty] private DateTime? _customTo;

    // Status / messaging
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isLoading;

    // KPI summary strings (formatted; bound to cards)
    [ObservableProperty] private string _cashInHandDisplay = "Rs. 0";
    [ObservableProperty] private string _totalReceivableDisplay = "Rs. 0";
    [ObservableProperty] private string _totalPayableDisplay = "Rs. 0";
    [ObservableProperty] private string _stockValueAtCostDisplay = "Rs. 0";
    [ObservableProperty] private string _stockValueAtSaleDisplay = "Rs. 0";
    [ObservableProperty] private string _netWorthDisplay = "Rs. 0";
    [ObservableProperty] private string _periodRevenueDisplay = "Rs. 0";
    [ObservableProperty] private string _periodCogsDisplay = "Rs. 0";
    [ObservableProperty] private string _periodGrossProfitDisplay = "Rs. 0";
    [ObservableProperty] private string _periodExpensesDisplay = "Rs. 0";
    [ObservableProperty] private string _periodNetProfitDisplay = "Rs. 0";
    [ObservableProperty] private string _periodMoneyInDisplay = "Rs. 0";
    [ObservableProperty] private string _periodMoneyOutDisplay = "Rs. 0";
    [ObservableProperty] private string _periodNetCashFlowDisplay = "Rs. 0";
    [ObservableProperty] private string _periodLabelDisplay = "";

    // Distribution totals (for the Asset / Equity distribution panels)
    [ObservableProperty] private string _totalAssetsBigDisplay = "Rs. 0";
    [ObservableProperty] private string _totalLiabilitiesBigDisplay = "Rs. 0";
    [ObservableProperty] private string _netWorthBigDisplay = "Rs. 0";
    [ObservableProperty] private string _inventoryPctDisplay = "0%";
    [ObservableProperty] private string _receivablePctDisplay = "0%";
    [ObservableProperty] private string _cashPctDisplay = "0%";
    [ObservableProperty] private string _nonCurrentPctDisplay = "0%";
    [ObservableProperty] private string _equityPctDisplay = "0%";
    [ObservableProperty] private string _payablePctDisplay = "0%";
    [ObservableProperty] private string _longTermPctDisplay = "0%";
    [ObservableProperty] private string _balanceCheckDisplay = "";

    // Active filters (highlighted in the dropdown)
    [ObservableProperty] private int _activeCustomerCount;
    [ObservableProperty] private int _overdueCustomerCount;
    [ObservableProperty] private int _activeSupplierCount;
    [ObservableProperty] private int _periodSaleCount;
    [ObservableProperty] private int _periodPurchaseCount;

    // Top stock items table
    public ObservableCollection<StockValuationRow> TopStockItems { get; } = new();

    /// <summary>Money In / Out rows for the infographic section.</summary>
    public ObservableCollection<MoneyFlowRow> MoneyFlowItems { get; } = new();

    public class MoneyFlowRow
    {
        public string Label { get; set; } = "";
        public string ValueDisplay { get; set; } = "";
        public string Color { get; set; } = "#000";
    }

    public BalanceSheetViewModel(BalanceSheetService service, PdfReportService pdf)
    {
        _service = service;
        _pdf = pdf;
        // Default to This Fiscal Year — user said Pakistan FY (Jul–Jun)
        _selectedPreset = "ThisFiscalYear";
    }

    partial void OnSelectedPresetChanged(string value)
    {
        // Refresh whenever the user picks a different preset (unless it's Custom — user will click Refresh)
        if (value != "Custom")
            _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusMessage = "⏳ Computing balance sheet...";
        try
        {
            var preset = Enum.TryParse<PeriodPreset>(SelectedPreset, out var p)
                ? p : PeriodPreset.ThisFiscalYear;
            var snap = await Task.Run(() => _service.Compute(preset, CustomFrom, CustomTo));
            Apply(snap);
            StatusMessage = $"✅ Snapshot generated for {snap.PeriodLabel}";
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

    private void Apply(BalanceSheetSnapshot snap)
    {
        Snapshot = snap;
        PeriodLabelDisplay = snap.PeriodLabel;
        CashInHandDisplay = $"Rs. {snap.Cash.CashInHand:N2}";
        TotalReceivableDisplay = $"Rs. {snap.TotalReceivable:N2}";
        TotalPayableDisplay = $"Rs. {snap.TotalPayable:N2}";
        StockValueAtCostDisplay = $"Rs. {snap.StockValueAtCost:N2}";
        StockValueAtSaleDisplay = $"Rs. {snap.StockValueAtSale:N2}";
        NetWorthDisplay = $"Rs. {snap.NetWorth:N2}";
        PeriodRevenueDisplay = $"Rs. {snap.PeriodRevenue:N2}";
        PeriodCogsDisplay = $"Rs. {snap.PeriodCOGS:N2}";
        PeriodGrossProfitDisplay = $"Rs. {snap.PeriodGrossProfit:N2}";
        PeriodExpensesDisplay = $"Rs. {snap.PeriodExpenses:N2}";
        PeriodNetProfitDisplay = $"Rs. {snap.PeriodNetProfit:N2}";
        PeriodMoneyInDisplay = $"Rs. {snap.PeriodMoneyIn:N2}";
        PeriodMoneyOutDisplay = $"Rs. {snap.PeriodMoneyOut:N2}";
        PeriodNetCashFlowDisplay = $"Rs. {snap.PeriodNetCashFlow:N2}";

        // Distribution tiles + percentages
        TotalAssetsBigDisplay       = $"Rs. {snap.TotalAssets:N0}";
        TotalLiabilitiesBigDisplay  = $"Rs. {snap.TotalEquity + snap.TotalLiabilities:N0}";
        NetWorthBigDisplay          = $"Rs. {snap.NetWorth:N0}";
        InventoryPctDisplay         = $"{snap.InventoryPctOfAssets:N1}%";
        ReceivablePctDisplay        = $"{snap.ReceivablePctOfAssets:N1}%";
        CashPctDisplay              = $"{snap.CashPctOfAssets:N1}%";
        NonCurrentPctDisplay        = $"{snap.NonCurrentPctOfAssets:N1}%";
        EquityPctDisplay            = $"{snap.EquityPct:N1}%";
        PayablePctDisplay           = $"{snap.PayablePct:N1}%";
        LongTermPctDisplay          = $"{snap.LongTermPct:N1}%";
        var diff = snap.AssetsMinusEquityAndLiabilities;
        BalanceCheckDisplay = Math.Abs(diff) < 1m
            ? "✅ Balanced: Assets = Liabilities + Equity"
            : $"⚠ Off by Rs. {diff:N2} — set Owner's Capital in Settings";

        ActiveCustomerCount = snap.ActiveCustomerCount;
        OverdueCustomerCount = snap.OverdueCustomerCount;
        ActiveSupplierCount = snap.ActiveSupplierCount;
        PeriodSaleCount = snap.PeriodSaleCount;
        PeriodPurchaseCount = snap.PeriodPurchaseCount;

        TopStockItems.Clear();
        foreach (var r in snap.TopStockItems) TopStockItems.Add(r);

        // Money flow rows for the infographic panel
        MoneyFlowItems.Clear();
        MoneyFlowItems.Add(new MoneyFlowRow { Label = "Money In (Cash + Sales)",  ValueDisplay = $"+ Rs. {snap.PeriodMoneyIn:N2}",   Color = "#059669" });
        MoneyFlowItems.Add(new MoneyFlowRow { Label = "  Customer Payments",       ValueDisplay = $"+ Rs. {snap.Cash.PeriodInflows:N2}", Color = "#059669" });
        MoneyFlowItems.Add(new MoneyFlowRow { Label = "  Sales Revenue",           ValueDisplay = $"+ Rs. {snap.PeriodRevenue:N2}",    Color = "#059669" });
        MoneyFlowItems.Add(new MoneyFlowRow { Label = "Money Out (Cash + Expenses)", ValueDisplay = $"- Rs. {snap.PeriodMoneyOut:N2}", Color = "#DC2626" });
        MoneyFlowItems.Add(new MoneyFlowRow { Label = "  Supplier Payments",       ValueDisplay = $"- Rs. {snap.Cash.PeriodOutflows:N2}", Color = "#DC2626" });
        MoneyFlowItems.Add(new MoneyFlowRow { Label = "  Operating Expenses",      ValueDisplay = $"- Rs. {snap.PeriodExpenses:N2}", Color = "#DC2626" });
    }

    [RelayCommand]
    public async Task PrintPdfAsync()
    {
        if (Snapshot == null)
        {
            StatusMessage = "⚠️ Refresh first, then print.";
            return;
        }
        var dlg = new SaveFileDialog
        {
            Filter = "PDF document (*.pdf)|*.pdf",
            FileName = $"BalanceSheet-{Snapshot.PeriodLabel.Replace(" ", "-").Replace("(", "").Replace(")", "")}-{DateTime.Now:yyyyMMdd-HHmmss}.pdf",
        };
        if (dlg.ShowDialog() != true)
        {
            StatusMessage = "Print cancelled.";
            return;
        }
        IsLoading = true;
        StatusMessage = "⏳ Rendering PDF...";
        try
        {
            await Task.Run(() => _pdf.GenerateBalanceSheet(dlg.FileName, Snapshot));
            StatusMessage = $"✅ PDF saved: {dlg.FileName}";
            MessageBox.Show($"Balance Sheet PDF saved:\n\n{dlg.FileName}\n\nReady to submit to FBR or print.",
                "Balance Sheet Exported", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ PDF failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void OpenCashLedger()
    {
        // For now this just sets status — the Cash Ledger view is a separate
        // screen we'll wire in the next phase if the user wants it standalone.
        StatusMessage = "💡 Cash Ledger: use Settings → Opening Cash Balance for starting amount; log movements via the Cash In/Out dialog (coming).";
        MessageBox.Show(
            "Cash Ledger is the source of truth for Cash in Hand.\n\n" +
            "For now, your Balance Sheet uses what you've logged via Customer Payments and Supplier Payments.\n" +
            "To enter opening cash balance: Settings → Business Profile.\n\n" +
            "Full Cash In/Out dialog is coming in the next pass (the data model is already wired).",
            "Cash Ledger",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }
}