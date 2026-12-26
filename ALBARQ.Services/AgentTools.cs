using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ALBARQ.Core.Enums;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using ALBARQ.Data;
using ALBARQ.Services.Khata;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ALBARQ.Services;

/// <summary>
/// Single tool — Groq-compatible JSON schema + a C# handler. The AgentService
/// translates this into the function-calling protocol and invokes the handler
/// when the LLM picks the tool.
/// </summary>
public class AgentTool
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public JsonObject Parameters { get; init; } = new();   // JSON Schema for the params
    /// <summary>True for write/mutate tools — they go back to the user as
    /// AgentAction and only execute on Confirm. False for read tools that
    /// execute immediately and feed their result back to the LLM.</summary>
    public bool RequiresConfirmation { get; init; }
    public Func<JsonObject, IServiceProvider, AgentToolResult> Handler { get; init; } = null!;
}

public class AgentToolResult
{
    public bool Success { get; set; } = true;
    public string Summary { get; set; } = "";       // short text for the LLM
    public object? Data { get; set; }              // structured payload (kept for re-display)
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Registry of every tool the agent can call. Lives in one file so adding /
/// removing / auditing a tool is a one-place change. Handlers always return
/// AgentToolResult — they NEVER throw. Errors become a Success=false result
/// with a human-readable error message; the agent's loop catches both.
/// </summary>
public static class AgentTools
{
    public static IReadOnlyList<AgentTool> All { get; }

    static AgentTools()
    {
        All = new List<AgentTool>
        {
            // ============ READ TOOLS (auto-execute) ============
            QueryDashboard(),
            QuerySales(),
            QueryPurchases(),
            QueryExpenses(),
            QueryStock(),
            QueryCustomers(),
            QuerySuppliers(),
            QueryKhata(),
            GetHelp(),
            SetReminder(),

            // ============ WRITE TOOLS (require user confirm) ============
            CreateSale(),
            CreatePurchase(),
            CreateExpense(),
            RecordCustomerPayment(),
            RecordSupplierPayment(),
            AddStockAdjustment(),
            AddCustomer(),
            AddSupplier(),
            AddItem(),
            VoidSale(),

            // ============ DELETE TOOLS (soft-delete, require confirm) ============
            DeleteCustomer(),
            DeleteSupplier(),
            DeleteItem(),
            DeletePurchase(),
            DeleteExpense(),
        };
    }

    // =================== READ TOOLS ===================

    private static AgentTool QueryDashboard() => new()
    {
        Name = "query_dashboard",
        Description = "Get today's summary: total sales, expenses, profit, khata receivable, low-stock count, top customers.",
        Parameters = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
        Handler = (p, sp) =>
        {
            try
            {
                var dash = sp.GetRequiredService<IDashboardRepository>();
                var s = dash.GetTodaySummary();
                var low = sp.GetRequiredService<IItemRepository>().GetLowStock().Take(10).ToList();
                var top = dash.GetTopCustomers(3).ToList();
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"Today: sales Rs.{s.TodaySales:N0}, expenses Rs.{s.TodayExpenses:N0}, profit Rs.{s.TodayProfit:N0}. " +
                              $"Khata receivable Rs.{s.TotalKhataReceivable:N0}. " +
                              $"{low.Count} low-stock items. Top 3 customers by balance: " +
                              string.Join(", ", top.Select(c => $"{c.CustomerName} (Rs.{c.Balance:N0})")) + ".",
                    Data = new { s, low, top }
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool QuerySales() => new()
    {
        Name = "query_sales",
        Description = "Get sales for a date range. Optional filters: customer name (partial match), minimum total, maximum total.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["from"] = ("string", "ISO date (yyyy-MM-dd). Defaults to 30 days ago.", null),
            ["to"] = ("string", "ISO date (yyyy-MM-dd). Defaults to today.", null),
            ["customer_name"] = ("string", "Partial customer name to filter by.", null),
            ["min_total"] = ("number", "Minimum sale total (Rs).", null),
            ["max_total"] = ("number", "Maximum sale total (Rs).", null),
            ["limit"] = ("integer", "Max rows to return (default 20, max 100).", null),
        }, new[] { "from", "to" }),
        Handler = (p, sp) =>
        {
            try
            {
                var db = sp.GetRequiredService<DbContext>();
                var where = new List<string> { "date(sale_date) BETWEEN @from AND @to", "status_id = 1" };
                var par = new DynamicParameters();
                par.Add("from", p["from"]?.ToString() ?? DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd"));
                par.Add("to", p["to"]?.ToString() ?? DateTime.UtcNow.ToString("yyyy-MM-dd"));
                if (p["customer_name"] != null) { where.Add("customer_name LIKE @cn"); par.Add("cn", "%" + p["customer_name"] + "%"); }
                if (p["min_total"] != null) { where.Add("total >= @min"); par.Add("min", p["min_total"]!.GetValue<decimal>()); }
                if (p["max_total"] != null) { where.Add("total <= @max"); par.Add("max", p["max_total"]!.GetValue<decimal>()); }
                var lim = Math.Min(100, p["limit"]?.GetValue<int>() ?? 20);
                par.Add("lim", lim);
                using var conn = db.OpenConnection();
                var rows = conn.Query($@"SELECT bill_number AS BillNumber, sale_date AS Date, customer_name AS Customer,
                                            total AS Total, balance_due AS Due
                                       FROM sales WHERE {string.Join(" AND ", where)}
                                       ORDER BY sale_date DESC LIMIT @lim", par).ToList();
                var totalAmt = rows.Sum(r => (decimal)r.Total);
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"{rows.Count} sales between {par.Get<dynamic>("from")} and {par.Get<dynamic>("to")}, total Rs.{totalAmt:N0}. " +
                              FormatRowsForLlm(rows.Take(5)),
                    Data = rows
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool QueryPurchases() => new()
    {
        Name = "query_purchases",
        Description = "Get purchases for a date range. Optional filters: supplier name, min/max total.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["from"] = ("string", "ISO date (yyyy-MM-dd). Defaults to 30 days ago.", null),
            ["to"] = ("string", "ISO date (yyyy-MM-dd). Defaults to today.", null),
            ["supplier_name"] = ("string", "Partial supplier name.", null),
            ["limit"] = ("integer", "Max rows (default 20, max 100).", null),
        }, new[] { "from", "to" }),
        Handler = (p, sp) =>
        {
            try
            {
                var db = sp.GetRequiredService<DbContext>();
                var where = new List<string> { "date(purchase_date) BETWEEN @from AND @to", "status_id = 1" };
                var par = new DynamicParameters();
                par.Add("from", p["from"]?.ToString() ?? DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd"));
                par.Add("to", p["to"]?.ToString() ?? DateTime.UtcNow.ToString("yyyy-MM-dd"));
                if (p["supplier_name"] != null) { where.Add("supplier_name LIKE @sn"); par.Add("sn", "%" + p["supplier_name"] + "%"); }
                var lim = Math.Min(100, p["limit"]?.GetValue<int>() ?? 20);
                par.Add("lim", lim);
                using var conn = db.OpenConnection();
                var rows = conn.Query($@"SELECT bill_number AS BillNumber, purchase_date AS Date, supplier_name AS Supplier,
                                            grand_total AS Total
                                       FROM purchases WHERE {string.Join(" AND ", where)}
                                       ORDER BY purchase_date DESC LIMIT @lim", par).ToList();
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"{rows.Count} purchases, total Rs.{rows.Sum(r => (decimal)r.Total):N0}. " + FormatRowsForLlm(rows.Take(5)),
                    Data = rows
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool QueryExpenses() => new()
    {
        Name = "query_expenses",
        Description = "Get expenses for a date range. Optional filters: category (1-7 + 99 for Other), description contains.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["from"] = ("string", "ISO date (yyyy-MM-dd).", null),
            ["to"] = ("string", "ISO date (yyyy-MM-dd).", null),
            ["category_id"] = ("integer", "1=Mazdoori 2=Parali 3=Transport 4=Damaged 5=Rent 6=Utilities 7=Salaries 99=Other", null),
            ["limit"] = ("integer", "Max rows (default 30).", null),
        }, new[] { "from", "to" }),
        Handler = (p, sp) =>
        {
            try
            {
                var db = sp.GetRequiredService<DbContext>();
                var where = new List<string> { "date(expense_date) BETWEEN @from AND @to", "is_deleted = 0" };
                var par = new DynamicParameters();
                par.Add("from", p["from"]?.ToString() ?? DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd"));
                par.Add("to", p["to"]?.ToString() ?? DateTime.UtcNow.ToString("yyyy-MM-dd"));
                if (p["category_id"] != null) { where.Add("category_id = @c"); par.Add("c", p["category_id"]!.GetValue<int>()); }
                var lim = Math.Min(100, p["limit"]?.GetValue<int>() ?? 30);
                par.Add("lim", lim);
                using var conn = db.OpenConnection();
                var rows = conn.Query($@"SELECT voucher_number AS Voucher, expense_date AS Date, description AS Description,
                                            amount AS Amount, category_id AS CategoryId
                                       FROM expenses WHERE {string.Join(" AND ", where)}
                                       ORDER BY expense_date DESC LIMIT @lim", par).ToList();
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"{rows.Count} expenses, total Rs.{rows.Sum(r => (decimal)r.Amount):N0}. " + FormatRowsForLlm(rows.Take(5)),
                    Data = rows
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool QueryStock() => new()
    {
        Name = "query_stock",
        Description = "Get stock levels. Search by name/SKU/colour, or list low-stock items.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["search"] = ("string", "Item name / SKU / color partial match.", null),
            ["low_stock_only"] = ("boolean", "If true, only items below reorder level.", null),
            ["limit"] = ("integer", "Max rows (default 20).", null),
        }, Array.Empty<string>()),
        Handler = (p, sp) =>
        {
            try
            {
                var repo = sp.GetRequiredService<IItemRepository>();
                var items = p["low_stock_only"]?.GetValue<bool>() == true
                    ? repo.GetLowStock().ToList()
                    : repo.GetAll().ToList();
                var search = p["search"]?.ToString();
                if (!string.IsNullOrWhiteSpace(search))
                    items = items.Where(i =>
                        (i.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (i.SKU?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (i.Color?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
                var lim = Math.Min(100, p["limit"]?.GetValue<int>() ?? 20);
                var top = items.Take(lim).Select(i => new
                {
                    i.SKU, i.Name, i.Color, StockA = i.StockQtyA, StockB = i.StockQtyB,
                    CostA = i.WeightedCostA, RateA = i.SaleRateA, i.ReorderLevel
                }).ToList();
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"{items.Count} items" + (p["low_stock_only"]?.GetValue<bool>() == true ? " below reorder" : "") + ". " + FormatRowsForLlm(top),
                    Data = top
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool QueryCustomers() => new()
    {
        Name = "query_customers",
        Description = "List customers with their outstanding balances. Optional search by name or phone.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["search"] = ("string", "Name or phone partial match.", null),
            ["limit"] = ("integer", "Max rows (default 30).", null),
        }, Array.Empty<string>()),
        Handler = (p, sp) =>
        {
            try
            {
                var repo = sp.GetRequiredService<ICustomerRepository>();
                var customers = repo.GetWithBalances().ToList();
                var search = p["search"]?.ToString();
                if (!string.IsNullOrWhiteSpace(search))
                    customers = customers.Where(c =>
                        (c.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (c.Phone?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
                var lim = Math.Min(100, p["limit"]?.GetValue<int>() ?? 30);
                var top = customers.Take(lim).Select(c => new
                {
                    c.Id, c.Name, c.Phone, Balance = c.CurrentBalance, Cycle = c.PaymentCycleId
                }).ToList();
                var total = customers.Sum(c => c.CurrentBalance);
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"{customers.Count} customers, total outstanding Rs.{total:N0}. " + FormatRowsForLlm(top),
                    Data = top
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool QuerySuppliers() => new()
    {
        Name = "query_suppliers",
        Description = "List suppliers with their outstanding payables.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["search"] = ("string", "Name or phone partial match.", null),
            ["limit"] = ("integer", "Max rows (default 30).", null),
        }, Array.Empty<string>()),
        Handler = (p, sp) =>
        {
            try
            {
                var repo = sp.GetRequiredService<ISupplierRepository>();
                var sups = repo.GetWithBalances().ToList();
                var search = p["search"]?.ToString();
                if (!string.IsNullOrWhiteSpace(search))
                    sups = sups.Where(c =>
                        (c.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (c.Phone?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
                var lim = Math.Min(100, p["limit"]?.GetValue<int>() ?? 30);
                var top = sups.Take(lim).Select(s => new
                {
                    s.Id, s.Name, s.Phone, Balance = s.CurrentBalance
                }).ToList();
                var total = sups.Sum(s => s.CurrentBalance);
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"{sups.Count} suppliers, total payable Rs.{total:N0}. " + FormatRowsForLlm(top),
                    Data = top
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool QueryKhata() => new()
    {
        Name = "query_khata",
        Description = "Get a specific customer's khata: current balance, recent payments, and last payment date.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["customer_id"] = ("integer", "Customer ID (use query_customers first if unknown).", null),
            ["customer_name"] = ("string", "Customer name (partial match used as fallback).", null),
        }, Array.Empty<string>()),
        Handler = (p, sp) =>
        {
            try
            {
                var cust = sp.GetRequiredService<ICustomerRepository>();
                int? cid = p["customer_id"]?.GetValue<int>();
                if (cid == null && p["customer_name"] != null)
                {
                    var match = cust.GetWithBalances().FirstOrDefault(c =>
                        c.Name?.Contains(p["customer_name"]!.ToString() ?? "", StringComparison.OrdinalIgnoreCase) ?? false);
                    cid = match?.Id;
                }
                if (cid == null) return new AgentToolResult { Success = false, ErrorMessage = "Customer not found. Try query_customers first." };
                var detail = cust.GetWithBalance(cid.Value);
                if (detail == null) return new AgentToolResult { Success = false, ErrorMessage = "Customer not found." };
                var ledger = cust.GetLedger(cid.Value, DateTime.UtcNow.AddMonths(-3), DateTime.UtcNow).ToList();
                return new AgentToolResult
                {
                    Success = true,
                    Summary = $"{detail.Name}: balance Rs.{detail.CurrentBalance:N0}, phone {detail.Phone ?? "-"}, " +
                              $"cycle {detail.PaymentCycleId}. Last 90-day ledger has {ledger.Count} entries.",
                    Data = new { detail, ledger }
                };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    private static AgentTool GetHelp() => new()
    {
        Name = "get_help",
        Description = "List what the agent can do. Use this when the user asks 'what can you do' or seems lost.",
        Parameters = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
        Handler = (p, sp) => new AgentToolResult
        {
            Success = true,
            Summary = "I can add sales, purchases, expenses, customer payments, supplier payments, and stock adjustments " +
                      "in one line. I can read the dashboard, sales, purchases, expenses, stock, customers, suppliers, and khata. " +
                      "I can read invoice images (paste/drop a photo). I remember what you tell me across sessions. " +
                      "Try: 'today's sales', 'stock under reorder', 'add sale: 15 basins to Aslam at 850 each', " +
                      "'Aslam paid 5000', 'show me Aslam's khata'."
        }
    };

    private static AgentTool SetReminder() => new()
    {
        Name = "set_reminder",
        Description = "Save a fact the user wants the agent to remember across sessions. " +
                      "Use when the user says 'remember that...', 'from now on...', 'note that...', etc.",
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["key"] = ("string", "Short key, e.g. 'main_supplier'.", null),
            ["value"] = ("string", "The fact to remember.", null),
        }, new[] { "key", "value" }),
        Handler = (p, sp) =>
        {
            try
            {
                var key = p["key"]?.ToString() ?? "";
                var value = p["value"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
                    return new AgentToolResult { Success = false, ErrorMessage = "key and value are required" };
                var settings = sp.GetRequiredService<ISettingsRepository>();
                settings.Set("ai_memory." + key, value);
                return new AgentToolResult { Success = true, Summary = $"Remembered: {key} = {value}" };
            }
            catch (Exception ex) { return Fail(ex); }
        }
    };

    // =================== WRITE TOOLS (return as AgentAction) ===================

    private static AgentTool CreateSale() => new()
    {
        Name = "create_sale",
        Description = "Propose a new sale. Requires customer name and at least one line item. " +
                      "Use when the user says 'add sale', 'sold X to Y', 'X bought Y', etc.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["customer_name"] = ("string", "Customer name. Will fuzzy-match existing customers.", null),
            ["items"] = ("array", "Line items. Each has: item_name, quantity, rate, grade ('A' or 'B').", null),
            ["notes"] = ("string", "Optional notes for the sale.", null),
            ["discount"] = ("number", "Optional discount in Rs.", null),
        }, new[] { "customer_name", "items" }),
        Handler = NoOpHandler()  // write tools don't execute via handler — UI confirms then AgentService.ExecuteActionAsync runs
    };

    private static AgentTool CreatePurchase() => new()
    {
        Name = "create_purchase",
        Description = "Propose a new purchase (khareedari). Requires supplier name + at least one line item.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["supplier_name"] = ("string", "Supplier name. Will fuzzy-match existing suppliers.", null),
            ["items"] = ("array", "Line items. Each has: item_name, quantity, purchase_rate, grade ('A' or 'B').", null),
            ["expenses"] = ("array", "Optional per-purchase expenses: each has category_id (1-7,99), amount, description.", null),
            ["bill_number"] = ("string", "Optional supplier bill number (printed on the bill).", null),
            ["notes"] = ("string", "Optional notes.", null),
        }, new[] { "supplier_name", "items" }),
        Handler = NoOpHandler()
    };

    private static AgentTool CreateExpense() => new()
    {
        Name = "create_expense",
        Description = "Propose a new expense. Requires amount + description. Category auto-detected or specified.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["description"] = ("string", "What the expense was for.", null),
            ["amount"] = ("number", "Amount in Rs.", null),
            ["category_id"] = ("integer", "1=Mazdoori 2=Parali 3=Transport 4=Damaged 5=Rent 6=Utilities 7=Salaries 99=Other. Omit to auto-detect.", null),
            ["notes"] = ("string", "Optional notes.", null),
        }, new[] { "description", "amount" }),
        Handler = NoOpHandler()
    };

    private static AgentTool RecordCustomerPayment() => new()
    {
        Name = "record_customer_payment",
        Description = "Record a payment received from a customer. Reduces their khata balance.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["customer_name"] = ("string", "Customer name.", null),
            ["amount"] = ("number", "Amount received in Rs.", null),
            ["method"] = ("string", "'Cash' or 'Bank' or 'Cheque' (default Cash).", null),
            ["cheque_number"] = ("string", "Required if method=Cheque.", null),
            ["notes"] = ("string", "Optional notes.", null),
        }, new[] { "customer_name", "amount" }),
        Handler = NoOpHandler()
    };

    private static AgentTool RecordSupplierPayment() => new()
    {
        Name = "record_supplier_payment",
        Description = "Record a payment made to a supplier. Reduces their payable balance.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["supplier_name"] = ("string", "Supplier name.", null),
            ["amount"] = ("number", "Amount paid in Rs.", null),
            ["method"] = ("string", "'Cash' or 'Bank' or 'Cheque' (default Cash).", null),
            ["notes"] = ("string", "Optional notes.", null),
        }, new[] { "supplier_name", "amount" }),
        Handler = NoOpHandler()
    };

    private static AgentTool AddStockAdjustment() => new()
    {
        Name = "add_stock_adjustment",
        Description = "Manually adjust stock for an item (e.g. counted 5 damaged basins, recount found 3 missing).",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["item_name"] = ("string", "Item name or SKU.", null),
            ["grade"] = ("string", "'A' or 'B' (default A).", null),
            ["delta"] = ("number", "Change in qty (positive to add, negative to remove).", null),
            ["reason"] = ("string", "Why the adjustment.", null),
        }, new[] { "item_name", "delta", "reason" }),
        Handler = NoOpHandler()
    };

    private static AgentTool AddCustomer() => new()
    {
        Name = "add_customer",
        Description = "Add a new customer to the khata.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["name"] = ("string", "Customer name.", null),
            ["phone"] = ("string", "Phone number.", null),
            ["address"] = ("string", "Address.", null),
            ["opening_balance"] = ("number", "Opening receivable (default 0).", null),
        }, new[] { "name" }),
        Handler = NoOpHandler()
    };

    private static AgentTool AddSupplier() => new()
    {
        Name = "add_supplier",
        Description = "Add a new supplier.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["name"] = ("string", "Supplier name.", null),
            ["phone"] = ("string", "Phone number.", null),
            ["address"] = ("string", "Address.", null),
            ["opening_balance"] = ("number", "Opening payable (default 0).", null),
        }, new[] { "name" }),
        Handler = NoOpHandler()
    };

    private static AgentTool AddItem() => new()
    {
        Name = "add_item",
        Description = "Add a new item to the inventory.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["name"] = ("string", "Item name.", null),
            ["sku"] = ("string", "SKU code.", null),
            ["color"] = ("string", "Color / variant.", null),
            ["unit"] = ("string", "Unit of measure (default 'sqft').", null),
            ["category_id"] = ("integer", "1=Ceramics 2=Sanitary 3=Other. Default 1.", null),
            ["sale_rate_a"] = ("number", "A-grade sale rate (Rs).", null),
            ["opening_qty_a"] = ("number", "Opening A-grade stock qty (default 0).", null),
            ["opening_cost_a"] = ("number", "Opening A-grade cost (Rs, default 0).", null),
            ["reorder_level"] = ("number", "Reorder threshold (default 50).", null),
        }, new[] { "name", "sku" }),
        Handler = NoOpHandler()
    };

    private static AgentTool VoidSale() => new()
    {
        Name = "void_sale",
        Description = "Void an existing sale. Reverses the khata impact and dumps to trash.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["bill_number"] = ("string", "Sale bill number to void (e.g. 'S-000123').", null),
            ["reason"] = ("string", "Why the sale is being voided.", null),
        }, new[] { "bill_number", "reason" }),
        Handler = NoOpHandler()
    };

    // =================== HELPERS ===================

    private static Func<JsonObject, IServiceProvider, AgentToolResult> NoOpHandler() =>
        (p, sp) => new AgentToolResult
        {
            Success = true,
            Summary = "This tool is write-only — handled by the user's confirmation flow."
        };

    private static AgentToolResult Fail(Exception ex) => new()
    {
        Success = false,
        ErrorMessage = $"{ex.GetType().Name}: {ex.Message}",
        Summary = $"ERROR: {ex.GetType().Name}: {ex.Message}"
    };

    private static string FormatRowsForLlm(IEnumerable<object> rows)
    {
        if (!rows.Any()) return "No matching rows.";
        return string.Join(" | ", rows.Select(r =>
        {
            var dict = (IDictionary<string, object?>)r;
            return string.Join(", ", dict.Take(6).Select(kv => $"{kv.Key}={kv.Value}"));
        }));
    }

    /// <summary>Build a JSON-Schema object for the tool parameters block.</summary>
    private static JsonObject JsonSchema(Dictionary<string, (string type, string desc, string? def)> props, string[] required)
    {
        var properties = new JsonObject();
        foreach (var (k, (type, desc, def)) in props)
        {
            var prop = new JsonObject
            {
                ["type"] = type,
                ["description"] = desc
            };
            if (def != null) prop["default"] = def;
            properties[k] = prop;
        }
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.Select(r => JsonValue.Create(r)).ToArray())
        };
    }

    // =================== DELETE TOOLS ===================

    private static AgentTool DeleteCustomer() => new()
    {
        Name = "delete_customer",
        Description = "Soft-delete a customer (sets is_inactive=1). Use query_customers first to find the ID. " +
                      "Sale and payment history is preserved.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["customer_id"] = ("integer", "Customer ID.", null),
            ["customer_name"] = ("string", "Customer name (partial match fallback).", null),
            ["reason"] = ("string", "Why this customer is being deleted.", null),
        }, new[] { "reason" }),
        Handler = NoOpHandler()
    };

    private static AgentTool DeleteSupplier() => new()
    {
        Name = "delete_supplier",
        Description = "Soft-delete a supplier (sets is_inactive=1). Purchase history is preserved.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["supplier_id"] = ("integer", "Supplier ID.", null),
            ["supplier_name"] = ("string", "Supplier name (partial match fallback).", null),
            ["reason"] = ("string", "Why this supplier is being deleted.", null),
        }, new[] { "reason" }),
        Handler = NoOpHandler()
    };

    private static AgentTool DeleteItem() => new()
    {
        Name = "delete_item",
        Description = "Soft-delete an item (sets is_active=0). Stock history is preserved.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["item_id"] = ("integer", "Item ID.", null),
            ["item_name"] = ("string", "Item name or SKU (partial match fallback).", null),
            ["reason"] = ("string", "Why this item is being deleted.", null),
        }, new[] { "reason" }),
        Handler = NoOpHandler()
    };

    private static AgentTool DeletePurchase() => new()
    {
        Name = "delete_purchase",
        Description = "Soft-void a purchase (sets status_id=2). Inventory changes are reversed.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["bill_number"] = ("string", "Purchase bill number (e.g. 'P-000123').", null),
            ["reason"] = ("string", "Why this purchase is being deleted.", null),
        }, new[] { "bill_number", "reason" }),
        Handler = NoOpHandler()
    };

    private static AgentTool DeleteExpense() => new()
    {
        Name = "delete_expense",
        Description = "Soft-delete an expense (sets is_deleted=1). Goes to the trash folder as JSON.",
        RequiresConfirmation = true,
        Parameters = JsonSchema(new Dictionary<string, (string, string, string?)>
        {
            ["voucher_number"] = ("string", "Expense voucher number (e.g. 'E-000123').", null),
            ["reason"] = ("string", "Why this expense is being deleted.", null),
        }, new[] { "voucher_number", "reason" }),
        Handler = NoOpHandler()
    };
}
