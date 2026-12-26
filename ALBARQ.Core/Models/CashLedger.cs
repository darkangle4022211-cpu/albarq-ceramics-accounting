using System;

namespace ALBARQ.Core.Models;

/// <summary>
/// Phase AW: a single cash movement. One row per cash inflow/outflow event.
/// Used by the Balance Sheet to compute real Cash in Hand (the app didn't
/// track this before — only credit khata was visible).
///
/// The user logs:
///   - Inflow: Customer Payment Received (cash from customer on khata),
///             Cash Sale (cash sale without credit),
///             Capital Injection (owner put money INTO the business),
///             Other Inflow (bank withdrawal, refund received, etc.)
///   - Outflow: Supplier Payment Made (cash to supplier on khata),
///              Cash Expense (rent, utilities, salaries),
///              Owner Drawing (owner took cash for personal use),
///              Other Outflow (bank deposit, refund paid, etc.)
///
/// The Balance Sheet sums (Direction=1, Amount) - (Direction=0, Amount) and
/// adds opening_cash_balance from settings to get the as-of Cash in Hand.
/// </summary>
public class CashLedgerEntry
{
    public int Id { get; set; }
    public DateTime EntryDate { get; set; } = DateTime.UtcNow;
    public int EntryTypeId { get; set; }
    /// <summary>1 = Inflow (cash in), 0 = Outflow (cash out). Denormalized for fast SUM.</summary>
    public int Direction { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;

    // Optional links — only one of these is set per row depending on EntryTypeId
    public int? CustomerId { get; set; }
    public int? SupplierId { get; set; }
    public int? ExpenseId { get; set; }

    public int BusinessUnitId { get; set; } = 1;
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Computed
    public Enums.CashEntryType EntryType => (Enums.CashEntryType)EntryTypeId;
    public bool IsInflow => Direction == 1;
    public bool IsOutflow => Direction == 0;
    public string DirectionLabel => Direction == 1 ? "Cash In" : "Cash Out";

    public string EntryTypeLabel => EntryTypeId switch
    {
        1 => "Customer Payment",
        2 => "Cash Sale",
        3 => "Capital Injection",
        4 => "Other Inflow",
        5 => "Supplier Payment",
        6 => "Cash Expense",
        7 => "Owner Drawing",
        8 => "Other Outflow",
        _ => $"Type {EntryTypeId}"
    };
}

/// <summary>
/// Phase AW: snapshot of cash position. Computed on demand by BalanceSheetService.
/// </summary>
public class CashPosition
{
    public decimal OpeningBalance { get; set; }       // from settings (one-time)
    public decimal PeriodInflows { get; set; }        // SUM of Inflow entries in period
    public decimal PeriodOutflows { get; set; }       // SUM of Outflow entries in period
    public decimal CashInHand => OpeningBalance + PeriodInflows - PeriodOutflows;
    public int PeriodEntryCount { get; set; }
    public DateTime? FirstEntryDate { get; set; }
    public DateTime? LastEntryDate { get; set; }
}