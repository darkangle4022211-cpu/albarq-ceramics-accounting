using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services.TrueCost;

/// <summary>
/// THE TRUE COST ENGINE — the heart of AL-BARQ Desktop.
///
/// Q-locked rules encoded here:
/// - Q1: True Cost Engine is THE win condition (the moat)
/// - Q2: Only per-purchase expenses (mazdoori, parali, transport, damaged) feed true cost.
///        Rent/utilities/salaries stay in P&L only. Schema is overhead-ready for v1.1.
/// - Q3: Damage flow = owner decides per item (write-off OR B-grade)
/// - Q5: B-grade cost = A-grade cost. NO write-down, NO fudging.
/// - Q8: Weighted average cost on re-purchase. Sale cost is SNAPSHOTTED at sale time
///        and never restated. Historical profit is frozen.
/// </summary>
public class TrueCostEngine
{
    private readonly IPurchaseRepository _purchases;
    private readonly IItemRepository _items;
    private readonly ILogger<TrueCostEngine> _log;

    public TrueCostEngine(IPurchaseRepository purchases, IItemRepository items,
        ILogger<TrueCostEngine> log)
    {
        _purchases = purchases;
        _items = items;
        _log = log;
    }

    /// <summary>
    /// Q2: Compute per-item true cost by distributing per-purchase expenses
    /// proportionally to each item's purchase value.
    ///
    /// Formula (per purchase):
    ///   TotalExpenses = mazdoori + parali + transport + damaged_goods
    ///   TotalItemValue = sum(item.qty * item.purchase_rate)
    ///   For each item: ExpenseShare = (item.TotalValue / TotalItemValue) * TotalExpenses
    ///   TrueCost per unit = purchase_rate + (ExpenseShare / item.qty)
    ///
    /// Q2 caveat: rent/utilities/salaries (standalone expenses) are NOT in this formula.
    /// They appear in P&L only. Schema supports adding overhead pool in v1.1 without rewrite.
    /// </summary>
    public void ComputeTrueCost(Purchase purchase)
    {
        if (purchase.Items == null || purchase.Items.Count == 0)
            throw new InvalidOperationException("Cannot compute true cost on empty purchase");

        // Q2: total of per-purchase expenses (NOT including standalone rent/utilities)
        decimal totalExpenses = purchase.MazdooriAmount
                              + purchase.ParaliAmount
                              + purchase.TransportAmount
                              + purchase.DamagedGoodsAmount;

        // Total value of GOOD items only (damaged items are write-off, not in this base)
        decimal totalItemValue = purchase.Items.Sum(i => i.Quantity * i.PurchaseRate);
        purchase.TotalItemValue = totalItemValue;
        purchase.GrandTotal = totalItemValue + totalExpenses;

        if (totalItemValue <= 0)
        {
            // Edge case: no items or all zero-priced — distribute expenses evenly or fail
            _log.LogWarning("Purchase {BillNo} has zero item value; expenses not distributed by value", purchase.BillNumber);
            foreach (var item in purchase.Items)
            {
                item.ExpenseShare = totalExpenses / purchase.Items.Count;
                item.TrueCost = item.PurchaseRate + (purchase.Items.Count > 0 ? (item.ExpenseShare / item.Quantity) : 0);
            }
            return;
        }

        foreach (var item in purchase.Items)
        {
            decimal itemValue = item.Quantity * item.PurchaseRate;
            item.ExpenseShare = totalExpenses > 0
                ? (itemValue / totalItemValue) * totalExpenses
                : 0;
            item.TrueCost = item.Quantity > 0
                ? item.PurchaseRate + (item.ExpenseShare / item.Quantity)
                : item.PurchaseRate;
        }

        _log.LogInformation(
            "Computed true cost for {BillNo}: items={ItemCount}, totalExpenses={Expenses}, totalItemValue={ItemValue}",
            purchase.BillNumber, purchase.Items.Count, totalExpenses, totalItemValue);
    }

    /// <summary>
    /// Q3: Handle a damaged item disposition. Owner-decides-per-item.
    /// Returns a result object so the UI can show what happened.
    /// </summary>
    public DamageResult ProcessDamagedItem(DamagedItem damaged)
    {
        var result = new DamageResult
        {
            ItemId = damaged.ItemId,
            ItemName = damaged.ItemName,
            Quantity = damaged.Quantity,
            ValueLost = damaged.Quantity * damaged.Rate
        };

        if (damaged.DispositionId == (int)DamageDisposition.WriteOff)
        {
            // Write-off: pure loss, no stock created, expense line already in purchase
            result.Action = "WriteOff";
            result.Message = $"Wrote off {damaged.Quantity} {damaged.ItemName} (Rs. {result.ValueLost:N2} loss)";
        }
        else if (damaged.DispositionId == (int)DamageDisposition.BGrade)
        {
            // Q3 + Q5: damaged → B-grade stock, B-grade cost = A-grade cost (NO write-down)
            // The item is sellable at discount. Cost is HONEST — when sold, owner sees real margin.
            if (damaged.ItemId.HasValue)
            {
                var item = _items.GetById(damaged.ItemId.Value);
                if (item != null)
                {
                    decimal aGradeCost = item.WeightedCostA;
                    _items.UpdateWeightedCost(item.Id, (int)ItemGrade.B, damaged.Quantity, aGradeCost);
                    result.Action = "BGrade";
                    result.NewBCost = aGradeCost;  // Q5: same as A-grade, no fudging
                    result.Message = $"Moved {damaged.Quantity} {damaged.ItemName} to B-grade at cost Rs. {aGradeCost:N2}";
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Q8: Compute the snapshot cost for a sale line, captured AT SALE TIME.
    /// This cost is stored on the sale_items row and never recomputed.
    /// </summary>
    public decimal GetSnapshotCost(int itemId, int gradeId)
    {
        var item = _items.GetById(itemId);
        if (item == null) throw new InvalidOperationException($"Item {itemId} not found");
        return gradeId == 1 ? item.WeightedCostA : item.WeightedCostB;
    }

    /// <summary>
    /// Q8: Preview the cost for a sale BEFORE saving — used in the sale form
    /// to show "this sale will record cost Rs. X" so the owner sees the margin live.
    /// </summary>
    public CostPreview PreviewSaleCost(int itemId, int gradeId, decimal quantity)
    {
        var item = _items.GetById(itemId);
        if (item == null) return new CostPreview { ItemId = itemId, Found = false };

        decimal cost = gradeId == 1 ? item.WeightedCostA : item.WeightedCostB;
        decimal totalCost = cost * quantity;
        return new CostPreview
        {
            ItemId = itemId,
            ItemName = item.Name,
            GradeId = gradeId,
            CostPerUnit = cost,
            Quantity = quantity,
            TotalCost = totalCost,
            Found = true
        };
    }
}

public class DamageResult
{
    public int? ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal ValueLost { get; set; }
    public string Action { get; set; } = string.Empty;
    public decimal NewBCost { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class CostPreview
{
    public int ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public int GradeId { get; set; }
    public decimal CostPerUnit { get; set; }
    public decimal Quantity { get; set; }
    public decimal TotalCost { get; set; }
    public bool Found { get; set; }
}
