-- A batch is planned on the equipment of the kitchen: a stage that uses the oven or the mixer becomes one stage per
-- load, every load takes a free oven or mixer, and all active batches of a kitchen share one queue.

CREATE OR REPLACE FUNCTION fn_equipment_loads(p_owner_id uuid, p_kind text, p_amount numeric)
RETURNS TABLE (load_no integer, equipment_id uuid, amount numeric)
LANGUAGE plpgsql STABLE
AS $$
DECLARE
    v_left numeric := p_amount;
    v_no   integer := 0;
    e      record;
BEGIN
    IF p_amount IS NULL OR p_amount <= 0
       OR NOT EXISTS (SELECT 1 FROM kitchen_equipment ke WHERE ke.owner_id = p_owner_id AND ke.kind = p_kind) THEN
        RETURN;
    END IF;

    WHILE v_left > 0 LOOP
        FOR e IN
            SELECT ke.id,
                   CASE ke.kind WHEN 'oven' THEN ke.capacity_loaves::numeric ELSE ke.bowl_capacity_kg * 1000 END AS capacity
            FROM kitchen_equipment ke
            WHERE ke.owner_id = p_owner_id AND ke.kind = p_kind
            ORDER BY 2 DESC NULLS FIRST, ke.sort_order, ke.id
        LOOP
            EXIT WHEN v_left <= 0;
            v_no := v_no + 1;
            IF v_no > 500 THEN
                RAISE EXCEPTION 'The amount % needs more than 500 loads of the % of this kitchen', p_amount, p_kind USING ERRCODE = '22023';
            END IF;
            load_no := v_no;
            equipment_id := e.id;
            amount := least(v_left, coalesce(e.capacity, v_left));
            v_left := v_left - amount;
            RETURN NEXT;
        END LOOP;
    END LOOP;
END;
$$;

COMMENT ON FUNCTION fn_equipment_loads(uuid, text, numeric) IS
    'Splits loaves (ovens) or grams of dough (mixers) into loads of the equipment of a kitchen, the largest first, round after round; no rows when the kitchen has no such equipment (US-13, US-17, US-19).';

CREATE OR REPLACE FUNCTION fn_kneading_cycles(p_recipe_id uuid, p_loaves integer)
RETURNS integer
LANGUAGE sql STABLE STRICT
AS $$
    SELECT CASE
               WHEN EXISTS (SELECT 1 FROM kitchen_equipment ke WHERE ke.owner_id = r.owner_id AND ke.kind = 'mixer')
               THEN greatest(1, (SELECT count(*) FROM fn_equipment_loads(r.owner_id, 'mixer', fn_dough_weight_g(p_recipe_id, p_loaves))))::int
           END
    FROM recipes r
    WHERE r.id = p_recipe_id;
$$;

CREATE OR REPLACE PROCEDURE sp_schedule_equipment(p_owner_id uuid)
LANGUAGE plpgsql
AS $$
DECLARE
    it           record;
    st           record;
    v_free       jsonb;
    v_last       jsonb;
    v_ready      jsonb := '{}';
    v_slack      jsonb := '{}';
    v_cursor     jsonb := '{}';
    v_guard      integer := 0;
    v_key        text;
    v_item_slack integer;
    v_step_slack integer;
    v_step_end   timestamptz;
    v_start      timestamptz;
    v_end        timestamptz;
    v_eq         uuid;
    v_eq_start   timestamptz;
    v_eq_preheat integer;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended(p_owner_id::text, 0));

    SELECT coalesce(jsonb_object_agg(x.equipment_id::text, x.free_at) FILTER (WHERE x.free_at IS NOT NULL), '{}'),
           coalesce(jsonb_object_agg(x.equipment_id::text, x.last_at), '{}')
    INTO v_free, v_last
    FROM (SELECT bs.equipment_id,
                 max(bs.planned_end_min_at) FILTER (WHERE bs.status = 'running') AS free_at,
                 max(coalesce(bs.actual_end_at, bs.planned_end_min_at)) AS last_at
          FROM batch_stages bs
          JOIN batch_items bi ON bi.id = bs.batch_item_id
          JOIN batches b ON b.id = bi.batch_id
          WHERE b.owner_id = p_owner_id AND bs.equipment_id IS NOT NULL AND bs.status IN ('running', 'done')
          GROUP BY bs.equipment_id) x;

    LOOP
        v_guard := v_guard + 1;
        IF v_guard > 100000 THEN
            RAISE EXCEPTION 'The equipment queue of kitchen % does not converge', p_owner_id;
        END IF;

        SELECT bi.id AS item_id, b.planned_start_at AS batch_start, nx.step_no,
               coalesce((v_ready ->> bi.id::text)::timestamptz, prev.ended_at, b.planned_start_at) AS ready_at
        INTO it
        FROM batches b
        JOIN batch_items bi ON bi.batch_id = b.id
        JOIN LATERAL (SELECT min(s.step_no) AS step_no
                      FROM batch_stages s
                      WHERE s.batch_item_id = bi.id AND s.status = 'pending'
                        AND s.step_no > coalesce((v_cursor ->> bi.id::text)::int, -1)) nx ON nx.step_no IS NOT NULL
        LEFT JOIN LATERAL (SELECT max(coalesce(s.actual_end_at, s.planned_end_min_at)) AS ended_at
                           FROM batch_stages s
                           WHERE s.batch_item_id = bi.id AND s.step_no < nx.step_no AND s.status IN ('running', 'done')) prev ON true
        WHERE b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress')
        ORDER BY 4, b.planned_start_at, b.id, bi.sort_order, bi.id
        LIMIT 1;
        EXIT WHEN NOT FOUND;

        v_key := it.item_id::text;
        v_item_slack := coalesce((v_slack ->> v_key)::int,
                                 (SELECT max(extract(epoch FROM s.planned_end_max_at - s.planned_end_min_at) / 60)::int
                                  FROM batch_stages s WHERE s.batch_item_id = it.item_id AND s.status = 'running'),
                                 0);
        v_step_slack := 0;
        v_step_end := NULL;

        FOR st IN
            SELECT s.* FROM batch_stages s
            WHERE s.batch_item_id = it.item_id AND s.step_no = it.step_no AND s.status = 'pending'
            ORDER BY s.sort_order, s.id
        LOOP
            v_start := it.ready_at;
            v_eq := NULL;
            v_eq_preheat := NULL;

            IF st.loaves IS NOT NULL OR st.dough_weight_g IS NOT NULL THEN
                v_eq_start := NULL;
                SELECT ke.id, s2.start_at, CASE WHEN s1.cold THEN ke.preheat_minutes END
                INTO v_eq, v_eq_start, v_eq_preheat
                FROM kitchen_equipment ke
                CROSS JOIN LATERAL (SELECT (v_free ->> ke.id::text)::timestamptz AS free_at,
                                           (v_last ->> ke.id::text)::timestamptz AS last_at) f
                CROSS JOIN LATERAL (SELECT greatest(it.ready_at, f.free_at) AS base) b0
                CROSS JOIN LATERAL (SELECT ke.kind = 'oven' AND coalesce(ke.preheat_minutes, 0) > 0
                                           AND (f.last_at IS NULL OR f.last_at > b0.base
                                                OR b0.base - f.last_at > make_interval(mins => ke.preheat_minutes)) AS cold) s1
                CROSS JOIN LATERAL (SELECT CASE WHEN s1.cold
                                                THEN greatest(b0.base, it.batch_start + make_interval(mins => ke.preheat_minutes))
                                                ELSE b0.base END AS start_at) s2
                WHERE ke.owner_id = p_owner_id
                  AND ke.kind = CASE WHEN st.loaves IS NOT NULL THEN 'oven' ELSE 'mixer' END
                  AND coalesce(CASE ke.kind WHEN 'oven' THEN ke.capacity_loaves::numeric ELSE ke.bowl_capacity_kg * 1000 END,
                               'Infinity'::numeric) >= coalesce(st.loaves::numeric, st.dough_weight_g)
                ORDER BY s2.start_at,
                         (ke.id = st.equipment_id) DESC NULLS LAST,
                         CASE ke.kind WHEN 'oven' THEN ke.capacity_loaves::numeric ELSE ke.bowl_capacity_kg * 1000 END NULLS LAST,
                         ke.sort_order, ke.id
                LIMIT 1;
                IF v_eq IS NOT NULL THEN
                    v_start := v_eq_start;
                END IF;
            END IF;

            v_end := v_start + make_interval(mins => st.planned_min_minutes + st.extended_minutes);

            UPDATE batch_stages
            SET planned_start_at   = v_start,
                planned_end_min_at = v_end,
                planned_end_max_at = v_end + make_interval(mins => v_item_slack + st.planned_max_minutes - st.planned_min_minutes),
                equipment_id       = v_eq,
                preheat_start_at   = v_start - make_interval(mins => v_eq_preheat)
            WHERE id = st.id;

            IF v_eq IS NOT NULL THEN
                v_free := jsonb_set(v_free, ARRAY[v_eq::text], to_jsonb(v_end));
                v_last := jsonb_set(v_last, ARRAY[v_eq::text], to_jsonb(v_end));
            END IF;
            v_step_end := greatest(v_step_end, v_end);
            v_step_slack := greatest(v_step_slack, st.planned_max_minutes - st.planned_min_minutes);
        END LOOP;

        SELECT greatest(v_step_end, max(coalesce(s.actual_end_at, s.planned_end_min_at))) INTO v_step_end
        FROM batch_stages s
        WHERE s.batch_item_id = it.item_id AND s.step_no = it.step_no AND s.status IN ('running', 'done');

        v_ready := jsonb_set(v_ready, ARRAY[v_key], to_jsonb(coalesce(v_step_end, it.ready_at)));
        v_slack := jsonb_set(v_slack, ARRAY[v_key], to_jsonb(v_item_slack + v_step_slack));
        v_cursor := jsonb_set(v_cursor, ARRAY[v_key], to_jsonb(it.step_no));
    END LOOP;

    UPDATE batches b
    SET planned_ready_from = s.ready_from,
        planned_ready_to   = s.ready_to
    FROM (SELECT bi.batch_id, max(bs.planned_end_min_at) AS ready_from, max(bs.planned_end_max_at) AS ready_to
          FROM batch_stages bs JOIN batch_items bi ON bi.id = bs.batch_item_id
          GROUP BY bi.batch_id) s
    WHERE b.id = s.batch_id AND b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress')
      AND (b.planned_ready_from, b.planned_ready_to) IS DISTINCT FROM (s.ready_from, s.ready_to);

    UPDATE reminders r
    SET due_at = m.first_mix - make_interval(mins => bi.starter_reminder_minutes)
    FROM batch_items bi
    JOIN batches b ON b.id = bi.batch_id
    JOIN LATERAL (SELECT min(bs.planned_start_at) AS first_mix
                  FROM batch_stages bs
                  WHERE bs.batch_item_id = bi.id AND bs.stage_type_code = 'mix') m ON m.first_mix IS NOT NULL
    WHERE r.batch_item_id = bi.id AND r.kind = 'before_kneading' AND r.status = 'scheduled'
      AND b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress')
      AND bi.starter_reminder_minutes IS NOT NULL
      AND r.due_at IS DISTINCT FROM m.first_mix - make_interval(mins => bi.starter_reminder_minutes);

    DELETE FROM reminders r
    WHERE r.owner_id = p_owner_id AND r.kind = 'oven_preheat' AND r.status = 'scheduled';

    INSERT INTO reminders (owner_id, kind, batch_stage_id, due_at, channel, status, message, attempts)
    SELECT p_owner_id, 'oven_preheat', bs.id, bs.preheat_start_at, 'push', 'scheduled',
           left(format('Turn on "%s" now: it needs %s min to heat up before "%s" of "%s".',
                       ke.name, ke.preheat_minutes, bs.name, b.name), 500), 0
    FROM batch_stages bs
    JOIN batch_items bi ON bi.id = bs.batch_item_id
    JOIN batches b ON b.id = bi.batch_id
    JOIN kitchen_equipment ke ON ke.id = bs.equipment_id
    WHERE b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress')
      AND bs.status = 'pending' AND bs.preheat_start_at IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM reminders r WHERE r.batch_stage_id = bs.id AND r.kind = 'oven_preheat');
END;
$$;

COMMENT ON PROCEDURE sp_schedule_equipment(uuid) IS
    'Re-plans the pending stages of all active batches of a kitchen: a stage starts when the previous stages of its item are over and, for a load, when an oven or a mixer that holds it is free and hot; moves the ready windows and the reminders (US-17, US-19, US-20, US-24).';

CREATE OR REPLACE PROCEDURE sp_begin_batch_stage(p_stage_id uuid, p_at timestamptz, p_equipment_id uuid, p_notify boolean)
LANGUAGE plpgsql
AS $$
DECLARE
    st        batch_stages%ROWTYPE;
    v_status  text;
    v_batch   uuid;
    v_owner   uuid;
    v_longest integer;
BEGIN
    SELECT * INTO st FROM batch_stages WHERE id = p_stage_id FOR UPDATE;
    SELECT b.status, b.id, b.owner_id INTO v_status, v_batch, v_owner
    FROM batch_items bi JOIN batches b ON b.id = bi.batch_id WHERE bi.id = st.batch_item_id;

    v_longest := st.planned_max_minutes + st.extended_minutes;

    UPDATE batch_stages
    SET actual_start_at    = p_at,
        planned_start_at   = p_at,
        planned_end_min_at = p_at + make_interval(mins => st.planned_min_minutes + st.extended_minutes),
        planned_end_max_at = p_at + make_interval(mins => v_longest),
        equipment_id       = coalesce(p_equipment_id, equipment_id)
    WHERE id = p_stage_id;

    IF v_status = 'planned' THEN
        UPDATE batches
        SET planned_start_at   = p_at,
            planned_ready_from = greatest(planned_ready_from, p_at),
            planned_ready_to   = greatest(planned_ready_to, p_at)
        WHERE id = v_batch;
    END IF;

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

COMMENT ON PROCEDURE sp_begin_batch_stage(uuid, timestamptz, uuid, boolean) IS
    'Marks a stage as started at the given moment on the given equipment; used by the procedures that start stages (US-23).';

CREATE OR REPLACE PROCEDURE sp_start_ready_stages(p_owner_id uuid, p_at timestamptz, p_notify boolean)
LANGUAGE plpgsql
AS $$
DECLARE
    v_stage uuid;
    v_eq    uuid;
BEGIN
    LOOP
        SELECT bs.id, fe.id INTO v_stage, v_eq
        FROM batch_stages bs
        JOIN batch_items bi ON bi.id = bs.batch_item_id
        JOIN batches b ON b.id = bi.batch_id
        LEFT JOIN LATERAL (
            SELECT ke.id
            FROM kitchen_equipment ke
            WHERE ke.owner_id = p_owner_id
              AND ke.kind = CASE WHEN bs.loaves IS NOT NULL THEN 'oven' ELSE 'mixer' END
              AND coalesce(CASE ke.kind WHEN 'oven' THEN ke.capacity_loaves::numeric ELSE ke.bowl_capacity_kg * 1000 END,
                           'Infinity'::numeric) >= coalesce(bs.loaves::numeric, bs.dough_weight_g)
              AND NOT EXISTS (SELECT 1 FROM batch_stages r WHERE r.equipment_id = ke.id AND r.status = 'running')
            ORDER BY (ke.id = bs.equipment_id) DESC NULLS LAST,
                     CASE ke.kind WHEN 'oven' THEN ke.capacity_loaves::numeric ELSE ke.bowl_capacity_kg * 1000 END NULLS LAST,
                     ke.sort_order, ke.id
            LIMIT 1) fe ON bs.loaves IS NOT NULL OR bs.dough_weight_g IS NOT NULL
        WHERE b.owner_id = p_owner_id AND b.status = 'in_progress' AND bs.status = 'pending'
          AND NOT EXISTS (SELECT 1 FROM batch_stages p
                          WHERE p.batch_item_id = bs.batch_item_id AND p.step_no < bs.step_no
                            AND p.status IN ('pending', 'running'))
          AND (fe.id IS NOT NULL
               OR (bs.loaves IS NULL AND bs.dough_weight_g IS NULL)
               OR NOT EXISTS (SELECT 1 FROM kitchen_equipment ke
                              WHERE ke.owner_id = p_owner_id
                                AND ke.kind = CASE WHEN bs.loaves IS NOT NULL THEN 'oven' ELSE 'mixer' END
                                AND coalesce(CASE ke.kind WHEN 'oven' THEN ke.capacity_loaves::numeric ELSE ke.bowl_capacity_kg * 1000 END,
                                             'Infinity'::numeric) >= coalesce(bs.loaves::numeric, bs.dough_weight_g)))
        ORDER BY bs.planned_start_at, b.planned_start_at, b.id, bi.sort_order, bs.sort_order, bs.id
        LIMIT 1;
        EXIT WHEN NOT FOUND;

        CALL sp_begin_batch_stage(v_stage, p_at, v_eq, p_notify);
    END LOOP;
END;
$$;

COMMENT ON PROCEDURE sp_start_ready_stages(uuid, timestamptz, boolean) IS
    'Starts every pending stage of the batches in progress of a kitchen whose previous stages are over and whose oven or mixer is free (US-23).';

CREATE OR REPLACE PROCEDURE sp_start_batch_stage(p_stage_id uuid, p_at timestamptz, p_notify boolean DEFAULT false)
LANGUAGE plpgsql
AS $$
DECLARE
    st       batch_stages%ROWTYPE;
    v_status text;
    v_owner  uuid;
BEGIN
    SELECT * INTO st FROM batch_stages WHERE id = p_stage_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Stage % not found', p_stage_id USING ERRCODE = 'P0002';
    END IF;
    SELECT b.status, b.owner_id INTO v_status, v_owner
    FROM batch_items bi JOIN batches b ON b.id = bi.batch_id WHERE bi.id = st.batch_item_id;
    IF v_status NOT IN ('planned', 'in_progress') OR st.status <> 'pending' THEN
        RAISE EXCEPTION 'Only a pending stage of an active batch can be started' USING ERRCODE = '55000';
    END IF;

    CALL sp_begin_batch_stage(p_stage_id, p_at, NULL, p_notify);
    CALL sp_schedule_equipment(v_owner);
END;
$$;

COMMENT ON PROCEDURE sp_start_batch_stage(uuid, timestamptz, boolean) IS
    'Starts a pending stage at the given moment and re-plans the equipment queue of the kitchen; optionally leaves a push notification (US-23).';

CREATE OR REPLACE PROCEDURE sp_start_batch(p_batch_id uuid, p_at timestamptz)
LANGUAGE plpgsql
AS $$
DECLARE
    v_owner uuid;
BEGIN
    SELECT owner_id INTO v_owner FROM batches WHERE id = p_batch_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Batch % not found', p_batch_id USING ERRCODE = 'P0002';
    END IF;
    CALL sp_start_ready_stages(v_owner, p_at, false);
    CALL sp_schedule_equipment(v_owner);
END;
$$;

COMMENT ON PROCEDURE sp_start_batch(uuid, timestamptz) IS
    'Starts the stages of the kitchen of a batch that can run now and re-plans the equipment queue (US-23).';

CREATE OR REPLACE PROCEDURE sp_complete_batch_stage(p_stage_id uuid, p_at timestamptz, p_notify boolean DEFAULT false)
LANGUAGE plpgsql
AS $$
DECLARE
    st batch_stages%ROWTYPE;
    b  batches%ROWTYPE;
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

    CALL sp_start_ready_stages(b.owner_id, p_at, p_notify);

    IF NOT EXISTS (SELECT 1 FROM batch_stages bs JOIN batch_items bi ON bi.id = bs.batch_item_id
                   WHERE bi.batch_id = b.id AND bs.status IN ('pending', 'running')) THEN
        UPDATE batches SET status = 'done', completed_at = p_at WHERE id = b.id;
        IF p_notify THEN
            INSERT INTO reminders (owner_id, kind, batch_stage_id, due_at, channel, status, message, attempts)
            VALUES (b.owner_id, 'stage_start', p_stage_id, p_at, 'push', 'scheduled',
                    left(format('"%s" is ready: all stages are finished. Rate the bake in your history.', b.name), 500), 0);
        END IF;
    END IF;

    CALL sp_schedule_equipment(b.owner_id);
END;
$$;

COMMENT ON PROCEDURE sp_complete_batch_stage(uuid, timestamptz, boolean) IS
    'Ends a running stage, starts the stages of the kitchen that can run now, completes the batch after its last stage and re-plans the equipment queue (US-23, US-31).';

CREATE OR REPLACE PROCEDURE sp_extend_batch_stage(p_stage_id uuid, p_minutes integer DEFAULT 30)
LANGUAGE plpgsql
AS $$
DECLARE
    st       batch_stages%ROWTYPE;
    v_status text;
    v_owner  uuid;
    v_shift  interval;
BEGIN
    IF p_minutes IS NULL OR p_minutes <= 0 OR p_minutes > 24 * 60 THEN
        RAISE EXCEPTION 'Extension must be between 1 and 1440 minutes, got %', p_minutes USING ERRCODE = '22023';
    END IF;

    SELECT * INTO st FROM batch_stages WHERE id = p_stage_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Stage % not found', p_stage_id USING ERRCODE = 'P0002';
    END IF;
    SELECT b.status, b.owner_id INTO v_status, v_owner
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

    CALL sp_schedule_equipment(v_owner);
END;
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
    v_power_known boolean;
    v_kwh        numeric;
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

    -- Electricity: for every oven load the power of its oven x oven time (maximum durations), plus heating up every oven used
    SELECT coalesce(sum(max_duration_minutes) FILTER (WHERE uses_oven), 0),
           coalesce(sum(active_minutes), 0)
    INTO v_oven_min, v_active_min
    FROM fn_recipe_effective_stages(p_recipe_id);

    v_no := v_no + 1;
    IF v_oven_min = 0 THEN
        RETURN QUERY SELECT v_no, 'electricity', NULL::uuid, 'Electricity (no oven stages)', 0::numeric, 'kWh',
                            ks.electricity_tariff_per_kwh, 0::numeric, v_currency, true;
    ELSE
        SELECT count(*)::int, coalesce(bool_and(ke.power_kw IS NOT NULL), false), sum(ke.power_kw * v_oven_min / 60)
        INTO v_loads, v_power_known, v_kwh
        FROM fn_equipment_loads(h.owner_id, 'oven', p_loaves::numeric) l
        JOIN kitchen_equipment ke ON ke.id = l.equipment_id;

        IF NOT v_power_known OR ks.electricity_tariff_per_kwh IS NULL THEN
            v_complete := false;
            RETURN QUERY SELECT v_no, 'electricity', NULL::uuid, 'Electricity (oven power or tariff not set)', NULL::numeric, 'kWh',
                                NULL::numeric, NULL::numeric, v_currency, false;
        ELSE
            v_kwh := v_kwh + coalesce((SELECT sum(ke.power_kw * coalesce(ke.preheat_minutes, 0) / 60.0)
                                       FROM kitchen_equipment ke
                                       WHERE ke.id IN (SELECT l.equipment_id
                                                       FROM fn_equipment_loads(h.owner_id, 'oven', p_loaves::numeric) l)), 0);
            v_amount := round(v_kwh * ks.electricity_tariff_per_kwh, v_minor);
            v_subtotal := v_subtotal + v_amount;
            RETURN QUERY SELECT v_no, 'electricity', NULL::uuid,
                                format('Electricity: %s oven load(s)', v_loads),
                                round(v_kwh, 3), 'kWh',
                                ks.electricity_tariff_per_kwh, v_amount, v_currency, true;
        END IF;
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
    t          record;
    v_sort     integer;
    v_step     integer;
    v_kind     text;
    v_amount   numeric;
    v_loads    integer;
    v_dough    numeric;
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

        v_sort := 0;
        v_step := 0;
        v_dough := fn_dough_weight_g(item.recipe_id, item.loaves) * b.ingredient_scale;

        FOR t IN
            SELECT tl.*, e.uses_oven, e.uses_mixer
            FROM fn_recipe_timeline(item.recipe_id, b.planned_start_at) tl
            JOIN fn_recipe_effective_stages(item.recipe_id) e ON e.line_id = tl.recipe_stage_id
            ORDER BY tl.sort_order, tl.recipe_stage_id
        LOOP
            v_step := v_step + 1;
            v_kind := CASE WHEN t.uses_oven THEN 'oven' WHEN t.uses_mixer THEN 'mixer' END;
            v_amount := CASE v_kind WHEN 'oven' THEN item.loaves::numeric WHEN 'mixer' THEN v_dough END;
            SELECT count(*) INTO v_loads FROM fn_equipment_loads(b.owner_id, v_kind, v_amount);

            IF v_loads = 0 THEN
                v_sort := v_sort + 1;
                INSERT INTO batch_stages (batch_item_id, recipe_stage_id, sort_order, step_no, name, stage_type_code,
                                          planned_min_minutes, planned_max_minutes, planned_start_at, planned_end_min_at, planned_end_max_at,
                                          status, extended_minutes, is_overridden)
                VALUES (item.id, t.recipe_stage_id, v_sort, v_step, t.name, t.stage_type_code,
                        t.min_minutes, t.max_minutes, t.planned_start_at, t.planned_end_min_at, t.planned_end_max_at,
                        'pending', 0, false);
            ELSE
                INSERT INTO batch_stages (batch_item_id, recipe_stage_id, sort_order, step_no, name, stage_type_code,
                                          planned_min_minutes, planned_max_minutes, planned_start_at, planned_end_min_at, planned_end_max_at,
                                          status, extended_minutes, is_overridden,
                                          equipment_id, load_no, load_count, loaves, dough_weight_g)
                SELECT item.id, t.recipe_stage_id, v_sort + l.load_no, v_step, t.name, t.stage_type_code,
                       t.min_minutes, t.max_minutes, t.planned_start_at, t.planned_end_min_at, t.planned_end_max_at,
                       'pending', 0, false,
                       l.equipment_id, l.load_no, v_loads,
                       CASE WHEN v_kind = 'oven' THEN ceil(l.amount)::int END,
                       CASE WHEN v_kind = 'mixer' THEN greatest(round(l.amount, 1), 0.1) END
                FROM fn_equipment_loads(b.owner_id, v_kind, v_amount) l;
                v_sort := v_sort + v_loads;
            END IF;
        END LOOP;

        UPDATE batch_items
        SET kneading_cycles  = (SELECT nullif(count(*), 0)::int FROM fn_equipment_loads(b.owner_id, 'mixer', v_dough)),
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

    CALL sp_schedule_equipment(b.owner_id);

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
COMMENT ON PROCEDURE sp_build_batch_plan(uuid) IS
    'Builds the plan of a planned batch: one stage per recipe stage, one per load for the stages that use an oven or a mixer of the kitchen, queued on the equipment together with the other active batches; kneading cycles, starter amount, reminders, ready window and cost (US-17 - US-20, US-29).';

CREATE OR REPLACE PROCEDURE sp_replan_planned_batches(p_owner_id uuid)
LANGUAGE plpgsql
AS $$
DECLARE
    v_batch uuid;
BEGIN
    FOR v_batch IN
        SELECT b.id FROM batches b
        WHERE b.owner_id = p_owner_id AND b.status = 'planned'
          AND EXISTS (SELECT 1 FROM batch_items bi WHERE bi.batch_id = b.id)
        ORDER BY b.planned_start_at, b.id
    LOOP
        CALL sp_build_batch_plan(v_batch);
    END LOOP;
    CALL sp_schedule_equipment(p_owner_id);
END;
$$;

COMMENT ON PROCEDURE sp_replan_planned_batches(uuid) IS
    'Rebuilds the plans of the planned batches of a kitchen after its equipment has changed and re-plans the equipment queue (US-13).';

GRANT SELECT ON kitchen_equipment TO app_read;
GRANT EXECUTE ON FUNCTION fn_equipment_loads(uuid, text, numeric) TO app_read;

DO $$
DECLARE
    v_owner uuid;
BEGIN
    FOR v_owner IN SELECT DISTINCT owner_id FROM batches WHERE status IN ('planned', 'in_progress') LOOP
        CALL sp_replan_planned_batches(v_owner);
    END LOOP;
END;
$$;
