using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data.Repositories;
using ALBARQ.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ALBARQ.Desktop.ViewModels;

/// <summary>
/// Phase AW+ Quick Stock — a stripped-down stock intake flow. No supplier bill,
/// no GST, no expenses — just items + qty + date + optional note. Used by the
/// OCR Scanner's Stock mode: drop a photo of a handwritten delivery slip, the
/// OCR pulls the items, the user reviews and clicks "Add Stock" to bump the
/// item catalogue's stock_qty_a directly.
///
/// Distinct from NewPurchaseView which is a full invoice (supplier, GST, true-cost
/// engine, etc). QuickStock is for informal "I got 50 bags of cement, here's
/// the slip" deliveries where the supplier didn't give a proper bill.
/// </summary>
public partial class QuickStockViewModel : ObservableObject
{
    private readonly IItemRepository _items;
    private readonly IStockHistoryRepository _stockHistory;

    public QuickStockViewModel() : this(null!, null!) { /* design-time */ }

    public QuickStockViewModel(IItemRepository items, IStockHistoryRepository stockHistory)
    {
        _items = items;
        _stockHistory = stockHistory;
        _stockDate = DateTime.Now;
        _itemsCollection = new ObservableCollection<Item>(items?.GetAll() ?? new System.Collections.Generic.List<Item>());
    }

    [ObservableProperty] private DateTime _stockDate = DateTime.Now;
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string _statusMessage = "Add the items you received, then click 'Add Stock'.";

    private readonly ObservableCollection<Item> _itemsCollection;
    public ObservableCollection<Item> Items => _itemsCollection;

    public ObservableCollection<QuickStockLine> Lines { get; } = new();

    partial void OnStockDateChanged(DateTime value) { }
    partial void OnNoteChanged(string value) { }

    [RelayCommand]
    public void AddBlankLine()
    {
        Lines.Add(new QuickStockLine { Name = "", Quantity = 1, Unit = "pcs" });
    }

    [RelayCommand]
    public void AddLine(QuickStockLine template)
    {
        Lines.Add(template ?? new QuickStockLine { Name = "", Quantity = 1, Unit = "pcs" });
    }

    /// <summary>
    /// Phase AW+ OCR pre-fill: called by MainWindow after the OCR scan routes
    /// here. Each line item from the slip becomes a row. Items not yet in the
    /// catalogue are auto-created (same FK fix as NewSale/NewPurchase).
    /// </summary>
    public void LoadFromOcrResult(OcrResult result)
    {
        if (result == null) return;
        if (result.BillDate.HasValue) StockDate = result.BillDate.Value;
        if (!string.IsNullOrWhiteSpace(result.KhataReference)) Note = result.KhataReference;
        if (!string.IsNullOrWhiteSpace(result.Notes)) Note = result.Notes!;
        Lines.Clear();
        var autoCreated = new System.Collections.Generic.List<string>();
        foreach (var li in result.LineItems)
        {
            if (string.IsNullOrWhiteSpace(li.Name) || li.Quantity <= 0) continue;
            var match = _items.FindByName(li.Name);
            if (match == null)
            {
                match = _items.GetOrCreateByName(li.Name, defaultRate: 0m);
                autoCreated.Add(li.Name);
                Items.Clear();
                foreach (var i in _items.GetAll()) Items.Add(i);
            }
            Lines.Add(new QuickStockLine
            {
                Name = li.Name,
                SelectedItem = match,
                Quantity = li.Quantity,
                Unit = string.IsNullOrWhiteSpace(li.Unit) ? "pcs" : li.Unit
            });
        }
        if (autoCreated.Count > 0)
        {
            var preview = autoCreated.Count <= 3
                ? string.Join(", ", autoCreated)
                : string.Join(", ", autoCreated.Take(3)) + $" and {autoCreated.Count - 3} more";
            StatusMessage = $"ℹ Auto-created {autoCreated.Count} new item(s) in the catalogue: {preview}. " +
                            "Set the right cost + rate in Stock → Edit later.";
        }
        else if (Lines.Count > 0)
        {
            StatusMessage = $"✓ Loaded {Lines.Count} line(s) from OCR. Review and click Add Stock.";
        }
    }

    [RelayCommand]
    public async Task AddStockAsync()
    {
        if (Lines.Count == 0)
        {
            StatusMessage = "⚠ No items to add. Use + Add Line first.";
            return;
        }
        // Validate: at least one line with a name and qty > 0.
        var valid = Lines.Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Quantity > 0).ToList();
        if (valid.Count == 0)
        {
            StatusMessage = "⚠ No valid lines (need an item name + quantity > 0).";
            return;
        }
        int added = 0;
        try
        {
            foreach (var line in valid)
            {
                // Re-resolve by name to pick up any auto-created items from LoadFromOcrResult.
                var item = line.SelectedItem ?? _items.FindByName(line.Name);
                if (item == null)
                {
                    item = _items.GetOrCreateByName(line.Name, defaultRate: 0m);
                }
                var gradeId = 1;
                // Phase AW+ stock increment: directly add to stock_qty_a. We use
                // the existing IItemRepository.UpdateWeightedCost path which
                // accepts a positive delta by convention — passing positive qty
                // adds stock. (See ItemRepository for the actual SQL.)
                _items.UpdateWeightedCost(item.Id, gradeId, line.Quantity, item.WeightedCostA);
                _stockHistory.Log(item.Id, gradeId, line.Quantity, item.StockQtyA + line.Quantity,
                    "quick-stock-ocr", 0, "OCR",
                    $"Quick stock intake: {line.Quantity} {line.Unit} of {line.Name}. {Note}".Trim(),
                    null, null);
                added++;
            }
            StatusMessage = $"✅ Added {added} item(s) to stock on {StockDate:yyyy-MM-dd}. Note: {Note}";
            Lines.Clear();
            Note = "";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Add Stock failed: {ex.Message}";
            Serilog.Log.Error(ex, "[QuickStock] AddStockAsync failed");
        }
        await Task.CompletedTask;
    }

    [RelayCommand]
    public void Clear()
    {
        Lines.Clear();
        Note = "";
        StatusMessage = "Cleared. Add new items or drop an image for OCR pre-fill.";
    }
}

public partial class QuickStockLine : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private Item? _selectedItem;
    [ObservableProperty] private decimal _quantity = 1;
    [ObservableProperty] private string _unit = "pcs";
}
