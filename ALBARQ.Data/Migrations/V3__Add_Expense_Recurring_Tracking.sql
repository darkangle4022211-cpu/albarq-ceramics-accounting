-- V3__Add_Expense_Recurring_Tracking.sql
-- FR-EXP-004: recurring expenses (rent, salary, utilities) auto-post on schedule.
-- Track last-processed date per recurring expense so we don't double-post.
ALTER TABLE expenses ADD COLUMN last_processed_date TEXT;
CREATE INDEX IF NOT EXISTS idx_expenses_recurring ON expenses(is_recurring) WHERE is_recurring = 1;
