-- =====================================================================
-- AL-BARQ Desktop — Database Schema v12
-- Phase AW: Balance Sheet + Cash Ledger
--
-- Adds a `cash_ledger` table so the Balance Sheet can show a REAL cash
-- position (Cash in Hand). Without this the app only tracked credit
-- khata — every cash sale and cash expense was invisible.
--
-- Entry types (cash_ledger.entry_type_id):
--   1 = Inflow:  Customer Payment Received (cash from customer on khata)
--   2 = Inflow:  Cash Sale (direct cash sale)
--   3 = Inflow:  Capital Injection (owner put money into the business)
--   4 = Inflow:  Other (bank withdrawal, refund received, etc.)
--   5 = Outflow: Supplier Payment Made (cash paid to supplier on khata)
--   6 = Outflow: Cash Expense (rent, utilities, salaries, damaged, etc.)
--   7 = Outflow: Owner Drawing (owner took cash for personal use)
--   8 = Outflow: Other (bank deposit, refund paid, etc.)
--
-- The Direction column is denormalized (1=In, 0=Out) so the Balance
-- Sheet can SUM it without joining the enum table.
--
-- Phase AW also adds an `opening_cash_balance` setting so the first-time
-- setup can seed Cash in Hand at the same time the user enters opening
-- customer / supplier balances.
-- =====================================================================

CREATE TABLE IF NOT EXISTS cash_ledger (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    entry_date TEXT NOT NULL,
    entry_type_id INTEGER NOT NULL,                -- see enum above
    direction INTEGER NOT NULL,                    -- 1 = Inflow, 0 = Outflow
    amount REAL NOT NULL,
    description TEXT NOT NULL,
    customer_id INTEGER REFERENCES customers(id),  -- optional link (entry type 1)
    supplier_id INTEGER REFERENCES suppliers(id),   -- optional link (entry type 5)
    expense_id INTEGER REFERENCES expenses(id),     -- optional link (entry type 6)
    business_unit_id INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_cash_ledger_date ON cash_ledger(entry_date);
CREATE INDEX IF NOT EXISTS idx_cash_ledger_direction ON cash_ledger(direction);
CREATE INDEX IF NOT EXISTS idx_cash_ledger_customer ON cash_ledger(customer_id);
CREATE INDEX IF NOT EXISTS idx_cash_ledger_supplier ON cash_ledger(supplier_id);
CREATE INDEX IF NOT EXISTS idx_cash_ledger_business ON cash_ledger(business_unit_id);

-- Opening cash balance (one-time, set during First Launch / Settings).
-- Stored as a settings row so it doesn't get reset by app reinstall.
INSERT OR IGNORE INTO settings (key, value) VALUES
    ('opening_cash_balance', '0');