using System;

namespace ALBARQ.Core.Models;

/// <summary>
/// Customer (Grahak) — owns the khata (credit ledger).
/// Q6: opening balance on Day 1. Q11: status computed daily.
/// </summary>
public class Customer
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Phase BI Plus v18: name of the business the customer runs (where
    /// they sell the stuff they buy from us). Separate from the personal Name
    /// field, which is who we're billing. Added because the client's voice
    /// message explicitly called this out as a needed field on the customer page.</summary>
    public string? ShopName { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    /// <summary>Phase BI Plus v18: physical address of the customer's shop.
    /// Added so the shop owner has a quick reference of where to deliver / collect.</summary>
    public string? ShopAddress { get; set; }
    public string? NTN { get; set; }
    /// <summary>Phase AV: GSTIN for GST-style invoices (15-char Indian GST number,
    /// or Pakistan NTN/STRN if the user reuses the field that way).</summary>
    public string? GSTIN { get; set; }
    /// <summary>Phase AV: billing state — drives SGST vs IGST determination.</summary>
    public string? State { get; set; }

    // Shipping address (Bill To vs Shipping To separation on GST invoice)
    public string? ShippingName { get; set; }
    public string? ShippingAddress { get; set; }
    public string? ShippingPhone { get; set; }
    public string? ShippingState { get; set; }
    public string? ShippingGSTIN { get; set; }

    public decimal CreditLimit { get; set; } = 0;     // PKR — FR-SAL-010 warn
    public int PaymentCycleId { get; set; } = 2;      // default: Friday (Pakistani wholesale)
    public decimal OpeningBalance { get; set; } = 0;  // Q6: opening balance on first launch
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public bool IsInactive { get; set; } = false;     // Q7: bad debt write-off = inactive
    public string? Notes { get; set; }

    // Computed (not stored) — populated by repository join
    public decimal CurrentBalance { get; set; }
    public DateTime? LastPaymentDate { get; set; }
    public int? DaysSinceLastPayment { get; set; }
    public int StatusId { get; set; }  // KhataStatus enum value
    public string StatusName => ((Enums.KhataStatus)StatusId).ToString();

    // Phase BI Plus v15: lifetime purchase / payment / advance totals — surfaces
    // on the Khata list view so the shop owner sees "what he bought from me" +
    // "how much money he gave me in advance" + "how much is left" without drilling
    // into the customer detail page. Computed by CustomerRepository.GetWithBalances.
    public decimal TotalPurchased { get; set; }        // Σ sale.total over all sales
    public decimal TotalPaid { get; set; }            // Σ sale.amount_paid over all sales (matches TotalPurchased - Balance)
    public int TotalItemsBought { get; set; }         // Σ sale_items.quantity over all sales
    public int TotalSaleCount { get; set; }           // count of sales
    public decimal AdvancePaid { get; set; }         // max(0, TotalPaid - TotalPurchased) at row level — but the SQL computed the row-level version

    // FR-KHA-007: manual status override (nullable; falls back to computed)
    public int? ManualStatusId { get; set; }
    public string? ManualStatusNote { get; set; }
    public DateTime? ManualStatusAt { get; set; }
    public bool HasManualOverride => ManualStatusId.HasValue;
}

/// <summary>
/// Supplier — mirror of customer but for money WE owe them.
/// Q12: full supplier ledger, mirror of customer khata.
/// </summary>
public class Supplier
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? NTN { get; set; }
    /// <summary>Phase AV: supplier GSTIN (printed on purchase bill header).</summary>
    public string? GSTIN { get; set; }
    /// <summary>Phase AV: supplier state — used for IGST determination.</summary>
    public string? State { get; set; }
    public int PaymentTermsDays { get; set; } = 30;
    public decimal OpeningBalance { get; set; } = 0;  // Q6: opening balance owed
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public bool IsInactive { get; set; } = false;
    public string? Notes { get; set; }

    // Computed
    public decimal CurrentBalance { get; set; }
    public decimal TotalPurchased { get; set; }  // Phase 4: opening + all purchases
    public decimal TotalPaid { get; set; }       // Phase 4: sum of supplier_payments
    public DateTime? LastPaymentDate { get; set; }
    public int? DaysSinceLastPayment { get; set; }

    /// <summary>Phase 4: paid / unpaid / partial status, computed from
    /// CurrentBalance + TotalPaid. "Paid" = balance == 0 (or negative, overpaid).
    /// "Unpaid" = balance > 0 AND no payments made. "Partial" = balance > 0
    /// AND some payments were made (i.e. we owe less than the original amount).</summary>
    public string PaymentStatus
    {
        get
        {
            if (CurrentBalance <= 0.01m) return "Paid";
            if (TotalPaid <= 0.01m) return "Unpaid";
            return "Partial";
        }
    }
}

/// <summary>
/// Item / SKU. Q-locked rules:
/// - Per-purchase expenses feed true cost (Q2)
/// - B-grade cost = A-grade cost (Q5)
/// - Sale cost is snapshotted at sale time, never restated (Q8)
/// </summary>
public class Item
{
    public int Id { get; set; }
    public string SKU { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Color { get; set; }
    public int CategoryId { get; set; }              // FR-INV-002
    public string Unit { get; set; } = "pcs";        // pcs, sqft, set, etc.
    public int BusinessUnitId { get; set; } = 1;     // Ceramics default

    // A-grade stock + cost
    public decimal StockQtyA { get; set; } = 0;
    public decimal WeightedCostA { get; set; } = 0;
    public decimal SaleRateA { get; set; } = 0;
    public decimal? MarkupPercentA { get; set; }
    /// <summary>Phase AV: MRP (Maximum Retail Price) — display price on the GST invoice.
    /// Distinct from SaleRateA which is the actual transaction price.</summary>
    public decimal MrpA { get; set; } = 0;

    // B-grade stock + cost (Q5: same cost as A-grade, different sale rate)
    public decimal StockQtyB { get; set; } = 0;
    public decimal WeightedCostB { get; set; } = 0;
    public decimal SaleRateB { get; set; } = 0;
    public decimal? MarkupPercentB { get; set; }
    /// <summary>Phase AV: MRP for B-grade stock.</summary>
    public decimal MrpB { get; set; } = 0;

    /// <summary>Phase AV: HSN (Harmonized System of Nomenclature) code — required
    /// field on every GST invoice line item. Free text so the user can enter
    /// any country's tax code (HSN, PCT, etc.).</summary>
    public string? HsnCode { get; set; }

    public int ReorderLevel { get; set; } = 0;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Product category. FR-INV-002:
/// Ceramics, Plastic Items, Geysers, Shower Sets (Plastic), Shower Sets (Steel), Commode Covers, Water Tanks
/// </summary>
public class Category
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? RomanUrduName { get; set; }
    public int BusinessUnitId { get; set; } = 1;
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// Truck (Mazda). FR-PUR-003: truck size, truck number, driver per purchase.
/// </summary>
public class Truck
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;       // e.g., "LEB-1234"
    public string? DriverName { get; set; }
    public int SizeId { get; set; } = 2;                     // Medium default
    public string? Capacity { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Phase Z fix: BadDebt was previously declared in ALBARQ.Data layer but
/// referenced from the ALBARQ.Core interface (IRepositories.cs). The build
/// was failing intermittently depending on project reference order. Moving
/// it to Core.Models is the architecturally correct home (the interface in
/// Core needs to be able to name the type).
/// </summary>
public class BadDebt
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public DateTime WriteOffDate { get; set; }
    public decimal Amount { get; set; }
    public string? Reason { get; set; }
    public int BusinessUnitId { get; set; }
    public DateTime CreatedAt { get; set; }
}
