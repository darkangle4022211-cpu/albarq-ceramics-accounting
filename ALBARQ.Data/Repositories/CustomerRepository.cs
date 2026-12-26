using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class CustomerRepository : ICustomerRepository
{
    private readonly DbContext _db;
    // Phase AY (V14): customers are now partitioned by business_unit_id. The
    // Balance Sheet + Reports view was showing ALL customers regardless of the
    // active business because GetWithBalances had no business filter — the
    // fix is to add IWaterTanksService and stamp every read/write with @bu.
    private readonly IWaterTanksService _businessUnits;

    public CustomerRepository(DbContext db, IWaterTanksService businessUnits)
    {
        _db = db;
        _businessUnits = businessUnits;
    }

    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public Customer? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.QueryFirstOrDefault<Customer>(
            "SELECT * FROM customers WHERE id = @id AND business_unit_id = @bu", new { id, bu = ActiveBusinessId });
    }

    public IEnumerable<Customer> GetAll()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Customer>(
            "SELECT * FROM customers WHERE business_unit_id = @bu ORDER BY name",
            new { bu = ActiveBusinessId });
    }

    /// <summary>Stub — GetLowStock is an Item concept, not a Customer concept. The
    /// signature was copied here in an earlier refactor and never implemented.
    /// Returns an empty list; the khata UI doesn't call it.</summary>
    public IEnumerable<Customer> GetLowStock() => Enumerable.Empty<Customer>();

    public IEnumerable<Customer> GetWithBalances()
    {
        using var conn = _db.OpenConnection();
        // Q11: balance + days since last payment + status computed inline
        // Status: Paid (balance=0) | Current | Overdue (>30 days) | Friday (cycle=Friday)
        // FR-KHA-007: a manual override (manual_status_id) wins over the computed value when set.
        // Phase AY: business-partitioned via WHERE c.business_unit_id = @bu; the
        // sales/payments subqueries also filter on @bu so cross-business sales
        // don't leak into the balance.
        var sql = @"
            SELECT
                c.*,
                COALESCE((
                    SELECT c.opening_balance
                        + COALESCE((SELECT SUM(s.balance_due) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                        + COALESCE((SELECT SUM(ki.line_total) FROM customer_khata_items ki WHERE ki.customer_id = c.id AND ki.business_unit_id = @bu), 0)
                        - COALESCE((SELECT SUM(p.amount) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu), 0)
                        - COALESCE((SELECT SUM(bd.amount) FROM bad_debts bd WHERE bd.customer_id = c.id AND bd.business_unit_id = @bu), 0)
                ), 0) AS CurrentBalance,
                -- Phase BI Plus v15: lifetime purchase totals (full sale total, includes paid portion)
                COALESCE((SELECT SUM(s.total) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0) AS SaleOnlyTotal,
                COALESCE((SELECT SUM(s.amount_paid) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0) AS TotalPaid,
                COALESCE((SELECT SUM(si.quantity) FROM sale_items si INNER JOIN sales s ON s.id = si.sale_id WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0) AS SaleOnlyItemsBought,
                -- Phase BI Plus v19: ALSO count manual khata items (typed directly on customer page). TotalPurchased
                -- and TotalItemsBought = sales + manual. TotalSaleCount stays at sales-only (manual items aren't invoices).
                -- CAST(... AS REAL) keeps the type affinity consistent — Dapper can't map a Double arithmetic result
                -- to a C# decimal when the column type is untyped, so we force REAL.
                CAST((COALESCE((SELECT SUM(s.total) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                     + COALESCE((SELECT SUM(ki.line_total) FROM customer_khata_items ki WHERE ki.customer_id = c.id AND ki.business_unit_id = @bu), 0)) AS REAL) AS TotalPurchased,
                CAST((COALESCE((SELECT SUM(si.quantity) FROM sale_items si INNER JOIN sales s ON s.id = si.sale_id WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                     + COALESCE((SELECT SUM(ki.quantity) FROM customer_khata_items ki WHERE ki.customer_id = c.id AND ki.business_unit_id = @bu), 0)) AS REAL) AS TotalItemsBought,
                COALESCE((SELECT COUNT(*) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0) AS TotalSaleCount,
                -- Advance: lifetime amount_paid minus lifetime sale.total (positive = customer paid ahead)
                CASE
                    WHEN COALESCE((SELECT SUM(s.amount_paid) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                       > COALESCE((SELECT SUM(s.total) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                    THEN COALESCE((SELECT SUM(s.amount_paid) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                       - COALESCE((SELECT SUM(s.total) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                    ELSE 0
                END AS AdvancePaid,
                (SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu) AS LastPaymentDate,
                CAST(julianday('now') - julianday((SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu)) AS INTEGER) AS DaysSinceLastPayment,
                COALESCE(
                    c.manual_status_id,
                    CASE
                        WHEN COALESCE((
                            SELECT c.opening_balance
                                + COALESCE((SELECT SUM(s.balance_due) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                                + COALESCE((SELECT SUM(ki.line_total) FROM customer_khata_items ki WHERE ki.customer_id = c.id AND ki.business_unit_id = @bu), 0)
                                - COALESCE((SELECT SUM(p.amount) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu), 0)
                                - COALESCE((SELECT SUM(bd.amount) FROM bad_debts bd WHERE bd.customer_id = c.id AND bd.business_unit_id = @bu), 0)
                        ), 0) = 0 THEN 0
                        WHEN CAST(julianday('now') - julianday((SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu)) AS INTEGER) >
                             COALESCE((SELECT CAST(value AS INTEGER) FROM settings WHERE key = 'overdue_days_threshold'), 30) THEN 2
                        WHEN c.payment_cycle_id = 2 THEN 3
                        ELSE 1
                    END
                ) AS StatusId
            FROM customers c
            WHERE c.is_inactive = 0
              AND c.business_unit_id = @bu
            ORDER BY c.name";
        return conn.Query<Customer>(sql, new { bu = ActiveBusinessId });
    }

    public Customer? GetWithBalance(int id)
    {
        var all = GetWithBalances();
        return all.FirstOrDefault(c => c.Id == id);
    }

    public int Insert(Customer entity)
    {
        using var conn = _db.OpenConnection();
        // Phase BI Plus v18: added shop_name + shop_address to INSERT (per client voice note).
        var sql = @"
            INSERT INTO customers (name, shop_name, shop_address, phone, address, ntn, gstin, state, shipping_name, shipping_address, shipping_phone, shipping_state, shipping_gstin, credit_limit, payment_cycle_id, opening_balance, is_inactive, notes, business_unit_id, created_at, updated_at)
            VALUES (@Name, @ShopName, @ShopAddress, @Phone, @Address, @Ntn, @Gstin, @State, @ShippingName, @ShippingAddress, @ShippingPhone, @ShippingState, @ShippingGstin, @CreditLimit, @PaymentCycleId, @OpeningBalance, @IsInactive, @Notes, @BusinessUnitId, datetime('now'), datetime('now'));
            SELECT last_insert_rowid();";
        // Use anonymous object to avoid Dapper trying to map computed properties
        return conn.ExecuteScalar<int>(sql, new
        {
            entity.Name,
            entity.ShopName,
            entity.ShopAddress,
            entity.Phone,
            entity.Address,
            Ntn = entity.NTN,
            Gstin = entity.GSTIN,
            entity.State,
            entity.ShippingName,
            entity.ShippingAddress,
            entity.ShippingPhone,
            entity.ShippingState,
            ShippingGstin = entity.ShippingGSTIN,
            entity.CreditLimit,
            entity.PaymentCycleId,
            entity.OpeningBalance,
            entity.IsInactive,
            entity.Notes,
            BusinessUnitId = ActiveBusinessId
        });
    }

    public bool Update(Customer entity)
    {
        using var conn = _db.OpenConnection();
        // Phase BI Plus v18: added shop_name + shop_address to UPDATE.
        var sql = @"
            UPDATE customers SET
                name = @Name, shop_name = @ShopName, shop_address = @ShopAddress, phone = @Phone, address = @Address, ntn = @Ntn,
                gstin = @Gstin, state = @State,
                shipping_name = @ShippingName, shipping_address = @ShippingAddress,
                shipping_phone = @ShippingPhone, shipping_state = @ShippingState, shipping_gstin = @ShippingGstin,
                credit_limit = @CreditLimit, payment_cycle_id = @PaymentCycleId,
                opening_balance = @OpeningBalance, is_inactive = @IsInactive,
                notes = @Notes, updated_at = datetime('now')
            WHERE id = @Id AND business_unit_id = @bu";
        return conn.Execute(sql, new
        {
            entity.Id,
            entity.Name,
            entity.ShopName,
            entity.ShopAddress,
            entity.Phone,
            entity.Address,
            Ntn = entity.NTN,
            Gstin = entity.GSTIN,
            entity.State,
            entity.ShippingName,
            entity.ShippingAddress,
            entity.ShippingPhone,
            entity.ShippingState,
            ShippingGstin = entity.ShippingGSTIN,
            entity.CreditLimit,
            entity.PaymentCycleId,
            entity.OpeningBalance,
            entity.IsInactive,
            entity.Notes,
            bu = ActiveBusinessId
        }) > 0;
    }

    public bool Delete(int id)
    {
        using var conn = _db.OpenConnection();
        // FR-KHA-010: soft delete only — we mark inactive, never actually delete
        return conn.Execute(
            "UPDATE customers SET is_inactive = 1, updated_at = datetime('now') WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId }) > 0;
    }

    /// <summary>Phase Z: restore from trash. UPSERT preserving original id,
    /// flips is_inactive=0 to undelete soft-deleted rows or re-inserts
    /// hard-deleted rows (e.g. after destructive Phase I QA test).
    /// Phase BI Plus v18: also restores shop_name + shop_address.</summary>
    public bool Restore(int originalId, Customer entity)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            INSERT INTO customers (id, name, shop_name, shop_address, phone, address, ntn, gstin, state, shipping_name, shipping_address, shipping_phone, shipping_state, shipping_gstin, credit_limit, payment_cycle_id,
                opening_balance, is_inactive, notes, business_unit_id, created_at, updated_at)
            VALUES (@Id, @Name, @ShopName, @ShopAddress, @Phone, @Address, @Ntn, @Gstin, @State, @ShippingName, @ShippingAddress, @ShippingPhone, @ShippingState, @ShippingGstin, @CreditLimit, @PaymentCycleId,
                @OpeningBalance, 0, @Notes, @BusinessUnitId, @CreatedAt, datetime('now'))
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name, shop_name = excluded.shop_name, shop_address = excluded.shop_address,
                phone = excluded.phone, address = excluded.address,
                ntn = excluded.ntn, gstin = excluded.gstin, state = excluded.state,
                shipping_name = excluded.shipping_name, shipping_address = excluded.shipping_address,
                shipping_phone = excluded.shipping_phone, shipping_state = excluded.shipping_state, shipping_gstin = excluded.shipping_gstin,
                credit_limit = excluded.credit_limit,
                payment_cycle_id = excluded.payment_cycle_id,
                opening_balance = excluded.opening_balance,
                is_inactive = 0, notes = excluded.notes,
                updated_at = datetime('now');";
        return conn.Execute(sql, new
        {
            Id = originalId,
            entity.Name, entity.ShopName, entity.ShopAddress,
            entity.Phone, entity.Address, Ntn = entity.NTN,
            Gstin = entity.GSTIN, entity.State,
            entity.ShippingName, entity.ShippingAddress, entity.ShippingPhone,
            entity.ShippingState, ShippingGstin = entity.ShippingGSTIN,
            entity.CreditLimit, entity.PaymentCycleId, entity.OpeningBalance,
            entity.Notes, entity.CreatedAt,
            BusinessUnitId = ActiveBusinessId
        }) > 0;
    }

    /// <summary>FR-KHA-007: manual status override. When set, the next load will
    /// use this status instead of the computed one. Pass 0 to clear and resume
    /// auto-computation.</summary>
    public bool SetManualStatus(int customerId, int statusId, string? note = null)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "UPDATE customers SET manual_status_id = @sid, manual_status_note = @note, manual_status_at = datetime('now'), updated_at = datetime('now') WHERE id = @id",
            new { sid = statusId, note, id = customerId }) > 0;
    }

    /// <summary>Clear the manual override so the next load uses computed status.</summary>
    public bool ClearManualStatus(int customerId)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "UPDATE customers SET manual_status_id = NULL, manual_status_note = NULL, manual_status_at = NULL, updated_at = datetime('now') WHERE id = @id",
            new { id = customerId }) > 0;
    }

    // Explicit interface impls for the typed overloads so callers using
    // ICustomerRepository can find them too. The CustomerRepository class
    // already has the positional public versions above.

    /// <summary>Phase BI Plus v19: list the manual khata items for a customer
    /// (newest first). The Add Item panel on the CustomerDetailView calls this
    /// after every insert/delete to refresh the list.</summary>
    public IEnumerable<CustomerKhataItem> GetKhataItems(int customerId)
    {
        using var conn = _db.OpenConnection();
        return conn.Query<CustomerKhataItem>(@"
            SELECT id AS Id, customer_id AS CustomerId, item_name AS ItemName,
                   grade AS Grade, color AS Color, unit AS Unit,
                   quantity AS Quantity, rate AS Rate, line_total AS LineTotal,
                   notes AS Notes, entry_date AS EntryDate, created_at AS CreatedAt
            FROM customer_khata_items
            WHERE customer_id = @cid AND business_unit_id = @bu
            ORDER BY entry_date DESC, id DESC",
            new { cid = customerId, bu = ActiveBusinessId }).ToList();
    }

    /// <summary>Phase BI Plus v19: insert a manual khata item and return the saved row
    /// (with its assigned Id). LineTotal is computed here so the caller doesn't
    /// have to remember to set it.</summary>
    public CustomerKhataItem? InsertKhataItem(CustomerKhataItem item)
    {
        try
        {
            using var conn = _db.OpenConnection();
            item.LineTotal = Math.Round(item.Quantity * item.Rate, 2);
            var newId = conn.ExecuteScalar<int>(@"
                INSERT INTO customer_khata_items (customer_id, business_unit_id, item_name, grade, color, unit, quantity, rate, line_total, notes, entry_date, created_at)
                VALUES (@CustomerId, @BusinessUnitId, @ItemName, @Grade, @Color, @Unit, @Quantity, @Rate, @LineTotal, @Notes, datetime('now'), datetime('now'));
                SELECT last_insert_rowid();",
                new
                {
                    item.CustomerId,
                    BusinessUnitId = ActiveBusinessId,
                    item.ItemName,
                    item.Grade,
                    item.Color,
                    item.Unit,
                    item.Quantity,
                    item.Rate,
                    item.LineTotal,
                    item.Notes,
                });
            item.Id = newId;
            return item;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomerRepository] InsertKhataItem FAILED for customer {item.CustomerId}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Phase BI Plus v19: hard-delete a manual khata item (not soft-delete —
    /// these are user-typed entries, not financial documents).</summary>
    public bool DeleteKhataItem(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "DELETE FROM customer_khata_items WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId }) > 0;
    }

    public IEnumerable<LedgerEntry> GetLedger(int customerId, DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        var cust = GetById(customerId);
        if (cust == null) return new List<LedgerEntry>();

        var entries = new List<LedgerEntry>();

        // Opening balance as first entry (Q6: carried in from before software)
        if (cust.OpeningBalance != 0)
        {
            entries.Add(new LedgerEntry
            {
                Date = from.AddDays(-1),
                DocumentType = "Opening",
                DocumentRef = "OB",
                Debit = cust.OpeningBalance > 0 ? cust.OpeningBalance : 0,
                Credit = cust.OpeningBalance < 0 ? -cust.OpeningBalance : 0,
                Notes = "Opening balance carried in from previous system"
            });
        }

        // Sales (debit — increases balance)
        var sales = conn.Query<Sale>(@"
            SELECT * FROM sales
            WHERE customer_id = @cid AND date(sale_date) BETWEEN @from AND @to AND status_id = 1
            ORDER BY sale_date", new { cid = customerId, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") });

        // Phase BI Plus v15: also fetch per-sale line items so the CustomerDetailView
        // can show WHAT the customer bought (quantity + rate per item). Bulk-load
        // all items for the sales in one query, group by SaleId, avoid N+1.
        var saleIds = sales.Select(s => s.Id).ToList();
        var itemsBySaleId = new Dictionary<int, List<LedgerEntryItem>>();
        if (saleIds.Count > 0)
        {
            var allItems = conn.Query<(int SaleId, string ItemName, string? Color, int? GradeId, string Unit, decimal Quantity, decimal SaleRate, decimal? LineTotal)>(@"
                SELECT sale_id AS SaleId, item_name AS ItemName, color AS Color,
                       grade_id AS GradeId, unit AS Unit,
                       quantity AS Quantity, sale_rate AS SaleRate,
                       line_total AS LineTotal
                FROM sale_items
                WHERE sale_id IN @ids
                ORDER BY sale_id, sequence",
                new { ids = saleIds });
            foreach (var it in allItems)
            {
                if (!itemsBySaleId.TryGetValue(it.SaleId, out var list))
                {
                    list = new List<LedgerEntryItem>();
                    itemsBySaleId[it.SaleId] = list;
                }
                list.Add(new LedgerEntryItem
                {
                    ItemName = it.ItemName,
                    Color = it.Color,
                    Grade = it.GradeId == null ? null : (it.GradeId == 1 ? "A" : "B"),
                    Unit = it.Unit,
                    Quantity = it.Quantity,
                    Rate = it.SaleRate,
                    LineTotal = it.LineTotal ?? (it.Quantity * it.SaleRate)
                });
            }
        }

        foreach (var s in sales)
        {
            entries.Add(new LedgerEntry
            {
                Id = s.Id,  // Phase BI Plus v15: needed for the items-detail panel
                Date = s.SaleDate,
                DocumentType = "Sale",
                DocumentRef = s.BillNumber,
                Debit = s.BalanceDue,  // only the unpaid portion
                Notes = s.Notes,
                Items = itemsBySaleId.TryGetValue(s.Id, out var its) ? its : new List<LedgerEntryItem>()
            });
        }

        // Payments (credit — decreases balance)
        var payments = conn.Query<CustomerPayment>(@"
            SELECT * FROM customer_payments
            WHERE customer_id = @cid AND date(payment_date) BETWEEN @from AND @to
            ORDER BY payment_date", new { cid = customerId, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") });

        foreach (var p in payments)
        {
            entries.Add(new LedgerEntry
            {
                Date = p.PaymentDate,
                DocumentType = "Payment",
                DocumentRef = p.ReceiptNumber,
                Credit = p.Amount,
                Notes = p.Notes
            });
        }

        // Bad debts (Q7: write-off as credit)
        var badDebts = conn.Query<BadDebt>(@"
            SELECT * FROM bad_debts
            WHERE customer_id = @cid AND date(write_off_date) BETWEEN @from AND @to
            ORDER BY write_off_date", new { cid = customerId, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") });

        foreach (var bd in badDebts)
        {
            entries.Add(new LedgerEntry
            {
                Date = bd.WriteOffDate,
                DocumentType = "Bad Debt",
                DocumentRef = "BD-" + bd.Id,
                Credit = bd.Amount,
                Notes = bd.Reason
            });
        }

        // Phase BI Plus v20: manual khata items (typed directly on customer page).
        // These are NOT invoices but DO add to the customer's debt. Show them as
        // ledger entries with DocumentType="Khata Item" so they appear in the
        // date-range table and contribute to TotalPurchased / TotalItemsPurchased.
        var khataItems = conn.Query<CustomerKhataItem>(@"
            SELECT * FROM customer_khata_items
            WHERE customer_id = @cid AND date(entry_date) BETWEEN @from AND @to AND business_unit_id = @bu
            ORDER BY entry_date", new { cid = customerId, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), bu = ActiveBusinessId });

        foreach (var ki in khataItems)
        {
            entries.Add(new LedgerEntry
            {
                Id = ki.Id,
                Date = ki.EntryDate,
                DocumentType = "Khata Item",
                DocumentRef = "KI-" + ki.Id,
                Debit = ki.LineTotal,
                Notes = string.IsNullOrWhiteSpace(ki.Notes)
                    ? $"{ki.ItemName} × {ki.Quantity:N0} @ Rs.{ki.Rate:N2} (Grade: {ki.Grade ?? "—"})"
                    : ki.Notes,
                Items = new List<LedgerEntryItem>
                {
                    new LedgerEntryItem
                    {
                        ItemName = ki.ItemName,
                        Grade = ki.Grade,
                        Unit = ki.Unit,
                        Quantity = ki.Quantity,
                        Rate = ki.Rate,
                        LineTotal = ki.LineTotal
                    }
                }
            });
        }

        // Sort + running balance
        entries = entries.OrderBy(e => e.Date).ToList();
        decimal running = 0;
        foreach (var e in entries)
        {
            running += e.Debit - e.Credit;
            e.RunningBalance = running;
        }
        return entries;
    }

    public IEnumerable<FridayRecoveryItem> GetFridayRecoveryList()
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT
                c.id AS CustomerId, c.name AS CustomerName, c.phone AS Phone,
                COALESCE((
                    c.opening_balance
                    + COALESCE((SELECT SUM(s.balance_due) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                    - COALESCE((SELECT SUM(p.amount) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu), 0)
                    - COALESCE((SELECT SUM(bd.amount) FROM bad_debts bd WHERE bd.customer_id = c.id AND bd.business_unit_id = @bu), 0)
                ), 0) AS Balance,
                (SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu) AS LastPaymentDate,
                CAST(julianday('now') - julianday((SELECT MAX(p.payment_date) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu)) AS INTEGER) AS DaysSinceLastPayment
            FROM customers c
            WHERE c.is_inactive = 0
              AND c.payment_cycle_id = 2
              AND c.business_unit_id = @bu
              AND COALESCE((
                    c.opening_balance
                    + COALESCE((SELECT SUM(s.balance_due) FROM sales s WHERE s.customer_id = c.id AND s.status_id = 1 AND s.business_unit_id = @bu), 0)
                    - COALESCE((SELECT SUM(p.amount) FROM customer_payments p WHERE p.customer_id = c.id AND p.business_unit_id = @bu), 0)
                    - COALESCE((SELECT SUM(bd.amount) FROM bad_debts bd WHERE bd.customer_id = c.id AND bd.business_unit_id = @bu), 0)
                ), 0) > 0
            ORDER BY Balance DESC";
        return conn.Query<FridayRecoveryItem>(sql, new { bu = ActiveBusinessId });
    }

    public IEnumerable<TopCustomerBalance> GetTopByBalance(int top = 5)
    {
        var all = GetWithBalances()
            .Where(c => c.CurrentBalance > 0)
            .OrderByDescending(c => c.CurrentBalance)
            .Take(top)
            .Select(c => new TopCustomerBalance
            {
                CustomerId = c.Id,
                CustomerName = c.Name,
                Balance = c.CurrentBalance,
                StatusId = c.StatusId
            });
        return all;
    }

    public IEnumerable<AgingBucket> GetAgingReport(int overdueDays = 30)
    {
        var all = GetWithBalances().Where(c => c.CurrentBalance > 0).ToList();
        var buckets = new[]
        {
            new AgingBucket { Bucket = "Current" },
            new AgingBucket { Bucket = "1-30" },
            new AgingBucket { Bucket = "31-60" },
            new AgingBucket { Bucket = "61-90" },
            new AgingBucket { Bucket = "90+" }
        };

        foreach (var c in all)
        {
            int days = c.DaysSinceLastPayment ?? 0;
            string bucket = days switch
            {
                <= 0 => "Current",
                <= 30 => "1-30",
                <= 60 => "31-60",
                <= 90 => "61-90",
                _ => "90+"
            };
            var b = buckets.First(x => x.Bucket == bucket);
            b.CustomerCount++;
            b.TotalAmount += c.CurrentBalance;
        }
        return buckets;
    }

    public int RecordPayment(CustomerPayment payment)
    {
        using var conn = _db.OpenConnection();
        var nextNum = GetNextReceiptNumber(conn);
        payment.ReceiptNumber = nextNum;
        payment.CreatedAt = DateTime.UtcNow;

        // Phase AY: stamp the payment with the active business so the
        // customer_payments.business_unit_id filter in GetWithBalances
        // doesn't drop it (and so it doesn't leak into the other business).
        var sql = @"
            INSERT INTO customer_payments (receipt_number, payment_date, customer_id, amount, payment_method_id, cheque_number, cheque_date, cheque_clear_date, is_cheque_cleared, notes, business_unit_id, created_at)
            VALUES (@ReceiptNumber, @PaymentDate, @CustomerId, @Amount, @PaymentMethodId, @ChequeNumber, @ChequeDate, @ChequeClearDate, @IsChequeCleared, @Notes, @BusinessUnitId, datetime('now'));
            SELECT last_insert_rowid();";
        return conn.ExecuteScalar<int>(sql, new
        {
            payment.ReceiptNumber, payment.PaymentDate, payment.CustomerId,
            payment.Amount, payment.PaymentMethodId, payment.ChequeNumber,
            payment.ChequeDate, payment.ChequeClearDate, payment.IsChequeCleared,
            payment.Notes,
            BusinessUnitId = ActiveBusinessId
        });
    }

    public int RecordBadDebt(int customerId, decimal amount, string reason, int businessUnitId)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // Q7: bad debt = real P&L expense, customer marked inactive, balance zeroed
        var nextBdNum = GetNextBadDebtNumber(conn, tx);
        var sql = @"
            INSERT INTO bad_debts (customer_id, write_off_date, amount, reason, business_unit_id, created_at)
            VALUES (@cid, datetime('now'), @amt, @reason, @bu, datetime('now'))";
        var id = conn.Execute(sql, new { cid = customerId, amt = amount, reason, bu = businessUnitId }, tx);

        // Mark customer inactive so they drop off Friday list
        conn.Execute("UPDATE customers SET is_inactive = 1, updated_at = datetime('now') WHERE id = @id AND business_unit_id = @bu",
            new { id = customerId, bu = businessUnitId }, tx);

        // Bump sequence
        conn.Execute("UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'BAD_DEBT'",
            transaction: tx);

        tx.Commit();
        return id;
    }

    /// <summary>Phase Z: BadDebt-typed overload. Delegates to the positional overload.</summary>
    int ICustomerRepository.RecordBadDebt(ALBARQ.Core.Models.BadDebt badDebt)
    {
        return RecordBadDebt(badDebt.CustomerId, badDebt.Amount, badDebt.Reason ?? "", badDebt.BusinessUnitId);
    }

    private string GetNextReceiptNumber(IDbConnection conn)
    {
        var n = conn.ExecuteScalar<long>("UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'CUSTOMER_PAYMENT'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'CUSTOMER_PAYMENT';");
        return $"R-{n:D6}";
    }

    private long GetNextBadDebtNumber(IDbConnection conn, IDbTransaction tx)
    {
        return conn.ExecuteScalar<long>("UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'BAD_DEBT'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'BAD_DEBT';", transaction: tx);
    }
}
