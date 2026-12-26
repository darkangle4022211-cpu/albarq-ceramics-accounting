using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class SaleRepository : ISaleRepository
{
    private readonly DbContext _db;
    private readonly IItemRepository _items;
    private readonly IAuditLogRepository _audit;
    private readonly IStockHistoryRepository _stockHistory;
    // Phase B3: every sale is stamped with the active business. The sales
    // register, P&L, today's profit, etc. all derive from this table — if
    // a WaterTanks sale leaked into the Ceramics shell, the daily P&L would
    // mis-attribute revenue.
    private readonly IWaterTanksService _businessUnits;

    public SaleRepository(
        DbContext db,
        IItemRepository items,
        IAuditLogRepository audit,
        IStockHistoryRepository stockHistory,
        IWaterTanksService businessUnits)
    {
        _db = db;
        _items = items;
        _audit = audit;
        _stockHistory = stockHistory;
        _businessUnits = businessUnits;
    }

    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public int Insert(Sale sale)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // Sequence
        var n = conn.ExecuteScalar<long>(
            "UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'SALE'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'SALE';",
            transaction: tx);
        sale.BillNumber = $"S-{n:D6}";
        sale.StatusId = (int)DocumentStatus.Posted;
        sale.CreatedAt = DateTime.UtcNow;
        sale.UpdatedAt = DateTime.UtcNow;
        sale.BalanceDue = sale.Total - sale.AmountPaid;
        // Phase B3: always stamp with active business, regardless of caller input.
        sale.BusinessUnitId = ActiveBusinessId;

        var sql = @"
            INSERT INTO sales (bill_number, sale_date, sale_type_id, customer_id, customer_name,
                subtotal, discount_amount, discount_percent, tax_amount,
                sgst_percent, sgst_amount, cgst_percent, cgst_amount, igst_percent, igst_amount, is_interstate,
                shipping_name, shipping_address, shipping_phone, shipping_state, shipping_gstin,
                total, amount_paid, balance_due,
                payment_method_id, business_unit_id, status_id, notes, created_at, updated_at)
            VALUES (@BillNumber, @SaleDate, @SaleTypeId, @CustomerId, @CustomerName,
                @Subtotal, @DiscountAmount, @DiscountPercent, @TaxAmount,
                @SgstPercent, @SgstAmount, @CgstPercent, @CgstAmount, @IgstPercent, @IgstAmount, @IsInterstate,
                @ShippingName, @ShippingAddress, @ShippingPhone, @ShippingState, @ShippingGstin,
                @Total, @AmountPaid, @BalanceDue,
                @PaymentMethodId, @BusinessUnitId, @StatusId, @Notes, datetime('now'), datetime('now'));
            SELECT last_insert_rowid();";
        var saleId = conn.ExecuteScalar<int>(sql, sale, tx);

        // Q8: snapshot cost at sale time, decrement stock
        var itemSql = @"
            INSERT INTO sale_items (sale_id, item_id, item_name, color, grade_id, quantity, unit, cost_at_sale, sale_rate, line_discount, line_total, line_profit, hsn_code, mrp, sequence)
            VALUES (@SaleId, @ItemId, @ItemName, @Color, @GradeId, @Quantity, @Unit, @CostAtSale, @SaleRate, @LineDiscount, @LineTotal, @LineProfit, @HsnCode, @Mrp, @Sequence)";

        for (int i = 0; i < sale.Items.Count; i++)
        {
            var line = sale.Items[i];
            line.SaleId = saleId;
            line.Sequence = i;
            line.LineTotal = (line.Quantity * line.SaleRate) - line.LineDiscount;
            line.LineProfit = line.LineTotal - (line.Quantity * line.CostAtSale);  // Q8: FROZEN

            conn.Execute(itemSql, line, tx);

            // Decrement stock from the appropriate grade pool (raw SQL, no GetById, share the connection).
            // Phase B3: scope to active business so a WaterTanks sale cannot drain Ceramics stock.
            var col = line.GradeId == 1 ? "stock_qty_a" : "stock_qty_b";
            using (var updCmd = conn.CreateCommand())
            {
                updCmd.Transaction = tx;
                updCmd.CommandText = $"UPDATE items SET {col} = {col} - @qty, updated_at = datetime('now') " +
                                     "WHERE id = @id AND business_unit_id = @bu";
                var pQty = updCmd.CreateParameter(); pQty.ParameterName = "@qty"; pQty.Value = line.Quantity; updCmd.Parameters.Add(pQty);
                var pId = updCmd.CreateParameter(); pId.ParameterName = "@id"; pId.Value = line.ItemId; updCmd.Parameters.Add(pId);
                var pBu = updCmd.CreateParameter(); pBu.ParameterName = "@bu"; pBu.Value = ActiveBusinessId; updCmd.Parameters.Add(pBu);
                updCmd.ExecuteNonQuery();
            }

            // FR-INV-007: log the stock change (sale = -qty). Phase B3: scoped to active business.
            var newStock = line.GradeId == 1
                ? (conn.QueryFirstOrDefault<decimal?>($"SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = line.ItemId, bu = ActiveBusinessId }, tx) ?? 0)
                : (conn.QueryFirstOrDefault<decimal?>($"SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = line.ItemId, bu = ActiveBusinessId }, tx) ?? 0);
            _stockHistory.Log(line.ItemId, line.GradeId, -line.Quantity, newStock,
                "sale", saleId, sale.BillNumber, $"Sold {line.Quantity} {line.Unit} at Rs.{line.SaleRate}",
                conn, tx);
        }

        // Audit (raw SQL to participate in same transaction)
        var auditJson = System.Text.Json.JsonSerializer.Serialize(sale);
        using (var auditCmd = conn.CreateCommand())
        {
            auditCmd.Transaction = tx;
            auditCmd.CommandText = @"INSERT INTO audit_log (timestamp, table_name, record_id, action, new_values_json)
                                    VALUES (datetime('now'), 'sales', @rid, 'INSERT', @json)";
            var pRid = auditCmd.CreateParameter(); pRid.ParameterName = "@rid"; pRid.Value = saleId; auditCmd.Parameters.Add(pRid);
            var pJson = auditCmd.CreateParameter(); pJson.ParameterName = "@json"; pJson.Value = auditJson; auditCmd.Parameters.Add(pJson);
            auditCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return saleId;
    }

    /// <summary>
    /// Phase BI Plus v5: re-save an existing sale. Computes the stock delta by
    /// reversing the old sale's stock contribution (add back what was sold) then
    /// applying the new contribution (deduct). Updates the sales row + replaces
    /// the sale_items rows in one transaction. Customer balance update is the
    /// caller's responsibility (NewSaleViewModel updates it from the SaveAsync
    /// path before calling this).
    /// </summary>
    public int Update(int saleId, Sale sale)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // Load the OLD sale (with its items) so we can reverse its stock contribution.
        var oldItems = conn.Query<SaleItem>(
            @"SELECT id AS Id, sale_id AS SaleId, item_id AS ItemId, item_name AS ItemName,
                     color AS Color, grade_id AS GradeId, quantity AS Quantity, unit AS Unit,
                     cost_at_sale AS CostAtSale, sale_rate AS SaleRate, line_discount AS LineDiscount,
                     line_total AS LineTotal, line_profit AS LineProfit, sequence AS Sequence
              FROM sale_items WHERE sale_id = @saleId ORDER BY sequence",
            new { saleId }, tx).ToList();

        // Step 1: reverse old stock — add back what was sold (positive qty in stock_history).
        foreach (var old in oldItems)
        {
            var col = old.GradeId == 1 ? "stock_qty_a" : "stock_qty_b";
            using (var updCmd = conn.CreateCommand())
            {
                updCmd.Transaction = tx;
                updCmd.CommandText = $"UPDATE items SET {col} = {col} + @qty, updated_at = datetime('now') " +
                                     "WHERE id = @id AND business_unit_id = @bu";
                var pQty = updCmd.CreateParameter(); pQty.ParameterName = "@qty"; pQty.Value = old.Quantity; updCmd.Parameters.Add(pQty);
                var pId = updCmd.CreateParameter(); pId.ParameterName = "@id"; pId.Value = old.ItemId; updCmd.Parameters.Add(pId);
                var pBu = updCmd.CreateParameter(); pBu.ParameterName = "@bu"; pBu.Value = ActiveBusinessId; updCmd.Parameters.Add(pBu);
                updCmd.ExecuteNonQuery();
            }
            var newStock = old.GradeId == 1
                ? (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = old.ItemId, bu = ActiveBusinessId }, tx) ?? 0)
                : (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = old.ItemId, bu = ActiveBusinessId }, tx) ?? 0);
            _stockHistory.Log(old.ItemId, old.GradeId, old.Quantity, newStock,
                "sale-edit-reverse", saleId, sale.BillNumber,
                $"Reversed sale edit for {old.Quantity} {old.Unit}", conn, tx);
        }

        // Step 2: delete old sale_items rows
        conn.Execute("DELETE FROM sale_items WHERE sale_id = @saleId", new { saleId }, tx);

        // Step 3: update the sales row
        sale.UpdatedAt = DateTime.UtcNow;
        sale.BalanceDue = sale.Total - sale.AmountPaid;
        sale.BusinessUnitId = ActiveBusinessId;
        conn.Execute(@"
            UPDATE sales SET
                sale_date = @SaleDate, sale_type_id = @SaleTypeId,
                customer_id = @CustomerId, customer_name = @CustomerName,
                subtotal = @Subtotal, discount_amount = @DiscountAmount, discount_percent = @DiscountPercent, tax_amount = @TaxAmount,
                sgst_percent = @SgstPercent, sgst_amount = @SgstAmount, cgst_percent = @CgstPercent, cgst_amount = @CgstAmount,
                igst_percent = @IgstPercent, igst_amount = @IgstAmount, is_interstate = @IsInterstate,
                shipping_name = @ShippingName, shipping_address = @ShippingAddress, shipping_phone = @ShippingPhone,
                shipping_state = @ShippingState, shipping_gstin = @ShippingGstin,
                total = @Total, amount_paid = @AmountPaid, balance_due = @BalanceDue,
                payment_method_id = @PaymentMethodId, notes = @Notes, updated_at = datetime('now')
            WHERE id = @saleId AND business_unit_id = @bu",
            new
            {
                sale.SaleDate, sale.SaleTypeId,
                sale.CustomerId, sale.CustomerName,
                sale.Subtotal, sale.DiscountAmount, sale.DiscountPercent, sale.TaxAmount,
                sale.SgstPercent, sale.SgstAmount, sale.CgstPercent, sale.CgstAmount,
                sale.IgstPercent, sale.IgstAmount, sale.IsInterstate,
                sale.ShippingName, sale.ShippingAddress, sale.ShippingPhone,
                sale.ShippingState, sale.ShippingGstin,
                sale.Total, sale.AmountPaid, sale.BalanceDue,
                sale.PaymentMethodId, sale.Notes,
                saleId, bu = ActiveBusinessId
            }, tx);

        // Step 4: insert NEW sale_items + apply NEW stock (decrement)
        var itemSql = @"
            INSERT INTO sale_items (sale_id, item_id, item_name, color, grade_id, quantity, unit, cost_at_sale, sale_rate, line_discount, line_total, line_profit, hsn_code, mrp, sequence)
            VALUES (@SaleId, @ItemId, @ItemName, @Color, @GradeId, @Quantity, @Unit, @CostAtSale, @SaleRate, @LineDiscount, @LineTotal, @LineProfit, @HsnCode, @Mrp, @Sequence)";
        for (int i = 0; i < sale.Items.Count; i++)
        {
            var line = sale.Items[i];
            line.SaleId = saleId;
            line.Sequence = i;
            line.LineTotal = (line.Quantity * line.SaleRate) - line.LineDiscount;
            line.LineProfit = line.LineTotal - (line.Quantity * line.CostAtSale);
            conn.Execute(itemSql, line, tx);

            // Decrement stock for the new contribution
            var col = line.GradeId == 1 ? "stock_qty_a" : "stock_qty_b";
            using (var updCmd = conn.CreateCommand())
            {
                updCmd.Transaction = tx;
                updCmd.CommandText = $"UPDATE items SET {col} = {col} - @qty, updated_at = datetime('now') " +
                                     "WHERE id = @id AND business_unit_id = @bu";
                var pQty = updCmd.CreateParameter(); pQty.ParameterName = "@qty"; pQty.Value = line.Quantity; updCmd.Parameters.Add(pQty);
                var pId = updCmd.CreateParameter(); pId.ParameterName = "@id"; pId.Value = line.ItemId; updCmd.Parameters.Add(pId);
                var pBu = updCmd.CreateParameter(); pBu.ParameterName = "@bu"; pBu.Value = ActiveBusinessId; updCmd.Parameters.Add(pBu);
                updCmd.ExecuteNonQuery();
            }
            var newStock = line.GradeId == 1
                ? (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = line.ItemId, bu = ActiveBusinessId }, tx) ?? 0)
                : (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = line.ItemId, bu = ActiveBusinessId }, tx) ?? 0);
            _stockHistory.Log(line.ItemId, line.GradeId, -line.Quantity, newStock,
                "sale", saleId, sale.BillNumber,
                $"Sale-edit applied {line.Quantity} {line.Unit} at Rs.{line.SaleRate}", conn, tx);
        }

        // Audit
        var auditJson = System.Text.Json.JsonSerializer.Serialize(sale);
        using (var auditCmd = conn.CreateCommand())
        {
            auditCmd.Transaction = tx;
            auditCmd.CommandText = @"INSERT INTO audit_log (timestamp, table_name, record_id, action, new_values_json)
                                    VALUES (datetime('now'), 'sales', @rid, 'UPDATE', @json)";
            var pRid = auditCmd.CreateParameter(); pRid.ParameterName = "@rid"; pRid.Value = saleId; auditCmd.Parameters.Add(pRid);
            var pJson = auditCmd.CreateParameter(); pJson.ParameterName = "@json"; pJson.Value = auditJson; auditCmd.Parameters.Add(pJson);
            auditCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return saleId;
    }

    public Sale? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: scope by active business. A Ceramics user must not be able to
        // retrieve a WaterTanks sale by id alone.
        var sale = conn.QueryFirstOrDefault<Sale>(
            "SELECT * FROM sales WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId });
        if (sale == null) return null;
        sale.Items = conn.Query<SaleItem>(
            @"SELECT id AS Id, sale_id AS SaleId, item_id AS ItemId, item_name AS ItemName,
                     color AS Color, grade_id AS GradeId, quantity AS Quantity, unit AS Unit,
                     cost_at_sale AS CostAtSale, sale_rate AS SaleRate, line_discount AS LineDiscount,
                     line_total AS LineTotal, line_profit AS LineProfit, sequence AS Sequence
              FROM sale_items WHERE sale_id = @id ORDER BY sequence", new { id }).ToList();
        return sale;
    }

    /// <summary>
    /// Phase L: bulk-load line items for a list of sales. Avoids the N+1 problem
    /// when the Sales Register view needs to show an "Items" summary column.
    /// Items are grouped by SaleId and assigned back to the Sale.Items list.
    /// </summary>
    public void LoadItemsForSales(IEnumerable<Sale> sales)
    {
        var list = sales as IList<Sale> ?? sales.ToList();
        if (list.Count == 0) return;
        var ids = list.Select(s => s.Id).ToArray();
        using var conn = _db.OpenConnection();
        var allItems = conn.Query<SaleItem>(
            @"SELECT id AS Id, sale_id AS SaleId, item_id AS ItemId, item_name AS ItemName,
                     color AS Color, grade_id AS GradeId, quantity AS Quantity, unit AS Unit,
                     cost_at_sale AS CostAtSale, sale_rate AS SaleRate, line_discount AS LineDiscount,
                     line_total AS LineTotal, line_profit AS LineProfit, sequence AS Sequence
              FROM sale_items WHERE sale_id IN @ids ORDER BY sale_id, sequence",
            new { ids }).ToList();
        foreach (var s in list) s.Items.Clear();
        foreach (var grp in allItems.GroupBy(i => i.SaleId))
        {
            var sale = list.FirstOrDefault(s => s.Id == grp.Key);
            if (sale != null) sale.Items = grp.ToList();
        }
    }

    public IEnumerable<Sale> GetAll(DateTime? from, DateTime? to)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: scope list by active business. Dashboard "today's sales" and
        // sales register both come from this — must NOT show the other tenant.
        var sql = "SELECT * FROM sales WHERE status_id = 1 AND business_unit_id = @bu";
        if (from.HasValue) sql += " AND date(sale_date) >= @from";
        if (to.HasValue) sql += " AND date(sale_date) <= @to";
        sql += " ORDER BY sale_date DESC";
        return conn.Query<Sale>(sql, new
        {
            bu = ActiveBusinessId,
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd")
        });
    }

    /// <summary>FR-SAL-011: list ALL sales (including voided) for the list view.</summary>
    public IEnumerable<Sale> GetAllIncludingVoided(DateTime? from, DateTime? to, int limit = 500)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: scope by active business.
        var sql = @"SELECT id AS Id, bill_number AS BillNumber, sale_date AS SaleDate,
                           sale_type_id AS SaleTypeId, customer_id AS CustomerId, customer_name AS CustomerName,
                           subtotal AS Subtotal, discount_amount AS DiscountAmount, discount_percent AS DiscountPercent,
                           tax_amount AS TaxAmount, total AS Total, amount_paid AS AmountPaid, balance_due AS BalanceDue,
                           payment_method_id AS PaymentMethodId, business_unit_id AS BusinessUnitId,
                           status_id AS StatusId, notes AS Notes,
                           created_at AS CreatedAt, updated_at AS UpdatedAt
                    FROM sales
                    WHERE business_unit_id = @bu";
        var clauses = new System.Collections.Generic.List<string>();
        if (from.HasValue) clauses.Add("date(sale_date) >= @from");
        if (to.HasValue) clauses.Add("date(sale_date) <= @to");
        if (clauses.Count > 0) sql += " AND " + string.Join(" AND ", clauses);
        sql += " ORDER BY sale_date DESC LIMIT @limit";
        return conn.Query<Sale>(sql, new
        {
            bu = ActiveBusinessId,
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd"),
            limit
        });
    }

    public decimal GetNextBillNumber() => _items.GetNextBillNumber("SALE");

    /// <summary>
    /// FR-SAL-009 to 011: void a posted sale.
    /// 1) Set status_id = 2 (Voided)
    /// 2) Restore stock for every line (re-add what the original sale decremented)
    /// 3) For credit sales, write off the remaining balance_due against the customer
    ///    (insert bad_debts row + mark customer is_inactive=1) — Q7
    /// 4) Log audit + stock_history entries
    /// Returns true on success.
    /// Phase B3: scope every read/write to the active business.
    /// </summary>
    public bool Void(int saleId, string reason)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        try
        {
            // Phase B3: scope by active business when looking up the sale to void.
            var sale = conn.QueryFirstOrDefault<Sale>(
                "SELECT * FROM sales WHERE id = @id AND status_id = 1 AND business_unit_id = @bu",
                new { id = saleId, bu = ActiveBusinessId }, transaction: tx);
            if (sale == null) throw new InvalidOperationException($"Sale #{saleId} not found, already voided, or in another business.");

            var lines = conn.Query<SaleItem>(@"
                SELECT id AS Id, sale_id AS SaleId, item_id AS ItemId, item_name AS ItemName,
                       color AS Color, grade_id AS GradeId, quantity AS Quantity, unit AS Unit,
                       cost_at_sale AS CostAtSale, sale_rate AS SaleRate, line_discount AS LineDiscount,
                       line_total AS LineTotal, line_profit AS LineProfit, sequence AS Sequence
                FROM sale_items WHERE sale_id = @id", new { id = saleId }, transaction: tx).ToList();

            // 1) Restore stock for each line. Phase B3: scope to active business.
            foreach (var line in lines)
            {
                try
                {
                    var col = line.GradeId == 1 ? "stock_qty_a" : "stock_qty_b";
                    conn.Execute(
                        $"UPDATE items SET {col} = {col} + @qty, updated_at = datetime('now') " +
                        "WHERE id = @id AND business_unit_id = @bu",
                        new { qty = line.Quantity, id = line.ItemId, bu = ActiveBusinessId }, transaction: tx);

                    var newStock = line.GradeId == 1
                        ? (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = line.ItemId, bu = ActiveBusinessId }, transaction: tx) ?? 0)
                        : (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = line.ItemId, bu = ActiveBusinessId }, transaction: tx) ?? 0);
                    _stockHistory.Log(line.ItemId, line.GradeId, line.Quantity, newStock,
                        "sale_void", saleId, sale.BillNumber,
                        $"Stock restored from voided sale {sale.BillNumber}: +{line.Quantity} {line.Unit} ({reason})",
                        conn, tx);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Void failed on line (item={line.ItemId} qty={line.Quantity} grade={line.GradeId}): {ex.Message}", ex);
                }
            }

            // 2) Set status = Voided (2) and stamp the void reason. Phase B3: scope to active business.
            conn.Execute(
                "UPDATE sales SET status_id = 2, notes = COALESCE(notes || ' | ', '') || @voidNote, updated_at = datetime('now') " +
                "WHERE id = @id AND business_unit_id = @bu",
                new { id = saleId, bu = ActiveBusinessId, voidNote = $"[VOIDED {DateTime.UtcNow:yyyy-MM-dd HH:mm}] {reason}" }, transaction: tx);

            // 3) For credit sales, write off the remaining balance_due against the customer.
            //    Q7: bad debt = real P&L expense, customer marked inactive, balance zeroed.
            //    Done at the DATA LAYER so the data-layer API is self-sufficient.
            //    Phase B3: bad_debt row stamped with the active business.
            if (sale.CustomerId.HasValue && sale.BalanceDue > 0)
            {
                // Allocate a new bad_debt sequence
                var bdSeq = conn.ExecuteScalar<long>(
                    "UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'BAD_DEBT'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'BAD_DEBT';",
                    transaction: tx);

                // Insert bad_debts row
                conn.Execute(@"
                    INSERT INTO bad_debts (customer_id, write_off_date, amount, reason, business_unit_id, created_at)
                    VALUES (@cid, datetime('now'), @amt, @reason, @bu, datetime('now'))",
                    new
                    {
                        cid = sale.CustomerId.Value,
                        amt = sale.BalanceDue,
                        reason = $"Voided sale {sale.BillNumber}: {reason}",
                        // Phase B3: always stamp the bad_debt with the active business,
                        // even if the original sale's business_unit_id is somehow stale.
                        bu = ActiveBusinessId
                    }, tx);

                // Mark customer inactive so they drop off Friday list and Khata
                conn.Execute("UPDATE customers SET is_inactive = 1, updated_at = datetime('now') WHERE id = @id",
                    new { id = sale.CustomerId.Value }, tx);

                // Audit the write-off
                _audit.Log(new AuditLogEntry
                {
                    TableName = "sales",
                    RecordId = saleId,
                    Action = "VOID_WRITE_OFF",
                    NewValuesJson = $"{{\"customer_id\":{sale.CustomerId},\"balance_due\":{sale.BalanceDue},\"reason\":\"{reason.Replace("\"", "'")}\",\"bad_debt_seq\":{bdSeq}}}"
                }, conn, tx);
            }

            // 4) Audit the void itself
            _audit.Log(new AuditLogEntry
            {
                TableName = "sales",
                RecordId = saleId,
                Action = "VOID",
                NewValuesJson = $"{{\"bill_number\":\"{sale.BillNumber}\",\"reason\":\"{reason.Replace("\"", "'")}\",\"lines_voided\":{lines.Count}}}"
            }, conn, tx);

            tx.Commit();
            return true;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }
}
