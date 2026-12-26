using System.Collections.Generic;
using System.Data;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data;
using Dapper;

namespace ALBARQ.Data.Repositories;

/// <summary>
/// Phase V: Read-only repository for item categories. Exists primarily to populate
/// the ComboBox in the StockListView so users don't have to type raw category IDs.
/// </summary>
public class CategoryRepository : ICategoryRepository
{
    private readonly DbContext _db;

    public CategoryRepository(DbContext db)
    {
        _db = db;
    }

    public IEnumerable<Category> GetAll()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Category>(
            "SELECT id AS Id, name AS Name, roman_urdu_name AS RomanUrduName, " +
            "business_unit_id AS BusinessUnitId, is_active AS IsActive " +
            "FROM categories WHERE is_active = 1 ORDER BY business_unit_id, name;"
        ).ToList();
    }

    public IEnumerable<Category> GetForBusinessUnit(int businessUnitId)
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Category>(
            "SELECT id AS Id, name AS Name, roman_urdu_name AS RomanUrduName, " +
            "business_unit_id AS BusinessUnitId, is_active AS IsActive " +
            "FROM categories WHERE is_active = 1 AND business_unit_id = @bu ORDER BY name;",
            new { bu = businessUnitId }
        ).ToList();
    }

    public Category? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.QueryFirstOrDefault<Category>(
            "SELECT id AS Id, name AS Name, roman_urdu_name AS RomanUrduName, " +
            "business_unit_id AS BusinessUnitId, is_active AS IsActive " +
            "FROM categories WHERE id = @id;",
            new { id }
        );
    }

    /// <summary>
    /// Phase BH: insert a new category row. Stamps with the active business
    /// unless the caller already set BusinessUnitId. Returns last_insert_rowid().
    /// </summary>
    public int Insert(Category category)
    {
        using var conn = _db.OpenConnection();
        var newId = conn.ExecuteScalar<int>(@"
            INSERT INTO categories (name, roman_urdu_name, business_unit_id, is_active)
            VALUES (@Name, @RomanUrduName, @BusinessUnitId, COALESCE(@IsActive, 1));
            SELECT last_insert_rowid();",
            new
            {
                category.Name,
                RomanUrduName = category.RomanUrduName,
                category.BusinessUnitId,
                IsActive = category.IsActive ? 1 : 0
            });
        // Phase BI Plus v20: set category.Id so the caller's reference
        // (EditCategoryId in ItemFormViewModel) gets the new ID.
        category.Id = newId;
        return newId;
    }
}
