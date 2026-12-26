using System;
using System.Collections.Generic;
using ALBARQ.Core.Enums;

namespace ALBARQ.Core.Models;

/// <summary>
/// Purchase bill (Khareedari) — the foundation of true cost.
/// Q2: per-purchase expenses (mazdoori, parali, transport, damaged) feed true cost.
/// Q8: weighted average cost is computed on StockQty* and WeightedCost.
/// </summary>
public class Purchase
{
    public int Id { get; set; }
    public string BillNumber { get; set; } = string.Empty;       // auto: P-000001
    public string? SupplierBillRef { get; set; }                  // supplier's own ref
    public DateTime PurchaseDate { get; set; } = DateTime.UtcNow;
    public int? SupplierId { get; set; }                          // Q12: supplier master
    public string SupplierName { get; set; } = string.Empty;     // free-text fallback
    public int? TruckId { get; set; }
    public string? TruckNumber { get; set; }
    public string? DriverName { get; set; }
    /// <summary>Phase B14: بِلٹی — the driver's freight receipt chit. Cross-reference
    /// between supplier's bill and the truck that physically carried the goods.
    /// Free text — driver usually writes it on a small receipt handed over at delivery.</summary>
    public string? BilltyNumber { get; set; }

    // Per-purchase expenses (Q2: only these feed true cost)
    public decimal MazdooriAmount { get; set; } = 0;
    public decimal ParaliAmount { get; set; } = 0;
    public decimal TransportAmount { get; set; } = 0;
    public decimal DamagedGoodsAmount { get; set; } = 0;

    public decimal TotalItemValue { get; set; } = 0;              // sum of items (good only, qty*rate)
    public decimal GrandTotal { get; set; } = 0;                  // items + expenses

    // Phase AV: GST tax split (intra-state SGST+CGST, OR inter-state IGST).
    public decimal SgstPercent { get; set; } = 0;
    public decimal SgstAmount { get; set; } = 0;
    public decimal CgstPercent { get; set; } = 0;
    public decimal CgstAmount { get; set; } = 0;
    public decimal IgstPercent { get; set; } = 0;
    public decimal IgstAmount { get; set; } = 0;
    public bool IsInterstate { get; set; } = false;               // true => IGST, false => SGST+CGST

    // Phase AV: shipping address (Bill To vs Ship To on GST invoice).
    public string? ShippingName { get; set; }
    public string? ShippingAddress { get; set; }
    public string? ShippingPhone { get; set; }
    public string? ShippingState { get; set; }
    public string? ShippingGstin { get; set; }

    public int BusinessUnitId { get; set; } = 1;
    public int StatusId { get; set; } = 1;                        // DocumentStatus.Posted
    public string? ScannedImagePath { get; set; }                 // FR-OCR-007
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<PurchaseItem> Items { get; set; } = new();
    public List<DamagedItem> DamagedItems { get; set; } = new();
}

/// <summary>
/// Line item on a purchase. Q8: weighted average is computed across batches of the same item+grade.
/// </summary>
public class PurchaseItem
{
    public int Id { get; set; }
    public int PurchaseId { get; set; }
    public int ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? Color { get; set; }
    public int GradeId { get; set; } = 1;       // A or B
    public decimal Quantity { get; set; }
    /// <summary>Phase BI: how many of the received qty were damaged in transit.
    /// Stock is added for (Quantity - DamagedQty). The damaged amount feeds into
    /// the purchase's DamagedGoodsAmount expense for true-cost calc.</summary>
    public decimal DamagedQty { get; set; } = 0;
    public string Unit { get; set; } = "pcs";
    public decimal PurchaseRate { get; set; }   // per-unit purchase price
    public decimal TrueCost { get; set; }       // per-unit true cost AFTER expense distribution (Q2)
    public decimal TotalValue => Quantity * PurchaseRate;
    public decimal ExpenseShare { get; set; }   // how much of the bill's expenses this item absorbed
    public decimal TotalTrueCost => Quantity * TrueCost;
    /// <summary>Phase AV: HSN code snapshotted from item at purchase time (Q8-equivalent:
    /// items may change HSN later but the bill keeps what was on the invoice).</summary>
    public string? HsnCode { get; set; }
    /// <summary>Phase AV: MRP snapshotted at purchase time.</summary>
    public decimal Mrp { get; set; } = 0;
    public int Sequence { get; set; } = 0;      // row order in the bill
}

/// <summary>
/// Q3: damaged items — owner decides per item: write-off OR B-grade.
/// </summary>
public class DamagedItem
{
    public int Id { get; set; }
    public int PurchaseId { get; set; }
    public int? ItemId { get; set; }                    // null if free-text damaged entry
    public string ItemName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal ValueLost => Quantity * Rate;
    public int DispositionId { get; set; } = 1;         // DamageDisposition.WriteOff
    public string? Reason { get; set; }
    public Disposition Disposition => (Disposition)DispositionId;
}

public enum Disposition
{
    WriteOff = 1,
    BGrade = 2
}

/// <summary>
/// Sale (Bikri) — both cash and credit (khata).
/// Q8: cost is snapshotted at sale time, never restated.
/// Q4: discount is owner-typed, visible on invoice + ledger + P&L.
/// </summary>
public class Sale
{
    public int Id { get; set; }
    public string BillNumber { get; set; } = string.Empty;       // auto: S-000001
    public DateTime SaleDate { get; set; } = DateTime.UtcNow;    // Q9: backdate supported
    public int SaleTypeId { get; set; } = 1;                     // Cash or Credit

    public int? CustomerId { get; set; }                          // null = cash sale
    public string CustomerName { get; set; } = "Cash Sale";

    public decimal Subtotal { get; set; } = 0;
    public decimal DiscountAmount { get; set; } = 0;             // Q4: visible everywhere
    public decimal DiscountPercent { get; set; } = 0;
    public decimal TaxAmount { get; set; } = 0;                  // FBR mode (legacy single-tax)

    // Phase AV: GST split — replaces the legacy single TaxAmount when GST mode is on.
    public decimal SgstPercent { get; set; } = 0;
    public decimal SgstAmount { get; set; } = 0;
    public decimal CgstPercent { get; set; } = 0;
    public decimal CgstAmount { get; set; } = 0;
    public decimal IgstPercent { get; set; } = 0;
    public decimal IgstAmount { get; set; } = 0;
    public bool IsInterstate { get; set; } = false;               // true => IGST, false => SGST+CGST

    // Phase AV: shipping address (Bill To vs Ship To on GST invoice).
    public string? ShippingName { get; set; }
    public string? ShippingAddress { get; set; }
    public string? ShippingPhone { get; set; }
    public string? ShippingState { get; set; }
    public string? ShippingGstin { get; set; }

    public decimal Total { get; set; } = 0;
    public decimal AmountPaid { get; set; } = 0;
    public decimal BalanceDue { get; set; } = 0;                 // Total - AmountPaid

    public int PaymentMethodId { get; set; } = 1;                // Cash default
    public int BusinessUnitId { get; set; } = 1;
    public int StatusId { get; set; } = 1;                        // Posted
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<SaleItem> Items { get; set; } = new();

    /// <summary>
    /// Phase L: one-line summary of the line items, used by the Sales Register grid
    /// so the user can see what was sold at a glance ("Asian Toilet ×1, Sink ×2").
    /// Computed from Items — empty string if no items loaded.
    /// </summary>
    public string ItemsSummary
    {
        get
        {
            if (Items == null || Items.Count == 0) return "";
            return string.Join(", ", Items.Select(i =>
                $"{i.ItemName} ×{i.Quantity:0.##}"));
        }
    }
}

/// <summary>
/// Sale line item with SNAPSHOTTED cost and profit.
/// Q8: cost and profit are frozen on the sale row at sale time.
/// </summary>
public class SaleItem
{
    public int Id { get; set; }
    public int SaleId { get; set; }
    public int ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? Color { get; set; }
    public int GradeId { get; set; } = 1;
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "pcs";
    public decimal CostAtSale { get; set; }      // FROZEN — Q8
    public decimal SaleRate { get; set; }
    public decimal LineDiscount { get; set; } = 0;
    public decimal LineTotal { get; set; }       // computed at sale, then stored (Q8 snapshot)
    public decimal LineProfit { get; set; }      // FROZEN at sale time
    /// <summary>Phase AV: HSN code snapshotted at sale time (Q8 — items may
    /// change HSN later but the bill keeps what was on the invoice).</summary>
    public string? HsnCode { get; set; }
    /// <summary>Phase AV: MRP snapshotted at sale time (Q8 — display price).</summary>
    public decimal Mrp { get; set; } = 0;
    public int Sequence { get; set; } = 0;
}

/// <summary>
/// Customer payment received (Adaigi).
/// </summary>
public class CustomerPayment
{
    public int Id { get; set; }
    public string ReceiptNumber { get; set; } = string.Empty;     // auto: R-000001
    public DateTime PaymentDate { get; set; } = DateTime.UtcNow;
    public int CustomerId { get; set; }
    public decimal Amount { get; set; }
    public int PaymentMethodId { get; set; } = 1;
    public string? ChequeNumber { get; set; }
    public DateTime? ChequeDate { get; set; }
    public DateTime? ChequeClearDate { get; set; }                // Q-unanswered: bounce tracking
    public bool IsChequeCleared { get; set; } = false;
    public string? Notes { get; set; }
    // Phase AY: stamps the payment with the active business so the
    // customer_payments.business_unit_id filter in GetWithBalances
    // (CustomerRepository) can drop cross-business payments.
    public int BusinessUnitId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Supplier payment (what we pay to suppliers). Q12: mirror of customer payment.
/// </summary>
public class SupplierPayment
{
    public int Id { get; set; }
    public string VoucherNumber { get; set; } = string.Empty;     // auto: V-000001
    public DateTime PaymentDate { get; set; } = DateTime.UtcNow;
    public int SupplierId { get; set; }
    public decimal Amount { get; set; }
    public int PaymentMethodId { get; set; } = 1;
    public string? ChequeNumber { get; set; }
    public DateTime? ChequeDate { get; set; }
    public string? Notes { get; set; }
    // Phase AY: stamps the payment with the active business.
    public int BusinessUnitId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Standalone expense (rent, utilities, salaries — NOT per-purchase).
/// Q2: per-purchase expenses feed true cost; these stay in P&L only.
/// </summary>
public class Expense
{
    public int Id { get; set; }
    public string VoucherNumber { get; set; } = string.Empty;     // auto: E-000001
    public DateTime ExpenseDate { get; set; } = DateTime.UtcNow;
    public int CategoryId { get; set; }                            // ExpenseCategory enum
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
    public int? TruckId { get; set; }
    public int? PurchaseId { get; set; }                          // optional link to purchase
    public bool IsRecurring { get; set; } = false;
    public string? RecurrencePattern { get; set; }                // "Daily" | "Weekly" | "Monthly"
    public DateTime? RecurrenceEndDate { get; set; }
    public int BusinessUnitId { get; set; } = 1;
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;       // v1.0: soft-delete with JSON trash backup
    public DateTime? LastProcessedDate { get; set; }  // FR-EXP-004: recurring expense tracking
}

/// <summary>
/// Stock transfer between grades. Q5: B-grade carries A-grade cost (no write-down).
/// </summary>
public class StockTransfer
{
    public int Id { get; set; }
    public string Reference { get; set; } = string.Empty;         // auto: T-000001
    public DateTime TransferDate { get; set; } = DateTime.UtcNow;
    public int ItemId { get; set; }
    public int FromGradeId { get; set; } = 1;                     // A or B
    public int ToGradeId { get; set; } = 2;
    public decimal Quantity { get; set; }
    public string? Reason { get; set; }
    public int BusinessUnitId { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// FR-INV-007: per-item stock ledger entry. Signed change_qty (+ purchase, - sale, etc.)
/// and the running new_qty after the change. Ref points back to the source document.
/// </summary>
public class StockHistoryEntry
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public int GradeId { get; set; } = 1;        // 1=A, 2=B
    public decimal ChangeQty { get; set; }      // signed
    public decimal NewQty { get; set; }         // running balance
    public string RefType { get; set; } = "";   // 'sale' | 'purchase' | 'transfer' | 'damaged_writeoff' | 'manual_adjust'
    public int? RefId { get; set; }
    public string? RefNumber { get; set; }      // S-000001, P-000001, etc.
    public string? Reason { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// FR-INV-008: cost-price snapshot taken on every weighted-cost update.
/// Powers the price history line chart per item.
/// </summary>
public class PriceHistoryEntry
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public int GradeId { get; set; } = 1;
    public decimal WeightedCost { get; set; }
    public decimal StockQty { get; set; }
    public string RefType { get; set; } = "";
    public int? RefId { get; set; }
    public string? RefNumber { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Audit log entry. Q13: every change tracked, JSON old/new values, immutable.
/// </summary>
public class AuditLogEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string TableName { get; set; } = string.Empty;
    public int RecordId { get; set; }
    public string Action { get; set; } = string.Empty;            // INSERT, UPDATE, DELETE
    public string? OldValuesJson { get; set; }
    public string? NewValuesJson { get; set; }
    public string? UserContext { get; set; }                       // single-user, but track session
}

/// <summary>
/// Settings (key-value store for app config).
/// </summary>
public class Setting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Sequential counters for bill numbers (Q-locked: no gaps, voided marked VOID).
/// </summary>
public class SequenceCounter
{
    public string SequenceName { get; set; } = string.Empty;     // "SALE", "PURCHASE", "PAYMENT", etc.
    public long LastValue { get; set; } = 0;
}
