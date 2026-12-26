using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data;
using ALBARQ.Data.Repositories;
using ALBARQ.Services;
using ALBARQ.Services.TrueCost;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase B8+: New Sale form with multi-line support, keeping the simplified UX.
/// The user types product + qty + rate for ONE line, clicks ➕ Add Line, the line
/// drops into the list below, the form clears for the next line. Grand total at
/// the bottom shows the sum of every line. 💾 Save Invoice commits all lines as a
/// single Sale with multiple SaleItem rows. 🖨 Print Invoice generates a PDF from
/// the just-saved sale. 🔄 New Invoice clears everything for the next customer.
/// </summary>
public partial class NewSaleViewModel : ObservableObject
{
    private readonly ISaleRepository _salesRepo;
    private readonly IItemRepository _itemsRepo;
    private readonly ALBARQ.Core.Interfaces.IWaterTanksService _businessUnits;
    private readonly ALBARQ.Reports.Pdf.PdfReportService? _pdfService;
    private readonly ALBARQ.Services.IFbrService? _fbrService;
    private readonly ISettingsRepository? _settings;
    private readonly ALBARQ.Core.Interfaces.ILastSaleContext _lastSale;
    private readonly ILogger<NewSaleViewModel>? _log;
    private int _lastSavedSaleId;

    /// <summary>Phase BI Plus v5: when > 0, the form is editing an existing sale
    /// instead of creating a new one. SaveAsync calls SaleRepository.Update
    /// instead of Insert in this case, which reverses the old stock contribution
    /// then applies the new contribution.</summary>
    [ObservableProperty] private int _currentSaleId;
    [ObservableProperty] private bool _isEditingExisting;
    [ObservableProperty] private string _editModeBanner = "";

    // ---- Header ----
    [ObservableProperty] private string _billNumber = "(auto)";
    [ObservableProperty] private DateTime _saleDate = DateTime.UtcNow;
    [ObservableProperty] private string _statusMessage = "";

    // ---- Current line (form input) ----
    [ObservableProperty] private ObservableCollection<Item> _items = new();
    [ObservableProperty] private Item? _selectedProduct;
    [ObservableProperty] private string _selectedProductSearchText = "";  // Phase B10: live text from ComboBox
    [ObservableProperty] private string _productColor = "";
    [ObservableProperty] private int _gradeId = 1;             // 1 = A, 2 = B
    [ObservableProperty] private decimal _quantity = 1;
    [ObservableProperty] private decimal _saleRate;
    [ObservableProperty] private decimal _currentLineTotal;    // = Quantity × SaleRate (live)

    // ---- Phase AW+: stock validation (live warning + AddLine / SaveAsync guard) ----
    [ObservableProperty] private string _stockAvailableDisplay = "";
    [ObservableProperty] private string _stockWarning = "";
    public bool HasStockWarning => !string.IsNullOrEmpty(StockWarning);
    public System.Windows.Visibility StockWarningVisibility => HasStockWarning ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility StockBadgeVisibility => string.IsNullOrEmpty(StockAvailableDisplay) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    // ---- Added lines (committed to the running sale) ----
    [ObservableProperty] private ObservableCollection<SaleItemRow> _lines = new();
    [ObservableProperty] private decimal _grandTotal;          // = sum(Lines.LineTotal) + CurrentLineTotal (live)

    // ---- Customer (optional — defaults to "Cash Sale") ----
    [ObservableProperty] private string _customerName = "Cash Sale";

    // ---- Phase AV: GST-style invoice fields on the sale form ----
    [ObservableProperty] private decimal _discountPercent;
    [ObservableProperty] private decimal _discountAmount;
    [ObservableProperty] private decimal _sgstPercent;
    [ObservableProperty] private decimal _cgstPercent;
    [ObservableProperty] private decimal _igstPercent;
    [ObservableProperty] private bool _isInterstate;
    /// <summary>Editable override; if null/empty the customer's saved GSTIN is used at save time.</summary>
    [ObservableProperty] private string? _customerGstin;
    /// <summary>Editable override; if null/empty the customer's saved State is used.</summary>
    [ObservableProperty] private string? _customerState;
    // Shipping fields (Bill To ≠ Shipping To)
    [ObservableProperty] private string? _shippingName;
    [ObservableProperty] private string? _shippingAddress;
    [ObservableProperty] private string? _shippingPhone;
    [ObservableProperty] private string? _shippingState;
    [ObservableProperty] private string? _shippingGstin;

    public NewSaleViewModel(
        ISaleRepository sales,
        IItemRepository items,
        ICustomerRepository customers,
        TrueCostEngine costEngine,
        ALBARQ.Core.Interfaces.IWaterTanksService businessUnits,
        ALBARQ.Reports.Pdf.PdfReportService? pdfService = null,
        ALBARQ.Services.IFbrService? fbrService = null,
        ISettingsRepository? settings = null,
        ALBARQ.Core.Interfaces.ILastSaleContext? lastSale = null,
        ILogger<NewSaleViewModel>? log = null)
    {
        _salesRepo = sales;
        _itemsRepo = items;
        _businessUnits = businessUnits;
        _pdfService = pdfService;
        _fbrService = fbrService;
        _settings = settings;
        _lastSale = lastSale ?? new ALBARQ.Services.LastSaleContext();  // Phase B13: fallback if DI not wired
        _log = log;
        _ = LoadItemsAsync();
        Recalculate();
    }

    public async Task LoadItemsAsync()
    {
        try
        {
            var its = await Task.Run(() => _itemsRepo.GetAll().ToList());
            // Q-locked: only show items for the active business.
            its = _businessUnits.FilterByUnit(its, i => i.BusinessUnitId).ToList();
            Items = new ObservableCollection<Item>(its);
        }
        catch (Exception ex)
        {
            StatusMessage = $"⚠️ Could not load products: {ex.Message}";
        }
    }

    /// <summary>
    /// Phase BI Plus v5: load an existing sale into the form for re-editing.
    /// Populates the header fields + lines so the user can adjust qty/rate/
    /// customer/discount and Save to update the sale + stock in place.
    /// </summary>
    public async Task LoadSaleForEditAsync(int saleId)
    {
        try
        {
            var sale = await Task.Run(() => _salesRepo.GetById(saleId));
            if (sale == null)
            {
                StatusMessage = $"❌ Sale #{saleId} not found.";
                return;
            }
            CurrentSaleId = sale.Id;
            IsEditingExisting = true;
            EditModeBanner = $"Editing {sale.BillNumber} — change anything and Save to update stock + customer balance.";
            BillNumber = sale.BillNumber;
            SaleDate = sale.SaleDate;
            CustomerName = sale.CustomerName ?? "Cash Sale";
            DiscountAmount = sale.DiscountAmount;
            DiscountPercent = sale.DiscountPercent;
            SgstPercent = sale.SgstPercent;
            CgstPercent = sale.CgstPercent;
            IgstPercent = sale.IgstPercent;
            IsInterstate = sale.IsInterstate;
            ShippingName = sale.ShippingName;
            ShippingAddress = sale.ShippingAddress;
            ShippingPhone = sale.ShippingPhone;
            ShippingState = sale.ShippingState;
            ShippingGstin = sale.ShippingGstin;

            // Load items into the Lines collection
            Lines.Clear();
            foreach (var li in sale.Items)
            {
                var item = Items.FirstOrDefault(i => i.Id == li.ItemId);
                Lines.Add(new SaleItemRow
                {
                    SelectedItem = item,
                    ItemName = li.ItemName,
                    ItemColor = li.Color ?? "",
                    GradeId = li.GradeId,
                    Quantity = li.Quantity,
                    Unit = li.Unit,
                    CostAtSale = li.CostAtSale,
                    SaleRate = li.SaleRate,
                    LineDiscount = li.LineDiscount,
                    HsnCode = li.HsnCode ?? "",
                    Mrp = li.Mrp,
                    Sequence = li.Sequence
                });
            }
            Recalculate();
            StatusMessage = $"📝 Loaded {sale.BillNumber} — {Lines.Count} line(s). Edit and Save.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Could not load sale #{saleId}: {ex.Message}";
        }
    }

    // ---- Live update wiring for the CURRENT line ----
    // NOTE: OnSelectedProductChanged is declared lower (with the other partial method
    // hooks) so that it can also call RefreshStockInfo after the original ProductColor/
    // SaleRate setup.

    /// <summary>
    /// Phase B10: when the user types in the Product Name ComboBox (it's editable
    /// for search-as-you-type), the typed text alone does NOT set SelectedProduct.
    /// This method is called from the ComboBox's TextChanged event so we can
    /// auto-pick the item when the typed text exactly matches (or fuzzy-matches)
    /// a product name. Without this, the user thinks the form is "filled in" but
    /// the save silently fails because SelectedProduct is null.
    /// </summary>
    public void TryMatchTypedProduct()
    {
        if (SelectedProduct != null) return;   // already selected from the dropdown
        var typed = (SelectedProductSearchText ?? "").Trim();
        if (string.IsNullOrWhiteSpace(typed)) return;

        // Exact match first (case-insensitive).
        var match = Items.FirstOrDefault(i =>
            string.Equals(i.Name, typed, StringComparison.OrdinalIgnoreCase));
        // Fuzzy: typed text is a substring of an item name, or vice-versa.
        match ??= Items.FirstOrDefault(i =>
            !string.IsNullOrEmpty(i.Name) && (
                i.Name.Contains(typed, StringComparison.OrdinalIgnoreCase) ||
                typed.Contains(i.Name, StringComparison.OrdinalIgnoreCase)));
        if (match != null)
        {
            SelectedProduct = match;
            StatusMessage = $"✅ Auto-selected '{match.Name}' from your stock (matched your typed text).";
        }
        else
        {
            StatusMessage = "⚠ No product matches that name. Click the dropdown to pick one, " +
                            "or click 🆕 New Item on the Stock page to add it first.";
        }
    }

    partial void OnGradeIdChanged(int value)
    {
        if (SelectedProduct == null) return;
        SaleRate = value == 1 ? SelectedProduct.SaleRateA : SelectedProduct.SaleRateB;
        Recalculate();
        RefreshStockInfo();
    }

    partial void OnQuantityChanged(decimal value)
    {
        Recalculate();
        RefreshStockInfo();
    }
    partial void OnSaleRateChanged(decimal value) => Recalculate();
    partial void OnSelectedProductChanged(Item? value)
    {
        if (value == null) return;
        ProductColor = value.Color ?? "";
        SaleRate = GradeId == 1 ? value.SaleRateA : value.SaleRateB;
        // Fallback: derive from cost + markup if no SaleRate set.
        if (SaleRate <= 0 && value.WeightedCostA > 0)
        {
            var markupA = value.MarkupPercentA ?? 0m;
            var markupB = value.MarkupPercentB ?? markupA;
            var markup = GradeId == 1 ? markupA : markupB;
            var cost = GradeId == 1 ? value.WeightedCostA : value.WeightedCostB;
            SaleRate = Math.Round(cost * (1 + markup / 100m), 2);
        }
        Recalculate();
        RefreshStockInfo();
    }
    partial void OnLinesChanged(ObservableCollection<SaleItemRow> value)
    {
        if (value == null) return;
        value.CollectionChanged += Lines_CollectionChanged;
        Recalculate();
    }

    private void Lines_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Recalculate();
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(LinesVisibility));
        RefreshStockInfo();
    }

    /// <summary>
    /// Phase AW+: stock available for the selected product+grade after subtracting
    /// any already-added lines in the current invoice (Lines). Returns 0 if no
    /// product is selected.
    /// </summary>
    private decimal CurrentAvailableStock
    {
        get
        {
            if (SelectedProduct == null) return 0m;
            var totalGradeStock = GradeId == 1 ? SelectedProduct.StockQtyA : SelectedProduct.StockQtyB;
            var reservedInLines = Lines
                .Where(l => l.SelectedItem != null
                         && l.SelectedItem.Id == SelectedProduct.Id
                         && l.GradeId == GradeId)
                .Sum(l => l.Quantity);
            return totalGradeStock - reservedInLines;
        }
    }

    /// <summary>
    /// Phase AW+: refresh the StockAvailableDisplay badge + StockWarning text.
    /// Called whenever product, grade, quantity, or lines change.
    /// </summary>
    private void RefreshStockInfo()
    {
        if (SelectedProduct == null)
        {
            StockAvailableDisplay = "";
            StockWarning = "";
            OnPropertyChanged(nameof(HasStockWarning));
            OnPropertyChanged(nameof(StockWarningVisibility));
            OnPropertyChanged(nameof(StockBadgeVisibility));
            return;
        }
        var avail = CurrentAvailableStock;
        var gradeLabel = GradeId == 1 ? "A" : "B";
        StockAvailableDisplay = $"📦 Available: {avail:N2} {SelectedProduct.Unit} (Grade {gradeLabel})";
        if (Quantity > avail)
        {
            StockWarning = $"⚠️ Not enough stock — you typed {Quantity:N2} but only {avail:N2} {SelectedProduct.Unit} available in Grade {gradeLabel}. " +
                          (avail > 0
                              ? $"Reduce quantity to {avail:N2} or pick a different grade."
                              : "No stock left in this grade — switch to a different grade or receive new stock first.");
        }
        else
        {
            StockWarning = "";
        }
        OnPropertyChanged(nameof(HasStockWarning));
        OnPropertyChanged(nameof(StockWarningVisibility));
    }

    /// <summary>Phase B8+: shown in XAML to reveal the "Added Lines" panel only when ≥1 line.</summary>
    public bool HasLines => Lines.Count > 0;
    public Visibility LinesVisibility => HasLines ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Live recompute. The "current line total" is the form's Qty × Rate. The grand
    /// total is the sum of every added line's line-total PLUS the current line total,
    /// so the big number updates the moment the user types or adds/removes a line.
    /// </summary>
    private void Recalculate()
    {
        CurrentLineTotal = Math.Round(Quantity * SaleRate, 2);
        GrandTotal = Math.Round(Lines.Sum(l => l.LineTotal) + CurrentLineTotal, 2);
    }

    // ---- Multi-line support ----
    [RelayCommand]
    public void AddLine()
    {
        if (SelectedProduct == null)
        {
            StatusMessage = "⚠️ Pick a product first.";
            return;
        }
        if (Quantity <= 0)
        {
            StatusMessage = "⚠️ Quantity must be greater than zero.";
            return;
        }
        // Phase AW+: stock check — block AddLine if quantity exceeds available stock.
        var available = CurrentAvailableStock;
        if (Quantity > available)
        {
            var gradeLabel = GradeId == 1 ? "A" : "B";
            StatusMessage = $"❌ Not enough stock: you typed {Quantity:N2} but only {available:N2} {SelectedProduct!.Unit} available in Grade {gradeLabel}. " +
                            (available > 0
                                ? $"Reduce quantity to {available:N2} or switch to Grade {(gradeLabel == "A" ? "B" : "A")}."
                                : "No stock left in this grade — receive new stock first.");
            _log?.LogWarning("AddLine blocked — overstock: product={P} grade={G} qty={Q} available={A}",
                SelectedProduct.Name, gradeLabel, Quantity, available);
            return;
        }
        if (SaleRate <= 0)
        {
            StatusMessage = "⚠️ Sale rate must be greater than zero.";
            return;
        }

        var row = new SaleItemRow
        {
            Sequence = Lines.Count,
            SelectedItem = SelectedProduct,
            ItemName = SelectedProduct.Name,
            ItemColor = ProductColor,
            GradeId = GradeId,
            Quantity = Quantity,
            Unit = SelectedProduct.Unit,
            // Q8: snapshot cost at sale time so historical profit is frozen.
            CostAtSale = GradeId == 1 ? SelectedProduct.WeightedCostA : SelectedProduct.WeightedCostB,
            SaleRate = SaleRate,
            // Phase AV: snapshot HSN + MRP at sale time (Q8 — items may change later).
            HsnCode = SelectedProduct.HsnCode,
            Mrp = GradeId == 1 ? SelectedProduct.MrpA : SelectedProduct.MrpB
        };
        row.Recalculate();
        Lines.Add(row);

        // Phase B8: keep product/color/grade/rate so the user can add MULTIPLE
        // lines of the same product by just typing a new quantity. Only Quantity
        // resets — if the user wants a different product, they pick a new one
        // and color/grade/rate auto-fill again. This makes "add 3 more tiles" a
        // one-keystroke loop instead of "reselect everything from scratch".
        Quantity = 1;
        Recalculate();
        StatusMessage = $"➕ Added: {row.Quantity} × {SelectedProduct.Name} @ Rs.{row.SaleRate:N2} = Rs.{row.LineTotal:N2}. " +
                        (Lines.Count == 1
                            ? "Add another line, or click 💾 Save Invoice."
                            : $"({Lines.Count} lines added so far, grand total Rs.{GrandTotal:N2}).");
    }

    [RelayCommand]
    public void RemoveLine(SaleItemRow? row)
    {
        if (row == null) return;
        Lines.Remove(row);
        // Re-sequence.
        for (int i = 0; i < Lines.Count; i++) Lines[i].Sequence = i;
        Recalculate();
        StatusMessage = "🗑 Line removed.";
    }

    // ---- Save (commits all lines as ONE Sale with multiple SaleItem rows) ----
    [RelayCommand]
    public async Task SaveAsync()
    {
        // Phase B12 diagnostic-logs-first: log every step so future bug reports can be
        // diagnosed from the Serilog log without guessing.
        _log?.LogInformation("SaveAsync START: Lines={Lines} SelectedProduct={Product} Quantity={Qty} SaleRate={Rate} GrandTotal={GT} ActiveBusinessId={BuId}",
            Lines.Count, SelectedProduct?.Name, Quantity, SaleRate, GrandTotal, _businessUnits.CurrentBusinessId);

        if (Lines.Count == 0)
        {
            // User typed in the form but didn't click ➕ Add Line. Add it for them.
            if (SelectedProduct == null)
            {
                // Phase B10: typing in the ComboBox doesn't auto-set SelectedProduct.
                // Try one more fuzzy match before giving up.
                TryMatchTypedProduct();
            }
            if (SelectedProduct != null && Quantity > 0 && SaleRate > 0)
            {
                _log?.LogInformation("Auto-AddLine fired: product={Product} qty={Qty} rate={Rate}", SelectedProduct.Name, Quantity, SaleRate);
                AddLine();
            }
            else
            {
                // Clear, actionable error: tell the user exactly what they did wrong.
                StatusMessage = SelectedProduct == null
                    ? "❌ You didn't pick a product. Click the 1️⃣ Product Name dropdown and choose one " +
                      "(typing a name alone doesn't select it). Then click ➕ Add Line or 💾 Save again."
                    : (Quantity <= 0
                        ? "❌ Quantity must be greater than zero."
                        : "❌ Sale rate must be greater than zero.");
                _log?.LogWarning("SaveAsync aborted — invalid form: product={P} qty={Q} rate={R}", SelectedProduct?.Name, Quantity, SaleRate);
                System.Windows.MessageBox.Show(
                    SelectedProduct == null
                        ? "You didn't pick a product from the list.\n\n" +
                          "Click the 1️⃣ Product Name dropdown and pick one. " +
                          "Typing a name alone doesn't select it.\n\n" +
                          "If the product doesn't exist yet, go to 📦 Stock and click 🆕 New Item to add it first."
                        : (Quantity <= 0
                            ? "Type a quantity greater than zero in the Quantity field."
                            : "Type a sale rate greater than zero in the Sale Rate field."),
                    "Nothing to Save",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }
        }
        if (Lines.Count == 0)
        {
            StatusMessage = "⚠️ Nothing to save.";
            return;
        }

        // Phase B12 fix: GrandTotal includes CurrentLineTotal (the form's Qty × Rate).
        // If the user clicked Save without first clicking ➕ Add Line, auto-AddLine
        // already added the form line to Lines. But CurrentLineTotal STILL reflects
        // the form's Qty × Rate, so GrandTotal = Lines.Sum + CurrentLineTotal
        // double-counts. Subtotal/Total should be Lines.Sum ONLY (CurrentLineTotal
        // is the form's preview, not an actual line on the invoice yet).
        var linesOnlyTotal = Lines.Sum(l => l.LineTotal);
        _log?.LogInformation("SaveAsync: linesOnlyTotal={LT} (was GrandTotal={GT})", linesOnlyTotal, GrandTotal);

        // Phase AW+: per-(item,grade) stock check across all lines of this invoice.
        // Group by (item id, grade) and sum the quantities; compare against StockQtyA / StockQtyB.
        var overstockGroups = Lines
            .Where(l => l.SelectedItem != null)
            .GroupBy(l => (l.SelectedItem!.Id, l.GradeId))
            .Where(g => {
                var item = g.First().SelectedItem!;
                var maxQty = g.Key.GradeId == 1 ? item.StockQtyA : item.StockQtyB;
                return g.Sum(l => l.Quantity) > maxQty;
            })
            .ToList();
        if (overstockGroups.Count > 0)
        {
            var first = overstockGroups[0];
            var item = first.First().SelectedItem!;
            var gradeLabel = first.Key.GradeId == 1 ? "A" : "B";
            var maxQty = first.Key.GradeId == 1 ? item.StockQtyA : item.StockQtyB;
            var wantedQty = first.Sum(l => l.Quantity);
            var msg = $"❌ Invoice exceeds stock for {item.Name} (Grade {gradeLabel}): " +
                      $"you have {wantedQty:N2} lines but only {maxQty:N2} {item.Unit} in stock.";
            StatusMessage = msg;
            _log?.LogWarning("SaveAsync blocked — invoice overstock: {Msg}", msg);
            System.Windows.MessageBox.Show(
                msg + "\n\nRemove or reduce some lines before saving.",
                "Not Enough Stock",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        // Phase AV: compute GST split. DiscountAmount (PKR) is preferred over percent
        // when both are set. If SGST/CGST/IGST are all 0, no tax is added (legacy
        // pre-tax invoices still work).
        decimal subtotalAfterDiscount = linesOnlyTotal - DiscountAmount;
        if (subtotalAfterDiscount < 0) subtotalAfterDiscount = 0;
        decimal sgstAmount = Math.Round(subtotalAfterDiscount * SgstPercent / 100m, 2);
        decimal cgstAmount = Math.Round(subtotalAfterDiscount * CgstPercent / 100m, 2);
        decimal igstAmount = Math.Round(subtotalAfterDiscount * IgstPercent / 100m, 2);
        decimal taxTotal = sgstAmount + cgstAmount + igstAmount;
        decimal grandTotal = subtotalAfterDiscount + taxTotal;

        try
        {
            var sale = new Sale
            {
                SaleDate = SaleDate,
                SaleTypeId = string.IsNullOrWhiteSpace(CustomerName) || CustomerName.Equals("Cash Sale", StringComparison.OrdinalIgnoreCase)
                    ? (int)SaleType.Cash
                    : (int)SaleType.Credit,
                CustomerName = CustomerName ?? "Cash Sale",
                Subtotal = linesOnlyTotal,
                DiscountAmount = DiscountAmount,
                DiscountPercent = DiscountPercent,
                SgstPercent = SgstPercent,
                SgstAmount = sgstAmount,
                CgstPercent = CgstPercent,
                CgstAmount = cgstAmount,
                IgstPercent = IgstPercent,
                IgstAmount = igstAmount,
                IsInterstate = IsInterstate,
                ShippingName = ShippingName,
                ShippingAddress = ShippingAddress,
                ShippingPhone = ShippingPhone,
                ShippingState = ShippingState,
                ShippingGstin = ShippingGstin,
                Total = grandTotal,
                AmountPaid = grandTotal,
                BalanceDue = 0,
                PaymentMethodId = 1,
                // Phase B8 fix: stamp with the ACTIVE business id. Previously this
                // was hardcoded to 1 (Ceramics), so a WaterTanks user could save
                // a sale that was then invisible from their Sales Register
                // (Phase B3 reads are filtered by the active business).
                BusinessUnitId = _businessUnits.CurrentBusinessId
            };
            foreach (var row in Lines)
            {
                sale.Items.Add(new SaleItem
                {
                    ItemId = row.SelectedItem?.Id ?? 0,
                    ItemName = row.ItemName,
                    Color = row.ItemColor,
                    GradeId = row.GradeId,
                    Quantity = row.Quantity,
                    Unit = row.Unit,
                    CostAtSale = row.CostAtSale,
                    SaleRate = row.SaleRate,
                    LineTotal = row.LineTotal,
                    LineProfit = row.LineTotal - (row.Quantity * row.CostAtSale),
                    HsnCode = row.HsnCode,
                    Mrp = row.Mrp,
                    Sequence = row.Sequence
                });
            }

            _log?.LogInformation("SaveAsync: calling _salesRepo.Insert/Update with {Lines} line(s), total={Total} editing={Editing}", sale.Items.Count, sale.Total, IsEditingExisting);

            // Phase BI Plus v5: branch on edit mode. Re-edits use SaleRepository.Update
            // which reverses the old stock contribution then applies the new contribution.
            int id;
            if (IsEditingExisting && CurrentSaleId > 0)
            {
                // Preserve the original BillNumber, CustomerId, CreatedAt, StatusId
                sale.Id = CurrentSaleId;
                var original = await Task.Run(() => _salesRepo.GetById(CurrentSaleId));
                if (original != null)
                {
                    sale.BillNumber = original.BillNumber;
                    sale.CustomerId = original.CustomerId;
                    sale.CreatedAt = original.CreatedAt;
                    sale.StatusId = original.StatusId;
                    sale.AmountPaid = original.AmountPaid;  // Phase BI Plus v5: don't clobber paid amount on edit
                    sale.BalanceDue = sale.Total - sale.AmountPaid;
                }
                id = await Task.Run(() => _salesRepo.Update(CurrentSaleId, sale));
                _log?.LogInformation("SaveAsync: _salesRepo.Update returned id={Id}, bill={Bill}", id, sale.BillNumber);
                StatusMessage = $"Updated {sale.BillNumber}. Stock re-adjusted. Total Rs.{sale.Total:N2}.";
                _lastSavedSaleId = id;
                _lastSale.MarkSaved(id, sale.BillNumber, sale.Total, sale.SaleDate);
                ShowSavedInvoiceConfirmation(sale.BillNumber, sale.Total);
            }
            else
            {
                id = await Task.Run(() => _salesRepo.Insert(sale));
                _lastSavedSaleId = id;
                // Phase B13: remember this in the shared singleton so Print still works
                // after the user is auto-navigated to Sales Register and comes back.
                // NewSaleViewModel is DI-transient — a fresh instance is created on every
                // navigation back, so _lastSavedSaleId alone is not enough.
                _lastSale.MarkSaved(id, sale.BillNumber, sale.Total, sale.SaleDate);
                _log?.LogInformation("SaveAsync: _salesRepo.Insert returned id={Id}, bill={Bill}", id, sale.BillNumber);

                // Phase B8 UX fix: the user kept saying "it's not saving in the sales
                // register" because they never navigated there after saving — and the
                // in-app status message alone wasn't visible enough. Now we:
                //   1) show a clear success MessageBox
                //   2) navigate them straight to the Sales Register so the invoice is
                //      immediately visible in the list
                StatusMessage = $"Invoice saved: {sale.BillNumber} — {Lines.Count} line(s), Rs.{sale.Total:N2}.";
                ShowSavedInvoiceConfirmation(sale.BillNumber, sale.Total);
            }
        }
        catch (Exception ex)
        {
            // Phase B12 fix: a save failure MUST be loud. The previous behavior was
            // to set StatusMessage only — and the user (looking at the form, not the
            // bottom strip) missed it, then went to Sales Register and saw an empty
            // list and concluded "save didn't work". Now: always MessageBox too.
            StatusMessage = $"❌ Save failed: {ex.Message}";
            _log?.LogError(ex, "SaveAsync FAILED: {Msg}", ex.Message);
            System.Windows.MessageBox.Show(
                $"❌ Could not save invoice.\n\n" +
                $"Error: {ex.GetType().Name}\n" +
                $"Message: {ex.Message}\n\n" +
                $"Your data has NOT been lost — the form values are still filled in.\n\n" +
                $"Check the Serilog log at:\n{ALBARQ.Desktop.App.AppDataPath}\\albarq-*.log\nfor full details.",
                "Save Failed",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    // ---- Print ----
    [RelayCommand]
    public void PrintInvoice()
    {
        if (_pdfService == null)
        {
            StatusMessage = "⚠️ PDF service not available. Save first.";
            return;
        }
        // Phase B13: NewSaleViewModel is DI-transient — every navigation back from
        // Sales Register creates a fresh VM with _lastSavedSaleId=0. Fall back
        // to the shared ILastSaleContext so the user can still print their just-
        // saved invoice after coming back. To print a DIFFERENT invoice, they
        // should open Sales Register → select → Print (Phase B13 added button).
        var printSaleId = _lastSavedSaleId;
        var printBillNumber = "";
        var isLastSavedFallback = false;
        if (printSaleId == 0 && _lastSale.LastSaleId > 0)
        {
            printSaleId = _lastSale.LastSaleId;
            printBillNumber = _lastSale.LastBillNumber;
            isLastSavedFallback = true;
            _log?.LogInformation("PrintInvoice: using shared LastSaleContext fallback id={Id} bill={Bill}", printSaleId, printBillNumber);
        }
        if (printSaleId == 0)
        {
            StatusMessage = "⚠️ Save the invoice first, then print.";
            return;
        }
        try
        {
            var sale = _salesRepo.GetById(printSaleId);
            if (sale == null)
            {
                StatusMessage = $"⚠️ Could not load invoice {printBillNumber}. It may have been voided.";
                return;
            }
            if (isLastSavedFallback)
            {
                // Be loud about it so the user doesn't think they're printing the form they just typed.
                StatusMessage = $"🖨 Printing your most recent invoice: {printBillNumber} — Rs.{sale.Total:N2}.";
            }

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
            // Phase AV: GST header + bank details for the myBillBook-style invoice
            var businessGstin       = _settings?.Get("business_gstin");
            var businessState       = _settings?.Get("business_state");
            var bankAccountName     = _settings?.Get("bank_account_name");
            var bankAccountNumber   = _settings?.Get("bank_account_number");
            var bankIfscCode        = _settings?.Get("bank_ifsc_code");

            _pdfService.GenerateSaleInvoice(
                dlg.FileName, sale, sale.Items, customer,
                businessName, businessAddress, businessPhone,
                sellerNtn, sellerStrn, fbr,
                businessGstin, businessState,
                bankAccountName, bankAccountNumber, bankIfscCode);
            StatusMessage = $"🖨 Invoice saved: {dlg.FileName}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Print failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void NewInvoice()
    {
        SelectedProduct = null;
        ProductColor = "";
        Quantity = 1;
        SaleRate = 0;
        Lines.Clear();
        CustomerName = "Cash Sale";
        SaleDate = DateTime.UtcNow;
        BillNumber = "(auto)";
        _lastSavedSaleId = 0;
        // Phase B13: the user has explicitly started a NEW invoice, so the old
        // "last saved" pointer is no longer relevant — clear it. Otherwise 🖨
        // Print on this empty form would silently print the PREVIOUS invoice
        // (confusing). They can still print the previous one from Sales Register.
        _lastSale.Clear();
        Recalculate();
        StatusMessage = "Form cleared. Pick a product to start the next invoice.";
    }

    /// <summary>
    /// Phase B8 UX: after Save, show a clear success MessageBox AND navigate
    /// straight to the Sales Register. This eliminates the "I saved but it's not
    /// in the register" confusion — the user lands in the register WITH the new
    /// invoice at the top, refreshed.
    /// </summary>
    private void ShowSavedInvoiceConfirmation(string billNumber, decimal total)
    {
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            var mw = System.Windows.Application.Current?.MainWindow as ALBARQ.Desktop.MainWindow;
            if (mw == null) return;
            // Refresh + navigate to Sales Register so the just-saved invoice is
            // visible immediately. The SalesListViewModel refreshes itself when the
            // user navigates to it (its constructor calls RefreshAsync on load).
            ALBARQ.Desktop.MainWindow.NavigateTo(mw, "saleslist");
            // Show the confirmation AFTER navigation so the dialog sits on top.
            System.Windows.MessageBox.Show(
                $"✅ Invoice saved successfully!\n\n" +
                $"  Bill:  {billNumber}\n" +
                $"  Total: Rs.{total:N2}\n\n" +
                "It's now in the Sales Register (you should see it at the top of the list).\n\n" +
                "Click 🖨 Print Invoice to save a PDF, or click 🔄 New Invoice to start the next sale.",
                "Sale Saved",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        });
    }

    /// <summary>
    /// Phase B6+: called by MainWindow.RouteFromOcrScan after the user clicks
    /// "Open in New Sale" on the OCR Scanner view. Each OCR line item becomes a
    /// SaleItemRow in the Lines collection (the user can review/remove before save).
    /// </summary>
    public void LoadFromOcrResult(OcrResult result)
    {
        if (result == null) return;
        // Phase AX+: pre-fill EVERY field the LLM could read, not just name + lines.
        if (!string.IsNullOrWhiteSpace(result.CustomerName))
            CustomerName = result.CustomerName!;
        if (result.BillDate.HasValue) SaleDate = result.BillDate.Value;
        if (!string.IsNullOrWhiteSpace(result.SaleInvoiceNumber)) BillNumber = result.SaleInvoiceNumber!;
        if (!string.IsNullOrWhiteSpace(result.BillNumber) && string.IsNullOrWhiteSpace(BillNumber))
            BillNumber = result.BillNumber!;
        if (result.DiscountAmount.HasValue && result.DiscountAmount > 0) DiscountAmount = result.DiscountAmount.Value;
        if (result.DiscountPercent.HasValue && result.DiscountPercent > 0) DiscountPercent = result.DiscountPercent.Value;
        // NewSaleViewModel doesn't expose AmountPaid or Notes as bindable VM
        // properties (those live on the Sale entity and are set at save time).
        // The OCR'd payment method has no dedicated VM field either — we leave
        // that to the save handler which always defaults to PaymentMethodId=1
        // (cash) and AmountPaid=grandTotal. The user can adjust before save.
        // The OCR's only useful new Sale-side contribution is the discount, which
        // IS a VM property — that's already applied above.

        int seq = Lines.Count;
        var autoCreatedNames = new List<string>();
        foreach (var li in result.LineItems)
        {
            if (string.IsNullOrWhiteSpace(li.Name) || li.Quantity <= 0) continue;
            // Phase AW+ OCR fix: use GetOrCreateByName so the sale save doesn't
            // crash with FOREIGN KEY constraint failed when the slip mentions an
            // item that isn't yet in the catalogue. We match against existing
            // items first; if no match, we auto-create one with sensible defaults.
            var match = _itemsRepo.FindByName(li.Name);
            if (match == null)
            {
                var rate = li.Rate > 0 ? li.Rate : (li.Quantity > 0 ? li.Total / li.Quantity : 0m);
                match = _itemsRepo.GetOrCreateByName(li.Name, rate);
                autoCreatedNames.Add(li.Name);
                // Refresh the in-memory Items collection so the dropdown reflects
                // the new row if the user wants to swap it.
                Items = new ObservableCollection<Item>(_itemsRepo.GetAll());
            }
            var row = new SaleItemRow
            {
                Sequence = seq++,
                SelectedItem = match,
                ItemName = li.Name,
                ItemColor = match?.Color ?? "",
                GradeId = 1,
                Quantity = li.Quantity,
                Unit = string.IsNullOrWhiteSpace(li.Unit) ? "pcs" : li.Unit,
                CostAtSale = match.WeightedCostA,
                SaleRate = li.Rate > 0 ? li.Rate : match.SaleRateA,
                HsnCode = match.HsnCode,
                Mrp = match.MrpA
            };
            row.Recalculate();
            Lines.Add(row);
        }
        Recalculate();   // recomputes Subtotal, GrandTotal, BalanceDue from line items
        // Inform the user if we had to auto-create any items. The save will
        // succeed now, but the cost/rate for new items are guesses — the user
        // should review them and fix later.
        if (autoCreatedNames.Count > 0)
        {
            var preview = autoCreatedNames.Count <= 3
                ? string.Join(", ", autoCreatedNames)
                : string.Join(", ", autoCreatedNames.Take(3)) + $" and {autoCreatedNames.Count - 3} more";
            StatusMessage = $"ℹ Auto-created {autoCreatedNames.Count} new item(s) in the catalogue: {preview}. " +
                            "Set the right cost + rate in Stock → Edit later.";
        }
        else
        {
            StatusMessage = $"📷 Pre-filled {result.LineItems.Count} line(s) from OCR scan. Review and Save.";
        }
    }
}

/// <summary>
/// One row in the multi-line "Added lines" list. Maps 1:1 to a SaleItem at save time.
/// </summary>
public partial class SaleItemRow : ObservableObject
{
    [ObservableProperty] private int _sequence;
    [ObservableProperty] private Item? _selectedItem;
    [ObservableProperty] private string _itemName = "";
    [ObservableProperty] private string _itemColor = "";
    [ObservableProperty] private int _gradeId = 1;
    [ObservableProperty] private decimal _quantity;
    [ObservableProperty] private string _unit = "pcs";
    [ObservableProperty] private decimal _costAtSale;       // Q8: SNAPSHOT
    [ObservableProperty] private decimal _saleRate;
    [ObservableProperty] private decimal _lineDiscount;     // Phase BI Plus v5: per-line discount
    [ObservableProperty] private decimal _lineTotal;
    // Phase AV: GST-style line fields snapshotted at sale time
    [ObservableProperty] private string? _hsnCode;
    [ObservableProperty] private decimal _mrp;

    partial void OnQuantityChanged(decimal value) => Recalculate();
    partial void OnSaleRateChanged(decimal value) => Recalculate();

    public void Recalculate() => LineTotal = Math.Round(Quantity * SaleRate, 2);
}
