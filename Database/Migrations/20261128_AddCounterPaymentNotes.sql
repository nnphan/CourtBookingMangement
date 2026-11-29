BEGIN;
ALTER TABLE payment.payments ADD COLUMN IF NOT EXISTS notes varchar(500);
COMMIT;
