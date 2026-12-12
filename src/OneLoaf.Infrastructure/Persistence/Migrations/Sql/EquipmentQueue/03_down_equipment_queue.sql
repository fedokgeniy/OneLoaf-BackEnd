-- Used by the Down method of EquipmentQueue: the single oven and mixer go back to kitchen_settings and the routines
-- return to their previous versions.

UPDATE kitchen_settings ks
SET oven_capacity_loaves = o.capacity_loaves,
    oven_power_kw        = o.power_kw
FROM (SELECT DISTINCT ON (owner_id) owner_id, capacity_loaves, power_kw
      FROM kitchen_equipment WHERE kind = 'oven' ORDER BY owner_id, sort_order, id) o
WHERE o.owner_id = ks.user_id;

UPDATE kitchen_settings ks
SET mixer_bowl_capacity_kg = m.bowl_capacity_kg
FROM (SELECT DISTINCT ON (owner_id) owner_id, bowl_capacity_kg
      FROM kitchen_equipment WHERE kind = 'mixer' ORDER BY owner_id, sort_order, id) m
WHERE m.owner_id = ks.user_id;

DELETE FROM reminders WHERE kind = 'oven_preheat';

REVOKE SELECT ON kitchen_equipment FROM app_read;

DROP PROCEDURE IF EXISTS sp_replan_planned_batches(uuid);
DROP PROCEDURE IF EXISTS sp_start_ready_stages(uuid, timestamptz, boolean);
DROP PROCEDURE IF EXISTS sp_begin_batch_stage(uuid, timestamptz, uuid, boolean);
DROP PROCEDURE IF EXISTS sp_schedule_equipment(uuid);

CREATE OR REPLACE FUNCTION fn_kneading_cycles(p_recipe_id uuid, p_loaves integer)
RETURNS integer
LANGUAGE sql STABLE STRICT
AS $$
    SELECT CASE
               WHEN ks.mixer_bowl_capacity_kg IS NULL THEN NULL
               ELSE greatest(1, ceil(fn_dough_weight_g(p_recipe_id, p_loaves) / (ks.mixer_bowl_capacity_kg * 1000)))::int
           END
    FROM recipes r
    LEFT JOIN kitchen_settings ks ON ks.user_id = r.owner_id
    WHERE r.id = p_recipe_id;
$$;
CREATE OR REPLACE FUNCTION fn_recipe_cost(p_recipe_id uuid, p_loaves integer, p_as_of date)
RETURNS TABLE (
    line_no       integer,
    line_type     text,
    ingredient_id uuid,
    description   text,
    quantity      numeric,
    unit_code     text,
    unit_price    numeric,
    amount        numeric,
    currency      character(3),
    is_complete   boolean
)
LANGUAGE plpgsql STABLE STRICT
AS $$
#variable_conflict use_column
DECLARE
    h            record;
    ks           kitchen_settings%ROWTYPE;
    v_currency   character(3);
    v_minor      integer;
    v_no         integer := 0;
    v_subtotal   numeric := 0;
    v_complete   boolean := true;
    v_amount     numeric;
    v_oven_min   numeric;
    v_active_min numeric;
    v_loads      integer;
    line         record;
    pr           record;
BEGIN
    IF p_loaves <= 0 THEN
        RAISE EXCEPTION 'Number of loaves must be positive, got %', p_loaves USING ERRCODE = '22023';
    END IF;

    SELECT * INTO h FROM fn_recipe_effective_header(p_recipe_id);
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Recipe % not found', p_recipe_id USING ERRCODE = 'P0002';
    END IF;

    SELECT * INTO ks FROM kitchen_settings WHERE user_id = h.owner_id;
    v_currency := coalesce(ks.currency, 'EUR');
    SELECT minor_units INTO v_minor FROM currencies WHERE code = v_currency;

    -- Ingredient lines
    FOR line IN
        SELECT e.ingredient_id, i.name, i.unit_code, e.quantity * p_loaves / h.yield_loaves AS qty
        FROM fn_recipe_effective_ingredients(p_recipe_id) e
        JOIN ingredients i ON i.id = e.ingredient_id
        WHERE NOT e.is_optional
        ORDER BY e.sort_order, e.line_id
    LOOP
        v_no := v_no + 1;
        SELECT * INTO pr FROM fn_price_on_date(line.ingredient_id, p_as_of);
        IF FOUND AND pr.currency = v_currency THEN
            v_amount := round(line.qty * pr.price / pr.per_quantity, v_minor);
            v_subtotal := v_subtotal + v_amount;
            RETURN QUERY SELECT v_no, 'ingredient', line.ingredient_id, line.name::text, line.qty, line.unit_code::text,
                                pr.price / pr.per_quantity, v_amount, v_currency, true;
        ELSE
            v_complete := false;
            RETURN QUERY SELECT v_no, 'ingredient', line.ingredient_id, line.name::text, line.qty, line.unit_code::text,
                                NULL::numeric, NULL::numeric, v_currency, false;
        END IF;
    END LOOP;

    -- Electricity: oven power x oven time (maximum durations) x tariff x number of oven loads
    SELECT coalesce(sum(max_duration_minutes) FILTER (WHERE uses_oven), 0),
           coalesce(sum(active_minutes), 0)
    INTO v_oven_min, v_active_min
    FROM fn_recipe_effective_stages(p_recipe_id);

    v_no := v_no + 1;
    IF v_oven_min = 0 THEN
        RETURN QUERY SELECT v_no, 'electricity', NULL::uuid, 'Electricity (no oven stages)', 0::numeric, 'kWh',
                            ks.electricity_tariff_per_kwh, 0::numeric, v_currency, true;
    ELSIF ks.oven_power_kw IS NULL OR ks.electricity_tariff_per_kwh IS NULL THEN
        v_complete := false;
        RETURN QUERY SELECT v_no, 'electricity', NULL::uuid, 'Electricity (oven power or tariff not set)', NULL::numeric, 'kWh',
                            NULL::numeric, NULL::numeric, v_currency, false;
    ELSE
        v_loads := ceil(p_loaves::numeric / coalesce(ks.oven_capacity_loaves, p_loaves))::int;
        v_amount := round(ks.oven_power_kw * v_oven_min / 60 * v_loads * ks.electricity_tariff_per_kwh, v_minor);
        v_subtotal := v_subtotal + v_amount;
        RETURN QUERY SELECT v_no, 'electricity', NULL::uuid,
                            format('Electricity: %s oven load(s)', v_loads),
                            round(ks.oven_power_kw * v_oven_min / 60 * v_loads, 3), 'kWh',
                            ks.electricity_tariff_per_kwh, v_amount, v_currency, true;
    END IF;

    -- Packaging per loaf (US-47)
    v_no := v_no + 1;
    v_amount := round(coalesce(ks.packaging_cost_per_loaf, 0) * p_loaves, v_minor);
    v_subtotal := v_subtotal + v_amount;
    RETURN QUERY SELECT v_no, 'packaging', NULL::uuid, 'Packaging', p_loaves::numeric, 'pcs',
                        coalesce(ks.packaging_cost_per_loaf, 0), v_amount, v_currency, true;

    -- Labor: active minutes of all stages x hourly rate (US-49, only when a rate is set)
    IF ks.labor_rate_per_hour IS NOT NULL THEN
        v_no := v_no + 1;
        v_amount := round(v_active_min / 60 * ks.labor_rate_per_hour, v_minor);
        v_subtotal := v_subtotal + v_amount;
        RETURN QUERY SELECT v_no, 'labor', NULL::uuid, 'Labor', round(v_active_min / 60, 3), 'h',
                            ks.labor_rate_per_hour, v_amount, v_currency, true;
    END IF;

    -- Loss rate on the subtotal (US-48)
    v_no := v_no + 1;
    v_amount := round(v_subtotal * coalesce(ks.loss_rate_percent, 0) / 100, v_minor);
    RETURN QUERY SELECT v_no, 'loss', NULL::uuid, format('Loss %s%%', coalesce(ks.loss_rate_percent, 0)),
                        v_subtotal, NULL::text, coalesce(ks.loss_rate_percent, 0) / 100, v_amount, v_currency, true;

    v_no := v_no + 1;
    RETURN QUERY SELECT v_no, 'total', NULL::uuid, 'Total', p_loaves::numeric, 'loaves',
                        NULL::numeric, v_subtotal + v_amount, v_currency, v_complete;
END;
$$;
CREATE OR REPLACE PROCEDURE sp_build_batch_plan(p_batch_id uuid)
LANGUAGE plpgsql
AS $$
DECLARE
    b          batches%ROWTYPE;
    ks         kitchen_settings%ROWTYPE;
    item       record;
    v_total    numeric := 0;
    v_complete boolean := true;
    v_cost     record;
    v_first    timestamptz;
    v_minor    integer;
    v_subtotal numeric;
    v_ok       boolean;
    v_currency character(3);
BEGIN
    SELECT * INTO b FROM batches WHERE id = p_batch_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Batch % not found', p_batch_id USING ERRCODE = 'P0002';
    END IF;
    IF b.status <> 'planned' THEN
        RAISE EXCEPTION 'Only a planned batch can be (re)planned; batch % is %', p_batch_id, b.status USING ERRCODE = '55000';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM batch_items WHERE batch_id = p_batch_id) THEN
        RAISE EXCEPTION 'Batch % has no items', p_batch_id USING ERRCODE = '23514';
    END IF;

    SELECT * INTO ks FROM kitchen_settings WHERE user_id = b.owner_id;
    SELECT minor_units INTO v_minor FROM currencies WHERE code = b.currency;

    FOR item IN SELECT * FROM batch_items WHERE batch_id = p_batch_id ORDER BY sort_order FOR UPDATE LOOP
        DELETE FROM reminders WHERE batch_item_id = item.id AND status = 'scheduled';
        DELETE FROM batch_stages WHERE batch_item_id = item.id;

        INSERT INTO batch_stages (batch_item_id, recipe_stage_id, sort_order, name, stage_type_code,
                                  planned_min_minutes, planned_max_minutes, planned_start_at, planned_end_min_at, planned_end_max_at, status, extended_minutes, is_overridden)
        SELECT item.id, t.recipe_stage_id, t.sort_order, t.name, t.stage_type_code,
               t.min_minutes, t.max_minutes, t.planned_start_at, t.planned_end_min_at, t.planned_end_max_at, 'pending', 0, false
        FROM fn_recipe_timeline(item.recipe_id, b.planned_start_at) t;

        UPDATE batch_items
        SET kneading_cycles  = CASE
                                   WHEN b.ingredient_scale = 1 THEN fn_kneading_cycles(item.recipe_id, item.loaves)
                                   WHEN ks.mixer_bowl_capacity_kg IS NULL THEN NULL
                                   ELSE greatest(1, ceil(fn_dough_weight_g(item.recipe_id, item.loaves) * b.ingredient_scale
                                                         / (ks.mixer_bowl_capacity_kg * 1000)))::int
                               END,
            starter_amount_g = nullif(fn_starter_amount_g(item.recipe_id, item.loaves) * b.ingredient_scale, 0)
        WHERE id = item.id;

        IF b.ingredient_scale = 1 THEN
            SELECT * INTO v_cost FROM fn_recipe_cost(item.recipe_id, item.loaves, b.price_date) WHERE line_type = 'total';
            IF v_cost.is_complete AND v_cost.currency = b.currency THEN
                v_total := v_total + v_cost.amount;
            ELSE
                v_complete := false;
            END IF;
        ELSE
            SELECT coalesce(sum(CASE WHEN c.line_type = 'ingredient' THEN round(c.amount * b.ingredient_scale, v_minor) ELSE c.amount END)
                                FILTER (WHERE c.line_type NOT IN ('loss', 'total')), 0),
                   bool_and(c.is_complete),
                   max(c.currency) FILTER (WHERE c.line_type = 'total')
            INTO v_subtotal, v_ok, v_currency
            FROM fn_recipe_cost(item.recipe_id, item.loaves, b.price_date) c;
            IF v_ok AND v_currency = b.currency THEN
                v_total := v_total + v_subtotal + round(v_subtotal * coalesce(ks.loss_rate_percent, 0) / 100, v_minor);
            ELSE
                v_complete := false;
            END IF;
        END IF;

        IF item.starter_reminder_minutes IS NOT NULL THEN
            SELECT min(planned_start_at) INTO v_first
            FROM batch_stages WHERE batch_item_id = item.id AND stage_type_code = 'mix';
            v_first := coalesce(v_first, b.planned_start_at);
            INSERT INTO reminders (owner_id, kind, starter_id, batch_item_id, due_at, channel, status, message, attempts)
            VALUES (b.owner_id, 'before_kneading', item.starter_id, item.id,
                    v_first - make_interval(mins => item.starter_reminder_minutes), 'push', 'scheduled',
                    format('Feed the starter%s now: it needs %s to be ripe when kneading starts',
                           coalesce(' "' || (SELECT s.name FROM starters s WHERE s.id = item.starter_id) || '"', ''),
                           CASE WHEN item.starter_reminder_minutes >= 60
                                THEN trim_scale(round(item.starter_reminder_minutes / 60.0, 1))::text || ' h'
                                ELSE item.starter_reminder_minutes::text || ' min' END), 0);
        END IF;
    END LOOP;

    UPDATE batches
    SET planned_ready_from = s.ready_from,
        planned_ready_to   = s.ready_to,
        total_cost         = CASE WHEN v_complete THEN v_total END
    FROM (SELECT max(bs.planned_end_min_at) AS ready_from, max(bs.planned_end_max_at) AS ready_to
          FROM batch_stages bs JOIN batch_items bi ON bi.id = bs.batch_item_id
          WHERE bi.batch_id = p_batch_id) s
    WHERE id = p_batch_id;
END;
$$;
CREATE OR REPLACE PROCEDURE sp_start_batch_stage(p_stage_id uuid, p_at timestamptz, p_notify boolean DEFAULT false)
LANGUAGE plpgsql
AS $$
DECLARE
    st        batch_stages%ROWTYPE;
    v_status  text;
    v_batch   uuid;
    v_owner   uuid;
    v_end_min timestamptz;
    v_end_max timestamptz;
    v_longest integer;
BEGIN
    SELECT * INTO st FROM batch_stages WHERE id = p_stage_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Stage % not found', p_stage_id USING ERRCODE = 'P0002';
    END IF;
    SELECT b.status, b.id, b.owner_id INTO v_status, v_batch, v_owner
    FROM batch_items bi JOIN batches b ON b.id = bi.batch_id WHERE bi.id = st.batch_item_id;
    IF v_status NOT IN ('planned', 'in_progress') OR st.status <> 'pending' THEN
        RAISE EXCEPTION 'Only a pending stage of an active batch can be started' USING ERRCODE = '55000';
    END IF;

    v_longest := st.planned_max_minutes + st.extended_minutes;
    v_end_min := p_at + make_interval(mins => st.planned_min_minutes + st.extended_minutes);
    v_end_max := p_at + make_interval(mins => v_longest);

    UPDATE batch_stages
    SET actual_start_at    = p_at,
        planned_start_at   = p_at,
        planned_end_min_at = v_end_min,
        planned_end_max_at = v_end_max
    WHERE id = p_stage_id;

    WITH following AS (
        SELECT id,
               planned_min_minutes + extended_minutes AS own_min,
               sum(planned_min_minutes + extended_minutes) OVER w AS cum_min,
               sum(planned_max_minutes + extended_minutes) OVER w AS cum_max
        FROM batch_stages
        WHERE batch_item_id = st.batch_item_id AND sort_order > st.sort_order AND status = 'pending'
        WINDOW w AS (ORDER BY sort_order, id ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)
    )
    UPDATE batch_stages bs
    SET planned_start_at   = v_end_min + make_interval(mins => (f.cum_min - f.own_min)::int),
        planned_end_min_at = v_end_min + make_interval(mins => f.cum_min::int),
        planned_end_max_at = v_end_max + make_interval(mins => f.cum_max::int)
    FROM following f
    WHERE bs.id = f.id;

    UPDATE batches
    SET planned_start_at   = CASE WHEN v_status = 'planned' THEN p_at ELSE planned_start_at END,
        planned_ready_from = s.ready_from,
        planned_ready_to   = s.ready_to
    FROM (SELECT max(bs.planned_end_min_at) AS ready_from, max(bs.planned_end_max_at) AS ready_to
          FROM batch_stages bs JOIN batch_items bi ON bi.id = bs.batch_item_id
          WHERE bi.batch_id = v_batch) s
    WHERE id = v_batch;

    IF p_notify THEN
        INSERT INTO reminders (owner_id, kind, batch_stage_id, due_at, channel, status, message, attempts)
        VALUES (v_owner, 'stage_start', p_stage_id, p_at, 'push', 'scheduled',
                left(format('"%s" has started. It takes up to %s.', st.name,
                            CASE WHEN v_longest >= 60 AND v_longest % 60 = 0 THEN (v_longest / 60)::text || ' h'
                                 WHEN v_longest >= 60 THEN (v_longest / 60)::text || ' h ' || (v_longest % 60)::text || ' min'
                                 ELSE v_longest::text || ' min' END), 500), 0);
    END IF;
END;
$$;

COMMENT ON PROCEDURE sp_start_batch_stage(uuid, timestamptz, boolean) IS
    'Starts a pending stage at the given moment and re-plans it and the following stages from that moment; optionally leaves a push notification (US-23).';

CREATE OR REPLACE PROCEDURE sp_start_batch(p_batch_id uuid, p_at timestamptz)
LANGUAGE plpgsql
AS $$
DECLARE
    v_stage uuid;
BEGIN
    FOR v_stage IN
        SELECT (SELECT bs.id FROM batch_stages bs
                WHERE bs.batch_item_id = bi.id AND bs.status = 'pending'
                ORDER BY bs.sort_order, bs.id LIMIT 1)
        FROM batch_items bi
        WHERE bi.batch_id = p_batch_id
          AND NOT EXISTS (SELECT 1 FROM batch_stages r WHERE r.batch_item_id = bi.id AND r.status = 'running')
        ORDER BY bi.sort_order
    LOOP
        IF v_stage IS NOT NULL THEN
            CALL sp_start_batch_stage(v_stage, p_at, false);
        END IF;
    END LOOP;
END;
$$;

COMMENT ON PROCEDURE sp_start_batch(uuid, timestamptz) IS
    'Starts the first pending stage of every item of a batch that has no running stage (US-23).';

CREATE OR REPLACE PROCEDURE sp_complete_batch_stage(p_stage_id uuid, p_at timestamptz, p_notify boolean DEFAULT false)
LANGUAGE plpgsql
AS $$
DECLARE
    st       batch_stages%ROWTYPE;
    b        batches%ROWTYPE;
    v_next   uuid;
BEGIN
    SELECT * INTO st FROM batch_stages WHERE id = p_stage_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Stage % not found', p_stage_id USING ERRCODE = 'P0002';
    END IF;
    SELECT bt.* INTO b
    FROM batch_items bi JOIN batches bt ON bt.id = bi.batch_id WHERE bi.id = st.batch_item_id;
    IF b.status <> 'in_progress' OR st.status <> 'running' THEN
        RAISE EXCEPTION 'Only a running stage of a batch in progress can be completed' USING ERRCODE = '55000';
    END IF;

    UPDATE batch_stages SET actual_end_at = p_at WHERE id = p_stage_id;

    SELECT id INTO v_next
    FROM batch_stages
    WHERE batch_item_id = st.batch_item_id AND sort_order > st.sort_order AND status = 'pending'
    ORDER BY sort_order, id LIMIT 1;

    IF v_next IS NOT NULL THEN
        CALL sp_start_batch_stage(v_next, p_at, p_notify);
    ELSIF NOT EXISTS (SELECT 1 FROM batch_stages bs JOIN batch_items bi ON bi.id = bs.batch_item_id
                      WHERE bi.batch_id = b.id AND bs.status IN ('pending', 'running')) THEN
        UPDATE batches SET status = 'done', completed_at = p_at WHERE id = b.id;
        IF p_notify THEN
            INSERT INTO reminders (owner_id, kind, batch_stage_id, due_at, channel, status, message, attempts)
            VALUES (b.owner_id, 'stage_start', p_stage_id, p_at, 'push', 'scheduled',
                    left(format('"%s" is ready: all stages are finished. Rate the bake in your history.', b.name), 500), 0);
        END IF;
    END IF;
END;
$$;

COMMENT ON PROCEDURE sp_complete_batch_stage(uuid, timestamptz, boolean) IS
    'Ends a running stage, starts the next stage of the item at the same moment and completes the batch after its last stage (US-23, US-31).';

CREATE OR REPLACE PROCEDURE sp_extend_batch_stage(p_stage_id uuid, p_minutes integer DEFAULT 30)
LANGUAGE plpgsql
AS $$
DECLARE
    st       batch_stages%ROWTYPE;
    v_status text;
    v_batch  uuid;
    v_shift  interval;
BEGIN
    IF p_minutes IS NULL OR p_minutes <= 0 OR p_minutes > 24 * 60 THEN
        RAISE EXCEPTION 'Extension must be between 1 and 1440 minutes, got %', p_minutes USING ERRCODE = '22023';
    END IF;

    SELECT * INTO st FROM batch_stages WHERE id = p_stage_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Stage % not found', p_stage_id USING ERRCODE = 'P0002';
    END IF;
    SELECT b.status, b.id INTO v_status, v_batch
    FROM batch_items bi JOIN batches b ON b.id = bi.batch_id WHERE bi.id = st.batch_item_id;
    IF v_status NOT IN ('planned', 'in_progress') OR st.status NOT IN ('pending', 'running') THEN
        RAISE EXCEPTION 'Only a pending or running stage of an active batch can be extended' USING ERRCODE = '55000';
    END IF;

    v_shift := make_interval(mins => p_minutes);

    UPDATE batch_stages
    SET planned_end_min_at = planned_end_min_at + v_shift,
        planned_end_max_at = planned_end_max_at + v_shift,
        extended_minutes   = extended_minutes + p_minutes
    WHERE id = p_stage_id;

    UPDATE batch_stages
    SET planned_start_at   = planned_start_at + v_shift,
        planned_end_min_at = planned_end_min_at + v_shift,
        planned_end_max_at = planned_end_max_at + v_shift
    WHERE batch_item_id = st.batch_item_id AND sort_order > st.sort_order AND status = 'pending';

    UPDATE reminders
    SET due_at = due_at + v_shift
    WHERE status = 'scheduled'
      AND batch_stage_id IN (SELECT id FROM batch_stages
                             WHERE batch_item_id = st.batch_item_id AND sort_order > st.sort_order);

    UPDATE batches
    SET planned_ready_from = s.ready_from,
        planned_ready_to   = s.ready_to
    FROM (SELECT max(bs.planned_end_min_at) AS ready_from, max(bs.planned_end_max_at) AS ready_to
          FROM batch_stages bs JOIN batch_items bi ON bi.id = bs.batch_item_id
          WHERE bi.batch_id = v_batch) s
    WHERE id = v_batch;
END;
$$;
DROP FUNCTION IF EXISTS fn_equipment_loads(uuid, text, numeric);
