using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services.Khata;

/// <summary>
/// Customer Khata service — applies the Q-locked business rules:
/// - Q6: opening balances on first launch
/// - Q7: bad debt write-off = real P&L expense, customer marked inactive
/// - Q11: status = days since last payment (default 30 days), Friday recovery list
/// </summary>
public class KhataService
{
    private readonly ICustomerRepository _customers;
    private readonly ILogger<KhataService> _log;

    public KhataService(ICustomerRepository customers, ILogger<KhataService> log)
    {
        _customers = customers;
        _log = log;
    }

    /// <summary>
    /// Q11: Compute khata status for a customer given their last payment date and balance.
    /// Status flow:
    ///   balance = 0                → Paid
    ///   balance > 0, days < thresh → Current
    ///   balance > 0, days > thresh → Overdue
    ///   cycle = Friday, bal > 0    → Friday (in addition to Current/Overdue)
    /// </summary>
    public KhataStatus ComputeStatus(decimal balance, DateTime? lastPaymentDate, PaymentCycle cycle, int overdueDays = 30)
    {
        if (balance == 0) return KhataStatus.Paid;
        if (!lastPaymentDate.HasValue) return KhataStatus.Overdue;  // never paid = overdue

        int days = (int)(DateTime.UtcNow - lastPaymentDate.Value).TotalDays;
        if (days > overdueDays) return KhataStatus.Overdue;
        return cycle == PaymentCycle.Friday ? KhataStatus.Friday : KhataStatus.Current;
    }

    /// <summary>
    /// Q7: Write off bad debt. Customer marked inactive, balance zeroed via bad_debts entry.
    /// </summary>
    public BadDebtResult WriteOffBadDebt(int customerId, decimal amount, string reason, int businessUnitId = 1)
    {
        var cust = _customers.GetById(customerId);
        if (cust == null) throw new InvalidOperationException($"Customer {customerId} not found");

        if (amount <= 0) throw new ArgumentException("Amount must be positive", nameof(amount));
        if (cust.OpeningBalance + GetCurrentBalance(customerId) < amount)
            throw new InvalidOperationException($"Write-off amount ({amount}) exceeds customer's current balance");

        var id = _customers.RecordBadDebt(customerId, amount, reason, businessUnitId);
        _log.LogWarning("Bad debt write-off: customer={Cust}, amount={Amt}, reason={Reason}", cust.Name, amount, reason);

        return new BadDebtResult
        {
            Id = id,
            CustomerId = customerId,
            Amount = amount,
            Reason = reason,
            CustomerMarkedInactive = true
        };
    }

    /// <summary>
    /// Q6: Helper to set opening balances in bulk (used by Excel import).
    /// </summary>
    public void SetOpeningBalance(int customerId, decimal balance)
    {
        var cust = _customers.GetById(customerId);
        if (cust == null) throw new InvalidOperationException($"Customer {customerId} not found");
        cust.OpeningBalance = balance;
        _customers.Update(cust);
        _log.LogInformation("Opening balance set: customer={Cust}, balance={Bal}", cust.Name, balance);
    }

    public IEnumerable<FridayRecoveryItem> GetFridayRecoveryList()
    {
        return _customers.GetFridayRecoveryList();
    }

    public IEnumerable<TopCustomerBalance> GetTopDebtors(int top = 5)
        => _customers.GetTopByBalance(top);

    public IEnumerable<AgingBucket> GetAgingReport(int overdueDays = 30)
        => _customers.GetAgingReport(overdueDays);

    public IEnumerable<LedgerEntry> GetLedger(int customerId, DateTime from, DateTime to)
        => _customers.GetLedger(customerId, from, to);

    public int RecordPayment(int customerId, decimal amount, PaymentMethod method, DateTime? paymentDate = null,
        string? chequeNumber = null, DateTime? chequeDate = null, string? notes = null)
    {
        if (amount <= 0) throw new ArgumentException("Payment amount must be positive", nameof(amount));

        var payment = new CustomerPayment
        {
            CustomerId = customerId,
            Amount = amount,
            PaymentMethodId = (int)method,
            PaymentDate = paymentDate ?? DateTime.UtcNow,
            ChequeNumber = chequeNumber,
            ChequeDate = chequeDate,
            IsChequeCleared = method != PaymentMethod.Cheque,  // cash + bank are auto-cleared
            Notes = notes
        };
        var id = _customers.RecordPayment(payment);
        _log.LogInformation("Payment received: customer={CustId}, amount={Amt}, method={Method}", customerId, amount, method);
        return id;
    }

    private decimal GetCurrentBalance(int customerId)
    {
        var c = _customers.GetWithBalance(customerId);
        return c?.CurrentBalance ?? 0;
    }
}

public class BadDebtResult
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public bool CustomerMarkedInactive { get; set; }
}
