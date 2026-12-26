-- V6__Add_Customer_Manual_Status.sql
-- Allows the shop owner to manually override the computed Khata status badge
-- (e.g., "Mark as Paid" for cash payments that didn't get a receipt).
-- The status computation query in CustomerRepository.GetWithBalances will
-- prefer manual_status_id when set, falling back to the derived value.

ALTER TABLE customers ADD COLUMN manual_status_id INTEGER;
ALTER TABLE customers ADD COLUMN manual_status_note TEXT;
ALTER TABLE customers ADD COLUMN manual_status_at TEXT;
