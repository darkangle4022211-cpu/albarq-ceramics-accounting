-- V2__Add_Expense_IsDeleted.sql
-- Q-locked rule: delete must be reversible (JSON backup in trash folder).
-- Add is_deleted flag so soft-deleted expenses can be filtered out of reports.
ALTER TABLE expenses ADD COLUMN is_deleted INTEGER NOT NULL DEFAULT 0;
CREATE INDEX IF NOT EXISTS idx_expenses_active ON expenses(is_deleted);
