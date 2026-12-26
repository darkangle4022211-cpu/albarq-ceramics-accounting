using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Reports.Pdf;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase B14: View-all-purchases page. Mirrors the Sales Register UX —
/// date range filter, list of purchases with totals, click-to-open-folder,
/// void selected.
/// </summary>
public partial class PurchaseListViewModel : ObservableObject
{
    private readonly IPurchaseRepository _purchasesRepo;
    private readonly ALBARQ.Core.Interfaces.IWaterTanksService _businessUnits;
    private readonly PdfReportService? _pdfService;
    private readonly ISettingsRepository? _settings;
    private readonly ISupplierRepository? _suppliersRepo;

    /// <summary>
    /// Phase BI Plus v2: raised when the user picks a purchase and clicks Edit.
    /// The View handles this by launching a QuickReceiveStockView window in
    /// edit mode for the chosen purchase.
    /// </summary>
    public event Action<int>? EditPurchaseRequested;

    [ObservableProperty] private ObservableCollection<Purchase> _purchases = new();
    [ObservableProperty] private DateTime _fromDate = DateTime.UtcNow.AddDays(-30);
    // Phase BI Plus v20 (save-purchase-bug-hunt): ToDate is "end of today" not
    // "now". Previously ToDate = DateTime.UtcNow meant a purchase saved at
    // HH:MM:00.500 was excluded by a filter of ToDate=HH:MM:00.000 if the VM
    // was created a fraction of a second earlier. With end-of-day, the
    // purchase is always in range for the current day.
    [ObservableProperty] private DateTime _toDate = DateTime.UtcNow.Date.AddDays(1).AddTicks(-1);
    [ObservableProperty] private bool _showVoided;
    [ObservableProperty] private Purchase? _selectedPurchase;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private string _folderPath =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALBARQ", "purchases");
    /// <summary>Phase BI Plus v20: when true, show purchases from ALL businesses
    /// (Ceramics + WaterTanks) instead of filtering to the current one. Defaults
    /// to true so the user always sees something even if they're on a business
    /// that has no purchases yet. Toggle to false to filter back to the active
    /// business only.</summary>
    [ObservableProperty] private bool _showAllBusinesses = true;

    public PurchaseListViewModel(
        IPurchaseRepository purchases,
        ALBARQ.Core.Interfaces.IWaterTanksService businessUnits,
        PdfReportService? pdfService = null,
        ISettingsRepository? settings = null,
        ISupplierRepository? suppliersRepo = null)
    {
        _purchasesRepo = purchases;
        _businessUnits = businessUnits;
        _pdfService = pdfService;
        _settings = settings;
        _suppliersRepo = suppliersRepo;
        _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await Task.Run(() =>
        {
            // Phase BI Plus v20: when ShowAllBusinesses is on, ignore the
            // business filter so the user always sees something. When off,
            // scope to the current business (the original behavior).
            var list = ShowAllBusinesses
                ? (ShowVoided
                    ? _purchasesRepo.GetAllIncludingVoidedAcrossBusinesses(FromDate, ToDate).ToList()
                    : _purchasesRepo.GetAllBusinesses(FromDate, ToDate).ToList())
                : (ShowVoided
                    ? _purchasesRepo.GetAllIncludingVoided(FromDate, ToDate).ToList()
                    : _purchasesRepo.GetAll(FromDate, ToDate).ToList());
            Application.Current?.Dispatcher.Invoke(() =>
            {
                Purchases = new ObservableCollection<Purchase>(list);
                var total = list.Where(p => p.StatusId == (int)DocumentStatus.Posted).Sum(p => p.GrandTotal);
                var scope = ShowAllBusinesses ? "all businesses" : _businessUnits.CurrentBusinessUnit.ToString();
                StatusMessage = Purchases.Count == 0
                    ? $"0 purchases in this date range. Try widening the dates, or uncheck 'Show all businesses' to filter to a single one. Folder: {FolderPath}"
                    : $"{Purchases.Count} purchase(s) in range ({scope}) — Rs.{total:N2} total. Folder: {FolderPath}";
            });
        });
    }

    partial void OnShowVoidedChanged(bool value) => _ = RefreshAsync();
    partial void OnFromDateChanged(DateTime value) => _ = RefreshAsync();
    partial void OnToDateChanged(DateTime value) => _ = RefreshAsync();
    partial void OnShowAllBusinessesChanged(bool value) => _ = RefreshAsync();

    /// <summary>Phase B14: open the user's local purchases folder in File Explorer
    /// so they can browse / email / archive the JSON snapshots.</summary>
    [RelayCommand]
    public void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);  // ensure it exists even if no saves yet
            Process.Start(new ProcessStartInfo
            {
                FileName = FolderPath,
                UseShellExecute = true,
                Verb = "open"
            });
            StatusMessage = $"📁 Opened folder: {FolderPath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Could not open folder: {ex.Message}";
            MessageBox.Show(
                $"Could not open folder:\n{FolderPath}\n\n{ex.Message}",
                "Open Folder Failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Phase R: open the PDF receipt for the selected purchase. Behavior:
    ///   1. If the PDF already exists on disk (written at save time by
    ///      NewPurchaseViewModel.TryWritePurchasePdf), just open it.
    ///   2. If the PDF is MISSING (e.g. old purchase from before Phase C,
    ///      or DB row inserted directly), regenerate it on demand from the
    ///      live purchase + items + damaged items in the encrypted DB.
    ///      Caches by bill number under `%LOCALAPPDATA%\ALBARQ\purchases\`
    ///      so re-opening is instant.
    ///
    /// This mirrors SalesListView.OpenInvoice so the two registers feel
    /// identical to the user.
    /// </summary>
    /// <summary>
    /// Phase BI Plus v2: ask the View to open QuickReceiveStockView in edit
    /// mode for the selected purchase. Lets the user fix wrong qty/cost or
    /// damaged count after the fact — uses PurchaseRepository.Update which
    /// computes the stock delta so re-edits correctly adjust item stock.
    /// </summary>
    [RelayCommand]
    public void EditSelected()
    {
        if (SelectedPurchase == null)
        {
            StatusMessage = "⚠️ Select a purchase first.";
            return;
        }
        EditPurchaseRequested?.Invoke(SelectedPurchase.Id);
        StatusMessage = $"📝 Editing {SelectedPurchase.BillNumber}…";
    }

    [RelayCommand]
    public void OpenSelectedFile()
    {
        if (SelectedPurchase == null) { StatusMessage = "Select a purchase first."; return; }

        var purchase = _purchasesRepo.GetById(SelectedPurchase.Id) ?? SelectedPurchase;
        if (purchase.Items.Count == 0)
        {
            StatusMessage = $"⚠️ No line items for {purchase.BillNumber} — cannot render receipt.";
            return;
        }

        var safeBill = purchase.BillNumber.Replace("/", "-").Replace("\\", "-");
        var filename = $"{purchase.PurchaseDate:yyyy-MM-dd}_{safeBill}.pdf";
        var path = Path.Combine(FolderPath, filename);

        try
        {
            if (!File.Exists(path))
            {
                if (_pdfService == null)
                {
                    StatusMessage = $"⚠️ PDF service not available. Folder file missing: {filename}.";
                    MessageBox.Show(
                        $"No PDF receipt found for {purchase.BillNumber} at:\n{path}\n\n" +
                        "PDF service isn't available to regenerate it.",
                        "File Not Found",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                // Regenerate the receipt from the live DB row.
                Directory.CreateDirectory(FolderPath);
                var supplier = !string.IsNullOrEmpty(purchase.SupplierName) && _suppliersRepo != null
                    ? _suppliersRepo.GetAll().FirstOrDefault(s =>
                        string.Equals(s.Name, purchase.SupplierName, StringComparison.OrdinalIgnoreCase))
                    : null;
                var businessName    = _settings?.Get("business_name")    ?? "AL-BARQ Ceramics & Sanitary";
                var businessAddress = _settings?.Get("business_address") ?? "";
                var businessPhone   = _settings?.Get("business_phone");
                _pdfService.GeneratePurchaseReceipt(
                    path, purchase, purchase.Items, purchase.DamagedItems,
                    supplier, businessName, businessAddress, businessPhone,
                    _settings?.Get("business_gstin"),
                    _settings?.Get("business_state"),
                    _settings?.Get("bank_account_name"),
                    _settings?.Get("bank_account_number"),
                    _settings?.Get("bank_ifsc_code"));
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
                Verb = "open"
            });
            StatusMessage = $"📄 Opened: {filename}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Could not open file: {ex.Message}";
        }
    }
}
