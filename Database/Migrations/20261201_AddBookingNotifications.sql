BEGIN;
CREATE SCHEMA IF NOT EXISTS notification;

INSERT INTO auth.permissions (id, code, name, description, created_at, updated_at)
VALUES
    (gen_random_uuid(), 'notification.view', 'View booking notifications', 'Read the operational inbox.', now(), now()),
    (gen_random_uuid(), 'notification.mark-read', 'Mark booking notifications read', 'Update read state in the operational inbox.', now(), now()),
    (gen_random_uuid(), 'notification.manage-own', 'Manage own notification inbox', 'Mark the current inbox as read.', now(), now())
ON CONFLICT (code) DO NOTHING;

INSERT INTO auth.role_permissions (role_id, permission_id)
SELECT r.id, p.id FROM auth.roles r CROSS JOIN auth.permissions p
WHERE r.code IN ('BRANCH_OWNER', 'BRANCH_MANAGER', 'STAFF')
  AND r.is_active AND r.deleted_at IS NULL
  AND p.code IN ('notification.view', 'notification.mark-read', 'notification.manage-own')
ON CONFLICT (role_id, permission_id) DO NOTHING;

CREATE OR REPLACE FUNCTION notification.branch_recipients(target_branch uuid, permission_code text)
RETURNS TABLE(user_id uuid) LANGUAGE sql STABLE AS $$
    WITH assignments AS (
        SELECT a.user_id, a.role_id
        FROM auth.branch_user_roles a
        JOIN auth.roles r ON r.id = a.role_id
        WHERE a.branch_id = target_branch AND a.is_active AND a.removed_at IS NULL
          AND r.code IN ('BRANCH_OWNER', 'BRANCH_MANAGER', 'STAFF')
        UNION
        SELECT o.user_id, r.id
        FROM core.branches b
        JOIN core.owners o ON o.id = b.owner_id AND o.is_active AND o.deleted_at IS NULL
        JOIN auth.roles r ON r.code = 'BRANCH_OWNER'
        WHERE b.id = target_branch
    )
    SELECT DISTINCT a.user_id
    FROM assignments a
    JOIN core.branches b ON b.id = target_branch AND b.is_active AND b.deleted_at IS NULL
    JOIN auth.users u ON u.id = a.user_id AND u.is_active AND u.deleted_at IS NULL
    JOIN auth.roles r ON r.id = a.role_id AND r.is_active AND r.deleted_at IS NULL
    JOIN auth.role_permissions rp ON rp.role_id = a.role_id
    JOIN auth.permissions p ON p.id = rp.permission_id AND p.code = permission_code;
$$;

CREATE TABLE IF NOT EXISTS notification.booking_confirmed_outbox (
    booking_id uuid PRIMARY KEY REFERENCES booking.bookings(id),
    occurred_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    retry_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    published_at timestamptz NULL
);
CREATE INDEX IF NOT EXISTS ix_booking_outbox_pending
    ON notification.booking_confirmed_outbox (retry_at, occurred_at) WHERE published_at IS NULL;

CREATE TABLE IF NOT EXISTS notification.notifications (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    type varchar(50) NOT NULL CHECK (type = 'BOOKING_CONFIRMED'),
    branch_id uuid NOT NULL REFERENCES core.branches(id),
    booking_id uuid NOT NULL REFERENCES booking.bookings(id),
    title varchar(200) NOT NULL,
    message text NOT NULL,
    data jsonb NOT NULL,
    occurred_at timestamptz NOT NULL,
    UNIQUE(type, booking_id)
);
CREATE INDEX IF NOT EXISTS ix_booking_notifications_branch_date
    ON notification.notifications (branch_id, occurred_at DESC, id);
CREATE TABLE IF NOT EXISTS notification.notification_recipients (
    notification_id uuid NOT NULL REFERENCES notification.notifications(id) ON DELETE CASCADE,
    recipient_user_id uuid NOT NULL REFERENCES auth.users(id),
    read_at timestamptz NULL,
    PRIMARY KEY (notification_id, recipient_user_id)
);
CREATE INDEX IF NOT EXISTS ix_booking_notification_inbox
    ON notification.notification_recipients (recipient_user_id, notification_id);
CREATE INDEX IF NOT EXISTS ix_booking_notification_unread
    ON notification.notification_recipients (recipient_user_id, notification_id) WHERE read_at IS NULL;

CREATE OR REPLACE FUNCTION notification.capture_booking_confirmed()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF lower(NEW.status) = 'confirmed' THEN
        IF TG_OP = 'INSERT' OR lower(OLD.status) IS DISTINCT FROM 'confirmed' THEN
            INSERT INTO notification.booking_confirmed_outbox(booking_id, occurred_at)
            VALUES (NEW.id, clock_timestamp()) ON CONFLICT (booking_id) DO NOTHING;
        END IF;
    END IF;
    RETURN NEW;
END;
$$;
DROP TRIGGER IF EXISTS booking_confirmed_outbox ON booking.bookings;
CREATE TRIGGER booking_confirmed_outbox AFTER INSERT OR UPDATE OF status ON booking.bookings
FOR EACH ROW EXECUTE FUNCTION notification.capture_booking_confirmed();

COMMIT;
