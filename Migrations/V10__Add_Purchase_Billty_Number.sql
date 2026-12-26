-- ============================================================
-- V10: Add billty_number to purchases
-- Phase B14: "Billty" (بِلٹی) is the driver's freight receipt —
-- the small chit the truck driver hands over when goods are
-- delivered. It's the cross-reference between the supplier's
-- bill and the truck that physically carried the goods. Every
-- Pakistani ceramics + sanitary business tracks these; without
-- one on file you can't reconcile a delivery against a complaint.
-- ============================================================

ALTER TABLE purchases ADD COLUMN billty_number TEXT;
