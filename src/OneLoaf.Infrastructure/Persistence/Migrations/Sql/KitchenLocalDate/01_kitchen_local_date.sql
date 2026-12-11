-- "Today" of a kitchen is the date in its time zone, not the date of the server: a price recorded after local
-- midnight is valid at once, and stock movements get the local date.
CREATE FUNCTION fn_kitchen_today(p_owner_id uuid)
RETURNS date
LANGUAGE sql
STABLE
AS $$
    SELECT (now() AT TIME ZONE COALESCE((SELECT k.time_zone FROM kitchen_settings k WHERE k.user_id = p_owner_id), 'UTC'))::date;
$$;

COMMENT ON FUNCTION fn_kitchen_today(uuid) IS 'Current date in the time zone of the kitchen of a user; UTC without kitchen settings.';

GRANT EXECUTE ON FUNCTION fn_kitchen_today(uuid) TO app_read;

CREATE OR REPLACE VIEW v_ingredient_current_prices AS
SELECT i.owner_id,
       i.id                          AS ingredient_id,
       i.name                        AS ingredient_name,
       i.unit_code,
       p.price,
       p.per_quantity,
       round(p.price / p.per_quantity, 6) AS unit_price,
       p.currency,
       p.effective_from
FROM ingredients i
LEFT JOIN LATERAL fn_price_on_date(i.id, fn_kitchen_today(i.owner_id)) p ON true;

CREATE OR REPLACE VIEW v_data_quality_issues AS
-- an ingredient used in an active recipe has no price today -> cost is incomplete (UC-01, A4)
SELECT DISTINCT r.owner_id, 'missing_price'::text AS issue_code, 'ingredient'::text AS entity_type,
       i.id AS entity_id, format('No price for "%s" used in "%s"', i.name, r.title) AS details
FROM recipes r
CROSS JOIN LATERAL fn_recipe_effective_ingredients(r.id) e
JOIN ingredients i ON i.id = e.ingredient_id
WHERE NOT r.is_archived AND NOT e.is_optional
  AND NOT EXISTS (SELECT 1 FROM fn_price_on_date(i.id, fn_kitchen_today(r.owner_id)))
UNION ALL
-- the latest price is in another currency than the kitchen settings
SELECT i.owner_id, 'price_currency_mismatch', 'ingredient', i.id,
       format('Price of "%s" is in %s, kitchen currency is %s', i.name, p.currency, ks.currency)
FROM ingredients i
JOIN kitchen_settings ks ON ks.user_id = i.owner_id
CROSS JOIN LATERAL fn_price_on_date(i.id, fn_kitchen_today(i.owner_id)) p
WHERE p.currency <> ks.currency
UNION ALL
SELECT r.owner_id, 'recipe_without_ingredients', 'recipe', r.id, format('Recipe "%s" has no ingredients', r.title)
FROM recipes r
WHERE NOT r.is_archived AND NOT EXISTS (SELECT 1 FROM fn_recipe_effective_ingredients(r.id))
UNION ALL
SELECT r.owner_id, 'recipe_without_stages', 'recipe', r.id, format('Recipe "%s" has no stages', r.title)
FROM recipes r
WHERE NOT r.is_archived AND NOT EXISTS (SELECT 1 FROM fn_recipe_effective_stages(r.id))
UNION ALL
-- a planned batch whose start passed more than a day ago and was never started
SELECT b.owner_id, 'overdue_planned_batch', 'batch', b.id,
       format('Batch "%s" was planned for %s and not started', b.name, b.planned_start_at)
FROM batches b
WHERE b.status = 'planned' AND b.planned_start_at < now() - interval '1 day'
UNION ALL
-- a finished batch without a complete stage log (KPI-1)
SELECT c.owner_id, 'incomplete_stage_log', 'batch', c.batch_id,
       format('%s of %s stages have actual times', c.stages_logged, c.stages_total)
FROM v_batch_log_completeness c
WHERE c.status = 'done' AND NOT c.is_complete
UNION ALL
-- an active starter that has not been fed for two feeding intervals
SELECT s.owner_id, 'starter_feeding_overdue', 'starter', s.id,
       format('Starter "%s" last fed %s', s.name, coalesce(f.last_fed::text, 'never'))
FROM starters s
LEFT JOIN LATERAL (SELECT max(fed_at) AS last_fed FROM starter_feedings WHERE starter_id = s.id) f ON true
WHERE s.is_active
  AND (f.last_fed IS NULL OR f.last_fed < now() - make_interval(hours => 2 * s.feeding_interval_hours));

CREATE OR REPLACE PROCEDURE sp_apply_batch_stock(p_batch_id uuid)
LANGUAGE plpgsql
AS $$
DECLARE
    v_on date;
BEGIN
    SELECT (b.planned_start_at AT TIME ZONE COALESCE(k.time_zone, 'UTC'))::date INTO v_on
    FROM batches b LEFT JOIN kitchen_settings k ON k.user_id = b.owner_id
    WHERE b.id = p_batch_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Batch % not found', p_batch_id USING ERRCODE = 'P0002';
    END IF;

    DELETE FROM stock_movements WHERE batch_id = p_batch_id AND movement_type = 'batch_consumption';

    INSERT INTO stock_movements (ingredient_id, movement_type, quantity, occurred_on, batch_id)
    SELECT c.ingredient_id, 'batch_consumption', -c.needed, v_on, p_batch_id
    FROM fn_batch_stock_check(p_batch_id) c
    WHERE c.needed > 0;
END;
$$;

CREATE OR REPLACE PROCEDURE sp_return_batch_stock(p_batch_id uuid)
LANGUAGE plpgsql
AS $$
BEGIN
    INSERT INTO stock_movements (ingredient_id, movement_type, quantity, occurred_on, batch_id)
    SELECT m.ingredient_id, 'batch_return', -sum(m.quantity), (SELECT fn_kitchen_today(b.owner_id) FROM batches b WHERE b.id = p_batch_id), p_batch_id
    FROM stock_movements m
    WHERE m.batch_id = p_batch_id AND m.movement_type IN ('batch_consumption', 'batch_return')
    GROUP BY m.ingredient_id
    HAVING sum(m.quantity) < 0;
END;
$$;
