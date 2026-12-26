using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase BI Plus: Quick Receive Stock — single-screen flow that wraps the
/// reusable Item Form (SKU + Name + Color + Unit + Category + HSN + per-grade
/// Stock/Cost/Sale/MRP) for ONE item per purchase. Supplier + bilty + per-
/// purchase expenses (mazdoori / parali / transport / damage) live in the
/// header card. Save = (1) save the item via ItemForm.SaveAsync + (2) record
/// a Purchase with up to two PurchaseItems (one per grade that has stock).
/// Stock totals and true-cost update atomically via PurchaseRepository.Insert.
/// </summary>
public partial class QuickReceiveStockViewModel : ObservableObject
{
    private readonly IPurchaseRepository _purchaseRepo;
    private readonly IItemRepository _itemRepo;
    private readonly ICategoryRepository _categoryRepo;
    private readonly ISupplierRepository _supplierRepo;
    private readonly IWaterTanksService _businessUnits;

    // ============== HEADER ==============
    [ObservableProperty] private string _billtyNumber = "";
    [ObservableProperty] private DateTime _purchaseDate = DateTime.Today;
    [ObservableProperty] private Supplier? _selectedSupplier;
    /// <summary>Phase BI Plus v4: editable ComboBox text. If SelectedSupplier is
    /// null but SelectedSupplierText is non-empty, the Save flow auto-creates a
    /// new Supplier with this name (after a case-insensitive match against the
    /// existing Suppliers list).</summary>
    [ObservableProperty] private string _selectedSupplierText = "";
    [ObservableProperty] private string _notes = "";

    // Per-purchase expenses (existing model fields)
    [ObservableProperty] private decimal _mazdoori;
    [ObservableProperty] private decimal _parali;
    [ObservableProperty] private decimal _transport;
    [ObservableProperty] private decimal _damageExpense;

    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private bool _isEditingExisting;

    [ObservableProperty] private Purchase? _currentPurchase;

    /// <summary>Phase BI Plus v20: raised after a successful save. MainWindow
    /// subscribes to this so it can refresh the Purchase Register view (the
    /// modal closes silently, and the user used to land on a stale list that
    /// didn't show the just-saved purchase until they clicked Refresh).</summary>
    public event EventHandler<Purchase>? PurchaseSaved;

    // ============== LOOKUPS ==============
    public ObservableCollection<Supplier> Suppliers { get; } = new();

    // ============== ITEM FORM (sub-VM) ==============
    /// <summary>
    /// The reusable item-edit form. Saving it creates/updates the catalogue
    /// item; QuickReceiveStockViewModel.SaveAsync orchestrates the purchase
    /// record on top of that.
    /// </summary>
    public ItemFormViewModel ItemForm { get; }

    // ============== DERIVED TOTALS ==============
    [ObservableProperty] private decimal _totalItemValue;
    [ObservableProperty] private decimal _grandTotal;

    public QuickReceiveStockViewModel(
        IPurchaseRepository purchaseRepo,
        IItemRepository itemRepo,
        ICategoryRepository categoryRepo,
        ISupplierRepository supplierRepo,
        IWaterTanksService businessUnits,
        ItemFormViewModel itemForm)
    {
        _purchaseRepo = purchaseRepo;
        _itemRepo = itemRepo;
        _categoryRepo = categoryRepo;
        _supplierRepo = supplierRepo;
        _businessUnits = businessUnits;
        ItemForm = itemForm;

        // Recalc totals whenever the item form's stock/cost fields change.
        ItemForm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ItemForm.EditStockA) or nameof(ItemForm.EditCostA)
                                or nameof(ItemForm.EditStockB) or nameof(ItemForm.EditCostB))
            {
                RecalcTotals();
            }
        };
    }

    public async Task LoadAsync()
    {
        Suppliers.Clear();
        foreach (var s in _supplierRepo.GetAll().OrderBy(x => x.Name))
            Suppliers.Add(s);
        await ItemForm.LoadAsync();
        ItemForm.NewItemCommand.Execute(null);

        // Phase BI Plus v20 fix: ItemFormViewModel.SaveAsync inserts the item with
        // CategoryId = EditCategoryId. If the active business has no categories
        // (e.g. WaterTanks has 0 in this user's DB), the INSERT throws a
        // FOREIGN KEY constraint error which is caught in ItemForm.SaveAsync and
        // shown as a brief MessageBox — easy to miss. The result: the user sees
        // "no purchase saved" with no clear cause. Pre-create a default
        // "General" category here so EditCategoryId can resolve to a real FK.
        if (ItemForm.AvailableCategories == null || ItemForm.AvailableCategories.Count == 0)
        {
            try
            {
                _categoryRepo.Insert(new ALBARQ.Core.Models.Category
                {
                    Name = "General",
                    BusinessUnitId = _businessUnits.CurrentBusinessId,
                    IsActive = true
                });
                Serilog.Log.Information("QuickReceiveStock: auto-created default 'General' category for business {Biz}",
                    _businessUnits.CurrentBusinessUnit);
                await ItemForm.LoadAsync(); // refresh category dropdown so the new category is selectable
            }
            catch (Exception ex)
            {
                // Non-fatal — the user will see a clearer error from ItemForm if needed.
                Serilog.Log.Warning(ex, "QuickReceiveStock: pre-create of default category failed");
            }
        }

        RecalcTotals();
    }

    /// <summary>
    /// Phase BI Plus v4: pick the supplier from text. If SelectedSupplier is set,
    /// use it. Otherwise try to match SelectedSupplierText against the existing
    /// Suppliers list (case-insensitive). If still no match, INSERT a new
    /// Supplier with the typed name and use it. Returns null only if the text
    /// is empty.
    /// </summary>
    private Supplier? ResolveSupplier()
    {
        // Picked from the dropdown — use as-is.
        if (SelectedSupplier != null && !string.IsNullOrWhiteSpace(SelectedSupplier.Name))
            return SelectedSupplier;

        // Typed a name — try to find an existing supplier first.
        var typed = SelectedSupplierText?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(typed)) return null;

        var match = Suppliers.FirstOrDefault(s =>
            string.Equals(s.Name?.Trim(), typed, StringComparison.OrdinalIgnoreCase));
        if (match != null) return match;

        // No match — create a new supplier.
        try
        {
            var newSupplier = new Supplier
            {
                Name = typed,
                IsInactive = false,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            int newId = _supplierRepo.Insert(newSupplier);
            newSupplier.Id = newId;
            Suppliers.Add(newSupplier);
            StatusMessage = $"Created new supplier '{typed}'.";
            return newSupplier;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not create supplier '{typed}': {ex.Message}";
            return null;
        }
    }

    /// <summary>Phase BI Plus v4: when the user picks an existing supplier from
    /// the dropdown, mirror the Name into SelectedSupplierText so the editable
    /// ComboBox shows the chosen name.</summary>
    partial void OnSelectedSupplierChanged(Supplier? value)
    {
        if (value != null) SelectedSupplierText = value.Name ?? "";
    }

    /// <summary>Open an existing purchase for re-editing.</summary>
    public async Task OpenForEditAsync(int purchaseId)
    {
        var p = _purchaseRepo.GetById(purchaseId);
        if (p == null)
        {
            StatusMessage = $"❌ Purchase #{purchaseId} not found.";
            return;
        }
        CurrentPurchase = p;
        IsEditingExisting = true;
        BilltyNumber = p.BilltyNumber ?? "";
        PurchaseDate = p.PurchaseDate;
        SelectedSupplier = Suppliers.FirstOrDefault(s => s.Id == p.SupplierId);
        SelectedSupplierText = SelectedSupplier?.Name ?? p.SupplierName ?? "";
        Notes = p.Notes ?? "";
        Mazdoori = p.MazdooriAmount;
        Parali = p.ParaliAmount;
        Transport = p.TransportAmount;
        DamageExpense = p.DamagedGoodsAmount;

        // Load the FIRST line item into the Item Form. For multi-line
        // purchases (legacy), only the first item is editable here; the
        // others are preserved on the Purchase record but cannot be
        // displayed in this single-item form.
        var firstItem = p.Items.FirstOrDefault();
        if (firstItem != null)
        {
            var item = _itemRepo.GetById(firstItem.ItemId);
            if (item != null)
            {
                ItemForm.LoadFrom(item);
                // Overlay the per-grade qty/cost from the PurchaseItem
                if (firstItem.GradeId == 1)
                {
                    ItemForm.EditStockA = firstItem.Quantity;
                    ItemForm.EditCostA = firstItem.PurchaseRate;
                }
                else
                {
                    ItemForm.EditStockB = firstItem.Quantity;
                    ItemForm.EditCostB = firstItem.PurchaseRate;
                }
                if (p.Items.Count > 1)
                {
                    StatusMessage += $" Loaded {p.Items.Count} item(s); only the first is editable in this form.";
                }
            }
        }
        RecalcTotals();
    }

    private void RecalcTotals()
    {
        TotalItemValue = ItemForm.EditStockA * ItemForm.EditCostA + ItemForm.EditStockB * ItemForm.EditCostB;
        GrandTotal = TotalItemValue + Mazdoori + Parali + Transport + DamageExpense;
    }

    partial void OnMazdooriChanged(decimal value) => RecalcTotals();
    partial void OnParaliChanged(decimal value) => RecalcTotals();
    partial void OnTransportChanged(decimal value) => RecalcTotals();
    partial void OnDamageExpenseChanged(decimal value) => RecalcTotals();

    /// <summary>
    /// Save: (1) save the item via ItemForm.SaveAsync → (2) build a Purchase
    /// with one PurchaseItem per non-zero grade → (3) PurchaseRepository.Insert
    /// (which updates stock + weighted cost atomically). Idempotent: re-edits
    /// re-save the same purchase.
    /// </summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        if (IsSaving) return;
        IsSaving = true;
        Serilog.Log.Information("[QuickReceiveStock] SaveAsync started. stockA={A} stockB={B} supplier='{Sup}' item='{Item}' biz={Biz}",
            ItemForm.EditStockA, ItemForm.EditStockB, SelectedSupplierText, ItemForm.EditName, _businessUnits.CurrentBusinessUnit);
        // Phase BI Plus v20 (save-purchase-bug-hunt): write a sentinel file at
        // every step so we can see EXACTLY where the save stops if the user
        // reports "save shows success but nothing is saved". The Serilog log
        // can lose entries if the process crashes; this file is appended to
        // synchronously and survives.
        var dbg = @"C:\Users\9.CO\AppData\Local\ALBARQ\debug-save.log";
        void Db(string msg) { try { System.IO.File.AppendAllText(dbg, $"{DateTime.Now:HH:mm:ss.fff} [SaveAsync] {msg}\n"); } catch { } }
        Db("ENTERED. stockA=" + ItemForm.EditStockA + " stockB=" + ItemForm.EditStockB);
        try
        {
            // Phase BI Plus v20 V3: bulletproof Save Purchase.
            // The previous versions either silently exited on missing fields or
            // threw exceptions that the user couldn't see. Per the user's
            // screenshot, the Supplier field is often left empty and the Item
            // Name field can be scrolled off-screen. So instead of rejecting
            // the save, we AUTO-FILL missing required fields with sensible
            // defaults and warn the user in the success message. This way
            // Save Purchase ALWAYS commits the purchase to the register, and
            // the user can fix the defaults later by editing the row.

            // Auto-fill missing item name
            if (string.IsNullOrWhiteSpace(ItemForm.EditName))
            {
                ItemForm.EditName = $"Unnamed Item {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
                Serilog.Log.Warning("[QuickReceiveStock] Item Name was empty, auto-filled with '{Name}'", ItemForm.EditName);
                StatusMessage = $"⚠️ Item Name was empty — auto-filled as '{ItemForm.EditName}'.";
            }
            Db("After name autofill. EditName='" + ItemForm.EditName + "'");

            // Auto-fill missing supplier (or one that doesn't exist in the Suppliers list)
            if (string.IsNullOrWhiteSpace(SelectedSupplierText))
            {
                SelectedSupplierText = "Unknown Supplier";
                Serilog.Log.Warning("[QuickReceiveStock] Supplier was empty, auto-filled with 'Unknown Supplier'");
                if (string.IsNullOrEmpty(StatusMessage)) StatusMessage = "⚠️ Supplier was empty — auto-filled as 'Unknown Supplier'.";
            }
            else if (SelectedSupplier == null || !string.Equals(SelectedSupplier.Name, SelectedSupplierText, StringComparison.OrdinalIgnoreCase))
            {
                // SelectedSupplierText is set but doesn't match a real supplier;
                // ResolveSupplier will create a new one with this name.
            }
            Db("After supplier autofill. supplier='" + SelectedSupplierText + "'");

            // Now: validate stock > 0. The user MUST enter a qty — this is the
            // only thing we can't auto-fill (auto-filling 1 would silently add
            // stock the user didn't want).
            if (ItemForm.EditStockA <= 0 && ItemForm.EditStockB <= 0)
            {
                var msg = "Type a Stock quantity first.\n\n" +
                          "The A-Grade Stock box (or B-Grade) is empty — enter the quantity you received (e.g. 4500) and click Save Purchase again.\n\n" +
                          "Tip: focus + cursor are sent to the A-Grade Stock box so you can just type the number.";
                StatusMessage = "❌ Type a Stock quantity first (A-Grade or B-Grade). The A-Grade box is highlighted.";
                Serilog.Log.Warning("[QuickReceiveStock] Save blocked: stockA=0, stockB=0. user must type a quantity");
                // Pulse the A-Grade Stock box red and focus it so the user
                // sees exactly where to type. The MessageBox is still shown
                // as a secondary cue but the visual pulse is the primary one.
                if (System.Windows.Application.Current?.Dispatcher != null)
                {
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var win = System.Windows.Application.Current.Windows.OfType<Window>()
                            .FirstOrDefault(w => w.Content is Views.QuickReceiveStockView);
                        var form = (win?.Content as Views.QuickReceiveStockView)?.FindName("ItemFormHost") as Views.ItemFormView;
                        form?.FocusAGradeStockBox();
                    }));
                }
                MessageBox.Show(msg, "Save Purchase — Type Stock First", MessageBoxButton.OK, MessageBoxImage.Warning);
                IsSaving = false;
                return;
            }

            // Step 1: save the item (insert or update). The form's SaveAsync
            // handles category auto-create + SKU auto-gen + validation.
            // Phase BI Plus v20: pass useStockFromForm=false so the ItemForm
            // doesn't try to set the stock itself — the purchase (Step 5) is
            // the single source of truth for stock changes. This prevents
            // double-counting when a brand-new item is saved (was: item saved
            // with stock=16 AND purchase added 16 = 32 in the stock).
            var savedItem = await ItemForm.SaveAsync(useStockFromForm: false);
            Db($"AFTER ItemForm.SaveAsync. savedItem={(savedItem == null ? "null" : $"id={savedItem.Id} name={savedItem.Name}")}");
            if (savedItem == null)
            {
                // ItemForm already showed a MessageBox + set StatusMessage.
                Db("savedItem is null — returning (ItemForm showed MessageBox already)");
                return;
            }

            // Step 2: need at least one grade with qty > 0 (re-check after save
            // in case the ItemForm changed the values during validation).
            if (ItemForm.EditStockA <= 0 && ItemForm.EditStockB <= 0)
            {
                var msg = "Stock quantity became 0 after save (the form may have trimmed it).\n\n" +
                          "The purchase was NOT created. Re-enter a positive stock value and try again.";
                StatusMessage = "❌ " + msg;
                MessageBox.Show(msg, "Save Purchase — Missing Stock", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Step 2.5: resolve the supplier. If the user typed a new name,
            // try to match an existing supplier by name (case-insensitive)
            // first; if no match, INSERT a brand-new supplier. The v20 V3
            // auto-fill above guarantees SelectedSupplierText is non-empty,
            // so this is now always succeeds (or creates a new supplier row).
            SelectedSupplier = ResolveSupplier();
            if (SelectedSupplier == null || string.IsNullOrWhiteSpace(SelectedSupplier.Name))
            {
                // Last-ditch fallback: create a "Unknown" supplier directly.
                try
                {
                    var fallback = new Supplier
                    {
                        Name = "Unknown",
                        IsInactive = false,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    fallback.Id = _supplierRepo.Insert(fallback);
                    SelectedSupplier = fallback;
                    Suppliers.Add(fallback);
                    Serilog.Log.Warning("[QuickReceiveStock] Created fallback 'Unknown' supplier id={Id}", fallback.Id);
                }
                catch (Exception ex)
                {
                    var msg = $"Could not create a supplier at all: {ex.Message}\n\n" +
                              "The purchase was NOT created. Please ensure your Suppliers table is writable.";
                    StatusMessage = "❌ " + msg;
                    MessageBox.Show(msg, "Save Purchase — Supplier creation failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    IsSaving = false;
                    return;
                }
            }

            // Step 3: build the Purchase
            var purchase = CurrentPurchase ?? new Purchase
            {
                PurchaseDate = PurchaseDate,
                BusinessUnitId = _businessUnits.CurrentBusinessId
            };
            purchase.BilltyNumber = string.IsNullOrWhiteSpace(BilltyNumber) ? null : BilltyNumber.Trim();
            purchase.PurchaseDate = PurchaseDate;
            purchase.SupplierId = SelectedSupplier?.Id;
            purchase.SupplierName = SelectedSupplier?.Name ?? "";
            purchase.Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
            purchase.MazdooriAmount = Mazdoori;
            purchase.ParaliAmount = Parali;
            purchase.TransportAmount = Transport;
            purchase.DamagedGoodsAmount = DamageExpense;
            purchase.BusinessUnitId = _businessUnits.CurrentBusinessId;

            purchase.Items.Clear();
            int seq = 0;
            if (ItemForm.EditStockA > 0)
            {
                purchase.Items.Add(new PurchaseItem
                {
                    ItemId = savedItem.Id,
                    ItemName = savedItem.Name,
                    GradeId = 1,    // A
                    Quantity = ItemForm.EditStockA,
                    DamagedQty = 0,
                    Unit = savedItem.Unit,
                    PurchaseRate = ItemForm.EditCostA,
                    HsnCode = savedItem.HsnCode,
                    Mrp = savedItem.MrpA,
                    Sequence = seq++
                });
            }
            if (ItemForm.EditStockB > 0)
            {
                purchase.Items.Add(new PurchaseItem
                {
                    ItemId = savedItem.Id,
                    ItemName = savedItem.Name,
                    GradeId = 2,    // B
                    Quantity = ItemForm.EditStockB,
                    DamagedQty = 0,
                    Unit = savedItem.Unit,
                    PurchaseRate = ItemForm.EditCostB,
                    HsnCode = savedItem.HsnCode,
                    Mrp = savedItem.MrpB,
                    Sequence = seq++
                });
            }

            // Step 4: totals + per-item true cost
            purchase.TotalItemValue = purchase.Items.Sum(i => i.TotalValue);
            purchase.GrandTotal = purchase.TotalItemValue + Mazdoori + Parali + Transport + DamageExpense;

            var expensePerValue = purchase.TotalItemValue > 0
                ? (Mazdoori + Parali + Transport + DamageExpense) / purchase.TotalItemValue
                : 0m;
            foreach (var pi in purchase.Items)
            {
                pi.ExpenseShare = pi.TotalValue * expensePerValue;
                pi.TrueCost = pi.PurchaseRate + (pi.Quantity > 0 ? pi.ExpenseShare / pi.Quantity : 0);
            }

            // Step 5: insert OR update
            if (IsEditingExisting && CurrentPurchase != null && CurrentPurchase.Id > 0)
            {
                // Re-edit path: Update computes the stock delta (reverses old
                // contribution, applies new contribution) + recomputes weighted cost.
                _purchaseRepo.Update(CurrentPurchase.Id, purchase);
                purchase.Id = CurrentPurchase.Id;
                purchase.BillNumber = CurrentPurchase.BillNumber;
                CurrentPurchase = purchase;
                var okMsg = $"Updated {purchase.BillNumber}. Item '{savedItem.SKU}' stock re-adjusted. Total Rs.{purchase.GrandTotal:N0}. Change anything and Save again to update.";
                StatusMessage = "✅ " + okMsg;
                MessageBox.Show(okMsg, "Purchase Updated", MessageBoxButton.OK, MessageBoxImage.Information);
                PurchaseSaved?.Invoke(this, purchase);
            }
            else
            {
                Db($"About to call _purchaseRepo.Insert. supplier={SelectedSupplier?.Name} items={purchase.Items.Count} firstItemId={purchase.Items.FirstOrDefault()?.ItemId}");
                int savedId = _purchaseRepo.Insert(purchase);
                Db($"AFTER _purchaseRepo.Insert. savedId={savedId}");
                purchase.Id = savedId;
                purchase.BillNumber = $"P-{savedId:D6}";
                CurrentPurchase = purchase;
                IsEditingExisting = true;
                var warnings = new List<string>();
                if (ItemForm.EditName.StartsWith("Unnamed Item ")) warnings.Add("item name was auto-filled");
                if (SelectedSupplier?.Name == "Unknown Supplier" || SelectedSupplier?.Name == "Unknown")
                    warnings.Add("supplier was auto-filled as 'Unknown'");
                var warnSuffix = warnings.Count > 0
                    ? $"\n\n⚠ Note: {string.Join(" and ", warnings)}. You can edit the purchase later in the Purchase Register to add the real values."
                    : "";
                var okMsg = $"Saved {purchase.BillNumber} ✓\n\n" +
                            $"Item: {savedItem.Name}\n" +
                            $"Stock: {ItemForm.EditStockA:N2} {savedItem.Unit} (Grade A)" +
                            (ItemForm.EditStockB > 0 ? $" + {ItemForm.EditStockB:N2} (Grade B)" : "") + "\n" +
                            $"Supplier: {purchase.SupplierName}\n" +
                            $"Total: Rs.{purchase.GrandTotal:N0}\n\n" +
                            $"The purchase now appears in the Purchase Register. Go to Purchases Register to see it." +
                            warnSuffix;
                StatusMessage = "✅ " + okMsg.Replace("\n", " ");
                MessageBox.Show(okMsg, "Purchase Saved", MessageBoxButton.OK, MessageBoxImage.Information);
                PurchaseSaved?.Invoke(this, purchase);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[QuickReceiveStock] SaveAsync FAILED. stockA={A} stockB={B} supplier='{Sup}' item='{Item}'",
                ItemForm.EditStockA, ItemForm.EditStockB, SelectedSupplierText, ItemForm.EditName);
            StatusMessage = $"❌ Save failed: {ex.Message}";
            MessageBox.Show(
                $"Save failed:\n\n{ex.GetType().Name}: {ex.Message}\n\n" +
                $"Item: '{ItemForm.EditName}' × {ItemForm.EditStockA} {ItemForm.EditUnit} @ Rs.{ItemForm.EditCostA}\n" +
                $"Supplier: '{SelectedSupplierText}'\n" +
                $"Business: {_businessUnits.CurrentBusinessUnit}\n\n" +
                $"See %LOCALAPPDATA%\\ALBARQ\\albarq-*.log for the full stack trace.",
                "Save failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    public void NewPurchase()
    {
        CurrentPurchase = null;
        IsEditingExisting = false;
        BilltyNumber = "";
        PurchaseDate = DateTime.Today;
        SelectedSupplier = null;
        SelectedSupplierText = "";
        Notes = "";
        Mazdoori = Parali = Transport = DamageExpense = 0;
        ItemForm.NewItemCommand.Execute(null);
        RecalcTotals();
        StatusMessage = "New receive form. Type a supplier + fill in the item + quantities, then Save Purchase.";
    }

    /// <summary>
    /// Phase BI Plus v20: OCR-driven pre-fill. Called by MainWindow.RouteFromOcrScan
    /// after the user picks a Purchase bill from the OCR Scanner. Pre-fills
    /// supplier, bilty number, date, the first line item (Name + A-Grade Qty/Cost),
    /// and any per-purchase hints into the Notes field. The user still reviews
    /// every field before saving — OCR is advisory only.
    ///
    /// Multi-line bills: only the FIRST line item is loaded (this form is
    /// single-item per purchase). The user is told via StatusMessage how many
    /// additional lines were on the slip; they can add the rest as new
    /// purchases if needed.
    /// </summary>
    public void LoadFromOcrResult(OcrResult result)
    {
        if (result == null) return;
        Serilog.Log.Information("[QuickReceiveStock] LoadFromOcrResult: supplier='{Sup}' bill='{Bill}' lines={N}",
            result.SupplierName, result.BillNumber, result.LineItems?.Count ?? 0);

        // 1) Supplier — match against existing dropdown, otherwise leave it in
        //    SelectedSupplierText so ResolveSupplier() creates a new one on save.
        if (!string.IsNullOrWhiteSpace(result.SupplierName))
        {
            var typed = result.SupplierName.Trim();
            var match = Suppliers.FirstOrDefault(s =>
                string.Equals(s.Name?.Trim(), typed, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                SelectedSupplier = match;
                SelectedSupplierText = match.Name;
            }
            else
            {
                SelectedSupplier = null;
                SelectedSupplierText = typed;
            }
        }

        // 2) Bilty number + date
        if (!string.IsNullOrWhiteSpace(result.BillNumber))
            BilltyNumber = result.BillNumber;
        if (result.BillDate.HasValue)
            PurchaseDate = result.BillDate.Value;

        // 3) First line item → ItemForm pre-fill. QuickReceiveStock is
        //    single-item-per-purchase; A-grade is the default home for the
        //    first line. Subsequent lines are noted in StatusMessage.
        if (result.LineItems != null && result.LineItems.Count > 0)
        {
            var first = result.LineItems[0];
            if (!string.IsNullOrWhiteSpace(first.Name))
                ItemForm.EditName = first.Name;
            if (first.Quantity > 0)
                ItemForm.EditStockA = first.Quantity;
            if (first.Rate > 0)
                ItemForm.EditCostA = first.Rate;
            if (!string.IsNullOrWhiteSpace(first.Unit))
                ItemForm.EditUnit = first.Unit;
        }

        // 4) Per-purchase hints in Notes (mirrors NewPurchaseViewModel style)
        var extraBits = new List<string>();
        if (result.AmountPaid.HasValue && result.AmountPaid > 0)
            extraBits.Add($"[OCR: paid {result.AmountPaid:N2}]");
        if (!string.IsNullOrWhiteSpace(result.PaymentMethod))
            extraBits.Add($"[OCR: via {result.PaymentMethod}]");
        if (result.DiscountAmount.HasValue && result.DiscountAmount > 0)
            extraBits.Add($"[OCR: discount {result.DiscountAmount:N2}]");
        var baseNote = result.Notes ?? "";
        var hint = string.Join("  ", extraBits);
        if (!string.IsNullOrEmpty(hint))
            Notes = string.IsNullOrEmpty(baseNote) ? hint : $"{baseNote}  {hint}";

        // 5) Recompute totals + status banner
        RecalcTotals();
        var lineCount = result.LineItems?.Count ?? 0;
        if (lineCount > 1)
        {
            StatusMessage = $"📷 OCR loaded {lineCount} line item(s). Loaded the first one — review and Save. Add the others as separate purchases if needed.";
        }
        else
        {
            StatusMessage = "📷 OCR data loaded. Review the fields and click Save Purchase.";
        }
    }
}