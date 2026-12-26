-- Phase BI Plus v18: add ShopName + ShopAddress to customers table
-- The client's voice message asked for customer fields: "customer's mobile
-- number, name, shop name". ShopName is the business the customer runs
-- (where they sell the stuff they buy from us). Separate from the personal
-- Name field, which is the person we're billing.

ALTER TABLE customers ADD COLUMN shop_name TEXT;
ALTER TABLE customers ADD COLUMN shop_address TEXT;