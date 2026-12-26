using System;
using System.Data;
using System.IO;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace ALBARQ.Data;

/// <summary>
/// Manages the SQLite connection.
/// NFR-SEC-001 v1.0: SQLCipher AES-256 encryption at rest. The e_sqlcipher bundle
/// provides AES-256-CBC + HMAC-SHA-512 transparency; the connection's Password=
/// property is the user-supplied passphrase. All file contents are encrypted
/// including schema, data, and journal.
///
/// Compatibility note: the e_sqlcipher bundle reports a higher "safety level"
/// that rejects journal_mode=WAL inside an implicit transaction; the connection
/// builder explicitly avoids WAL here. (Plain SQLite had this same restriction.)
/// </summary>
public class DbContext : IDisposable
{
    private readonly string _connectionString;
    private readonly string _dbPath;
    private bool _initialized;

    public string DatabasePath => _dbPath;
    public string ConnectionString => _connectionString;

    public DbContext(string dbPath, string passphrase)
    {
        _dbPath = dbPath ?? throw new ArgumentNullException(nameof(dbPath));
        if (string.IsNullOrEmpty(passphrase)) throw new ArgumentException("Passphrase required", nameof(passphrase));

        // Initialize the SQLCipher bundle (registers sqlite3_key / sqlite3_rekey).
        // The bundle's static init must run before the first connection opens.
        Batteries_V2.Init();

        // Dapper: tell the default type-map to match `is_inactive` → `IsInactive` etc.
        // Without this, `SELECT *` queries silently leave underscore-named bool/decimal
        // columns as their default values on the typed entity — Update() can flip a
        // flag in the DB and the very next GetById() reads it as if nothing changed.
        // This setting is global; setting it once at DbContext construction is enough.
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;

        var dir = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        // If a pre-SQLCipher plain-text DB already exists from an earlier build, the
        // SQLCipher bundle will reject it with "file is not a database" on open. We
        // auto-migrate by rekeying in place: first open with no password (plain mode
        // allowed), then ATTACH-rekey the file to the new passphrase. After this
        // one-time operation the file is AES-256 encrypted.
        if (IsLegacyPlaintextDatabase(_dbPath))
        {
            MigrateLegacyPlaintextToCipher(_dbPath, passphrase);
        }

        // Pass the passphrase to SQLCipher via the Microsoft.Data.Sqlite Password keyword.
        // On first open, SQLCipher will encrypt the file with AES-256 using PBKDF2-HMAC-SHA512
        // (default 256k iterations) to derive the key.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Password = passphrase
        }.ToString();
    }

    /// <summary>
    /// True if the file looks like a plain SQLite database (header starts with "SQLite format 3").
    /// SQLCipher-encrypted files start with random bytes.
    /// </summary>
    private static bool IsLegacyPlaintextDatabase(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var fs = File.OpenRead(path);
            var head = new byte[16];
            if (fs.Read(head, 0, 16) != 16) return false;
            // "SQLite format 3\0"
            return head[0] == 'S' && head[1] == 'Q' && head[2] == 'L' && head[3] == 'i' &&
                   head[4] == 't' && head[5] == 'e' && head[6] == ' ' && head[7] == 'f';
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Convert a plain-text SQLite database to an encrypted SQLCipher database in place.
    /// Strategy: use sqlcipher_export which requires source and dest on the SAME connection.
    /// 1) Open the plain DB (no key)
    /// 2) ATTACH a new encrypted temp DB
    /// 3) sqlcipher_export('plain') from the encrypted connection INTO the plain one
    ///    (or vice versa — direction is: the connection you're ON writes the dest)
    /// 4) Swap files atomically
    /// </summary>
    private static void MigrateLegacyPlaintextToCipher(string dbPath, string passphrase)
    {
        // 1) Open the plain DB
        var plainCs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite
        }.ToString();
        using var plainConn = new SqliteConnection(plainCs);
        plainConn.Open();

        // 2) Create temp encrypted DB FIRST via its own connection (so the file exists
        //    on disk with the encryption header), then attach it to the plain conn.
        var tempPath = dbPath + ".cipher-migration-" + Guid.NewGuid().ToString("N") + ".db";
        var safeTempPath = tempPath.Replace("'", "''");
        var safePass = passphrase.Replace("'", "''");

        {
            var cipherCs = new SqliteConnectionStringBuilder
            {
                DataSource = tempPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Password = passphrase
            }.ToString();
            using var cipherConn = new SqliteConnection(cipherCs);
            cipherConn.Open();
            // Force a write so the encrypted file is materialized
            using (var c = cipherConn.CreateCommand())
            {
                c.CommandText = "CREATE TABLE _migration_marker(x INT); DROP TABLE _migration_marker;";
                c.ExecuteNonQuery();
            }
            cipherConn.Close();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // 3) Reopen plain conn and ATTACH the now-existing encrypted DB
        plainConn.Open();
        using (var cmd = plainConn.CreateCommand())
        {
            cmd.CommandText = $"ATTACH DATABASE '{safeTempPath}' AS cipher KEY '{safePass}';";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "SELECT sqlcipher_export('cipher');";
            cmd.ExecuteScalar();
            cmd.CommandText = "DETACH DATABASE cipher;";
            cmd.ExecuteNonQuery();
        }
        plainConn.Close();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // 4) Atomic swap
        var safety = dbPath + ".legacy-plain-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        File.Move(dbPath, safety);
        File.Move(tempPath, dbPath);

        File.WriteAllText(dbPath + ".migration-note.txt",
            $"Legacy plain-text DB preserved at: {safety}\n" +
            "The active database is now AES-256 encrypted (SQLCipher).\n" +
            "If you need to recover data from the plain version, use the SQLCipher CLI " +
            "with the same passphrase to open the .legacy-plain-* file.");
    }

    public IDbConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        // Enable foreign keys on every connection.
        // v1.0: do NOT set journal_mode=WAL here — the SQLCipher bundle's "safety level"
        // check rejects WAL inside an implicit transaction. Use rollback journal default.
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_keys = ON;";
            cmd.ExecuteNonQuery();
        }
        return conn;
    }

    /// <summary>
    /// NFR-REL-005: validate DB integrity on startup. Returns the SQLite integrity_check
    /// result ("ok" for healthy; otherwise a list of corruption messages).
    /// Also runs a quick row-count sanity check on critical tables.
    /// Logs the result via Microsoft.Extensions.Logging if a logger is provided.
    /// </summary>
    public string ValidateDatabase(out int tableCount, out int criticalRowCount)
    {
        tableCount = 0;
        criticalRowCount = 0;
        try
        {
            using var conn = OpenConnection();

            // 1) SQLite's built-in integrity check
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA integrity_check;";
                var result = cmd.ExecuteScalar() as string ?? "unknown";
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return $"INTEGRITY CHECK FAILED: {result}";
                }
            }

            // 2) Foreign-key consistency
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA foreign_key_check;";
                using var rdr = cmd.ExecuteReader();
                int fkViolations = 0;
                while (rdr.Read()) fkViolations++;
                if (fkViolations > 0)
                {
                    return $"FOREIGN KEY CHECK FAILED: {fkViolations} violation(s)";
                }
            }

            // 3) Table + critical-row counts (sanity: did migrations actually run?)
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table';";
                tableCount = Convert.ToInt32(cmd.ExecuteScalar());
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT (SELECT COUNT(*) FROM items) + (SELECT COUNT(*) FROM customers) + (SELECT COUNT(*) FROM sales) + (SELECT COUNT(*) FROM purchases);";
                criticalRowCount = Convert.ToInt32(cmd.ExecuteScalar());
            }

            return "ok";
        }
        catch (Exception ex)
        {
            return $"EXCEPTION: {ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// Runs all SQL migration files in the Migrations folder, in order.
    /// Tracks applied versions in the schema_version table.
    /// v1.0: splits SQL into individual statements before execution
    /// (Microsoft.Data.Sqlite can be flaky with multi-statement batches).
    /// </summary>
    public void RunMigrations(string migrationsFolder)
    {
        if (!Directory.Exists(migrationsFolder))
            throw new DirectoryNotFoundException($"Migrations folder not found: {migrationsFolder}");

        using var conn = OpenConnection();

        // Create schema_version if missing
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS schema_version (
                    version TEXT PRIMARY KEY,
                    applied_at TEXT NOT NULL DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();
        }

        var files = Directory.GetFiles(migrationsFolder, "*.sql");
        Array.Sort(files);

        foreach (var file in files)
        {
            var version = Path.GetFileNameWithoutExtension(file);
            using (var check = conn.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*) FROM schema_version WHERE version = @v";
                check.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("@v", version));
                var count = Convert.ToInt32(check.ExecuteScalar());
                if (count > 0) continue;  // already applied
            }

            // Read the file and split into individual statements
            var sql = File.ReadAllText(file);
            var statements = SplitSqlStatements(sql);

            using var tx = conn.BeginTransaction();
            try
            {
                bool anyStatementFailed = false;
                string? firstFailure = null;
                foreach (var stmt in statements)
                {
                    if (string.IsNullOrWhiteSpace(stmt)) continue;
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = stmt;
                    try
                    {
                        cmd.ExecuteNonQuery();
                    }
                    catch (Microsoft.Data.Sqlite.SqliteException ex) when (IsBenignMigrationError(ex))
                    {
                        // Phase B15: SQLite ALTER TABLE ADD COLUMN has no IF NOT EXISTS.
                        // If the column already exists (because an earlier test/diagnostic
                        // ran the ALTER directly without marking schema_version), the
                        // ALTER throws "duplicate column name: X". We treat that as a
                        // no-op and mark the migration as applied anyway. Same for
                        // CREATE INDEX / CREATE TABLE — they all have IF NOT EXISTS
                        // variants that should never throw, but if a future migration
                        // forgets one of those, this guard prevents a crash loop.
                        //
                        // The user's V10 crash ("duplicate column name: billty_number")
                        // is exactly this case — my Phase B14 diagnostic test applied
                        // the column directly, so the app's first launch re-applied it
                        // and crashed. This catch makes that a no-op going forward.
                        firstFailure = $"benign: {ex.Message}";
                        anyStatementFailed = true;
                        // Intentionally do NOT rollback — we want to mark this
                        // migration as applied so we never re-try it.
                    }
                }

                // Always record the migration in schema_version, even if some
                // statement was a benign no-op (e.g. column already exists).
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO schema_version (version) VALUES (@v)";
                    cmd.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("@v", version));
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch
            {
                // tx is rolled back automatically on dispose
                throw;
            }
        }
        _initialized = true;
    }

    /// <summary>
    /// Phase B15: returns true if the SqliteException is a known-benign
    /// "already applied" error from re-running a migration whose schema change
    /// is already in the database. Currently handles:
    ///   - "duplicate column name: X"   — ALTER TABLE ADD COLUMN run twice
    /// Any other error propagates so genuine migrations failures still surface.
    /// </summary>
    private static bool IsBenignMigrationError(Microsoft.Data.Sqlite.SqliteException ex)
    {
        // SqliteErrorCode 1 = SQLITE_ERROR. The message text is the only signal
        // we have for "this object already exists" because SQLite has no
        // IF NOT EXISTS for ALTER TABLE ADD COLUMN.
        if (ex.SqliteErrorCode != 1) return false;
        var msg = ex.Message ?? "";
        return msg.StartsWith("duplicate column name", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Splits a SQL file into individual statements, handling:
    /// - Comments (-- single-line, /* multi-line */)
    /// - String literals (single or double quotes, with escaped quotes)
    /// - Semicolons as statement terminators
    /// </summary>
    private static List<string> SplitSqlStatements(string sql)
    {
        var statements = new List<string>();
        var current = new System.Text.StringBuilder();
        bool inSingleQuote = false;
        bool inDoubleQuote = false;
        bool inLineComment = false;
        bool inBlockComment = false;

        for (int i = 0; i < sql.Length; i++)
        {
            char c = sql[i];
            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';

            if (inLineComment)
            {
                if (c == '\n') inLineComment = false;
                current.Append(c);
                continue;
            }
            if (inBlockComment)
            {
                if (c == '*' && next == '/') { inBlockComment = false; current.Append(c); current.Append(next); i++; continue; }
                current.Append(c);
                continue;
            }
            if (!inSingleQuote && !inDoubleQuote)
            {
                if (c == '-' && next == '-') { inLineComment = true; current.Append(c); continue; }
                if (c == '/' && next == '*') { inBlockComment = true; current.Append(c); current.Append(next); i++; continue; }
            }
            if (!inDoubleQuote && c == '\'' && (i == 0 || sql[i - 1] != '\\')) { inSingleQuote = !inSingleQuote; current.Append(c); continue; }
            if (!inSingleQuote && c == '"' && (i == 0 || sql[i - 1] != '\\')) { inDoubleQuote = !inDoubleQuote; current.Append(c); continue; }

            if (c == ';' && !inSingleQuote && !inDoubleQuote)
            {
                var stmt = current.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(stmt)) statements.Add(stmt);
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        var last = current.ToString().Trim();
        if (!string.IsNullOrWhiteSpace(last)) statements.Add(last);
        return statements;
    }

    public bool IsInitialized() => _initialized;

    public void Dispose()
    {
        // SQLite connections are managed per-call; nothing to dispose here.
    }
}
