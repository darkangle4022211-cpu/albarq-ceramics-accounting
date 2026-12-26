-- =====================================================================
-- AL-BARQ Desktop — Database Schema v14
-- Phase AY: Multi-business isolation for customers + suppliers
--
-- The Balance Sheet + Reports view was showing CUSTOMER, SUPPLIER, and
-- CASH-LEDGER rows from BOTH businesses (Ceramics + WaterTanks) because
-- those three tables were either not partitioned by business_unit_id, or
-- their read methods didn't filter by it. Sales, Purchases, Expenses,
-- and Stock were already isolated — that's why switching business changed
-- revenue but didn't change receivables/payables/cash.
--
-- Fix:
--   1. Add `business_unit_id` to customers + suppliers (they were
--      created in V1 before the multi-business split).
--   2. Backfill all existing rows to 1 (Ceramics) — consistent with V7
--      which remapped "Combined" (id=99) → "Ceramics" (id=1).
--   3. Add indexes for fast lookups.
--   4. Add UNIQUE(name, business_unit_id) so the same customer can
--      exist in both businesses under the same name (a real-world
--      scenario — a shop owner might serve the same builder from
--      both the Ceramics and WaterTanks branches).
--
-- cash_ledger already has business_unit_id (V12). The V14 fix on that
-- side is purely in the repository code (CashLedgerRepository.cs).
-- =====================================================================

-- customers
-- SQLite limitation: can't add a REFERENCES column with NOT NULL DEFAULT in
-- one ALTER TABLE. Drop the REFERENCES (the column is still INT, FK isn't
-- enforced by SQLite at runtime anyway — only at table creation).
ALTER TABLE customers ADD COLUMN business_unit_id INTEGER NOT NULL DEFAULT 1;
UPDATE customers SET business_unit_id = 1 WHERE business_unit_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_customers_business ON customers(business_unit_id);

-- Drop the old single-column unique-on-name, replace with composite unique
DROP INDEX IF EXISTS idx_customers_name;
CREATE UNIQUE INDEX IF NOT EXISTS idx_customers_name_business ON customers(name, business_unit_id);

-- suppliers
ALTER TABLE suppliers ADD COLUMN business_unit_id INTEGER NOT NULL DEFAULT 1;
UPDATE suppliers SET business_unit_id = 1 WHERE business_unit_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_suppliers_business ON suppliers(business_unit_id);

DROP INDEX IF EXISTS idx_suppliers_name;
CREATE UNIQUE INDEX IF NOT EXISTS idx_suppliers_name_business ON suppliers(name, business_unit_id);

-- customer_payments — also need the column so the JOIN in GetWithBalances
-- (CustomerRepository) can filter by business. Stamp every existing row to
-- match its customer (which was just stamped to 1 in this migration).
ALTER TABLE customer_payments ADD COLUMN business_unit_id INTEGER NOT NULL DEFAULT 1;
UPDATE customer_payments SET business_unit_id = 1 WHERE business_unit_id IS NULL;
UPDATE customer_payments
   SET business_unit_id = (SELECT c.business_unit_id FROM customers c WHERE c.id = customer_payments.customer_id)
 WHERE EXISTS (SELECT 1 FROM customers c WHERE c.id = customer_payments.customer_id);
CREATE INDEX IF NOT EXISTS idx_customer_payments_business ON customer_payments(business_unit_id);

-- supplier_payments — same fix
ALTER TABLE supplier_payments ADD COLUMN business_unit_id INTEGER NOT NULL DEFAULT 1;
UPDATE supplier_payments SET business_unit_id = 1 WHERE business_unit_id IS NULL;
UPDATE supplier_payments
   SET business_unit_id = (SELECT s.business_unit_id FROM suppliers s WHERE s.id = supplier_payments.supplier_id)
 WHERE EXISTS (SELECT 1 FROM suppliers s WHERE s.id = supplier_payments.supplier_id);
CREATE INDEX IF NOT EXISTS idx_supplier_payments_business ON supplier_payments(business_unit_id);
