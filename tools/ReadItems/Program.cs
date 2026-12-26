using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SQLitePCL;

class Program
{
    static void Main()
    {
        var sourceDb = @"C:\Users\9.CO\AppData\Local\ALBARQ\albarq.db";
        var saltFile = @"C:\Users\9.CO\AppData\Local\ALBARQ\.db-salt";
        if (!File.Exists(sourceDb)) { Console.WriteLine("No DB"); return; }
        var testDb = Path.Combine(Path.GetTempPath(), $"albarq_dbg_{Guid.NewGuid():N}.db");
        File.Copy(sourceDb, testDb, true);
        try
        {
            // Replicate DeriveDbPassphrase from App.xaml.cs:789
            var saltBytes = File.Exists(saltFile) ? File.ReadAllBytes(saltFile) : null;
            if (saltBytes == null) { Console.WriteLine("No salt file"); return; }
            var machine = Environment.MachineName;
            var user = Environment.UserName;
            var materialBytes = System.Text.Encoding.UTF8.GetBytes($"ALBARQ-DB-v1|{machine}|{user}");
            var keyBytes = Rfc2898DeriveBytes.Pbkdf2(materialBytes, saltBytes, 100000, HashAlgorithmName.SHA256, 32);
            var passphrase = "x'" + Convert.ToHexString(keyBytes).ToLowerInvariant() + "'";
            Console.WriteLine($"Machine: {machine}, User: {user}, Salt: {saltBytes.Length} bytes");

            Batteries_V2.Init();
            var connStr = $"Data Source={testDb};Password=\"{passphrase}\";";
            using var conn = new SqliteConnection(connStr);
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA foreign_keys = ON;";
                cmd.ExecuteNonQuery();
            }

            Dump(conn, "business_units", "ORDER BY id");
            Dump(conn, "customers", "WHERE name LIKE '%Bilal%'");
            Dump(conn, "customer_khata_items", "ORDER BY id");
            Dump(conn, "customer_payments", "ORDER BY id");
            Dump(conn, "sales", "WHERE customer_id IN (SELECT id FROM customers WHERE name LIKE '%Bilal%')");
            Dump(conn, "bad_debts", "WHERE customer_id IN (SELECT id FROM customers WHERE name LIKE '%Bilal%')");

            // Run the actual GetWithBalance query for the Bilal customer
            Console.WriteLine("\n=== GetWithBalance-style query for Bilal ===");
            var bilalId = GetBilalId(conn);
            if (bilalId > 0)
            {
                var activeBu = 1; // Ceramics
                var sql = $@"
                    SELECT
                        COALESCE((SELECT SUM(line_total) FROM customer_khata_items WHERE customer_id = {bilalId} AND business_unit_id = {activeBu}), 0) AS KhataSum,
                        COALESCE((SELECT SUM(quantity) FROM customer_khata_items WHERE customer_id = {bilalId} AND business_unit_id = {activeBu}), 0) AS KhataQty,
                        COALESCE((SELECT SUM(amount) FROM customer_payments WHERE customer_id = {bilalId} AND business_unit_id = {activeBu}), 0) AS PaymentSum,
                        COALESCE((SELECT COUNT(*) FROM customer_khata_items WHERE customer_id = {bilalId}), 0) AS KhataCountAllBu,
                        COALESCE((SELECT COUNT(*) FROM customer_khata_items WHERE customer_id = {bilalId} AND business_unit_id = {activeBu}), 0) AS KhataCountBu1,
                        (SELECT business_unit_id FROM customer_khata_items WHERE customer_id = {bilalId} ORDER BY id DESC LIMIT 1) AS LatestItemBu";
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    Console.WriteLine($"  KhataSum(line_total) = {rd["KhataSum"]}");
                    Console.WriteLine($"  KhataQty            = {rd["KhataQty"]}");
                    Console.WriteLine($"  PaymentSum          = {rd["PaymentSum"]}");
                    Console.WriteLine($"  KhataCountAllBu     = {rd["KhataCountAllBu"]}");
                    Console.WriteLine($"  KhataCountBu1       = {rd["KhataCountBu1"]}");
                    Console.WriteLine($"  LatestItemBu        = {rd["LatestItemBu"]}");
                }
            }
        }
        finally { try { File.Delete(testDb); } catch { } }
    }

    static int GetBilalId(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM customers WHERE name LIKE '%Bilal%' LIMIT 1";
        var v = cmd.ExecuteScalar();
        return v != null && v != DBNull.Value ? Convert.ToInt32(v) : 0;
    }

    static void Dump(SqliteConnection conn, string table, string where)
    {
        Console.WriteLine($"\n=== {table} {where} ===");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM {table} {where}";
        using var rd = cmd.ExecuteReader();
        int n = 0;
        var cols = new System.Collections.Generic.List<string>();
        for (int i = 0; i < rd.FieldCount; i++) cols.Add(rd.GetName(i));
        Console.WriteLine("Columns: " + string.Join(", ", cols));
        while (rd.Read())
        {
            n++;
            var vals = new System.Collections.Generic.List<string>();
            for (int i = 0; i < rd.FieldCount; i++)
            {
                var v = rd[i];
                vals.Add(v == null || v == DBNull.Value ? "NULL" : v.ToString() ?? "NULL");
            }
            Console.WriteLine($"  {n}: {string.Join(" | ", vals)}");
        }
        if (n == 0) Console.WriteLine("  (empty)");
    }
}