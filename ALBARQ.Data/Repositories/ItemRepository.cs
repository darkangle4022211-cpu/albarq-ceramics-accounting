using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class ItemRepository : IItemRepository
{
    private readonly DbContext _db;
    // Phase B3: every read on a business-partitioned table is filtered by the
    // ACTIVE business, and every write is stamped with the same id. This
    // makes Ceramics and WaterTanks two completely independent datasets that
    // share the same DB file.
    private readonly IWaterTanksService _businessUnits;

    public ItemRepository(DbContext db, IWaterTanksService businessUnits)
    {
        _db = db;
        _businessUnits = businessUnits;
    }

    /// <summary>Convenience: SQL-friendly id of the active business.</summary>
    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public Item? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        // Use explicit column list to avoid any mapping surprises
        const string sql = @"
            SELECT id AS Id, sku AS SKU, name AS Name, color AS Color,
                   category_id AS CategoryId, unit AS Unit, business_unit_id AS BusinessUnitId,
                   stock_qty_a AS StockQtyA, weighted_cost_a AS WeightedCostA, sale_rate_a AS SaleRateA, markup_percent_a AS MarkupPercentA,
                   stock_qty_b AS StockQtyB, weighted_cost_b AS WeightedCostB, sale_rate_b AS SaleRateB, markup_percent_b AS MarkupPercentB,
                   reorder_level AS ReorderLevel, is_active AS IsActive,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM items
            WHERE id = @id AND business_unit_id = @activeBusinessId";
        return conn.QueryFirstOrDefault<Item>(sql, new { id, activeBusinessId = ActiveBusinessId });
    }

    public Item? GetBySKU(string sku)
    {
        using var conn = _db.OpenConnection();
        return conn.QueryFirstOrDefault<Item>(
            "SELECT * FROM items WHERE sku = @sku AND business_unit_id = @activeBusinessId",
            new { sku, activeBusinessId = ActiveBusinessId });
    }

    public IEnumerable<Item> GetAll()
    {
        using var conn = _db.OpenConnection();
        // Explicit aliases so Dapper maps snake_case columns to PascalCase properties.
        const string sql = @"
            SELECT id AS Id, sku AS SKU, name AS Name, color AS Color,
                   category_id AS CategoryId, unit AS Unit, business_unit_id AS BusinessUnitId,
                   stock_qty_a AS StockQtyA, weighted_cost_a AS WeightedCostA, sale_rate_a AS SaleRateA, markup_percent_a AS MarkupPercentA,
                   stock_qty_b AS StockQtyB, weighted_cost_b AS WeightedCostB, sale_rate_b AS SaleRateB, markup_percent_b AS MarkupPercentB,
                   reorder_level AS ReorderLevel, is_active AS IsActive,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM items
            WHERE is_active = 1 AND business_unit_id = @activeBusinessId
            ORDER BY name";
        return conn.Query<Item>(sql, new { activeBusinessId = ActiveBusinessId });
    }

    /// <summary>
    /// Phase B18: same as <see cref="GetAll"/> but the caller can opt in to
    /// soft-deleted rows (is_active=0) and/or all businesses. Used by the
    /// Stock page "Show inactive" and "Show all businesses" toggles so the
    /// user can recover items they accidentally hid or that belong to the
    /// other business.
    /// </summary>
    public IEnumerable<Item> GetAll(bool includeInactive, bool includeAllBusinesses)
    {
        using var conn = _db.OpenConnection();
        var clauses = new System.Collections.Generic.List<string>();
        if (!includeInactive) clauses.Add("is_active = 1");
        if (!includeAllBusinesses) clauses.Add("business_unit_id = @bu");
        var where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : "";
        var sql = $@"
            SELECT id AS Id, sku AS SKU, name AS Name, color AS Color,
                   category_id AS CategoryId, unit AS Unit, business_unit_id AS BusinessUnitId,
                   stock_qty_a AS StockQtyA, weighted_cost_a AS WeightedCostA, sale_rate_a AS SaleRateA, markup_percent_a AS MarkupPercentA,
                   stock_qty_b AS StockQtyB, weighted_cost_b AS WeightedCostB, sale_rate_b AS SaleRateB, markup_percent_b AS MarkupPercentB,
                   reorder_level AS ReorderLevel, is_active AS IsActive,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM items
            {where}
            ORDER BY name";
        return conn.Query<Item>(sql, new { bu = ActiveBusinessId });
    }

    public IEnumerable<Item> GetLowStock()
    {
        using var conn = _db.OpenConnection();
        const string sql = @"
            SELECT id AS Id, sku AS SKU, name AS Name, color AS Color,
                   category_id AS CategoryId, unit AS Unit, business_unit_id AS BusinessUnitId,
                   stock_qty_a AS StockQtyA, weighted_cost_a AS WeightedCostA, sale_rate_a AS SaleRateA, markup_percent_a AS MarkupPercentA,
                   stock_qty_b AS StockQtyB, weighted_cost_b AS WeightedCostB, sale_rate_b AS SaleRateB, markup_percent_b AS MarkupPercentB,
                   reorder_level AS ReorderLevel, is_active AS IsActive,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM items
            WHERE is_active = 1 AND business_unit_id = @activeBusinessId
              AND stock_qty_a <= reorder_level
            ORDER BY stock_qty_a";
        return conn.Query<Item>(sql, new { activeBusinessId = ActiveBusinessId });
    }

    /// <summary>Phase AW+ OCR integration: case-insensitive name lookup.
    /// Exact match first; falls back to "contains" in either direction. Scoped
    /// to active business so a Ceramics OCR name doesn't accidentally match
    /// a WaterTanks item with the same name.</summary>
    public Item? FindByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        using var conn = _db.OpenConnection();
        // Exact match wins.
        var exact = conn.QueryFirstOrDefault<Item?>(@"
            SELECT id AS Id, sku AS SKU, name AS Name, color AS Color,
                   category_id AS CategoryId, unit AS Unit, business_unit_id AS BusinessUnitId,
                   stock_qty_a AS StockQtyA, weighted_cost_a AS WeightedCostA, sale_rate_a AS SaleRateA, markup_percent_a AS MarkupPercentA,
                   stock_qty_b AS StockQtyB, weighted_cost_b AS WeightedCostB, sale_rate_b AS SaleRateB, markup_percent_b AS MarkupPercentB,
                   reorder_level AS ReorderLevel, is_active AS IsActive,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM items
            WHERE is_active = 1 AND business_unit_id = @bu AND lower(name) = lower(@n)
            LIMIT 1", new { bu = ActiveBusinessId, n = name });
        if (exact != null) return exact;
        // Contains-match fallback (handles "Tile 12x12" matching "Master Tile 12x12 White").
        return conn.QueryFirstOrDefault<Item?>(@"
            SELECT id AS Id, sku AS SKU, name AS Name, color AS Color,
                   category_id AS CategoryId, unit AS Unit, business_unit_id AS BusinessUnitId,
                   stock_qty_a AS StockQtyA, weighted_cost_a AS WeightedCostA, sale_rate_a AS SaleRateA, markup_percent_a AS MarkupPercentA,
                   stock_qty_b AS StockQtyB, weighted_cost_b AS WeightedCostB, sale_rate_b AS SaleRateB, markup_percent_b AS MarkupPercentB,
                   reorder_level AS ReorderLevel, is_active AS IsActive,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM items
            WHERE is_active = 1 AND business_unit_id = @bu
              AND (lower(name) LIKE lower(@like) OR lower(@n) LIKE lower('%' || name || '%'))
            ORDER BY length(name)
            LIMIT 1", new { bu = ActiveBusinessId, n = name, like = "%" + name + "%" });
    }

    /// <summary>Phase AW+ OCR integration: lookup or create-by-name. Solves the
    /// "FOREIGN KEY constraint failed" error when an OCR'd item name doesn't
    /// exist in the catalogue yet. If found, returns the existing item. If
    /// not, creates a new active item with sensible defaults so the sale save
    /// can complete. The shop owner can later edit the auto-created item to
    /// set the right cost / rate / category.</summary>
    public Item GetOrCreateByName(string name, decimal defaultRate = 0m)
    {
        var existing = FindByName(name);
        if (existing != null) return existing;
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Item name cannot be empty", nameof(name));

        using var conn = _db.OpenConnection();
        // Find a category to assign (any category will do; the user can re-classify later).
        // If categories table is empty, the INSERT will fail and we surface a clear error.
        var categoryId = conn.QueryFirstOrDefault<int?>(
            "SELECT id FROM categories WHERE business_unit_id = @bu ORDER BY id LIMIT 1",
            new { bu = ActiveBusinessId });
        if (categoryId == null)
        {
            // No category in this business yet — create a default "Uncategorized" so the
            // auto-create can succeed. Subsequent auto-creates reuse this same category.
            conn.Execute(@"
                INSERT INTO categories (name, business_unit_id, created_at, updated_at)
                VALUES (@n, @bu, datetime('now'), datetime('now'))",
                new { n = "Uncategorized (auto)", bu = ActiveBusinessId });
            categoryId = conn.QueryFirstOrDefault<int>(
                "SELECT id FROM categories WHERE business_unit_id = @bu ORDER BY id LIMIT 1",
                new { bu = ActiveBusinessId });
        }
        // Auto-generate a unique-ish SKU based on a hash of the name + timestamp.
        var sku = "OCR-" + Math.Abs(name.GetHashCode() % 100000).ToString("D5")
                  + "-" + DateTime.Now.ToString("HHmmss");
        var newItem = new Item
        {
            SKU = sku,
            Name = name.Trim(),
            Color = null,
            CategoryId = categoryId.Value,
            Unit = "pcs",
            IsActive = true,
            StockQtyA = 0m,
            WeightedCostA = 0m,
            SaleRateA = defaultRate,
            MarkupPercentA = 0m,
            StockQtyB = 0m,
            WeightedCostB = 0m,
            SaleRateB = defaultRate,
            MarkupPercentB = 0m,
            ReorderLevel = 0,
        };
        var id = Insert(newItem);
        newItem.Id = id;
        return newItem;
    }

    public int Insert(Item entity)
    {
        using var conn = _db.OpenConnection();
        // Phase B3: ALWAYS stamp the row with the active business, regardless of
        // whatever BusinessUnitId the caller put on the model. The two businesses
        // must never be able to write into each other's partition.
        var sql = @"
            INSERT INTO items (sku, name, color, category_id, unit, business_unit_id,
                stock_qty_a, weighted_cost_a, sale_rate_a, markup_percent_a,
                stock_qty_b, weighted_cost_b, sale_rate_b, markup_percent_b,
                hsn_code, mrp_a, mrp_b,
                reorder_level, is_active, created_at, updated_at)
            VALUES (@SKU, @Name, @Color, @CategoryId, @Unit, @activeBusinessId,
                @StockQtyA, @WeightedCostA, @SaleRateA, @MarkupPercentA,
                @StockQtyB, @WeightedCostB, @SaleRateB, @MarkupPercentB,
                @HsnCode, @MrpA, @MrpB,
                @ReorderLevel, @IsActive, datetime('now'), datetime('now'));
            SELECT last_insert_rowid();";
        var newId = conn.ExecuteScalar<int>(sql, new
        {
            entity.SKU, entity.Name, entity.Color, entity.CategoryId, entity.Unit,
            activeBusinessId = ActiveBusinessId,
            entity.StockQtyA, entity.WeightedCostA, entity.SaleRateA, entity.MarkupPercentA,
            entity.StockQtyB, entity.WeightedCostB, entity.SaleRateB, entity.MarkupPercentB,
            entity.HsnCode, entity.MrpA, entity.MrpB,
            entity.ReorderLevel, entity.IsActive
        });
        // Phase BI Plus v20 (save-purchase fix): set entity.Id so callers
        // (e.g. QuickReceiveStockViewModel.SaveAsync) can use the new item's
        // ID to build PurchaseItem rows. Without this, ItemId was always 0
        // and the purchase_items insert failed with FOREIGN KEY constraint.
        entity.Id = newId;
        return newId;
    }

    /// <summary>
    /// Phase AA: smart upsert from TrashService.Restore. Handles four real-world
    /// scenarios the plain UPSERT didn't cover:
    ///   1. Trash JSON has a category_id that was deleted (e.g. Phase I QA test
    ///      wiped categories and reseeded with new IDs 206+) — find by NAME in
    ///      the same business unit instead.
    ///   2. Trash JSON has a SKU that already exists in another active row (Phase I
    ///      reseeded with the same SKUs C001..C055) — append "-R{originalId}" to
    ///      make it unique.
    ///   3. Trash JSON has a business_unit_id that no longer exists — fall back
    ///      to the active business unit.
    ///   4. Trash JSON has stale is_active/is_inactive — flip to active=1.
    /// Reports the (sku, categoryId) it actually used via the out param so the
    /// caller can tell the user "restored as SKU X in category Y".
    /// </summary>
    public bool Restore(int originalId, Item entity, out string? resolvedSku, out int? resolvedCategoryId)
    {
        resolvedSku = null;
        resolvedCategoryId = null;
        using var conn = _db.OpenConnection();

        // -- Resolve CategoryId by name if the JSON's category was deleted --
        var finalCatId = entity.CategoryId;
        var categoryExists = conn.QueryFirstOrDefault<int>(
            "SELECT COUNT(*) FROM categories WHERE id = @id", new { id = entity.CategoryId });
        if (categoryExists == 0)
        {
            // Fall back: match by name within the same business unit.
            var byName = conn.QueryFirstOrDefault<int?>(
                "SELECT id FROM categories WHERE name = @name AND business_unit_id = @bu AND is_active = 1 LIMIT 1",
                new { name = entity.Name, bu = entity.BusinessUnitId });
            if (byName.HasValue)
            {
                finalCatId = byName.Value;
                resolvedCategoryId = finalCatId;
            }
            else
            {
                // Final fallback: any active category in the same business unit.
                var anyInBu = conn.QueryFirstOrDefault<int?>(
                    "SELECT id FROM categories WHERE business_unit_id = @bu AND is_active = 1 LIMIT 1",
                    new { bu = entity.BusinessUnitId });
                if (!anyInBu.HasValue)
                    throw new InvalidOperationException(
                        $"Cannot restore item '{entity.Name}' (id={originalId}): no active category exists in business unit {entity.BusinessUnitId}.");
                finalCatId = anyInBu.Value;
                resolvedCategoryId = finalCatId;
            }
        }

        // -- Resolve business_unit_id if the JSON's BU was deleted --
        var finalBuId = entity.BusinessUnitId;
        var buExists = conn.QueryFirstOrDefault<int>(
            "SELECT COUNT(*) FROM business_units WHERE id = @id", new { id = entity.BusinessUnitId });
        if (buExists == 0)
        {
            var anyBu = conn.QueryFirstOrDefault<int?>(
                "SELECT id FROM business_units WHERE is_active = 1 ORDER BY id LIMIT 1");
            if (!anyBu.HasValue)
                throw new InvalidOperationException("Cannot restore item: no active business unit exists.");
            finalBuId = anyBu.Value;
        }

        // -- Resolve SKU if it collides with another row (different id) --
        var finalSku = entity.SKU;
        var skuClash = conn.QueryFirstOrDefault<int>(
            "SELECT COUNT(*) FROM items WHERE sku = @sku AND id <> @id",
            new { sku = finalSku, id = originalId });
        if (skuClash > 0)
        {
            finalSku = $"{entity.SKU}-R{originalId}";
            resolvedSku = finalSku;
        }
        resolvedSku ??= finalSku;

        // -- Finally UPSERT --
        var sql = @"
            INSERT INTO items (id, sku, name, color, category_id, unit, business_unit_id,
                stock_qty_a, weighted_cost_a, sale_rate_a, markup_percent_a,
                stock_qty_b, weighted_cost_b, sale_rate_b, markup_percent_b,
                hsn_code, mrp_a, mrp_b,
                reorder_level, is_active, created_at, updated_at)
            VALUES (@Id, @SKU, @Name, @Color, @CategoryId, @Unit, @BusinessUnitId,
                @StockQtyA, @WeightedCostA, @SaleRateA, @MarkupPercentA,
                @StockQtyB, @WeightedCostB, @SaleRateB, @MarkupPercentB,
                @HsnCode, @MrpA, @MrpB,
                @ReorderLevel, 1, @CreatedAt, datetime('now'))
            ON CONFLICT(id) DO UPDATE SET
                sku = excluded.sku,
                name = excluded.name,
                color = excluded.color,
                category_id = excluded.category_id,
                unit = excluded.unit,
                stock_qty_a = excluded.stock_qty_a,
                weighted_cost_a = excluded.weighted_cost_a,
                sale_rate_a = excluded.sale_rate_a,
                markup_percent_a = excluded.markup_percent_a,
                stock_qty_b = excluded.stock_qty_b,
                weighted_cost_b = excluded.weighted_cost_b,
                sale_rate_b = excluded.sale_rate_b,
                markup_percent_b = excluded.markup_percent_b,
                hsn_code = excluded.hsn_code,
                mrp_a = excluded.mrp_a,
                mrp_b = excluded.mrp_b,
                reorder_level = excluded.reorder_level,
                is_active = 1,
                updated_at = datetime('now');";
        var ok = conn.Execute(sql, new
        {
            Id = originalId,
            SKU = finalSku,
            entity.Name, entity.Color, CategoryId = finalCatId, entity.Unit,
            BusinessUnitId = finalBuId,
            entity.StockQtyA, entity.WeightedCostA, entity.SaleRateA, entity.MarkupPercentA,
            entity.StockQtyB, entity.WeightedCostB, entity.SaleRateB, entity.MarkupPercentB,
            entity.HsnCode, entity.MrpA, entity.MrpB,
            entity.ReorderLevel,
            entity.CreatedAt
        }) > 0;
        return ok;
    }

    /// <summary>Overload without out params for callers that don't need the
    /// resolution report (e.g. tests).</summary>
    public bool Restore(int originalId, Item entity)
    {
        string? resolvedSku;
        int? resolvedCategoryId;
        return Restore(originalId, entity, out resolvedSku, out resolvedCategoryId);
    }

    public bool Update(Item entity)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            UPDATE items SET
                sku = @SKU, name = @Name, color = @Color, category_id = @CategoryId,
                unit = @Unit,
                stock_qty_a = @StockQtyA, weighted_cost_a = @WeightedCostA, sale_rate_a = @SaleRateA, markup_percent_a = @MarkupPercentA,
                stock_qty_b = @StockQtyB, weighted_cost_b = @WeightedCostB, sale_rate_b = @SaleRateB, markup_percent_b = @MarkupPercentB,
                hsn_code = @HsnCode, mrp_a = @MrpA, mrp_b = @MrpB,
                reorder_level = @ReorderLevel, is_active = @IsActive, updated_at = datetime('now')
            WHERE id = @Id AND business_unit_id = @activeBusinessId";
        // We deliberately do NOT update business_unit_id here — the row stays
        // in whichever business it was created in. Repartitioning requires an
        // explicit admin tool, not a single item update.
        return conn.Execute(sql, new
        {
            entity.Id, entity.SKU, entity.Name, entity.Color, entity.CategoryId, entity.Unit,
            activeBusinessId = ActiveBusinessId,
            entity.StockQtyA, entity.WeightedCostA, entity.SaleRateA, entity.MarkupPercentA,
            entity.StockQtyB, entity.WeightedCostB, entity.SaleRateB, entity.MarkupPercentB,
            entity.HsnCode, entity.MrpA, entity.MrpB,
            entity.ReorderLevel, entity.IsActive
        }) > 0;
    }

    public bool Delete(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "UPDATE items SET is_active = 0, updated_at = datetime('now') " +
            "WHERE id = @id AND business_unit_id = @activeBusinessId",
            new { id, activeBusinessId = ActiveBusinessId }) > 0;
    }

    public int GetNextBillNumber(string sequenceName)
    {
        using var conn = _db.OpenConnection();
        return (int)conn.ExecuteScalar<long>(
            $"UPDATE sequence_counters SET last_value = last_value + 1 WHERE sequence_name = @name; SELECT last_value FROM sequence_counters WHERE sequence_name = @name;",
            new { name = sequenceName });
    }

    /// <summary>
    /// Q8: weighted average cost recalculation.
    /// NewCost = ((OldQty * OldCost) + (NewQty * NewTrueCost)) / (OldQty + NewQty)
    /// If a connection is passed, uses it (caller manages transaction); otherwise opens its own.
    /// Phase B3: also scoped to the active business so the wrong tenant can never
    /// get its stock costs rewritten by another tenant's purchase.
    /// </summary>
    public void UpdateWeightedCost(int itemId, int gradeId, decimal newQty, decimal newTrueCost, IDbConnection? externalConn = null, IDbTransaction? externalTx = null)
    {
        var col_qty = gradeId == 1 ? "stock_qty_a" : "stock_qty_b";
        var col_cost = gradeId == 1 ? "weighted_cost_a" : "weighted_cost_b";

        if (externalConn != null)
        {
            // Use raw SQL to read precisely what we need
            using var readCmd = externalConn.CreateCommand();
            readCmd.Transaction = externalTx;
            readCmd.CommandText = $"SELECT stock_qty_a, weighted_cost_a, stock_qty_b, weighted_cost_b FROM items WHERE id = @id AND business_unit_id = @activeBusinessId";
            var idParam = readCmd.CreateParameter();
            idParam.ParameterName = "@id";
            idParam.Value = itemId;
            readCmd.Parameters.Add(idParam);
            var buParam = readCmd.CreateParameter();
            buParam.ParameterName = "@activeBusinessId";
            buParam.Value = ActiveBusinessId;
            readCmd.Parameters.Add(buParam);
            using var r = readCmd.ExecuteReader();
            if (!r.Read()) return;
            decimal oldQty = gradeId == 1 ? r.GetDecimal(0) : r.GetDecimal(2);
            decimal oldCost = gradeId == 1 ? r.GetDecimal(1) : r.GetDecimal(3);
            r.Close();
            decimal totalQty = oldQty + newQty;
            decimal newWeightedCost = totalQty > 0
                ? ((oldQty * oldCost) + (newQty * newTrueCost)) / totalQty
                : 0;
            // Use raw SQL UPDATE with parameters
            using var updCmd = externalConn.CreateCommand();
            updCmd.Transaction = externalTx;
            updCmd.CommandText = $"UPDATE items SET {col_qty} = @qty, {col_cost} = @cost, updated_at = datetime('now') WHERE id = @id AND business_unit_id = @activeBusinessId";
            var pQty = updCmd.CreateParameter(); pQty.ParameterName = "@qty"; pQty.Value = totalQty; updCmd.Parameters.Add(pQty);
            var pCost = updCmd.CreateParameter(); pCost.ParameterName = "@cost"; pCost.Value = newWeightedCost; updCmd.Parameters.Add(pCost);
            var pId = updCmd.CreateParameter(); pId.ParameterName = "@id"; pId.Value = itemId; updCmd.Parameters.Add(pId);
            var pBu = updCmd.CreateParameter(); pBu.ParameterName = "@activeBusinessId"; pBu.Value = ActiveBusinessId; updCmd.Parameters.Add(pBu);
            updCmd.ExecuteNonQuery();
            return;
        }

        using var conn = _db.OpenConnection();
        using (var readCmd = conn.CreateCommand())
        {
            readCmd.CommandText = $"SELECT stock_qty_a, weighted_cost_a, stock_qty_b, weighted_cost_b FROM items WHERE id = @id AND business_unit_id = @activeBusinessId";
            var pId = readCmd.CreateParameter(); pId.ParameterName = "@id"; pId.Value = itemId; readCmd.Parameters.Add(pId);
            var pBu = readCmd.CreateParameter(); pBu.ParameterName = "@activeBusinessId"; pBu.Value = ActiveBusinessId; readCmd.Parameters.Add(pBu);
            using var r = readCmd.ExecuteReader();
            if (!r.Read()) return;
            decimal oldQty = gradeId == 1 ? r.GetDecimal(0) : r.GetDecimal(2);
            decimal oldCost = gradeId == 1 ? r.GetDecimal(1) : r.GetDecimal(3);
            r.Close();
            decimal totalQty = oldQty + newQty;
            decimal newWeightedCost = totalQty > 0
                ? ((oldQty * oldCost) + (newQty * newTrueCost)) / totalQty
                : 0;
            using var updCmd = conn.CreateCommand();
            updCmd.CommandText = $"UPDATE items SET {col_qty} = @qty, {col_cost} = @cost, updated_at = datetime('now') WHERE id = @id AND business_unit_id = @activeBusinessId";
            var pQty = updCmd.CreateParameter(); pQty.ParameterName = "@qty"; pQty.Value = totalQty; updCmd.Parameters.Add(pQty);
            var pCost = updCmd.CreateParameter(); pCost.ParameterName = "@cost"; pCost.Value = newWeightedCost; updCmd.Parameters.Add(pCost);
            var pId2 = updCmd.CreateParameter(); pId2.ParameterName = "@id"; pId2.Value = itemId; updCmd.Parameters.Add(pId2);
            var pBu2 = updCmd.CreateParameter(); pBu2.ParameterName = "@activeBusinessId"; pBu2.Value = ActiveBusinessId; updCmd.Parameters.Add(pBu2);
            updCmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Q5 helper: set a grade's weighted cost DIRECTLY (not as a weighted average of
    /// old + new). Used when a transfer / re-grade / write-down needs to set the
    /// cost to an absolute value rather than a delta-based recompute.
    /// Phase B3: scoped to the active business.
    /// </summary>
    public void SetGradeCost(int itemId, int gradeId, decimal cost)
    {
        var col_cost = gradeId == 1 ? "weighted_cost_a" : "weighted_cost_b";
        using var conn = _db.OpenConnection();
        conn.Execute(
            $"UPDATE items SET {col_cost} = @cost, updated_at = datetime('now') " +
            "WHERE id = @id AND business_unit_id = @activeBusinessId",
            new { cost, id = itemId, activeBusinessId = ActiveBusinessId });
    }
}
