-- Accounts that existed before e-mail confirmation was introduced keep working: they count as confirmed.
UPDATE users SET email_confirmed_at = created_at WHERE email_confirmed_at IS NULL;

-- The one-time links are personal data of the account; an anonymized account has no confirmed address.
CREATE OR REPLACE PROCEDURE sp_anonymize_user(p_user_id uuid)
LANGUAGE plpgsql
AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM users WHERE id = p_user_id) THEN
        RAISE EXCEPTION 'User % not found', p_user_id USING ERRCODE = 'P0002';
    END IF;

    DELETE FROM account_tokens     WHERE user_id = p_user_id;
    DELETE FROM refresh_tokens     WHERE user_id = p_user_id;
    DELETE FROM push_subscriptions WHERE user_id = p_user_id;
    DELETE FROM chat_conversations WHERE owner_id = p_user_id;
    DELETE FROM reminders          WHERE owner_id = p_user_id;
    DELETE FROM bake_records       WHERE owner_id = p_user_id;
    DELETE FROM batches            WHERE owner_id = p_user_id;
    DELETE FROM starters           WHERE owner_id = p_user_id;
    DELETE FROM recipes            WHERE owner_id = p_user_id;
    DELETE FROM ingredients        WHERE owner_id = p_user_id;
    DELETE FROM flours             WHERE owner_id = p_user_id;
    DELETE FROM kitchen_equipment  WHERE owner_id = p_user_id;
    DELETE FROM kitchen_settings   WHERE user_id  = p_user_id;

    UPDATE users
    SET email              = 'anonymized-' || id || '@anonymized.invalid',
        normalized_email   = upper('anonymized-' || id || '@anonymized.invalid'),
        display_name       = 'Anonymous baker',
        password_hash      = fn_random_disabled_password_hash(),
        role               = 'user',
        last_login_at      = NULL,
        email_confirmed_at = NULL
    WHERE id = p_user_id;
END;
$$;

COMMENT ON PROCEDURE sp_anonymize_user(uuid) IS
    'Removes personal data, sessions, one-time links and the private workspace of a user, keeps public contributions as "Anonymous baker" (GDPR).';
