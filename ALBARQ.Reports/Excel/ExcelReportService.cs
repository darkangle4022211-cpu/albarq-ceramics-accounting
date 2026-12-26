using System;
using System.Collections.Generic;
using System.IO;
using ALBARQ.Core.Models;
using ALBARQ.Data.Repositories;
using ClosedXML.Excel;

namespace ALBARQ.Reports.Excel;

/// <summary>
/// Excel report service — ClosedXML.
/// Same data as PDF reports, but in .xlsx for owner to slice/dice.
/// </summary>
public class ExcelReportService
{
    public void ExportCustomerStatement(string outputPath, Customer customer, IEnumerable<LedgerEntry> entries, DateTime from, DateTime to)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Statement");

        ws.Cell("A1").Value = "AL-BARQ Ceramics & Sanitary";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A1").Style.Font.FontColor = XLColor.FromHtml("#C8102E");

        ws.Cell("A2").Value = "Customer Statement";
        ws.Cell("A3").Value = $"Customer: {customer.Name}";
        ws.Cell("A4").Value = $"Phone: {customer.Phone ?? "-"}";
        ws.Cell("A5").Value = $"Period: {from:dd-MMM-yyyy} to {to:dd-MMM-yyyy}";

        var headerRow = 7;
        ws.Cell(headerRow, 1).Value = "Date";
        ws.Cell(headerRow, 2).Value = "Type";
        ws.Cell(headerRow, 3).Value = "Ref";
        ws.Cell(headerRow, 4).Value = "Notes";
        ws.Cell(headerRow, 5).Value = "Debit (Rs.)";
        ws.Cell(headerRow, 6).Value = "Credit (Rs.)";
        ws.Cell(headerRow, 7).Value = "Balance (Rs.)";
        ws.Range(headerRow, 1, headerRow, 7).Style.Font.Bold = true;
        ws.Range(headerRow, 1, headerRow, 7).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        var row = headerRow + 1;
        foreach (var e in entries)
        {
            ws.Cell(row, 1).Value = e.Date.ToString("dd-MMM-yyyy");
            ws.Cell(row, 2).Value = e.DocumentType;
            ws.Cell(row, 3).Value = e.DocumentRef;
            ws.Cell(row, 4).Value = e.Notes ?? "";
            if (e.Debit > 0) ws.Cell(row, 5).Value = e.Debit;
            if (e.Credit > 0) ws.Cell(row, 6).Value = e.Credit;
            ws.Cell(row, 7).Value = e.RunningBalance;
            row++;
        }

        // Format money columns
        ws.Columns(5, 7).Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();

        wb.SaveAs(outputPath);
    }

    public void ExportMonthlyPL(string outputPath, DateTime month, IEnumerable<ProfitAndLossLine> lines, string businessName)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("P&L");

        ws.Cell("A1").Value = businessName;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A2").Value = $"Profit & Loss — {month:MMMM yyyy}";

        var row = 4;
        ws.Cell(row, 1).Value = "Category";
        ws.Cell(row, 2).Value = "Amount (Rs.)";
        ws.Range(row, 1, row, 2).Style.Font.Bold = true;
        ws.Range(row, 1, row, 2).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        row++;

        foreach (var line in lines)
        {
            ws.Cell(row, 1).Value = line.IsHeader || line.IsTotal ? line.Category : "  " + line.Category;
            ws.Cell(row, 1).Style.Font.Bold = line.IsHeader || line.IsTotal;
            if (!line.IsHeader)
            {
                ws.Cell(row, 2).Value = line.Amount;
                ws.Cell(row, 2).Style.NumberFormat.Format = "#,##0.00";
                ws.Cell(row, 2).Style.Font.Bold = line.IsTotal;
                if (line.IsTotal && line.Amount < 0) ws.Cell(row, 2).Style.Font.FontColor = XLColor.Red;
            }
            row++;
        }

        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    public void ExportStockList(string outputPath, IEnumerable<Item> items)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Stock");

        var headers = new[] { "SKU", "Name", "Color", "Category", "Unit", "Stock A", "Cost A", "Sale Rate A", "Stock B", "Cost B", "Sale Rate B", "Reorder Level" };
        for (int i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
        ws.Range(1, 1, 1, headers.Length).Style.Font.Bold = true;
        ws.Range(1, 1, 1, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        var row = 2;
        foreach (var i in items)
        {
            ws.Cell(row, 1).Value = i.SKU;
            ws.Cell(row, 2).Value = i.Name;
            ws.Cell(row, 3).Value = i.Color ?? "";
            // CategoryId displayed as number — UI layer formats the name
            ws.Cell(row, 4).Value = i.CategoryId.ToString();
            ws.Cell(row, 5).Value = i.Unit;
            ws.Cell(row, 6).Value = i.StockQtyA;
            ws.Cell(row, 7).Value = i.WeightedCostA;
            ws.Cell(row, 8).Value = i.SaleRateA;
            ws.Cell(row, 9).Value = i.StockQtyB;
            ws.Cell(row, 10).Value = i.WeightedCostB;
            ws.Cell(row, 11).Value = i.SaleRateB;
            ws.Cell(row, 12).Value = i.ReorderLevel;
            row++;
        }

        ws.Columns(6, 11).Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    // ============ NEW: Daily Summary Excel ============
    public void ExportDailySummary(string outputPath, DailySummaryReport day, string businessName)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add($"Daily {day.Date:yyyy-MM-dd}");
        ws.Cell("A1").Value = businessName;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A2").Value = $"Daily Summary — {day.Date:dddd, dd MMMM yyyy}";

        ws.Cell("A4").Value = "Metric";
        ws.Cell("B4").Value = "Value";
        ws.Range("A4:B4").Style.Font.Bold = true;
        ws.Range("A4:B4").Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        ws.Cell("A5").Value = "Total Sales (Rs.)";     ws.Cell("B5").Value = day.TotalSales;
        ws.Cell("A6").Value = "Sale Count";             ws.Cell("B6").Value = day.SaleCount;
        ws.Cell("A7").Value = "Total Purchases (Rs.)";  ws.Cell("B7").Value = day.TotalPurchases;
        ws.Cell("A8").Value = "Total Expenses (Rs.)";  ws.Cell("B8").Value = day.TotalExpenses;
        ws.Cell("A9").Value = "Total Profit (Rs.)";    ws.Cell("B9").Value = day.TotalProfit;
        ws.Cell("A10").Value = "Net Cash Flow (Rs.)";  ws.Cell("B10").Value = day.NetCashFlow;
        ws.Cell("A11").Value = "Top Customer";         ws.Cell("B11").Value = day.TopCustomer;
        ws.Range("B5:B10").Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    // ============ NEW: Weekly P&L Excel ============
    public void ExportWeeklyPnl(string outputPath, IEnumerable<DailySummaryReport> days, string businessName)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Weekly P&L");
        ws.Cell("A1").Value = businessName;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;

        var headers = new[] { "Date", "Day", "Sales (Rs.)", "Purchases (Rs.)", "Expenses (Rs.)", "Profit (Rs.)", "Net Cash (Rs.)" };
        for (int i = 0; i < headers.Length; i++) ws.Cell(3, i + 1).Value = headers[i];
        ws.Range(3, 1, 3, headers.Length).Style.Font.Bold = true;
        ws.Range(3, 1, 3, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        var row = 4;
        decimal totSales = 0, totPurch = 0, totExp = 0, totProfit = 0, totNet = 0;
        foreach (var d in days)
        {
            ws.Cell(row, 1).Value = d.Date.ToString("dd-MMM");
            ws.Cell(row, 2).Value = d.Date.DayOfWeek.ToString();
            ws.Cell(row, 3).Value = d.TotalSales;
            ws.Cell(row, 4).Value = d.TotalPurchases;
            ws.Cell(row, 5).Value = d.TotalExpenses;
            ws.Cell(row, 6).Value = d.TotalProfit;
            ws.Cell(row, 7).Value = d.NetCashFlow;
            totSales += d.TotalSales; totPurch += d.TotalPurchases;
            totExp += d.TotalExpenses; totProfit += d.TotalProfit; totNet += d.NetCashFlow;
            row++;
        }
        ws.Cell(row, 1).Value = "TOTAL";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 3).Value = totSales;
        ws.Cell(row, 4).Value = totPurch;
        ws.Cell(row, 5).Value = totExp;
        ws.Cell(row, 6).Value = totProfit;
        ws.Cell(row, 7).Value = totNet;
        ws.Range(row, 1, row, headers.Length).Style.Font.Bold = true;
        ws.Range(row, 1, row, headers.Length).Style.Border.TopBorder = XLBorderStyleValues.Medium;
        ws.Range(4, 3, row, 7).Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    // ============ NEW: Stock Valuation Excel ============
    public void ExportStockValuation(string outputPath, IEnumerable<StockValuationRow> rows, string businessName)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Stock Valuation");
        ws.Cell("A1").Value = businessName;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A2").Value = "Stock Valuation Report";

        var headers = new[] { "SKU", "Name", "Category", "A Qty", "A @ Cost", "A @ Sale", "B Qty", "B @ Cost", "B @ Sale", "Total @ Cost", "Total @ Sale" };
        for (int i = 0; i < headers.Length; i++) ws.Cell(4, i + 1).Value = headers[i];
        ws.Range(4, 1, 4, headers.Length).Style.Font.Bold = true;
        ws.Range(4, 1, 4, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        var row = 5;
        decimal totalCost = 0, totalSale = 0;
        foreach (var r in rows)
        {
            ws.Cell(row, 1).Value = r.SKU;
            ws.Cell(row, 2).Value = r.Name;
            ws.Cell(row, 3).Value = r.Category;
            ws.Cell(row, 4).Value = r.StockQtyA;
            ws.Cell(row, 5).Value = r.ValueAtCostA;
            ws.Cell(row, 6).Value = r.ValueAtSaleA;
            ws.Cell(row, 7).Value = r.StockQtyB;
            ws.Cell(row, 8).Value = r.ValueAtCostB;
            ws.Cell(row, 9).Value = r.ValueAtSaleB;
            ws.Cell(row, 10).Value = r.TotalValueAtCost;
            ws.Cell(row, 11).Value = r.TotalValueAtSale;
            totalCost += r.TotalValueAtCost;
            totalSale += r.TotalValueAtSale;
            row++;
        }
        ws.Cell(row, 1).Value = "TOTAL";
        ws.Cell(row, 10).Value = totalCost;
        ws.Cell(row, 11).Value = totalSale;
        ws.Range(row, 1, row, headers.Length).Style.Font.Bold = true;
        ws.Range(row, 1, row, headers.Length).Style.Border.TopBorder = XLBorderStyleValues.Medium;
        ws.Range(5, 4, row, 11).Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    // ============ NEW: A/R Aging Excel ============
    public void ExportAging(string outputPath, IEnumerable<AgingBucket> buckets, string businessName)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("A/R Aging");
        ws.Cell("A1").Value = businessName;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A2").Value = "A/R Aging Report";

        ws.Cell("A4").Value = "Bucket";
        ws.Cell("B4").Value = "Customers";
        ws.Cell("C4").Value = "Outstanding (Rs.)";
        ws.Range("A4:C4").Style.Font.Bold = true;
        ws.Range("A4:C4").Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        var row = 5;
        int totalCust = 0;
        decimal totalAmt = 0;
        foreach (var b in buckets)
        {
            ws.Cell(row, 1).Value = b.Bucket;
            ws.Cell(row, 2).Value = b.CustomerCount;
            ws.Cell(row, 3).Value = b.TotalAmount;
            totalCust += b.CustomerCount;
            totalAmt += b.TotalAmount;
            row++;
        }
        ws.Cell(row, 1).Value = "TOTAL";
        ws.Cell(row, 2).Value = totalCust;
        ws.Cell(row, 3).Value = totalAmt;
        ws.Range(row, 1, row, 3).Style.Font.Bold = true;
        ws.Range(5, 3, row, 3).Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    // ============ NEW: Profit Per Item Excel ============
    public void ExportProfitPerItem(string outputPath, IEnumerable<ProfitPerItemRow> rows, DateTime from, DateTime to, string businessName)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Profit Per Item");
        ws.Cell("A1").Value = businessName;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A2").Value = $"Profit Per Item — {from:dd MMM} to {to:dd MMM yyyy}";

        var headers = new[] { "Sku", "Name", "Category", "Qty Sold", "Revenue (Rs.)", "Cost (Rs.)", "Profit (Rs.)", "Margin %" };
        for (int i = 0; i < headers.Length; i++) ws.Cell(4, i + 1).Value = headers[i];
        ws.Range(4, 1, 4, headers.Length).Style.Font.Bold = true;
        ws.Range(4, 1, 4, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        var row = 5;
        decimal totRev = 0, totCost = 0, totProfit = 0;
        foreach (var r in rows)
        {
            ws.Cell(row, 1).Value = r.SKU;
            ws.Cell(row, 2).Value = r.Name;
            ws.Cell(row, 3).Value = r.Category;
            ws.Cell(row, 4).Value = r.TotalQtySold;
            ws.Cell(row, 5).Value = r.TotalRevenue;
            ws.Cell(row, 6).Value = r.TotalCost;
            ws.Cell(row, 7).Value = r.TotalProfit;
            ws.Cell(row, 8).Value = r.MarginPercent / 100;
            totRev += r.TotalRevenue; totCost += r.TotalCost; totProfit += r.TotalProfit;
            row++;
        }
        ws.Cell(row, 1).Value = "TOTAL";
        ws.Cell(row, 5).Value = totRev;
        ws.Cell(row, 6).Value = totCost;
        ws.Cell(row, 7).Value = totProfit;
        if (totRev > 0) ws.Cell(row, 8).Value = totProfit / totRev;
        ws.Range(row, 1, row, headers.Length).Style.Font.Bold = true;
        ws.Range(5, 4, row, 4).Style.NumberFormat.Format = "#,##0.00";
        ws.Range(5, 5, row, 7).Style.NumberFormat.Format = "#,##0.00";
        ws.Range(5, 8, row, 8).Style.NumberFormat.Format = "0.0%";
        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }

    // ============ NEW: Expense Breakdown Excel ============
    public void ExportExpenseBreakdown(string outputPath, IEnumerable<ExpenseBreakdown> items, DateTime from, DateTime to, string businessName)
    {
        var itemList = items.ToList();
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Expense Breakdown");
        ws.Cell("A1").Value = businessName;
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A2").Value = $"Expense Breakdown — {from:dd MMM} to {to:dd MMM yyyy}";

        var headers = new[] { "Category", "Total (Rs.)", "% of Total" };
        for (int i = 0; i < headers.Length; i++) ws.Cell(4, i + 1).Value = headers[i];
        ws.Range(4, 1, 4, headers.Length).Style.Font.Bold = true;
        ws.Range(4, 1, 4, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        var row = 5;
        decimal total = itemList.Sum(i => i.TotalAmount);
        foreach (var i in itemList)
        {
            ws.Cell(row, 1).Value = i.CategoryName;
            ws.Cell(row, 2).Value = i.TotalAmount;
            ws.Cell(row, 3).Value = total > 0 ? i.TotalAmount / total : 0;
            row++;
        }
        ws.Cell(row, 1).Value = "TOTAL";
        ws.Cell(row, 2).Value = total;
        ws.Range(row, 1, row, headers.Length).Style.Font.Bold = true;
        ws.Range(5, 2, row, 2).Style.NumberFormat.Format = "#,##0.00";
        ws.Range(5, 3, row, 3).Style.NumberFormat.Format = "0.0%";
        ws.Columns().AdjustToContents();
        wb.SaveAs(outputPath);
    }
}
