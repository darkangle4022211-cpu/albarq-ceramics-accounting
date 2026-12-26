using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data;
using ALBARQ.Data.Repositories;
using Dapper;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// FR-EXP-004: recurring expense processor.
///
/// When the app starts (or on a daily timer), scans all active recurring
/// expenses and posts any missing occurrences since LastProcessedDate.
/// Pattern: Daily, Weekly (every 7 days), Monthly (same day-of-month).
///
/// Stops posting if RecurrenceEndDate is set and the next due date would
/// exceed it.
/// </summary>
public interface IRecurringExpenseService
{
    /// <summary>Process all recurring expenses and post any missed occurrences up to today.</summary>
    /// <returns>Number of new expense rows inserted.</returns>
    int ProcessAll();
}

public class RecurringExpenseService : IRecurringExpenseService
{
    private readonly DbContext _db;
    private readonly IExpenseRepository _expenses;
    private readonly ILogger<RecurringExpenseService> _log;

    public RecurringExpenseService(
        DbContext db,
        IExpenseRepository expenses,
        ILogger<RecurringExpenseService> log)
    {
        _db = db;
        _expenses = expenses;
        _log = log;
    }

    public int ProcessAll()
    {
        var templates = _expenses.GetRecurringTemplates().ToList();
        if (templates.Count == 0) return 0;

        int totalPosted = 0;
        var today = DateTime.UtcNow.Date;

        foreach (var t in templates)
        {
            try
            {
                totalPosted += ProcessOne(t, today);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Recurring expense {Id} ({Description}) failed to process", t.Id, t.Description);
            }
        }

        if (totalPosted > 0)
            _log.LogInformation("Recurring expense processor posted {Count} new entries", totalPosted);

        return totalPosted;
    }

    private int ProcessOne(Expense template, DateTime today)
    {
        if (string.IsNullOrEmpty(template.RecurrencePattern))
            return 0;

        // The "next due date" starts from the template's own expense date
        // (or the last-processed date + interval).
        var anchor = template.LastProcessedDate ?? template.ExpenseDate.Date;
        var posted = 0;
        var due = NextDueDate(anchor, template.RecurrencePattern);

        _log.LogInformation("ProcessOne: id={Id} desc={Desc} pattern={Pat} anchor={Anchor:D} firstDue={Due:D} today={Today:D}",
            template.Id, template.Description, template.RecurrencePattern, anchor, due, today);

        while (due <= today)
        {
            // Honour the end date — if RecurrenceEndDate is set and this occurrence
            // would land past it, stop.
            if (template.RecurrenceEndDate.HasValue && due > template.RecurrenceEndDate.Value.Date)
                break;

            // Don't double-post if a row with the same date+description+amount already exists.
            // (idempotency guard)
            if (!AlreadyPostedFor(template, due))
            {
                PostOccurrence(template, due);
                posted++;
            }
            due = NextDueDate(due, template.RecurrencePattern);
        }

        if (posted > 0)
            _expenses.UpdateLastProcessedDate(template.Id, today);

        return posted;
    }

    private DateTime NextDueDate(DateTime from, string pattern)
    {
        return pattern?.Trim().ToLowerInvariant() switch
        {
            "daily" => from.AddDays(1),
            "weekly" => from.AddDays(7),
            "monthly" => from.AddMonths(1),
            _ => from.AddMonths(1)   // safe default
        };
    }

    private bool AlreadyPostedFor(Expense template, DateTime due)
    {
        using var conn = _db.OpenConnection();
        var count = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM expenses WHERE is_recurring = 1 AND is_deleted = 0 AND description = @d AND amount = @a AND date(expense_date) = @dt",
            new { d = template.Description, a = template.Amount, dt = due.ToString("yyyy-MM-dd") });
        return count > 0;
    }

    private void PostOccurrence(Expense template, DateTime when)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        try
        {
            // Allocate a new voucher number from the sequence
            var seq = conn.ExecuteScalar<long>(
                "UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'EXPENSE'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'EXPENSE';",
                transaction: tx);
            var voucher = $"E-{seq:D6}";

            conn.Execute(@"
                INSERT INTO expenses
                  (voucher_number, expense_date, category_id, amount, description,
                   truck_id, purchase_id, is_recurring, recurrence_pattern, recurrence_end_date,
                   business_unit_id, notes, created_at, last_processed_date)
                VALUES
                  (@voucher, @when, @cat, @amt, @desc,
                   @truck, @purchase, 1, @pat, @end,
                   @bu, @notes, datetime('now'), @when)",
                new
                {
                    voucher,
                    when = when.ToString("yyyy-MM-dd HH:mm:ss"),
                    cat = template.CategoryId,
                    amt = template.Amount,
                    desc = template.Description,
                    truck = template.TruckId,
                    purchase = template.PurchaseId,
                    pat = template.RecurrencePattern,
                    end = template.RecurrenceEndDate?.ToString("yyyy-MM-dd"),
                    bu = template.BusinessUnitId,
                    notes = (template.Notes ?? "") + $" [auto-posted from #{template.Id}]"
                },
                transaction: tx);

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }
}
