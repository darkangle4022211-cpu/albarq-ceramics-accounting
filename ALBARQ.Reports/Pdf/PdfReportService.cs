using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ALBARQ.Core.Models;
using ALBARQ.Data.Repositories;
using ALBARQ.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ALBARQ.Reports.Pdf;

/// <summary>
/// PDF report service â€” QuestPDF community license.
/// All 7 report types: customer statement, daily summary, weekly P&L, monthly P&L,
/// stock valuation, expense breakdown, A/R aging, profit per item, invoice.
/// </summary>
public class PdfReportService
{
    public PdfReportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    // ====================== Customer Statement ======================
    public void GenerateCustomerStatement(string outputPath, Customer customer, IEnumerable<LedgerEntry> entries, DateTime from, DateTime to)
    {
        var entryList = entries.ToList();
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(10).FontFamily(Fonts.Calibri));

                page.Header().Column(col =>
                {
                    col.Item().Text("AL-BARQ Ceramics & Sanitary").FontSize(20).Bold().FontColor("#C8102E");
                    col.Item().Text("Customer Statement").FontSize(14);
                    col.Item().PaddingTop(5).Text($"Customer: {customer.Name}").FontSize(11);
                    col.Item().Text($"Phone: {customer.Phone ?? "-"}").FontSize(9);
                    col.Item().Text($"Period: {from:dd-MMM-yyyy} to {to:dd-MMM-yyyy}").FontSize(9);
                    col.Item().Text($"Generated: {DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(9);
                });

                page.Content().PaddingVertical(10).Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.ConstantColumn(80);
                        columns.ConstantColumn(80);
                        columns.RelativeColumn();
                        columns.ConstantColumn(80);
                        columns.ConstantColumn(80);
                        columns.ConstantColumn(80);
                    });

                    table.Header(header =>
                    {
                        header.Cell().Text("Date").Bold();
                        header.Cell().Text("Ref").Bold();
                        header.Cell().Text("Type / Notes").Bold();
                        header.Cell().AlignRight().Text("Debit (Rs.)").Bold();
                        header.Cell().AlignRight().Text("Credit (Rs.)").Bold();
                        header.Cell().AlignRight().Text("Balance (Rs.)").Bold();
                    });

                    foreach (var e in entryList)
                    {
                        table.Cell().Text(e.Date.ToString("dd-MMM-yyyy"));
                        table.Cell().Text(e.DocumentRef);
                        table.Cell().Text($"{e.DocumentType} {(!string.IsNullOrEmpty(e.Notes) ? "â€” " + e.Notes : "")}");
                        table.Cell().AlignRight().Text(e.Debit > 0 ? e.Debit.ToString("N2") : "");
                        table.Cell().AlignRight().Text(e.Credit > 0 ? e.Credit.ToString("N2") : "");
                        table.Cell().AlignRight().Text(e.RunningBalance.ToString("N2"));
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Invoice ======================
    public void GenerateInvoice(string outputPath, Sale sale, Customer? customer, string businessName, string? businessAddress, string? businessPhone, string? businessNTN, bool fbrMode)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(10).FontFamily(Fonts.Calibri));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(businessName).FontSize(20).Bold().FontColor("#C8102E");
                            if (!string.IsNullOrEmpty(businessAddress)) c.Item().Text(businessAddress).FontSize(9);
                            if (!string.IsNullOrEmpty(businessPhone)) c.Item().Text("Phone: " + businessPhone).FontSize(9);
                            if (fbrMode && !string.IsNullOrEmpty(businessNTN)) c.Item().Text("NTN: " + businessNTN).FontSize(9).Bold();
                        });
                        row.ConstantItem(200).AlignRight().Column(c =>
                        {
                            c.Item().Text("INVOICE").FontSize(24).Bold();
                            c.Item().Text(sale.BillNumber).FontSize(14).FontColor("#1E3A8A");
                            c.Item().Text(sale.SaleDate.ToString("dd-MMM-yyyy")).FontSize(10);
                            if (fbrMode) c.Item().Text("FBR-COMPLIANT").FontSize(9).Bold().FontColor("#059669");
                        });
                    });
                });

                page.Content().PaddingVertical(15).Column(col =>
                {
                    col.Item().Text($"Bill To: {customer?.Name ?? sale.CustomerName}").FontSize(11);
                    if (customer?.Phone != null) col.Item().Text($"Phone: {customer.Phone}").FontSize(9);

                    col.Item().PaddingTop(15).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(30);
                            columns.RelativeColumn();
                            columns.ConstantColumn(60);
                            columns.ConstantColumn(60);
                            columns.ConstantColumn(60);
                            columns.ConstantColumn(80);
                        });
                        table.Header(header =>
                        {
                            header.Cell().Text("#").Bold();
                            header.Cell().Text("Item").Bold();
                            header.Cell().AlignRight().Text("Qty").Bold();
                            header.Cell().AlignRight().Text("Rate").Bold();
                            header.Cell().AlignRight().Text("Disc.").Bold();
                            header.Cell().AlignRight().Text("Total").Bold();
                        });
                        for (int i = 0; i < sale.Items.Count; i++)
                        {
                            var it = sale.Items[i];
                            table.Cell().Text((i + 1).ToString());
                            table.Cell().Text($"{it.ItemName}{(string.IsNullOrEmpty(it.Color) ? "" : " â€” " + it.Color)}");
                            table.Cell().AlignRight().Text($"{it.Quantity:N2} {it.Unit}");
                            table.Cell().AlignRight().Text(it.SaleRate.ToString("N2"));
                            table.Cell().AlignRight().Text(it.LineDiscount > 0 ? it.LineDiscount.ToString("N2") : "-");
                            table.Cell().AlignRight().Text(it.LineTotal.ToString("N2"));
                        }
                    });

                    col.Item().PaddingTop(10).AlignRight().Width(250).Table(table =>
                    {
                        table.ColumnsDefinition(c => { c.RelativeColumn(); c.ConstantColumn(100); });
                        table.Cell().Text("Subtotal:"); table.Cell().AlignRight().Text(sale.Subtotal.ToString("N2"));
                        if (sale.DiscountAmount > 0)
                        {
                            table.Cell().Text($"Discount ({sale.DiscountPercent:N1}%):");
                            table.Cell().AlignRight().Text("-" + sale.DiscountAmount.ToString("N2"));
                        }
                        if (sale.TaxAmount > 0)
                        {
                            table.Cell().Text("Tax:"); table.Cell().AlignRight().Text(sale.TaxAmount.ToString("N2"));
                        }
                        table.Cell().Text("TOTAL:").Bold().FontSize(12);
                        table.Cell().AlignRight().Text(sale.Total.ToString("N2")).Bold().FontSize(12).FontColor("#C8102E");
                        table.Cell().Text("Amount Paid:"); table.Cell().AlignRight().Text(sale.AmountPaid.ToString("N2"));
                        if (sale.BalanceDue > 0)
                        {
                            table.Cell().Text("Balance Due:").Bold();
                            table.Cell().AlignRight().Text(sale.BalanceDue.ToString("N2")).Bold().FontColor("#DC2626");
                        }
                    });
                });

                page.Footer().AlignCenter().Text("Thank you for your business!  |  AL-BARQ Business Management System");
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Monthly P&L ======================
    public void GenerateMonthlyPL(string outputPath, DateTime month, IEnumerable<ProfitAndLossLine> lines, string businessName)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(10));

                page.Header().Column(c =>
                {
                    c.Item().Text(businessName).FontSize(18).Bold().FontColor("#C8102E");
                    c.Item().Text($"Profit & Loss Statement â€” {month:MMMM yyyy}").FontSize(14);
                    c.Item().Text($"Generated: {DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(9);
                });

                page.Content().PaddingVertical(10).Table(t =>
                {
                    t.ColumnsDefinition(c => { c.RelativeColumn(); c.ConstantColumn(120); });
                    foreach (var line in lines)
                    {
                        var cell = t.Cell();
                        if (line.IsHeader) cell.Text(line.Category).Bold().FontSize(11);
                        else if (line.IsTotal) cell.Text("  " + line.Category).Bold();
                        else cell.Text("  " + line.Category);

                        var valCell = t.Cell().AlignRight();
                        if (line.IsHeader) valCell.Text("");
                        else if (line.IsTotal) valCell.Text(line.Amount.ToString("N2")).Bold().FontColor(line.Amount >= 0 ? "#059669" : "#DC2626");
                        else valCell.Text(line.Amount.ToString("N2"));
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Daily Summary ======================
    public void GenerateDailySummary(string outputPath, DailySummaryReport day, string businessName)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(10).FontFamily(Fonts.Calibri));

                page.Header().Column(c =>
                {
                    c.Item().Text(businessName).FontSize(20).Bold().FontColor("#C8102E");
                    c.Item().Text($"Daily Summary â€” {day.Date:dddd, dd MMMM yyyy}").FontSize(14);
                    c.Item().Text($"Generated: {DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(9);
                });

                page.Content().PaddingVertical(15).Column(col =>
                {
                    col.Spacing(12);
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Border(1).BorderColor("#C8102E").Padding(12).Column(c =>
                        {
                            c.Item().Text("Total Sales").FontSize(9).FontColor("#64748B");
                            c.Item().Text($"Rs. {day.TotalSales:N2}").FontSize(18).Bold().FontColor("#C8102E");
                            c.Item().Text($"{day.SaleCount} bill(s)").FontSize(9);
                        });
                        row.ConstantItem(20);
                        row.RelativeItem().Border(1).BorderColor("#059669").Padding(12).Column(c =>
                        {
                            c.Item().Text("Total Profit (Q8 snapshotted)").FontSize(9).FontColor("#64748B");
                            c.Item().Text($"Rs. {day.TotalProfit:N2}").FontSize(18).Bold().FontColor("#059669");
                        });
                    });

                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Border(1).BorderColor("#1E3A8A").Padding(12).Column(c =>
                        {
                            c.Item().Text("Total Purchases").FontSize(9).FontColor("#64748B");
                            c.Item().Text($"Rs. {day.TotalPurchases:N2}").FontSize(16).Bold().FontColor("#1E3A8A");
                        });
                        row.ConstantItem(20);
                        row.RelativeItem().Border(1).BorderColor("#D97706").Padding(12).Column(c =>
                        {
                            c.Item().Text("Total Expenses").FontSize(9).FontColor("#64748B");
                            c.Item().Text($"Rs. {day.TotalExpenses:N2}").FontSize(16).Bold().FontColor("#D97706");
                        });
                        row.ConstantItem(20);
                        row.RelativeItem().Border(1).BorderColor(day.NetCashFlow >= 0 ? "#059669" : "#DC2626").Padding(12).Column(c =>
                        {
                            c.Item().Text("Net Cash Flow").FontSize(9).FontColor("#64748B");
                            c.Item().Text($"Rs. {day.NetCashFlow:N2}").FontSize(16).Bold().FontColor(day.NetCashFlow >= 0 ? "#059669" : "#DC2626");
                        });
                    });

                    col.Item().PaddingTop(8).Text(t =>
                    {
                        t.Span("Top customer: ").FontColor("#64748B");
                        t.Span(day.TopCustomer).Bold();
                    });
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Weekly P&L ======================
    public void GenerateWeeklyPnl(string outputPath, IEnumerable<DailySummaryReport> days, string businessName)
    {
        var daysList = days.ToList();
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(10).FontFamily(Fonts.Calibri));

                page.Header().Column(c =>
                {
                    c.Item().Text(businessName).FontSize(20).Bold().FontColor("#C8102E");
                    c.Item().Text($"Weekly P&L â€” {daysList.First().Date:dd MMM} to {daysList.Last().Date:dd MMM yyyy}").FontSize(14);
                });

                page.Content().PaddingVertical(15).Table(t =>
                {
                    t.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(90);
                        c.ConstantColumn(70);
                        c.ConstantColumn(90);
                        c.ConstantColumn(80);
                        c.ConstantColumn(80);
                        c.ConstantColumn(90);
                        c.ConstantColumn(90);
                    });
                    t.Header(h =>
                    {
                        h.Cell().Text("Date").Bold();
                        h.Cell().Text("Day").Bold();
                        h.Cell().AlignRight().Text("Sales").Bold();
                        h.Cell().AlignRight().Text("Purchases").Bold();
                        h.Cell().AlignRight().Text("Expenses").Bold();
                        h.Cell().AlignRight().Text("Profit").Bold();
                        h.Cell().AlignRight().Text("Net Cash").Bold();
                    });
                    decimal totSales = 0, totPurch = 0, totExp = 0, totProfit = 0, totNet = 0;
                    foreach (var d in daysList)
                    {
                        t.Cell().Text(d.Date.ToString("dd-MMM"));
                        t.Cell().Text(d.Date.DayOfWeek.ToString().Substring(0, 3));
                        t.Cell().AlignRight().Text(d.TotalSales.ToString("N2"));
                        t.Cell().AlignRight().Text(d.TotalPurchases.ToString("N2"));
                        t.Cell().AlignRight().Text(d.TotalExpenses.ToString("N2"));
                        t.Cell().AlignRight().Text(d.TotalProfit.ToString("N2")).FontColor(d.TotalProfit >= 0 ? "#059669" : "#DC2626");
                        t.Cell().AlignRight().Text(d.NetCashFlow.ToString("N2")).FontColor(d.NetCashFlow >= 0 ? "#059669" : "#DC2626");
                        totSales += d.TotalSales; totPurch += d.TotalPurchases;
                        totExp += d.TotalExpenses; totProfit += d.TotalProfit; totNet += d.NetCashFlow;
                    }
                    t.Cell().PaddingTop(8).BorderTop(1).BorderColor("#0F172A").Text("TOTAL").Bold();
                    t.Cell().PaddingTop(8).BorderTop(1).Text("").Bold();
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text(totSales.ToString("N2")).Bold();
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text(totPurch.ToString("N2")).Bold();
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text(totExp.ToString("N2")).Bold();
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text(totProfit.ToString("N2")).Bold().FontColor(totProfit >= 0 ? "#059669" : "#DC2626");
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text(totNet.ToString("N2")).Bold().FontColor(totNet >= 0 ? "#059669" : "#DC2626");
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Stock Valuation ======================
    public void GenerateStockValuation(string outputPath, IEnumerable<StockValuationRow> rows, string businessName)
    {
        var rowList = rows.ToList();
        var totalCost = rowList.Sum(r => r.TotalValueAtCost);
        var totalSale = rowList.Sum(r => r.TotalValueAtSale);
        var potentialProfit = totalSale - totalCost;

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(30);
                page.DefaultTextStyle(t => t.FontSize(9).FontFamily(Fonts.Calibri));

                page.Header().Column(c =>
                {
                    c.Item().Text(businessName).FontSize(20).Bold().FontColor("#C8102E");
                    c.Item().Text("Stock Valuation Report").FontSize(14);
                    c.Item().Text($"Generated: {DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(9);
                });

                page.Content().PaddingVertical(10).Table(t =>
                {
                    t.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(70);
                        c.RelativeColumn();
                        c.ConstantColumn(80);
                        c.ConstantColumn(60);
                        c.ConstantColumn(80);
                        c.ConstantColumn(80);
                        c.ConstantColumn(60);
                        c.ConstantColumn(80);
                        c.ConstantColumn(80);
                    });
                    t.Header(h =>
                    {
                        h.Cell().Text("SKU").Bold();
                        h.Cell().Text("Name").Bold();
                        h.Cell().Text("Category").Bold();
                        h.Cell().AlignRight().Text("A Qty").Bold();
                        h.Cell().AlignRight().Text("A @ Cost").Bold();
                        h.Cell().AlignRight().Text("A @ Sale").Bold();
                        h.Cell().AlignRight().Text("B Qty").Bold();
                        h.Cell().AlignRight().Text("B @ Cost").Bold();
                        h.Cell().AlignRight().Text("B @ Sale").Bold();
                    });
                    foreach (var r in rowList)
                    {
                        t.Cell().Text(r.SKU);
                        t.Cell().Text(r.Name);
                        t.Cell().Text(r.Category);
                        t.Cell().AlignRight().Text(r.StockQtyA.ToString("N2"));
                        t.Cell().AlignRight().Text(r.ValueAtCostA.ToString("N2"));
                        t.Cell().AlignRight().Text(r.ValueAtSaleA.ToString("N2"));
                        t.Cell().AlignRight().Text(r.StockQtyB.ToString("N2"));
                        t.Cell().AlignRight().Text(r.ValueAtCostB.ToString("N2"));
                        t.Cell().AlignRight().Text(r.ValueAtSaleB.ToString("N2"));
                    }
                    t.Cell().PaddingTop(8).BorderTop(1).Text("TOTALS").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().AlignRight().PaddingTop(8).Text(totalCost.ToString("N2")).Bold().FontColor("#1E3A8A");
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().AlignRight().PaddingTop(8).Text(totalSale.ToString("N2")).Bold().FontColor("#059669");
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== SALE INVOICE (FR-BRN-005) ======================
    /// <summary>
    /// Generate a single Sale invoice PDF. When <paramref name="fbr"/> is non-null with
    /// IncludeNTN=true, switches to FBR-compliant layout: shows NTN/STRN, computes
    /// 18% sales tax (configurable), uses FBR invoice prefix, includes a QR-ready
    /// data block.
    /// </summary>
    public void GenerateSaleInvoice(string outputPath,
                                    Sale sale,
                                    IEnumerable<SaleItem> items,
                                    Customer? customer,
                                    string businessName,
                                    string businessAddress,
                                    string? businessPhone,
                                    string? sellerNtn,
                                    string? sellerStrn,
                                    FbrInvoiceFormat? fbr,
                                    string? businessGstin = null,
                                    string? businessState = null,
                                    string? bankAccountName = null,
                                    string? bankAccountNumber = null,
                                    string? bankIfscCode = null)
    {
        var itemList = items.ToList();
        string prefix = fbr?.InvoicePrefix ?? "S-";
        decimal subtotal = sale.Subtotal;
        decimal discount = sale.DiscountAmount;
        decimal sgstPct = sale.SgstPercent, sgstAmt = sale.SgstAmount;
        decimal cgstPct = sale.CgstPercent, cgstAmt = sale.CgstAmount;
        decimal igstPct = sale.IgstPercent, igstAmt = sale.IgstAmount;
        // Backwards-compat: legacy sales with single TaxAmount fall back to that.
        decimal legacyTax = sale.TaxAmount;
        decimal total = sale.Total;
        decimal balance = sale.BalanceDue;
        decimal amountPaid = sale.AmountPaid;

        // Resolve Bill-To (customer) and Ship-To. Prefer the snapshot on the sale row
        // (per-transaction override), fall back to the customer master.
        string billName = sale.CustomerName ?? "Cash Sale";
        string billAddress = customer?.Address ?? "";
        string billPhone = customer?.Phone ?? "";
        string billGstin = customer?.GSTIN ?? "";
        string billState = customer?.State ?? "";
        string shipName = sale.ShippingName ?? customer?.ShippingName ?? "";
        string shipAddress = sale.ShippingAddress ?? customer?.ShippingAddress ?? "";
        string shipPhone = sale.ShippingPhone ?? customer?.ShippingPhone ?? "";
        string shipState = sale.ShippingState ?? customer?.ShippingState ?? "";
        string shipGstin = sale.ShippingGstin ?? customer?.ShippingGSTIN ?? "";

        var data = new GstInvoiceData
        {
            Title = "SALES BILL",
            BusinessName = businessName,
            BusinessAddress = businessAddress,
            BusinessPhone = businessPhone,
            BusinessGstin = businessGstin ?? sellerNtn,   // fall back to seller NTN if no separate GSTIN
            BusinessState = businessState,
            InvoiceNo = prefix + sale.BillNumber.Replace("S-", "").Replace("FBR-", ""),
            InvoiceDate = sale.SaleDate.ToString("dd-MMM-yyyy"),

            BillName = billName,
            BillAddress = billAddress,
            BillPhone = billPhone,
            BillGstin = billGstin,
            BillState = billState,

            ShipName = shipName,
            ShipAddress = shipAddress,
            ShipPhone = shipPhone,
            ShipGstin = shipGstin,
            ShipState = shipState,

            Items = itemList.Select(i => new GstInvoiceItem
            {
                Sno = 0,  // filled in below
                Description = string.IsNullOrEmpty(i.Color) ? i.ItemName ?? "" : $"{i.ItemName} ({i.Color})",
                Hsn = i.HsnCode ?? "",
                Qty = i.Quantity,
                Mrp = i.Mrp,
                Amount = Math.Round(i.Quantity * i.SaleRate - i.LineDiscount, 2)
            }).ToList(),
            Subtotal = subtotal,
            Discount = discount,
            DiscountPercent = sale.DiscountPercent,
            SgstPercent = sgstPct, SgstAmount = sgstAmt,
            CgstPercent = cgstPct, CgstAmount = cgstAmt,
            IgstPercent = igstPct, IgstAmount = igstAmt,
            LegacyTax = legacyTax,
            Total = total,
            Balance = balance,
            AmountPaid = amountPaid,
            BankAccountName = bankAccountName,
            BankAccountNumber = bankAccountNumber,
            BankIfscCode = bankIfscCode
        };
        // assign S.No 1..N
        for (int i = 0; i < data.Items.Count; i++) data.Items[i].Sno = i + 1;

        Document.Create(container =>
        {
            container.Page(page => BuildGstInvoicePage(page, data));
        }).GeneratePdf(outputPath);
    }

    // ====================== A/R Aging ======================
    public void GenerateAgingReport(string outputPath, IEnumerable<AgingBucket> buckets, string businessName)
    {
        var bucketList = buckets.ToList();
        var totalCustomers = bucketList.Sum(b => b.CustomerCount);
        var totalAmount = bucketList.Sum(b => b.TotalAmount);

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(10).FontFamily(Fonts.Calibri));

                page.Header().Column(c =>
                {
                    c.Item().Text(businessName).FontSize(20).Bold().FontColor("#C8102E");
                    c.Item().Text("A/R Aging Report (Ø§ÙØ¯Ú¾Ø§Ø± Ú©ÛŒ Ø¹Ù…Ø±)").FontSize(14);
                    c.Item().Text($"Generated: {DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(9);
                });

                page.Content().PaddingVertical(15).Table(t =>
                {
                    t.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn();
                        c.ConstantColumn(120);
                        c.ConstantColumn(180);
                    });
                    t.Header(h =>
                    {
                        h.Cell().Text("Aging Bucket").Bold();
                        h.Cell().AlignRight().Text("Customers").Bold();
                        h.Cell().AlignRight().Text("Total Outstanding").Bold();
                    });
                    foreach (var b in bucketList)
                    {
                        var color = b.Bucket switch
                        {
                            "Current" => "#059669",
                            "1-30" => "#1E3A8A",
                            "31-60" => "#D97706",
                            "61-90" => "#DC2626",
                            _ => "#7C2D12"
                        };
                        t.Cell().Text(b.Bucket).FontColor(color).Bold();
                        t.Cell().AlignRight().Text(b.CustomerCount.ToString());
                        t.Cell().AlignRight().Text($"Rs. {b.TotalAmount:N2}").FontColor(color).Bold();
                    }
                    t.Cell().PaddingTop(8).BorderTop(1).BorderColor("#0F172A").Text("TOTAL").Bold();
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text(totalCustomers.ToString()).Bold();
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text($"Rs. {totalAmount:N2}").Bold();
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Expense Breakdown ======================
    public void GenerateExpenseBreakdown(string outputPath, IEnumerable<ExpenseBreakdown> items, DateTime from, DateTime to, string businessName)
    {
        var itemList = items.ToList();
        var total = itemList.Sum(i => i.TotalAmount);

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(10).FontFamily(Fonts.Calibri));

                page.Header().Column(c =>
                {
                    c.Item().Text(businessName).FontSize(20).Bold().FontColor("#C8102E");
                    c.Item().Text($"Expense Breakdown â€” {from:dd MMM} to {to:dd MMM yyyy}").FontSize(14);
                });

                page.Content().PaddingVertical(15).Table(t =>
                {
                    t.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn();
                        c.ConstantColumn(120);
                        c.ConstantColumn(80);
                    });
                    t.Header(h =>
                    {
                        h.Cell().Text("Category").Bold();
                        h.Cell().AlignRight().Text("Total").Bold();
                        h.Cell().AlignRight().Text("% of Total").Bold();
                    });
                    foreach (var i in itemList)
                    {
                        t.Cell().Text(i.CategoryName);
                        t.Cell().AlignRight().Text($"Rs. {i.TotalAmount:N2}");
                        t.Cell().AlignRight().Text(total > 0 ? $"{i.TotalAmount * 100 / total:N1}%" : "0%");
                    }
                    t.Cell().PaddingTop(8).BorderTop(1).BorderColor("#0F172A").Text("TOTAL").Bold();
                    t.Cell().AlignRight().PaddingTop(8).BorderTop(1).Text($"Rs. {total:N2}").Bold();
                    t.Cell().PaddingTop(8).BorderTop(1).Text("");
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Profit Per Item ======================
    public void GenerateProfitPerItem(string outputPath, IEnumerable<ProfitPerItemRow> rows, DateTime from, DateTime to, string businessName)
    {
        var rowList = rows.ToList();
        var totalRevenue = rowList.Sum(r => r.TotalRevenue);
        var totalCost = rowList.Sum(r => r.TotalCost);
        var totalProfit = rowList.Sum(r => r.TotalProfit);
        var totalMargin = totalRevenue > 0 ? totalProfit * 100 / totalRevenue : 0;

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(30);  // Phase H fix: was 40, table needs 515pt content but only had 515 - (560 fixed) = -45. Reduce to 30 â†’ 535pt content.
                page.DefaultTextStyle(t => t.FontSize(8).FontFamily(Fonts.Calibri));  // Phase H fix: was 9 â€” 8 columns at 9pt overflow. 8pt keeps everything on one line per row.

                page.Header().Column(c =>
                {
                    c.Item().Text(businessName).FontSize(18).Bold().FontColor("#C8102E");
                    c.Item().Text($"Profit Per Item â€” {from:dd MMM} to {to:dd MMM yyyy}").FontSize(12);
                });

                page.Content().PaddingVertical(8).Table(t =>
                {
                    t.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(55);   // SKU
                        c.RelativeColumn();     // Name (absorbs remaining space)
                        c.ConstantColumn(65);   // Category
                        c.ConstantColumn(50);   // Qty
                        c.ConstantColumn(70);   // Revenue
                        c.ConstantColumn(70);   // Cost
                        c.ConstantColumn(70);   // Profit
                        c.ConstantColumn(55);   // Margin
                    });
                    t.Header(h =>
                    {
                        h.Cell().Text("SKU").Bold();
                        h.Cell().Text("Name").Bold();
                        h.Cell().Text("Category").Bold();
                        h.Cell().AlignRight().Text("Qty Sold").Bold();
                        h.Cell().AlignRight().Text("Revenue").Bold();
                        h.Cell().AlignRight().Text("Cost").Bold();
                        h.Cell().AlignRight().Text("Profit").Bold();
                        h.Cell().AlignRight().Text("Margin").Bold();
                    });
                    foreach (var r in rowList)
                    {
                        t.Cell().Text(r.SKU);
                        t.Cell().Text(r.Name);
                        t.Cell().Text(r.Category);
                        t.Cell().AlignRight().Text(r.TotalQtySold.ToString("N2"));
                        t.Cell().AlignRight().Text($"Rs. {r.TotalRevenue:N2}");
                        t.Cell().AlignRight().Text($"Rs. {r.TotalCost:N2}");
                        t.Cell().AlignRight().Text($"Rs. {r.TotalProfit:N2}").FontColor(r.TotalProfit >= 0 ? "#059669" : "#DC2626");
                        t.Cell().AlignRight().Text($"{r.MarginPercent:N1}%");
                    }
                    t.Cell().PaddingTop(8).BorderTop(1).Text("TOTALS").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().PaddingTop(8).Text("").Bold();
                    t.Cell().AlignRight().PaddingTop(8).Text($"Rs. {totalRevenue:N2}").Bold();
                    t.Cell().AlignRight().PaddingTop(8).Text($"Rs. {totalCost:N2}").Bold();
                    t.Cell().AlignRight().PaddingTop(8).Text($"Rs. {totalProfit:N2}").Bold().FontColor(totalProfit >= 0 ? "#059669" : "#DC2626");
                    t.Cell().AlignRight().PaddingTop(8).Text($"{totalMargin:N1}%").Bold();
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("AL-BARQ Business Management System  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ====================== Phase AW+: Vertical Balance Sheet PDF ======================
    /// <summary>
    /// Generate the formal accounting Vertical Balance Sheet PDF — matches the
    /// classic textbook format: "Assets = Equity + Liabilities" with sub-section
    /// headers (Non-current / Current) and double-underlined grand totals.
    /// Designed to be FBR-friendly: clean, single-column, with all numbers
    /// for the balance-sheet date.
    ///
    /// A4 portrait (not landscape) — matches the sample image proportions.
    /// The on-screen BalanceSheetView keeps the dashboard-style KPI cards.
    /// </summary>
    public void GenerateBalanceSheet(string outputPath, ALBARQ.Core.Models.BalanceSheetSnapshot snap)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(11).FontFamily(Fonts.Calibri));

                // ===== TITLE =====
                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("VERTICAL BALANCE SHEET").FontSize(20).Bold();
                    col.Item().AlignCenter().PaddingTop(2).Text($"For year ended {snap.BalanceSheetDate:dd MMMM yyyy}")
                        .FontSize(11).Italic();
                    col.Item().AlignCenter().Text(snap.BusinessName).FontSize(11).Bold().FontColor("#000");
                    col.Item().PaddingTop(4).LineHorizontal(1.2f).LineColor("#000");
                    col.Item().PaddingTop(2).Row(r =>
                    {
                        r.RelativeItem().Text("").FontSize(1);
                        r.ConstantItem(100).AlignRight().Text("Rs.").Bold().FontSize(11);
                    });
                    col.Item().LineHorizontal(0.4f).LineColor("#000");
                });

                // ===== SUMMARY + DISTRIBUTION (top of page, full-width) =====
                page.Content().PaddingVertical(4).Column(col =>
                {
                    // Summary box: Total Assets | Total Liabilities+Equity | Net Worth
                    col.Item().PaddingTop(6).Row(r =>
                    {
                        SummaryTile(r.RelativeItem(), "TOTAL ASSETS",        $"{snap.TotalAssets:N0}",         "#059669");
                        r.ConstantItem(6);
                        SummaryTile(r.RelativeItem(), "TOTAL LIABILITIES + EQUITY", $"{(snap.TotalEquity + snap.TotalLiabilities):N0}", "#1E3A8A");
                        r.ConstantItem(6);
                        SummaryTile(r.RelativeItem(), "NET WORTH",          $"{snap.NetWorth:N0}",            "#D97706");
                    });

                    // Distribution row: Assets | Equity+Liabilities
                    col.Item().PaddingTop(10).Row(r =>
                    {
                        r.RelativeItem().Border(0.5f).BorderColor("#059669").Padding(8).Column(c =>
                        {
                            c.Item().Text("Asset Distribution").Bold().FontSize(11).FontColor("#059669");
                            c.Item().PaddingTop(4);
                            DistributionRow(c, "Stock (Inventory at cost)",    snap.InventoryAtCost, snap.InventoryPctOfAssets);
                            DistributionRow(c, "Accounts Receivable (Customers)", snap.TotalReceivable, snap.ReceivablePctOfAssets);
                            DistributionRow(c, "Cash in Hand",                snap.TotalCash, snap.CashPctOfAssets);
                            DistributionRow(c, "Trucks & Equipment (Non-current)", snap.TotalNonCurrentAssets, snap.NonCurrentPctOfAssets);
                        });
                        r.ConstantItem(8);
                        r.RelativeItem().Border(0.5f).BorderColor("#1E3A8A").Padding(8).Column(c =>
                        {
                            c.Item().Text("Equity + Liabilities Distribution").Bold().FontSize(11).FontColor("#1E3A8A");
                            c.Item().PaddingTop(4);
                            DistributionRow(c, "Owner's Equity (Capital + Earnings)", snap.TotalEquity, snap.EquityPct);
                            DistributionRow(c, "Accounts Payable (Suppliers)", snap.TotalPayable, snap.PayablePct);
                            DistributionRow(c, "Long-term debt", snap.TotalNonCurrentLiabilities, snap.LongTermPct);
                        });
                    });

                    // ===== TRADITIONAL VERTICAL ACCOUNTING LAYOUT =====
                    col.Item().PaddingTop(16).LineHorizontal(0.8f).LineColor("#6B7280");
                    col.Item().PaddingTop(8).AlignCenter().Text("Detailed Statement (Assets = Equity + Liabilities)")
                        .Italic().FontSize(10).FontColor("#6B7280");

                    // ----- ASSETS section -----
                    col.Item().PaddingTop(8).Text("Assets").Bold().FontSize(13);
                    col.Item().PaddingTop(4);

                    // Non-current assets
                    col.Item().Text("Non-current assets").Bold().Italic().FontSize(12);
                    AssetLine(col, "Trucks (Mazda fleet)", snap.NonCurrentAssetsTrucks);
                    AssetLine(col, "Tools, equipment & fixtures", snap.NonCurrentAssetsOther);
                    col.Item().PaddingTop(2);
                    SubtotalRow(col, snap.TotalNonCurrentAssets);

                    // Current assets
                    col.Item().PaddingTop(10).Text("Current assets").Bold().Italic().FontSize(12);
                    AssetLine(col, "Inventory at cost", snap.InventoryAtCost);
                    AssetLine(col, "Accounts receivable (Customer khata)", snap.TotalReceivable);
                    AssetLine(col, "Cash in hand", snap.TotalCash);
                    col.Item().PaddingTop(2);
                    SubtotalRow(col, snap.TotalCurrentAssets);

                    // GRAND TOTAL — ASSETS — double underline
                    GrandTotalRow(col, "TOTAL ASSETS", snap.TotalAssets);

                    // ----- EQUITY AND LIABILITIES section -----
                    col.Item().PaddingTop(28).Text("Equity and Liabilities").Bold().FontSize(13);

                    // Shareholders' equity
                    col.Item().PaddingTop(4).Text("Shareholders' equity (Owner's Equity)").Bold().Italic().FontSize(12);
                    AssetLine(col, "Owner's Capital", snap.TotalOwnersCapital);
                    AssetLine(col, "Retained earnings", snap.RetainedEarnings);
                    col.Item().PaddingTop(2);
                    SubtotalRow(col, snap.TotalEquity);

                    // Non-current liabilities
                    col.Item().PaddingTop(10).Text("Non-current liabilities").Bold().Italic().FontSize(12);
                    AssetLine(col, "Long-term bank loan", snap.LongTermDebt);
                    col.Item().PaddingTop(2);
                    SubtotalRow(col, snap.TotalNonCurrentLiabilities);

                    // Current liabilities
                    col.Item().PaddingTop(10).Text("Current liabilities").Bold().Italic().FontSize(12);
                    AssetLine(col, "Short-term debt", snap.ShortTermDebt);
                    AssetLine(col, "Accounts payable (Supplier khata)", snap.TotalPayable);
                    col.Item().PaddingTop(2);
                    SubtotalRow(col, snap.TotalCurrentLiabilities);

                    // GRAND TOTAL — EQUITY + LIABILITIES — double underline
                    var totalEqLiab = snap.TotalEquity + snap.TotalLiabilities;
                    GrandTotalRow(col, "TOTAL EQUITY AND LIABILITIES", totalEqLiab);

                    // Identity check (informational — does NOT block PDF generation)
                    if (Math.Abs(snap.AssetsMinusEquityAndLiabilities) > 1m)
                    {
                        col.Item().PaddingTop(12).Border(0.5f).BorderColor("#D97706").Padding(6).Background("#FEF3C7")
                            .Column(c =>
                            {
                                c.Item().Text("⚠ Balance Sheet does not balance").Bold().FontSize(10).FontColor("#92400E");
                                c.Item().Text($"Assets − (Equity + Liabilities) = Rs. {snap.AssetsMinusEquityAndLiabilities:N2}")
                                    .FontSize(9).FontColor("#92400E");
                                c.Item().Text("Common cause: opening capital not entered in Settings → Business Profile, " +
                                              "or capital injections / owner drawings not logged in the cash ledger.")
                                    .FontSize(9).Italic().FontColor("#92400E");
                            });
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("Generated by AL-BARQ Desktop  ·  As at ").FontSize(8).FontColor("#6B7280");
                    t.Span($"{snap.BalanceSheetDate:dd-MMM-yyyy}").FontSize(8).FontColor("#6B7280");
                    t.Span("  ·  Page ").FontSize(8).FontColor("#6B7280");
                    t.CurrentPageNumber().FontSize(8).FontColor("#6B7280");
                    t.Span(" of ").FontSize(8).FontColor("#6B7280");
                    t.TotalPages().FontSize(8).FontColor("#6B7280");
                });
            });
        }).GeneratePdf(outputPath);
    }

    /// <summary>One indented line of the balance sheet — label on left, amount on right.
    /// Hides the line entirely when amount is 0 (so the empty sections don't clutter the PDF).</summary>
    private static void AssetLine(ColumnDescriptor col, string label, decimal amount)
    {
        col.Item().PaddingVertical(2).Row(r =>
        {
            r.ConstantItem(20);
            r.RelativeItem().Text(label).FontSize(11);
            r.ConstantItem(100).AlignRight().Text($"{amount:N0}").FontSize(11);
        });
    }

    /// <summary>Top-of-page summary tile (used for the 3 large numbers: Total Assets / Total L+E / Net Worth).</summary>
    private static void SummaryTile(IContainer container, string label, string value, string color)
    {
        container.Border(0.8f).BorderColor(color).Padding(8).Column(c =>
        {
            c.Item().Text(label).FontSize(8).FontColor("#6B7280").Bold();
            c.Item().Text($"Rs. {value}").FontSize(16).Bold().FontColor(color);
        });
    }

    /// <summary>One row of the Asset / Liability distribution table. Label on left,
    /// amount in middle, % bar on right.</summary>
    private static void DistributionRow(ColumnDescriptor col, string label, decimal amount, decimal pct)
    {
        col.Item().PaddingVertical(2).Row(r =>
        {
            r.RelativeItem(2).Text(label).FontSize(10);
            r.ConstantItem(80).AlignRight().Text($"Rs. {amount:N0}").FontSize(10).SemiBold();
            r.ConstantItem(40).AlignRight().Text($"{pct:N1}%").FontSize(10).SemiBold().FontColor("#6B7280");
        });
    }

    /// <summary>Subtotal row with a single underline above the number.</summary>
    private static void SubtotalRow(ColumnDescriptor col, decimal amount)
    {
        col.Item().Row(r =>
        {
            r.ConstantItem(20);
            r.RelativeItem();
            r.ConstantItem(100).Column(c =>
            {
                c.Item().LineHorizontal(0.6f).LineColor("#000");
                c.Item().AlignRight().Text(amount > 0 ? $"{amount:N0}" : "").FontSize(11).Bold();
            });
        });
    }

    /// <summary>Grand-total row with a double underline (two thin lines, matching the sample).</summary>
    private static void GrandTotalRow(ColumnDescriptor col, string label, decimal amount)
    {
        col.Item().PaddingTop(14).Row(r =>
        {
            r.ConstantItem(20);
            r.RelativeItem().Text(label).Bold().FontSize(12);
            r.ConstantItem(100).Column(c =>
            {
                c.Item().LineHorizontal(1.2f).LineColor("#000");
                c.Item().LineHorizontal(1.2f).LineColor("#000");
                c.Item().AlignRight().Text($"{amount:N0}").Bold().FontSize(12);
            });
        });
    }

    // ====================== Supplier Payment Receipt (Phase 4) ======================
    /// <summary>
    /// Generate a one-page receipt acknowledging a supplier payment. Mirrors the
    /// customer-statement style. Includes supplier info, payment details, and
    /// the running balance so the supplier can confirm the transaction.
    /// </summary>
    public void GenerateSupplierPaymentReceipt(
        string outputPath,
        SupplierPayment payment,
        Supplier supplier,
        string businessName,
        string? businessAddress,
        string? businessPhone,
        decimal runningBalance)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A5);  // smaller than A4 â€” it's a receipt
                page.Margin(30);
                page.DefaultTextStyle(t => t.FontSize(10).FontFamily(Fonts.Calibri));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(businessName).FontSize(16).Bold().FontColor("#C8102E");
                            if (!string.IsNullOrEmpty(businessAddress)) c.Item().Text(businessAddress).FontSize(8);
                            if (!string.IsNullOrEmpty(businessPhone)) c.Item().Text("Phone: " + businessPhone).FontSize(8);
                        });
                        row.ConstantItem(140).AlignRight().Column(c =>
                        {
                            c.Item().Text("PAYMENT RECEIPT").FontSize(16).Bold().FontColor("#1E3A8A");
                            c.Item().Text(payment.VoucherNumber).FontSize(11).FontColor("#1E3A8A");
                            c.Item().Text(payment.PaymentDate.ToString("dd-MMM-yyyy")).FontSize(9);
                        });
                    });
                });

                page.Content().PaddingVertical(15).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().LineHorizontal(1).LineColor("#1E3A8A");

                    col.Item().Text("Received From").FontSize(8).FontColor("#6B7280");
                    col.Item().Text(supplier.Name).FontSize(13).SemiBold();
                    if (!string.IsNullOrEmpty(supplier.Phone)) col.Item().Text("Phone: " + supplier.Phone).FontSize(9);
                    if (!string.IsNullOrEmpty(supplier.NTN)) col.Item().Text("NTN: " + supplier.NTN).FontSize(9);
                    if (!string.IsNullOrEmpty(supplier.Address)) col.Item().Text(supplier.Address).FontSize(9);

                    col.Item().PaddingTop(10).LineHorizontal(0.5f).LineColor("#9CA3AF");

                    col.Item().Text("Payment Details").FontSize(10).SemiBold().FontColor("#1E3A8A");

                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Text("Amount:");
                        row.ConstantItem(120).AlignRight().Text($"Rs. {payment.Amount:N2}").Bold();
                    });
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Text("Payment Method:");
                        row.ConstantItem(120).AlignRight().Text(MethodName(payment.PaymentMethodId));
                    });
                    if (!string.IsNullOrEmpty(payment.ChequeNumber))
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Text("Cheque #:");
                            row.ConstantItem(120).AlignRight().Text(payment.ChequeNumber);
                        });
                        if (payment.ChequeDate.HasValue)
                        {
                            col.Item().Row(row =>
                            {
                                row.RelativeItem().Text("Cheque Date:");
                                row.ConstantItem(120).AlignRight().Text(payment.ChequeDate.Value.ToString("dd-MMM-yyyy"));
                            });
                        }
                    }
                    if (!string.IsNullOrEmpty(payment.Notes))
                    {
                        col.Item().PaddingTop(5).Text("Notes: " + payment.Notes).FontSize(9).Italic();
                    }

                    col.Item().PaddingTop(15).LineHorizontal(0.5f).LineColor("#9CA3AF");

                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Text("Balance After This Payment:").SemiBold();
                        row.ConstantItem(120).AlignRight().Text($"Rs. {runningBalance:N2}")
                            .Bold().FontColor(runningBalance <= 0.01m ? "#059669" : "#D97706");
                    });
                    col.Item().PaddingTop(2).Text(runningBalance <= 0.01m ? "âœ“ Account settled" : "Outstanding balance remains â€” see supplier ledger for details")
                        .FontSize(9).Italic().FontColor("#6B7280");
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("Generated by AL-BARQ Desktop on ");
                    t.Span(DateTime.Now.ToString("dd-MMM-yyyy HH:mm")).SemiBold();
                });
            });
        }).GeneratePdf(outputPath);
    }

    private static string MethodName(int methodId) => methodId switch
    {
        1 => "Cash",
        2 => "Bank",
        3 => "Cheque",
        _ => $"Method #{methodId}"
    };

    /// <summary>
    /// Phase C: generate a PDF purchase receipt (Khareedari Bill) for a Purchase record.
    /// Mirrors the layout of GenerateSaleInvoice (A5, brand header, items table, totals)
    /// but on the buy side: supplier instead of customer, per-purchase expenses (Mazdoori,
    /// Parali, Transport, Damaged) instead of discount/tax, and Grand Total = items + expenses.
    /// Saves the user a paper-trail file alongside the DB row.
    /// </summary>
    public void GeneratePurchaseReceipt(string outputPath,
                                        Purchase purchase,
                                        IEnumerable<PurchaseItem> items,
                                        IEnumerable<DamagedItem> damaged,
                                        Supplier? supplier,
                                        string businessName,
                                        string businessAddress,
                                        string? businessPhone,
                                        string? businessGstin = null,
                                        string? businessState = null,
                                        string? bankAccountName = null,
                                        string? bankAccountNumber = null,
                                        string? bankIfscCode = null)
    {
        var itemList = items.ToList();
        var damagedList = damaged.ToList();
        decimal itemsTotal = purchase.TotalItemValue;
        decimal mazdoori  = purchase.MazdooriAmount;
        decimal parali    = purchase.ParaliAmount;
        decimal transport = purchase.TransportAmount;
        decimal damagedAmt = purchase.DamagedGoodsAmount;
        decimal grandTotal = purchase.GrandTotal;
        decimal sgstPct = purchase.SgstPercent, sgstAmt = purchase.SgstAmount;
        decimal cgstPct = purchase.CgstPercent, cgstAmt = purchase.CgstAmount;
        decimal igstPct = purchase.IgstPercent, igstAmt = purchase.IgstAmount;

        var data = new GstInvoiceData
        {
            Title = "PURCHASE BILL",
            BusinessName = businessName,
            BusinessAddress = businessAddress,
            BusinessPhone = businessPhone,
            BusinessGstin = businessGstin,
            BusinessState = businessState,
            InvoiceNo = purchase.BillNumber ?? "",
            InvoiceDate = purchase.PurchaseDate.ToString("dd-MMM-yyyy"),

            // Phase AV: Bill To is the supplier on a purchase bill.
            BillName = string.IsNullOrEmpty(purchase.SupplierName) ? "-" : purchase.SupplierName,
            BillAddress = supplier?.Address ?? "",
            BillPhone = supplier?.Phone ?? "",
            BillGstin = supplier?.GSTIN ?? "",
            BillState = supplier?.State ?? "",

            // Ship To â€” only printed if purchase has shipping fields set.
            ShipName = purchase.ShippingName ?? "",
            ShipAddress = purchase.ShippingAddress ?? "",
            ShipPhone = purchase.ShippingPhone ?? "",
            ShipGstin = purchase.ShippingGstin ?? "",
            ShipState = purchase.ShippingState ?? "",

            Items = itemList.Select(it => new GstInvoiceItem
            {
                Sno = 0,
                Description = string.IsNullOrEmpty(it.Color) ? (it.ItemName ?? "") : $"{it.ItemName} ({it.Color})",
                Hsn = it.HsnCode ?? "",
                Qty = it.Quantity,
                Mrp = it.Mrp,
                Amount = it.TotalValue
            }).ToList(),
            Subtotal = itemsTotal,
            Discount = 0,
            DiscountPercent = 0,
            SgstPercent = sgstPct, SgstAmount = sgstAmt,
            CgstPercent = cgstPct, CgstAmount = cgstAmt,
            IgstPercent = igstPct, IgstAmount = igstAmt,
            LegacyTax = 0,
            Total = grandTotal,
            Balance = 0,
            AmountPaid = 0,
            BankAccountName = bankAccountName,
            BankAccountNumber = bankAccountNumber,
            BankIfscCode = bankIfscCode
        };
        for (int i = 0; i < data.Items.Count; i++) data.Items[i].Sno = i + 1;

        // Phase AV: damaged items show in red in the table
        foreach (var d in damagedList)
        {
            data.Items.Add(new GstInvoiceItem
            {
                Sno = data.Items.Count + 1,
                Description = $"âš  DAMAGED: {d.ItemName} ({d.Disposition})",
                Hsn = "",
                Qty = d.Quantity,
                Mrp = 0,
                Amount = -d.ValueLost,
                IsDamaged = true
            });
        }

        // Per-purchase expenses go below the summary block as a separate
        // "Additional Charges" list (Mazdoori/Parali/Transport/Damaged).
        if (mazdoori > 0)  data.AdditionalCharges.Add(("Mazdoori (Ù…Ø²Ø¯ÙˆØ±ÛŒ)",  mazdoori));
        if (parali > 0)    data.AdditionalCharges.Add(("Parali (Ù¾Ø±Ø§Ù„ÛŒ)",      parali));
        if (transport > 0) data.AdditionalCharges.Add(("Transport",           transport));
        if (damagedAmt > 0) data.AdditionalCharges.Add(("Damaged Goods",     damagedAmt));

        Document.Create(container =>
        {
            container.Page(page => BuildGstInvoicePage(page, data));
        }).GeneratePdf(outputPath);
    }

    // ====================== PHASE AV++ PAPER-STYLE INVOICE LAYOUT ======================
    /// <summary>
    /// Phase AV++: simple value type for paper-style invoice rendering. Kept for
    /// the legacy build-paper path; new GST bills route through BuildGstInvoicePage.
    /// </summary>
    private class PaperInvoiceItem
    {
        public string Qty { get; set; } = "";
        public string Description { get; set; } = "";
        public string Rate { get; set; } = "";
        public string Total { get; set; } = "";
    }
    private class PaperInvoiceData
    {
        public string Title { get; set; } = "";
        public string PhoneLine { get; set; } = "";
        public string SloganUrdu { get; set; } = "";
        public string CompanyUrdu { get; set; } = "Ø§Ù„Ø¨Ø±Ù‚ Ù¹Ø±ÛŒÚˆÙ†Ú¯ Ú©Ù…Ù¾Ù†ÛŒ";
        public string CompanyEnglish { get; set; } = "";
        public string CustomerLabel { get; set; } = "Ù†Ø§Ù… Ú¯Ø§Û:";
        public string CustomerName { get; set; } = "";
        public string BillNumberLabel { get; set; } = "Ù†Ù…Ø¨Ø±:";
        public string BillNumber { get; set; } = "";
        public string DateLabel { get; set; } = "ØªØ§Ø±ÛŒØ®:";
        public string BillDate { get; set; } = "";
        public List<PaperInvoiceItem> Items { get; set; } = new();
        public string SubtotalLabel { get; set; } = "Ø³Ø§Ù…Ø§Ù† Ú©Ù„:";
        public string SubtotalValue { get; set; } = "";
        public List<(string Label, string Value)> Extras { get; set; } = new();
        public string TotalLabel { get; set; } = "Ú©Ù„ Ø±Ù‚Ù…:";
        public string TotalValue { get; set; } = "";
        public string AmountPaidLabel { get; set; } = "Ø§Ø¯Ø§Ø¦ÛŒÚ¯ÛŒ:";
        public string AmountPaidValue { get; set; } = "";
        public string BalanceLabel { get; set; } = "Ø¨Ù‚Ø§ÛŒØ§:";
        public string BalanceValue { get; set; } = "";
    }

    /// <summary>
    /// Phase AV++: render the paper-style page that matches the user's handwritten
    /// invoice format. Used by both GenerateSaleInvoice (non-FBR) and GeneratePurchaseReceipt.
    ///
    /// Layout (top to bottom):
    ///   â€¢ Right-aligned phone line (3 numbers joined with " / ")
    ///   â€¢ Centered Urdu slogan (italic, brand blue)
    ///   â€¢ Centered Urdu company name (large, brand red)
    ///   â€¢ Centered English subtitle (smaller)
    ///   â€¢ Centered Title (SALES INVOICE / PURCHASE RECEIPT)
    ///   â€¢ Customer row (Ù†Ø§Ù… Ú¯Ø§Û)
    ///   â€¢ Bill # + Date row (Ù†Ù…Ø¨Ø± / ØªØ§Ø±ÛŒØ®)
    // ====================== PHASE AV: myBillBook GST INVOICE LAYOUT ======================
    /// <summary>
    /// Phase AV: one row of the items table on the GST invoice. S.No is assigned
    /// at fill time (1..N). Mrp is optional â€” 0 is hidden. IsDamaged renders in red.
    /// </summary>
    private class GstInvoiceItem
    {
        public int Sno { get; set; }
        public string Description { get; set; } = "";
        public string Hsn { get; set; } = "";
        public decimal Qty { get; set; }
        public decimal Mrp { get; set; }
        public decimal Amount { get; set; }
        public bool IsDamaged { get; set; }
    }

    /// <summary>
    /// Phase AV: value type for the myBillBook-style GST invoice. Filled by
    /// GenerateSaleInvoice / GeneratePurchaseReceipt, rendered by BuildGstInvoicePage.
    /// Mirrors the myBillBook template (purple header bar, Bill To + Shipping To
    /// side-by-side, items table with HSN/MRP, SGST/CGST/Discount summary,
    /// Amount in Words, Bank Details).
    /// </summary>
    private class GstInvoiceData
    {
        public string Title { get; set; } = "SALES BILL";      // or "PURCHASE BILL"
        // Business / header
        public string BusinessName { get; set; } = "";
        public string BusinessAddress { get; set; } = "";
        public string? BusinessPhone { get; set; }
        public string? BusinessGstin { get; set; }
        public string? BusinessState { get; set; }
        public string InvoiceNo { get; set; } = "";
        public string InvoiceDate { get; set; } = "";
        // Bill To
        public string BillName { get; set; } = "";
        public string BillAddress { get; set; } = "";
        public string BillPhone { get; set; } = "";
        public string BillGstin { get; set; } = "";
        public string BillState { get; set; } = "";
        // Shipping To (rendered only if at least Name is set)
        public string ShipName { get; set; } = "";
        public string ShipAddress { get; set; } = "";
        public string ShipPhone { get; set; } = "";
        public string ShipGstin { get; set; } = "";
        public string ShipState { get; set; } = "";
        public bool HasShipping => !string.IsNullOrWhiteSpace(ShipName) || !string.IsNullOrWhiteSpace(ShipAddress);
        // Items
        public List<GstInvoiceItem> Items { get; set; } = new();
        // Summary
        public decimal Subtotal { get; set; }
        public decimal Discount { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal SgstPercent { get; set; } public decimal SgstAmount { get; set; }
        public decimal CgstPercent { get; set; } public decimal CgstAmount { get; set; }
        public decimal IgstPercent { get; set; } public decimal IgstAmount { get; set; }
        public decimal LegacyTax { get; set; }                  // backwards-compat for single-tax
        public decimal Total { get; set; }
        public decimal Balance { get; set; }
        public decimal AmountPaid { get; set; }
        // Bank footer
        public string? BankAccountName { get; set; }
        public string? BankAccountNumber { get; set; }
        public string? BankIfscCode { get; set; }
        public bool HasBank => !string.IsNullOrWhiteSpace(BankAccountName)
                            || !string.IsNullOrWhiteSpace(BankAccountNumber)
                            || !string.IsNullOrWhiteSpace(BankIfscCode);
        // Per-purchase extras (Mazdoori / Parali / Transport / Damaged)
        public List<(string Label, decimal Amount)> AdditionalCharges { get; set; } = new();
    }

    /// <summary>
    /// Phase AV: render the myBillBook-style GST invoice (Sales or Purchase).
    ///
    /// Layout (top to bottom):
    ///   1. Purple header bar with title centered
    ///   2. Two-column "Business header" (left: Name / Address / Phone / ;
    ///      right: GSTIN / Invoice no / State)
    ///   3. Two-column Bill To / Shipping To (purple sub-bar with white text)
    ///   4. Items table: S.No | Goods Description | HSN | QTY | MRP | Amount
    ///      (purple header, white text)
    ///   5. Summary: Amount in words (full-width) + 2-col grid
    ///      (Bank Details left; Discount / SGST / CGST / IGST / Balance / Total right)
    ///   6. Footer: payment info if any, thank-you note
    /// </summary>
    private void BuildGstInvoicePage(PageDescriptor page, GstInvoiceData d)
    {
        const string BrandPurple = "#5B2B8C";
        const string BrandPurpleLight = "#F3EAFB";
        page.Size(PageSizes.A4);                  // bigger than A5 â€” table needs room
        page.Margin(28);
        page.DefaultTextStyle(t => t.FontSize(9).FontFamily("Segoe UI"));

        // ====== HEADER: purple title bar ======
        page.Header().Column(col =>
        {
            col.Item().Background(BrandPurple).PaddingVertical(14.0f).PaddingHorizontal(10.0f).AlignCenter()
                .Text(d.Title).FontSize(22).Bold().FontColor("#FFFFFF");
        });

        page.Content().PaddingVertical(8).Column(col =>
        {
            // ====== BUSINESS HEADER (two columns) ======
            col.Item().PaddingTop(8).Row(r =>
            {
                r.RelativeItem().Column(c =>
                {
                    LabeledText(c, "Business Name",  d.BusinessName);
                    LabeledText(c, "Address",        d.BusinessAddress);
                    LabeledText(c, "Phone Number",   d.BusinessPhone);
                });
                r.ConstantItem(8);
                r.RelativeItem().Column(c =>
                {
                    LabeledText(c, "GSTIN No",   d.BusinessGstin);
                    LabeledText(c, "Invoice no", d.InvoiceNo);
                    LabeledText(c, "State",      d.BusinessState);
                });
            });

            // ====== BILL TO + SHIPPING TO ======
            col.Item().PaddingTop(14).Row(r =>
            {
                r.RelativeItem().Column(c =>
                {
                    c.Item().Background(BrandPurple).PaddingVertical(6.0f).PaddingHorizontal(4.0f)
                        .Text("Bill To:").FontSize(11).Bold().FontColor("#FFFFFF");
                    c.Item().PaddingVertical(8.0f).PaddingHorizontal(6.0f).Border(0.5f).BorderColor(BrandPurple).Column(inner =>
                    {
                        LabeledText(inner, "Name",     d.BillName);
                        LabeledText(inner, "Address",  d.BillAddress);
                        LabeledText(inner, "Phone No", d.BillPhone);
                        LabeledText(inner, "GSTIN",    d.BillGstin);
                        LabeledText(inner, "State",    d.BillState);
                    });
                });
                r.ConstantItem(10);
                r.RelativeItem().Column(c =>
                {
                    c.Item().Background(BrandPurple).PaddingVertical(6.0f).PaddingHorizontal(4.0f)
                        .Text("Shipping To:").FontSize(11).Bold().FontColor("#FFFFFF");
                    if (d.HasShipping)
                    {
                        c.Item().PaddingVertical(8.0f).PaddingHorizontal(6.0f).Border(0.5f).BorderColor(BrandPurple).Column(inner =>
                        {
                            LabeledText(inner, "Name",     d.ShipName);
                            LabeledText(inner, "Address",  d.ShipAddress);
                            LabeledText(inner, "Phone No", d.ShipPhone);
                            LabeledText(inner, "GSTIN",    d.ShipGstin);
                            LabeledText(inner, "State",    d.ShipState);
                        });
                    }
                    else
                    {
                        c.Item().PaddingVertical(8.0f).PaddingHorizontal(6.0f).Border(0.5f).BorderColor(BrandPurple)
                            .Text("Same as Bill To").Italic().FontSize(9).FontColor("#888");
                    }
                });
            });

            // ====== ITEMS TABLE ======
            col.Item().PaddingTop(14).Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.ConstantColumn(28);   // S.No
                    c.RelativeColumn(4);    // Goods Description
                    c.ConstantColumn(60);   // HSN
                    c.ConstantColumn(45);   // QTY
                    c.ConstantColumn(60);   // MRP
                    c.ConstantColumn(75);   // Amount
                });
                table.Header(h =>
                {
                    h.Cell().Background(BrandPurple).PaddingVertical(5.0f).PaddingHorizontal(3.0f).AlignCenter()
                        .Text("S.No").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background(BrandPurple).PaddingVertical(5.0f).PaddingHorizontal(3.0f).AlignCenter()
                        .Text("Goods Description").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background(BrandPurple).PaddingVertical(5.0f).PaddingHorizontal(3.0f).AlignCenter()
                        .Text("HSN").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background(BrandPurple).PaddingVertical(5.0f).PaddingHorizontal(3.0f).AlignCenter()
                        .Text("QTY").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background(BrandPurple).PaddingVertical(5.0f).PaddingHorizontal(3.0f).AlignCenter()
                        .Text("MRP").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background(BrandPurple).PaddingVertical(5.0f).PaddingHorizontal(3.0f).AlignCenter()
                        .Text("Amount").FontColor("#FFFFFF").Bold().FontSize(9);
                });
                if (d.Items.Count == 0)
                {
                    table.Cell().ColumnSpan(6).Padding(10).AlignCenter()
                        .Text("(no items)").Italic().FontSize(9);
                }
                else
                {
                    foreach (var it in d.Items)
                    {
                        var damagedColor = it.IsDamaged ? "#DC2626" : "#000";
                        table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").PaddingVertical(4.0f).PaddingHorizontal(3.0f).AlignCenter()
                            .Text(it.Sno.ToString()).FontSize(9);
                        table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").PaddingVertical(4.0f).PaddingHorizontal(3.0f)
                            .Text(it.Description).FontSize(9).FontColor(damagedColor);
                        table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").PaddingVertical(4.0f).PaddingHorizontal(3.0f).AlignCenter()
                            .Text(string.IsNullOrEmpty(it.Hsn) ? "-" : it.Hsn).FontSize(9);
                        table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").PaddingVertical(4.0f).PaddingHorizontal(3.0f).AlignCenter()
                            .Text($"{it.Qty:N2}").FontSize(9);
                        table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").PaddingVertical(4.0f).PaddingHorizontal(3.0f).AlignRight()
                            .Text(it.Mrp > 0 ? $"{it.Mrp:N2}" : "-").FontSize(9);
                        table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").PaddingVertical(4.0f).PaddingHorizontal(3.0f).AlignRight()
                            .Text($"{it.Amount:N2}").FontSize(9).FontColor(damagedColor);
                    }
                }
            });

            // ====== AMOUNT IN WORDS (full width) ======
            col.Item().PaddingTop(14).Border(0.6f).BorderColor(BrandPurple).PaddingVertical(8.0f).PaddingHorizontal(6.0f).Column(aw =>
            {
                aw.Item().Text("Amount in words:").Bold().FontSize(9);
                aw.Item().PaddingTop(2).Text(NumberToWords((long)d.Total) + " rupees only").Italic().FontSize(10);
            });

            // ====== BANK DETAILS + SUMMARY GRID ======
            col.Item().PaddingTop(10).Row(r =>
            {
                // Left column: Bank Details
                r.RelativeItem().Column(c =>
                {
                    c.Item().Background(BrandPurpleLight).PaddingVertical(6.0f).PaddingHorizontal(4.0f)
                        .Text("Bank Details").Bold().FontSize(10).FontColor(BrandPurple);
                    if (d.HasBank)
                    {
                        c.Item().PaddingVertical(8.0f).PaddingHorizontal(6.0f).Border(0.5f).BorderColor(BrandPurple).Column(inner =>
                        {
                            LabeledText(inner, "Account Name",   d.BankAccountName);
                            LabeledText(inner, "Account Number", d.BankAccountNumber);
                            LabeledText(inner, "IFSC Code",      d.BankIfscCode);
                        });
                    }
                    else
                    {
                        c.Item().PaddingVertical(8.0f).PaddingHorizontal(6.0f).Border(0.5f).BorderColor(BrandPurple)
                            .Text("(no bank details on file)").Italic().FontSize(9).FontColor("#888");
                    }
                });
                r.ConstantItem(10);
                // Right column: Summary lines
                r.RelativeItem().Column(c =>
                {
                    SummaryLine(c, "Subtotal",   d.Subtotal, false);
                    if (d.Discount > 0)
                    {
                        var label = d.DiscountPercent > 0
                            ? $"Discount ({d.DiscountPercent:N1}%)"
                            : "Discount";
                        SummaryLine(c, label, -d.Discount, false, "#DC2626");
                    }
                    if (d.SgstAmount > 0)
                        SummaryLine(c, $"SGST ({d.SgstPercent:N1}%)", d.SgstAmount, false);
                    if (d.CgstAmount > 0)
                        SummaryLine(c, $"CGST ({d.CgstPercent:N1}%)", d.CgstAmount, false);
                    if (d.IgstAmount > 0)
                        SummaryLine(c, $"IGST ({d.IgstPercent:N1}%)", d.IgstAmount, false);
                    if (d.LegacyTax > 0 && d.SgstAmount + d.CgstAmount + d.IgstAmount == 0)
                        SummaryLine(c, "Tax", d.LegacyTax, false);
                    foreach (var (lbl, amt) in d.AdditionalCharges)
                        SummaryLine(c, lbl, amt, false);
                    // Balance (only if amount paid < total)
                    if (d.AmountPaid > 0 && d.Balance > 0)
                        SummaryLine(c, "Balance", d.Balance, true);
                    // Total â€” bold, larger
                    c.Item().PaddingTop(4).BorderTop(0.8f).BorderColor(BrandPurple).PaddingVertical(6.0f).PaddingHorizontal(4.0f).Row(tr =>
                    {
                        tr.RelativeItem().Text("Total:").Bold().FontSize(13).FontColor(BrandPurple);
                        tr.ConstantItem(110).AlignRight().Text($"Rs. {d.Total:N2}").Bold().FontSize(13).FontColor(BrandPurple);
                    });
                });
            });
        });

        page.Footer().AlignCenter().PaddingTop(8).Text(t =>
        {
            t.Span("Thank you for your business").FontSize(8).Italic().FontColor("#6B7280");
        });
    }

    /// <summary>Render "Label:  value" on two lines if value is non-empty.</summary>
    private static void LabeledText(ColumnDescriptor c, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        c.Item().PaddingBottom(2).Text(t =>
        {
            t.Span($"{label}: ").SemiBold().FontSize(9);
            t.Span(value).FontSize(9);
        });
    }

    /// <summary>Render a summary line ("Discount:  Rs. 100.00"). Right-aligned value.</summary>
    private static void SummaryLine(ColumnDescriptor c, string label, decimal amount, bool bold, string? color = null)
    {
        c.Item().PaddingVertical(2).Row(r =>
        {
            r.RelativeItem().Text(label).FontSize(10).SemiBold().FontColor(color ?? "#000");
            var sign = amount < 0 ? "- " : "";
            r.ConstantItem(110).AlignRight()
                .Text($"{sign}Rs. {Math.Abs(amount):N2}")
                .FontSize(10).SemiBold().FontColor(color ?? "#000");
        });
    }

    /// <summary>
    /// Convert a long integer to English words (e.g. 1234 -> "one thousand two hundred thirty-four").
    /// Used to print the "Amount in words" line on GST invoices. Supports 0..999,999,999,999.
    /// </summary>
    private static string NumberToWords(long number)
    {
        if (number == 0) return "zero";
        if (number < 0) return "minus " + NumberToWords(-number);
        string[] ones = { "", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
                          "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen",
                          "seventeen", "eighteen", "nineteen" };
        string[] tens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };
        string s = "";
        int[] tiers = { 1000000000, 1000000, 1000, 100 };
        string[] tierNames = { "billion", "million", "thousand", "hundred" };
        for (int i = 0; i < tiers.Length; i++)
        {
            if (number >= tiers[i])
            {
                long top = number / tiers[i];
                number %= tiers[i];
                if (s.Length > 0) s += " ";
                s += NumberToWords(top) + " " + tierNames[i];
            }
        }
        if (number >= 20)
        {
            if (s.Length > 0) s += " ";
            s += tens[number / 10];
            number %= 10;
            if (number > 0) s += "-" + ones[number];
        }
        else if (number > 0)
        {
            if (s.Length > 0) s += " ";
            s += ones[number];
        }
        return s.Trim();
    }

    private void BuildPaperInvoicePage(PageDescriptor page, PaperInvoiceData d)
    {
        page.Size(PageSizes.A5);
        page.Margin(15);
        page.DefaultTextStyle(t => t.FontSize(9).FontFamily("Segoe UI"));

        // ====== HEADER ======
        page.Header().Column(col =>
        {
            if (!string.IsNullOrEmpty(d.PhoneLine))
                col.Item().AlignRight().Text(d.PhoneLine).FontSize(8);
            if (!string.IsNullOrEmpty(d.SloganUrdu))
                col.Item().AlignCenter().Text(d.SloganUrdu).FontSize(8).Italic().FontColor("#1E3A8A");
            if (!string.IsNullOrEmpty(d.CompanyUrdu))
                col.Item().PaddingTop(2).AlignCenter().Text(d.CompanyUrdu).FontSize(16).Bold().FontColor("#C8102E");
            if (!string.IsNullOrEmpty(d.CompanyEnglish))
                col.Item().AlignCenter().Text(d.CompanyEnglish).FontSize(9);
            if (!string.IsNullOrEmpty(d.Title))
                col.Item().PaddingTop(4).AlignCenter().Text(d.Title).FontSize(11).Bold();
        });

        // ====== BODY =====
        // Render Urdu labels and values in SEPARATE Text elements (not the same
        // Text().Span()) so each Text element gets its own bidi run and Latin
        // chars/digits inside a single Text never get mirrored. This avoids the
        // "Bill To" â†’ "(oT lliB)" bidirectional reversal bug that haunted Phase AV++.
        page.Content().PaddingVertical(4).Column(col =>
        {
            // Ù†Ø§Ù… Ú¯Ø§Û: [customer name]
            col.Item().PaddingTop(2).Row(r =>
            {
                r.RelativeItem().Text(d.CustomerLabel + "  ").Bold().FontSize(9);
                r.RelativeItem().Text(d.CustomerName).FontSize(10);
            });

            // Ù†Ù…Ø¨Ø±: [bill#]   ØªØ§Ø±ÛŒØ®: [date]
            col.Item().PaddingTop(2).Row(r =>
            {
                r.RelativeItem().Text(d.BillNumberLabel + "  ").Bold().FontSize(9);
                r.RelativeItem().Text(d.BillNumber).FontSize(10);
                r.ConstantItem(15);
                r.RelativeItem().Text("  " + d.DateLabel + "  ").Bold().FontSize(9);
                r.RelativeItem().Text(d.BillDate).FontSize(10);
            });

            col.Item().PaddingTop(8).Border(0.6f).BorderColor("#1E3A8A").Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.ConstantColumn(40);
                    c.RelativeColumn(3);
                    c.ConstantColumn(70);
                    c.ConstantColumn(70);
                });
                table.Header(h =>
                {
                    h.Cell().Background("#1E3A8A").AlignCenter().Padding(3).Text("ØªØ¹Ø¯Ø§Ø¯").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background("#1E3A8A").AlignCenter().Padding(3).Text("ØªÙØµÛŒÙ„").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background("#1E3A8A").AlignCenter().Padding(3).Text("Ø±ÛŒÙ¹").FontColor("#FFFFFF").Bold().FontSize(9);
                    h.Cell().Background("#1E3A8A").AlignCenter().Padding(3).Text("Ø±ÙˆÙ¾Û’").FontColor("#FFFFFF").Bold().FontSize(9);
                });
                if (d.Items.Count == 0)
                {
                    table.Cell().ColumnSpan(4).Padding(6).AlignCenter().Text("(Ú©ÙˆØ¦ÛŒ Ø¢Ø¦Ù¹Ù… Ù†ÛÛŒÚº)").FontSize(8).Italic();
                }
                foreach (var item in d.Items)
                {
                    // Each cell is a separate Text element â€” no bidi mixing inside one span.
                    table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").AlignCenter().Padding(3).Text(item.Qty).FontSize(9);
                    table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").Padding(3).Text(item.Description).FontSize(9);
                    table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").AlignRight().Padding(3).Text(item.Rate).FontSize(9);
                    table.Cell().BorderTop(0.4f).BorderColor("#CBD5E1").AlignRight().Padding(3).Text(item.Total).FontSize(9);
                }
            });

            col.Item().PaddingTop(8).AlignRight().Column(t =>
            {
                if (!string.IsNullOrEmpty(d.SubtotalValue))
                {
                    t.Item().Text(d.SubtotalLabel + "  " + d.SubtotalValue).FontSize(9);
                }
                foreach (var (lbl, val) in d.Extras)
                {
                    if (!string.IsNullOrEmpty(val))
                        t.Item().Text(lbl + "  " + val).FontSize(9);
                    else
                        t.Item().Text(lbl).FontSize(9);
                }
                if (!string.IsNullOrEmpty(d.TotalValue))
                {
                    t.Item().PaddingTop(4).Text(d.TotalLabel + "  " + d.TotalValue).Bold().FontSize(12).FontColor("#C8102E");
                }
                if (!string.IsNullOrEmpty(d.AmountPaidValue))
                {
                    t.Item().PaddingTop(2).Text(d.AmountPaidLabel + "  " + d.AmountPaidValue).FontSize(9);
                }
                if (!string.IsNullOrEmpty(d.BalanceValue))
                {
                    t.Item().PaddingTop(2).Text(d.BalanceLabel + "  " + d.BalanceValue).Bold().FontSize(10).FontColor("#DC2626");
                }
            });
        });

        // Footer: just "Ø´Ú©Ø±ÛŒÛ" â€” keep it simple, no English mixing
        page.Footer().AlignCenter().Text(t =>
        {
            t.Span("Ø´Ú©Ø±ÛŒÛ").FontSize(9).FontColor("#64748B");
        });
    }
    // ====================== Phase AW+: Reports Section Additions ======================
    // Three new reports for the Reports tab: Asset Distribution, Liability + Equity
    // Distribution, and Profit & Loss. Each uses BalanceSheetSnapshot for the period
    // data so the same numbers show in BalanceSheet view and Reports view.

    /// <summary>
    /// Asset Distribution PDF: where the business's money is sitting
    /// (Stock / Receivables / Cash / Equipment) with absolute amounts and % share.
    /// </summary>
    public void GenerateAssetDistribution(string outputPath, ALBARQ.Core.Models.BalanceSheetSnapshot snap)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(11).FontFamily(Fonts.Calibri));

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("ASSET DISTRIBUTION").FontSize(20).Bold().FontColor("#059669");
                    col.Item().AlignCenter().PaddingTop(2).Text($"As of {snap.BalanceSheetDate:dd MMMM yyyy}")
                        .FontSize(11).Italic();
                    col.Item().AlignCenter().Text(snap.BusinessName).FontSize(11).Bold();
                    col.Item().PaddingTop(4).LineHorizontal(1.2f).LineColor("#059669");
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Item().PaddingTop(4).Border(0.8f).BorderColor("#059669").Padding(10).Column(c =>
                    {
                        c.Item().Text("TOTAL ASSETS").FontSize(9).FontColor("#6B7280").Bold();
                        c.Item().Text($"Rs. {snap.TotalAssets:N0}").FontSize(22).Bold().FontColor("#059669");
                        c.Item().PaddingTop(2).Text($"Period: {snap.PeriodLabel}").FontSize(9).Italic().FontColor("#6B7280");
                    });

                    col.Item().PaddingTop(14).Text("Where Your Money Is Sitting").Bold().FontSize(13).FontColor("#059669");
                    col.Item().PaddingTop(8).Table(t =>
                    {
                        t.ColumnsDefinition(cd =>
                        {
                            cd.RelativeColumn(4);
                            cd.RelativeColumn(2);
                            cd.RelativeColumn(1);
                        });
                        t.Header(h =>
                        {
                            h.Cell().Element(CellHeader).Text("Asset Class");
                            h.Cell().Element(CellHeader).AlignRight().Text("Amount (Rs.)");
                            h.Cell().Element(CellHeader).AlignRight().Text("% Share");
                        });
                        DistributionPdfRow(t, "Stock (Inventory at cost)", snap.InventoryAtCost, snap.InventoryPctOfAssets, "#7C3AED");
                        DistributionPdfRow(t, "Accounts Receivable (Customers)", snap.TotalReceivable, snap.ReceivablePctOfAssets, "#1E3A8A");
                        DistributionPdfRow(t, "Cash in Hand", snap.TotalCash, snap.CashPctOfAssets, "#059669");
                        DistributionPdfRow(t, "Trucks & Equipment (Non-current)", snap.TotalNonCurrentAssets, snap.NonCurrentPctOfAssets, "#6B7280");
                        t.Cell().Element(TotalLabelCell).Text("TOTAL ASSETS").Bold().FontSize(12).FontColor("#059669");
                        t.Cell().Element(TotalValueCell).AlignRight().Text($"Rs. {snap.TotalAssets:N0}").Bold().FontSize(12).FontColor("#059669");
                        t.Cell().Element(TotalValueCell).AlignRight().Text("100.0%").Bold().FontSize(12).FontColor("#059669");
                    });

                    var topPct = snap.InventoryPctOfAssets;
                    string insight = topPct >= 50
                        ? $"Inventory-heavy: {topPct:N1}% of your assets are tied up in stock. High exposure to demand drops."
                        : topPct >= 30
                        ? $"Balanced: Inventory at {topPct:N1}% of assets. Reasonable for a ceramics shop."
                        : $"Cash-rich: Only {topPct:N1}% of assets in stock. Consider re-investing in inventory.";
                    col.Item().PaddingTop(16).Border(0.5f).BorderColor("#059669").Background("#F0FDF4").Padding(10).Text(insight).FontSize(11).Italic();
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("Generated: ").FontSize(8).FontColor("#6B7280");
                    t.Span($"{DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(8).FontColor("#6B7280");
                });
            });
        }).GeneratePdf(outputPath);
    }

    /// <summary>
    /// Liability + Equity Distribution PDF: who the business owes vs. what the owner
    /// has put in (Equity / Payables / Long-term debt) with %.
    /// </summary>
    public void GenerateLiabilityEquityDistribution(string outputPath, ALBARQ.Core.Models.BalanceSheetSnapshot snap)
    {
        var totalLE = snap.TotalEquity + snap.TotalLiabilities;
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(11).FontFamily(Fonts.Calibri));

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("LIABILITY + EQUITY DISTRIBUTION").FontSize(20).Bold().FontColor("#1E3A8A");
                    col.Item().AlignCenter().PaddingTop(2).Text($"As of {snap.BalanceSheetDate:dd MMMM yyyy}")
                        .FontSize(11).Italic();
                    col.Item().AlignCenter().Text(snap.BusinessName).FontSize(11).Bold();
                    col.Item().PaddingTop(4).LineHorizontal(1.2f).LineColor("#1E3A8A");
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Item().PaddingTop(4).Border(0.8f).BorderColor("#1E3A8A").Padding(10).Column(c =>
                    {
                        c.Item().Text("TOTAL LIABILITIES + EQUITY").FontSize(9).FontColor("#6B7280").Bold();
                        c.Item().Text($"Rs. {totalLE:N0}").FontSize(22).Bold().FontColor("#1E3A8A");
                        c.Item().PaddingTop(2).Text($"Period: {snap.PeriodLabel}").FontSize(9).Italic().FontColor("#6B7280");
                    });

                    col.Item().PaddingTop(14).Text("Who the Business Owes vs Owner's Stake").Bold().FontSize(13).FontColor("#1E3A8A");
                    col.Item().PaddingTop(8).Table(t =>
                    {
                        t.ColumnsDefinition(cd =>
                        {
                            cd.RelativeColumn(4);
                            cd.RelativeColumn(2);
                            cd.RelativeColumn(1);
                        });
                        t.Header(h =>
                        {
                            h.Cell().Element(CellHeader2).Text("Source");
                            h.Cell().Element(CellHeader2).AlignRight().Text("Amount (Rs.)");
                            h.Cell().Element(CellHeader2).AlignRight().Text("% Share");
                        });
                        DistributionPdfRow(t, "Owner's Equity (Capital + Earnings)", snap.TotalEquity, snap.EquityPct, "#059669");
                        DistributionPdfRow(t, "Accounts Payable (Suppliers)", snap.TotalPayable, snap.PayablePct, "#DC2626");
                        DistributionPdfRow(t, "Long-term Debt (Bank loans)", snap.TotalNonCurrentLiabilities, snap.LongTermPct, "#6B7280");
                        t.Cell().Element(TotalLabelCell).Text("TOTAL LIABILITIES + EQUITY").Bold().FontSize(12).FontColor("#1E3A8A");
                        t.Cell().Element(TotalValueCell).AlignRight().Text($"Rs. {totalLE:N0}").Bold().FontSize(12).FontColor("#1E3A8A");
                        t.Cell().Element(TotalValueCell).AlignRight().Text("100.0%").Bold().FontSize(12).FontColor("#1E3A8A");
                    });

                    var diff = snap.AssetsMinusEquityAndLiabilities;
                    string identity = Math.Abs(diff) < 1m
                        ? $"Balanced: Assets (Rs. {snap.TotalAssets:N0}) = Equity + Liabilities (Rs. {totalLE:N0}). Books reconcile."
                        : $"Out of balance by Rs. {Math.Abs(diff):N0}. Check opening capital, cash ledger, or receivables/payables.";
                    col.Item().PaddingTop(16).Border(0.5f).BorderColor("#1E3A8A").Background("#EFF6FF").Padding(10).Text(identity).FontSize(11).Italic();

                    var equityRatio = totalLE > 0 ? Math.Round(snap.TotalEquity / totalLE * 100m, 1) : 0m;
                    string insight = equityRatio >= 70
                        ? $"Strong equity position: {equityRatio:N1}% owner-funded. Low financial risk."
                        : equityRatio >= 40
                        ? $"Moderate: {equityRatio:N1}% equity. Some reliance on supplier credit."
                        : $"High debt exposure: Only {equityRatio:N1}% equity. Risky if sales slow down.";
                    col.Item().PaddingTop(10).Border(0.5f).BorderColor("#1E3A8A").Background("#F0F9FF").Padding(10).Text(insight).FontSize(11).Italic();
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("Generated: ").FontSize(8).FontColor("#6B7280");
                    t.Span($"{DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(8).FontColor("#6B7280");
                });
            });
        }).GeneratePdf(outputPath);
    }

    /// <summary>
    /// Profit &amp; Loss PDF: period Revenue - COGS = Gross Profit, - Expenses = Net Profit.
    /// Shows for the selected period (not all-time).
    /// </summary>
    public void GenerateProfitAndLoss(string outputPath, ALBARQ.Core.Models.BalanceSheetSnapshot snap)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontSize(11).FontFamily(Fonts.Calibri));

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("PROFIT & LOSS").FontSize(20).Bold().FontColor("#7C3AED");
                    col.Item().AlignCenter().PaddingTop(2).Text($"For the period: {snap.PeriodLabel}")
                        .FontSize(11).Italic();
                    col.Item().AlignCenter().Text(snap.BusinessName).FontSize(11).Bold();
                    col.Item().PaddingTop(4).LineHorizontal(1.2f).LineColor("#7C3AED");
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    var np = snap.PeriodNetProfit;
                    var npColor = np > 0 ? "#059669" : np < 0 ? "#DC2626" : "#6B7280";
                    col.Item().PaddingTop(4).Border(0.8f).BorderColor(npColor).Padding(10).Column(c =>
                    {
                        c.Item().Text($"NET PROFIT ({snap.PeriodLabel})").FontSize(9).FontColor("#6B7280").Bold();
                        c.Item().Text($"Rs. {np:N0}").FontSize(24).Bold().FontColor(npColor);
                        var margin = snap.PeriodRevenue > 0 ? Math.Round(np / snap.PeriodRevenue * 100m, 1) : 0m;
                        c.Item().PaddingTop(2).Text($"Net Margin: {margin:N1}%").FontSize(10).Italic().FontColor("#6B7280");
                    });

                    col.Item().PaddingTop(14).Text("Income Statement").Bold().FontSize(13).FontColor("#7C3AED");
                    col.Item().PaddingTop(8).Table(t =>
                    {
                        t.ColumnsDefinition(cd =>
                        {
                            cd.RelativeColumn(4);
                            cd.RelativeColumn(2);
                        });
                        PlSectionRow(t, "REVENUE", null, true, "#059669");
                        PlSectionRow(t, "Total Sales (Revenue)", snap.PeriodRevenue, false, "#000");
                        PlSectionRow(t, "DIRECT COSTS", null, true, "#DC2626");
                        PlSectionRow(t, "Less: Cost of Goods Sold (COGS)", -snap.PeriodCOGS, false, "#000");
                        t.Cell().Element(SubLabelCell).Text("Gross Profit").Bold().FontSize(12);
                        t.Cell().Element(SubValueCell).AlignRight().Text($"Rs. {snap.PeriodGrossProfit:N0}").Bold().FontSize(12);
                        PlSectionRow(t, "OPERATING EXPENSES", null, true, "#DC2626");
                        PlSectionRow(t, "Less: Operating Expenses (rent, utilities, salaries...)", -snap.PeriodExpenses, false, "#000");
                        t.Cell().Element(TotalLabelCell).Text("NET PROFIT").Bold().FontSize(14).FontColor("#7C3AED");
                        t.Cell().Element(TotalValueCell).AlignRight().Text($"Rs. {np:N0}").Bold().FontSize(14).FontColor("#7C3AED");
                    });

                    col.Item().PaddingTop(16).Text("Cash Flow Snapshot").Bold().FontSize(13).FontColor("#7C3AED");
                    col.Item().PaddingTop(8).Border(0.5f).BorderColor("#7C3AED").Background("#FAF5FF").Padding(10).Column(c =>
                    {
                        c.Item().Text($"Money In (Period):  Rs. {snap.PeriodMoneyIn:N0}").FontSize(11);
                        c.Item().PaddingTop(2).Text($"Money Out (Period):  Rs. {snap.PeriodMoneyOut:N0}").FontSize(11);
                        c.Item().PaddingTop(2).Text($"Net Cash Flow:  Rs. {snap.PeriodNetCashFlow:N0}").FontSize(11).Bold();
                    });
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("Generated: ").FontSize(8).FontColor("#6B7280");
                    t.Span($"{DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(8).FontColor("#6B7280");
                });
            });
        }).GeneratePdf(outputPath);
    }

    // ===== Local helpers for Phase AW+ reports =====

    private static void DistributionPdfRow(QuestPDF.Fluent.TableDescriptor t, string label, decimal amount, decimal pct, string color)
    {
        t.Cell().Element(RowLabelCell).Text(label).FontSize(11);
        t.Cell().Element(RowValueCell).AlignRight().Text(amount > 0 ? $"Rs. {amount:N0}" : "\u2014").FontSize(11).SemiBold();
        t.Cell().Element(RowValueCell).AlignRight().Text($"{pct:N1}%").FontSize(11).SemiBold().FontColor(color);
    }

    private static void PlSectionRow(QuestPDF.Fluent.TableDescriptor t, string label, decimal? amount, bool isHeader, string color)
    {
        if (isHeader)
        {
            t.Cell().Element(SectionHeaderCell).Text(label).Bold().FontSize(11).FontColor(color);
            t.Cell().Element(SectionHeaderCell).Text("");
        }
        else
        {
            t.Cell().Element(RowLabelCell).Text(label).FontSize(11);
            t.Cell().Element(RowValueCell).AlignRight().Text($"Rs. {amount ?? 0:N0}").FontSize(11);
        }
    }

    private static IContainer CellHeader(IContainer c) => c.Background("#ECFDF5").Padding(6);
    private static IContainer CellHeader2(IContainer c) => c.Background("#EFF6FF").Padding(6);
    private static IContainer RowLabelCell(IContainer c) => c.BorderBottom(0.5f).BorderColor("#E5E7EB").Padding(6);
    private static IContainer RowValueCell(IContainer c) => c.BorderBottom(0.5f).BorderColor("#E5E7EB").Padding(6);
    private static IContainer SectionHeaderCell(IContainer c) => c.Background("#F3F4F6").Padding(6);
    private static IContainer SubLabelCell(IContainer c) => c.BorderTop(0.8f).BorderColor("#000").Padding(6);
    private static IContainer SubValueCell(IContainer c) => c.BorderTop(0.8f).BorderColor("#000").Padding(6);
    private static IContainer TotalLabelCell(IContainer c) => c.BorderTop(1.2f).BorderColor("#000").Padding(6);
    private static IContainer TotalValueCell(IContainer c) => c.BorderTop(1.2f).BorderColor("#000").Padding(6);

}






