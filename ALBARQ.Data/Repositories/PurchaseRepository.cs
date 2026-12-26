using System;
using System.Collections.Generic;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class PurchaseRepository : IPurchaseRepository
{
    private readonly DbContext _db;
    private readonly IItemRepository _items;
    private readonly IAuditLogRepository _audit;
    private readonly IStockHistoryRepository _stockHistory;
    private readonly IPriceHistoryRepository _priceHistory;
    // Phase B3: stamp every purchase with the active business, filter every
    // read. Without this, a Ceramics purchase would show up in the WaterTanks
    // sales register and corrupt the per-business P&L.
    private readonly IWaterTanksService _businessUnits;

    public PurchaseRepository(
        DbContext db,
        IItemRepository items,
        IAuditLogRepository audit,
        IStockHistoryRepository stockHistory,
        IPriceHistoryRepository priceHistory,
        IWaterTanksService businessUnits)
    {
        _db = db;
        _items = items;
        _audit = audit;
        _stockHistory = stockHistory;
        _priceHistory = priceHistory;
        _businessUnits = businessUnits;
    }

    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public int Insert(Purchase purchase)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // Sequence
        var n = conn.ExecuteScalar<long>(
            "UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = 'PURCHASE'; SELECT last_value FROM sequence_counters WHERE sequence_name = 'PURCHASE';",
            transaction: tx);
        purchase.BillNumber = $"P-{n:D6}";
        purchase.StatusId = (int)DocumentStatus.Posted;
        purchase.CreatedAt = DateTime.UtcNow;
        purchase.UpdatedAt = DateTime.UtcNow;
        // Phase B3: always stamp with active business, regardless of caller input.
        purchase.BusinessUnitId = ActiveBusinessId;

        // Phase BI Plus v20 (save-purchase-bug-hunt): enable foreign_keys at
        // every connection so SQLite actually surfaces WHICH FK is failing
        // (the error is "FOREIGN KEY constraint failed" otherwise — useless
        // for debugging). We turn it on here too in case the caller hasn't.
        try { conn.Execute("PRAGMA foreign_keys = ON;"); } catch { }

        // Insert purchase header
        var sql = @"
            INSERT INTO purchases (bill_number, supplier_bill_ref, purchase_date, supplier_id, supplier_name,
                truck_id, truck_number, driver_name, billty_number,
                mazdoori_amount, parali_amount, transport_amount, damaged_goods_amount,
                sgst_percent, sgst_amount, cgst_percent, cgst_amount, igst_percent, igst_amount, is_interstate,
                shipping_name, shipping_address, shipping_phone, shipping_state, shipping_gstin,
                total_item_value, grand_total,
                business_unit_id, status_id, scanned_image_path, notes, created_at, updated_at)
            VALUES (@BillNumber, @SupplierBillRef, @PurchaseDate, @SupplierId, @SupplierName,
                @TruckId, @TruckNumber, @DriverName, @BilltyNumber,
                @MazdooriAmount, @ParaliAmount, @TransportAmount, @DamagedGoodsAmount,
                @SgstPercent, @SgstAmount, @CgstPercent, @CgstAmount, @IgstPercent, @IgstAmount, @IsInterstate,
                @ShippingName, @ShippingAddress, @ShippingPhone, @ShippingState, @ShippingGstin,
                @TotalItemValue, @GrandTotal,
                @BusinessUnitId, @StatusId, @ScannedImagePath, @Notes, datetime('now'), datetime('now'));
            SELECT last_insert_rowid();";
        int purchaseId;
        try
        {
            purchaseId = conn.ExecuteScalar<int>(sql, purchase, tx);
            Console.WriteLine($"[PurchaseRepo] Insert purchase header OK. id={purchaseId} bill={purchase.BillNumber}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PurchaseRepo] INSERT PURCHASE HEADER FAILED: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine($"[PurchaseRepo]   supplier_id={purchase.SupplierId}, biz={purchase.BusinessUnitId}, bill={purchase.BillNumber}");
            Console.WriteLine(ex.StackTrace);
            // Phase BI Plus v20: dump FK violations so we can see WHICH FK is the problem.
            try
            {
                var fks = conn.Query<dynamic>("PRAGMA foreign_key_check").ToList();
                Console.WriteLine($"[PurchaseRepo] PRAGMA foreign_key_check: {fks.Count} violation(s)");
                foreach (var fk in fks)
                {
                    Console.WriteLine($"[PurchaseRepo]   rowid={fk.rowid}, parent={fk.parent}, fkid={fk.fkid}");
                }
            }
            catch (Exception fkEx) { Console.WriteLine($"[PurchaseRepo] PRAGMA foreign_key_check failed: {fkEx.Message}"); }
            throw;
        }

        // Insert items
        var itemSql = @"
            INSERT INTO purchase_items (purchase_id, item_id, item_name, color, grade_id, quantity, damaged_qty, unit, purchase_rate, true_cost, expense_share, hsn_code, mrp, sequence)
            VALUES (@PurchaseId, @ItemId, @ItemName, @Color, @GradeId, @Quantity, @DamagedQty, @Unit, @PurchaseRate, @TrueCost, @ExpenseShare, @HsnCode, @Mrp, @Sequence)";
        for (int i = 0; i < purchase.Items.Count; i++)
        {
            var item = purchase.Items[i];
            item.PurchaseId = purchaseId;
            item.Sequence = i;
            try
            {
                conn.Execute(itemSql, item, tx);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PurchaseRepo] INSERT PURCHASE_ITEM FAILED: {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine($"[PurchaseRepo]   item_id={item.ItemId}, purchase_id={purchaseId}");
                Console.WriteLine(ex.StackTrace);
                try
                {
                    var fks = conn.Query<dynamic>("PRAGMA foreign_key_check").ToList();
                    Console.WriteLine($"[PurchaseRepo] PRAGMA foreign_key_check: {fks.Count} violation(s)");
                    foreach (var fk in fks)
                    {
                        Console.WriteLine($"[PurchaseRepo]   rowid={fk.rowid}, parent={fk.parent}, fkid={fk.fkid}");
                    }
                }
                catch (Exception fkEx) { Console.WriteLine($"[PurchaseRepo] PRAGMA foreign_key_check failed: {fkEx.Message}"); }
                throw;
            }

            // Phase BI: only the WORKING qty (Quantity - DamagedQty) is added to stock.
            // Damaged qty is logged separately for the user's B-grade / write-off review.
            var workingQty = item.Quantity - item.DamagedQty;
            if (workingQty < 0) workingQty = 0; // safety: don't go negative

            // Q8: weighted average cost update for this item + grade (use same connection to share transaction)
            _items.UpdateWeightedCost(item.ItemId, item.GradeId, workingQty, item.TrueCost, conn, tx);

            // FR-INV-007: log the stock change (purchase = +workingQty). Phase B3: scoped to active business.
            var newStock = item.GradeId == 1
                ? (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = item.ItemId, bu = ActiveBusinessId }, tx) ?? 0)
                : (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = item.ItemId, bu = ActiveBusinessId }, tx) ?? 0);
            _stockHistory.Log(item.ItemId, item.GradeId, workingQty, newStock,
                "purchase", purchaseId, purchase.BillNumber, $"Purchased {workingQty} {item.Unit} ({item.DamagedQty} damaged)",
                conn, tx);

            // FR-INV-008: log the new weighted cost (after the UpdateWeightedCost above). Scoped to active business.
            var newCost = item.GradeId == 1
                ? (conn.QueryFirstOrDefault<decimal?>("SELECT weighted_cost_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = item.ItemId, bu = ActiveBusinessId }, tx) ?? 0)
                : (conn.QueryFirstOrDefault<decimal?>("SELECT weighted_cost_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = item.ItemId, bu = ActiveBusinessId }, tx) ?? 0);
            _priceHistory.Log(item.ItemId, item.GradeId, newCost, newStock,
                "purchase", purchaseId, purchase.BillNumber, conn, tx);
        }

        // Insert damaged items
        var dmgSql = @"
            INSERT INTO damaged_items (purchase_id, item_id, item_name, quantity, rate, value_lost, disposition_id, reason)
            VALUES (@PurchaseId, @ItemId, @ItemName, @Quantity, @Rate, @ValueLost, @DispositionId, @Reason)";
        foreach (var d in purchase.DamagedItems)
        {
            d.PurchaseId = purchaseId;
            conn.Execute(dmgSql, new
            {
                d.PurchaseId,
                d.ItemId,
                d.ItemName,
                d.Quantity,
                d.Rate,
                ValueLost = d.Quantity * d.Rate,
                DispositionId = d.DispositionId,
                d.Reason
            }, tx);

            // Q3: B-grade disposition = create B-grade stock at A-grade cost (Q5)
            if (d.DispositionId == (int)DamageDisposition.BGrade && d.ItemId.HasValue)
            {
                var aGradeItem = _items.GetById(d.ItemId.Value);
                var aGradeCost = aGradeItem?.WeightedCostA ?? 0;
                _items.UpdateWeightedCost(d.ItemId.Value, (int)ItemGrade.B, d.Quantity, aGradeCost, conn, tx);

                // FR-INV-007: log B-grade creation
                var newB = conn.QueryFirstOrDefault<decimal?>(
                    "SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = d.ItemId.Value, bu = ActiveBusinessId }, tx) ?? 0;
                _stockHistory.Log(d.ItemId.Value, (int)ItemGrade.B, d.Quantity, newB,
                    "damaged_writeoff", purchaseId, purchase.BillNumber,
                    $"Reclassified {d.Quantity} from A â†’ B (damaged)",
                    conn, tx);

                // FR-INV-008: log B-grade cost
                var newBCost = conn.QueryFirstOrDefault<decimal?>(
                    "SELECT weighted_cost_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = d.ItemId.Value, bu = ActiveBusinessId }, tx) ?? 0;
                _priceHistory.Log(d.ItemId.Value, (int)ItemGrade.B, newBCost, newB,
                    "damaged_writeoff", purchaseId, purchase.BillNumber, conn, tx);
            }
            else if (d.DispositionId == (int)DamageDisposition.WriteOff && d.ItemId.HasValue)
            {
                // Q3 write-off = stock write-down. The purchase flow doesn't auto-decrement
                // (the damaged qty was already counted in the purchase line), so this is a
                // zero-sum event for tracking purposes. We log it for audit trail.
                _stockHistory.Log(d.ItemId.Value, (int)ItemGrade.A, 0,
                    conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = d.ItemId.Value, bu = ActiveBusinessId }, tx) ?? 0,
                    "damaged_writeoff", purchaseId, purchase.BillNumber,
                    $"Wrote off {d.Quantity} {d.ItemName} (no stock change â€” already accounted)",
                    conn, tx);
            }
        }

        // Audit log (raw SQL for transaction participation)
        var auditJson = System.Text.Json.JsonSerializer.Serialize(purchase);
        using (var auditCmd = conn.CreateCommand())
        {
            auditCmd.Transaction = tx;
            auditCmd.CommandText = @"INSERT INTO audit_log (timestamp, table_name, record_id, action, new_values_json)
                                    VALUES (datetime('now'), 'purchases', @rid, 'INSERT', @json)";
            var pRid = auditCmd.CreateParameter(); pRid.ParameterName = "@rid"; pRid.Value = purchaseId; auditCmd.Parameters.Add(pRid);
            var pJson = auditCmd.CreateParameter(); pJson.ParameterName = "@json"; pJson.Value = auditJson; auditCmd.Parameters.Add(pJson);
            auditCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return purchaseId;
    }

    public Purchase? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: scope by active business. The PKey alone isn't enough â€” we don't
        // want a Ceramics user being able to "see" a WaterTanks purchase by guessing ids.
        var purchase = conn.QueryFirstOrDefault<Purchase>(
            "SELECT * FROM purchases WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId });
        if (purchase == null) return null;
        purchase.Items = conn.Query<PurchaseItem>(
            "SELECT * FROM purchase_items WHERE purchase_id = @id ORDER BY sequence", new { id }).ToList();
        purchase.DamagedItems = conn.Query<DamagedItem>(
            "SELECT * FROM damaged_items WHERE purchase_id = @id", new { id }).ToList();
        return purchase;
    }

    public IEnumerable<Purchase> GetAll(DateTime? from, DateTime? to)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: scope list by active business. The sales register and any
        // purchase summary report will only see rows in the current tenant.
        var sql = "SELECT * FROM purchases WHERE status_id = 1 AND business_unit_id = @bu";
        if (from.HasValue) sql += " AND date(purchase_date) >= @from";
        if (to.HasValue) sql += " AND date(purchase_date) <= @to";
        sql += " ORDER BY purchase_date DESC";
        return conn.Query<Purchase>(sql, new
        {
            bu = ActiveBusinessId,
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd")
        });
    }

    /// <summary>Phase BI Plus v20: like GetAll but ignores the business filter
    /// (returns purchases from every business). Used by PurchaseListViewModel
    /// when the user toggles "Show all businesses" on.</summary>
    public IEnumerable<Purchase> GetAllBusinesses(DateTime? from, DateTime? to)
    {
        using var conn = _db.OpenConnection();
        var sql = "SELECT * FROM purchases WHERE status_id = 1";
        if (from.HasValue) sql += " AND date(purchase_date) >= @from";
        if (to.HasValue) sql += " AND date(purchase_date) <= @to";
        sql += " ORDER BY purchase_date DESC";
        return conn.Query<Purchase>(sql, new
        {
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd")
        });
    }

    /// <summary>Phase B14: same as GetAll but includes voided (status_id=2) purchases.
    /// Mirrors SaleRepository.GetAllIncludingVoided so the PurchaseListView can show
    /// historical voided rows when the user ticks "Show voided".</summary>
    public IEnumerable<Purchase> GetAllIncludingVoided(DateTime? from, DateTime? to, int limit = 500)
    {
        using var conn = _db.OpenConnection();
        var sql = @"SELECT id, bill_number, supplier_bill_ref, purchase_date, supplier_id, supplier_name,
                           truck_id, truck_number, driver_name, billty_number,
                           mazdoori_amount, parali_amount, transport_amount, damaged_goods_amount,
                           total_item_value, grand_total,
                           business_unit_id, status_id, scanned_image_path, notes,
                           created_at, updated_at
                    FROM purchases WHERE business_unit_id = @bu";
        var clauses = new System.Collections.Generic.List<string>();
        if (from.HasValue) clauses.Add("date(purchase_date) >= @from");
        if (to.HasValue) clauses.Add("date(purchase_date) <= @to");
        if (clauses.Count > 0) sql += " AND " + string.Join(" AND ", clauses);
        sql += " ORDER BY purchase_date DESC LIMIT @limit";
        return conn.Query<Purchase>(sql, new
        {
            bu = ActiveBusinessId,
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd"),
            limit
        });
    }

    /// <summary>Phase BI Plus v20: like GetAllIncludingVoided but for all businesses.</summary>
    public IEnumerable<Purchase> GetAllIncludingVoidedAcrossBusinesses(DateTime? from, DateTime? to, int limit = 500)
    {
        using var conn = _db.OpenConnection();
        var sql = @"SELECT id, bill_number, supplier_bill_ref, purchase_date, supplier_id, supplier_name,
                           truck_id, truck_number, driver_name, billty_number,
                           mazdoori_amount, parali_amount, transport_amount, damaged_goods_amount,
                           total_item_value, grand_total,
                           business_unit_id, status_id, scanned_image_path, notes,
                           created_at, updated_at
                    FROM purchases";
        var clauses = new System.Collections.Generic.List<string>();
        if (from.HasValue) clauses.Add("date(purchase_date) >= @from");
        if (to.HasValue) clauses.Add("date(purchase_date) <= @to");
        if (clauses.Count > 0) sql += " WHERE " + string.Join(" AND ", clauses);
        sql += " ORDER BY purchase_date DESC LIMIT @limit";
        return conn.Query<Purchase>(sql, new
        {
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd"),
            limit
        });
    }

    public decimal GetNextBillNumber() => _items.GetNextBillNumber("PURCHASE");

    /// <summary>
    /// Phase BI: re-save an existing purchase with edits. Computes the stock
    /// DELTA (current purchase's qty vs new qty, both adjusted for damaged_qty)
    /// and applies it so re-edits correctly adjust item stock and weighted cost.
    /// Deletes and re-inserts the line items atomically (transaction).
    /// </summary>
    public int Update(int purchaseId, Purchase purchase)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // Load the OLD purchase so we know the stock delta
        var oldItems = conn.Query<PurchaseItem>(
            "SELECT * FROM purchase_items WHERE purchase_id = @id", new { id = purchaseId }, tx).ToList();

        // Update the header
        purchase.Id = purchaseId;
        purchase.UpdatedAt = DateTime.UtcNow;
        // Don't overwrite bill_number â€” keep the original
        var headerSql = @"
            UPDATE purchases SET
                purchase_date = @PurchaseDate,
                supplier_id = @SupplierId, supplier_name = @SupplierName,
                truck_id = @TruckId, truck_number = @TruckNumber, driver_name = @DriverName,
                billty_number = @BilltyNumber,
                mazdoori_amount = @MazdooriAmount, parali_amount = @ParaliAmount,
                transport_amount = @TransportAmount, damaged_goods_amount = @DamagedGoodsAmount,
                sgst_percent = @SgstPercent, sgst_amount = @SgstAmount,
                cgst_percent = @CgstPercent, cgst_amount = @CgstAmount,
                igst_percent = @IgstPercent, igst_amount = @IgstAmount,
                is_interstate = @IsInterstate,
                shipping_name = @ShippingName, shipping_address = @ShippingAddress,
                shipping_phone = @ShippingPhone, shipping_state = @ShippingState,
                shipping_gstin = @ShippingGstin,
                total_item_value = @TotalItemValue, grand_total = @GrandTotal,
                scanned_image_path = @ScannedImagePath, notes = @Notes,
                updated_at = datetime('now')
            WHERE id = @Id";
        conn.Execute(headerSql, purchase, tx);

        // Delete old items + damaged_items
        conn.Execute("DELETE FROM purchase_items WHERE purchase_id = @id", new { id = purchaseId }, tx);
        conn.Execute("DELETE FROM damaged_items WHERE purchase_id = @id", new { id = purchaseId }, tx);

        // Apply stock DELTA for each old item (remove its contribution)
        foreach (var oldItem in oldItems)
        {
            var oldWorkingQty = oldItem.Quantity - oldItem.DamagedQty;
            // Reverse the stock: subtract oldWorkingQty from current stock + re-add weighted cost
            _items.UpdateWeightedCost(oldItem.ItemId, oldItem.GradeId, -oldWorkingQty, oldItem.TrueCost, conn, tx);

            // Log the reversal
            var curStock = oldItem.GradeId == 1
                ? (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = oldItem.ItemId, bu = ActiveBusinessId }, tx) ?? 0)
                : (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = oldItem.ItemId, bu = ActiveBusinessId }, tx) ?? 0);
            _stockHistory.Log(oldItem.ItemId, oldItem.GradeId, -oldWorkingQty, curStock,
                "purchase_edit_reverse", purchaseId, purchase.BillNumber,
                $"Reverted {oldWorkingQty} from prior save (edit)",
                conn, tx);
        }

        // Re-insert the NEW items + apply their stock
        var itemSql = @"
            INSERT INTO purchase_items (purchase_id, item_id, item_name, color, grade_id, quantity, damaged_qty, unit, purchase_rate, true_cost, expense_share, hsn_code, mrp, sequence)
            VALUES (@PurchaseId, @ItemId, @ItemName, @Color, @GradeId, @Quantity, @DamagedQty, @Unit, @PurchaseRate, @TrueCost, @ExpenseShare, @HsnCode, @Mrp, @Sequence)";
        for (int i = 0; i < purchase.Items.Count; i++)
        {
            var item = purchase.Items[i];
            item.PurchaseId = purchaseId;
            item.Sequence = i;
            conn.Execute(itemSql, item, tx);

            var workingQty = item.Quantity - item.DamagedQty;
            if (workingQty < 0) workingQty = 0;

            _items.UpdateWeightedCost(item.ItemId, item.GradeId, workingQty, item.TrueCost, conn, tx);

            var newStock = item.GradeId == 1
                ? (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_a FROM items WHERE id = @id AND business_unit_id = @bu", new { id = item.ItemId, bu = ActiveBusinessId }, tx) ?? 0)
                : (conn.QueryFirstOrDefault<decimal?>("SELECT stock_qty_b FROM items WHERE id = @id AND business_unit_id = @bu", new { id = item.ItemId, bu = ActiveBusinessId }, tx) ?? 0);
            _stockHistory.Log(item.ItemId, item.GradeId, workingQty, newStock,
                "purchase_edit", purchaseId, purchase.BillNumber,
                $"Edit: applied {workingQty} {item.Unit} (was {oldItems.FirstOrDefault(o => o.ItemId == item.ItemId)?.Quantity ?? 0})",
                conn, tx);
        }

        tx.Commit();
        return purchaseId;
    }
}
