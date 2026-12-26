using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ALBARQ.Core.Interfaces;

namespace ALBARQ.Desktop.Services;

/// <summary>
/// Soft-delete + JSON backup to %LOCALAPPDATA%\ALBARQ\trash\.
/// Each deleted entity is dumped as a timestamped JSON file so it can be
/// restored or inspected later. Original entity is marked is_inactive=1
/// (or is_active=0 for items) in the database.
/// </summary>
public static class TrashService
{
    public static string TrashFolder
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ALBARQ", "trash");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>
    /// Dump the entity to trash as {Type}-{Id}-{yyyyMMddHHmmss}.json.
    /// Returns the full path of the dump file.
    /// </summary>
    public static string Backup<T>(string entityType, int id, T entity) where T : class
    {
        try
        {
            var ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var fileName = $"{entityType}-{id}-{ts}.json";
            var path = Path.Combine(TrashFolder, fileName);
            var json = JsonSerializer.Serialize(entity, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
            return path;
        }
        catch
        {
            // Never let the trash dump failure block a delete.
            return "";
        }
    }

    public static IEnumerable<TrashFile> List()
    {
        var dir = TrashFolder;
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.GetFiles(dir, "*.json"))
        {
            yield return new TrashFile
            {
                FilePath = f,
                FileName = Path.GetFileName(f),
                SizeBytes = new FileInfo(f).Length,
                DeletedAt = File.GetLastWriteTime(f)
            };
        }
    }

    /// <summary>
    /// Phase N: explicit repository overload for testability AND to break the
    /// dependency on ALBARQ.Desktop.App.Services (which is null in any non-WPF
    /// host like DiagTest). When called from the UI, the parameterless overload
    /// falls through to App.Services.
    /// </summary>
    public static bool Restore(string filePath, ICustomerRepository customerRepo,
        ISupplierRepository supplierRepo, IItemRepository itemRepo,
        ITruckRepository truckRepo, IExpenseRepository expenseRepo,
        out string message)
    {
        try
        {
            var fileName = Path.GetFileNameWithoutExtension(filePath);
            // Format: {type}-{id}-{ts}
            var parts = fileName.Split('-');
            if (parts.Length < 2) { message = "Invalid trash filename format."; return false; }
            var entityType = parts[0];
            if (!int.TryParse(parts[1], out var id)) { message = "Invalid entity id in filename."; return false; }

            var json = File.ReadAllText(filePath);
            using var doc = System.Text.Json.JsonDocument.Parse(json);

            switch (entityType)
            {
                case "Customer":
                    {
                        if (customerRepo == null) { message = "Customer repository not available."; return false; }
                        var cust = System.Text.Json.JsonSerializer.Deserialize<ALBARQ.Core.Models.Customer>(json);
                        if (cust == null) { message = "Could not deserialize customer JSON."; return false; }
                        // Phase Z: UPSERT preserves the original id from the trash file
                        // AND handles BOTH the soft-delete case (row exists with
                        // is_inactive=1 → flips back to 0) AND the hard-delete case
                        // (row doesn't exist anymore → INSERT with the original id).
                        // Previous Update-only approach returned false when the row
                        // was hard-deleted (e.g. after a destructive Phase I QA test).
                        var ok = customerRepo.Restore(id, cust);
                        message = ok ? $"Customer #{cust.Id} '{cust.Name}' restored from trash." : "Customer restore: row not found.";
                        return ok;
                    }
                case "Supplier":
                    {
                        if (supplierRepo == null) { message = "Supplier repository not available."; return false; }
                        var sup = System.Text.Json.JsonSerializer.Deserialize<ALBARQ.Core.Models.Supplier>(json);
                        if (sup == null) { message = "Could not deserialize supplier JSON."; return false; }
                        var ok = supplierRepo.Restore(id, sup);
                        message = ok ? $"Supplier #{sup.Id} '{sup.Name}' restored from trash." : "Supplier restore: row not found.";
                        return ok;
                    }
                case "Item":
                    {
                        if (itemRepo == null) { message = "Item repository not available."; return false; }
                        var it = System.Text.Json.JsonSerializer.Deserialize<ALBARQ.Core.Models.Item>(json);
                        if (it == null) { message = "Could not deserialize item JSON."; return false; }
                        // Phase AA: use the smart Restore that remaps stale references.
                        // After Phase I QA tests (or any time the JSON references
                        // a category/BU/SKU that's been reused), the plain UPSERT
                        // failed with UNIQUE/FK violations. Smart restore:
                        //   - resolves category by name if category_id was deleted
                        //   - falls back to active BU if business_unit_id was deleted
                        //   - appends "-R{originalId}" to SKU if another active row
                        //     has the same SKU
                        // The caller is told what was remapped so the user can
                        // spot it in the Stock list.
                        var ok = itemRepo.Restore(id, it, out var resolvedSku, out var resolvedCatId);
                        if (ok)
                        {
                            var remaps = new List<string>();
                            if (resolvedSku != null && resolvedSku != it.SKU)
                                remaps.Add($"SKU '{it.SKU}' → '{resolvedSku}'");
                            if (resolvedCatId.HasValue && resolvedCatId.Value != it.CategoryId)
                                remaps.Add($"category {it.CategoryId} → {resolvedCatId.Value}");
                            var remapNote = remaps.Count > 0 ? $"  (auto-fixed: {string.Join(", ", remaps)})" : "";
                            message = $"Item #{it.Id} '{resolvedSku ?? it.SKU}' restored from trash.{remapNote}";
                        }
                        else
                        {
                            message = "Item restore: row not found.";
                        }
                        return ok;
                    }
                case "Truck":
                    {
                        if (truckRepo == null) { message = "Truck repository not available."; return false; }
                        var tr = System.Text.Json.JsonSerializer.Deserialize<ALBARQ.Core.Models.Truck>(json);
                        if (tr == null) { message = "Could not deserialize truck JSON."; return false; }
                        var ok = truckRepo.Restore(id, tr);
                        message = ok ? $"Truck #{tr.Id} '{tr.Number}' restored from trash." : "Truck restore: row not found.";
                        return ok;
                    }
                case "Expense":
                    {
                        if (expenseRepo == null) { message = "Expense repository not available."; return false; }
                        var ex = System.Text.Json.JsonSerializer.Deserialize<ALBARQ.Core.Models.Expense>(json);
                        if (ex == null) { message = "Could not deserialize expense JSON."; return false; }
                        var ok = expenseRepo.Restore(id, ex);
                        message = ok ? $"Expense #{ex.Id} '{ex.VoucherNumber}' restored from trash." : "Expense restore: row not found.";
                        return ok;
                    }
                case "Sale":
                    {
                        message = "Voided sales cannot be unvoided from trash. Use a fresh sale instead.";
                        return false;
                    }
                default:
                    message = $"Restore for type '{entityType}' is not supported.";
                    return false;
            }
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    /// <summary>UI convenience overload: looks up repositories from App.Services.</summary>
    public static bool Restore(string filePath, out string message)
    {
        var sp = ALBARQ.Desktop.App.Services;
        if (sp == null) { message = "Service provider not available; cannot restore."; return false; }
        return Restore(
            filePath,
            (ICustomerRepository)sp.GetService(typeof(ICustomerRepository))!,
            (ISupplierRepository)sp.GetService(typeof(ISupplierRepository))!,
            (IItemRepository)sp.GetService(typeof(IItemRepository))!,
            (ITruckRepository)sp.GetService(typeof(ITruckRepository))!,
            (IExpenseRepository)sp.GetService(typeof(IExpenseRepository))!,
            out message);
    }

    /// <summary>
    /// Permanently delete a single trash file. The record it represents is GONE — no
    /// restore possible. Used by the "Delete Forever" button in TrashView. Caller
    /// should show a confirmation dialog before calling.
    /// </summary>
    public static bool DeleteForever(string filePath, out string message)
    {
        try
        {
            if (!File.Exists(filePath)) { message = "File not found."; return false; }
            File.Delete(filePath);
            message = "Permanently deleted. The record is gone — cannot be restored.";
            return true;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Permanently delete ALL files in the trash folder. Used by "Empty Trash" button.
    /// Caller should show a confirmation dialog before calling.
    /// </summary>
    public static int EmptyTrash(out string message)
    {
        try
        {
            if (!Directory.Exists(TrashFolder)) { message = "Trash folder does not exist."; return 0; }
            int count = 0;
            foreach (var f in Directory.GetFiles(TrashFolder))
            {
                try { File.Delete(f); count++; }
                catch { /* skip locked files */ }
            }
            message = $"Permanently deleted {count} file(s) from trash.";
            return count;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return 0;
        }
    }
}

public class TrashFile
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime DeletedAt { get; set; }
    public string EntityType
    {
        get
        {
            var n = Path.GetFileNameWithoutExtension(FileName);
            var dash = n.IndexOf('-');
            return dash > 0 ? n.Substring(0, dash) : n;
        }
    }
    public int? EntityId
    {
        get
        {
            var n = Path.GetFileNameWithoutExtension(FileName);
            var parts = n.Split('-');
            if (parts.Length >= 2 && int.TryParse(parts[1], out var id)) return id;
            return null;
        }
    }
}
