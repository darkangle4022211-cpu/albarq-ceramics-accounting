-- V7__Remap_Combined_To_Ceramics.sql
-- Phase B3: data-layer hard filter by active business.
--
-- In v1.0-alpha, every partitioned table had business_unit_id default to 1
-- (Ceramics), but the schema also accepted business_unit_id=99 (Combined) —
-- a meta-row that meant "applies to both businesses". After Phase B1 we
-- dropped the Combined enum value (single-business-per-launch model), and
-- Phase B3 enforces a hard partition: each row belongs to EXACTLY one
-- business, and repositories filter every read by the active id.
--
-- This migration moves any legacy 99 (Combined) rows into Ceramics (id=1)
-- so they remain visible to the user after upgrade. WaterTanks starts empty.
-- Users with substantial Combined data may want to hand-split some rows
-- afterwards (not in scope for this migration).
--
-- Tables with a business_unit_id column:
--   items, purchases, sales, bad_debts, expenses, stock_transfers
-- (categories is UNIQUE(name, buid) — the (name,99) row is already covered
--  by separate (name,1) and (name,2) seed rows, so we don't touch it.)

-- The WHERE clause is defensive: only touch rows that are actually 99.
-- If a row is already 1 or 2, leave it alone (Phase B1 users may have
-- already started populating business 2 directly).

UPDATE items             SET business_unit_id = 1 WHERE business_unit_id = 99;
UPDATE purchases         SET business_unit_id = 1 WHERE business_unit_id = 99;
UPDATE sales             SET business_unit_id = 1 WHERE business_unit_id = 99;
UPDATE bad_debts         SET business_unit_id = 1 WHERE business_unit_id = 99;
UPDATE expenses          SET business_unit_id = 1 WHERE business_unit_id = 99;
UPDATE stock_transfers   SET business_unit_id = 1 WHERE business_unit_id = 99;
