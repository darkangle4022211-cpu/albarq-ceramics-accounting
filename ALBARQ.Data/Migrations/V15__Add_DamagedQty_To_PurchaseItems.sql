-- =====================================================================
-- AL-BARQ Desktop — Database Schema v15
-- Phase BI: Quick Receive Stock — per-line damaged quantity
--
-- When the client receives a shipment, some items are damaged in transit
-- (broken tiles, dented basins, etc.). The shop owner needs to record the
-- damaged qty PER LINE so:
--   1. Only the working qty (Quantity - DamagedQty) is added to sellable stock.
--   2. The damaged qty is reported separately (for B-grade reclassification
--      or write-off decision via the existing DamageDisposition flow).
--   3. The damaged amount flows into the per-purchase DamagedGoodsAmount
--      expense (for true-cost calculation on the working qty).
--
-- The existing DamagedItem table (Q3) is a separate per-decision flow that
-- runs AFTER the purchase is saved (user reviews damage, decides write-off
-- vs B-grade reclassification). This new field just records the count
-- received-as-damaged at receive-stock time.
-- =====================================================================

ALTER TABLE purchase_items ADD COLUMN damaged_qty REAL NOT NULL DEFAULT 0;