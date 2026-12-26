using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// Excel/CSV import service — Q10: owner brings existing Excel data into the new system on Day 1.
/// Handles customers, suppliers, items, opening stock.
/// Per-row errors are mirrored to %TEMP%\albarq-import.log so the UI can show them.
/// </summary>
public class ExcelImportService : IExcelImportService
{
    private readonly ICustomerRepository _customers;
    private readonly ISupplierRepository _suppliers;
    private readonly IItemRepository _items;
    private readonly ILogger<ExcelImportService> _log;

    private static readonly string LogFile = Path.Combine(Path.GetTempPath(), "albarq-import.log");

    public ExcelImportService(
        ICustomerRepository customers,
        ISupplierRepository suppliers,
        IItemRepository items,
        ILogger<ExcelImportService> log)
    {
        _customers = customers;
        _suppliers = suppliers;
        _items = items;
        _log = log;
    }

    /// <summary>
    /// Expected columns: Name, Phone, Address, NTN, CreditLimit, PaymentCycle, OpeningBalance
    /// PaymentCycle: "Friday" / "Weekly" / "Monthly"
    /// </summary>
    public int ImportCustomers(string csvPath)
    {
        if (!File.Exists(csvPath)) throw new FileNotFoundException(csvPath);
        int count = 0;

        using var reader = new StreamReader(csvPath);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = null
        });

        csv.Read();
        csv.ReadHeader();
        int rowNum = 1;
        while (csv.Read())
        {
            rowNum++;
            try
            {
                var name = csv.GetField("Name") ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                var customer = new Customer
                {
                    Name = name.Trim(),
                    Phone = NullIfEmpty(csv.GetField("Phone")),
                    Address = NullIfEmpty(csv.GetField("Address")),
                    NTN = NullIfEmpty(csv.GetField("NTN")),
                    CreditLimit = ParseDecimal(csv.GetField("CreditLimit")),
                    PaymentCycleId = ParseCycle(csv.GetField("PaymentCycle")),
                    OpeningBalance = ParseDecimal(csv.GetField("OpeningBalance"))
                };
                _customers.Insert(customer);
                count++;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to import customer row, skipping");
                LogRowError("Customer", rowNum, csv.Context.Parser.RawRecord ?? "", ex);
            }
        }
        _log.LogInformation("Imported {Count} customers from {File}", count, csvPath);
        return count;
    }

    public int ImportSuppliers(string csvPath)
    {
        if (!File.Exists(csvPath)) throw new FileNotFoundException(csvPath);
        int count = 0;

        using var reader = new StreamReader(csvPath);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = null
        });

        csv.Read();
        csv.ReadHeader();
        int rowNum = 1;
        while (csv.Read())
        {
            rowNum++;
            try
            {
                var name = csv.GetField("Name") ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                var supplier = new Supplier
                {
                    Name = name.Trim(),
                    Phone = NullIfEmpty(csv.GetField("Phone")),
                    Address = NullIfEmpty(csv.GetField("Address")),
                    NTN = NullIfEmpty(csv.GetField("NTN")),
                    PaymentTermsDays = (int)ParseDecimal(csv.GetField("PaymentTermsDays"), 30),
                    OpeningBalance = ParseDecimal(csv.GetField("OpeningBalance"))
                };
                _suppliers.Insert(supplier);
                count++;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to import supplier row, skipping");
                LogRowError("Supplier", rowNum, csv.Context.Parser.RawRecord ?? "", ex);
            }
        }
        _log.LogInformation("Imported {Count} suppliers from {File}", count, csvPath);
        return count;
    }

    /// <summary>
    /// Expected columns: SKU, Name, Color, Category, Unit, Cost, SaleRate, ReorderLevel, StockA, StockB
    /// </summary>
    public int ImportItems(string csvPath)
    {
        if (!File.Exists(csvPath)) throw new FileNotFoundException(csvPath);
        int count = 0;

        using var reader = new StreamReader(csvPath);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = null
        });

        csv.Read();
        csv.ReadHeader();
        int rowNum = 1;
        while (csv.Read())
        {
            rowNum++;
            try
            {
                var sku = csv.GetField("SKU") ?? "";
                var name = csv.GetField("Name") ?? "";
                if (string.IsNullOrWhiteSpace(sku) || string.IsNullOrWhiteSpace(name)) continue;

                var item = new Item
                {
                    SKU = sku.Trim(),
                    Name = name.Trim(),
                    Color = NullIfEmpty(csv.GetField("Color")),
                    CategoryId = ParseCategory(csv.GetField("Category")),
                    Unit = NullIfEmpty(csv.GetField("Unit")) ?? "pcs",
                    StockQtyA = ParseDecimal(csv.GetField("StockA")),
                    WeightedCostA = ParseDecimal(csv.GetField("Cost")),
                    SaleRateA = ParseDecimal(csv.GetField("SaleRate")),
                    StockQtyB = ParseDecimal(csv.GetField("StockB")),
                    ReorderLevel = (int)ParseDecimal(csv.GetField("ReorderLevel"), 0)
                };
                _items.Insert(item);
                count++;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to import item row, skipping");
                LogRowError("Item", rowNum, csv.Context.Parser.RawRecord ?? "", ex);
            }
        }
        _log.LogInformation("Imported {Count} items from {File}", count, csvPath);
        return count;
    }

    /// <summary>
    /// For items already imported, set opening stock levels.
    /// Expected columns: SKU, StockA, StockB, CostA
    /// </summary>
    public int ImportOpeningStock(string csvPath)
    {
        if (!File.Exists(csvPath)) throw new FileNotFoundException(csvPath);
        int count = 0;

        using var reader = new StreamReader(csvPath);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = null
        });

        csv.Read();
        csv.ReadHeader();
        int rowNum = 1;
        while (csv.Read())
        {
            rowNum++;
            try
            {
                var sku = csv.GetField("SKU") ?? "";
                if (string.IsNullOrWhiteSpace(sku)) continue;

                var item = _items.GetBySKU(sku.Trim());
                if (item == null)
                {
                    _log.LogWarning("SKU {SKU} not found, skipping opening stock", sku);
                    LogRowError("OpeningStock", rowNum, $"SKU={sku}", new KeyNotFoundException($"SKU '{sku}' not found in items table."));
                    continue;
                }
                item.StockQtyA = ParseDecimal(csv.GetField("StockA"));
                item.StockQtyB = ParseDecimal(csv.GetField("StockB"));
                item.WeightedCostA = ParseDecimal(csv.GetField("CostA"), item.WeightedCostA);
                item.WeightedCostB = ParseDecimal(csv.GetField("CostB"), item.WeightedCostB);
                _items.Update(item);
                count++;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to import opening stock row, skipping");
                LogRowError("OpeningStock", rowNum, csv.Context.Parser.RawRecord ?? "", ex);
            }
        }
        return count;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static decimal ParseDecimal(string? s, decimal defaultValue = 0)
    {
        if (string.IsNullOrWhiteSpace(s)) return defaultValue;
        return decimal.TryParse(s.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : defaultValue;
    }

    /// <summary>Mirror an error to a per-run log file so the UI can show per-row import errors.</summary>
    private void LogRowError(string entityType, int rowNum, string raw, Exception ex)
    {
        try
        {
            var line = $"[{DateTime.Now:HH:mm:ss}] {entityType} row {rowNum} ({raw}) failed: {ex.GetType().Name}: {ex.Message}";
            File.AppendAllText(LogFile, line + Environment.NewLine);
        }
        catch { /* never let logging fail the import */ }
    }
    private static int ParseCycle(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return (int)PaymentCycle.Friday;
        return s.Trim().ToLowerInvariant() switch
        {
            "friday" or "jummah" or "جمعہ" => (int)PaymentCycle.Friday,
            "weekly" or "haftawaar" => (int)PaymentCycle.Weekly,
            "monthly" or "maahana" => (int)PaymentCycle.Monthly,
            _ => (int)PaymentCycle.Friday
        };
    }
    private static int ParseCategory(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 1;
        return s.Trim().ToLowerInvariant() switch
        {
            "ceramics" or "سرامکس" => 1,
            "plastic" or "پلاسٹک" => 2,
            "geyser" or "گیزر" => 3,
            "shower plastic" or "شاور پلاسٹک" => 4,
            "shower steel" or "شاور سٹیل" => 5,
            "commode" or "کمode" => 6,
            "tank" or "ٹینک" => 7,
            _ => 1
        };
    }
}
