using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

/// <summary>
/// Phase AW: cash ledger repository implementation. One row per logged cash
/// movement (Inflow or Outflow). The BalanceSheetService sums the column
/// to compute real Cash in Hand.
///
/// StockHistoryRepository / Phase B17 had the lesson: explicit out-params
/// make restore scenarios explicit. We don't have a restore flow here
/// (cash_ledger entries can be Voided via Delete) so plain CRUD is enough.
/// </summary>
public class CashLedgerRepository : ICashLedgerRepository
{
    private readonly DbContext _db;
    // Phase AY (V14): cash_ledger already has business_unit_id (V12) but the
    // read methods (GetAll / GetByDateRange / GetCashPosition) weren't filtering
    // on it. The Balance Sheet's "Cash in Hand" was mixing both businesses.
    // Insert/Update already stamp @BusinessUnitId from the entity, so writes
    // were correct; the bug was purely in reads.
    private readonly IWaterTanksService _businessUnits;

    public CashLedgerRepository(DbContext db, IWaterTanksService businessUnits)
    {
        _db = db;
        _businessUnits = businessUnits;
    }

    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public int Insert(CashLedgerEntry entity)
    {
        // Entity already carries BusinessUnitId (caller stamps it).
        // Fall back to active business if the caller forgot.
        if (entity.BusinessUnitId == 0)
            entity.BusinessUnitId = ActiveBusinessId;
        using var conn = _db.OpenConnection();
        return conn.ExecuteScalar<int>(@"
            INSERT INTO cash_ledger (entry_date, entry_type_id, direction, amount, description,
                                     customer_id, supplier_id, expense_id,
                                     business_unit_id, notes, created_at)
            VALUES (@EntryDate, @EntryTypeId, @Direction, @Amount, @Description,
                    @CustomerId, @SupplierId, @ExpenseId,
                    @BusinessUnitId, @Notes, datetime('now'));
            SELECT last_insert_rowid();", entity);
    }

    public bool Update(CashLedgerEntry entity)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(@"
            UPDATE cash_ledger SET
                entry_date = @EntryDate, entry_type_id = @EntryTypeId, direction = @Direction,
                amount = @Amount, description = @Description,
                customer_id = @CustomerId, supplier_id = @SupplierId, expense_id = @ExpenseId,
                business_unit_id = @BusinessUnitId, notes = @Notes
            WHERE id = @Id AND business_unit_id = @bu",
            new { entity.Id, entity.EntryDate, entity.EntryTypeId, entity.Direction,
                  entity.Amount, entity.Description, entity.CustomerId, entity.SupplierId,
                  entity.ExpenseId, entity.BusinessUnitId, entity.Notes,
                  bu = ActiveBusinessId }) > 0;
    }

    public bool Delete(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "DELETE FROM cash_ledger WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId }) > 0;
    }

    public CashLedgerEntry? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.QueryFirstOrDefault<CashLedgerEntry>(
            "SELECT * FROM cash_ledger WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId });
    }

    public IEnumerable<CashLedgerEntry> GetAll()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<CashLedgerEntry>(
            "SELECT * FROM cash_ledger WHERE business_unit_id = @bu ORDER BY entry_date DESC, id DESC",
            new { bu = ActiveBusinessId }).ToList();
    }

    public IEnumerable<CashLedgerEntry> GetByDateRange(DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        return conn.Query<CashLedgerEntry>(@"
            SELECT * FROM cash_ledger
            WHERE business_unit_id = @bu
              AND date(entry_date) BETWEEN @from AND @to
            ORDER BY entry_date DESC, id DESC",
            new { bu = ActiveBusinessId,
                  from = from.ToString("yyyy-MM-dd"),
                  to = to.ToString("yyyy-MM-dd") }).ToList();
    }

    public CashPosition GetCashPosition(DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        // Opening cash balance lives in the settings table (key-value store).
        // One-time value the user enters during first launch / Settings.
        var openingRaw = conn.QueryFirstOrDefault<string>(
            "SELECT value FROM settings WHERE key = 'opening_cash_balance'");
        decimal opening = 0m;
        if (!string.IsNullOrWhiteSpace(openingRaw))
            decimal.TryParse(openingRaw, out opening);

        // Period totals — Direction is denormalized (1=In, 0=Out) so SUM is fast.
        // Phase AY: filter by business_unit_id so Cash in Hand reflects only
        // the active business's cash movements.
        var period = conn.QueryFirstOrDefault<(decimal Inflows, decimal Outflows, int Count, string? FirstDate, string? LastDate)>(@"
            SELECT
                COALESCE(SUM(CASE WHEN direction = 1 THEN amount ELSE 0 END), 0) AS Inflows,
                COALESCE(SUM(CASE WHEN direction = 0 THEN amount ELSE 0 END), 0) AS Outflows,
                COUNT(*) AS Count,
                MIN(entry_date) AS FirstDate,
                MAX(entry_date) AS LastDate
            FROM cash_ledger
            WHERE business_unit_id = @bu
              AND date(entry_date) BETWEEN @from AND @to",
            new { bu = ActiveBusinessId,
                  from = from.ToString("yyyy-MM-dd"),
                  to = to.ToString("yyyy-MM-dd") });

        return new CashPosition
        {
            OpeningBalance = opening,
            PeriodInflows = period.Inflows,
            PeriodOutflows = period.Outflows,
            PeriodEntryCount = period.Count,
            FirstEntryDate = !string.IsNullOrEmpty(period.FirstDate)
                ? DateTime.Parse(period.FirstDate) : null,
            LastEntryDate = !string.IsNullOrEmpty(period.LastDate)
                ? DateTime.Parse(period.LastDate) : null,
        };
    }
}