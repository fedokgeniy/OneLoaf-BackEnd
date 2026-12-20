-- Corrections of the data layer found in the final review.

-- 1. A date in the time zone of the kitchen for any moment (fn_kitchen_today is the same for now()).
CREATE FUNCTION fn_kitchen_date(p_owner_id uuid, p_at timestamptz)
RETURNS date
LANGUAGE sql
STABLE
AS $$
    SELECT (p_at AT TIME ZONE COALESCE((SELECT k.time_zone FROM kitchen_settings k WHERE k.user_id = p_owner_id), 'UTC'))::date;
$$;

COMMENT ON FUNCTION fn_kitchen_date(uuid, timestamptz) IS 'Date of a moment in the time zone of the kitchen of a user; UTC without kitchen settings.';

GRANT EXECUTE ON FUNCTION fn_kitchen_date(uuid, timestamptz) TO app_read;

-- 2. The history record takes the local date of the kitchen and the cost of the batch as it was baked:
--    with reduced ingredients (ingredient_scale < 1) the ingredient lines shrink, as in the plan of the batch.
CREATE OR REPLACE FUNCTION fn_create_bake_record(p_batch_id uuid)
RETURNS uuid
LANGUAGE plpgsql
AS $$
DECLARE
    b         batches%ROWTYPE;
    v_id      uuid;
    v_date    date;
    v_minor   integer;
    v_loss    numeric;
BEGIN
    SELECT * INTO b FROM batches WHERE id = p_batch_id;
    v_date := fn_kitchen_date(b.owner_id, coalesce(b.completed_at, now()));
    SELECT minor_units INTO v_minor FROM currencies WHERE code = b.currency;
    SELECT coalesce(loss_rate_percent, 0) INTO v_loss FROM kitchen_settings WHERE user_id = b.owner_id;

    INSERT INTO bake_records (owner_id, batch_id, baked_on, total_loaves, total_cost, currency)
    VALUES (b.owner_id, b.id, v_date, 0, NULL, b.currency)
    ON CONFLICT (batch_id) DO NOTHING
    RETURNING id INTO v_id;
    IF v_id IS NULL THEN
        RETURN (SELECT id FROM bake_records WHERE batch_id = p_batch_id);
    END IF;

    INSERT INTO bake_record_items (bake_record_id, recipe_id, recipe_title, loaves, cost)
    SELECT v_id, bi.recipe_id, h.title, bi.loaves,
           CASE WHEN b.ingredient_scale = 1 THEN
               (SELECT c.amount FROM fn_recipe_cost(bi.recipe_id, bi.loaves, v_date) c
                WHERE c.line_type = 'total' AND c.is_complete AND c.currency = b.currency)
           ELSE
               -- the same rule as sp_build_batch_plan: only the ingredients shrink with the batch
               (SELECT CASE WHEN a.complete AND a.currency = b.currency
                            THEN a.subtotal + round(a.subtotal * coalesce(v_loss, 0) / 100, v_minor) END
                FROM (SELECT coalesce(sum(CASE WHEN c.line_type = 'ingredient' THEN round(c.amount * b.ingredient_scale, v_minor)
                                               ELSE c.amount END) FILTER (WHERE c.line_type NOT IN ('loss', 'total')), 0) AS subtotal,
                             bool_and(c.is_complete) AS complete,
                             max(c.currency) FILTER (WHERE c.line_type = 'total') AS currency
                      FROM fn_recipe_cost(bi.recipe_id, bi.loaves, v_date) c) a)
           END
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

-- 3. Feedings: stock movements, the price of the starter and the feeding cost use the local date of the kitchen.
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
    SELECT i.id, 'starter_feeding', -round(x.grams / u.factor_to_base, 3), fn_kitchen_date(s.owner_id, NEW.fed_at), NEW.id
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
                    fn_kitchen_date(s.owner_id, NEW.fed_at))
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
            VALUES (s.ingredient_id, 'starter_refed', -v_left, fn_kitchen_date(s.owner_id, NEW.fed_at), NEW.id);
        END IF;

        v_at := coalesce(NEW.expected_peak_at, NEW.fed_at);
        v_ripe := round((NEW.flour_g + NEW.water_g + coalesce(NEW.starter_kept_g, 0)) * s.usable_share / v_factor, 3);
        IF v_ripe > 0 THEN
            INSERT INTO stock_movements (ingredient_id, movement_type, quantity, occurred_on, feeding_id, available_at)
            VALUES (s.ingredient_id, 'starter_ripened', v_ripe, fn_kitchen_date(s.owner_id, v_at), NEW.id, v_at);
        END IF;
    END IF;
    RETURN NEW;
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
    v_date := fn_kitchen_date(s.owner_id, f.fed_at);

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

-- 4. A feeding entered for an earlier time no longer cancels the reminder of the latest feeding.
CREATE OR REPLACE FUNCTION trg_starter_feedings_schedule_after()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    s starters%ROWTYPE;
BEGIN
    SELECT * INTO s FROM starters WHERE id = NEW.starter_id;

    -- A feeding logged afterwards for an earlier time leaves the reminder of the latest feeding alone.
    IF NEW.fed_at < (SELECT max(fed_at) FROM starter_feedings WHERE starter_id = NEW.starter_id) THEN
        RETURN NULL;
    END IF;

    UPDATE reminders
    SET status = 'cancelled'
    WHERE starter_id = NEW.starter_id AND kind = 'starter_feeding' AND status = 'scheduled';

    IF s.is_active AND NEW.next_feeding_at > now() THEN
        INSERT INTO reminders (owner_id, kind, starter_id, due_at, channel, status, message, attempts)
        VALUES (s.owner_id, 'starter_feeding', s.id, NEW.next_feeding_at, 'push', 'scheduled',
                format('Time to feed starter "%s"', s.name), 0);
    END IF;
    RETURN NULL;
END;
$$;

-- 5. Deleting an account removes its kitchen equipment as well.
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
    DELETE FROM kitchen_equipment  WHERE owner_id = p_user_id;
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

-- 6. Skipping a stage goes through the database like starting and completing one: the stage must still be pending,
--    the next stages start, and a batch whose last open stage was skipped is completed.
CREATE PROCEDURE sp_skip_batch_stage(p_stage_id uuid, p_at timestamptz, p_note text DEFAULT NULL)
LANGUAGE plpgsql
AS $$
DECLARE
    st batch_stages%ROWTYPE;
    b  batches%ROWTYPE;
BEGIN
    SELECT bt.* INTO b
    FROM batch_stages bs
    JOIN batch_items bi ON bi.id = bs.batch_item_id
    JOIN batches bt ON bt.id = bi.batch_id
    WHERE bs.id = p_stage_id
    FOR UPDATE OF bt;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Stage % not found', p_stage_id USING ERRCODE = 'P0002';
    END IF;

    SELECT * INTO st FROM batch_stages WHERE id = p_stage_id FOR UPDATE;
    IF b.status NOT IN ('planned', 'in_progress') OR st.status <> 'pending' THEN
        RAISE EXCEPTION 'Only a pending stage of an open batch can be skipped' USING ERRCODE = '55000';
    END IF;

    UPDATE batch_stages SET status = 'skipped', note = coalesce(p_note, note) WHERE id = p_stage_id;

    CALL sp_start_ready_stages(b.owner_id, p_at, false);

    IF b.status = 'in_progress'
       AND NOT EXISTS (SELECT 1 FROM batch_stages bs JOIN batch_items bi ON bi.id = bs.batch_item_id
                       WHERE bi.batch_id = b.id AND bs.status IN ('pending', 'running')) THEN
        UPDATE batches SET status = 'done', completed_at = p_at, paused_at = NULL WHERE id = b.id;
    END IF;

    CALL sp_schedule_equipment(b.owner_id);
END;
$$;

COMMENT ON PROCEDURE sp_skip_batch_stage(uuid, timestamptz, text) IS
    'Skips a pending stage, starts the stages that became ready and completes the batch when no stage is left open (US-23).';

-- 7. Kneading figures of a batch per recipe: the loaves of the same recipe are merged and the ingredient scale
--    of the batch is applied, as in the plan of the batch.
CREATE FUNCTION fn_batch_kneading_figures(p_batch_id uuid)
RETURNS TABLE (recipe_id uuid, dough_weight_g numeric, kneading_cycles integer, starter_amount_g numeric)
LANGUAGE sql
STABLE
AS $$
    SELECT g.recipe_id,
           d.dough,
           CASE WHEN EXISTS (SELECT 1 FROM kitchen_equipment ke WHERE ke.owner_id = b.owner_id AND ke.kind = 'mixer')
                THEN greatest(1, (SELECT count(*) FROM fn_equipment_loads(b.owner_id, 'mixer', d.dough)))::int
           END,
           fn_starter_amount_g(g.recipe_id, g.loaves) * b.ingredient_scale
    FROM batches b
    JOIN (SELECT bi.batch_id, bi.recipe_id, sum(bi.loaves)::int AS loaves
          FROM batch_items bi GROUP BY bi.batch_id, bi.recipe_id) g ON g.batch_id = b.id
    CROSS JOIN LATERAL (SELECT fn_dough_weight_g(g.recipe_id, g.loaves) * b.ingredient_scale AS dough) d
    WHERE b.id = p_batch_id;
$$;

COMMENT ON FUNCTION fn_batch_kneading_figures(uuid) IS
    'Dough weight, kneading cycles and starter amount per recipe of a batch, for the merged loaves and the ingredient scale of the batch (US-22).';

GRANT EXECUTE ON FUNCTION fn_batch_kneading_figures(uuid) TO app_read;
