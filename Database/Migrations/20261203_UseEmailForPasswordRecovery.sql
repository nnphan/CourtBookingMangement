BEGIN;
UPDATE auth.password_recoveries SET expires_at = now(), ticket_hash = NULL;
ALTER TABLE auth.password_recoveries RENAME COLUMN phone_number TO email;
ALTER TABLE auth.password_recoveries ALTER COLUMN email TYPE varchar(255);
COMMIT;
