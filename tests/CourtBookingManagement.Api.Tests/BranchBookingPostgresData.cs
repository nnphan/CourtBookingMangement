namespace CourtBookingManagement.Api.Tests;

internal static class BranchBookingPostgresData
{
    // Minimal projections of the production schemas used by permission resolution and booking reads.
    internal const string Sql = """
        CREATE SCHEMA auth;
        CREATE SCHEMA core;
        CREATE SCHEMA booking;
        CREATE SCHEMA customer;
        CREATE SCHEMA payment;

        CREATE FUNCTION pg_temp.fixture_id(int) RETURNS uuid LANGUAGE sql IMMUTABLE AS
        $$ SELECT ('00000000-0000-0000-0000-' || lpad($1::text, 12, '0'))::uuid $$;

        CREATE TABLE auth.users (id uuid PRIMARY KEY, is_active boolean DEFAULT true, deleted_at timestamptz);
        CREATE TABLE auth.roles (id uuid PRIMARY KEY, code text NOT NULL, is_active boolean DEFAULT true, deleted_at timestamptz);
        CREATE TABLE auth.permissions (id uuid PRIMARY KEY, code text NOT NULL);
        CREATE TABLE auth.role_permissions (role_id uuid, permission_id uuid);
        CREATE TABLE auth.user_roles (user_id uuid, role_id uuid);
        CREATE TABLE auth.branch_user_roles (user_id uuid, branch_id uuid, role_id uuid, is_active boolean, removed_at timestamptz);
        CREATE TABLE core.owners (id uuid PRIMARY KEY, user_id uuid, is_active boolean DEFAULT true, deleted_at timestamptz);
        CREATE TABLE core.branches (id uuid PRIMARY KEY, owner_id uuid, name text, is_active boolean DEFAULT true, deleted_at timestamptz);
        CREATE TABLE core.courts (id uuid PRIMARY KEY, branch_id uuid, name text, court_number int, deleted_at timestamptz);
        CREATE TABLE customer.customers (id uuid PRIMARY KEY, full_name text);
        CREATE TABLE booking.bookings (
            id uuid, created_at timestamptz DEFAULT CURRENT_TIMESTAMP, booking_code text, branch_id uuid,
            customer_id uuid, contact_name text, total_amount numeric, paid_amount numeric, status text,
            payment_method text, is_active boolean DEFAULT true, deleted_at timestamptz,
            PRIMARY KEY (id, created_at)
        );
        CREATE TABLE booking.booking_details (
            id uuid PRIMARY KEY, booking_id uuid, court_id uuid, booking_date date,
            start_time time, end_time time, status text
        );
        CREATE TABLE payment.payments (id uuid PRIMARY KEY, booking_id uuid);
        CREATE TABLE payment.refunds (id uuid PRIMARY KEY, payment_id uuid, processed_at timestamptz);

        INSERT INTO auth.users (id) SELECT pg_temp.fixture_id(n) FROM generate_series(1, 8) n;
        INSERT INTO auth.roles (id, code) VALUES
            (pg_temp.fixture_id(10), 'BRANCH_OWNER'), (pg_temp.fixture_id(11), 'BRANCH_MANAGER'),
            (pg_temp.fixture_id(12), 'STAFF'), (pg_temp.fixture_id(13), 'CUSTOMER');
        INSERT INTO auth.permissions VALUES (pg_temp.fixture_id(20), 'booking.view'), (pg_temp.fixture_id(21), 'branch.view');
        INSERT INTO auth.role_permissions
            SELECT r.id, p.id FROM auth.roles r CROSS JOIN auth.permissions p WHERE r.code <> 'CUSTOMER';
        INSERT INTO auth.user_roles
            SELECT pg_temp.fixture_id(actor), pg_temp.fixture_id(role)
            FROM (VALUES (1, 10), (4, 12), (5, 11), (6, 12), (7, 13), (8, 10)) AS ids(actor, role);
        INSERT INTO auth.branch_user_roles
            SELECT pg_temp.fixture_id(actor), pg_temp.fixture_id(100), pg_temp.fixture_id(role), active, removed
            FROM (VALUES (2, 11, true, NULL::timestamptz), (3, 12, true, NULL),
                (4, 12, true, CURRENT_TIMESTAMP), (5, 11, false, NULL)) AS ids(actor, role, active, removed);
        INSERT INTO core.owners (id, user_id)
            VALUES (pg_temp.fixture_id(30), pg_temp.fixture_id(1)), (pg_temp.fixture_id(31), pg_temp.fixture_id(8));
        INSERT INTO core.branches (id, owner_id, name)
            VALUES (pg_temp.fixture_id(100), pg_temp.fixture_id(30), 'Branch A'),
                   (pg_temp.fixture_id(101), pg_temp.fixture_id(31), 'Branch B');
        INSERT INTO core.courts VALUES
            (pg_temp.fixture_id(110), pg_temp.fixture_id(100), 'Court 1', 1, NULL),
            (pg_temp.fixture_id(111), pg_temp.fixture_id(100), 'Court 2', 2, CURRENT_TIMESTAMP),
            (pg_temp.fixture_id(112), pg_temp.fixture_id(101), 'Other court', 1, NULL);
        INSERT INTO customer.customers VALUES (pg_temp.fixture_id(120), 'Fixture customer');

        INSERT INTO booking.bookings
            (id, booking_code, branch_id, customer_id, total_amount, paid_amount, status, payment_method, deleted_at)
            SELECT pg_temp.fixture_id(id), code, pg_temp.fixture_id(branch), pg_temp.fixture_id(120),
                   total, paid, status, method, deleted
            FROM (VALUES
                (201, 'BK-MULTI', 100, 150000, 0, 'confirmed', 'CASH', NULL::timestamptz),
                (202, 'BK-PARTIAL', 100, 80000, 50000, 'confirmed', 'SEPAY', NULL),
                (203, 'BK-PENDING', 100, 30000, 0, 'pending_payment', 'BankTransfer', NULL),
                (204, 'BK-REFUND', 100, 70000, 70000, 'cancelled', 'CASH', NULL),
                (205, 'BK-PREVIOUS', 100, 20000, 0, 'expired', 'SEPAY', NULL),
                (206, 'BK-OTHER', 101, 88000, 88000, 'completed', 'CASH', NULL),
                (207, 'BK-NEXT-WEEK', 100, 40000, 40000, 'completed', 'CASH', NULL),
                (208, 'BK-DELETED', 100, 99000, 99000, 'completed', 'CASH', CURRENT_TIMESTAMP)
            ) AS rows(id, code, branch, total, paid, status, method, deleted);

        INSERT INTO booking.booking_details
            SELECT pg_temp.fixture_id(id), pg_temp.fixture_id(booking_id), pg_temp.fixture_id(court_id),
                   play_date::date, starts::time, starts::time + interval '1 hour', 'confirmed'
            FROM (VALUES
                (301, 201, 110, '2026-12-01', '08:00'), (302, 201, 111, '2026-12-01', '09:00'),
                (303, 201, 110, '2026-12-02', '08:00'), (304, 202, 110, '2026-12-01', '10:00'),
                (305, 203, 110, '2026-12-01', '11:00'), (306, 204, 110, '2026-12-01', '12:00'),
                (307, 205, 110, '2026-11-30', '08:00'), (308, 206, 112, '2026-12-01', '08:00'),
                (309, 207, 110, '2026-12-07', '08:00'), (310, 208, 110, '2026-12-01', '08:00')
            ) AS rows(id, booking_id, court_id, play_date, starts);
        INSERT INTO payment.payments VALUES (pg_temp.fixture_id(400), pg_temp.fixture_id(204));
        INSERT INTO payment.refunds VALUES (pg_temp.fixture_id(401), pg_temp.fixture_id(400), CURRENT_TIMESTAMP);
        """;
}
