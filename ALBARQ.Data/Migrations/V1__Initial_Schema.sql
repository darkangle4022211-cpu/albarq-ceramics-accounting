-- =====================================================================
-- AL-BARQ Desktop — Database Schema v1.0
-- Encrypted SQLite via SQLCipher (AES-256)
-- All rules locked in Q&A session are encoded here.
-- =====================================================================
-- Note: PRAGMA settings are configured per-connection in DbContext.cs.
-- Do NOT include them here (PRAGMAs fail inside transactions during migration).

-- =====================================================================
-- MASTERS
-- =====================================================================

CREATE TABLE IF NOT EXISTS business_units (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE,                -- "Ceramics", "WaterTanks"
    is_active INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS categories (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,                      -- "Ceramics", "Plastic Items", etc.
    roman_urdu_name TEXT,
    business_unit_id INTEGER NOT NULL REFERENCES business_units(id),
    is_active INTEGER NOT NULL DEFAULT 1,
    UNIQUE(name, business_unit_id)
);

CREATE TABLE IF NOT EXISTS customers (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    phone TEXT,
    address TEXT,
    ntn TEXT,
    credit_limit REAL NOT NULL DEFAULT 0,
    payment_cycle_id INTEGER NOT NULL DEFAULT 2,   -- 1=Weekly, 2=Friday, 3=Monthly
    opening_balance REAL NOT NULL DEFAULT 0,       -- Q6: opening balance on first launch
    is_inactive INTEGER NOT NULL DEFAULT 0,       -- Q7: bad debt write-off = inactive
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_customers_name ON customers(name);
CREATE INDEX IF NOT EXISTS idx_customers_inactive ON customers(is_inactive);

CREATE TABLE IF NOT EXISTS suppliers (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    phone TEXT,
    address TEXT,
    ntn TEXT,
    payment_terms_days INTEGER NOT NULL DEFAULT 30,
    opening_balance REAL NOT NULL DEFAULT 0,       -- Q6: opening balance owed
    is_inactive INTEGER NOT NULL DEFAULT 0,
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_suppliers_name ON suppliers(name);

CREATE TABLE IF NOT EXISTS items (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    sku TEXT NOT NULL UNIQUE,
    name TEXT NOT NULL,
    color TEXT,
    category_id INTEGER NOT NULL REFERENCES categories(id),
    unit TEXT NOT NULL DEFAULT 'pcs',
    business_unit_id INTEGER NOT NULL DEFAULT 1 REFERENCES business_units(id),

    -- A-grade stock + cost (Q2: per-purchase expenses feed true cost, Q8: weighted avg)
    stock_qty_a REAL NOT NULL DEFAULT 0,
    weighted_cost_a REAL NOT NULL DEFAULT 0,
    sale_rate_a REAL NOT NULL DEFAULT 0,
    markup_percent_a REAL,

    -- B-grade stock + cost (Q5: B-grade carries A-grade cost, no fudging)
    stock_qty_b REAL NOT NULL DEFAULT 0,
    weighted_cost_b REAL NOT NULL DEFAULT 0,
    sale_rate_b REAL NOT NULL DEFAULT 0,
    markup_percent_b REAL,

    reorder_level INTEGER NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_items_name ON items(name);
CREATE INDEX IF NOT EXISTS idx_items_category ON items(category_id);
CREATE INDEX IF NOT EXISTS idx_items_low_stock ON items(stock_qty_a, reorder_level);

CREATE TABLE IF NOT EXISTS trucks (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    number TEXT NOT NULL UNIQUE,             -- e.g., "LEB-1234"
    driver_name TEXT,
    size_id INTEGER NOT NULL DEFAULT 2,      -- 1=Small, 2=Medium, 3=Large Mazda
    capacity TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

-- =====================================================================
-- PURCHASES — the foundation of true cost (Q1, Q2, Q3, Q8)
-- =====================================================================

CREATE TABLE IF NOT EXISTS purchases (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    bill_number TEXT NOT NULL UNIQUE,         -- auto: P-000001
    supplier_bill_ref TEXT,                  -- supplier's own ref
    purchase_date TEXT NOT NULL,
    supplier_id INTEGER REFERENCES suppliers(id),
    supplier_name TEXT NOT NULL,              -- free-text fallback if no master
    truck_id INTEGER REFERENCES trucks(id),
    truck_number TEXT,
    driver_name TEXT,

    -- Per-purchase expenses (Q2: ONLY these feed true cost)
    mazdoori_amount REAL NOT NULL DEFAULT 0,  -- مزدوری (labor)
    parali_amount REAL NOT NULL DEFAULT 0,    -- پرالی (packaging)
    transport_amount REAL NOT NULL DEFAULT 0,
    damaged_goods_amount REAL NOT NULL DEFAULT 0,

    total_item_value REAL NOT NULL DEFAULT 0, -- sum of (qty * purchase_rate) for good items
    grand_total REAL NOT NULL DEFAULT 0,      -- items + all expenses

    business_unit_id INTEGER NOT NULL DEFAULT 1,
    status_id INTEGER NOT NULL DEFAULT 1,    -- 0=Draft, 1=Posted, 2=Voided
    scanned_image_path TEXT,                 -- FR-OCR-007
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_purchases_date ON purchases(purchase_date);
CREATE INDEX IF NOT EXISTS idx_purchases_supplier ON purchases(supplier_id);
CREATE INDEX IF NOT EXISTS idx_purchases_bill ON purchases(bill_number);

CREATE TABLE IF NOT EXISTS purchase_items (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    purchase_id INTEGER NOT NULL REFERENCES purchases(id) ON DELETE CASCADE,
    item_id INTEGER NOT NULL REFERENCES items(id),
    item_name TEXT NOT NULL,
    color TEXT,
    grade_id INTEGER NOT NULL DEFAULT 1,     -- 1=A, 2=B
    quantity REAL NOT NULL,
    unit TEXT NOT NULL DEFAULT 'pcs',
    purchase_rate REAL NOT NULL,
    true_cost REAL NOT NULL DEFAULT 0,       -- Q2: per-unit AFTER expense distribution
    expense_share REAL NOT NULL DEFAULT 0,   -- portion of bill expenses absorbed
    sequence INTEGER NOT NULL DEFAULT 0      -- row order in the bill
);
CREATE INDEX IF NOT EXISTS idx_purchase_items_purchase ON purchase_items(purchase_id);
CREATE INDEX IF NOT EXISTS idx_purchase_items_item ON purchase_items(item_id);

-- Q3: damage flow — owner decides per item: write-off OR B-grade
CREATE TABLE IF NOT EXISTS damaged_items (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    purchase_id INTEGER NOT NULL REFERENCES purchases(id) ON DELETE CASCADE,
    item_id INTEGER REFERENCES items(id),     -- null if free-text
    item_name TEXT NOT NULL,
    quantity REAL NOT NULL,
    rate REAL NOT NULL,
    value_lost REAL NOT NULL,                 -- = qty * rate
    disposition_id INTEGER NOT NULL DEFAULT 1,  -- 1=WriteOff, 2=BGrade
    reason TEXT
);
CREATE INDEX IF NOT EXISTS idx_damaged_items_purchase ON damaged_items(purchase_id);

-- =====================================================================
-- SALES — Q4 (discount visible), Q8 (snapshot cost), Q9 (backdate)
-- =====================================================================

CREATE TABLE IF NOT EXISTS sales (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    bill_number TEXT NOT NULL UNIQUE,         -- auto: S-000001
    sale_date TEXT NOT NULL,                  -- Q9: backdated entry supported
    sale_type_id INTEGER NOT NULL DEFAULT 1,  -- 1=Cash, 2=Credit

    customer_id INTEGER REFERENCES customers(id),
    customer_name TEXT NOT NULL DEFAULT 'Cash Sale',  -- 'Cash Sale' if no customer

    subtotal REAL NOT NULL DEFAULT 0,
    discount_amount REAL NOT NULL DEFAULT 0,  -- Q4: visible on invoice + ledger + P&L
    discount_percent REAL NOT NULL DEFAULT 0,
    tax_amount REAL NOT NULL DEFAULT 0,
    total REAL NOT NULL DEFAULT 0,
    amount_paid REAL NOT NULL DEFAULT 0,
    balance_due REAL NOT NULL DEFAULT 0,      -- = total - amount_paid

    payment_method_id INTEGER NOT NULL DEFAULT 1,  -- 1=Cash, 2=Bank, 3=Cheque
    business_unit_id INTEGER NOT NULL DEFAULT 1,
    status_id INTEGER NOT NULL DEFAULT 1,    -- 0=Draft, 1=Posted, 2=Voided
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_sales_date ON sales(sale_date);
CREATE INDEX IF NOT EXISTS idx_sales_customer ON sales(customer_id);
CREATE INDEX IF NOT EXISTS idx_sales_bill ON sales(bill_number);

-- Q8: cost is SNAPSHOTTED on each sale line — never restated when cost changes later
CREATE TABLE IF NOT EXISTS sale_items (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    sale_id INTEGER NOT NULL REFERENCES sales(id) ON DELETE CASCADE,
    item_id INTEGER NOT NULL REFERENCES items(id),
    item_name TEXT NOT NULL,
    color TEXT,
    grade_id INTEGER NOT NULL DEFAULT 1,
    quantity REAL NOT NULL,
    unit TEXT NOT NULL DEFAULT 'pcs',
    cost_at_sale REAL NOT NULL,              -- FROZEN — Q8: never restated
    sale_rate REAL NOT NULL,
    line_discount REAL NOT NULL DEFAULT 0,
    line_total REAL NOT NULL,                -- (qty * rate) - discount
    line_profit REAL NOT NULL,               -- FROZEN at sale time
    sequence INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS idx_sale_items_sale ON sale_items(sale_id);
CREATE INDEX IF NOT EXISTS idx_sale_items_item ON sale_items(item_id);

-- =====================================================================
-- PAYMENTS — customer receipts + supplier vouchers
-- =====================================================================

CREATE TABLE IF NOT EXISTS customer_payments (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    receipt_number TEXT NOT NULL UNIQUE,      -- auto: R-000001
    payment_date TEXT NOT NULL,
    customer_id INTEGER NOT NULL REFERENCES customers(id),
    amount REAL NOT NULL,
    payment_method_id INTEGER NOT NULL DEFAULT 1,
    cheque_number TEXT,
    cheque_date TEXT,
    cheque_clear_date TEXT,                  -- for v1.1 cheque bounce tracking
    is_cheque_cleared INTEGER NOT NULL DEFAULT 0,
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_customer_payments_customer ON customer_payments(customer_id);
CREATE INDEX IF NOT EXISTS idx_customer_payments_date ON customer_payments(payment_date);

CREATE TABLE IF NOT EXISTS supplier_payments (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    voucher_number TEXT NOT NULL UNIQUE,      -- auto: V-000001
    payment_date TEXT NOT NULL,
    supplier_id INTEGER NOT NULL REFERENCES suppliers(id),
    amount REAL NOT NULL,
    payment_method_id INTEGER NOT NULL DEFAULT 1,
    cheque_number TEXT,
    cheque_date TEXT,
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_supplier_payments_supplier ON supplier_payments(supplier_id);
CREATE INDEX IF NOT EXISTS idx_supplier_payments_date ON supplier_payments(payment_date);

-- Q7: bad debt write-off
CREATE TABLE IF NOT EXISTS bad_debts (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    customer_id INTEGER NOT NULL REFERENCES customers(id),
    write_off_date TEXT NOT NULL,
    amount REAL NOT NULL,
    reason TEXT,
    business_unit_id INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

-- =====================================================================
-- EXPENSES — per-purchase + standalone
-- Q2: per-purchase expenses feed true cost. Standalone stay in P&L only.
-- =====================================================================

CREATE TABLE IF NOT EXISTS expenses (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    voucher_number TEXT NOT NULL UNIQUE,      -- auto: E-000001
    expense_date TEXT NOT NULL,
    category_id INTEGER NOT NULL,             -- 1=Mazdoori, 2=Parali, 3=Transport, 4=Damaged, 5=Rent, 6=Utilities, 7=Salaries, 99=Other
    amount REAL NOT NULL,
    description TEXT NOT NULL,
    truck_id INTEGER REFERENCES trucks(id),
    purchase_id INTEGER REFERENCES purchases(id),  -- optional link
    is_recurring INTEGER NOT NULL DEFAULT 0,
    recurrence_pattern TEXT,                 -- Daily, Weekly, Monthly
    recurrence_end_date TEXT,
    business_unit_id INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS idx_expenses_date ON expenses(expense_date);
CREATE INDEX IF NOT EXISTS idx_expenses_category ON expenses(category_id);
CREATE INDEX IF NOT EXISTS idx_expenses_purchase ON expenses(purchase_id);

-- =====================================================================
-- STOCK TRANSFERS — Q5: B-grade carries A-grade cost
-- =====================================================================

CREATE TABLE IF NOT EXISTS stock_transfers (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    reference TEXT NOT NULL UNIQUE,           -- auto: T-000001
    transfer_date TEXT NOT NULL,
    item_id INTEGER NOT NULL REFERENCES items(id),
    from_grade_id INTEGER NOT NULL DEFAULT 1,
    to_grade_id INTEGER NOT NULL DEFAULT 2,
    quantity REAL NOT NULL,
    reason TEXT,
    business_unit_id INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

-- =====================================================================
-- AUDIT LOG — FR-SEC-009: every change tracked, JSON old/new
-- Q13: OCR review required before save (enforced in service layer)
-- =====================================================================

CREATE TABLE IF NOT EXISTS audit_log (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    timestamp TEXT NOT NULL DEFAULT (datetime('now')),
    table_name TEXT NOT NULL,
    record_id INTEGER NOT NULL,
    action TEXT NOT NULL,                     -- INSERT, UPDATE, DELETE
    old_values_json TEXT,
    new_values_json TEXT,
    user_context TEXT
);
CREATE INDEX IF NOT EXISTS idx_audit_table_record ON audit_log(table_name, record_id);
CREATE INDEX IF NOT EXISTS idx_audit_timestamp ON audit_log(timestamp);

-- =====================================================================
-- SETTINGS — key-value config
-- =====================================================================

CREATE TABLE IF NOT EXISTS settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL,
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);

-- =====================================================================
-- SEQUENCES — for bill numbers, no gaps
-- =====================================================================

CREATE TABLE IF NOT EXISTS sequence_counters (
    sequence_name TEXT PRIMARY KEY,
    last_value INTEGER NOT NULL DEFAULT 0
);

-- Default sequences
INSERT OR IGNORE INTO sequence_counters (sequence_name, last_value) VALUES
    ('SALE', 0),
    ('PURCHASE', 0),
    ('CUSTOMER_PAYMENT', 0),
    ('SUPPLIER_PAYMENT', 0),
    ('EXPENSE', 0),
    ('STOCK_TRANSFER', 0),
    ('BAD_DEBT', 0);

-- Default business units
INSERT OR IGNORE INTO business_units (id, name) VALUES
    (1, 'Ceramics'),
    (2, 'WaterTanks'),
    (99, 'Combined');

-- Default categories (FR-INV-002)
INSERT OR IGNORE INTO categories (name, roman_urdu_name, business_unit_id) VALUES
    ('Ceramics', 'سرامکس', 1),
    ('Plastic Items', 'پلاسٹک اشیاء', 1),
    ('Geysers', 'گیزر', 1),
    ('Shower Sets (Plastic)', 'شاور سیٹ (پلاسٹک)', 1),
    ('Shower Sets (Steel)', 'شاور سیٹ (سٹیل)', 1),
    ('Commode Covers', 'کمode کور', 1),
    ('Water Tanks', 'پانی کے ٹینک', 2);

-- Default settings
INSERT OR IGNORE INTO settings (key, value) VALUES
    ('business_name', 'AL-BARQ Ceramics & Sanitary'),
    ('business_address', ''),
    ('business_phone', ''),
    ('business_ntn', ''),
    ('currency_symbol', 'Rs.'),
    ('language', 'en'),                       -- 'en' or 'ur'
    ('overdue_days_threshold', '30'),         -- Q11: 30-day default
    ('default_payment_cycle', '2'),           -- Friday default
    ('backup_folder', ''),
    ('usb_label', 'ALBARQ-BKP'),
    ('auto_backup_time', '23:00'),
    ('fbr_mode', '0'),                        -- 0=off, 1=on
    ('default_business_unit', '1'),
    ('default_tax_rate', '0'),
    ('ai_enabled', '0'),
    ('groq_api_key_encrypted', ''),
    ('app_version', '1.0.0'),
    ('first_launch_completed', '0');          -- Q6: forces opening balance entry
