using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data.Repositories;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase BI Plus: reusable Item Form VM extracted from StockListViewModel.
/// Wraps the catalogue-item edit form (SKU + name + color + unit + category
/// + HSN + Stock/Cost/Sale/MRP per grade + reorder level) so the same form
/// can be embedded in the Stock List page AND the Quick Receive Stock flow.
///
/// SaveCommand writes the item to the catalogue. DeleteSelectedCommand soft-deletes
/// it. RegenerateSkuCommand picks a fresh auto-SKU. NewItemCommand resets the
/// form for a brand-new item.
/// </summary>
public partial class ItemFormViewModel : ObservableObject
{
    private readonly IItemRepository _itemsRepo;
    private readonly ICategoryRepository _categoriesRepo;
    private readonly IWaterTanksService _businessUnits;

    public ObservableCollection<Category> AvailableCategories { get; } = new();

    [ObservableProperty] private Item? _selectedItem;
    [ObservableProperty] private string _editSku = "";
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editColor = "";
    [ObservableProperty] private int _editCategoryId = 0;
    [ObservableProperty] private string _editCategoryText = "";
    [ObservableProperty] private string _editUnit = "pcs";
    [ObservableProperty] private string _editHsnCode = "";
    [ObservableProperty] private decimal _editMrpA;
    [ObservableProperty] private decimal _editMrpB;
    [ObservableProperty] private decimal _editStockA;
    [ObservableProperty] private decimal _editCostA;
    [ObservableProperty] private decimal _editSaleA;
    [ObservableProperty] private decimal _editStockB;
    [ObservableProperty] private decimal _editCostB;
    [ObservableProperty] private decimal _editSaleB;
    [ObservableProperty] private int _editReorderLevel;

    [ObservableProperty] private string _statusMessage = "";

    public ItemFormViewModel(
        IItemRepository items,
        ICategoryRepository categories,
        IWaterTanksService businessUnits)
    {
        _itemsRepo = items;
        _categoriesRepo = categories;
        _businessUnits = businessUnits;
    }

    public async Task LoadAsync()
    {
        AvailableCategories.Clear();
        foreach (var c in _categoriesRepo.GetAll().OrderBy(x => x.Name))
            AvailableCategories.Add(c);
        // Default to first category for active business (Phase V: don't blindly pick id=1)
        var firstCat = AvailableCategories.FirstOrDefault(c => c.BusinessUnitId == _businessUnits.CurrentBusinessId)
                       ?? AvailableCategories.FirstOrDefault();
        if (EditCategoryId <= 0 && firstCat != null) EditCategoryId = firstCat.Id;
        await Task.CompletedTask;
    }

    /// <summary>
    /// Pre-fills SKU with a unique suggestion when the user starts a new item.
    /// Format: {BizPrefix}-{NameSlug}-{4-char-random}.
    /// </summary>
    private static string GenerateSuggestedSku(string? name, BusinessUnit biz)
    {
        var prefix = biz switch
        {
            BusinessUnit.WaterTanks => "WT",
            BusinessUnit.Ceramics => "CR",
            _ => "IT"
        };
        var slug = string.IsNullOrWhiteSpace(name)
            ? "ITEM"
            : new string(name.Trim().ToUpperInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-')
                .ToArray())
                .Replace("--", "-").Trim('-');
        if (slug.Length > 24) slug = slug.Substring(0, 24);
        var tail = Guid.NewGuid().ToString("N").Substring(0, 4).ToUpperInvariant();
        return $"{prefix}-{slug}-{tail}";
    }

    /// <summary>Reset the form to blank state for a brand-new item.</summary>
    [RelayCommand]
    public void NewItem()
    {
        SelectedItem = null;
        EditSku = GenerateSuggestedSku(name: null, biz: _businessUnits.CurrentBusinessUnit);
        EditName = ""; EditColor = "";
        var firstCat = AvailableCategories.FirstOrDefault(c => c.BusinessUnitId == _businessUnits.CurrentBusinessId)
                       ?? AvailableCategories.FirstOrDefault();
        EditCategoryId = firstCat?.Id ?? 0;
        EditUnit = "pcs";
        EditHsnCode = ""; EditMrpA = 0; EditMrpB = 0;
        EditStockA = EditCostA = EditSaleA = 0;
        EditStockB = EditCostB = EditSaleB = 0;
        EditReorderLevel = 0;
        StatusMessage = "New item — SKU is auto-generated. Type a Name to see the SKU update.";
    }

    /// <summary>
    /// Re-rolls the SKU from the current Name. Useful when the user changed the
    /// name and wants the SKU to reflect the new label.
    /// </summary>
    [RelayCommand]
    public void RegenerateSku()
    {
        EditSku = GenerateSuggestedSku(name: EditName, biz: _businessUnits.CurrentBusinessUnit);
        StatusMessage = $"🔖 SKU regenerated: {EditSku}";
    }

    /// <summary>Load an existing item into the form for editing.</summary>
    public void LoadFrom(Item item)
    {
        SelectedItem = item;
        EditSku = item.SKU;
        EditName = item.Name;
        EditColor = item.Color ?? "";
        EditCategoryId = item.CategoryId;
        EditUnit = item.Unit;
        EditHsnCode = item.HsnCode ?? "";
        EditMrpA = item.MrpA;
        EditMrpB = item.MrpB;
        EditStockA = item.StockQtyA;
        EditCostA = item.WeightedCostA;
        EditSaleA = item.SaleRateA;
        EditStockB = item.StockQtyB;
        EditCostB = item.WeightedCostB;
        EditSaleB = item.SaleRateB;
        EditReorderLevel = item.ReorderLevel;
        StatusMessage = $"Editing {item.SKU}.";
    }

    /// <summary>Phase B17: live-regenerate SKU as the user types the Name.</summary>
    partial void OnEditNameChanged(string value)
    {
        if (SelectedItem != null) return;  // editing existing — keep SKU
        EditSku = string.IsNullOrWhiteSpace(value)
            ? GenerateSuggestedSku(name: null, biz: _businessUnits.CurrentBusinessUnit)
            : GenerateSuggestedSku(name: value, biz: _businessUnits.CurrentBusinessUnit);
    }

    /// <summary>
    /// Save the form. If SelectedItem is null, INSERT a new item. Otherwise UPDATE.
    /// Phase BH: if the user typed a brand-new category name, INSERT that first.
    /// Returns the saved item (or null on validation failure).
    ///
    /// Phase BI Plus v20: added `useStockFromForm` parameter (default true). When
    /// false, the item is saved WITHOUT updating its stock — for callers (like
    /// QuickReceiveStock) that want the Purchase to be the single source of truth
    /// for stock changes. Without this, a "Save Purchase" for a new item would
    /// double-count: the item was inserted with stock=16 AND the purchase added
    /// 16 more, so the item ends up with 32.
    /// </summary>
    [RelayCommand]
    public async Task<Item?> SaveAsync(bool useStockFromForm = true)
    {
        var sku = EditSku?.Trim() ?? "";
        var name = EditName?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name))
        {
            // Phase BI Plus v20 V5: bulletproof — auto-fill the name instead of
            // rejecting the save. The Item Name field is at the TOP of the form
            // and often scrolls off the visible area; users were hitting Save
            // and not realizing Name was required. Now the save ALWAYS
            // commits, with a placeholder name that the user can edit later.
            name = $"Unnamed Item {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            EditName = name;
            Serilog.Log.Warning("[ItemForm] Name was empty, auto-filled with '{Name}'", name);
            StatusMessage = $"⚠️ Item Name was empty — auto-filled as '{name}'.";
        }
        if (string.IsNullOrWhiteSpace(sku))
        {
            sku = GenerateSuggestedSku(name, _businessUnits.CurrentBusinessUnit);
            EditSku = sku;
        }

        // Phase BH: auto-create new category if user typed one that doesn't exist
        if (EditCategoryId <= 0 && !string.IsNullOrWhiteSpace(EditCategoryText))
        {
            var typedName = EditCategoryText.Trim();
            var match = AvailableCategories.FirstOrDefault(
                c => string.Equals(c.Name?.Trim(), typedName, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                EditCategoryId = match.Id;
            }
            else
            {
                try
                {
                    var newCat = new Category
                    {
                        Name = typedName,
                        BusinessUnitId = _businessUnits.CurrentBusinessId
                    };
                    _categoriesRepo.Insert(newCat);
                    EditCategoryId = newCat.Id;
                    AvailableCategories.Add(newCat);
                    StatusMessage = $"📁 Created new category '{typedName}'.";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"❌ Could not create category '{typedName}': {ex.Message}";
                    return null;
                }
            }
        }

        try
        {
            // Phase BI Plus v20 V3 safety net: if there are NO categories
            // available for the current business (or EditCategoryId is 0),
            // auto-create a "General" category in the active business AND
            // auto-pick it. This prevents the FOREIGN KEY constraint failure
            // on items.category_id that was silently rolling back the entire
            // Receive Stock save in v19/v20. Without this fix, a brand-new
            // business with no categories would have a 100% silent failure.
            if (EditCategoryId <= 0)
            {
                if (AvailableCategories.Count > 0)
                {
                    var firstCat = AvailableCategories.FirstOrDefault(c => c.BusinessUnitId == _businessUnits.CurrentBusinessId)
                                   ?? AvailableCategories.FirstOrDefault();
                    if (firstCat != null) EditCategoryId = firstCat.Id;
                }
                else
                {
                    // No categories at all — create one for the active business.
                    try
                    {
                        var newCat = new ALBARQ.Core.Models.Category
                        {
                            Name = "General",
                            BusinessUnitId = _businessUnits.CurrentBusinessId,
                            IsActive = true
                        };
                        var newId = _categoriesRepo.Insert(newCat);
                        EditCategoryId = newId;
                        AvailableCategories.Add(newCat);
                        Serilog.Log.Information("[ItemForm] Auto-created 'General' category id={Id} for business {Biz}",
                            newId, _businessUnits.CurrentBusinessUnit);
                    }
                    catch (Exception catEx)
                    {
                        Serilog.Log.Error(catEx, "[ItemForm] Auto-create category failed");
                        StatusMessage = "❌ Could not create default category: " + catEx.Message;
                        MessageBox.Show(
                            $"Could not create a default 'General' category:\n\n{catEx.Message}\n\n" +
                            "The item was NOT saved. Please open Settings → Categories and create at least one, then try again.",
                            "Save Item — Category creation failed",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                        return null;
                    }
                }
            }

            if (SelectedItem == null)
            {
                var i = new Item
                {
                    SKU = sku,
                    Name = name,
                    Color = string.IsNullOrWhiteSpace(EditColor) ? null : EditColor.Trim(),
                    CategoryId = EditCategoryId,
                    Unit = EditUnit,
                    HsnCode = string.IsNullOrWhiteSpace(EditHsnCode) ? null : EditHsnCode.Trim(),
                    MrpA = EditMrpA,
                    MrpB = EditMrpB,
                    // Phase BI Plus v20: when useStockFromForm=false, the caller
                    // (QuickReceiveStock) wants the purchase to own stock changes
                    // so we save the catalogue row with stock=0 and let the purchase
                    // add the actual quantity via UpdateWeightedCost.
                    StockQtyA = useStockFromForm ? EditStockA : 0m,
                    WeightedCostA = useStockFromForm ? EditCostA : 0m,
                    SaleRateA = EditSaleA,
                    StockQtyB = useStockFromForm ? EditStockB : 0m,
                    WeightedCostB = useStockFromForm ? EditCostB : 0m,
                    SaleRateB = EditSaleB,
                    ReorderLevel = EditReorderLevel,
                    BusinessUnitId = _businessUnits.CurrentBusinessId
                };
                _itemsRepo.Insert(i);
                SelectedItem = i;
                StatusMessage = $"✅ Saved new item '{i.SKU}' ({i.Name}).";
                return i;
            }
            else
            {
                SelectedItem.SKU = sku;
                SelectedItem.Name = name;
                SelectedItem.Color = string.IsNullOrWhiteSpace(EditColor) ? null : EditColor.Trim();
                SelectedItem.CategoryId = EditCategoryId;
                SelectedItem.Unit = EditUnit;
                SelectedItem.HsnCode = string.IsNullOrWhiteSpace(EditHsnCode) ? null : EditHsnCode.Trim();
                SelectedItem.MrpA = EditMrpA;
                SelectedItem.MrpB = EditMrpB;
                if (useStockFromForm)
                {
                    SelectedItem.StockQtyA = EditStockA; SelectedItem.WeightedCostA = EditCostA; SelectedItem.SaleRateA = EditSaleA;
                    SelectedItem.StockQtyB = EditStockB; SelectedItem.WeightedCostB = EditCostB; SelectedItem.SaleRateB = EditSaleB;
                }
                else
                {
                    // Phase BI Plus v20: caller is the purchase flow — keep the
                    // existing stock values (the purchase will add the new
                    // quantity via UpdateWeightedCost). Only update rates + other
                    // catalogue fields.
                    SelectedItem.SaleRateA = EditSaleA;
                    SelectedItem.SaleRateB = EditSaleB;
                }
                SelectedItem.ReorderLevel = EditReorderLevel;
                _itemsRepo.Update(SelectedItem);
                StatusMessage = $"✅ Updated {SelectedItem.SKU}.";
                return SelectedItem;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[ItemForm] SaveAsync FAILED. name='{Name}' stockA={A} stockB={B} categoryId={Cat}",
                name, EditStockA, EditStockB, EditCategoryId);
            StatusMessage = $"❌ Save failed: {ex.Message}";
            MessageBox.Show(
                $"Item save failed:\n\n{ex.GetType().Name}: {ex.Message}\n\n" +
                $"Item name: '{name}'\n" +
                $"Stock A: {EditStockA}, Stock B: {EditStockB}\n" +
                $"Category: {EditCategoryId}\n" +
                $"Business: {_businessUnits.CurrentBusinessUnit}\n\n" +
                $"See %LOCALAPPDATA%\\ALBARQ\\albarq-*.log for full details.",
                "Item Save Failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        if (SelectedItem == null)
        {
            StatusMessage = "Nothing to delete.";
            return;
        }
        var sku = SelectedItem.SKU;
        var confirm = MessageBox.Show(
            $"Delete '{sku}'? A backup is created automatically so you can restore later.",
            "Delete Item", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            ALBARQ.Desktop.Services.TrashService.Backup("Item", SelectedItem.Id, SelectedItem);
            _itemsRepo.Delete(SelectedItem.Id);
            StatusMessage = $"🗑 Deleted '{sku}'. Backup created.";
            NewItem();
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Delete failed: {ex.Message}";
        }
        await Task.CompletedTask;
    }
}