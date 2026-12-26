-- Phase BI Plus v21: Add document_images table for storing local client documents
-- (images of receipts, purchases, invoices, etc.) with custom titles, dates,
-- categories, and notes. Tenant isolated via business_unit_id.

CREATE TABLE document_images (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    title TEXT NOT NULL,
    document_date TEXT NOT NULL,
    category TEXT NOT NULL, -- e.g. 'Purchase Invoice', 'Sale Receipt', 'Expense Voucher', 'Other'
    file_path TEXT NOT NULL, -- Path relative to local application storage (e.g. StoredDocuments/doc_123.jpg)
    notes TEXT,
    business_unit_id INTEGER NOT NULL,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE INDEX idx_document_images_business ON document_images(business_unit_id, document_date DESC);
