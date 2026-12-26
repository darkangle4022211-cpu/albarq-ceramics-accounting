using System;
using System.Linq;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;

namespace ALBARQ.Services.Seed;

/// <summary>
/// Seeds the DB with realistic sample data on first launch so the user
/// can poke around the UI before entering their own data.
/// Idempotent: skips if any data already exists.
/// </summary>
public class SampleDataSeeder
{
    private readonly ICustomerRepository _customers;
    private readonly ISupplierRepository _suppliers;
    private readonly IItemRepository _items;
    private readonly ITruckRepository _trucks;

    public SampleDataSeeder(
        ICustomerRepository customers,
        ISupplierRepository suppliers,
        IItemRepository items,
        ITruckRepository trucks)
    {
        _customers = customers;
        _suppliers = suppliers;
        _items = items;
        _trucks = trucks;
    }

    public SeedResult Seed()
    {
        // Idempotency — if any core table is non-empty, skip
        if (_customers.GetAll().Any() || _suppliers.GetAll().Any() || _items.GetAll().Any())
        {
            return new SeedResult
            {
                Skipped = true,
                Message = "Database already has data — sample seed skipped."
            };
        }

        var customers = SeedCustomers();
        var suppliers = SeedSuppliers();
        var items = SeedItems();
        var trucks = SeedTrucks();

        return new SeedResult
        {
            Skipped = false,
            Message = $"Sample data seeded: {customers} customer(s), {suppliers} supplier(s), " +
                      $"{items} item(s), {trucks} truck(s)."
        };
    }

    private int SeedCustomers()
    {
        var list = new[]
        {
            new Customer { Name = "Muhammad Aslam Traders", Phone = "0300-1234567",
                Address = "Main Bazaar, Gujranwala", NTN = "1234567-8",
                CreditLimit = 200000, PaymentCycleId = 2, OpeningBalance = 45000 },
            new Customer { Name = "Hassan Ceramics", Phone = "0321-9876543",
                Address = "Sialkot Road", NTN = "2345678-9",
                CreditLimit = 150000, PaymentCycleId = 2, OpeningBalance = 12000 },
            new Customer { Name = "Karachi Tiles & Sanitary", Phone = "0333-5551212",
                Address = "Shahrah-e-Faisal, Karachi", NTN = "3456789-0",
                CreditLimit = 500000, PaymentCycleId = 4, OpeningBalance = 85000 },
            new Customer { Name = "Lahore Sanitary Store", Phone = "0301-7778899",
                Address = "Hall Road, Lahore", NTN = "4567890-1",
                CreditLimit = 100000, PaymentCycleId = 3, OpeningBalance = 0 },
            new Customer { Name = "Faisalabad Marble House", Phone = "0322-4445566",
                Address = "Jaranwala Road, Faisalabad", NTN = "5678901-2",
                CreditLimit = 300000, PaymentCycleId = 2, OpeningBalance = 22000 }
        };
        foreach (var c in list) _customers.Insert(c);
        return list.Length;
    }

    private int SeedSuppliers()
    {
        var list = new[]
        {
            new Supplier { Name = "Master Tiles (Pvt) Ltd", Phone = "042-3500000",
                Address = "Industrial Estate, Lahore", NTN = "1111111-1",
                Notes = "Contact: Mr. Kashif", OpeningBalance = 0 },
            new Supplier { Name = "Sonex Sanitary Works", Phone = "042-3600000",
                Address = "Multan Road, Lahore", NTN = "2222222-2",
                Notes = "Contact: Mr. Imran", OpeningBalance = 15000 },
            new Supplier { Name = "Gujranwala Ceramics", Phone = "055-3800000",
                Address = "Small Industrial Estate, Gujranwala", NTN = "3333333-3",
                Notes = "Contact: Mr. Bilal", OpeningBalance = 8000 }
        };
        foreach (var s in list) _suppliers.Insert(s);
        return list.Length;
    }

    private int SeedItems()
    {
        // CategoryId is 1=Ceramics, 2=Plastic, 3=Geysers, 4=Shower Plastic,
        // 5=Shower Steel, 6=Commode Covers, 7=Water Tanks
        // Sanitary items get CategoryId=2 (closest match in base categories).
        var list = new[]
        {
            new Item { SKU = "TILE-1212-WHT", Name = "Master Tile 12x12 White", Color = "White",
                CategoryId = 1, Unit = "sqft",
                StockQtyA = 500, WeightedCostA = 55, SaleRateA = 85,
                StockQtyB = 30, WeightedCostB = 55, SaleRateB = 70,
                ReorderLevel = 100 },
            new Item { SKU = "TILE-1212-IVR", Name = "Master Tile 12x12 Ivory", Color = "Ivory",
                CategoryId = 1, Unit = "sqft",
                StockQtyA = 420, WeightedCostA = 55, SaleRateA = 85,
                StockQtyB = 20, WeightedCostB = 55, SaleRateB = 70,
                ReorderLevel = 100 },
            new Item { SKU = "TILE-1616-BGE", Name = "Master Tile 16x16 Beige", Color = "Beige",
                CategoryId = 1, Unit = "sqft",
                StockQtyA = 280, WeightedCostA = 78, SaleRateA = 120,
                StockQtyB = 15, WeightedCostB = 78, SaleRateB = 95,
                ReorderLevel = 80 },
            new Item { SKU = "TILE-2020-GRY", Name = "Master Tile 20x20 Grey", Color = "Grey",
                CategoryId = 1, Unit = "sqft",
                StockQtyA = 150, WeightedCostA = 95, SaleRateA = 145,
                StockQtyB = 10, WeightedCostB = 95, SaleRateB = 115,
                ReorderLevel = 60 },
            new Item { SKU = "WC-STD-WHT", Name = "Standard WC White", Color = "White",
                CategoryId = 2, Unit = "pcs",
                StockQtyA = 18, WeightedCostA = 8500, SaleRateA = 12000,
                StockQtyB = 0, WeightedCostB = 8500, SaleRateB = 9500,
                ReorderLevel = 5 },
            new Item { SKU = "WC-DLX-IVR", Name = "Deluxe WC Ivory", Color = "Ivory",
                CategoryId = 2, Unit = "pcs",
                StockQtyA = 8, WeightedCostA = 14000, SaleRateA = 19500,
                StockQtyB = 1, WeightedCostB = 14000, SaleRateB = 15500,
                ReorderLevel = 3 },
            new Item { SKU = "BASIN-PED-WHT", Name = "Pedestal Basin White", Color = "White",
                CategoryId = 2, Unit = "pcs",
                StockQtyA = 25, WeightedCostA = 4200, SaleRateA = 6500,
                StockQtyB = 0, WeightedCostB = 4200, SaleRateB = 5200,
                ReorderLevel = 8 },
            new Item { SKU = "TAP-MIX-CHR", Name = "Mixer Tap Chrome", Color = "Chrome",
                CategoryId = 4, Unit = "pcs",
                StockQtyA = 40, WeightedCostA = 1800, SaleRateA = 2800,
                StockQtyB = 2, WeightedCostB = 1800, SaleRateB = 2200,
                ReorderLevel = 10 },
            new Item { SKU = "PIPE-PVC-4IN", Name = "PVC Pipe 4 inch", Color = "Grey",
                CategoryId = 2, Unit = "ft",
                StockQtyA = 600, WeightedCostA = 95, SaleRateA = 140,
                StockQtyB = 0, WeightedCostB = 95, SaleRateB = 110,
                ReorderLevel = 200 },
            new Item { SKU = "CEMENT-OPC", Name = "Portland Cement OPC 50kg", Color = "Grey",
                CategoryId = 1, Unit = "bag",
                StockQtyA = 120, WeightedCostA = 1100, SaleRateA = 1350,
                StockQtyB = 0, WeightedCostB = 1100, SaleRateB = 1050,
                ReorderLevel = 30 },
            // Water-tanks business unit (BusinessUnitId=2) so the user can see the
            // business-unit filter actually changing what's shown.
            new Item { SKU = "WT-1000G-BLU", Name = "Water Tank 1000 Gallon Blue", Color = "Blue",
                CategoryId = 7, Unit = "pcs", BusinessUnitId = 2,
                StockQtyA = 25, WeightedCostA = 12000, SaleRateA = 15500,
                StockQtyB = 0, WeightedCostB = 12000, SaleRateB = 13000,
                ReorderLevel = 5 },
            new Item { SKU = "WT-1500G-BLK", Name = "Water Tank 1500 Gallon Black", Color = "Black",
                CategoryId = 7, Unit = "pcs", BusinessUnitId = 2,
                StockQtyA = 15, WeightedCostA = 18000, SaleRateA = 22500,
                StockQtyB = 0, WeightedCostB = 18000, SaleRateB = 19000,
                ReorderLevel = 3 }
        };
        foreach (var i in list) _items.Insert(i);
        return list.Length;
    }

    private int SeedTrucks()
    {
        var list = new[]
        {
            new Truck { Number = "LEB-1234", DriverName = "Mr. Sajid", SizeId = 3,
                Capacity = "Mazda 18-ton" },
            new Truck { Number = "LEB-5678", DriverName = "Mr. Tariq", SizeId = 2,
                Capacity = "Medium 8-ton" },
            new Truck { Number = "RWP-9012", DriverName = "Mr. Jamil", SizeId = 1,
                Capacity = "Suzuki Carry 1.5-ton" }
        };
        foreach (var t in list) _trucks.Insert(t);
        return list.Length;
    }
}

public class SeedResult
{
    public bool Skipped { get; set; }
    public string Message { get; set; } = string.Empty;
}
