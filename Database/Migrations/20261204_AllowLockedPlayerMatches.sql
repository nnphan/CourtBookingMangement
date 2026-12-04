BEGIN;
ALTER TABLE matching.player_matches
    DROP CONSTRAINT ck_player_matches_new_status,
    ADD CONSTRAINT ck_player_matches_new_status
        CHECK (status IN ('DRAFT', 'OPEN', 'LOCKED', 'FULL', 'STARTED', 'COMPLETED', 'CANCELLED', 'EXPIRED'));
COMMIT;
