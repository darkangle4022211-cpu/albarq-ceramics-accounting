-- Phase BI Plus v19: add customer_khata_items table for manual items sold to a
-- customer (NOT through the New Sale invoice flow). This is what the client's
-- voice message asked for: "let me type items directly on the customer page".
--
-- Why a separate table:
--   - New Sale flow is formal invoicing (GST, bill number, PDF receipt, etc.)
--   - Sometimes a shop owner hands items to a customer and settles later —
--     they want to record "50 Flash Set Gold at Rs.1200" against the customer's
--     khata without printing a formal invoice.
--   - These manual items SHOULD count toward TotalPurchased / ItemsBought so
--     the Khata totals are correct.
--
-- Relationship to existing tables:
--   - customer_khata_items rows are SHOWN in the customer's detail view (Phase
--     BI Plus v15 had sales-only; v19 adds manual too)
--   - The main `sales` table is unchanged — formal invoices still go there
--   - This table does NOT count as a Sale (no bill number, no GST, no PDF).
--     It's a separate "what I gave them on credit" ledger.

CREATE TABLE customer_khata_items (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    customer_id INTEGER NOT NULL,
    business_unit_id INTEGER NOT NULL,
    item_name TEXT NOT NULL,
    grade TEXT,
    color TEXT,
    unit TEXT NOT NULL DEFAULT 'pcs',
    quantity REAL NOT NULL,
    rate REAL NOT NULL,
    line_total REAL NOT NULL,
    notes TEXT,
    entry_date TEXT NOT NULL DEFAULT (datetime('now')),
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    FOREIGN KEY (customer_id) REFERENCES customers(id) ON DELETE CASCADE
);

CREATE INDEX idx_customer_khata_items_customer ON customer_khata_items(customer_id, entry_date DESC);