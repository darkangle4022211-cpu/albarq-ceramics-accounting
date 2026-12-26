-- V9__Drop_Stock_Transfers.sql
-- Phase B5+: the manual A↔B Transfer feature has been removed from the UI and the
-- repository layer (no more StockTransferRepository, no TransferAtoB, no nav
-- button). The Q5 invariant ("B-grade cost = A-grade cost") is still locked but
-- is now enforced exclusively through IItemRepository.SetGradeCost when the
-- damaged-goods flow writes B-grade stock (PurchaseRepository.Insert handles
-- damaged_items with disposition_id = BGrade).
--
-- This migration drops the now-dead stock_transfers table. Q5 audit trail now
-- lives in stock_history (one row per A-out and one per B-in for every
-- damaged reclassification).
--
-- Idempotent: IF EXISTS guard means a fresh install that somehow doesn't have
-- the table (shouldn't happen, V1 creates it) won't fail this migration.

DROP TABLE IF EXISTS stock_transfers;