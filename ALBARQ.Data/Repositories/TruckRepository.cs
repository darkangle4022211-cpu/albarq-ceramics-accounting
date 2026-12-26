using System;
using System.Collections.Generic;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using Dapper;

namespace ALBARQ.Data.Repositories;

/// <summary>
/// Truck (Mazda) — supplier delivery vehicle records. FR-PUR-003.
/// Used on every purchase so you know which truck brought which material
/// (and which driver is responsible for the load).
/// </summary>
public class TruckRepository : ITruckRepository
{
    private readonly DbContext _db;
    public TruckRepository(DbContext db) => _db = db;

    public Truck? GetById(int id)
    {
        using var conn = _db.OpenConnection();
        return conn.QueryFirstOrDefault<Truck>(
            "SELECT id, number AS Number, driver_name AS DriverName, size_id AS SizeId, " +
            "capacity AS Capacity, is_active AS IsActive, created_at AS CreatedAt " +
            "FROM trucks WHERE id = @id", new { id });
    }

    public IEnumerable<Truck> GetAll()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Truck>(
            "SELECT id, number AS Number, driver_name AS DriverName, size_id AS SizeId, " +
            "capacity AS Capacity, is_active AS IsActive, created_at AS CreatedAt " +
            "FROM trucks ORDER BY is_active DESC, number");
    }

    public IEnumerable<Truck> GetActive()
    {
        using var conn = _db.OpenConnection();
        return conn.Query<Truck>(
            "SELECT id, number AS Number, driver_name AS DriverName, size_id AS SizeId, " +
            "capacity AS Capacity, is_active AS IsActive, created_at AS CreatedAt " +
            "FROM trucks WHERE is_active = 1 ORDER BY number");
    }

    public Truck? GetByNumber(string number)
    {
        using var conn = _db.OpenConnection();
        return conn.QueryFirstOrDefault<Truck>(
            "SELECT id, number AS Number, driver_name AS DriverName, size_id AS SizeId, " +
            "capacity AS Capacity, is_active AS IsActive, created_at AS CreatedAt " +
            "FROM trucks WHERE number = @number", new { number });
    }

    public int Insert(Truck entity)
    {
        if (string.IsNullOrWhiteSpace(entity.Number))
            throw new ArgumentException("Truck number is required.", nameof(entity));

        using var conn = _db.OpenConnection();
        var id = conn.ExecuteScalar<int>(@"
            INSERT INTO trucks (number, driver_name, size_id, capacity, is_active, created_at)
            VALUES (@Number, @DriverName, @SizeId, @Capacity, @IsActive, @CreatedAt);
            SELECT last_insert_rowid();",
            new
            {
                entity.Number,
                entity.DriverName,
                entity.SizeId,
                entity.Capacity,
                IsActive = entity.IsActive ? 1 : 0,
                CreatedAt = DateTime.UtcNow.ToString("o")
            });
        entity.Id = id;
        return id;
    }

    public bool Update(Truck entity)
    {
        if (entity.Id <= 0) return false;
        using var conn = _db.OpenConnection();
        var rows = conn.Execute(@"
            UPDATE trucks
               SET number = @Number,
                   driver_name = @DriverName,
                   size_id = @SizeId,
                   capacity = @Capacity,
                   is_active = @IsActive
             WHERE id = @Id",
            new
            {
                entity.Id,
                entity.Number,
                entity.DriverName,
                entity.SizeId,
                entity.Capacity,
                IsActive = entity.IsActive ? 1 : 0
            });
        return rows > 0;
    }

    public bool Delete(int id)
    {
        using var conn = _db.OpenConnection();
        // Soft-delete: flip is_active. Never hard-delete because purchase history
        // still references this truck.
        var rows = conn.Execute(
            "UPDATE trucks SET is_active = 0 WHERE id = @id AND is_active = 1", new { id });
        return rows > 0;
    }

    /// <summary>Phase Z: restore from trash (UPSERT preserving original id).</summary>
    public bool Restore(int originalId, Truck entity)
    {
        using var conn = _db.OpenConnection();
        var sql = @"
            INSERT INTO trucks (id, number, driver_name, size_id, capacity, is_active, created_at)
            VALUES (@Id, @Number, @DriverName, @SizeId, @Capacity, 1, @CreatedAt)
            ON CONFLICT(id) DO UPDATE SET
                number = excluded.number, driver_name = excluded.driver_name,
                size_id = excluded.size_id, capacity = excluded.capacity,
                is_active = 1;";
        return conn.Execute(sql, new
        {
            Id = originalId,
            entity.Number, entity.DriverName, entity.SizeId, entity.Capacity,
            entity.CreatedAt
        }) > 0;
    }
}
