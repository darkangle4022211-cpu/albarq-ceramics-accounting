using System;

namespace ALBARQ.Core.Models;

/// <summary>
/// Phase BI Plus v21: Document images model. Stores metadata and local copy file paths
/// for images (invoices, receipts, expense vouchers, etc.) that the user uploads.
/// </summary>
public class DocumentImage
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime DocumentDate { get; set; } = DateTime.Today;
    public string Category { get; set; } = string.Empty; // "Purchase Invoice", "Sale Receipt", "Expense Voucher", "Other"
    public string FilePath { get; set; } = string.Empty;  // relative to AppDataPath/StoredDocuments
    public string? Notes { get; set; }
    public int BusinessUnitId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
