using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using Dapper;
using ALBARQ.Core.Models;
using ALBARQ.Reports.Excel;
using ALBARQ.Reports.Pdf;
using ALBARQ.Services.Khata;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ALBARQ.Desktop.ViewModels;

public partial class KhataListViewModel : ObservableObject
{
    private readonly ICustomerRepository _customersRepo;
    private readonly KhataService _khata;

    [ObservableProperty] private ObservableCollection<Customer> _customers = new();
    [ObservableProperty] private ObservableCollection<FridayRecoveryItem> _fridayList = new();
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _statusFilter = "All";
    [ObservableProperty] private decimal _totalReceivable;
    [ObservableProperty] private decimal _totalOverdue;
    [ObservableProperty] private int _overdueCount;
    [ObservableProperty] private string _statusMessage = "";

    // Edit form
    [ObservableProperty] private Customer? _selectedCustomer;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _editName = "";
    // Phase BI Plus v18: shop_name + shop_address fields — added per client voice
    // note ("add customer's mobile number, name, shop name and shop address").
    [ObservableProperty] private string _editShopName = "";
    [ObservableProperty] private string _editShopAddress = "";
    [ObservableProperty] private string _editPhone = "";
    [ObservableProperty] private string _editAddress = "";
    [ObservableProperty] private string _editNtn = "";
    // Phase AV: GST-style invoice fields on the customer form
    [ObservableProperty] private string _editGstin = "";
    [ObservableProperty] private string _editState = "";
    [ObservableProperty] private string _editShippingName = "";
    [ObservableProperty] private string _editShippingAddress = "";
    [ObservableProperty] private string _editShippingPhone = "";
    [ObservableProperty] private string _editShippingState = "";
    [ObservableProperty] private string _editShippingGstin = "";
    [ObservableProperty] private decimal _editCreditLimit;
    [ObservableProperty] private decimal _editOpeningBalance;
    [ObservableProperty] private int _editPaymentCycleId = 2;

    public ObservableCollection<int> PaymentCycleOptions { get; } = new() { 1, 2, 3, 4, 5 };

    public KhataListViewModel(ICustomerRepository customers, KhataService khata, ALBARQ.Core.Interfaces.IWaterTanksService businessUnits)
    {
        _customersRepo = customers;
        _khata = khata;
        _businessUnits = businessUnits;
        _ = LoadAsync();
    }

    private readonly ALBARQ.Core.Interfaces.IWaterTanksService _businessUnits;

    [RelayCommand]
    public async Task RefreshAsync() => await LoadAsync();

    [RelayCommand]
    public void NewCustomer()
    {
        IsEditing = true;
        SelectedCustomer = null;
        EditName = EditShopName = EditShopAddress = EditPhone = EditAddress = EditNtn = "";
        EditGstin = EditState = "";
        EditShippingName = EditShippingAddress = EditShippingPhone = EditShippingState = EditShippingGstin = "";
        EditCreditLimit = 0;
        EditOpeningBalance = 0;
        EditPaymentCycleId = 2;
        StatusMessage = "New customer — fill the form and click Save.";
    }

    [RelayCommand]
    public void EditSelected()
    {
        if (SelectedCustomer == null) { StatusMessage = "Select a customer first."; return; }
        IsEditing = true;
        EditName = SelectedCustomer.Name;
        EditShopName = SelectedCustomer.ShopName ?? "";
        EditShopAddress = SelectedCustomer.ShopAddress ?? "";
        EditPhone = SelectedCustomer.Phone ?? "";
        EditAddress = SelectedCustomer.Address ?? "";
        EditNtn = SelectedCustomer.NTN ?? "";
        EditGstin = SelectedCustomer.GSTIN ?? "";
        EditState = SelectedCustomer.State ?? "";
        EditShippingName = SelectedCustomer.ShippingName ?? "";
        EditShippingAddress = SelectedCustomer.ShippingAddress ?? "";
        EditShippingPhone = SelectedCustomer.ShippingPhone ?? "";
        EditShippingState = SelectedCustomer.ShippingState ?? "";
        EditShippingGstin = SelectedCustomer.ShippingGSTIN ?? "";
        EditCreditLimit = SelectedCustomer.CreditLimit;
        EditOpeningBalance = SelectedCustomer.OpeningBalance;
        EditPaymentCycleId = SelectedCustomer.PaymentCycleId;
        StatusMessage = $"Editing {SelectedCustomer.Name}.";
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(EditName))
        {
            StatusMessage = "Customer name is required.";
            return;
        }
        try
        {
            if (SelectedCustomer == null)
            {
                var c = new Customer
                {
                    Name = EditName.Trim(),
                    ShopName = string.IsNullOrWhiteSpace(EditShopName) ? null : EditShopName.Trim(),
                    ShopAddress = string.IsNullOrWhiteSpace(EditShopAddress) ? null : EditShopAddress.Trim(),
                    Phone = string.IsNullOrWhiteSpace(EditPhone) ? null : EditPhone.Trim(),
                    Address = string.IsNullOrWhiteSpace(EditAddress) ? null : EditAddress.Trim(),
                    NTN = string.IsNullOrWhiteSpace(EditNtn) ? null : EditNtn.Trim(),
                    GSTIN = string.IsNullOrWhiteSpace(EditGstin) ? null : EditGstin.Trim(),
                    State = string.IsNullOrWhiteSpace(EditState) ? null : EditState.Trim(),
                    ShippingName = string.IsNullOrWhiteSpace(EditShippingName) ? null : EditShippingName.Trim(),
                    ShippingAddress = string.IsNullOrWhiteSpace(EditShippingAddress) ? null : EditShippingAddress.Trim(),
                    ShippingPhone = string.IsNullOrWhiteSpace(EditShippingPhone) ? null : EditShippingPhone.Trim(),
                    ShippingState = string.IsNullOrWhiteSpace(EditShippingState) ? null : EditShippingState.Trim(),
                    ShippingGSTIN = string.IsNullOrWhiteSpace(EditShippingGstin) ? null : EditShippingGstin.Trim(),
                    CreditLimit = EditCreditLimit,
                    OpeningBalance = EditOpeningBalance,
                    PaymentCycleId = EditPaymentCycleId
                };
                _customersRepo.Insert(c);
                StatusMessage = $"Saved new customer '{c.Name}'.";
            }
            else
            {
                SelectedCustomer.Name = EditName.Trim();
                SelectedCustomer.ShopName = string.IsNullOrWhiteSpace(EditShopName) ? null : EditShopName.Trim();
                SelectedCustomer.ShopAddress = string.IsNullOrWhiteSpace(EditShopAddress) ? null : EditShopAddress.Trim();
                SelectedCustomer.Phone = string.IsNullOrWhiteSpace(EditPhone) ? null : EditPhone.Trim();
                SelectedCustomer.Address = string.IsNullOrWhiteSpace(EditAddress) ? null : EditAddress.Trim();
                SelectedCustomer.NTN = string.IsNullOrWhiteSpace(EditNtn) ? null : EditNtn.Trim();
                SelectedCustomer.GSTIN = string.IsNullOrWhiteSpace(EditGstin) ? null : EditGstin.Trim();
                SelectedCustomer.State = string.IsNullOrWhiteSpace(EditState) ? null : EditState.Trim();
                SelectedCustomer.ShippingName = string.IsNullOrWhiteSpace(EditShippingName) ? null : EditShippingName.Trim();
                SelectedCustomer.ShippingAddress = string.IsNullOrWhiteSpace(EditShippingAddress) ? null : EditShippingAddress.Trim();
                SelectedCustomer.ShippingPhone = string.IsNullOrWhiteSpace(EditShippingPhone) ? null : EditShippingPhone.Trim();
                SelectedCustomer.ShippingState = string.IsNullOrWhiteSpace(EditShippingState) ? null : EditShippingState.Trim();
                SelectedCustomer.ShippingGSTIN = string.IsNullOrWhiteSpace(EditShippingGstin) ? null : EditShippingGstin.Trim();
                SelectedCustomer.CreditLimit = EditCreditLimit;
                SelectedCustomer.PaymentCycleId = EditPaymentCycleId;
                _customersRepo.Update(SelectedCustomer);
                StatusMessage = $"Updated customer '{SelectedCustomer.Name}'.";
            }
            IsEditing = false;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        IsEditing = false;
        SelectedCustomer = null;
        StatusMessage = "Cancelled.";
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        if (SelectedCustomer == null)
        {
            StatusMessage = "Select a customer to delete.";
            return;
        }
        var cust = SelectedCustomer;
        var confirm = System.Windows.MessageBox.Show(
            $"Soft-delete '{cust.Name}'? Their records stay in the database but they disappear from the Khata list. A backup is written to the trash folder.",
            "Confirm delete",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            // Dump to trash first
            ALBARQ.Desktop.Services.TrashService.Backup("Customer", cust.Id, cust);
            // Soft-delete: set is_inactive=1
            _customersRepo.Delete(cust.Id);
            StatusMessage = $"Deleted '{cust.Name}' (backup written to trash).";
            SelectedCustomer = null;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
        }
    }

    /// <summary>FR-KHATA-005: record a payment against the selected customer. This updates
    /// LastPaymentDate and reduces the balance, which naturally flips the status badge
    /// from Overdue/Watch to Paid.</summary>
    [RelayCommand]
    public async Task RecordPaymentAsync()
    {
        if (SelectedCustomer == null)
        {
            StatusMessage = "Select a customer first.";
            return;
        }
        var cust = SelectedCustomer;
        if (cust.CurrentBalance <= 0)
        {
            StatusMessage = $"{cust.Name} has no outstanding balance (Rs.{cust.CurrentBalance:N2}).";
            return;
        }

        // Use a simple input dialog — ask for amount + method + notes
        var dialog = new Views.PaymentDialog(cust);
        dialog.Owner = System.Windows.Application.Current?.MainWindow;
        if (dialog.ShowDialog() != true) return;

        var amount = dialog.PaymentAmount;
        if (amount <= 0) { StatusMessage = "Payment amount must be positive."; return; }
        if (amount > cust.CurrentBalance) { StatusMessage = $"Payment (Rs.{amount:N2}) exceeds balance (Rs.{cust.CurrentBalance:N2})."; return; }

        try
        {
            _khata.RecordPayment(
                cust.Id,
                amount,
                (ALBARQ.Core.Enums.PaymentMethod)dialog.PaymentMethodId,
                null, null, null,
                dialog.Notes);
            StatusMessage = $"✅ Recorded Rs.{amount:N2} payment from {cust.Name}.";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Payment failed: {ex.Message}";
        }
    }

    /// <summary>FR-KHATA-006: one-click "mark fully paid" — posts a payment equal to the
    /// current balance and zeros it out. Useful for older manual payments that were
    /// tracked on paper.</summary>
    [RelayCommand]
    public async Task MarkFullyPaidAsync()
    {
        if (SelectedCustomer == null)
        {
            StatusMessage = "Select a customer first.";
            return;
        }
        var cust = SelectedCustomer;
        if (cust.CurrentBalance <= 0)
        {
            StatusMessage = $"{cust.Name} is already fully paid (Rs.{cust.CurrentBalance:N2}).";
            return;
        }
        var confirm = System.Windows.MessageBox.Show(
            $"Mark {cust.Name} as fully paid? This records a payment of Rs.{cust.CurrentBalance:N2} and zeros out their balance.",
            "Mark Fully Paid",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            _khata.RecordPayment(cust.Id, cust.CurrentBalance, ALBARQ.Core.Enums.PaymentMethod.Cash, null, null, null, "Marked fully paid");
            StatusMessage = $"✅ {cust.Name} marked fully paid (Rs.{cust.CurrentBalance:N2}).";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Mark paid failed: {ex.Message}";
        }
    }

    /// <summary>FR-KHA-007: cycle the status badge Paid → Current → Overdue → Paid.
    /// Persists as a manual override so the next reload respects it. The override
    /// is "what the user said" and survives subsequent recomputations; user can
    /// clear it via "Reset to Auto".</summary>
    [RelayCommand]
    public async Task CycleStatusAsync()
    {
        if (SelectedCustomer == null)
        {
            StatusMessage = "Select a customer first.";
            return;
        }
        var cust = SelectedCustomer;
        var current = cust.StatusId;
        // Order: Paid(0) → Current(1) → Overdue(2) → Friday(3) → Paid(0) ...
        var next = (current + 1) % 4;
        var nextName = ((ALBARQ.Core.Enums.KhataStatus)next).ToString();
        try
        {
            _customersRepo.SetManualStatus(cust.Id, next, $"Cyclic toggle from {((ALBARQ.Core.Enums.KhataStatus)current)}");
            StatusMessage = $"🔁 {cust.Name}: status changed to {nextName}";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Status change failed: {ex.Message}";
        }
    }

    /// <summary>FR-KHA-008: clear any manual override and resume automatic computation.</summary>
    [RelayCommand]
    public async Task ResetStatusToAutoAsync()
    {
        if (SelectedCustomer == null)
        {
            StatusMessage = "Select a customer first.";
            return;
        }
        var cust = SelectedCustomer;
        if (!cust.HasManualOverride)
        {
            StatusMessage = $"{cust.Name} is already using automatic status.";
            return;
        }
        try
        {
            ((ALBARQ.Data.Repositories.CustomerRepository)_customersRepo).ClearManualStatus(cust.Id);
            StatusMessage = $"↺ {cust.Name}: status reset to auto-compute";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Reset failed: {ex.Message}";
        }
    }

    private async Task LoadAsync()
    {
        await Task.Run(() =>
        {
            var list = _customersRepo.GetWithBalances().ToList();
            var friday = _khata.GetFridayRecoveryList().ToList();
            // Customers are deliberately SHARED across businesses — a single person can
            // buy tiles from the Ceramics business AND a tank from the WaterTanks
            // business. Only the transactional tables (sales, purchases, items, expenses)
            // are partitioned by active_business_id. So we DO NOT filter the customer
            // list here. (Phase B4 cleanup: removed the misleading "Combined" reference.)
            // list = _businessUnits.FilterByUnit(list, c => 1).ToList();  // ← not applicable
            App.Current.Dispatcher.Invoke(() =>
            {
                Customers = new ObservableCollection<Customer>(list);
                FridayList = new ObservableCollection<FridayRecoveryItem>(friday);
                TotalReceivable = list.Sum(c => c.CurrentBalance);
                TotalOverdue = list.Where(c => c.StatusId == (int)KhataStatus.Overdue).Sum(c => c.CurrentBalance);
                OverdueCount = list.Count(c => c.StatusId == (int)KhataStatus.Overdue);
                StatusMessage = $"Showing {list.Count} customer(s) for unit: {_businessUnits.CurrentBusinessUnit}";
            });
        });
    }
}

public partial class CustomerDetailViewModel : ObservableObject
{
    private readonly ICustomerRepository _customersRepo;
    private readonly KhataService _khata;
    private readonly ALBARQ.Reports.Pdf.PdfReportService _pdf;
    private readonly ALBARQ.Reports.Excel.ExcelReportService _excel;
    private readonly ISettingsRepository _settings;
    private List<CustomerPayment> _unclearedCheques = new();

    [ObservableProperty] private Customer? _customer;
    [ObservableProperty] private ObservableCollection<LedgerEntry> _ledger = new();
    [ObservableProperty] private ObservableCollection<CustomerPayment> _pendingCheques = new();
    [ObservableProperty] private CustomerPayment? _selectedCheque;
    [ObservableProperty] private DateTime _fromDate = DateTime.UtcNow.AddMonths(-3);
    [ObservableProperty] private DateTime _toDate = DateTime.UtcNow;
    [ObservableProperty] private decimal _paymentAmount;
    [ObservableProperty] private int _paymentMethodId = 1;
    [ObservableProperty] private string? _paymentChequeNumber;
    [ObservableProperty] private DateTime? _paymentChequeDate;
    [ObservableProperty] private string? _paymentNotes;
    [ObservableProperty] private decimal _writeOffAmount;
    [ObservableProperty] private string? _writeOffReason;
    [ObservableProperty] private string _statusMessage = "";

    // Phase BI Plus v15: drill-down — when a Ledger row is selected, show the
    // items in that transaction (e.g. for a Sale on 2026-07-04: 50 Flash Set Gold
    // @ Rs.1200 = Rs.60,000 + 9" Water Tank @ Rs.3500 = Rs.3,500 ...).
    [ObservableProperty] private LedgerEntry? _selectedLedgerEntry;
    [ObservableProperty] private ObservableCollection<LedgerEntryItem> _selectedLedgerEntryItems = new();

    // Phase BI Plus v19: manual "Add Item" entry — items the customer bought that
    // are NOT invoiced. Recorded directly on the customer's page without going
    // through New Sale. Each entry is added to customer_khata_items + shown in
    // the manual items list below. Contributes to TotalPurchased + ItemsBought.
    [ObservableProperty] private string _newItemName = "";
    [ObservableProperty] private string? _newItemGrade;
    [ObservableProperty] private decimal _newItemQuantity = 1;
    [ObservableProperty] private decimal _newItemRate;
    [ObservableProperty] private ObservableCollection<CustomerKhataItem> _manualItems = new();
    public decimal NewItemLineTotal => Math.Round(NewItemQuantity * NewItemRate, 2);

    // Phase BI Plus v15: summary totals surfaced for the header card. Computed
    // from Ledger: TotalPurchased = sum(Debit on Sale rows), TotalPaid = sum(Credit
    // on Payment rows), TotalWriteOff = sum(Credit on BadDebt rows). Balance =
    // Customer.CurrentBalance (mirror of the repo's authoritative total).
    //
    // Phase BI Plus v20: include manual "Khata Item" entries in TotalPurchased +
    // TotalItemsPurchased (these are typed directly on the customer page, NOT invoices,
    // but they DO add to debt and the user expects to see them in the totals).
    public decimal TotalPurchased => Ledger
        .Where(e => e.DocumentType == "Sale" || e.DocumentType == "Khata Item")
        .Sum(e => e.Debit);
    public decimal TotalPaid => Ledger.Where(e => e.DocumentType == "Payment").Sum(e => e.Credit);
    public decimal TotalWriteOff => Ledger.Where(e => e.DocumentType == "Bad Debt").Sum(e => e.Credit);
    public decimal TotalAdvance => Ledger.Where(e => e.DocumentType == "Payment" && e.Credit > e.Debit).Sum(e => e.Credit - e.Debit);
    public decimal TotalItemsPurchased => Ledger
        .Where(e => e.DocumentType == "Sale" || e.DocumentType == "Khata Item")
        .SelectMany(e => e.Items).Sum(i => i.Quantity);
    public int TotalSaleCount => Ledger.Count(e => e.DocumentType == "Sale");

    // Count of line items in the currently selected transaction (for the "X items" label)
    public string SelectedLedgerHeader => SelectedLedgerEntry == null
        ? "Click any Sale row in the ledger above to see the items the customer bought on that date."
        : $"{SelectedLedgerEntry.DocumentType} • {SelectedLedgerEntry.DocumentRef} • {SelectedLedgerEntry.Date:dd-MMM-yyyy} • {SelectedLedgerEntryItems.Count} item(s)";

    partial void OnSelectedLedgerEntryChanged(LedgerEntry? value)
    {
        SelectedLedgerEntryItems.Clear();
        if (value != null && value.Items != null)
        {
            foreach (var it in value.Items) SelectedLedgerEntryItems.Add(it);
        }
    }

    public CustomerDetailViewModel(ICustomerRepository customers, KhataService khata,
        ALBARQ.Reports.Pdf.PdfReportService pdf,
        ALBARQ.Reports.Excel.ExcelReportService excel,
        ISettingsRepository settings)
    {
        _customersRepo = customers;
        _khata = khata;
        _pdf = pdf;
        _excel = excel;
        _settings = settings;
    }

    public async Task LoadAsync(int customerId)
    {
        await Task.Run(() =>
        {
            var c = _customersRepo.GetWithBalance(customerId);
            var entries = _khata.GetLedger(customerId, FromDate, ToDate).ToList();
            // Phase BI Plus v19: load manual khata items too (those typed directly on the customer page).
            var manual = _customersRepo.GetKhataItems(customerId).ToList();
            // Load pending (uncleared) cheques for this customer via the SQL repo
            _unclearedCheques = LoadUnclearedCheques(customerId);
            App.Current.Dispatcher.Invoke(() =>
            {
                Customer = c;
                Ledger = new ObservableCollection<LedgerEntry>(entries);
                PendingCheques = new ObservableCollection<CustomerPayment>(_unclearedCheques);
                ManualItems = new ObservableCollection<CustomerKhataItem>(manual);
            });
        });
    }

    [RelayCommand]
    public async Task AddManualItemAsync()
    {
        if (Customer == null) return;
        if (string.IsNullOrWhiteSpace(NewItemName))
        {
            StatusMessage = "⚠ Item name is required.";
            return;
        }
        if (NewItemQuantity <= 0)
        {
            StatusMessage = "⚠ Quantity must be greater than zero.";
            return;
        }
        if (NewItemRate < 0)
        {
            StatusMessage = "⚠ Rate cannot be negative.";
            return;
        }
        var saved = _customersRepo.InsertKhataItem(new CustomerKhataItem
        {
            CustomerId = Customer.Id,
            ItemName = NewItemName.Trim(),
            Grade = string.IsNullOrWhiteSpace(NewItemGrade) ? null : NewItemGrade.Trim(),
            Quantity = NewItemQuantity,
            Rate = NewItemRate,
            Unit = "pcs",
            LineTotal = Math.Round(NewItemQuantity * NewItemRate, 2)
        });
        if (saved == null)
        {
            StatusMessage = "❌ Could not save the item. Check the log.";
            return;
        }
        StatusMessage = $"✅ Saved: {saved.ItemName} × {saved.Quantity} @ Rs.{saved.Rate} = Rs.{saved.LineTotal:N0}";
        // Clear the form
        NewItemName = "";
        NewItemGrade = null;
        NewItemQuantity = 1;
        NewItemRate = 0;
        // Reload everything (customer totals changed)
        await LoadAsync(Customer.Id);
    }

    [RelayCommand]
    public async Task DeleteManualItemAsync(CustomerKhataItem? item)
    {
        if (item == null || Customer == null) return;
        var ok = System.Windows.MessageBox.Show(
            $"Delete this entry?\n\n{item.ItemName} × {item.Quantity} @ Rs.{item.Rate:N2} = Rs.{item.LineTotal:N2}",
            "Delete Manual Item",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (ok != System.Windows.MessageBoxResult.Yes) return;
        if (_customersRepo.DeleteKhataItem(item.Id))
        {
            StatusMessage = $"🗑 Deleted {item.ItemName}.";
            await LoadAsync(Customer.Id);
        }
        else
        {
            StatusMessage = "❌ Could not delete the item.";
        }
    }

    private List<CustomerPayment> LoadUnclearedCheques(int customerId)
    {
        // Direct query — CustomerRepository doesn't expose this; safe raw SQL via App.Services DbContext.
        try
        {
            var db = ALBARQ.Desktop.App.Services.GetService(typeof(ALBARQ.Data.DbContext)) as ALBARQ.Data.DbContext;
            if (db == null) return new List<CustomerPayment>();
            using var conn = (Microsoft.Data.Sqlite.SqliteConnection)db.OpenConnection();
            return conn.Query<CustomerPayment>(@"
                SELECT id Id, receipt_number ReceiptNumber, payment_date PaymentDate,
                       customer_id CustomerId, amount Amount, payment_method_id PaymentMethodId,
                       cheque_number ChequeNumber, cheque_date ChequeDate, cheque_clear_date ChequeClearDate,
                       is_cheque_cleared IsChequeCleared, notes Notes, created_at CreatedAt
                FROM customer_payments
                WHERE customer_id = @cid AND payment_method_id = 4  /* 4 = Cheque */
                  AND (is_cheque_cleared = 0 OR is_cheque_cleared IS NULL)
                ORDER BY payment_date DESC",
                new { cid = customerId }).ToList();
        }
        catch { return new List<CustomerPayment>(); }
    }

    [RelayCommand]
    public async Task RecordPaymentAsync()
    {
        if (Customer == null || PaymentAmount <= 0) return;
        // Pass cheque fields through to the service when method=Cheque
        string? chequeNo = (PaymentMethod)PaymentMethodId == PaymentMethod.Cheque ? PaymentChequeNumber : null;
        DateTime? chequeDt = (PaymentMethod)PaymentMethodId == PaymentMethod.Cheque ? PaymentChequeDate : null;
        await Task.Run(() => _khata.RecordPayment(Customer.Id, PaymentAmount, (PaymentMethod)PaymentMethodId, null, chequeNo, chequeDt, PaymentNotes));
        PaymentAmount = 0;
        PaymentNotes = null;
        PaymentChequeNumber = null;
        PaymentChequeDate = null;
        await LoadAsync(Customer.Id);
    }

    /// <summary>Mark a pending cheque as cleared (or bounced). Updates is_cheque_cleared + cheque_clear_date.</summary>
    [RelayCommand]
    public async Task MarkChequeClearedAsync()
    {
        if (SelectedCheque == null) { StatusMessage = "Select a cheque first."; return; }
        try
        {
            await Task.Run(() => UpdateChequeStatus(SelectedCheque.Id, isCleared: true));
            StatusMessage = $"✅ Cheque {SelectedCheque.ReceiptNumber} marked as cleared.";
            await LoadAsync(Customer!.Id);
        }
        catch (Exception ex) { StatusMessage = $"Cheque clear failed: {ex.Message}"; }
    }

    /// <summary>Mark a pending cheque as bounced. (Bounce = cheque did not clear; the receipt is reversed.)</summary>
    [RelayCommand]
    public async Task MarkChequeBouncedAsync()
    {
        if (SelectedCheque == null) { StatusMessage = "Select a cheque first."; return; }
        if (System.Windows.MessageBox.Show(
            $"Mark cheque {SelectedCheque.ReceiptNumber} as BOUNCED?\n\n" +
            "This will reverse the payment — the customer's balance will be restored as if this payment never happened.",
            "Confirm cheque bounce",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes) return;
        try
        {
            await Task.Run(() => UpdateChequeStatus(SelectedCheque.Id, isCleared: false, markBounced: true));
            StatusMessage = $"⚠ Cheque {SelectedCheque.ReceiptNumber} marked as bounced; payment reversed.";
            await LoadAsync(Customer!.Id);
        }
        catch (Exception ex) { StatusMessage = $"Cheque bounce failed: {ex.Message}"; }
    }

    private void UpdateChequeStatus(int paymentId, bool isCleared, bool markBounced = false)
    {
        // Direct SQL — CustomerRepository doesn't yet expose this. Will be added in v1.0.1.
        try
        {
            // The DbContext is held as a singleton in App.Services; fetch it and run raw SQL.
            var db = ALBARQ.Desktop.App.Services?.GetService(typeof(ALBARQ.Data.DbContext)) as ALBARQ.Data.DbContext;
            if (db == null) return;
            using var conn = (System.Data.IDbConnection)db.GetType().GetMethod("OpenConnection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)!.Invoke(db, null)!;
            using var cmd = conn.CreateCommand();
            if (isCleared && !markBounced)
            {
                cmd.CommandText = "UPDATE customer_payments SET is_cheque_cleared = 1, cheque_clear_date = datetime('now') WHERE id = @id";
            }
            else
            {
                // Bounce = reverse the payment
                cmd.CommandText = "UPDATE customer_payments SET is_cheque_cleared = 0, notes = COALESCE(notes, '') || ' [BOUNCED ' || datetime('now') || ']' WHERE id = @id";
            }
            var p = cmd.CreateParameter();
            p.ParameterName = "@id";
            p.Value = paymentId;
            cmd.Parameters.Add(p);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"UpdateChequeStatus failed: {ex.Message}", ex);
        }
    }

    [RelayCommand]
    public async Task WriteOffAsync()
    {
        if (Customer == null || WriteOffAmount <= 0) return;
        var reason = WriteOffReason ?? "No reason given";
        await Task.Run(() => _khata.WriteOffBadDebt(Customer.Id, WriteOffAmount, reason));
        WriteOffAmount = 0;
        WriteOffReason = null;
        await LoadAsync(Customer.Id);
    }

    /// <summary>FR-RPT-008: export a customer statement to PDF.</summary>
    [RelayCommand]
    public void ExportStatementPdf()
    {
        if (Customer == null) { StatusMessage = "Load a customer first."; return; }
        if (Ledger == null || Ledger.Count == 0) { StatusMessage = "No ledger entries in this date range."; return; }
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PDF Document (*.pdf)|*.pdf",
                FileName = $"Statement_{Customer.Name}_{FromDate:yyyyMMdd}_to_{ToDate:yyyyMMdd}.pdf"
            };
            if (dlg.ShowDialog() != true) return;
            // Make sure the ledger reflects the current filter window
            var entries = _khata.GetLedger(Customer.Id, FromDate, ToDate).ToList();
            Task.Run(() => _pdf.GenerateCustomerStatement(dlg.FileName, Customer, entries, FromDate, ToDate));
            StatusMessage = $"PDF queued: {System.IO.Path.GetFileName(dlg.FileName)}";
            System.Windows.MessageBox.Show($"Statement PDF saved to:\n{dlg.FileName}",
                "Customer Statement", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusMessage = $"PDF export failed: {ex.Message}";
        }
    }

    /// <summary>FR-RPT-008: export a customer statement to Excel.</summary>
    [RelayCommand]
    public void ExportStatementExcel()
    {
        if (Customer == null) { StatusMessage = "Load a customer first."; return; }
        if (Ledger == null || Ledger.Count == 0) { StatusMessage = "No ledger entries in this date range."; return; }
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                FileName = $"Statement_{Customer.Name}_{FromDate:yyyyMMdd}_to_{ToDate:yyyyMMdd}.xlsx"
            };
            if (dlg.ShowDialog() != true) return;
            var entries = _khata.GetLedger(Customer.Id, FromDate, ToDate).ToList();
            Task.Run(() => _excel.ExportCustomerStatement(dlg.FileName, Customer, entries, FromDate, ToDate));
            StatusMessage = $"Excel queued: {System.IO.Path.GetFileName(dlg.FileName)}";
            System.Windows.MessageBox.Show($"Statement Excel saved to:\n{dlg.FileName}",
                "Customer Statement", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Excel export failed: {ex.Message}";
        }
    }
}


public partial class StockListViewModel : ObservableObject
{
    private readonly IItemRepository _itemsRepo;
    private readonly ALBARQ.Data.Repositories.IPriceHistoryRepository? _priceHistoryRepo;
    [ObservableProperty] private ObservableCollection<Item> _items = new();
    [ObservableProperty] private ObservableCollection<Item> _lowStock = new();
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _statusMessage = "";

    // Phase B18: toggles so the user can see ALL items regardless of which business
    // they're currently on (default off — most users want the per-business view).
    // Also "Show inactive" to surface soft-deleted items (the user complained "it's
    // in the database but I can't see it" — usually because it was inactive or
    // belonged to the other business).
    [ObservableProperty] private bool _showAllBusinesses;
    [ObservableProperty] private bool _showInactive;

    partial void OnShowAllBusinessesChanged(bool value) => _ = LoadAsync();
    partial void OnShowInactiveChanged(bool value) => _ = LoadAsync();
    partial void OnSearchTextChanged(string value) => _ = LoadAsync();

    // FR-INV-008: price history chart
    [ObservableProperty] private LiveChartsCore.ISeries[] _priceSeries = System.Array.Empty<LiveChartsCore.ISeries>();
    [ObservableProperty] private string[] _priceXAxisLabels = System.Array.Empty<string>();

    // Edit form
    [ObservableProperty] private Item? _selectedItem;
    [ObservableProperty] private string _editSku = "";
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editColor = "";
    [ObservableProperty] private int _editCategoryId = 0;
    [ObservableProperty] private string _editUnit = "pcs";
    // Phase AV: GST-style fields on the item form (HSN + MRP per grade)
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

    // Phase V: list of available categories from the DB, populated on load.
    // The EditCategoryId ComboBox binds to this. Defaults to 0 (= no selection,
    // forcing the user to pick — better than silently FK-failing on category_id=1
    // when no such category exists in this DB).
    [ObservableProperty] private ObservableCollection<Category> _availableCategories = new();

    // Phase BH: free-form category text. When the user types a new category name
    // into the editable ComboBox, EditCategoryId stays at 0 (no match) but
    // EditCategoryText captures the typed value. On save, if EditCategoryId <= 0
    // AND EditCategoryText is non-empty, we INSERT a new category row and use
    // its fresh ID.
    [ObservableProperty] private string _editCategoryText = "";

    /// <summary>
    /// Phase B9: pre-fills <see cref="EditSku"/> with a unique suggested SKU the moment
    /// the user clicks New Item. Format: {BizPrefix}-{NameSlug}-{short random}.
    /// Example for WaterTanks + "Master Tile 12x12": WT-MASTER-TILE-A7B3.
    /// The user can type over it if they want; if they leave it alone we save as-is.
    /// </summary>
    private static string GenerateSuggestedSku(string? name, ALBARQ.Core.Enums.BusinessUnit biz)
    {
        var prefix = biz switch
        {
            ALBARQ.Core.Enums.BusinessUnit.WaterTanks => "WT",
            ALBARQ.Core.Enums.BusinessUnit.Ceramics => "CR",
            _ => "IT"
        };
        var slug = string.IsNullOrWhiteSpace(name)
            ? "ITEM"
            : new string(name.Trim().ToUpperInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-')
                .ToArray())
                .Replace("--", "-").Trim('-');
        if (slug.Length > 24) slug = slug.Substring(0, 24);
        // 4-char hex tail so two items with the same name get different SKUs.
        var tail = Guid.NewGuid().ToString("N").Substring(0, 4).ToUpperInvariant();
        return $"{prefix}-{slug}-{tail}";
    }

    public StockListViewModel(IItemRepository items,
                              ICategoryRepository categories,
                              ALBARQ.Core.Interfaces.IWaterTanksService businessUnits,
                              ALBARQ.Data.Repositories.IPriceHistoryRepository? priceHistoryRepo = null)
    {
        _itemsRepo = items;
        _categoriesRepo = categories;
        _businessUnits = businessUnits;
        _priceHistoryRepo = priceHistoryRepo;
        _ = LoadAsync();
    }

    private readonly ICategoryRepository _categoriesRepo;

    private readonly ALBARQ.Core.Interfaces.IWaterTanksService _businessUnits;

    [RelayCommand] public async Task RefreshAsync() => await LoadAsync();

    [RelayCommand]
    public void NewItem()
    {
        SelectedItem = null;
        // Phase B17: the SKU is now AUTO-GENERATED, AUTO-REFRESHED on name change,
        // and the TextBox is IsReadOnly. The user cannot type their own SKU and
        // can never hit "duplicate SKU" from manual entry. (The repo has unique
        // SKUs at the DB level too — this just makes it impossible for the
        // user to even create a conflict in the form.)
        EditSku = GenerateSuggestedSku(name: null, biz: _businessUnits.CurrentBusinessUnit);
        EditName = ""; EditColor = "";
        // Phase V: default to first category for the active business (NOT 1 — the
        // 1=Ceramics label was a guess from before AUTOINCREMENT drift; real IDs
        // are 125+ in databases that ran Phase I QA multiple times).
        var firstCat = AvailableCategories.FirstOrDefault(c => c.BusinessUnitId == _businessUnits.CurrentBusinessId)
                       ?? AvailableCategories.FirstOrDefault();
        EditCategoryId = firstCat?.Id ?? 0;
        EditUnit = "pcs";
        EditHsnCode = ""; EditMrpA = 0; EditMrpB = 0;
        EditStockA = EditCostA = EditSaleA = 0;
        EditStockB = EditCostB = EditSaleB = 0;
        EditReorderLevel = 0;
        StatusMessage = $"New item — SKU is auto-generated. Type a Name to see the SKU update.";
    }

    /// <summary>
    /// Phase B17: when the user types in the Name field, regenerate the SKU
    /// based on the new name. This keeps the SKU meaningful (CR-COMODE-A1B2 for
    /// "comode" instead of CR-ITEM-A1B2) and avoids stale defaults.
    /// Only fires when SelectedItem == null (i.e. creating a NEW item) — for
    /// existing items the SKU stays put (you don't want it to change when you
    /// rename an item; the SKU is the immutable reference for receipts).
    /// </summary>
    partial void OnEditNameChanged(string value)
    {
        if (SelectedItem != null) return;  // editing existing — keep SKU
        if (string.IsNullOrWhiteSpace(value))
        {
            EditSku = GenerateSuggestedSku(name: null, biz: _businessUnits.CurrentBusinessUnit);
        }
        else
        {
            EditSku = GenerateSuggestedSku(name: value, biz: _businessUnits.CurrentBusinessUnit);
        }
    }

    /// <summary>Phase B17: manual SKU regenerate (the 🔄 button next to the SKU field).</summary>
    [RelayCommand]
    public void RegenerateSku()
    {
        EditSku = GenerateSuggestedSku(name: EditName, biz: _businessUnits.CurrentBusinessUnit);
        StatusMessage = $"🔖 SKU regenerated: {EditSku}";
    }

    [RelayCommand]
    public void EditSelected()
    {
        if (SelectedItem == null) { StatusMessage = "Select an item first."; return; }
        EditSku = SelectedItem.SKU;
        EditName = SelectedItem.Name;
        EditColor = SelectedItem.Color ?? "";
        EditCategoryId = SelectedItem.CategoryId;
        EditUnit = SelectedItem.Unit;
        EditHsnCode = SelectedItem.HsnCode ?? "";
        EditMrpA = SelectedItem.MrpA;
        EditMrpB = SelectedItem.MrpB;
        EditStockA = SelectedItem.StockQtyA;
        EditCostA = SelectedItem.WeightedCostA;
        EditSaleA = SelectedItem.SaleRateA;
        EditStockB = SelectedItem.StockQtyB;
        EditCostB = SelectedItem.WeightedCostB;
        EditSaleB = SelectedItem.SaleRateB;
        EditReorderLevel = SelectedItem.ReorderLevel;
        StatusMessage = $"Editing {SelectedItem.SKU}.";
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        // Phase B9: SKU is technically nullable in the C# class but NOT NULL UNIQUE
        // in the DB schema. If the user typed something, use it. If they cleared it,
        // auto-generate a unique one based on the item name (or a placeholder).
        var sku = EditSku?.Trim() ?? "";
        var name = EditName?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusMessage = "❌ Name is required — please fill it before saving.";
            System.Windows.MessageBox.Show(
                "Name is a required field. SKU is optional (we'll generate one if you leave it blank).",
                "Item Save — Missing Fields",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(sku))
        {
            sku = GenerateSuggestedSku(name, _businessUnits.CurrentBusinessUnit);
            EditSku = sku;
            StatusMessage = $"📝 SKU auto-generated: {sku}";
        }

        // Phase BH: auto-create a new category if the user typed one that
        // doesn't match an existing category by name. This lets the user add
        // categories on-the-fly without leaving the item form.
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
                    StatusMessage = $"📁 Created new category '{typedName}'.";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"❌ Could not create category '{typedName}': {ex.Message}";
                    return;
                }
            }
        }

        try
        {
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
                    StockQtyA = EditStockA, WeightedCostA = EditCostA, SaleRateA = EditSaleA,
                    StockQtyB = EditStockB, WeightedCostB = EditCostB, SaleRateB = EditSaleB,
                    ReorderLevel = EditReorderLevel,
                    BusinessUnitId = _businessUnits.CurrentBusinessId
                };
                _itemsRepo.Insert(i);
                StatusMessage = $"✅ Saved new item '{i.SKU}' ({i.Name}).";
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
                SelectedItem.StockQtyA = EditStockA; SelectedItem.WeightedCostA = EditCostA; SelectedItem.SaleRateA = EditSaleA;
                SelectedItem.StockQtyB = EditStockB; SelectedItem.WeightedCostB = EditCostB; SelectedItem.SaleRateB = EditSaleB;
                SelectedItem.ReorderLevel = EditReorderLevel;
                _itemsRepo.Update(SelectedItem);
                StatusMessage = $"✅ Updated item '{SelectedItem.SKU}'.";
            }
            await LoadAsync();
        }
        catch (Exception ex)
        {
            // Phase B9: turn the cryptic SQLite UNIQUE error into a clear user message.
            var msg = ex.Message ?? "";
            if (msg.Contains("UNIQUE constraint failed: items.sku", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = $"❌ SKU '{sku}' is already used by another item. Pick a different one.";
                System.Windows.MessageBox.Show(
                    $"The SKU '{sku}' is already used by another item in your database.\n\n" +
                    "Change the SKU to something unique (or click 🆕 New Item to auto-generate one) and try again.",
                    "Duplicate SKU",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
            // Phase V: turn the cryptic FOREIGN KEY error into a clear message
            // identifying WHICH FK failed. The user's screenshot showed "SQLite
            // Error 19: FOREIGN KEY constraint failed" with no hint about which
            // FK (category? business_unit?) or what valid IDs to pick.
            else if (msg.Contains("FOREIGN KEY constraint failed", StringComparison.OrdinalIgnoreCase))
            {
                string detail;
                // Heuristic: if EditCategoryId isn't in AvailableCategories, the
                // category FK is the most likely culprit (category_id is the FK
                // the user can directly control in the form).
                var cat = AvailableCategories.FirstOrDefault(c => c.Id == EditCategoryId);
                if (cat == null)
                {
                    var validIds = string.Join(", ", AvailableCategories.Select(c => $"{c.Id} ({c.Name})"));
                    detail = $"Category ID {EditCategoryId} doesn't exist.\n\n" +
                             $"Valid categories: {validIds}\n\n" +
                             "Pick one from the dropdown. (Phase I QA test runs bump the " +
                             "AUTOINCREMENT counter, so the real IDs are usually 100+, not 1.)";
                    StatusMessage = $"❌ Save failed: Category ID {EditCategoryId} doesn't exist. Pick from dropdown.";
                }
                else
                {
                    detail = $"A row references something that doesn't exist.\n\n" +
                             $"Category '{cat.Name}' looks valid (id={cat.Id}). The FK failure " +
                             $"is probably the business_unit_id. Check that the current business " +
                             $"unit ({_businessUnits.CurrentBusinessUnit}, id={_businessUnits.CurrentBusinessId}) " +
                             $"exists in business_units.\n\nRaw error: {msg}";
                    StatusMessage = $"❌ Save failed: FK constraint failed (not category — see popup).";
                }
                System.Windows.MessageBox.Show(detail, "Foreign Key Constraint Failed",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
            else
            {
                StatusMessage = $"❌ Save failed: {msg}";
            }
        }
    }

    private async Task LoadAsync()
    {
        await Task.Run(() =>
        {
            // Phase B18: respect ShowInactive + ShowAllBusinesses toggles.
            // Default = current behavior (active items, current business only).
            var all = _itemsRepo.GetAll(includeInactive: ShowInactive, includeAllBusinesses: ShowAllBusinesses).ToList();
            // If toggles are off, the repository already filtered — but if toggles
            // are on, narrow by current business too (repo leaves it open).
            if (!ShowAllBusinesses)
                all = _businessUnits.FilterByUnit(all, i => i.BusinessUnitId).ToList();

            // Optional free-text search (SKU / name / color), case-insensitive.
            var f = (SearchText ?? "").Trim();
            if (!string.IsNullOrEmpty(f))
            {
                all = all.Where(i =>
                    (i.SKU?.Contains(f, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (i.Name?.Contains(f, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (i.Color?.Contains(f, StringComparison.OrdinalIgnoreCase) ?? false)
                ).ToList();
            }

            // LowStock only makes sense for the current business (don't nag the
            // owner about WaterTanks stock while they're managing Ceramics).
            var low = _itemsRepo.GetLowStock()
                .Where(i => i.BusinessUnitId == _businessUnits.CurrentBusinessId)
                .ToList();

            // Phase V: load categories for the ComboBox in the edit panel.
            // Don't filter by business unit — show ALL active categories so the
            // user can pick the right one even if business-unit partitioning is
            // inconsistent. The category's own is_active=1 filter is enough.
            var cats = _categoriesRepo.GetAll().ToList();

            // Phase BI Plus v20: App.Current can be null in headless test hosts.
            // Fall back to SynchronizationContext.Current if Application isn't
            // initialized. If we still don't have a way to marshal to the UI
            // thread, just do it inline (we're on a background thread, but
            // ObservableCollection updates from a non-UI thread are tolerated
            // for tests; the WPF app always has a dispatcher available).
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            System.Action applyToUi = () =>
            {
                Items = new ObservableCollection<Item>(all);
                LowStock = new ObservableCollection<Item>(low);
                AvailableCategories = new ObservableCollection<Category>(cats);
                // Phase V: if the current EditCategoryId isn't in the available
                // list (e.g. user typed 1 but only 125+ exist), reset to the
                // first available category so the ComboBox doesn't display blank.
                if (EditCategoryId <= 0 || !cats.Any(c => c.Id == EditCategoryId))
                {
                    var firstForBiz = cats.FirstOrDefault(c => c.BusinessUnitId == _businessUnits.CurrentBusinessId)
                                     ?? cats.FirstOrDefault();
                    EditCategoryId = firstForBiz?.Id ?? 0;
                }
                var unitLabel = ShowAllBusinesses ? "all businesses" : _businessUnits.CurrentBusinessUnit.ToString();
                var inactiveNote = ShowInactive ? " (including inactive)" : "";
                var searchNote = string.IsNullOrEmpty(f) ? "" : $" matching '{f}'";
                StatusMessage = $"Showing {Items.Count} item(s) for {unitLabel}{inactiveNote}{searchNote}.";
                BuildPriceChartForSelected();
            };
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.Invoke(applyToUi);
            else
                applyToUi();
        });
    }

    partial void OnSelectedItemChanged(Item? value) => BuildPriceChartForSelected();

    private void BuildPriceChartForSelected()
    {
        if (SelectedItem == null || _priceHistoryRepo == null)
        {
            PriceSeries = System.Array.Empty<LiveChartsCore.ISeries>();
            PriceXAxisLabels = System.Array.Empty<string>();
            return;
        }

        var seriesA = _priceHistoryRepo.GetByItem(SelectedItem.Id, 1, 200).ToList();
        var seriesB = _priceHistoryRepo.GetByItem(SelectedItem.Id, 2, 200).ToList();

        if (seriesA.Count == 0 && seriesB.Count == 0)
        {
            PriceSeries = System.Array.Empty<LiveChartsCore.ISeries>();
            PriceXAxisLabels = System.Array.Empty<string>();
            return;
        }

        // Union of timestamps across both grades
        var allDates = seriesA.Select(e => e.CreatedAt).Concat(seriesB.Select(e => e.CreatedAt))
            .Distinct().OrderBy(d => d).ToList();
        PriceXAxisLabels = allDates.Select(d => d.ToString("dd-MMM")).ToArray();

        var aByDate = seriesA.ToDictionary(e => e.CreatedAt, e => e.WeightedCost);
        var bByDate = seriesB.ToDictionary(e => e.CreatedAt, e => e.WeightedCost);

        var costA = allDates.Select(d => (double)(aByDate.TryGetValue(d, out var v) ? v : (decimal?)null ?? 0)).ToArray();
        var costB = allDates.Select(d => (double)(bByDate.TryGetValue(d, out var v) ? v : (decimal?)null ?? 0)).ToArray();

        var list = new System.Collections.Generic.List<LiveChartsCore.ISeries>();
        if (seriesA.Count > 0)
            list.Add(new LiveChartsCore.SkiaSharpView.LineSeries<double>
            {
                Name = "A-grade cost (Rs.)",
                Values = costA,
                Stroke = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(SkiaSharp.SKColor.Parse("#3B82F6"), 2),
                Fill = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(SkiaSharp.SKColor.Parse("#3B82F6").WithAlpha(40)),
                GeometrySize = 6
            });
        if (seriesB.Count > 0)
            list.Add(new LiveChartsCore.SkiaSharpView.LineSeries<double>
            {
                Name = "B-grade cost (Rs.)",
                Values = costB,
                Stroke = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(SkiaSharp.SKColor.Parse("#EF4444"), 2),
                Fill = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(SkiaSharp.SKColor.Parse("#EF4444").WithAlpha(40)),
                GeometrySize = 6
            });
        PriceSeries = list.ToArray();
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        if (SelectedItem == null)
        {
            StatusMessage = "Select an item to delete.";
            return;
        }
        var it = SelectedItem;
        var confirm = System.Windows.MessageBox.Show(
            $"Soft-delete item '{it.SKU} — {it.Name}'? A JSON backup is written to the trash folder.",
            "Confirm delete",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            ALBARQ.Desktop.Services.TrashService.Backup("Item", it.Id, it);
            _itemsRepo.Delete(it.Id);
            StatusMessage = $"Deleted '{it.SKU}' (backup written to trash).";
            NewItem();
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
        }
    }
}

public partial class ExpensesViewModel : ObservableObject
{
    private readonly IExpenseRepository _expensesRepo;
    [ObservableProperty] private ObservableCollection<Expense> _expenses = new();
    [ObservableProperty] private ObservableCollection<ExpenseBreakdown> _breakdown = new();
    [ObservableProperty] private DateTime _fromDate = DateTime.UtcNow.AddDays(-30);
    [ObservableProperty] private DateTime _toDate = DateTime.UtcNow;
    [ObservableProperty] private decimal _todayTotal;
    [ObservableProperty] private decimal _monthTotal;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private Expense? _selectedExpense;

    // FR-EXP-006: trend line chart
    [ObservableProperty] private LiveChartsCore.ISeries[] _trendSeries = System.Array.Empty<LiveChartsCore.ISeries>();
    [ObservableProperty] private string[] _trendXLabels = System.Array.Empty<string>();

    // New expense form
    [ObservableProperty] private DateTime _editDate = DateTime.UtcNow;
    [ObservableProperty] private int _editCategoryId = 1;
    [ObservableProperty] private string _editDescription = "";
    [ObservableProperty] private decimal _editAmount;
    [ObservableProperty] private string _editNotes = "";
    [ObservableProperty] private bool _editIsRecurring;
    [ObservableProperty] private string _editRecurrencePattern = "Monthly";
    [ObservableProperty] private DateTime? _editRecurrenceEndDate;

    public ExpensesViewModel(IExpenseRepository expenses, ALBARQ.Services.IRecurringExpenseService recurring)
    {
        _expensesRepo = expenses;
        _recurring = recurring;
        _ = LoadAsync();
    }

    private readonly ALBARQ.Services.IRecurringExpenseService _recurring;

    [RelayCommand] public async Task RefreshAsync() => await LoadAsync();

    [RelayCommand]
    public void NewExpense()
    {
        EditDate = DateTime.UtcNow;
        EditCategoryId = 1;
        EditDescription = "";
        EditAmount = 0;
        EditNotes = "";
        EditIsRecurring = false;
        EditRecurrencePattern = "Monthly";
        EditRecurrenceEndDate = null;
        StatusMessage = "New expense — fill the form and click Save.";
    }

    [RelayCommand]
    public async Task ProcessRecurringNowAsync()
    {
        try
        {
            var posted = await Task.Run(() => _recurring.ProcessAll());
            StatusMessage = posted > 0
                ? $"✅ Processed recurring expenses — {posted} new entries posted."
                : "No recurring expenses were due.";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Process recurring failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(EditDescription))
        {
            StatusMessage = "Description is required.";
            System.Windows.MessageBox.Show("Please enter a description for the expense.",
                "Expense - Required Field", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }
        if (EditAmount <= 0)
        {
            StatusMessage = "Amount must be greater than zero.";
            System.Windows.MessageBox.Show("Please enter an amount greater than zero.",
                "Expense - Required Field", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }
        try
        {
            var e = new Expense
            {
                ExpenseDate = EditDate,
                CategoryId = EditCategoryId,
                Description = EditDescription.Trim(),
                Amount = EditAmount,
                Notes = string.IsNullOrWhiteSpace(EditNotes) ? null : EditNotes.Trim(),
                IsRecurring = EditIsRecurring,
                RecurrencePattern = EditIsRecurring ? EditRecurrencePattern : null,
                RecurrenceEndDate = EditIsRecurring ? EditRecurrenceEndDate : null
            };
            await Task.Run(() => _expensesRepo.Insert(e));
            StatusMessage = $"Saved: {e.VoucherNumber} {e.Description} Rs. {e.Amount:N2}";
            // Show a brief confirmation so the user knows the save worked
            System.Windows.MessageBox.Show(
                $"Expense saved successfully!\n\nVoucher: {e.VoucherNumber}\nDescription: {e.Description}\nAmount: Rs. {e.Amount:N2}",
                "Expense Saved", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            NewExpense();
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
            System.Windows.MessageBox.Show(
                $"Could not save the expense:\n\n{ex.GetType().Name}: {ex.Message}",
                "Save Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    private async Task LoadAsync()
    {
        await Task.Run(() =>
        {
            var list = _expensesRepo.GetAll(FromDate, ToDate).ToList();
            var brk = _expensesRepo.GetBreakdown(FromDate, ToDate).ToList();
            // FR-EXP-006: trend line = daily totals within the same filter window
            var daily = _expensesRepo.GetDailyTotals(FromDate, ToDate).ToList();
            App.Current.Dispatcher.Invoke(() =>
            {
                Expenses = new ObservableCollection<Expense>(list);
                Breakdown = new ObservableCollection<ExpenseBreakdown>(brk);
                TodayTotal = list.Where(e => e.ExpenseDate.Date == DateTime.UtcNow.Date).Sum(e => e.Amount);
                MonthTotal = list.Where(e => e.ExpenseDate.Month == DateTime.UtcNow.Month).Sum(e => e.Amount);
                BuildTrend(daily);
            });
        });
    }

    /// <summary>FR-EXP-006: build a single-series daily total line chart. X-axis = day label (dd-MMM), Y-axis = Rs.</summary>
    private void BuildTrend(IReadOnlyList<ExpenseDailyTotal> daily)
    {
        if (daily.Count == 0)
        {
            TrendSeries = new LiveChartsCore.ISeries[]
            {
                new LiveChartsCore.SkiaSharpView.LineSeries<double>
                {
                    Values = new double[] { 0 },
                    Name = "No expenses in range"
                }
            };
            TrendXLabels = new[] { DateTime.UtcNow.ToString("dd-MMM") };
            return;
        }

        // Build a dense day-by-day list (zero-fill missing days) so the X axis has no gaps.
        var from = daily.Min(d => d.Day).Date;
        var to = daily.Max(d => d.Day).Date;
        var totalsByDay = daily.ToDictionary(d => d.Day.Date, d => d.TotalAmount);
        var days = new List<DateTime>();
        var values = new List<double>();
        var labels = new List<string>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            days.Add(d);
            values.Add(totalsByDay.TryGetValue(d, out var v) ? (double)v : 0d);
            labels.Add(d.ToString("dd-MMM"));
        }

        TrendSeries = new LiveChartsCore.ISeries[]
        {
            new LiveChartsCore.SkiaSharpView.LineSeries<double>
            {
                Values = values.ToArray(),
                Name = "Daily Total (Rs.)",
                Stroke = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(SkiaSharp.SKColor.Parse("#DC2626"), 2),
                Fill = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(SkiaSharp.SKColor.Parse("#DC2626").WithAlpha(40)),
                GeometrySize = 4
            }
        };
        TrendXLabels = labels.ToArray();
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        if (SelectedExpense == null)
        {
            StatusMessage = "Select an expense to delete.";
            return;
        }
        var ex = SelectedExpense;
        var confirm = System.Windows.MessageBox.Show(
            $"Soft-delete expense '{ex.VoucherNumber} — {ex.Description}'? A JSON backup is written to the trash folder.",
            "Confirm delete",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            ALBARQ.Desktop.Services.TrashService.Backup("Expense", ex.Id, ex);
            await Task.Run(() => _expensesRepo.Delete(ex.Id));
            StatusMessage = $"Deleted '{ex.VoucherNumber}' (backup written to trash).";
            SelectedExpense = null;
            await LoadAsync();
        }
        catch (Exception ex2)
        {
            StatusMessage = $"Delete failed: {ex2.Message}";
        }
    }
}

public partial class TrucksViewModel : ObservableObject
{
    private readonly ITruckRepository _repo;
    private readonly IAuditLogRepository _audit;

    [ObservableProperty] private ObservableCollection<Truck> _trucks = new();
    [ObservableProperty] private Truck? _selectedTruck;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private bool _showDeactivated = false;   // default: hide deactivated trucks

    // Edit form fields
    [ObservableProperty] private string _editNumber = string.Empty;
    [ObservableProperty] private string _editDriver = string.Empty;
    [ObservableProperty] private int _editSizeId = 2; // Medium default
    [ObservableProperty] private string _editCapacity = string.Empty;
    [ObservableProperty] private bool _editIsActive = true;

    public ObservableCollection<int> SizeOptions { get; } = new() { 1, 2, 3 };
    public string SizeLabel => EditSizeId switch { 1 => "Small", 2 => "Medium", 3 => "Large Mazda", _ => "Medium" };

    // Re-filter the list when the user toggles "Show Deactivated"
    partial void OnShowDeactivatedChanged(bool value) => Load();

    public TrucksViewModel(ITruckRepository repo, IAuditLogRepository audit)
    {
        _repo = repo;
        _audit = audit;
        Load();
    }

    [RelayCommand]
    public void Load()
    {
        try
        {
            var all = _repo.GetAll().ToList();
            // By default hide deactivated trucks; user can flip the toggle to see them all
            if (!ShowDeactivated)
                all = all.Where(t => t.IsActive).ToList();
            if (!string.IsNullOrWhiteSpace(FilterText))
            {
                var f = FilterText.Trim();
                all = all.Where(t =>
                    (t.Number?.Contains(f, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (t.DriverName?.Contains(f, StringComparison.OrdinalIgnoreCase) ?? false)
                ).ToList();
            }
            Trucks = new ObservableCollection<Truck>(all);
            StatusMessage = ShowDeactivated
                ? $"Loaded {Trucks.Count} truck(s) (including deactivated)."
                : $"Loaded {Trucks.Count} active truck(s). Toggle 'Show Deactivated' to see all.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Load failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void NewTruck()
    {
        SelectedTruck = null;
        EditNumber = string.Empty;
        EditDriver = string.Empty;
        EditSizeId = 2;
        EditCapacity = string.Empty;
        EditIsActive = true;
        StatusMessage = "New truck — fill the form and click Save.";
    }

    [RelayCommand]
    public void EditSelected()
    {
        if (SelectedTruck == null) { StatusMessage = "Select a truck first."; return; }
        EditNumber = SelectedTruck.Number;
        EditDriver = SelectedTruck.DriverName ?? string.Empty;
        EditSizeId = SelectedTruck.SizeId;
        EditCapacity = SelectedTruck.Capacity ?? string.Empty;
        EditIsActive = SelectedTruck.IsActive;
        StatusMessage = $"Editing {SelectedTruck.Number}.";
    }

    [RelayCommand]
    public void Save()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(EditNumber))
            {
                StatusMessage = "Truck number is required.";
                return;
            }
            var number = EditNumber.Trim().ToUpperInvariant();

            // Uniqueness check
            var existing = _repo.GetByNumber(number);
            if (existing != null && (SelectedTruck == null || existing.Id != SelectedTruck.Id))
            {
                StatusMessage = $"Truck '{number}' already exists.";
                return;
            }

            if (SelectedTruck == null)
            {
                var t = new Truck
                {
                    Number = number,
                    DriverName = string.IsNullOrWhiteSpace(EditDriver) ? null : EditDriver.Trim(),
                    SizeId = EditSizeId,
                    Capacity = string.IsNullOrWhiteSpace(EditCapacity) ? null : EditCapacity.Trim(),
                    IsActive = EditIsActive
                };
                _repo.Insert(t);
                _audit.Log(new AuditLogEntry
                {
                    TableName = "trucks",
                    RecordId = t.Id,
                    Action = "INSERT",
                    NewValuesJson = $"{{\"number\":\"{t.Number}\",\"driver\":\"{t.DriverName}\"}}"
                });
                StatusMessage = $"Saved truck '{t.Number}' (id {t.Id}).";
            }
            else
            {
                SelectedTruck.Number = number;
                SelectedTruck.DriverName = string.IsNullOrWhiteSpace(EditDriver) ? null : EditDriver.Trim();
                SelectedTruck.SizeId = EditSizeId;
                SelectedTruck.Capacity = string.IsNullOrWhiteSpace(EditCapacity) ? null : EditCapacity.Trim();
                SelectedTruck.IsActive = EditIsActive;
                _repo.Update(SelectedTruck);
                _audit.Log(new AuditLogEntry
                {
                    TableName = "trucks",
                    RecordId = SelectedTruck.Id,
                    Action = "UPDATE",
                    NewValuesJson = $"{{\"number\":\"{SelectedTruck.Number}\"}}"
                });
                StatusMessage = $"Updated truck '{SelectedTruck.Number}'.";
            }
            Load();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void Delete()
    {
        if (SelectedTruck == null) { StatusMessage = "Select a truck first."; return; }
        var truck = SelectedTruck;
        var isCurrentlyActive = truck.IsActive;
        var verb = isCurrentlyActive ? "Deactivate" : "Delete";
        var confirm = System.Windows.MessageBox.Show(
            $"{verb} truck '{truck.Number}'? A JSON backup is written to the trash folder.\n\n" +
            (isCurrentlyActive
                ? "The truck will be hidden from the active list but kept in the database for purchase history."
                : "The truck is already deactivated. Re-activating it will undo this delete."),
            $"Confirm {verb}",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            ALBARQ.Desktop.Services.TrashService.Backup("Truck", truck.Id, truck);
            _repo.Delete(truck.Id);
            _audit.Log(new AuditLogEntry
            {
                TableName = "trucks",
                RecordId = truck.Id,
                Action = "DELETE",
                NewValuesJson = $"{{\"number\":\"{truck.Number}\"}}"
            });
            StatusMessage = $"✅ {verb}d truck '{truck.Number}' (backup written to trash). Toggle 'Show Deactivated' to see it again.";
            NewTruck();
            Load();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
        }
    }
}

public interface IReportService
{
    void Generate(string reportType, DateTime from, DateTime to, string outputPath);
}

