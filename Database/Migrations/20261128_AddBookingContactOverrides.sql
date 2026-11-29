BEGIN;
ALTER TABLE booking.bookings
    ADD COLUMN IF NOT EXISTS contact_name varchar(100),
    ADD COLUMN IF NOT EXISTS contact_phone varchar(20);
COMMIT;
