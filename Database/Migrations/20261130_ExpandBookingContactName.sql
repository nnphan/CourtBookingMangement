BEGIN;

ALTER TABLE booking.bookings
    ALTER COLUMN contact_name TYPE varchar(150);

COMMIT;
