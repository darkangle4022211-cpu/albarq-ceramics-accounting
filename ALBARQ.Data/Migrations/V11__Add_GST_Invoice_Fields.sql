-- =====================================================================
-- AL-BARQ Desktop — Database Schema v11
-- "myBillBook GST" invoice format compliance.
--
-- Adds the fields shown on the standard Indian GST invoice that were
-- missing from v10:
--   • items.hsn_code, items.mrp_a, items.mrp_b     (goods classification + display price)
--   • customers.gstin, customers.state, customers.shipping_* (Bill To + Shipping To)
--   • suppliers.gstin, suppliers.state
--   • sale_items.hsn_code, sale_items.mrp          (snapshotted from item at sale time)
--   • purchase_items.hsn_code, purchase_items.mrp  (snapshotted)
--   • sales.sgst_percent, sales.sgst_amount,
--     sales.cgst_percent, sales.cgst_amount,
--     sales.igst_percent, sales.igst_amount,
--     sales.is_interstate,
--     sales.shipping_name, shipping_address, shipping_phone, shipping_state, shipping_gstin
--   • purchases: same GST + shipping fields
--   • settings: bank_account_name, bank_account_number, bank_ifsc_code,
--     business_state, business_gstin
--
-- All ADD COLUMN — SQLite ALTER is additive only. Phase B15 catches
-- "duplicate column name" as benign so this migration is idempotent.
-- =====================================================================

-- Items: HSN code + MRP (Maximum Retail Price) per grade.
ALTER TABLE items ADD COLUMN hsn_code TEXT;
ALTER TABLE items ADD COLUMN mrp_a REAL NOT NULL DEFAULT 0;
ALTER TABLE items ADD COLUMN mrp_b REAL NOT NULL DEFAULT 0;

-- Customers: GSTIN, billing state, shipping (Bill To + Shipping To).
ALTER TABLE customers ADD COLUMN gstin TEXT;
ALTER TABLE customers ADD COLUMN state TEXT;
ALTER TABLE customers ADD COLUMN shipping_name TEXT;
ALTER TABLE customers ADD COLUMN shipping_address TEXT;
ALTER TABLE customers ADD COLUMN shipping_phone TEXT;
ALTER TABLE customers ADD COLUMN shipping_state TEXT;
ALTER TABLE customers ADD COLUMN shipping_gstin TEXT;

-- Suppliers: GSTIN + state (used on purchase bills).
ALTER TABLE suppliers ADD COLUMN gstin TEXT;
ALTER TABLE suppliers ADD COLUMN state TEXT;

-- Sale items: snapshot HSN + MRP at sale time (Q8: never restated).
ALTER TABLE sale_items ADD COLUMN hsn_code TEXT;
ALTER TABLE sale_items ADD COLUMN mrp REAL NOT NULL DEFAULT 0;

-- Purchase items: snapshot HSN + MRP at purchase time.
ALTER TABLE purchase_items ADD COLUMN hsn_code TEXT;
ALTER TABLE purchase_items ADD COLUMN mrp REAL NOT NULL DEFAULT 0;

-- Sales: split tax into SGST/CGST (intra-state) or IGST (inter-state),
-- plus shipping fields for Bill To / Shipping To separation.
ALTER TABLE sales ADD COLUMN sgst_percent REAL NOT NULL DEFAULT 0;
ALTER TABLE sales ADD COLUMN sgst_amount REAL NOT NULL DEFAULT 0;
ALTER TABLE sales ADD COLUMN cgst_percent REAL NOT NULL DEFAULT 0;
ALTER TABLE sales ADD COLUMN cgst_amount REAL NOT NULL DEFAULT 0;
ALTER TABLE sales ADD COLUMN igst_percent REAL NOT NULL DEFAULT 0;
ALTER TABLE sales ADD COLUMN igst_amount REAL NOT NULL DEFAULT 0;
ALTER TABLE sales ADD COLUMN is_interstate INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sales ADD COLUMN shipping_name TEXT;
ALTER TABLE sales ADD COLUMN shipping_address TEXT;
ALTER TABLE sales ADD COLUMN shipping_phone TEXT;
ALTER TABLE sales ADD COLUMN shipping_state TEXT;
ALTER TABLE sales ADD COLUMN shipping_gstin TEXT;

-- Purchases: same GST split + shipping fields.
ALTER TABLE purchases ADD COLUMN sgst_percent REAL NOT NULL DEFAULT 0;
ALTER TABLE purchases ADD COLUMN sgst_amount REAL NOT NULL DEFAULT 0;
ALTER TABLE purchases ADD COLUMN cgst_percent REAL NOT NULL DEFAULT 0;
ALTER TABLE purchases ADD COLUMN cgst_amount REAL NOT NULL DEFAULT 0;
ALTER TABLE purchases ADD COLUMN igst_percent REAL NOT NULL DEFAULT 0;
ALTER TABLE purchases ADD COLUMN igst_amount REAL NOT NULL DEFAULT 0;
ALTER TABLE purchases ADD COLUMN is_interstate INTEGER NOT NULL DEFAULT 0;
ALTER TABLE purchases ADD COLUMN shipping_name TEXT;
ALTER TABLE purchases ADD COLUMN shipping_address TEXT;
ALTER TABLE purchases ADD COLUMN shipping_phone TEXT;
ALTER TABLE purchases ADD COLUMN shipping_state TEXT;
ALTER TABLE purchases ADD COLUMN shipping_gstin TEXT;

-- Settings: bank details + business GSTIN + state for invoice footer/header.
INSERT OR IGNORE INTO settings (key, value) VALUES
    ('bank_account_name', ''),
    ('bank_account_number', ''),
    ('bank_ifsc_code', ''),
    ('business_state', ''),
    ('business_gstin', '');