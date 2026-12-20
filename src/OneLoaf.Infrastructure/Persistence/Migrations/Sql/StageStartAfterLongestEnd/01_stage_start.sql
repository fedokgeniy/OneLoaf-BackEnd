-- Each stage starts when the previous stages have taken their longest time, the moment the
-- service ends them by itself, and may end between start + min and start + max of its own duration.
CREATE OR REPLACE FUNCTION fn_recipe_timeline(p_recipe_id uuid, p_start timestamptz)
RETURNS TABLE (
    recipe_stage_id    uuid,
    sort_order         integer,
    name               text,
    stage_type_code    text,
    min_minutes        integer,
    max_minutes        integer,
    planned_start_at   timestamptz,
    planned_end_min_at timestamptz,
    planned_end_max_at timestamptz
)
LANGUAGE sql STABLE STRICT
AS $$
    WITH s AS (
        SELECT e.*,
               sum(e.max_duration_minutes) OVER w AS cum_max
        FROM fn_recipe_effective_stages(p_recipe_id) e
        WINDOW w AS (ORDER BY e.sort_order, e.line_id ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)
    )
    SELECT s.line_id,
           s.sort_order,
           s.name,
           s.stage_type_code,
           s.min_duration_minutes,
           s.max_duration_minutes,
           p_start + make_interval(mins => (s.cum_max - s.max_duration_minutes)::int),
           p_start + make_interval(mins => (s.cum_max - s.max_duration_minutes + s.min_duration_minutes)::int),
           p_start + make_interval(mins => s.cum_max::int)
    FROM s
    ORDER BY s.sort_order, s.line_id;
$$;

COMMENT ON FUNCTION fn_recipe_timeline(uuid, timestamptz) IS
    'Planned start and end window of every stage for a given start time (US-16).';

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
    SET total_cost = CASE WHEN v_complete THEN v_total END
    WHERE id = p_batch_id;
END;
$$;
COMMENT ON PROCEDURE sp_build_batch_plan(uuid) IS
    'Builds the plan of a planned batch: one stage per recipe stage, one per load for the stages that use an oven or a mixer of the kitchen, queued on the equipment together with the other active batches; kneading cycles, starter amount, reminders, ready window and cost (US-17 - US-20, US-29).';

CREATE OR REPLACE PROCEDURE sp_schedule_equipment(p_owner_id uuid)
LANGUAGE plpgsql
AS $$
DECLARE
    it           record;
    st           record;
    v_free       jsonb;
    v_last       jsonb;
    v_ready      jsonb := '{}';
    v_early      jsonb := '{}';
    v_cursor     jsonb := '{}';
    v_guard      integer := 0;
    v_key        text;
    v_step_end   timestamptz;
    v_step_early timestamptz;
    v_early_free jsonb;
    v_early_end  timestamptz;
    v_start      timestamptz;
    v_end        timestamptz;
    v_eq         uuid;
    v_eq_start   timestamptz;
    v_eq_preheat integer;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended(p_owner_id::text, 0));

    SELECT coalesce(jsonb_object_agg(x.equipment_id::text, x.free_at) FILTER (WHERE x.free_at IS NOT NULL), '{}'),
           coalesce(jsonb_object_agg(x.equipment_id::text, x.last_at), '{}'),
           coalesce(jsonb_object_agg(x.equipment_id::text, x.early_free_at) FILTER (WHERE x.early_free_at IS NOT NULL), '{}')
    INTO v_free, v_last, v_early_free
    FROM (SELECT bs.equipment_id,
                 max(bs.planned_end_max_at) FILTER (WHERE bs.status = 'running') AS free_at,
                 max(bs.planned_end_min_at) FILTER (WHERE bs.status = 'running') AS early_free_at,
                 max(coalesce(bs.actual_end_at, bs.planned_end_max_at)) AS last_at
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
               coalesce((v_ready ->> bi.id::text)::timestamptz, prev.ended_at, b.planned_start_at) AS ready_at,
               coalesce((v_early ->> bi.id::text)::timestamptz, prev.early_at, b.planned_start_at) AS early_at
        INTO it
        FROM batches b
        JOIN batch_items bi ON bi.batch_id = b.id
        JOIN LATERAL (SELECT min(s.step_no) AS step_no
                      FROM batch_stages s
                      WHERE s.batch_item_id = bi.id AND s.status = 'pending'
                        AND s.step_no > coalesce((v_cursor ->> bi.id::text)::int, -1)) nx ON nx.step_no IS NOT NULL
        LEFT JOIN LATERAL (SELECT max(coalesce(s.actual_end_at, s.planned_end_max_at)) AS ended_at,
                                  max(coalesce(s.actual_end_at, s.planned_end_min_at)) AS early_at
                           FROM batch_stages s
                           WHERE s.batch_item_id = bi.id AND s.step_no < nx.step_no AND s.status IN ('running', 'done')) prev ON true
        WHERE b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress')
        ORDER BY 4, b.planned_start_at, b.id, bi.sort_order, bi.id
        LIMIT 1;
        EXIT WHEN NOT FOUND;

        v_key := it.item_id::text;
        v_step_end := NULL;
        v_step_early := NULL;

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

            v_end := v_start + make_interval(mins => st.planned_max_minutes + st.extended_minutes);

            UPDATE batch_stages
            SET planned_start_at   = v_start,
                planned_end_min_at = v_start + make_interval(mins => st.planned_min_minutes + st.extended_minutes),
                planned_end_max_at = v_end,
                equipment_id       = v_eq,
                preheat_start_at   = v_start - make_interval(mins => v_eq_preheat)
            WHERE id = st.id;

            IF v_eq IS NOT NULL THEN
                v_free := jsonb_set(v_free, ARRAY[v_eq::text], to_jsonb(v_end));
                v_last := jsonb_set(v_last, ARRAY[v_eq::text], to_jsonb(v_end));
            END IF;
            v_step_end := greatest(v_step_end, v_end);
            v_early_end := greatest(it.early_at, (v_early_free ->> v_eq::text)::timestamptz,
                                    it.batch_start + make_interval(mins => v_eq_preheat))
                           + make_interval(mins => st.planned_min_minutes + st.extended_minutes);
            IF v_eq IS NOT NULL THEN
                v_early_free := jsonb_set(v_early_free, ARRAY[v_eq::text], to_jsonb(v_early_end));
            END IF;
            v_step_early := greatest(v_step_early, v_early_end);
        END LOOP;

        SELECT greatest(v_step_end, max(coalesce(s.actual_end_at, s.planned_end_max_at))),
               greatest(v_step_early, max(coalesce(s.actual_end_at, s.planned_end_min_at)))
        INTO v_step_end, v_step_early
        FROM batch_stages s
        WHERE s.batch_item_id = it.item_id AND s.step_no = it.step_no AND s.status IN ('running', 'done');

        v_ready := jsonb_set(v_ready, ARRAY[v_key], to_jsonb(coalesce(v_step_end, it.ready_at)));
        v_early := jsonb_set(v_early, ARRAY[v_key], to_jsonb(coalesce(v_step_early, it.early_at)));
        v_cursor := jsonb_set(v_cursor, ARRAY[v_key], to_jsonb(it.step_no));
    END LOOP;

    UPDATE batches b
    SET planned_ready_from = greatest(b.planned_start_at, s.ready_from),
        planned_ready_to   = greatest(b.planned_start_at, s.ready_from, s.ready_to)
    FROM (SELECT bi.batch_id,
                 max(coalesce((v_early ->> bi.id::text)::timestamptz, x.end_min)) AS ready_from,
                 max(x.end_max) AS ready_to
          FROM batch_items bi
          JOIN LATERAL (SELECT max(bs.planned_end_min_at) AS end_min, max(bs.planned_end_max_at) AS end_max
                        FROM batch_stages bs WHERE bs.batch_item_id = bi.id) x ON x.end_max IS NOT NULL
          GROUP BY bi.batch_id) s
    WHERE b.id = s.batch_id AND b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress')
      AND (b.planned_ready_from, b.planned_ready_to)
          IS DISTINCT FROM (greatest(b.planned_start_at, s.ready_from), greatest(b.planned_start_at, s.ready_from, s.ready_to));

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
    WHERE b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress') AND b.paused_at IS NULL
      AND bs.status = 'pending' AND bs.preheat_start_at IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM reminders r WHERE r.batch_stage_id = bs.id AND r.kind = 'oven_preheat');
END;
$$;

COMMENT ON PROCEDURE sp_schedule_equipment(uuid) IS
    'Re-plans the pending stages of all active batches of a kitchen: a stage starts when the previous stages of its item have taken their longest time and, for a load, when an oven or a mixer that holds it is free and hot; the ready window runs from the shortest to the longest time of all stages; moves the reminders; a paused batch gets no reminder to heat the oven (US-17, US-19, US-20, US-24).';

DO $$
DECLARE
    v_owner uuid;
BEGIN
    FOR v_owner IN SELECT DISTINCT owner_id FROM batches WHERE status IN ('planned', 'in_progress') LOOP
        CALL sp_schedule_equipment(v_owner);
    END LOOP;
END;
$$;
