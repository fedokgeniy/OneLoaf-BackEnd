CREATE OR REPLACE VIEW v_batch_stage_log AS
SELECT b.owner_id,
       b.id                                  AS batch_id,
       b.name                                AS batch_name,
       b.status                              AS batch_status,
       bi.id                                 AS batch_item_id,
       h.title                               AS recipe_title,
       bs.id                                 AS batch_stage_id,
       bs.sort_order,
       bs.name                               AS stage_name,
       bs.stage_type_code,
       bs.status                             AS stage_status,
       bs.planned_start_at,
       bs.planned_end_min_at,
       bs.planned_end_max_at,
       bs.actual_start_at,
       bs.actual_end_at,
       bs.extended_minutes,
       bs.actual_temperature_c,
       round(extract(epoch FROM bs.actual_start_at - bs.planned_start_at) / 60)    AS start_delay_minutes,
       bs.planned_min_minutes,
       bs.planned_max_minutes,
       a.actual_minutes,
       CASE
           WHEN a.actual_minutes IS NULL THEN NULL
           WHEN a.actual_minutes > bs.planned_max_minutes + bs.extended_minutes
               THEN a.actual_minutes - (bs.planned_max_minutes + bs.extended_minutes)
           WHEN a.actual_minutes < bs.planned_min_minutes
               THEN a.actual_minutes - bs.planned_min_minutes
           ELSE 0
       END                                   AS deviation_minutes
FROM batches b
JOIN batch_items bi ON bi.batch_id = b.id
JOIN batch_stages bs ON bs.batch_item_id = bi.id
CROSS JOIN LATERAL (SELECT round((extract(epoch FROM bs.actual_end_at - bs.actual_start_at) - bs.paused_seconds) / 60)::integer AS actual_minutes) a
CROSS JOIN LATERAL fn_recipe_effective_header(bi.recipe_id) h;

COMMENT ON VIEW v_batch_stage_log IS 'Planned vs actual stage times with start delay and deviation from the planned window; the time a batch stood paused is not part of the actual duration (US-23, US-36).';

CREATE OR REPLACE PROCEDURE sp_start_batch_stage(p_stage_id uuid, p_at timestamptz, p_notify boolean DEFAULT false)
LANGUAGE plpgsql
AS $$
DECLARE
    st       batch_stages%ROWTYPE;
    v_status text;
    v_owner  uuid;
    v_paused boolean;
BEGIN
    SELECT pb.paused_at IS NOT NULL INTO v_paused
    FROM batch_stages bs
    JOIN batch_items bi ON bi.id = bs.batch_item_id
    JOIN batches pb ON pb.id = bi.batch_id
    WHERE bs.id = p_stage_id
    FOR UPDATE OF pb;
    IF v_paused THEN
        RAISE EXCEPTION 'The batch is paused: resume it first' USING ERRCODE = '55000';
    END IF;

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

CREATE OR REPLACE PROCEDURE sp_complete_batch_stage(p_stage_id uuid, p_at timestamptz, p_notify boolean DEFAULT false)
LANGUAGE plpgsql
AS $$
DECLARE
    st batch_stages%ROWTYPE;
    b  batches%ROWTYPE;
    v_paused boolean;
BEGIN
    SELECT pb.paused_at IS NOT NULL INTO v_paused
    FROM batch_stages bs
    JOIN batch_items bi ON bi.id = bs.batch_item_id
    JOIN batches pb ON pb.id = bi.batch_id
    WHERE bs.id = p_stage_id
    FOR UPDATE OF pb;
    IF v_paused THEN
        RAISE EXCEPTION 'The batch is paused: resume it first' USING ERRCODE = '55000';
    END IF;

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
    v_paused boolean;
BEGIN
    SELECT pb.paused_at IS NOT NULL INTO v_paused
    FROM batch_stages bs
    JOIN batch_items bi ON bi.id = bs.batch_item_id
    JOIN batches pb ON pb.id = bi.batch_id
    WHERE bs.id = p_stage_id
    FOR UPDATE OF pb;
    IF v_paused THEN
        RAISE EXCEPTION 'The batch is paused: resume it first' USING ERRCODE = '55000';
    END IF;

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
        planned_end_max_at = bs.planned_end_max_at + v_shift,
        paused_seconds     = bs.paused_seconds + round(extract(epoch FROM v_shift))::integer
    FROM batch_items bi
    WHERE bi.id = bs.batch_item_id AND bi.batch_id = p_batch_id AND bs.status = 'running';

    UPDATE batches SET paused_at = NULL WHERE id = p_batch_id;

    CALL sp_start_ready_stages(b.owner_id, p_at, false);
    CALL sp_schedule_equipment(b.owner_id);
END;
$$;

COMMENT ON PROCEDURE sp_resume_batch(uuid, timestamptz) IS
    'Resumes a paused batch: the running stages end later by the time of the pause, which is kept apart from their duration, and the following stages, the ready window and the reminders move with them.';
