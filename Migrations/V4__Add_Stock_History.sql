-- V4__Add_Stock_History.sql
-- FR-INV-007: per-item stock ledger — every change (purchase, sale, transfer, damaged writeoff)
-- is logged with signed quantity and running balance, plus a reference back to the source doc.
CREATE TABLE IF NOT EXISTS stock_history (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    item_id INTEGER NOT NULL REFERENCES items(id),
    grade_id INTEGER NOT NULL DEFAULT 1,        -- 1=A, 2=B
    change_qty REAL NOT NULL,                   -- signed: +N for purchase/transfer-in, -N for sale/transfer-out
    new_qty REAL NOT NULL,                      -- running balance after the change
    ref_type TEXT NOT NULL,                     -- 'sale' | 'purchase' | 'transfer' | 'damaged_writeoff' | 'manual_adjust'
    ref_id INTEGER,                             -- PK in the source table (nullable for manual)
    ref_number TEXT,                            -- human-readable ref (S-000001, P-000001, T-000001, etc.)
    reason TEXT,                                -- free-form reason or notes
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_stock_history_item ON stock_history(item_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_stock_history_ref ON stock_history(ref_type, ref_id);
