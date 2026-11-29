BEGIN;

INSERT INTO auth.permissions (id, code, name, description, created_at, updated_at)
VALUES
    (uuid_generate_v7(), 'staff.update', 'Update Staff', 'Update Staff profiles and owned branch assignments.', now(), now()),
    (uuid_generate_v7(), 'staff.deactivate', 'Deactivate Staff', 'Deactivate Staff accounts and revoke active sessions.', now(), now())
ON CONFLICT (code) DO NOTHING;

INSERT INTO auth.role_permissions (role_id, permission_id)
SELECT r.id, p.id
FROM auth.roles r CROSS JOIN auth.permissions p
WHERE r.code = 'BRANCH_OWNER' AND r.is_active AND r.deleted_at IS NULL
  AND p.code IN ('staff.update', 'staff.deactivate')
ON CONFLICT (role_id, permission_id) DO NOTHING;

COMMIT;
