BEGIN;

CREATE TABLE IF NOT EXISTS auth.password_recoveries (
    user_id uuid PRIMARY KEY REFERENCES auth.users(id) ON DELETE CASCADE,
    phone_number varchar(20) NOT NULL,
    temporary_hash bytea NOT NULL,
    password_version bytea NOT NULL,
    ticket_hash bytea UNIQUE,
    expires_at timestamptz NOT NULL,
    requested_at timestamptz NOT NULL DEFAULT now(),
    daily_count integer NOT NULL DEFAULT 1 CHECK (daily_count BETWEEN 1 AND 5)
);

COMMIT;
