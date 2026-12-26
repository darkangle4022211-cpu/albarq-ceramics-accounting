namespace ALBARQ.Core.Models;

/// <summary>
/// Phase BI Plus v19: manual item entry on a customer's khata page. Used when
/// the shop owner gives items to a customer on credit WITHOUT going through the
/// formal New Sale / invoice flow. Each entry debits the customer's running balance.
///
/// Compare with SaleItem: SaleItem is part of an invoice (sales table) and feeds
/// GST reporting. CustomerKhataItem is ledger-only — no invoice, no GST.
/// </summary>
public class CustomerKhataItem
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? Grade { get; set; }       // "A" / "B" if applicable
    public string? Color { get; set; }
    public string Unit { get; set; } = "pcs";
    public decimal Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal LineTotal { get; set; }    // Quantity * Rate (computed at insert/update)
    public string? Notes { get; set; }
    public DateTime EntryDate { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}