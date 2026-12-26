using System;
using System.Collections.Generic;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class ExpenseRepository : IExpenseRepository
{
    private readonly DbContext _db;
    // Phase B3: every expense and bad-debt row is stamped with the active business.
    // The expense P&L line on the dashboard pulls from this table — a stray row
    // from the other business would corrupt the per-tenant P&L.
    private readonly IWaterTanksService _businessUnits;

    public ExpenseRepository(DbContext db, IWaterTanksService businessUnits)
    {
        _db = db;
        _businessUnits = businessUnits;
    }

    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public int Insert(Expense expense)
    {
        using var conn = _db.OpenConnection();
        var n = conn.ExecuteScalar<long>(
            "UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'EXPENSE'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'EXPENSE';");
        expense.VoucherNumber = $"E-{n:D6}";
        expense.CreatedAt = DateTime.UtcNow;
        // Phase B3: always stamp with active business, regardless of caller input.
        expense.BusinessUnitId = ActiveBusinessId;

        var sql = @"
            INSERT INTO expenses (voucher_number, expense_date, category_id, amount, description,
                truck_id, purchase_id, is_recurring, recurrence_pattern, recurrence_end_date,
                business_unit_id, notes, created_at)
            VALUES (@VoucherNumber, @ExpenseDate, @CategoryId, @Amount, @Description,
                @TruckId, @PurchaseId, @IsRecurring, @RecurrencePattern, @RecurrenceEndDate,
                @BusinessUnitId, @Notes, datetime('now'));
            SELECT last_insert_rowid();";
        return conn.ExecuteScalar<int>(sql, new
        {
            expense.VoucherNumber, expense.ExpenseDate, expense.CategoryId, expense.Amount, expense.Description,
            expense.TruckId, expense.PurchaseId, expense.IsRecurring, expense.RecurrencePattern, expense.RecurrenceEndDate,
            expense.BusinessUnitId, expense.Notes
        });
    }

    public IEnumerable<Expense> GetAll(DateTime? from, DateTime? to)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: scope by active business. Recurring-expense template fetch and
        // the expense list both pass through here, so both honor the partition.
        // Explicit aliases because Dapper's case-insensitive match still can't bridge
        // "IsRecurring" -> "is_recurring" (the leading I makes the prefix diverge).
        // CRITICAL: expense_date is stored as a full ISO timestamp ("2026-06-11 21:15:00.0000000").
        // A bare "yyyy-MM-dd" parameter compares lexicographically and excludes same-day expenses
        // because "2026-06-11 21:15:00" > "2026-06-11". Wrap with SQLite's date() to compare
        // only the date portion. The trailing +1 day on the upper bound isn't needed because
        // date() returns midnight, so <= matches the whole day.
        var sql = @"SELECT id AS Id, voucher_number AS VoucherNumber, expense_date AS ExpenseDate,
                           category_id AS CategoryId, amount AS Amount, description AS Description,
                           truck_id AS TruckId, purchase_id AS PurchaseId,
                           is_recurring AS IsRecurring, recurrence_pattern AS RecurrencePattern,
                           recurrence_end_date AS RecurrenceEndDate, business_unit_id AS BusinessUnitId,
                           notes AS Notes, created_at AS CreatedAt, is_deleted AS IsDeleted,
                           last_processed_date AS LastProcessedDate
                    FROM expenses
                    WHERE is_deleted = 0 AND business_unit_id = @bu";
        if (from.HasValue) sql += " AND date(expense_date) >= @from";
        if (to.HasValue) sql += " AND date(expense_date) <= @to";
        sql += " ORDER BY expense_date DESC";
        return conn.Query<Expense>(sql, new
        {
            bu = ActiveBusinessId,
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd")
        });
    }

    public IEnumerable<ExpenseBreakdown> GetBreakdown(DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: scope the P&L breakdown by active business.
        var sql = @"
            SELECT category_id AS CategoryId,
                   CASE category_id
                       WHEN 1 THEN 'Mazdoori (Labor)'
                       WHEN 2 THEN 'Parali (Packaging)'
                       WHEN 3 THEN 'Transport'
                       WHEN 4 THEN 'Damaged Goods'
                       WHEN 5 THEN 'Rent'
                       WHEN 6 THEN 'Utilities'
                       WHEN 7 THEN 'Salaries'
                       ELSE 'Other'
                   END AS CategoryName,
                   SUM(amount) AS TotalAmount
             FROM expenses
             WHERE business_unit_id = @bu
               AND is_deleted = 0
               AND date(expense_date) BETWEEN @from AND @to
             GROUP BY category_id
             ORDER BY TotalAmount DESC";
        return conn.Query<ExpenseBreakdown>(sql, new
        {
            bu = ActiveBusinessId,
            from = from.ToString("yyyy-MM-dd"),
            to = to.ToString("yyyy-MM-dd")
        });
    }

    /// <summary>
    /// FR-EXP-006: day-by-day total for the trend line chart. Date('') bucketing matches
    /// the on-disk timestamp string format used in GetAll/GetBreakdown (ISO 'yyyy-MM-dd HH:mm:ss').
    /// Phase B3: scoped to active business.
    /// </summary>
    public IEnumerable<ExpenseDailyTotal> GetDailyTotals(DateTime from, DateTime to)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT date(expense_date) AS Day, SUM(amount) AS TotalAmount
            FROM expenses
            WHERE is_deleted = 0 AND business_unit_id = @bu
              AND date(expense_date) BETWEEN @from AND @to
            GROUP BY date(expense_date)
            ORDER BY Day";
        return conn.Query<ExpenseDailyTotal>(sql, new
        {
            bu = ActiveBusinessId,
            from = from.ToString("yyyy-MM-dd"),
            to = to.ToString("yyyy-MM-dd")
        });
    }

    /// <summary>
    /// Q-locked: delete is reversible — soft-delete (is_deleted=1) and the caller
    /// is expected to dump the entity JSON to TrashService before this call.
    /// Phase B3: scoped to active business.
    /// </summary>
    public bool Delete(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "UPDATE expenses SET is_deleted = 1 WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId }) > 0;
    }

    /// <summary>FR-EXP-004: list all active recurring expense templates. Phase B3: scoped.</summary>
    public IEnumerable<Expense> GetRecurringTemplates()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Expense>(@"
            SELECT id AS Id, voucher_number AS VoucherNumber, expense_date AS ExpenseDate,
                   category_id AS CategoryId, amount AS Amount, description AS Description,
                   truck_id AS TruckId, purchase_id AS PurchaseId,
                   is_recurring AS IsRecurring, recurrence_pattern AS RecurrencePattern,
                   recurrence_end_date AS RecurrenceEndDate, business_unit_id AS BusinessUnitId,
                   notes AS Notes, created_at AS CreatedAt, is_deleted AS IsDeleted,
                   last_processed_date AS LastProcessedDate
            FROM expenses
            WHERE is_recurring = 1 AND is_deleted = 0 AND business_unit_id = @bu
            ORDER BY id", new { bu = ActiveBusinessId });
    }

    /// <summary>FR-EXP-004: bump LastProcessedDate on a recurring template. Phase B3: scoped.</summary>
    public bool UpdateLastProcessedDate(int id, DateTime when)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "UPDATE expenses SET last_processed_date = @when " +
            "WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId, when = when.ToString("yyyy-MM-dd HH:mm:ss") }) > 0;
    }

    /// <summary>
    /// Phase N: full-row update, used by TrashService.Restore to flip
    /// is_deleted back to 0. Updates every user-editable column.
    /// </summary>
    public bool Update(Expense entity)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            @"UPDATE expenses SET
                voucher_number = @VoucherNumber,
                expense_date = @ExpenseDate,
                category_id = @CategoryId,
                amount = @Amount,
                description = @Description,
                truck_id = @TruckId,
                purchase_id = @PurchaseId,
                is_recurring = @IsRecurring,
                recurrence_pattern = @RecurrencePattern,
                recurrence_end_date = @RecurrenceEndDate,
                notes = @Notes,
                is_deleted = @IsDeleted
              WHERE id = @Id AND business_unit_id = @bu",
            new
            {
                entity.Id,
                entity.VoucherNumber,
                ExpenseDate = entity.ExpenseDate.ToString("yyyy-MM-dd HH:mm:ss"),
                entity.CategoryId,
                entity.Amount,
                entity.Description,
                entity.TruckId,
                entity.PurchaseId,
                entity.IsRecurring,
                entity.RecurrencePattern,
                RecurrenceEndDate = entity.RecurrenceEndDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                entity.Notes,
                entity.IsDeleted,
                bu = ActiveBusinessId
            }) > 0;
    }

    /// <summary>Phase Z: restore from trash (UPSERT preserving original id).
    /// Handles both soft-deleted rows (flips is_deleted=0) and hard-deleted
    /// rows (re-inserts with the original id).</summary>
    public bool Restore(int originalId, Expense entity)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            INSERT INTO expenses (id, voucher_number, expense_date, category_id, amount, description,
                truck_id, purchase_id, business_unit_id, is_recurring, recurrence_pattern,
                recurrence_end_date, notes, is_deleted, created_at, updated_at)
            VALUES (@Id, @VoucherNumber, @ExpenseDate, @CategoryId, @Amount, @Description,
                @TruckId, @PurchaseId, @BusinessUnitId, @IsRecurring, @RecurrencePattern,
                @RecurrenceEndDate, @Notes, 0, @CreatedAt, datetime('now'))
            ON CONFLICT(id) DO UPDATE SET
                voucher_number = excluded.voucher_number,
                expense_date = excluded.expense_date,
                category_id = excluded.category_id,
                amount = excluded.amount,
                description = excluded.description,
                truck_id = excluded.truck_id,
                purchase_id = excluded.purchase_id,
                is_recurring = excluded.is_recurring,
                recurrence_pattern = excluded.recurrence_pattern,
                recurrence_end_date = excluded.recurrence_end_date,
                notes = excluded.notes,
                is_deleted = 0,
                updated_at = datetime('now');";
        return conn.Execute(sql, new
        {
            Id = originalId,
            entity.VoucherNumber,
            ExpenseDate = entity.ExpenseDate.ToString("yyyy-MM-dd HH:mm:ss"),
            entity.CategoryId,
            entity.Amount,
            entity.Description,
            entity.TruckId,
            entity.PurchaseId,
            entity.BusinessUnitId,
            entity.IsRecurring,
            entity.RecurrencePattern,
            RecurrenceEndDate = entity.RecurrenceEndDate?.ToString("yyyy-MM-dd HH:mm:ss"),
            entity.Notes,
            entity.CreatedAt
        }) > 0;
    }
}
