-- V5__Add_Price_History.sql
-- FR-INV-008: per-item cost history — graph of weighted_cost_a / weighted_cost_b
-- over time, taken every time UpdateWeightedCost is called.
CREATE TABLE IF NOT EXISTS price_history (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    item_id INTEGER NOT NULL REFERENCES items(id),
    grade_id INTEGER NOT NULL DEFAULT 1,        -- 1=A, 2=B
    weighted_cost REAL NOT NULL,                -- cost AFTER the update
    stock_qty REAL NOT NULL,                    -- qty in this grade at the time
    ref_type TEXT NOT NULL,                     -- 'purchase' | 'damaged_writeoff' | 'manual_adjust'
    ref_id INTEGER,
    ref_number TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_price_history_item ON price_history(item_id, created_at);
