BEGIN;

DO $$
DECLARE
    old_total_constraint text;
BEGIN
    IF EXISTS (
        SELECT 1 FROM information_schema.columns
        WHERE table_schema = 'matching' AND table_name = 'player_match_preferences'
          AND column_name = 'date_weight'
    ) THEN
        RETURN;
    END IF;

    SELECT conname INTO STRICT old_total_constraint
    FROM pg_constraint
    WHERE conrelid = 'matching.player_match_preferences'::regclass AND contype = 'c'
      AND pg_get_constraintdef(oid) LIKE '%skill_weight + time_weight%'
      AND pg_get_constraintdef(oid) LIKE '%branch_weight%gender_weight%';

    EXECUTE format('ALTER TABLE matching.player_match_preferences DROP CONSTRAINT %I', old_total_constraint);

    ALTER TABLE matching.player_match_preferences
        ADD COLUMN date_weight numeric NOT NULL DEFAULT 0 CHECK (date_weight BETWEEN 0 AND 100);

    UPDATE matching.player_match_preferences
    SET date_weight = 20, skill_weight = 20, time_weight = 20, branch_weight = 20, gender_weight = 20
    WHERE (skill_weight, time_weight, branch_weight, gender_weight) IN ((40, 30, 20, 10), (50, 20, 20, 10));

    ALTER TABLE matching.player_match_preferences
        ALTER COLUMN date_weight SET DEFAULT 20,
        ALTER COLUMN skill_weight SET DEFAULT 20,
        ALTER COLUMN time_weight SET DEFAULT 20,
        ALTER COLUMN branch_weight SET DEFAULT 20,
        ALTER COLUMN gender_weight SET DEFAULT 20,
        ADD CONSTRAINT player_match_preferences_weight_total_check
            CHECK (date_weight + skill_weight + time_weight + branch_weight + gender_weight = 100);
END $$;

COMMIT;

