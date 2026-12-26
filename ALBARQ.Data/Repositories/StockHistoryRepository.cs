using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

/// <summary>
/// FR-INV-007: stock ledger. Every change to stock_qty_a / stock_qty_b
/// is logged here so the user can trace running balance per item.
/// </summary>
public interface IStockHistoryRepository
{
    /// <summary>Append a ledger entry. Pass the connection/transaction if the caller is inside a tx.</summary>
    void Log(int itemId, int gradeId, decimal changeQty, decimal newQty,
             string refType, int? refId, string? refNumber, string? reason,
             System.Data.IDbConnection? externalConn = null, System.Data.IDbTransaction? externalTx = null);

    /// <summary>Full history for an item, newest first.</summary>
    IEnumerable<StockHistoryEntry> GetByItem(int itemId, int? gradeId = null, int limit = 200);
}

public class StockHistoryRepository : IStockHistoryRepository
{
    private readonly DbContext _db;

    public StockHistoryRepository(DbContext db) => _db = db;

    public void Log(int itemId, int gradeId, decimal changeQty, decimal newQty,
                    string refType, int? refId, string? refNumber, string? reason,
                    System.Data.IDbConnection? externalConn = null,
                    System.Data.IDbTransaction? externalTx = null)
    {
        const string sql = @"
            INSERT INTO stock_history
              (item_id, grade_id, change_qty, new_qty, ref_type, ref_id, ref_number, reason, created_at)
            VALUES
              (@ItemId, @GradeId, @ChangeQty, @NewQty, @RefType, @RefId, @RefNumber, @Reason, datetime('now'))";
        var args = new
        {
            ItemId = itemId,
            GradeId = gradeId,
            ChangeQty = changeQty,
            NewQty = newQty,
            RefType = refType,
            RefId = refId,
            RefNumber = refNumber,
            Reason = reason
        };

        if (externalConn != null)
        {
            externalConn.Execute(sql, args, externalTx);
            return;
        }

        using var conn = _db.OpenConnection();
        conn.Execute(sql, args);
    }

    public IEnumerable<StockHistoryEntry> GetByItem(int itemId, int? gradeId = null, int limit = 200)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT id AS Id, item_id AS ItemId, grade_id AS GradeId,
                   change_qty AS ChangeQty, new_qty AS NewQty,
                   ref_type AS RefType, ref_id AS RefId, ref_number AS RefNumber,
                   reason AS Reason, created_at AS CreatedAt
            FROM stock_history
            WHERE item_id = @itemId"
            + (gradeId.HasValue ? " AND grade_id = @gradeId" : "")
            + " ORDER BY created_at DESC, id DESC LIMIT @limit";
        return conn.Query<StockHistoryEntry>(sql, new { itemId, gradeId, limit });
    }
}

/// <summary>FR-INV-008: per-item cost-price snapshot for the line chart.</summary>
public interface IPriceHistoryRepository
{
    void Log(int itemId, int gradeId, decimal weightedCost, decimal stockQty,
             string refType, int? refId, string? refNumber,
             System.Data.IDbConnection? externalConn = null,
             System.Data.IDbTransaction? externalTx = null);

    IEnumerable<PriceHistoryEntry> GetByItem(int itemId, int? gradeId = null, int limit = 200);
}

public class PriceHistoryRepository : IPriceHistoryRepository
{
    private readonly DbContext _db;
    public PriceHistoryRepository(DbContext db) => _db = db;

    public void Log(int itemId, int gradeId, decimal weightedCost, decimal stockQty,
                    string refType, int? refId, string? refNumber,
                    System.Data.IDbConnection? externalConn = null,
                    System.Data.IDbTransaction? externalTx = null)
    {
        const string sql = @"
            INSERT INTO price_history
              (item_id, grade_id, weighted_cost, stock_qty, ref_type, ref_id, ref_number, created_at)
            VALUES
              (@ItemId, @GradeId, @WeightedCost, @StockQty, @RefType, @RefId, @RefNumber, datetime('now'))";
        var args = new
        {
            ItemId = itemId,
            GradeId = gradeId,
            WeightedCost = weightedCost,
            StockQty = stockQty,
            RefType = refType,
            RefId = refId,
            RefNumber = refNumber
        };

        if (externalConn != null)
        {
            externalConn.Execute(sql, args, externalTx);
            return;
        }
        using var conn = _db.OpenConnection();
        conn.Execute(sql, args);
    }

    public IEnumerable<PriceHistoryEntry> GetByItem(int itemId, int? gradeId = null, int limit = 200)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            SELECT id AS Id, item_id AS ItemId, grade_id AS GradeId,
                   weighted_cost AS WeightedCost, stock_qty AS StockQty,
                   ref_type AS RefType, ref_id AS RefId, ref_number AS RefNumber,
                   created_at AS CreatedAt
            FROM price_history
            WHERE item_id = @itemId"
            + (gradeId.HasValue ? " AND grade_id = @gradeId" : "")
            + " ORDER BY created_at ASC, id ASC LIMIT @limit";
        return conn.Query<PriceHistoryEntry>(sql, new { itemId, gradeId, limit });
    }
}
