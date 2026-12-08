-- Stages of a started batch follow the clock (US-23): the baker starts the batch once, every stage then runs until
-- its latest planned end and the next one starts by itself. The baker may end a stage earlier ("Ready") or give it
-- more time (sp_extend_batch_stage). When the last stage ends the batch is completed and gets its history record.

------------------------------------------------------------------------------------------------
-- Start a pending stage at a given moment and re-plan the stage and what follows from that moment.
-- The plan keeps the shape of fn_recipe_timeline: a stage starts when the previous one may end at the earliest,
-- its latest end adds up the longest durations. For the started stage planned_end_max_at is therefore the moment
-- the stage ends by itself.
------------------------------------------------------------------------------------------------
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

    -- The first started stage is the start of the batch: the calendar shows the batch where it really happens.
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

------------------------------------------------------------------------------------------------
-- Start a batch: the first pending stage of every item that has no running stage.
------------------------------------------------------------------------------------------------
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

------------------------------------------------------------------------------------------------
-- End a running stage at a given moment: the next pending stage of the item starts at the same moment; when no
-- stage of the batch is left, the batch is completed (trg_batches_status_after creates the history record).
------------------------------------------------------------------------------------------------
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
            -- after the status change: trg_batches_status_after cancels the reminders scheduled before it
            INSERT INTO reminders (owner_id, kind, batch_stage_id, due_at, channel, status, message, attempts)
            VALUES (b.owner_id, 'stage_start', p_stage_id, p_at, 'push', 'scheduled',
                    left(format('"%s" is ready: all stages are finished. Rate the bake in your history.', b.name), 500), 0);
        END IF;
    END IF;
END;
$$;

COMMENT ON PROCEDURE sp_complete_batch_stage(uuid, timestamptz, boolean) IS
    'Ends a running stage, starts the next stage of the item at the same moment and completes the batch after its last stage (US-23, US-31).';

------------------------------------------------------------------------------------------------
-- Clock tick: end every running stage whose latest planned end has passed, at that end. A stage started by this
-- may be overdue too (the service was down): the loop goes on until nothing is due. Returns the batches it completed.
------------------------------------------------------------------------------------------------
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
        WHERE bs.status = 'running' AND bs.planned_end_max_at <= p_now AND b.status = 'in_progress'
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
    'Ends the running stages whose time is over, starts the following ones and completes finished batches; returns the completed batches (US-23).';

-- Batches started before this change: an item that waits for a manual start gets its next stage started now, so
-- that the clock carries it on.
DO $$
DECLARE
    v_batch uuid;
BEGIN
    FOR v_batch IN SELECT id FROM batches WHERE status = 'in_progress' LOOP
        CALL sp_start_batch(v_batch, now());
    END LOOP;
END;
$$;
