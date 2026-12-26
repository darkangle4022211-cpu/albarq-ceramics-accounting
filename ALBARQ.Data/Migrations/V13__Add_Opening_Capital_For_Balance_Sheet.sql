-- =====================================================================
-- AL-BARQ Desktop — Database Schema v13
-- Phase AW+: Vertical Balance Sheet support.
--
-- Adds Owner's Capital tracking so the proper accounting balance sheet
-- (Assets = Equity + Liabilities) can show real "Owner's Capital" and
-- "Retained Earnings" lines instead of empty placeholders.
--
-- `opening_capital` = the one-time capital the owner put INTO the
-- business at first launch (sets up the "Common Stock" / "Owner's
-- Capital" line on the balance sheet).
--
-- `opening_capital_date` = when this capital was recorded. Optional,
-- used for the audit trail.
-- =====================================================================

INSERT OR IGNORE INTO settings (key, value) VALUES
    ('opening_capital', '0'),
    ('opening_capital_date', '');