INSERT INTO kitchen_equipment (owner_id, kind, name, sort_order, capacity_loaves, power_kw)
SELECT user_id, 'oven', 'Oven', 1, oven_capacity_loaves, oven_power_kw
FROM kitchen_settings
WHERE oven_capacity_loaves IS NOT NULL OR oven_power_kw IS NOT NULL;

INSERT INTO kitchen_equipment (owner_id, kind, name, sort_order, bowl_capacity_kg)
SELECT user_id, 'mixer', 'Mixer', 1, mixer_bowl_capacity_kg
FROM kitchen_settings
WHERE mixer_bowl_capacity_kg IS NOT NULL;

UPDATE batch_stages bs
SET step_no = s.step_no
FROM (SELECT id, row_number() OVER (PARTITION BY batch_item_id ORDER BY sort_order, id) AS step_no FROM batch_stages) s
WHERE bs.id = s.id;
