DROP FUNCTION IF EXISTS fn_advance_batches(timestamptz);
DROP PROCEDURE IF EXISTS sp_complete_batch_stage(uuid, timestamptz, boolean);
DROP PROCEDURE IF EXISTS sp_start_batch(uuid, timestamptz);
DROP PROCEDURE IF EXISTS sp_start_batch_stage(uuid, timestamptz, boolean);
