using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data;
using ALBARQ.Data.Repositories;
using ALBARQ.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Desktop.ViewModels;

public partial class SalesListViewModel : ObservableObject
{
    private readonly ISaleRepository _salesRepo;
    private readonly ALBARQ.Services.Khata.KhataService? _khata;
    private readonly ALBARQ.Reports.Pdf.PdfReportService? _pdfService;
    private readonly ALBARQ.Services.IFbrService? _fbrService;
    private readonly ISettingsRepository? _settings;
    private readonly ALBARQ.Core.Interfaces.ILastSaleContext _lastSale;
    private readonly ILogger<SalesListViewModel>? _log;

    /// <summary>
    /// Phase BI Plus v5: raised when the user picks a sale and clicks Edit.
    /// The View handles this by launching a NewSaleView window in edit mode
    /// for the chosen sale.
    /// </summary>
    public event Action<int>? EditSaleRequested;

    [ObservableProperty] private ObservableCollection<Sale> _sales = new();
    [ObservableProperty] private DateTime _fromDate = DateTime.UtcNow.AddDays(-30);
    [ObservableProperty] private DateTime _toDate = DateTime.UtcNow;
    [ObservableProperty] private bool _showVoided;
    [ObservableProperty] private Sale? _selectedSale;
    [ObservableProperty] private string _statusMessage = "";

    public SalesListViewModel(
        ISaleRepository sales,
        ALBARQ.Services.Khata.KhataService? khata = null,
        ALBARQ.Reports.Pdf.PdfReportService? pdfService = null,
        ALBARQ.Services.IFbrService? fbrService = null,
        ISettingsRepository? settings = null,
        ALBARQ.Core.Interfaces.ILastSaleContext? lastSale = null,
        ILogger<SalesListViewModel>? log = null)
    {
        _salesRepo = sales;
        _khata = khata;
        _pdfService = pdfService;
        _fbrService = fbrService;
        _settings = settings;
        _lastSale = lastSale ?? new ALBARQ.Services.LastSaleContext();
        _log = log;
        _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await Task.Run(() =>
        {
            var list = ShowVoided
                ? _salesRepo.GetAllIncludingVoided(FromDate, ToDate).ToList()
                : _salesRepo.GetAll(FromDate, ToDate).ToList();
            // Phase L: bulk-load line items so the Sales Register's Items column
            // can show "Asian Toilet ×1, Sink ×2" instead of just blank cells.
            _salesRepo.LoadItemsForSales(list);
            Application.Current?.Dispatcher?.Invoke(() =>
            {
                Sales = new ObservableCollection<Sale>(list);
                StatusMessage = $"{Sales.Count} sale(s) in range. (Voided excluded: {!ShowVoided})";
            });
        });
    }

    partial void OnShowVoidedChanged(bool value) => _ = RefreshAsync();
    partial void OnFromDateChanged(DateTime value) => _ = RefreshAsync();
    partial void OnToDateChanged(DateTime value) => _ = RefreshAsync();

    /// <summary>
    /// Phase BI Plus v5: ask the View to open NewSaleView in edit mode for the
    /// selected sale. Lets the user fix wrong qty/rate/customer/discount/etc.
    /// Uses SaleRepository.Update which reverses the old stock contribution
    /// then applies the new contribution (stock delta).
    /// </summary>
    [RelayCommand]
    public void EditSelected()
    {
        if (SelectedSale == null)
        {
            StatusMessage = "Select a sale first.";
            return;
        }
        if (SelectedSale.StatusId == (int)DocumentStatus.Voided)
        {
            StatusMessage = "Cannot edit a voided sale — re-issue a new invoice instead.";
            return;
        }
        EditSaleRequested?.Invoke(SelectedSale.Id);
        StatusMessage = $"Editing {SelectedSale.BillNumber}…";
    }

    [RelayCommand]
    public void VoidSelected()
    {
        if (SelectedSale == null) { StatusMessage = "Select a sale first."; return; }
        if (SelectedSale.StatusId == (int)DocumentStatus.Voided)
        {
            StatusMessage = "This sale is already voided.";
            return;
        }

        var s = SelectedSale;
        var confirm = MessageBox.Show(
            $"VOID sale {s.BillNumber} for {s.CustomerName}?\n\n" +
            "This will:\n" +
            $"  • Restore {s.Items.Count} line(s) of stock\n" +
            $"  • Write off Rs.{s.BalanceDue:N2} customer balance (credit sale)\n" +
            "  • Dump a JSON backup of the sale to the trash folder\n" +
            "  • Mark the bill VOIDED (kept in history, no delete)\n\n" +
            "Continue?",
            "Confirm void sale",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var reason = $"Voided from sales list by user on {DateTime.UtcNow:yyyy-MM-dd HH:mm}";
        try
        {
            // Dump the sale to trash BEFORE voiding (so we have a copy of the original)
            try
            {
                ALBARQ.Desktop.Services.TrashService.Backup("Sale", s.Id, s);
            }
            catch { /* never let trash dump failure block a void */ }

            // Data layer now does the khata write-off itself (Q7 self-sufficient API)
            var ok = _salesRepo.Void(s.Id, reason);

            if (ok)
            {
                if (s.CustomerId.HasValue && s.BalanceDue > 0)
                {
                    StatusMessage = $"✅ Sale {s.BillNumber} voided. Stock restored, Rs.{s.BalanceDue:N2} customer balance written off (customer marked inactive).";
                }
                else
                {
                    StatusMessage = $"✅ Sale {s.BillNumber} voided. Stock restored.";
                }
            }
            else
            {
                StatusMessage = "Void returned false.";
            }
            _ = RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Void failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Phase B13: print the SELECTED sale as a PDF. Lets the user print any
    /// past invoice from the Sales Register (not just the one they just saved).
    /// Uses the same PdfReportService.GenerateSaleInvoice as NewSaleViewModel.
    /// </summary>
    [RelayCommand]
    public void PrintSelected()
    {
        if (SelectedSale == null) { StatusMessage = "Select a sale first to print it."; return; }
        if (_pdfService == null) { StatusMessage = "⚠️ PDF service not available."; return; }

        var s = SelectedSale;
        // Re-fetch with full line items (the grid row might be a flattened projection)
        var sale = _salesRepo.GetById(s.Id) ?? s;
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PDF document (*.pdf)|*.pdf",
                FileName = $"Invoice-{sale.BillNumber}-{DateTime.Now:yyyyMMdd-HHmmss}.pdf"
            };
            if (dlg.ShowDialog() != true) return;

            var customer = sale.CustomerId.HasValue
                ? new CustomerRepository(
                    ALBARQ.Desktop.App.Services.GetRequiredService<DbContext>(),
                    ALBARQ.Desktop.App.Services.GetRequiredService<ALBARQ.Core.Interfaces.IWaterTanksService>())
                    .GetWithBalance(sale.CustomerId.Value)
                : null;
            var fbr = _fbrService?.GetInvoiceFormat();
            var businessName = _settings?.Get("business_name") ?? "AL-BARQ Ceramics & Sanitary";
            var businessAddress = _settings?.Get("business_address") ?? "";
            var businessPhone = _settings?.Get("business_phone");
            var sellerNtn = _settings?.Get("seller_ntn");
            var sellerStrn = _settings?.Get("seller_strn");

            _pdfService.GenerateSaleInvoice(
                dlg.FileName, sale, sale.Items, customer,
                businessName, businessAddress, businessPhone,
                sellerNtn, sellerStrn, fbr,
                _settings?.Get("business_gstin"),
                _settings?.Get("business_state"),
                _settings?.Get("bank_account_name"),
                _settings?.Get("bank_account_number"),
                _settings?.Get("bank_ifsc_code"));
            StatusMessage = $"🖨 Printed invoice: {sale.BillNumber} — Rs.{sale.Total:N2}";
            _log?.LogInformation("PrintSelected: printed sale id={Id} bill={Bill}", sale.Id, sale.BillNumber);
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Print failed: {ex.Message}";
            _log?.LogError(ex, "PrintSelected FAILED for sale id={Id}", sale.Id);
        }
    }

    /// <summary>
    /// Phase O: double-click shortcut. Generates the invoice PDF to a temp
    /// file (no save dialog) and opens it in the user's default PDF viewer.
    /// Unlike PrintSelected, this is one-click — the user picked the sale
    /// when they double-clicked it, so they don't need to choose a filename.
    /// Sales don't auto-save a PDF (only purchases do) so we generate on demand.
    /// </summary>
    [RelayCommand]
    public void OpenInvoice()
    {
        if (SelectedSale == null) { StatusMessage = "Select a sale first."; return; }
        if (_pdfService == null) { StatusMessage = "⚠️ PDF service not available."; return; }

        var s = SelectedSale;
        var sale = _salesRepo.GetById(s.Id) ?? s;
        if (sale.Items.Count == 0)
        {
            StatusMessage = $"⚠️ No line items for {sale.BillNumber} — cannot render invoice.";
            return;
        }
        try
        {
            // Cache the generated invoice so re-opening the same sale is instant.
            // Key by bill number — bill numbers are unique and immutable.
            var invoicesFolder = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ALBARQ", "invoices");
            System.IO.Directory.CreateDirectory(invoicesFolder);
            var safeBill = sale.BillNumber.Replace("/", "-").Replace("\\", "-");
            var path = System.IO.Path.Combine(invoicesFolder, $"{safeBill}.pdf");

            var customer = sale.CustomerId.HasValue
                ? new CustomerRepository(
                    ALBARQ.Desktop.App.Services.GetRequiredService<DbContext>(),
                    ALBARQ.Desktop.App.Services.GetRequiredService<ALBARQ.Core.Interfaces.IWaterTanksService>())
                    .GetWithBalance(sale.CustomerId.Value)
                : null;
            var fbr = _fbrService?.GetInvoiceFormat();
            var businessName = _settings?.Get("business_name") ?? "AL-BARQ Ceramics & Sanitary";
            var businessAddress = _settings?.Get("business_address") ?? "";
            var businessPhone = _settings?.Get("business_phone");
            var sellerNtn = _settings?.Get("seller_ntn");
            var sellerStrn = _settings?.Get("seller_strn");

            _pdfService.GenerateSaleInvoice(
                path, sale, sale.Items, customer,
                businessName, businessAddress, businessPhone,
                sellerNtn, sellerStrn, fbr,
                _settings?.Get("business_gstin"),
                _settings?.Get("business_state"),
                _settings?.Get("bank_account_name"),
                _settings?.Get("bank_account_number"),
                _settings?.Get("bank_ifsc_code"));

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
                Verb = "open"
            });
            StatusMessage = $"📄 Opened invoice: {sale.BillNumber} — Rs.{sale.Total:N2}";
            _log?.LogInformation("OpenInvoice: opened sale id={Id} bill={Bill}", sale.Id, sale.BillNumber);
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Open invoice failed: {ex.Message}";
            _log?.LogError(ex, "OpenInvoice FAILED for sale id={Id}", sale.Id);
        }
    }
}
