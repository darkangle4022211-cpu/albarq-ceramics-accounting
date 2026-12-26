using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Models;
using ALBARQ.Core.Interfaces;
using ALBARQ.Data.Repositories;
using ALBARQ.Services;            // OcrResult
using ALBARQ.Services.TrueCost;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Desktop.ViewModels;

public partial class NewPurchaseViewModel : ObservableObject
{
    private readonly IPurchaseRepository _purchasesRepo;
    private readonly IItemRepository _itemsRepo;
    private readonly ISupplierRepository _suppliersRepo;
    private readonly TrueCostEngine _costEngine;
    private readonly ALBARQ.Reports.Pdf.PdfReportService? _pdfService;   // Phase C: PDF paper trail
    private readonly ALBARQ.Core.Interfaces.ISettingsRepository? _settings;
    private readonly ILogger<NewPurchaseViewModel>? _log;

    [ObservableProperty] private string _billNumber = "(auto)";
    [ObservableProperty] private DateTime _purchaseDate = DateTime.UtcNow;
    [ObservableProperty] private string _supplierName = "";
    [ObservableProperty] private int? _supplierId;
    [ObservableProperty] private int? _truckId;
    [ObservableProperty] private string? _truckNumber;
    [ObservableProperty] private string? _driverName;
    [ObservableProperty] private string? _billtyNumber;       // Phase B14: بِلٹی (driver's freight receipt)
    [ObservableProperty] private decimal _mazdooriAmount;     // Q2: per-purchase
    [ObservableProperty] private decimal _paraliAmount;       // Q2: per-purchase
    [ObservableProperty] private decimal _transportAmount;    // Q2: per-purchase
    [ObservableProperty] private decimal _damagedGoodsAmount; // Q2: per-purchase
    [ObservableProperty] private decimal _totalItemValue;
    [ObservableProperty] private decimal _grandTotal;
    [ObservableProperty] private string? _notes;

    // Phase AV: GST-style fields on the purchase form (printed on purchase bill header)
    [ObservableProperty] private decimal _sgstPercent;
    [ObservableProperty] private decimal _cgstPercent;
    [ObservableProperty] private decimal _igstPercent;
    [ObservableProperty] private bool _isInterstate;
    [ObservableProperty] private string? _shippingName;
    [ObservableProperty] private string? _shippingAddress;
    [ObservableProperty] private string? _shippingPhone;
    [ObservableProperty] private string? _shippingState;
    [ObservableProperty] private string? _shippingGstin;

    [ObservableProperty] private ObservableCollection<Item> _items = new();
    [ObservableProperty] private ObservableCollection<Supplier> _suppliers = new();
    [ObservableProperty] private ObservableCollection<PurchaseItemRow> _lines = new();
    [ObservableProperty] private ObservableCollection<DamagedItemRow> _damaged = new();
    [ObservableProperty] private Supplier? _selectedSupplier;
    [ObservableProperty] private bool _showEmptyStateHint;

    [ObservableProperty] private string _statusMessage = "";

    public NewPurchaseViewModel(
        IPurchaseRepository purchases,
        IItemRepository items,
        ISupplierRepository suppliers,
        TrueCostEngine costEngine,
        ALBARQ.Core.Interfaces.IWaterTanksService businessUnits,
        ALBARQ.Reports.Pdf.PdfReportService? pdfService = null,    // Phase C: PDF paper trail
        ALBARQ.Core.Interfaces.ISettingsRepository? settings = null, // Phase AV: read GST/bank from settings
        ILogger<NewPurchaseViewModel>? log = null)
    {
        _purchasesRepo = purchases;
        _itemsRepo = items;
        _suppliersRepo = suppliers;
        _costEngine = costEngine;
        _businessUnits = businessUnits;
        _pdfService = pdfService;
        _settings = settings;
        _log = log;
        _ = LoadLookupsAsync();
        Lines.CollectionChanged += Lines_CollectionChanged;
        Damaged.CollectionChanged += Damaged_CollectionChanged;
    }

    /// <summary>
    /// Phase B6+: called by MainWindow.RouteFromOcrScan after the user clicks
    /// "Open in New Purchase" on the OCR Scanner view. Pre-fills supplier name,
    /// bill number, date, grand total, and line items from the AI extraction.
    /// The user still reviews every field before saving — OCR is advisory only.
    /// </summary>
    public void LoadFromOcrResult(OcrResult result)
    {
        if (result == null) return;

        // Phase AX+: pre-fill every field the LLM could read, but only into
        // properties that exist on this VM. The purchase flow is simpler
        // than the sale flow — it doesn't have Discount/AmountPaid/Payment
        // properties (those are computed/stored on the bill after save).
        if (!string.IsNullOrWhiteSpace(result.SupplierName))
            SupplierName = result.SupplierName!;
        if (!string.IsNullOrWhiteSpace(result.BillNumber))
            BillNumber = result.BillNumber!;
        if (result.BillDate.HasValue)
            PurchaseDate = result.BillDate.Value;
        if (result.GrandTotal.HasValue)
            GrandTotal = result.GrandTotal.Value;
        if (!string.IsNullOrWhiteSpace(result.Notes)) Notes = result.Notes!;
        // Stash amount_paid + payment_method in the Notes field as a hint, so
        // the user sees it on the form even if the VM doesn't have a dedicated
        // property for it. Better than silently dropping the info.
        var extraBits = new List<string>();
        if (result.AmountPaid.HasValue && result.AmountPaid > 0)
            extraBits.Add($"[OCR: paid {result.AmountPaid:N2}]");
        if (!string.IsNullOrWhiteSpace(result.PaymentMethod))
            extraBits.Add($"[OCR: via {result.PaymentMethod}]");
        if (result.DiscountAmount.HasValue && result.DiscountAmount > 0)
            extraBits.Add($"[OCR: discount {result.DiscountAmount:N2}]");
        if (extraBits.Count > 0)
        {
            var hint = string.Join(" ", extraBits);
            Notes = string.IsNullOrEmpty(Notes) ? hint : $"{Notes}  {hint}";
        }

        // Pre-pend OCR line items to the existing Lines collection. The user can
        // delete duplicates / merge against existing items before save.
        // Phase AW+ OCR fix: use GetOrCreateByName so the purchase save doesn't
        // crash with FOREIGN KEY constraint failed if the slip mentions an item
        // that isn't in the catalogue yet. Same logic as NewSaleViewModel.
        var autoCreatedNames = new List<string>();
        foreach (var li in result.LineItems)
        {
            if (string.IsNullOrWhiteSpace(li.Name) || li.Quantity <= 0) continue;
            var match = _itemsRepo.FindByName(li.Name);
            if (match == null)
            {
                var rate = li.Rate > 0 ? li.Rate : (li.Quantity > 0 ? li.Total / li.Quantity : 0m);
                match = _itemsRepo.GetOrCreateByName(li.Name, rate);
                autoCreatedNames.Add(li.Name);
                Items = new ObservableCollection<Item>(_itemsRepo.GetAll());
            }
            var row = new PurchaseItemRow
            {
                Sequence = Lines.Count,
                SelectedItem = match,
                Quantity = li.Quantity,
                Unit = string.IsNullOrWhiteSpace(li.Unit) ? "pcs" : li.Unit,
                PurchaseRate = li.Rate > 0 ? li.Rate : match.WeightedCostA,
                ItemName = li.Name
            };
            row.Recalculate();
            Lines.Add(row);
        }
        Recalculate();
        var msg = $"📷 Pre-filled from OCR scan: {result.LineItems.Count} line item(s). Review before saving.";
        if (autoCreatedNames.Count > 0)
        {
            var preview = autoCreatedNames.Count <= 3
                ? string.Join(", ", autoCreatedNames)
                : string.Join(", ", autoCreatedNames.Take(3)) + $" and {autoCreatedNames.Count - 3} more";
            msg += $"\nℹ Auto-created {autoCreatedNames.Count} new item(s): {preview}. " +
                   "Set the right cost + rate in Stock → Edit later.";
        }
        StatusMessage = msg;
    }

    private readonly ALBARQ.Core.Interfaces.IWaterTanksService _businessUnits;

    // When Items is set (replaced after async load), recompute the empty-state hint.
    partial void OnItemsChanged(ObservableCollection<Item> value) => ShowEmptyStateHint = (value == null || value.Count == 0);

    private void Lines_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
            foreach (PurchaseItemRow row in e.NewItems)
                row.PropertyChanged += Line_PropertyChanged;
        if (e.OldItems != null)
            foreach (PurchaseItemRow row in e.OldItems)
                row.PropertyChanged -= Line_PropertyChanged;
        Recalculate();
    }

    private void Damaged_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
            foreach (DamagedItemRow row in e.NewItems)
                row.PropertyChanged += Damaged_PropertyChanged;
        if (e.OldItems != null)
            foreach (DamagedItemRow row in e.OldItems)
                row.PropertyChanged -= Damaged_PropertyChanged;
        Recalculate();
    }

    private void Line_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PurchaseItemRow.Quantity)
            or nameof(PurchaseItemRow.PurchaseRate)
            or nameof(PurchaseItemRow.SelectedItem)
            or nameof(PurchaseItemRow.GradeId))
        {
            Recalculate();
        }
    }

    private void Damaged_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DamagedItemRow.Quantity)
            or nameof(DamagedItemRow.Rate)
            or nameof(DamagedItemRow.SelectedItem))
        {
            Recalculate();
        }
    }

    private async Task LoadLookupsAsync()
    {
        try
        {
            var its = await System.Threading.Tasks.Task.Run(() => _itemsRepo.GetAll().ToList());
            var sups = await System.Threading.Tasks.Task.Run(() => _suppliersRepo.GetAll().ToList());
            // Q-locked: business unit filter — only show items for the active unit
            its = _businessUnits.FilterByUnit(its, i => i.BusinessUnitId).ToList();
            // Phase I QA bug fix: in non-WPF hosts (DiagTest console runner, headless tests)
            // Application.Current is null and the dispatcher.Invoke would silently no-op,
            // leaving Items empty. Fall through to the direct assignment so the VM is
            // usable in tests AND in production. Production still gets the dispatcher hop
            // because Application.Current is non-null there.
            var app = System.Windows.Application.Current;
            if (app?.Dispatcher != null)
            {
                if (app.Dispatcher.CheckAccess())
                {
                    Items = new ObservableCollection<Item>(its);
                    Suppliers = new ObservableCollection<Supplier>(sups);
                }
                else
                {
                    app.Dispatcher.Invoke(() =>
                    {
                        Items = new ObservableCollection<Item>(its);
                        Suppliers = new ObservableCollection<Supplier>(sups);
                    });
                }
            }
            else
            {
                // No WPF dispatcher — direct assignment is safe (test/headless context)
                Items = new ObservableCollection<Item>(its);
                Suppliers = new ObservableCollection<Supplier>(sups);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"NewPurchaseViewModel.LoadLookupsAsync failed: {ex}");
        }
    }

    [RelayCommand] public void AddLine() { var row = new PurchaseItemRow { Sequence = Lines.Count }; Lines.Add(row); Recalculate(); }
    [RelayCommand] public void RemoveLine(PurchaseItemRow? row) { if (row != null) { Lines.Remove(row); Recalculate(); } }
    [RelayCommand] public void AddDamaged() { var row = new DamagedItemRow { DispositionId = (int)DamageDisposition.WriteOff }; Damaged.Add(row); Recalculate(); }
    [RelayCommand] public void RemoveDamaged(DamagedItemRow? row) { if (row != null) { Damaged.Remove(row); Recalculate(); } }

    // Phase B6+: OCR / Smart Parse removed from this view. The dedicated "OCR Scanner"
    // sidebar entry now handles bill images and routes the parsed data to the right form.

    [RelayCommand]
    public void OnItemSelected(PurchaseItemRow? row)
    {
        if (row?.SelectedItem != null)
        {
            row.PurchaseRate = row.GradeId == 1 ? row.SelectedItem.WeightedCostA : row.SelectedItem.WeightedCostB;
            if (row.PurchaseRate == 0) row.PurchaseRate = row.GradeId == 1 ? row.SelectedItem.SaleRateA * 0.75m : row.SelectedItem.SaleRateB * 0.75m;
            row.Unit = row.SelectedItem.Unit;
            row.ItemName = row.SelectedItem.Name;
            row.ItemColor = row.SelectedItem.Color ?? "";
            row.Recalculate();
        }
        Recalculate();
    }

    [RelayCommand]
    public void OnDamagedItemSelected(DamagedItemRow? row)
    {
        if (row?.SelectedItem != null)
        {
            row.Rate = row.SelectedItem.WeightedCostA;
            if (row.Rate == 0) row.Rate = row.SelectedItem.SaleRateA * 0.75m;
            row.ItemName = row.SelectedItem.Name;
        }
        Recalculate();
    }

    partial void OnMazdooriAmountChanged(decimal value) => Recalculate();
    partial void OnParaliAmountChanged(decimal value) => Recalculate();
    partial void OnTransportAmountChanged(decimal value) => Recalculate();
    partial void OnDamagedGoodsAmountChanged(decimal value) => Recalculate();
    partial void OnSelectedSupplierChanged(Supplier? value)
    {
        if (value != null) SupplierName = value.Name;
    }

    private void Recalculate()
    {
        // Q2: per-purchase expenses (mazdoori, parali, transport, damaged) feed true cost
        TotalItemValue = Lines.Sum(l => l.Quantity * l.PurchaseRate);
        DamagedGoodsAmount = Damaged.Sum(d => d.Quantity * d.Rate);  // auto-fill from damaged items
        GrandTotal = TotalItemValue + MazdooriAmount + ParaliAmount + TransportAmount + DamagedGoodsAmount;

        // True cost preview
        var totalExpenses = MazdooriAmount + ParaliAmount + TransportAmount + DamagedGoodsAmount;
        if (TotalItemValue > 0)
        {
            foreach (var line in Lines)
            {
                decimal itemValue = line.Quantity * line.PurchaseRate;
                line.ExpenseShare = totalExpenses > 0 ? (itemValue / TotalItemValue) * totalExpenses : 0;
                line.TrueCost = line.Quantity > 0 ? line.PurchaseRate + (line.ExpenseShare / line.Quantity) : line.PurchaseRate;
            }
        }
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        // Phase BI Plus v20 (OcrRouteFix): also log via Serilog directly so
        // we can spot if the user is hitting the OLD path. New purchase UI
        // (v20) routes through QuickReceiveStockViewModel.SaveAsync instead.
        // If a SaveAsync entry appears here, the user is on the legacy form
        // (most likely via OCR scan) and that path has no v20 auto-fill /
        // auto-create-category safety nets — a likely cause of "Save Purchase
        // not working" reports.
        _log?.LogInformation(
            "[NewPurchaseViewModel] SaveAsync START (LEGACY path): Lines={Lines} Supplier='{Sup}' Billty='{B}' GrandTotal={GT}",
            Lines.Count, SupplierName, BilltyNumber, GrandTotal);

        if (Lines.Count == 0)
        {
            // Phase C3: guard against no-UI callers (tests, headless hosts). If no
            // Application.Current is available, MessageBox.Show would block forever
            // waiting for a dispatcher pump. Log + return instead.
            if (System.Windows.Application.Current != null)
                MessageBox.Show("Add at least one item before saving.", "No items", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                _log?.LogWarning("SaveAsync: no items and no UI available — silently returning");
            return;
        }

        var purchase = new Purchase
        {
            PurchaseDate = PurchaseDate,
            SupplierId = SupplierId,
            SupplierName = string.IsNullOrEmpty(SupplierName) ? "Unknown" : SupplierName,
            TruckId = TruckId,
            TruckNumber = TruckNumber,
            DriverName = DriverName,
            BilltyNumber = string.IsNullOrWhiteSpace(BilltyNumber) ? null : BilltyNumber.Trim(),  // Phase B14
            MazdooriAmount = MazdooriAmount,
            ParaliAmount = ParaliAmount,
            TransportAmount = TransportAmount,
            DamagedGoodsAmount = DamagedGoodsAmount,
            // Phase AV: GST split + shipping fields
            SgstPercent = SgstPercent,
            CgstPercent = CgstPercent,
            IgstPercent = IgstPercent,
            IsInterstate = IsInterstate,
            ShippingName = ShippingName,
            ShippingAddress = ShippingAddress,
            ShippingPhone = ShippingPhone,
            ShippingState = ShippingState,
            ShippingGstin = ShippingGstin,
            BusinessUnitId = 1,
            Notes = Notes
            // Phase B6+: ScannedImagePath removed (OCR lives in its own view now).
        };

        foreach (var row in Lines)
        {
            if (row.SelectedItem == null) continue;
            purchase.Items.Add(new PurchaseItem
            {
                ItemId = row.SelectedItem.Id,
                ItemName = row.ItemName,
                Color = row.SelectedItem.Color,
                GradeId = row.GradeId,
                Quantity = row.Quantity,
                Unit = row.Unit,
                PurchaseRate = row.PurchaseRate,
                TrueCost = row.TrueCost,
                ExpenseShare = row.ExpenseShare,
                // Phase AV: snapshot HSN + MRP from selected item
                HsnCode = row.SelectedItem.HsnCode,
                Mrp = row.GradeId == 1 ? row.SelectedItem.MrpA : row.SelectedItem.MrpB
            });
        }

        // Q3: damaged items — owner-decides-per-item
        foreach (var d in Damaged)
        {
            purchase.DamagedItems.Add(new DamagedItem
            {
                ItemId = d.SelectedItem?.Id,
                ItemName = d.ItemName,
                Quantity = d.Quantity,
                Rate = d.Rate,
                DispositionId = d.DispositionId,
                Reason = d.Reason
            });
        }

        // Q2: compute true cost BEFORE save (engine handles expense distribution)
        _costEngine.ComputeTrueCost(purchase);
        Recalculate();

        var id = await Task.Run(() => _purchasesRepo.Insert(purchase));
        purchase.Id = id;
        _log?.LogInformation("SaveAsync: PurchaseRepository.Insert returned id={Id} bill={Bill}", id, purchase.BillNumber);

        // Phase C: replace JSON snapshot with PDF receipt. Same folder,
        // same naming pattern (%LOCALAPPDATA%\ALBARQ\purchases\YYYY-MM-DD_P-000001.pdf).
        // Primary storage is still the encrypted DB — this is a printable paper trail
        // the user can attach to emails, hand to the driver, or file with supplier bills.
        var folderPath = TryWritePurchasePdf(purchase);
        if (!string.IsNullOrEmpty(folderPath))
        {
            _log?.LogInformation("SaveAsync: wrote PDF receipt at {Path}", folderPath);
        }

        if (System.Windows.Application.Current != null)
        {
            MessageBox.Show(
                $"✅ Purchase saved: {purchase.BillNumber}\n\n" +
                $"True cost computed for {purchase.Items.Count} item(s).\n" +
                $"Grand total: Rs.{purchase.GrandTotal:N2}\n\n" +
                (string.IsNullOrEmpty(folderPath) ? "" : $"📁 Folder copy: {folderPath}\n") +
                "\nClick 📜 Purchases (sidebar) to see it in the list.",
                "Purchase Saved",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            // Phase C3: headless host (test). Log instead of MessageBox.
            _log?.LogInformation("SaveAsync: PDF={Folder} bill={Bill}", folderPath, purchase.BillNumber);
        }
        Reset();
    }

    /// <summary>
    /// Phase C: generate a PDF receipt for the purchase and save it to
    /// %LOCALAPPDATA%\ALBARQ\purchases\YYYY-MM-DD_P-000001.pdf. Best-effort —
    /// if the PDF service is unavailable (DI didn't inject one, e.g. in tests)
    /// or the write fails, the DB save is still the primary record. Returns the
    /// file path on success, null on failure.
    /// </summary>
    private string? TryWritePurchasePdf(Purchase purchase)
    {
        if (_pdfService == null)
        {
            _log?.LogDebug("TryWritePurchasePdf: no PdfReportService injected — skipping PDF");
            return null;
        }
        try
        {
            var folder = Path.Combine(ALBARQ.Desktop.App.AppDataPath, "purchases");
            Directory.CreateDirectory(folder);
            // Filename: 2026-06-20_P-000001.pdf — sortable by date in File Explorer.
            var safeBill = purchase.BillNumber.Replace("/", "-").Replace("\\", "-");
            var filename = $"{purchase.PurchaseDate:yyyy-MM-dd}_{safeBill}.pdf";
            var path = Path.Combine(folder, filename);

            // Resolve supplier (for phone display on receipt) and the business name
            // (for the brand header). Settings repository lives behind PurchaseService,
            // so we just look it up by id if we have one.
            Supplier? supplier = null;
            if (purchase.SupplierId is int sid)
            {
                supplier = Suppliers.FirstOrDefault(s => s.Id == sid);
            }
            var businessName = string.IsNullOrWhiteSpace(purchase.Notes) ? "AL-BARQ Ceramics & Sanitary" : "AL-BARQ Ceramics & Sanitary";
            // Phase C note: brand info is hard-coded in the PDF for now. When we wire
            // a Settings → business profile UI, this should read from the same store.

            // Phase AV: pull GST header + bank details from settings (same store as New Sale)
            var businessAddress    = _settings?.Get("business_address") ?? "";
            var businessPhone      = _settings?.Get("business_phone");
            var businessGstin      = _settings?.Get("business_gstin");
            var businessState      = _settings?.Get("business_state");
            var bankAccountName    = _settings?.Get("bank_account_name");
            var bankAccountNumber  = _settings?.Get("bank_account_number");
            var bankIfscCode       = _settings?.Get("bank_ifsc_code");

            _pdfService.GeneratePurchaseReceipt(
                outputPath: path,
                purchase: purchase,
                items: purchase.Items,
                damaged: purchase.DamagedItems,
                supplier: supplier,
                businessName: businessName,
                businessAddress: businessAddress,
                businessPhone: businessPhone,
                businessGstin: businessGstin,
                businessState: businessState,
                bankAccountName: bankAccountName,
                bankAccountNumber: bankAccountNumber,
                bankIfscCode: bankIfscCode);

            return path;
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "TryWritePurchasePdf failed for bill {Bill}", purchase.BillNumber);
            return null;
        }
    }

    private void Reset()
    {
        Lines.Clear(); Damaged.Clear();
        MazdooriAmount = ParaliAmount = TransportAmount = DamagedGoodsAmount = 0;
        GrandTotal = TotalItemValue = 0;
        SupplierName = ""; SupplierId = null; Notes = null;
        BilltyNumber = null;  // Phase B14
        PurchaseDate = DateTime.UtcNow;
        BillNumber = "(auto)";
    }
}

public partial class PurchaseItemRow : ObservableObject
{
    [ObservableProperty] private int _sequence;
    [ObservableProperty] private Item? _selectedItem;
    [ObservableProperty] private string _itemName = "";
    [ObservableProperty] private string _itemColor = "";
    [ObservableProperty] private int _gradeId = 1;
    // Phase B19: default to 1 instead of 0 — the user complained that
    // an empty grid row shows 0.00 Qty and they have to remember to type
    // a quantity every time. 1 is the common case and safer than 0 (a 0-qty
    // line silently saves as a free line item).
    [ObservableProperty] private decimal _quantity = 1m;
    [ObservableProperty] private string _unit = "pcs";
    [ObservableProperty] private decimal _purchaseRate;
    [ObservableProperty] private decimal _expenseShare;   // Q2: portion of bill expenses absorbed
    [ObservableProperty] private decimal _trueCost;        // Q2: per-unit AFTER expense distribution
    [ObservableProperty] private decimal _lineTotal;       // helper for the form

    partial void OnQuantityChanged(decimal v)
    {
        // Phase B19: default to 1 the first time the user enters a value (or when
        // they click ➕ Add Item). Without this the row says 0.00 and the user
        // has to remember to type a quantity — easy to overlook and save a 0-qty line.
        Recalculate();
        // OnPropertyChanged for the computed markup so the column refreshes.
        OnPropertyChanged(nameof(SaleMarkupDisplay));
    }
    partial void OnPurchaseRateChanged(decimal v)
    {
        Recalculate();
        OnPropertyChanged(nameof(SaleMarkupDisplay));
    }

    /// <summary>
    /// Phase B19: computed per-row margin column — (SaleRate − Rate) ÷ Rate, as a %.
    /// Shown in the "📈 Markup" column so the user can see at a glance whether
    /// THIS batch will be profitable. Returns "" when no item picked or
    /// rate is 0 (avoid div-by-zero / blank noise).
    /// </summary>
    public string SaleMarkupDisplay
    {
        get
        {
            if (SelectedItem == null || PurchaseRate <= 0) return "";
            var saleRate = GradeId == 1 ? SelectedItem.SaleRateA : SelectedItem.SaleRateB;
            if (saleRate <= 0) return "";
            var markup = (saleRate - PurchaseRate) / PurchaseRate * 100m;
            return $"{markup:+0.0;-0.0;0.0}%";
        }
    }

    /// <summary>
    /// Phase B16: when the user picks a product from the dropdown, auto-fill the
    /// row's Color and PurchaseRate from the item's stock values. Mirrors
    /// NewSaleViewModel.OnSelectedProductChanged — without this, the user has
    /// to type Color and Rate by hand for every line (the user complained about
    /// exactly this on 2026-06-20 — "it's not showing the rest of the data").
    ///
    /// A-grade is the default (GradeId=1); user can flip to B-grade to re-fill
    /// the rate from SaleRateB via OnGradeIdChanged below.
    /// </summary>
    partial void OnSelectedItemChanged(Item? value)
    {
        if (value == null) return;
        ItemName = value.Name ?? "";
        ItemColor = value.Color ?? "";
        Unit = string.IsNullOrWhiteSpace(value.Unit) ? "pcs" : value.Unit;
        // Default A-grade purchase rate from the item's sale_rate_a (the rate the
        // shop charges customers — when the supplier quoted the same product at the
        // same grade, that's the most likely starting point for the next purchase).
        // B-grade is handled separately via OnGradeIdChanged.
        if (GradeId == 1) PurchaseRate = value.SaleRateA;
        else PurchaseRate = value.SaleRateB;
        Recalculate();
    }

    /// <summary>
    /// Phase B16: when the user flips grade (A ↔ B), re-fill the PurchaseRate
    /// from the matching SaleRate on the selected item so the price tracks
    /// the grade the user actually bought at this time.
    /// </summary>
    partial void OnGradeIdChanged(int value)
    {
        if (SelectedItem == null) return;
        PurchaseRate = value == 1 ? SelectedItem.SaleRateA : SelectedItem.SaleRateB;
        Recalculate();
    }

    public void Recalculate()
    {
        LineTotal = Quantity * PurchaseRate;
        // TrueCost is computed by the engine, not locally
    }
}

public partial class DamagedItemRow : ObservableObject
{
    [ObservableProperty] private Item? _selectedItem;
    [ObservableProperty] private string _itemName = "";
    [ObservableProperty] private string _itemColor = "";       // Phase B16: auto-fill from item
    [ObservableProperty] private int _gradeId = 1;             // Phase B16: track grade for cost lookup
    [ObservableProperty] private decimal _quantity;
    [ObservableProperty] private decimal _rate;
    [ObservableProperty] private int _dispositionId = 1;  // 1=WriteOff, 2=BGrade
    [ObservableProperty] private string? _reason;
    [ObservableProperty] private decimal _valueLost;       // = Quantity * Rate

    partial void OnQuantityChanged(decimal v) => Recalculate();
    partial void OnRateChanged(decimal v) => Recalculate();

    /// <summary>
    /// Phase B16: when the user picks a damaged item from stock, fill the
    /// name/color/unit/rate from the stock item's values. Same pattern as
    /// PurchaseItemRow.OnSelectedItemChanged.
    /// </summary>
    partial void OnSelectedItemChanged(Item? value)
    {
        if (value == null) return;
        ItemName = value.Name ?? "";
        ItemColor = value.Color ?? "";
        // Default the damaged-goods rate to the item's A-grade cost — the
        // owner can override if the actual write-off value was different.
        Rate = GradeId == 1 ? value.SaleRateA : value.SaleRateB;
        Recalculate();
    }

    public void Recalculate()
    {
        ValueLost = Quantity * Rate;
    }
}
