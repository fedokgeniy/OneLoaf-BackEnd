-- Pause of a batch: a paused batch is left alone by the clock, by the start of ready stages and by the oven reminders.

CREATE OR REPLACE FUNCTION fn_advance_batches(p_now timestamptz)
RETURNS TABLE (batch_id uuid, owner_id uuid, bake_record_id uuid)
LANGUAGE plpgsql
AS $$
DECLARE
    v_stage    uuid;
    v_deadline timestamptz;
    v_batch    uuid;
BEGIN
    LOOP
        SELECT bs.id, bs.planned_end_max_at, b.id INTO v_stage, v_deadline, v_batch
        FROM batch_stages bs
        JOIN batch_items bi ON bi.id = bs.batch_item_id
        JOIN batches b ON b.id = bi.batch_id
        WHERE bs.status = 'running' AND bs.planned_end_max_at <= p_now AND b.status = 'in_progress' AND b.paused_at IS NULL
        ORDER BY bs.planned_end_max_at, bs.id
        LIMIT 1
        FOR UPDATE OF bs SKIP LOCKED;
        EXIT WHEN NOT FOUND;

        CALL sp_complete_batch_stage(v_stage, v_deadline, true);

        RETURN QUERY
        SELECT b.id, b.owner_id, (SELECT r.id FROM bake_records r WHERE r.batch_id = b.id)
        FROM batches b
        WHERE b.id = v_batch AND b.status = 'done';
    END LOOP;
END;
$$;

COMMENT ON FUNCTION fn_advance_batches(timestamptz) IS
    'Ends the running stages of the batches that are not paused whose time is over, starts the following ones and completes finished batches; returns the completed batches (US-23).';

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
        WHERE b.owner_id = p_owner_id AND b.status = 'in_progress' AND b.paused_at IS NULL AND bs.status = 'pending'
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
    'Starts every pending stage of the batches in progress of a kitchen that are not paused, whose previous stages are over and whose oven or mixer is free (US-23).';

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
    WHERE b.owner_id = p_owner_id AND b.status IN ('planned', 'in_progress') AND b.paused_at IS NULL
      AND bs.status = 'pending' AND bs.preheat_start_at IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM reminders r WHERE r.batch_stage_id = bs.id AND r.kind = 'oven_preheat');
END;
$$;

COMMENT ON PROCEDURE sp_schedule_equipment(uuid) IS
    'Re-plans the pending stages of all active batches of a kitchen: a stage starts when the previous stages of its item are over and, for a load, when an oven or a mixer that holds it is free and hot; moves the ready windows and the reminders; a paused batch gets no reminder to heat the oven (US-17, US-19, US-20, US-24).';

CREATE OR REPLACE PROCEDURE sp_pause_batch(p_batch_id uuid, p_at timestamptz)
LANGUAGE plpgsql
AS $$
DECLARE
    b batches%ROWTYPE;
BEGIN
    SELECT * INTO b FROM batches WHERE id = p_batch_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Batch % not found', p_batch_id USING ERRCODE = 'P0002';
    END IF;
    IF b.status <> 'in_progress' OR b.paused_at IS NOT NULL THEN
        RAISE EXCEPTION 'Only a batch in progress that is not paused can be paused' USING ERRCODE = '55000';
    END IF;

    UPDATE batches SET paused_at = p_at WHERE id = p_batch_id;
    CALL sp_schedule_equipment(b.owner_id);
END;
$$;

COMMENT ON PROCEDURE sp_pause_batch(uuid, timestamptz) IS
    'Pauses a batch in progress: its stages stop following the clock and its reminders to heat the oven are withdrawn.';

CREATE OR REPLACE PROCEDURE sp_resume_batch(p_batch_id uuid, p_at timestamptz)
LANGUAGE plpgsql
AS $$
DECLARE
    b       batches%ROWTYPE;
    v_shift interval;
BEGIN
    SELECT * INTO b FROM batches WHERE id = p_batch_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Batch % not found', p_batch_id USING ERRCODE = 'P0002';
    END IF;
    IF b.status <> 'in_progress' OR b.paused_at IS NULL THEN
        RAISE EXCEPTION 'Only a paused batch can be resumed' USING ERRCODE = '55000';
    END IF;

    v_shift := greatest(p_at - b.paused_at, interval '0');

    UPDATE batch_stages bs
    SET planned_end_min_at = bs.planned_end_min_at + v_shift,
        planned_end_max_at = bs.planned_end_max_at + v_shift
    FROM batch_items bi
    WHERE bi.id = bs.batch_item_id AND bi.batch_id = p_batch_id AND bs.status = 'running';

    UPDATE batches SET paused_at = NULL WHERE id = p_batch_id;

    CALL sp_start_ready_stages(b.owner_id, p_at, false);
    CALL sp_schedule_equipment(b.owner_id);
END;
$$;

COMMENT ON PROCEDURE sp_resume_batch(uuid, timestamptz) IS
    'Resumes a paused batch: the running stages end later by the time of the pause, and the following stages, the ready window and the reminders move with them.';
