using System;
using System.Collections.Generic;
using ALBARQ.Core.Models;

namespace ALBARQ.Core.Interfaces;

/// <summary>
/// Generic repository interface — all entity repos implement this.
/// </summary>
public interface IRepository<T> where T : class
{
    T? GetById(int id);
    IEnumerable<T> GetAll();
    int Insert(T entity);
    bool Update(T entity);
    bool Delete(int id);
}

/// <summary>
/// Customer repository — khata (receivables) operations.
/// </summary>
public interface ICustomerRepository : IRepository<Customer>
{
    IEnumerable<Customer> GetLowStock();
    Customer? GetWithBalance(int id);
    IEnumerable<Customer> GetWithBalances();
    IEnumerable<LedgerEntry> GetLedger(int customerId, DateTime from, DateTime to);
    /// <summary>Phase BI Plus v19: manual khata items (typed directly on the customer
    /// page, not via a sale invoice). Used by the CustomerDetailView "Add Item" panel.</summary>
    IEnumerable<CustomerKhataItem> GetKhataItems(int customerId);
    CustomerKhataItem? InsertKhataItem(CustomerKhataItem item);
    bool DeleteKhataItem(int id);
    IEnumerable<FridayRecoveryItem> GetFridayRecoveryList();
    IEnumerable<TopCustomerBalance> GetTopByBalance(int top = 5);
    IEnumerable<AgingBucket> GetAgingReport(int overdueDays = 30);
    int RecordPayment(CustomerPayment payment);
    int RecordBadDebt(BadDebt badDebt);
    /// <summary>Phase Z: positional overload for callers (e.g. KhataService) that
    /// already pass customerId/amount/reason/businessUnitId as separate args.
    /// Delegates to the same logic as the BadDebt overload.</summary>
    int RecordBadDebt(int customerId, decimal amount, string reason, int businessUnitId);
    /// <summary>FR-KHA-007: manual status override. 0 = clear.</summary>
    bool SetManualStatus(int customerId, int statusId, string? note = null);
    /// <summary>FR-KHA-007: clear manual override so computed status returns.</summary>
    bool ClearManualStatus(int customerId);
    /// <summary>Phase Z: restore from trash (UPSERT preserving original id).</summary>
    bool Restore(int originalId, Customer entity);
}

/// <summary>
/// Supplier repository — payables operations. Q12: full mirror of customer khata.
/// </summary>
public interface ISupplierRepository : IRepository<Supplier>
{
    IEnumerable<Supplier> GetWithBalances();
    Supplier? GetWithBalance(int id);
    IEnumerable<LedgerEntry> GetLedger(int supplierId, DateTime from, DateTime to);
    int RecordPayment(SupplierPayment payment);
    /// <summary>Phase Z: restore from trash (UPSERT preserving original id).</summary>
    bool Restore(int originalId, Supplier entity);
}

/// <summary>
/// Item repository — inventory + weighted cost.
/// </summary>
public interface IItemRepository : IRepository<Item>
{
    IEnumerable<Item> GetLowStock();
    Item? GetBySKU(string sku);
    /// <summary>Phase B18: variant of GetAll that lets the caller include soft-deleted
    /// rows and/or items from other businesses. Default both off matches GetAll's
    /// filter (active + current business only).</summary>
    IEnumerable<Item> GetAll(bool includeInactive, bool includeAllBusinesses);
    int GetNextBillNumber(string sequenceName);
    /// <summary>Phase AW+ OCR integration: lookup an item by its name (case-insensitive
    /// contains match). Returns null if no match. Used by the OCR-to-form routing to
    /// match OCR'd Urdu item names against the items table.</summary>
    Item? FindByName(string name);
    /// <summary>Phase AW+ OCR integration: lookup OR auto-create an item by name.
    /// If an item with this name already exists (in the active business), returns it.
    /// Otherwise creates a new item with the given name and a sensible default
    /// (rate from the hint, category = first available, qty/cost = 0). Returns the
    /// resulting Item (existing or newly created). Used so the OCR-to-Sale flow
    /// doesn't fail with FOREIGN KEY constraint violation when the slip mentions
    /// an item that isn't in the catalogue yet.</summary>
    Item GetOrCreateByName(string name, decimal defaultRate = 0m);
    void UpdateWeightedCost(int itemId, int gradeId, decimal newQty, decimal newTrueCost, System.Data.IDbConnection? externalConn = null, System.Data.IDbTransaction? externalTx = null);
    /// <summary>Q5 helper: set a grade's weighted cost DIRECTLY (absolute value),
    /// not as a weighted average. Used by transfer flows that need to enforce
    /// "B cost = A cost" without going through a qty-delta recompute.</summary>
    void SetGradeCost(int itemId, int gradeId, decimal cost);
    /// <summary>Phase Z: restore from trash. UPSERT (insert or update) preserving
    /// the original id from the trash JSON. Handles both soft-deleted rows
    /// (UPDATE flips is_active=1) and hard-deleted rows (INSERT with original id).</summary>
    bool Restore(int originalId, Item entity);
    /// <summary>Phase AA: smart variant — resolves category by name when the JSON's
    /// category was deleted, falls back to active business unit when the JSON's
    /// business was deleted, and appends a "-R{id}" suffix to SKU on collision.
    /// Reports the resolved sku/category via out params so the UI can tell the user
    /// what was remapped.</summary>
    bool Restore(int originalId, Item entity, out string? resolvedSku, out int? resolvedCategoryId);
}

/// <summary>
/// Phase V: Category repository — needed because the StockListView lets users
/// assign items to a category, and SQLite will reject the INSERT if the chosen
/// category_id doesn't exist. Without this repo + a ComboBox on the view, users
/// were typing raw IDs from a misleading label ("1=Ceramics, 2=Plastic, ...")
/// that didn't match the real AUTOINCREMENT-shifted IDs.
/// </summary>
public interface ICategoryRepository
{
    IEnumerable<Category> GetAll();
    IEnumerable<Category> GetForBusinessUnit(int businessUnitId);
    Category? GetById(int id);
    /// <summary>Phase BH: insert a new category row. Returns the new row's id.</summary>
    int Insert(Category category);
}

/// <summary>
/// Purchase repository — the foundation of true cost.
/// Q2: per-purchase expenses (mazdoori, parali, transport, damaged) feed true cost.
/// </summary>
public interface IPurchaseRepository
{
    int Insert(Purchase purchase);
    Purchase? GetById(int id);
    IEnumerable<Purchase> GetAll(DateTime? from, DateTime? to);
    /// <summary>Phase BI Plus v20: same as GetAll but ignores the business
    /// filter — returns purchases from every business.</summary>
    IEnumerable<Purchase> GetAllBusinesses(DateTime? from, DateTime? to);
    /// <summary>Phase B14: same as GetAll but includes voided purchases.</summary>
    IEnumerable<Purchase> GetAllIncludingVoided(DateTime? from, DateTime? to, int limit = 500);
    /// <summary>Phase BI Plus v20: same as GetAllIncludingVoided but ignores
    /// the business filter — returns voided purchases from every business.</summary>
    IEnumerable<Purchase> GetAllIncludingVoidedAcrossBusinesses(DateTime? from, DateTime? to, int limit = 500);
    decimal GetNextBillNumber();
    /// <summary>Phase BI: re-save an existing purchase with edits. Computes the stock
    /// DELTA between the saved version and the new one, so re-edits correctly
    /// adjust item stock + weighted cost. Atomically updates header + lines +
    /// stock history in one transaction.</summary>
    int Update(int purchaseId, Purchase purchase);
}

/// <summary>
/// Sale repository — cash + credit sales. Q8: snapshot cost at sale time.
/// </summary>
public interface ISaleRepository
{
    int Insert(Sale sale);
    /// <summary>Phase BI Plus v5: re-save an existing sale. Reverses the old sale's stock
    /// contribution then applies the new contribution (stock delta). Used by the
    /// Sales Register "Edit Selected" button.</summary>
    int Update(int saleId, Sale sale);
    Sale? GetById(int id);
    IEnumerable<Sale> GetAll(DateTime? from, DateTime? to);
    /// <summary>FR-SAL-011: list all sales (including voided) for the list view.</summary>
    IEnumerable<Sale> GetAllIncludingVoided(DateTime? from, DateTime? to, int limit = 500);
    decimal GetNextBillNumber();
    /// <summary>FR-SAL-009 to 011: void a posted sale. Restores stock, writes off customer balance for credit sales, logs audit.</summary>
    bool Void(int saleId, string reason);
    /// <summary>Phase L: bulk-load line items for a list of sales so the Sales Register grid's Items column can show what was sold. Avoids N+1 queries.</summary>
    void LoadItemsForSales(IEnumerable<Sale> sales);
}

/// <summary>
/// Expense repository — both per-purchase and standalone.
/// </summary>
public interface IExpenseRepository
{
    int Insert(Expense expense);
    IEnumerable<Expense> GetAll(DateTime? from, DateTime? to);
    IEnumerable<ExpenseBreakdown> GetBreakdown(DateTime from, DateTime to);
    /// <summary>FR-EXP-006: day-by-day total expense amount in [from, to]. Used for trend line chart.</summary>
    IEnumerable<ExpenseDailyTotal> GetDailyTotals(DateTime from, DateTime to);
    /// <summary>Q-locked: soft-delete (is_deleted=1). Caller must dump to TrashService first.</summary>
    bool Delete(int id);
    /// <summary>FR-EXP-004: list active recurring expense templates.</summary>
    IEnumerable<Expense> GetRecurringTemplates();
    /// <summary>FR-EXP-004: mark template as processed up to this date.</summary>
    bool UpdateLastProcessedDate(int id, DateTime when);
    /// <summary>Phase N: full-row update, used by TrashService.Restore to flip is_deleted back to 0.</summary>
    bool Update(Expense entity);
    /// <summary>Phase Z: restore from trash (UPSERT preserving original id).</summary>
    bool Restore(int originalId, Expense entity);
}

/// <summary>
/// Settings — key-value app config.
/// </summary>
public interface ISettingsRepository
{
    string? Get(string key);
    void Set(string key, string value);
    IEnumerable<Setting> GetAll();
}

/// <summary>
/// Audit log — FR-SEC-009: every change tracked, JSON old/new.
/// </summary>
public interface IAuditLogRepository
{
    void Log(AuditLogEntry entry, System.Data.IDbConnection? externalConn = null, System.Data.IDbTransaction? externalTx = null);
    IEnumerable<AuditLogEntry> GetRecent(int take = 100);
}

/// <summary>
/// Dashboard data aggregator.
/// </summary>
public interface IDashboardRepository
{
    DashboardSummary GetTodaySummary();
    IEnumerable<SalesTrendPoint> Get30DaySalesTrend();
    IEnumerable<TopCustomerBalance> GetTopCustomers(int top = 5);
    IEnumerable<ExpenseBreakdown> GetExpenseBreakdown(DateTime from, DateTime to);

    // Extended API used by Reports — DTOs live in ALBARQ.Core.Models.DashboardReports
    DailySummaryReport GetDailySummary(DateTime date);
    IEnumerable<DailySummaryReport> GetWeeklyPnl(DateTime weekStart);
    DailySummaryReport GetMonthlySummary(DateTime month);
    IEnumerable<StockValuationRow> GetStockValuation();
    IEnumerable<ProfitPerItemRow> GetProfitPerItem(DateTime from, DateTime to);
}

/// <summary>
/// Truck (Mazda) repository — supplier delivery vehicle records. FR-PUR-003.
/// </summary>
public interface ITruckRepository : IRepository<Truck>
{
    IEnumerable<Truck> GetActive();
    Truck? GetByNumber(string number);
    /// <summary>Phase Z: restore from trash (UPSERT preserving original id).</summary>
    bool Restore(int originalId, Truck entity);
}

/// <summary>
/// Excel import — Q10: customers, suppliers, items, opening balances.
/// </summary>
public interface IExcelImportService
{
    int ImportCustomers(string csvPath);
    int ImportSuppliers(string csvPath);
    int ImportItems(string csvPath);
    int ImportOpeningStock(string csvPath);
}

/// <summary>
/// Backup & restore — FR-SEC-003/004/005: encrypted .abk files.
/// </summary>
public interface IBackupService
{
    /// <summary>FR-SEC-005: create an encrypted .abk backup. Pass null/empty for a
    /// machine-bound (non-portable) backup; pass a passphrase for portable restore.</summary>
    void BackupNow(string targetPath, string? passphrase);
    bool Restore(string backupPath, string passphrase);
    IEnumerable<BackupFile> ListBackups(string directory);
}

public class BackupFile
{
    public string Path { get; set; } = "";
    public string Filename { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public long SizeBytes { get; set; }
}

/// <summary>
/// Phase B13: shared singleton that remembers the id + bill number of the most
/// recently saved sale. Used so that after Save auto-navigates the user to the
/// Sales Register, when they navigate BACK to New Sale to print, the print
/// command still knows which invoice to print — because the NewSaleViewModel
/// is DI-transient (a fresh instance with _lastSavedSaleId=0 is created on
/// every navigation back).
///
/// Sole writer: NewSaleViewModel.SaveAsync (after successful Insert).
/// Sole readers: NewSaleViewModel.PrintInvoice (fallback when _lastSavedSaleId==0).
/// Cross-cutting: lives in Core.Interfaces because both the Desktop (writer)
/// and any test (reader) need to share the contract — no Data or Services
/// project is involved.
/// </summary>
public interface ILastSaleContext
{
    int LastSaleId { get; }
    string LastBillNumber { get; }
    decimal LastTotal { get; }
    DateTime LastSaleDate { get; }
    /// <summary>Stamp a successful insert. Resets all four fields.</summary>
    void MarkSaved(int id, string billNumber, decimal total, DateTime saleDate);
    /// <summary>Clear the remembered sale (e.g. user clicked 🖨 New).</summary>
    void Clear();
}

/// <summary>
/// Phase AW: cash ledger repository — single source of truth for the
/// Balance Sheet's Cash in Hand position. Each row is a logged cash
/// movement; the BalanceSheetService sums (Direction=1, Amount) minus
/// (Direction=0, Amount) plus opening_cash_balance.
/// </summary>
public interface ICashLedgerRepository
{
    int Insert(CashLedgerEntry entity);
    bool Update(CashLedgerEntry entity);
    bool Delete(int id);
    CashLedgerEntry? GetById(int id);
    IEnumerable<CashLedgerEntry> GetAll();
    IEnumerable<CashLedgerEntry> GetByDateRange(DateTime from, DateTime to);
    /// <summary>Cash position snapshot (opening + period in/out) for the given range.
    /// If from/to span the entire history, returns the as-of-now cash position.</summary>
    CashPosition GetCashPosition(DateTime from, DateTime to);
}

/// <summary>
/// Phase BI Plus v21: Document images repository — stores file paths and metadata for invoices/receipts/vouchers/etc.
/// </summary>
public interface IDocumentImageRepository
{
    int Insert(DocumentImage doc);
    bool Delete(int id);
    DocumentImage? GetById(int id);
    IEnumerable<DocumentImage> GetAll();
    IEnumerable<DocumentImage> GetByBusinessUnit(int businessUnitId);
    IEnumerable<DocumentImage> Search(int businessUnitId, string? searchText, string? category);
}
