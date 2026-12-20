-- Restores the definitions that were in force before the corrections.
DROP FUNCTION fn_batch_kneading_figures(uuid);
DROP PROCEDURE sp_skip_batch_stage(uuid, timestamptz, text);

CREATE OR REPLACE PROCEDURE sp_anonymize_user(p_user_id uuid)
LANGUAGE plpgsql
AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM users WHERE id = p_user_id) THEN
        RAISE EXCEPTION 'User % not found', p_user_id USING ERRCODE = 'P0002';
    END IF;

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
    DELETE FROM kitchen_settings   WHERE user_id  = p_user_id;

    UPDATE users
    SET email            = 'anonymized-' || id || '@anonymized.invalid',
        normalized_email = upper('anonymized-' || id || '@anonymized.invalid'),
        display_name     = 'Anonymous baker',
        password_hash    = fn_random_disabled_password_hash(),
        role             = 'user',
        last_login_at    = NULL
    WHERE id = p_user_id;
END;
$$;

CREATE OR REPLACE FUNCTION trg_starter_feedings_schedule_after()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    s starters%ROWTYPE;
BEGIN
    SELECT * INTO s FROM starters WHERE id = NEW.starter_id;

    UPDATE reminders
    SET status = 'cancelled'
    WHERE starter_id = NEW.starter_id AND kind = 'starter_feeding' AND status = 'scheduled';

    IF s.is_active AND NEW.next_feeding_at > now()
       AND NEW.fed_at = (SELECT max(fed_at) FROM starter_feedings WHERE starter_id = NEW.starter_id) THEN
        INSERT INTO reminders (owner_id, kind, starter_id, due_at, channel, status, message, attempts)
        VALUES (s.owner_id, 'starter_feeding', s.id, NEW.next_feeding_at, 'push', 'scheduled',
                format('Time to feed starter "%s"', s.name), 0);
    END IF;
    RETURN NULL;
END;
$$;

CREATE OR REPLACE FUNCTION fn_starter_feeding_cost(p_feeding_id uuid)
RETURNS numeric
LANGUAGE plpgsql STABLE STRICT
AS $$
DECLARE
    f          starter_feedings%ROWTYPE;
    s          starters%ROWTYPE;
    v_currency character(3);
    v_date     date;
    v_cost     numeric := 0;
    v_mass     numeric;
    v_factor   numeric;
    x          record;
    pr         record;
BEGIN
    SELECT * INTO f FROM starter_feedings WHERE id = p_feeding_id;
    IF NOT FOUND OR f.flour_ingredient_id IS NULL OR f.flour_g <= 0 THEN
        RETURN NULL;
    END IF;
    SELECT * INTO s FROM starters WHERE id = f.starter_id;
    v_currency := coalesce((SELECT ks.currency FROM kitchen_settings ks WHERE ks.user_id = s.owner_id), 'EUR');
    v_date := (f.fed_at AT TIME ZONE 'UTC')::date;

    FOR x IN
        SELECT v.ingredient_id, v.grams
        FROM (VALUES (f.flour_ingredient_id, f.flour_g), (f.water_ingredient_id, f.water_g)) AS v(ingredient_id, grams)
        WHERE v.ingredient_id IS NOT NULL AND v.grams > 0
    LOOP
        SELECT u.factor_to_base INTO v_factor
        FROM ingredients i JOIN units u ON u.code = i.unit_code
        WHERE i.id = x.ingredient_id AND u.dimension IN ('mass', 'volume');
        IF NOT FOUND THEN
            RETURN NULL;
        END IF;
        SELECT * INTO pr FROM fn_price_on_date(x.ingredient_id, v_date);
        IF NOT FOUND OR pr.currency <> v_currency THEN
            RETURN NULL;
        END IF;
        v_cost := v_cost + x.grams / v_factor * pr.price / pr.per_quantity;
    END LOOP;

    v_mass := f.flour_g + f.water_g;
    IF coalesce(f.starter_kept_g, 0) > 0 THEN
        SELECT u.factor_to_base INTO v_factor
        FROM ingredients i JOIN units u ON u.code = i.unit_code
        WHERE i.id = s.ingredient_id AND u.dimension = 'mass';
        SELECT * INTO pr FROM fn_price_on_date(s.ingredient_id, v_date);
        IF FOUND AND v_factor IS NOT NULL AND pr.currency = v_currency THEN
            v_cost := v_cost + f.starter_kept_g / v_factor * pr.price / pr.per_quantity;
            v_mass := v_mass + f.starter_kept_g;
        END IF;
    END IF;
    RETURN v_cost / v_mass;
END;
$$;

CREATE OR REPLACE FUNCTION trg_starter_feedings_stock()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    s        starters%ROWTYPE;
    v_factor numeric;
    v_track  boolean;
    v_mass   boolean;
    v_latest boolean;
    v_left   numeric;
    v_ripe   numeric;
    v_at     timestamptz;
    v_cost   numeric;
BEGIN
    SELECT * INTO s FROM starters WHERE id = NEW.starter_id;

    INSERT INTO stock_movements (ingredient_id, movement_type, quantity, occurred_on, feeding_id)
    SELECT i.id, 'starter_feeding', -round(x.grams / u.factor_to_base, 3), (NEW.fed_at AT TIME ZONE 'UTC')::date, NEW.id
    FROM (VALUES (NEW.flour_ingredient_id, NEW.flour_g), (NEW.water_ingredient_id, NEW.water_g)) AS x(ingredient_id, grams)
    JOIN ingredients i ON i.id = x.ingredient_id
    JOIN units u ON u.code = i.unit_code
    WHERE i.track_stock
      AND u.dimension IN ('mass', 'volume')
      AND round(x.grams / u.factor_to_base, 3) > 0;

    SELECT u.factor_to_base, i.track_stock, u.dimension = 'mass' INTO v_factor, v_track, v_mass
    FROM ingredients i JOIN units u ON u.code = i.unit_code
    WHERE i.id = s.ingredient_id;

    -- Only the latest feeding moves the starter stock and sets its price: a feeding logged afterwards for an
    -- earlier time does not.
    v_latest := NEW.fed_at >= (SELECT max(fed_at) FROM starter_feedings WHERE starter_id = NEW.starter_id);

    IF v_latest AND v_mass THEN
        v_cost := fn_starter_feeding_cost(NEW.id);
        IF v_cost IS NOT NULL THEN
            INSERT INTO ingredient_prices (ingredient_id, price, per_quantity, currency, effective_from)
            VALUES (s.ingredient_id, round(v_cost * 1000, 4), round(1000 / v_factor, 3),
                    coalesce((SELECT ks.currency FROM kitchen_settings ks WHERE ks.user_id = s.owner_id), 'EUR'),
                    (NEW.fed_at AT TIME ZONE 'UTC')::date)
            ON CONFLICT (ingredient_id, effective_from)
            DO UPDATE SET price = EXCLUDED.price, per_quantity = EXCLUDED.per_quantity, currency = EXCLUDED.currency;
        END IF;
    END IF;

    IF v_latest AND v_mass AND v_track THEN
        -- starter of the previous feeding that has not ripened yet never reaches the stock
        DELETE FROM stock_movements
        WHERE ingredient_id = s.ingredient_id AND movement_type = 'starter_ripened' AND available_at > NEW.fed_at;

        v_left := fn_stock_balance_at(s.ingredient_id, NEW.fed_at);
        IF v_left > 0 THEN
            INSERT INTO stock_movements (ingredient_id, movement_type, quantity, occurred_on, feeding_id)
            VALUES (s.ingredient_id, 'starter_refed', -v_left, (NEW.fed_at AT TIME ZONE 'UTC')::date, NEW.id);
        END IF;

        v_at := coalesce(NEW.expected_peak_at, NEW.fed_at);
        v_ripe := round((NEW.flour_g + NEW.water_g + coalesce(NEW.starter_kept_g, 0)) * s.usable_share / v_factor, 3);
        IF v_ripe > 0 THEN
            INSERT INTO stock_movements (ingredient_id, movement_type, quantity, occurred_on, feeding_id, available_at)
            VALUES (s.ingredient_id, 'starter_ripened', v_ripe, (v_at AT TIME ZONE 'UTC')::date, NEW.id, v_at);
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

CREATE OR REPLACE FUNCTION fn_create_bake_record(p_batch_id uuid)
RETURNS uuid
LANGUAGE plpgsql
AS $$
DECLARE
    b         batches%ROWTYPE;
    v_id      uuid;
    v_date    date;
BEGIN
    SELECT * INTO b FROM batches WHERE id = p_batch_id;
    v_date := coalesce(b.completed_at, now())::date;

    INSERT INTO bake_records (owner_id, batch_id, baked_on, total_loaves, total_cost, currency)
    VALUES (b.owner_id, b.id, v_date, 0, NULL, b.currency)
    ON CONFLICT (batch_id) DO NOTHING
    RETURNING id INTO v_id;
    IF v_id IS NULL THEN
        RETURN (SELECT id FROM bake_records WHERE batch_id = p_batch_id);
    END IF;

    INSERT INTO bake_record_items (bake_record_id, recipe_id, recipe_title, loaves, cost)
    SELECT v_id, bi.recipe_id, h.title, bi.loaves,
           (SELECT c.amount FROM fn_recipe_cost(bi.recipe_id, bi.loaves, v_date) c
            WHERE c.line_type = 'total' AND c.is_complete AND c.currency = b.currency)
    FROM batch_items bi
    CROSS JOIN LATERAL fn_recipe_effective_header(bi.recipe_id) h
    WHERE bi.batch_id = p_batch_id
    ORDER BY bi.sort_order;

    -- total_loaves and total_cost are a snapshot of the items (see docs/db/design.md, denormalization)
    UPDATE bake_records r
    SET total_loaves = s.loaves,
        total_cost   = CASE WHEN s.missing = 0 THEN s.cost END
    FROM (SELECT coalesce(sum(loaves), 0) AS loaves, sum(cost) AS cost, count(*) FILTER (WHERE cost IS NULL) AS missing
          FROM bake_record_items WHERE bake_record_id = v_id) s
    WHERE r.id = v_id;
    RETURN v_id;
END;
$$;

DROP FUNCTION fn_kitchen_date(uuid, timestamptz);
