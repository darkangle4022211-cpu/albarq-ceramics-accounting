using System;
using ALBARQ.Core.Interfaces;

namespace ALBARQ.Services;

/// <summary>
/// Phase B13: process-wide singleton that remembers the most recently saved sale.
/// Sole writer: NewSaleViewModel.SaveAsync (after successful Insert).
/// Sole reader: NewSaleViewModel.PrintInvoice (fallback when _lastSavedSaleId==0
/// because the VM was destroyed by DI-transient recycling on navigation).
/// </summary>
public class LastSaleContext : ILastSaleContext
{
    private int _lastSaleId;
    private string _lastBillNumber = "";
    private decimal _lastTotal;
    private DateTime _lastSaleDate = DateTime.MinValue;

    public int LastSaleId => _lastSaleId;
    public string LastBillNumber => _lastBillNumber;
    public decimal LastTotal => _lastTotal;
    public DateTime LastSaleDate => _lastSaleDate;

    public void MarkSaved(int id, string billNumber, decimal total, DateTime saleDate)
    {
        _lastSaleId = id;
        _lastBillNumber = billNumber ?? "";
        _lastTotal = total;
        _lastSaleDate = saleDate;
    }

    public void Clear()
    {
        _lastSaleId = 0;
        _lastBillNumber = "";
        _lastTotal = 0m;
        _lastSaleDate = DateTime.MinValue;
    }
}
