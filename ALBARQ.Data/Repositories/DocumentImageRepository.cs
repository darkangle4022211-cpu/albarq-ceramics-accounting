using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

public class DocumentImageRepository : IDocumentImageRepository
{
    private readonly DbContext _db;
    private readonly IWaterTanksService _businessUnits;

    public DocumentImageRepository(DbContext db, IWaterTanksService businessUnits)
    {
        _db = db;
        _businessUnits = businessUnits;
    }

    private int ActiveBusinessId => _businessUnits.CurrentBusinessId;

    public int Insert(DocumentImage doc)
    {
        using var conn = _db.OpenConnection();
        doc.BusinessUnitId = ActiveBusinessId;
        doc.CreatedAt = DateTime.UtcNow;
        doc.UpdatedAt = DateTime.UtcNow;

        var sql = @"
            INSERT INTO document_images (title, document_date, category, file_path, notes, business_unit_id, created_at, updated_at)
            VALUES (@Title, @DocumentDateStr, @Category, @FilePath, @Notes, @BusinessUnitId, datetime('now'), datetime('now'));
            SELECT last_insert_rowid();";

        var id = conn.ExecuteScalar<int>(sql, new
        {
            doc.Title,
            DocumentDateStr = doc.DocumentDate.ToString("yyyy-MM-dd"),
            doc.Category,
            doc.FilePath,
            doc.Notes,
            doc.BusinessUnitId
        });
        doc.Id = id;
        return id;
    }

    public bool Delete(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.Execute(
            "DELETE FROM document_images WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId }) > 0;
    }

    public DocumentImage? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        var raw = conn.QueryFirstOrDefault<dynamic>(
            "SELECT * FROM document_images WHERE id = @id AND business_unit_id = @bu",
            new { id, bu = ActiveBusinessId });
        if (raw == null) return null;
        return MapRow(raw);
    }

    public IEnumerable<DocumentImage> GetAll()
    {
        using var conn = _db.OpenConnection();
        var list = conn.Query<dynamic>(
            "SELECT * FROM document_images WHERE business_unit_id = @bu ORDER BY document_date DESC",
            new { bu = ActiveBusinessId });
        return list.Select(MapRow);
    }

    public IEnumerable<DocumentImage> GetByBusinessUnit(int businessUnitId)
    {
        using var conn = _db.OpenConnection();
        var list = conn.Query<dynamic>(
            "SELECT * FROM document_images WHERE business_unit_id = @bu ORDER BY document_date DESC",
            new { bu = businessUnitId });
        return list.Select(MapRow);
    }

    public IEnumerable<DocumentImage> Search(int businessUnitId, string? searchText, string? category)
    {
        using var conn = _db.OpenConnection();
        var sql = "SELECT * FROM document_images WHERE business_unit_id = @bu";
        var param = new DynamicParameters();
        param.Add("bu", businessUnitId);

        if (!string.IsNullOrWhiteSpace(category) && category != "All Categories")
        {
            sql += " AND category = @cat";
            param.Add("cat", category);
        }
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            sql += " AND (title LIKE @txt OR notes LIKE @txt)";
            param.Add("txt", "%" + searchText.Trim() + "%");
        }
        sql += " ORDER BY document_date DESC";

        var list = conn.Query<dynamic>(sql, param);
        return list.Select(MapRow);
    }

    private static DocumentImage MapRow(dynamic r)
    {
        return new DocumentImage
        {
            Id = (int)r.id,
            Title = (string)r.title,
            DocumentDate = DateTime.TryParse((string)r.document_date, out var d) ? d : DateTime.Today,
            Category = (string)r.category,
            FilePath = (string)r.file_path,
            Notes = (string)r.notes,
            BusinessUnitId = (int)r.business_unit_id,
            CreatedAt = DateTime.TryParse((string)r.created_at, out var c) ? c : DateTime.UtcNow,
            UpdatedAt = DateTime.TryParse((string)r.updated_at, out var u) ? u : DateTime.UtcNow
        };
    }
}
