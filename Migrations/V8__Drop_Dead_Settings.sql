-- V8__Drop_Dead_Settings.sql
-- Phase B4: cleanup migration.
--
-- v1.0 seeded a setting called `default_business_unit` (line 384 of V1).
-- The active code path has read `active_business_unit` since Phase B1, so
-- `default_business_unit` is dead data on every existing install. Drop it
-- to remove a confusing "two settings, which one wins?" footgun for the user
-- (and any future developer reading the settings table).
--
-- Idempotent: if a fresh install doesn't have the row, the DELETE simply
-- matches zero rows. Safe to run on every DB.

DELETE FROM settings WHERE key = 'default_business_unit';