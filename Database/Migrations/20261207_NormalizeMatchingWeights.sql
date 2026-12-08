BEGIN;

DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'matching.player_match_preferences'::regclass
          AND conname = 'player_match_preferences_positive_weight_total_check'
    ) THEN
        RETURN;
    END IF;

    ALTER TABLE matching.player_match_preferences
        DROP CONSTRAINT player_match_preferences_weight_total_check,
        DROP CONSTRAINT player_match_preferences_date_weight_check,
        DROP CONSTRAINT player_match_preferences_skill_weight_check,
        DROP CONSTRAINT player_match_preferences_time_weight_check,
        DROP CONSTRAINT player_match_preferences_branch_weight_check,
        DROP CONSTRAINT player_match_preferences_gender_weight_check,
        ALTER COLUMN date_weight DROP DEFAULT,
        ALTER COLUMN skill_weight DROP DEFAULT,
        ALTER COLUMN time_weight DROP DEFAULT,
        ALTER COLUMN branch_weight DROP DEFAULT,
        ALTER COLUMN gender_weight DROP DEFAULT;

    UPDATE matching.player_match_preferences
    SET date_weight = date_weight * 0.1,
        skill_weight = skill_weight * 0.1,
        time_weight = time_weight * 0.1,
        branch_weight = branch_weight * 0.1,
        gender_weight = gender_weight * 0.1;

    ALTER TABLE matching.player_match_preferences
        ADD CONSTRAINT player_match_preferences_date_weight_check CHECK (date_weight BETWEEN 0 AND 10),
        ADD CONSTRAINT player_match_preferences_skill_weight_check CHECK (skill_weight BETWEEN 0 AND 10),
        ADD CONSTRAINT player_match_preferences_time_weight_check CHECK (time_weight BETWEEN 0 AND 10),
        ADD CONSTRAINT player_match_preferences_branch_weight_check CHECK (branch_weight BETWEEN 0 AND 10),
        ADD CONSTRAINT player_match_preferences_gender_weight_check CHECK (gender_weight BETWEEN 0 AND 10),
        ADD CONSTRAINT player_match_preferences_positive_weight_total_check
            CHECK (date_weight + skill_weight + time_weight + branch_weight + gender_weight > 0);
END $$;

COMMIT;
