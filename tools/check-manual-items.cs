using System;
using System.IO;
using System.Linq;
using ALBARQ.Data;
using Dapper;

class Program
{
    static void Main()
    {
        var sourceDb = @"C:\Users\9.CO\AppData\Local\ALBARQ\albarq.db";
        if (!File.Exists(sourceDb)) { Console.WriteLine("No DB"); return; }
        var testDb = Path.Combine(Path.GetTempPath(), $"albarq_dbg_{Guid.NewGuid():N}.db");
        File.Copy(sourceDb, testDb, true);
        try
        {
            var db = new DbContext(testDb, "ALBARQ-DB-v1");
            using (var c = db.OpenConnection())
            {
                Console.WriteLine("=== customer_khata_items (manual items) ===");
                var items = c.Query<dynamic>("SELECT * FROM customer_khata_items ORDER BY id").ToList();
                Console.WriteLine($"Total: {items.Count}");
                foreach (var i in items)
                {
                    Console.WriteLine($"  id={i.id}, cust={i.customer_id}, biz={i.business_unit_id}, name='{i.item_name}', qty={i.quantity}, rate={i.rate}, total={i.line_total}, date={i.entry_date}, created={i.created_at}");
                }
                Console.WriteLine("");
                Console.WriteLine("=== customers ===");
                var customers = c.Query<dynamic>("SELECT id, name, business_unit_id, current_balance FROM customers").ToList();
                foreach (var cu in customers)
                {
                    Console.WriteLine($"  id={cu.id}, name='{cu.name}', biz={cu.business_unit_id}, balance={cu.current_balance}");
                }
                Console.WriteLine("");
                Console.WriteLine("=== customer_payments ===");
                var pays = c.Query<dynamic>("SELECT id, customer_id, amount, payment_date FROM customer_payments").ToList();
                foreach (var p in pays)
                {
                    Console.WriteLine($"  id={p.id}, cust={p.customer_id}, amount={p.amount}, date={p.payment_date}");
                }
            }
        }
        finally { try { File.Delete(testDb); } catch { } }
    }
}
