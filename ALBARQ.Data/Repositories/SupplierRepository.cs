using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class SupplierRepository : ISupplierRepository
{
    private readonly DbContext _db;
    // Phase AY (V14): suppliers are now partitioned by business_unit_id.
    // Same fix as CustomerRepository — every read/write is stamped with @bu
    // so the Balance Sheet + Reports view stops mixing the two businesses.
    private readonly IWaterTanksService _businessUnits;

    public SupplierRepository(DbContext db, IWaterTanksService businessUnits)
    {
        _db = db;
        _businessUnits = businessUnits;
    }

    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public Supplier? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.QueryFirstOrDefault<Supplier>(
            "SELECT * FROM suppliers WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId });
    }

    public IEnumerable<Supplier> GetAll()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Supplier>(
            "SELECT * FROM suppliers WHERE is_inactive = 0 AND business_unit_id = @bu ORDER BY name",
            new { bu = ActiveBusinessId });
    }

    public IEnumerable<Supplier> GetWithBalances()
    {
        using var conn = _db.OpenConnection();
        // Q12: payables = purchases - payments
        // Phase 4: also expose TotalPurchased + TotalPaid so the VM can compute
        // the Paid/Unpaid/Partial status without round-tripping.
        // Phase AY: business-partitioned; purchases + payments subqueries also
        // filter on @bu so cross-business purchases don't leak into the balance.
        var sql = @"
            SELECT
                s.*,
                COALESCE((
                    s.opening_balance
                    + COALESCE((SELECT SUM(p.grand_total) FROM purchases p WHERE p.supplier_id = s.id AND p.status_id = 1 AND p.business_unit_id = @bu), 0)
                    - COALESCE((SELECT SUM(sp.amount) FROM supplier_payments sp WHERE sp.supplier_id = s.id AND sp.business_unit_id = @bu), 0)
                ), 0) AS CurrentBalance,
                (s.opening_balance + COALESCE((SELECT SUM(p.grand_total) FROM purchases p WHERE p.supplier_id = s.id AND p.status_id = 1 AND p.business_unit_id = @bu), 0)) AS TotalPurchased,
                COALESCE((SELECT SUM(sp.amount) FROM supplier_payments sp WHERE sp.supplier_id = s.id AND sp.business_unit_id = @bu), 0) AS TotalPaid,
                (SELECT MAX(sp.payment_date) FROM supplier_payments sp WHERE sp.supplier_id = s.id AND sp.business_unit_id = @bu) AS LastPaymentDate,
                CAST(julianday('now') - julianday((SELECT MAX(sp.payment_date) FROM supplier_payments sp WHERE sp.supplier_id = s.id AND sp.business_unit_id = @bu)) AS INTEGER) AS DaysSinceLastPayment
            FROM suppliers s
            WHERE s.is_inactive = 0
              AND s.business_unit_id = @bu
            ORDER BY s.name";
        return conn.Query<Supplier>(sql, new { bu = ActiveBusinessId });
    }

    public Supplier? GetWithBalance(int id) => GetWithBalances().FirstOrDefault(s => s.Id == id);

    public int Insert(Supplier entity)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            INSERT INTO suppliers (name, phone, address, ntn, gstin, state, payment_terms_days, opening_balance, is_inactive, notes, business_unit_id, created_at, updated_at)
            VALUES (@Name, @Phone, @Address, @Ntn, @Gstin, @State, @PaymentTermsDays, @OpeningBalance, @IsInactive, @Notes, @BusinessUnitId, datetime('now'), datetime('now'));
            SELECT last_insert_rowid();";
        var newId = conn.ExecuteScalar<int>(sql, new
        {
            entity.Name,
            entity.Phone,
            entity.Address,
            Ntn = entity.NTN,
            Gstin = entity.GSTIN,
            entity.State,
            entity.PaymentTermsDays,
            entity.OpeningBalance,
            entity.IsInactive,
            entity.Notes,
            BusinessUnitId = ActiveBusinessId
        });
        // Phase BI Plus v20: set entity.Id so callers (ResolveSupplier) can
        // use the new supplier's ID without an extra roundtrip.
        entity.Id = newId;
        return newId;
    }

    public bool Update(Supplier entity)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(@"
            UPDATE suppliers SET
                name = @Name, phone = @Phone, address = @Address, ntn = @Ntn,
                gstin = @Gstin, state = @State,
                payment_terms_days = @PaymentTermsDays, opening_balance = @OpeningBalance,
                is_inactive = @IsInactive, notes = @Notes, updated_at = datetime('now')
            WHERE id = @Id AND business_unit_id = @bu", new
        {
            entity.Id,
            entity.Name,
            entity.Phone,
            entity.Address,
            Ntn = entity.NTN,
            Gstin = entity.GSTIN,
            entity.State,
            entity.PaymentTermsDays,
            entity.OpeningBalance,
            entity.IsInactive,
            entity.Notes,
            bu = ActiveBusinessId
        }) > 0;
    }

    public bool Delete(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "UPDATE suppliers SET is_inactive = 1, updated_at = datetime('now') WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId }) > 0;
    }

    /// <summary>Phase Z: restore from trash (UPSERT preserving original id).</summary>
    public bool Restore(int originalId, Supplier entity)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            INSERT INTO suppliers (id, name, phone, address, ntn, gstin, state, payment_terms_days,
                opening_balance, is_inactive, notes, business_unit_id, created_at, updated_at)
            VALUES (@Id, @Name, @Phone, @Address, @Ntn, @Gstin, @State, @PaymentTermsDays,
                @OpeningBalance, 0, @Notes, @BusinessUnitId, @CreatedAt, datetime('now'))
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name, phone = excluded.phone, address = excluded.address,
                ntn = excluded.ntn, gstin = excluded.gstin, state = excluded.state,
                payment_terms_days = excluded.payment_terms_days,
                opening_balance = excluded.opening_balance,
                is_inactive = 0, notes = excluded.notes,
                updated_at = datetime('now');";
        return conn.Execute(sql, new
        {
            Id = originalId,
            entity.Name, entity.Phone, entity.Address, Ntn = entity.NTN,
            Gstin = entity.GSTIN, entity.State,
            entity.PaymentTermsDays, entity.OpeningBalance,
            entity.Notes, entity.CreatedAt,
            BusinessUnitId = ActiveBusinessId
        }) > 0;
    }

    public IEnumerable<LedgerEntry> GetLedger(int supplierId, DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        var sup = GetById(supplierId);
        if (sup == null) return new List<LedgerEntry>();

        var entries = new List<LedgerEntry>();

        if (sup.OpeningBalance != 0)
        {
            entries.Add(new LedgerEntry
            {
                Date = from.AddDays(-1),
                DocumentType = "Opening",
                DocumentRef = "OB",
                Debit = sup.OpeningBalance > 0 ? sup.OpeningBalance : 0,
                Credit = sup.OpeningBalance < 0 ? -sup.OpeningBalance : 0
            });
        }

        var purchases = conn.Query<Purchase>(@"
            SELECT * FROM purchases
            WHERE supplier_id = @sid AND date(purchase_date) BETWEEN @from AND @to AND status_id = 1
            ORDER BY purchase_date", new { sid = supplierId, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") });

        foreach (var p in purchases)
        {
            entries.Add(new LedgerEntry
            {
                Date = p.PurchaseDate,
                DocumentType = "Purchase",
                DocumentRef = p.BillNumber,
                Debit = p.GrandTotal
            });
        }

        var payments = conn.Query<SupplierPayment>(@"
            SELECT * FROM supplier_payments
            WHERE supplier_id = @sid AND date(payment_date) BETWEEN @from AND @to
            ORDER BY payment_date", new { sid = supplierId, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd") });

        foreach (var p in payments)
        {
            entries.Add(new LedgerEntry
            {
                Date = p.PaymentDate,
                DocumentType = "Payment",
                DocumentRef = p.VoucherNumber,
                Credit = p.Amount
            });
        }

        entries = entries.OrderBy(e => e.Date).ToList();
        decimal running = 0;
        foreach (var e in entries)
        {
            running += e.Debit - e.Credit;
            e.RunningBalance = running;
        }
        return entries;
    }

    public int RecordPayment(SupplierPayment payment)
    {
        using var conn = _db.OpenConnection();
        var n = conn.ExecuteScalar<long>("UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'SUPPLIER_PAYMENT'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'SUPPLIER_PAYMENT';");
        payment.VoucherNumber = $"V-{n:D6}";
        payment.CreatedAt = DateTime.UtcNow;

        // Phase AY: stamp the payment with the active business so the
        // supplier_payments.business_unit_id filter in GetWithBalances
        // doesn't drop it (and so it doesn't leak into the other business).
        var sql = @"
            INSERT INTO supplier_payments (voucher_number, payment_date, supplier_id, amount, payment_method_id, cheque_number, cheque_date, notes, business_unit_id, created_at)
            VALUES (@VoucherNumber, @PaymentDate, @SupplierId, @Amount, @PaymentMethodId, @ChequeNumber, @ChequeDate, @Notes, @BusinessUnitId, datetime('now'));
            SELECT last_insert_rowid();";
        return conn.ExecuteScalar<int>(sql, new
        {
            payment.VoucherNumber, payment.PaymentDate, payment.SupplierId,
            payment.Amount, payment.PaymentMethodId, payment.ChequeNumber,
            payment.ChequeDate, payment.Notes,
            BusinessUnitId = ActiveBusinessId
        });
    }
}
