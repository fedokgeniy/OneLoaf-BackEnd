#!/usr/bin/env python3
"""
Generates docs/db/data-dictionary.md from the live PostgreSQL schema.

Types, NULL, defaults, keys, CHECK constraints, indexes, triggers, views, functions and the rows of the
reference tables are read from the system catalog, so the dictionary always matches the schema created
by the migrations. Descriptions of tables and columns and the data quality expectations are kept below.

    PGHOST=localhost PGUSER=app_admin PGDATABASE=oneloaf PGPASSWORD=... \
        python3 tools/generate_data_dictionary.py > docs/db/data-dictionary.md
"""
import subprocess
import sys
from collections import defaultdict

# (table, block, purpose)
TABLES = [
    ("units", "Reference data", "Units of measure and the factor to the base unit of their dimension."),
    ("currencies", "Reference data", "ISO 4217 currencies in which prices and costs are stored."),
    ("stage_types", "Reference data", "Types of production stages and the equipment a stage uses by default."),
    ("ingredient_categories", "Reference data", "Ingredient categories; the flour and liquid flags are used for baker's percentages and hydration."),
    ("flour_types", "Reference data", "Grain types of flour."),
    ("users", "E1 Accounts", "Registered bakers and administrators; each user owns an isolated workspace (US-01 - US-04)."),
    ("kitchen_settings", "E3 Kitchen", "Cost parameters, currency and time zone of a user, one row per user (US-47 - US-49)."),
    ("kitchen_equipment", "E3 Kitchen", "Ovens and dough mixers of a user; the plan of a batch queues its loads on them (US-13, US-17, US-19)."),
    ("refresh_tokens", "E1 Accounts", "Hashes of the refresh tokens of signed-in browsers; a family is the chain of one sign-in (US-02)."),
    ("account_tokens", "E1 Accounts", "Hashes of the one-time links sent by e-mail: confirmation of the address and password reset (US-01, US-02)."),
    ("push_subscriptions", "E6 Notifications", "Web Push subscriptions of the user's devices for the Notification service (US-29)."),
    ("flours", "E3 Catalog", "Flour catalog of a user: grain type, protein percentage, grind (US-11)."),
    ("ingredients", "E3 Catalog", "Ingredient catalog of a user with a unit of measure (US-10)."),
    ("ingredient_prices", "E3 Prices", "Price history: every change is a new row; the price on date D is the row with the latest effective_from <= D (US-12, US-15)."),
    ("stock_movements", "E3 Stock", "Stock ledger of ingredients: purchases, batch consumption and returns, starter feedings, corrections; the stock is the sum of quantity."),
    ("recipes", "E2 Recipes", "Recipes and their variants; a variant stores only its differences from the parent (US-05 - US-09)."),
    ("recipe_ingredients", "E2 Recipes", "Ingredient lines of a recipe; in a variant a line replaces, removes or adds a line of the parent (US-05, US-07)."),
    ("recipe_stages", "E2 Recipes", "Ordered stages of a recipe with a duration range, proofing mode and temperature (US-05, US-09, US-16)."),
    ("recipe_stage_media", "E2 Recipes", "Photos and videos that show how to do a recipe stage: the file is in object storage, the database keeps the key."),
    ("batches", "E5 Production", "Production batches: plan, status, cost snapshot (US-20, US-26)."),
    ("batch_items", "E5 Production", "Recipe and number of loaves in a batch; starter, kneading cycles, reminder (US-17, US-18, US-29)."),
    ("batch_stages", "E5 Production", "Stage log of a batch: plan and actual times of every stage (US-21, US-23, US-24, KPI-1)."),
    ("batch_comments", "E5 Production", "Notes of the baker in the plan of a batch, each with the moment it was written."),
    ("starters", "E6 Starters", "Sourdough starters of a user (US-27, US-30)."),
    ("starter_feedings", "E6 Starters", "Feeding log of a starter (US-28)."),
    ("reminders", "E6 Notifications", "Queue of reminders processed by the Notification service (US-29)."),
    ("bake_records", "E7 History", "Baking history: one record per finished batch; rating, feedback, assistant analysis (US-31, US-32, US-36)."),
    ("bake_record_items", "E7 History", "Snapshot of what was baked; does not change when the recipe is edited or deleted (US-31)."),
    ("bake_record_photos", "E7 History", "Crumb photos: the file is in object storage, the database keeps the key (US-51)."),
    ("chat_conversations", "E8 Assistant", "Conversations with the AI assistant."),
    ("chat_messages", "E8 Assistant", "Messages of the user and the assistant, tool calls and their results (US-34 - US-36)."),
    ("published_recipes", "E9 Library", "Immutable published snapshot of a recipe (US-39, US-40)."),
    ("recipe_comments", "E9 Library", "Comments on published recipes (US-41)."),
    ("recipe_reactions", "E9 Library", "Reactions to published recipes: one reaction per user and recipe (US-41)."),
    ("content_reports", "E9 Moderation", "Reports on a recipe or a comment, handled by an administrator (LR-11)."),
]

COMMON = {
    "id": "Primary key, UUID generated by the database.",
    "owner_id": "Owner of the row (users.id). Every query of the services filters by it; triggers check that linked rows belong to the same owner (US-03).",
    "created_at": "Creation time (UTC).",
    "updated_at": "Time of the last change (UTC); maintained by a trigger.",
    "sort_order": "Display and execution order.",
    "currency": "Currency code (currencies.code).",
    "code": "Code of the reference row; primary key used by foreign keys.",
    "name": "Name.",
}

DESCRIPTIONS = {
    "units": {"dimension": "Dimension: mass, volume, count.",
              "factor_to_base": "Number of base units of the dimension (g, ml, pcs) in one unit: kg = 1000."},
    "currencies": {"code": "ISO 4217 code, three capital letters.",
                   "minor_units": "Digits after the decimal point; amounts are rounded to it."},
    "stage_types": {"is_fermentation": "Fermentation stage: its duration depends on temperature, so the plan uses a range.",
                    "default_uses_oven": "A new stage of this type uses the oven by default.",
                    "default_uses_mixer": "A new stage of this type uses the mixer by default."},
    "ingredient_categories": {"is_flour": "The ingredient is flour: the base of baker's percentages.",
                              "is_liquid": "The ingredient is a liquid: counted in hydration."},
    "users": {
        "email": "Login e-mail as entered by the user.",
        "normalized_email": "E-mail in upper case; unique, used to find the user at login.",
        "password_hash": "ASP.NET Core Identity v3 password hash: PBKDF2-HMAC-SHA256/512, at least 100000 iterations, salt of at least 16 bytes. The CHECK rejects plain text, MD5 and SHA-1 (NFR-04).",
        "display_name": "Name shown in the public library.",
        "role": "Role in the application: user - baker, admin - administrator (moderation, LR-11).",
        "last_login_at": "Time of the last login.",
        "blocked_at": "Time an administrator blocked the account; NULL while the user may sign in.",
        "email_confirmed_at": "When the owner opened the confirmation link; NULL - not confirmed, the account cannot sign in.",
    },
    "kitchen_settings": {
        "user_id": "Primary key and reference to the user (1:1 relationship).",
        "electricity_tariff_per_kwh": "Price of one kWh.",
        "packaging_cost_per_loaf": "Packaging cost per loaf (US-47).",
        "loss_rate_percent": "Loss rate added to the cost, 0-100 (US-48).",
        "labor_rate_per_hour": "Hourly rate of the baker's own work (US-49); NULL - labor is not included.",
        "time_zone": "IANA time zone for showing the plan and reminders.",
    },
    "kitchen_equipment": {
        "owner_id": "User the equipment belongs to.",
        "kind": "Kind: oven or mixer.",
        "name": "Name shown in the plan of a batch.",
        "sort_order": "Order within the kind.",
        "capacity_loaves": "Oven: loaves that fit in one load; NULL - not limited.",
        "power_kw": "Oven: power, kW - electricity line of the cost (US-13); NULL - electricity is not calculated.",
        "preheat_minutes": "Oven: minutes to reach the working temperature; the plan switches the oven on that early.",
        "bowl_capacity_kg": "Mixer: bowl capacity, kg of dough per knead (US-17).",
    },
    "refresh_tokens": {
        "user_id": "User who signed in.",
        "family_id": "Sign-in the token belongs to: all tokens of one chain of exchanges; revoked together.",
        "token_hash": "SHA-256 hash of the token in hex; the token itself is never stored.",
        "expires_at": "Moment after which the token is not accepted.",
        "rotated_at": "When the token was exchanged for the next one; a later use revokes the family.",
        "revoked_at": "When the token was revoked (sign-out or reuse detection); NULL - still valid.",
    },
    "account_tokens": {
        "user_id": "Account the link was sent to.",
        "purpose": "What the link does: confirm_email or reset_password.",
        "token_hash": "SHA-256 hash of the value in the link in hex; the value itself is never stored.",
        "expires_at": "Moment after which the link is not accepted (24 hours for a confirmation, 1 hour for a reset).",
        "used_at": "When the link was used; NULL - not used yet. A link works once.",
    },
    "push_subscriptions": {
        "user_id": "Owner of the device.",
        "endpoint": "URL of the browser push service; unique.",
        "p256dh": "Public key of the Web Push subscription (issued by the browser).",
        "auth": "Secret of the Web Push subscription (issued by the browser; not an application key).",
    },
    "flours": {
        "name": "Flour name; unique within the user.",
        "flour_type_code": "Grain type (flour_types.code).",
        "protein_percent": "Protein percentage, 0-100 (US-11).",
        "grind": "Grind: fine, medium, coarse, etc.",
        "notes": "Notes.",
    },
    "ingredients": {
        "name": "Ingredient name; unique within the user.",
        "category_code": "Category (ingredient_categories.code).",
        "unit_code": "Unit of measure (units.code); recipe quantities and prices of the ingredient use it (US-10).",
        "flour_id": "Flour from the catalog if the ingredient is flour; the recipe card shows its protein (US-11).",
        "track_stock": "The stock of the ingredient is kept: batches and starter feedings take from it. Switched on by the first purchase or correction.",
        "reorder_level": "Stock in the ingredient unit below which the ingredient is reported as low; NULL - no level.",
        "photo_key": "Photo of the ingredient or its pack: key of the file in object storage; NULL - no photo.",
        "photo_content_type": "Media type of the photo.",
    },
    "stock_movements": {
        "ingredient_id": "Ingredient.",
        "movement_type": "purchase, batch_consumption, batch_return, starter_feeding, adjustment, starter_ripened or starter_refed.",
        "quantity": "Signed quantity in the ingredient unit: purchases and returns are positive, consumption is negative.",
        "occurred_on": "Date of the movement.",
        "batch_id": "Batch that took or returned the quantity; NULL after the batch is deleted.",
        "feeding_id": "Starter feeding that took, gave back or produced the quantity.",
        "available_at": "Moment from which the quantity counts as stock; NULL - at once. Ripened starter becomes available at the expected peak.",
        "pack_count": "Purchase: number of packs.",
        "pack_size": "Purchase: content of one pack in the ingredient unit.",
        "total_cost": "Purchase: amount paid for all packs; it becomes the price of the purchase date.",
        "currency": "Purchase: currency of the amount.",
        "note": "Note of the baker; required for a correction.",
    },
    "ingredient_prices": {
        "ingredient_id": "Ingredient.",
        "price": "Price for per_quantity units of the ingredient.",
        "per_quantity": "Quantity in the ingredient unit that the price applies to, for example 1000 g.",
        "effective_from": "Date from which the price applies. The pair (ingredient_id, effective_from) is unique.",
    },
    "recipes": {
        "parent_recipe_id": "Parent recipe; NULL - base recipe, otherwise a variant (US-07).",
        "copied_from_published_recipe_id": "Publication the recipe was copied from into the workspace (attribution, US-42).",
        "photo_key": "Photo of the loaf: key of the file in object storage; NULL - no photo.",
        "photo_content_type": "Media type of the photo.",
        "title": "Recipe title.",
        "description": "Description. Always NULL for a variant: the value comes from the parent or from variant_overrides.",
        "yield_loaves": "Number of loaves the ingredient quantities are written for; scaling base (US-06). A variant has the value of its parent.",
        "loaf_weight_g": "Weight of one loaf, g. NULL for a variant (see description).",
        "variant_overrides": "Variants only: JSON object with the changed fields description, loafWeightG, notes. The structure is checked by fn_is_valid_variant_overrides.",
        "notes": "Notes. NULL for a variant (see description).",
        "is_archived": "The recipe is hidden from lists but kept for history.",
    },
    "recipe_ingredients": {
        "recipe_id": "Recipe.",
        "ingredient_id": "Ingredient from the catalog of the same user.",
        "quantity": "Quantity in the ingredient unit for recipes.yield_loaves loaves.",
        "is_optional": "Optional ingredient: not included in the cost and dough weight (US-09).",
        "note": "Comment on the line.",
        "replaces_item_id": "Variants only: line of the parent that this line replaces or removes.",
        "is_removed": "Variants only: the parent line is removed; requires replaces_item_id.",
    },
    "recipe_stages": {
        "recipe_id": "Recipe.",
        "name": "Stage name.",
        "stage_type_code": "Stage type (stage_types.code).",
        "min_duration_minutes": "Minimum duration, min (US-16).",
        "max_duration_minutes": "Maximum duration, min; not less than the minimum.",
        "active_minutes": "Hands-on work of the baker during the stage, min - labor line (US-49).",
        "proof_mode": "Proofing mode warm or cold; proof stages only (US-09).",
        "temperature_c": "Stage temperature, degrees C.",
        "uses_oven": "The stage uses the oven - counted in the electricity line.",
        "uses_mixer": "The stage uses the mixer.",
        "is_optional": "Optional stage (US-09).",
        "instructions": "Instructions.",
        "replaces_stage_id": "Variants only: stage of the parent that this stage replaces or removes.",
        "is_removed": "Variants only: the parent stage is removed; requires replaces_stage_id.",
    },
    "batches": {
        "name": "Batch name.",
        "status": "Status: planned -> in_progress -> done; planned/in_progress -> cancelled. Transitions are checked by a trigger.",
        "source": "How it was created: manual - form, assistant - AI assistant after confirmation (US-34).",
        "planned_start_at": "Planned start.",
        "ingredient_scale": "Share of the recipe quantities that is used, 0-1: below 1 the batch is baked from what is in stock, the loaves stay.",
        "planned_ready_from": "Start of the ready window (US-16).",
        "planned_ready_to": "End of the ready window.",
        "actual_start_at": "Actual start; set when the first stage starts.",
        "completed_at": "Actual completion; required for done.",
        "paused_at": "When the baker paused the batch; NULL while the stages follow the clock. Only a batch in progress can be paused.",
        "price_date": "Date of the ingredient prices used for the planned cost (US-15).",
        "total_cost": "Planned cost computed by sp_build_batch_plan; NULL if prices are missing.",
        "notes": "Notes.",
    },
    "batch_comments": {
        "batch_id": "Batch.",
        "body": "Text of the note.",
    },
    "batch_items": {
        "batch_id": "Batch.",
        "recipe_id": "Recipe or variant.",
        "starter_id": "Starter used for this item.",
        "loaves": "Number of loaves, > 0.",
        "starter_amount_g": "Starter to prepare, g (US-18).",
        "kneading_cycles": "Number of kneading cycles for the mixer bowl (US-17).",
        "starter_reminder_minutes": "Minutes before kneading to remind about the starter (US-29); NULL - no reminder.",
    },
    "batch_stages": {
        "batch_item_id": "Batch item.",
        "recipe_stage_id": "Recipe stage the plan was built from; used to reset to the recipe (US-21).",
        "name": "Stage name at planning time.",
        "stage_type_code": "Stage type (stage_types.code).",
        "planned_min_minutes": "Planned minimum duration in this batch; copied from the recipe, can be changed for this batch only (US-21).",
        "planned_max_minutes": "Planned maximum duration in this batch.",
        "planned_start_at": "Planned start of the stage.",
        "planned_end_min_at": "Planned end with minimum durations.",
        "planned_end_max_at": "Planned end with maximum durations.",
        "actual_start_at": "Actual start - button \"Start\" (US-23).",
        "actual_end_at": "Actual end - button \"Complete\".",
        "status": "Status: pending, running, done, skipped; running/done are set by a trigger from the actual times.",
        "extended_minutes": "Minutes the stage was extended by (US-24).",
        "paused_seconds": "Seconds the running stage stood still while its batch was paused; not part of its actual duration.",
        "is_overridden": "Stage settings were changed for this batch only (US-21).",
        "actual_temperature_c": "Actual temperature, degrees C (deviation analysis, US-36).",
        "note": "Note of the baker.",
        "step_no": "Number of the recipe stage in the item; the loads of one oven or mixer stage share it.",
        "equipment_id": "Oven or mixer of a load; chosen by the equipment queue.",
        "load_no": "Number of the load within the stage, from 1; NULL for a stage without loads.",
        "load_count": "Number of loads of the stage.",
        "loaves": "Loaves in an oven load.",
        "dough_weight_g": "Dough in a mixer load, g.",
        "preheat_start_at": "When to switch the oven on so that it is hot for this load; NULL - it is already hot.",
    },
    "starters": {
        "name": "Name; unique within the user.",
        "flour_id": "Flour the starter is fed with.",
        "ingredient_id": "The starter as an ingredient of the category starter: recipes use it, its stock is the ripe starter. Same name as the starter.",
        "usable_share": "Share of the fed starter that becomes stock when it is ripe, 0-1; the rest stays for the next feeding.",
        "flour_ingredient_id": "Ingredient whose stock a feeding takes the flour from.",
        "water_ingredient_id": "Ingredient whose stock a feeding takes the water from.",
        "hydration_percent": "Hydration, % (US-27).",
        "feeding_mode": "Mode: regular, weekly, fridge.",
        "feeding_interval_hours": "Interval between feedings, h.",
        "rise_hours": "Time from feeding to peak activity, h (US-30).",
        "is_active": "The starter is in use; reminders are created for active starters only.",
        "notes": "Notes.",
    },
    "starter_feedings": {
        "starter_id": "Starter.",
        "fed_at": "Feeding time.",
        "flour_g": "Flour, g.",
        "water_g": "Water, g.",
        "starter_kept_g": "Starter kept, g.",
        "flour_ingredient_id": "Flour ingredient this feeding used; the usual flour of the starter when not chosen (trigger).",
        "water_ingredient_id": "Water ingredient this feeding used; the usual water of the starter when not chosen (trigger).",
        "temperature_c": "Room temperature, degrees C.",
        "next_feeding_at": "Next feeding; computed by a trigger if not given (US-28).",
        "expected_peak_at": "Expected peak activity; computed by a trigger (US-30).",
        "note": "Note.",
    },
    "reminders": {
        "kind": "Kind: starter_feeding, before_kneading, stage_start.",
        "starter_id": "Starter.",
        "batch_item_id": "Batch item (reminder before kneading).",
        "batch_stage_id": "Batch stage.",
        "due_at": "When to send.",
        "channel": "Channel: push or email.",
        "status": "Status: scheduled, sent, cancelled, failed.",
        "message": "Notification text.",
        "sent_at": "Time of sending; required for sent.",
        "attempts": "Number of delivery attempts.",
    },
    "bake_records": {
        "batch_id": "Batch the record was created from; unique. NULL if the batch was deleted.",
        "baked_on": "Bake date.",
        "total_loaves": "Total loaves - snapshot of the sum of bake_record_items.loaves.",
        "total_cost": "Cost with the prices of the bake date - snapshot; NULL if prices were missing (US-31).",
        "rating": "Rating 1-5 (US-32).",
        "comment": "Feedback of the baker (US-32).",
        "assistant_analysis": "Analysis of the result by the AI assistant (UC-02, US-36).",
        "analysis_at": "Time of the analysis.",
    },
    "bake_record_items": {
        "bake_record_id": "History record.",
        "recipe_id": "Recipe; NULL if the recipe was deleted.",
        "recipe_title": "Recipe title at bake time.",
        "loaves": "Number of loaves.",
        "cost": "Cost of the item on the bake date; NULL if prices were missing.",
    },
    "recipe_stage_media": {
        "recipe_stage_id": "Recipe stage the photo or video belongs to.",
        "storage_key": "Key of the file in object storage.",
        "content_type": "MIME type: image/* for a photo, video/* for a video.",
        "caption": "What the photo or video shows.",
    },
    "bake_record_photos": {
        "bake_record_id": "History record.",
        "storage_key": "Key of the file in object storage.",
        "content_type": "MIME type of the image.",
    },
    "chat_conversations": {"title": "Conversation title."},
    "chat_messages": {
        "conversation_id": "Conversation.",
        "role": "Author: user, assistant or tool (tool result).",
        "content": "Message text.",
        "tool_name": "Name of the backend tool (for example calculate_cost); required for role = tool and with tool_payload.",
        "tool_payload": "JSON object: arguments of a tool call or its result. Numbers in the assistant answer come from here (US-35).",
        "input_tokens": "LLM input tokens - budget control (NFR-11).",
        "output_tokens": "LLM output tokens.",
    },
    "published_recipes": {
        "author_id": "Author of the publication.",
        "source_recipe_id": "Working copy the publication was made from; NULL if it was deleted.",
        "title": "Title in the catalog.",
        "description": "Description.",
        "snapshot": "JSON snapshot of the recipe (schemaVersion 1: yieldLoaves, loafWeightG, ingredients[], stages[]); immutable, structure checked by fn_is_valid_recipe_snapshot (US-39).",
        "status": "Status: published, unpublished, removed (removed by a moderator).",
        "published_at": "Publication time.",
        "unpublished_at": "Time of unpublishing; required for unpublished.",
        "removed_reason": "Reason of removal by a moderator; required for removed (LR-11).",
    },
    "recipe_comments": {
        "published_recipe_id": "Publication.",
        "author_id": "Author of the comment.",
        "body": "Text; not empty.",
        "is_removed": "Hidden by a moderator.",
        "edited_at": "Time of the last edit; maintained by a trigger.",
    },
    "recipe_reactions": {
        "published_recipe_id": "Publication; part of the composite primary key.",
        "user_id": "User; part of the composite primary key.",
        "reaction": "Reaction: like, love, want_to_bake.",
    },
    "content_reports": {
        "reporter_id": "User who reported.",
        "published_recipe_id": "Reported publication (exactly one target).",
        "comment_id": "Reported comment (exactly one target).",
        "reason": "Reason of the report.",
        "status": "Status: open, resolved, rejected.",
        "resolved_by_id": "Administrator who handled the report.",
        "resolved_at": "Time of handling; required for resolved/rejected.",
    },
}

# Data quality expectations: what must be true for the data of each table and how it is ensured.
# [C] constraint/trigger in the database (cannot be violated), [M] monitored by v_data_quality_issues.
QUALITY = {
    "units": ["[C] Code in lower-case Latin letters; dimension from a closed list; factor > 0.",
              "[C] Changed only by migrations (the services have no write access)."],
    "currencies": ["[C] Code of three capital letters (ISO 4217); 0-4 digits after the decimal point."],
    "stage_types": ["[C] Code in snake_case; name is unique."],
    "ingredient_categories": ["[C] A category cannot be flour and liquid at the same time."],
    "flour_types": ["[C] Code in snake_case; name is unique."],
    "users": ["[C] E-mail is unique regardless of case (normalized_email = upper(email)) and has an address format.",
              "[C] The password is stored only as a strong hash (fn_is_strong_password_hash).",
              "[C] Display name is not blank; role from a closed list."],
    "kitchen_settings": ["[C] At most one row per user (PK = user_id).",
                         "[C] Tariff, packaging, labor rate >= 0; loss rate 0-100 %.",
                         "[C] Currency from the currencies reference table.",
                         "[M] Ingredient prices are in the currency of the kitchen (price_currency_mismatch)."],
    "kitchen_equipment": ["[C] Kind from a closed list; a mixer has a bowl capacity and no oven columns, an oven has no bowl capacity.",
                          "[C] Capacity, power, bowl > 0; heat-up time 0-600 minutes."],
    "push_subscriptions": ["[C] Endpoint is unique; subscription keys are required."],
    "refresh_tokens": ["[C] Only the SHA-256 hash of a token is stored (64 hex characters), unique.",
                       "[C] A token expires after it was created; tokens are deleted with the account."],
    "account_tokens": ["[C] Only the SHA-256 hash of a link value is stored (64 hex characters), unique.",
                       "[C] A link expires after it was created; links are deleted with the account."],
    "flours": ["[C] Name is unique within the user; protein 0-100 %."],
    "ingredients": ["[C] Name is unique within the user; category and unit from reference tables.",
                    "[C] Linked flour from the catalog of the same user (trigger).",
                    "[M] An ingredient used in an active recipe has a price for today (missing_price)."],
    "ingredient_prices": ["[C] At most one price per date; price >= 0; quantity > 0; currency from the reference table.",
                          "[C] Old prices are kept: a change is a new row."],
    "stock_movements": ["[C] Quantity is not zero and its sign matches the movement type.",
                        "[C] A purchase has packs, a pack size, an amount and a currency; a correction has a note.",
                        "[C] The batch and the feeding of a movement belong to the owner of the ingredient (trigger).",
                        "[M] An ingredient with kept stock is not below its reorder level (v_low_stock)."],
    "recipes": ["[C] Title is not blank; yield > 0; weight > 0.",
                "[C] The parent is a recipe of the same user; cycles and depth > 10 are rejected; a variant has the yield of its parent.",
                "[C] description/loaf_weight_g/notes of a variant are empty; changes only in variant_overrides with a checked structure.",
                "[M] An active recipe has ingredients and stages (recipe_without_ingredients, recipe_without_stages)."],
    "recipe_ingredients": ["[C] Quantity >= 0; ingredient of the same user.",
                           "[C] Replacing/removing only in a variant and only lines of the parent; a parent line is changed at most once."],
    "recipe_stages": ["[C] 0 <= min <= max; active time <= max; temperature -30..350 C; proofing mode only for proof stages.",
                      "[C] Replacing/removing only in a variant and only stages of the parent."],
    "batches": ["[C] Created only with status planned; status changes follow the life cycle.",
                "[C] Ready window not before the start; done requires completed_at; completed_at >= actual_start_at.",
                "[C] Only a batch in progress is paused.",
                "[M] A planned batch is not overdue by more than a day (overdue_planned_batch)."],
    "batch_comments": ["[C] The text is not blank."],
    "batch_items": ["[C] Loaves > 0; recipe and starter of the same user; kneading cycles > 0."],
    "batch_stages": ["[C] Planned times are ordered; the actual end is not before the start and not without a start.",
                     "[C] done requires both actual times; the recipe stage belongs to the item recipe.",
                     "[M] A finished batch has a complete stage log (incomplete_stage_log, KPI-1)."],
    "starters": ["[C] Name is unique within the user; hydration > 0; interval > 0.",
                 "[M] An active starter is fed at least every two intervals (starter_feeding_overdue)."],
    "starter_feedings": ["[C] Flour and water >= 0; next feeding and peak are later than the feeding."],
    "reminders": ["[C] At least one target; the target belongs to the owner of the reminder.",
                  "[C] At most one scheduled feeding reminder per starter; sent requires sent_at."],
    "bake_records": ["[C] One record per batch; rating 1-5; amounts >= 0.",
                     "[C] Created by a trigger when the batch is finished; amounts are a snapshot on the bake date."],
    "bake_record_items": ["[C] Loaves > 0; cost >= 0; recipe of the same user."],
    "recipe_stage_media": ["[C] File key and MIME type are required; the MIME type is an image or a video."],
    "bake_record_photos": ["[C] File key and MIME type are required."],
    "chat_conversations": ["[C] Belongs to one user; deleted together with the account (LR-06)."],
    "chat_messages": ["[C] A tool message has tool_name; tool_payload is a JSON object and only together with tool_name; tokens >= 0."],
    "published_recipes": ["[C] The snapshot follows the documented structure and does not change after publishing.",
                          "[C] The source is a recipe of the author; removed requires a reason; a publication removed by a moderator cannot be republished."],
    "recipe_comments": ["[C] Text is not empty; edited_at is maintained by a trigger."],
    "recipe_reactions": ["[C] One reaction per user and publication (composite PK)."],
    "content_reports": ["[C] Exactly one target; only an administrator resolves reports; status is consistent with resolved_at."],
}

FUNC_DESC = {
    "fn_is_strong_password_hash": "Checks the password hash format: Identity v3, PBKDF2-HMAC-SHA256/512, >= 100000 iterations, salt >= 16 bytes (NFR-04).",
    "fn_is_valid_variant_overrides": "Checks the structure of recipes.variant_overrides: object with the optional keys description, loafWeightG, notes.",
    "fn_is_valid_recipe_snapshot": "Checks the structure of published_recipes.snapshot (schemaVersion 1).",
    "fn_recipe_effective_ingredients": "Full ingredient list of a recipe or variant along the chain of parents (US-07).",
    "fn_recipe_effective_stages": "Full ordered stage list of a recipe or variant (US-07).",
    "fn_recipe_effective_header": "Title, yield, description, weight and notes of a recipe with the variant changes applied.",
    "fn_price_on_date": "Ingredient price valid on a date: the latest one with effective_from <= date (US-15).",
    "fn_recipe_timeline": "Planned start and end window of every stage for a given start (US-16).",
    "fn_recipe_ready_window": "Ready window for a given start (US-16).",
    "fn_recipe_start_window": "Start window for a desired ready time - planning backwards (US-52).",
    "fn_dough_weight_g": "Dough weight for N loaves, g (ml counted as g; pieces and optional lines excluded).",
    "fn_kneading_cycles": "Number of kneads for N loaves in the mixers of the owner; NULL if the kitchen has no mixer (US-17).",
    "fn_starter_amount_g": "Starter for N loaves, g (US-18).",
    "fn_recipe_cost": "Cost of N loaves with the prices of a date: ingredients, electricity of every oven load and of heating the ovens up, packaging, labor, loss, total (US-14, US-15, US-47 - US-49).",
    "fn_assert_same_owner": "Raises 23000 if a linked row belongs to another workspace (US-03).",
    "fn_create_bake_record": "Creates the history record of a finished batch with the local date of the kitchen and a cost snapshot that follows the ingredient scale of the batch; idempotent (US-31).",
    "fn_random_disabled_password_hash": "Valid PBKDF2 hash of random bytes: blocks the login of an anonymized account.",
    "fn_mask_email": "Masks an e-mail: baker@example.com -> b***@e***.com.",
    "fn_mask_name": "Masks a name word by word: Anna Baker -> A*** B***.",
    "fn_refresh_bake_statistics": "Refreshes mv_bake_statistics without blocking readers; SECURITY DEFINER so that app_write can call it.",
    "sp_build_batch_plan": "Builds the plan of a planned batch: stages, one per load for the stages that use an oven or a mixer of the kitchen, queued on the equipment together with the other active batches; kneads, starter, reminders, ready window, cost; scaled by ingredient_scale (US-16 - US-20, US-29).",
    "fn_stock_balance": "Stock of an ingredient now, in its unit.",
    "fn_stock_balance_at": "Stock of an ingredient at a moment: movements that are not available yet (ripening starter) do not count.",
    "fn_starter_feeding_cost": "Cost of one gram of a starter after a feeding: flour and water at their prices of that day plus the kept starter at its previous price; NULL when a price is missing.",
    "trg_starters_ingredient_before": "A new starter gets its ingredient of the category starter: adopted by name or created.",
    "trg_starters_name_sync": "Renaming a starter renames its ingredient.",
    "trg_ingredients_starter_name_sync": "Renaming the ingredient of a starter renames the starter.",
    "trg_starters_ingredient_after_delete": "A deleted starter takes its ingredient with it unless a recipe uses it.",
    "fn_batch_ingredient_needs": "Ingredient quantities of a batch for the full recipe, summed over its items.",
    "fn_batch_stock_check": "Needed (full and scaled) quantity and the stock at the planned start of every ingredient of a batch whose stock is kept.",
    "sp_apply_batch_stock": "Replaces the stock consumption of a batch with the consumption of its current plan.",
    "sp_return_batch_stock": "Returns to the stock what a batch took and has not returned yet.",
    "trg_stock_movements_validate": "A stock movement, its batch and its feeding belong to one workspace.",
    "trg_starters_stock_links_validate": "The ingredients a starter is fed with belong to the owner of the starter.",
    "trg_starter_feedings_stock": "A feeding takes its flour and water from the stock, sets the price of the starter to what it was fed, returns the ripe starter that is left and adds the usable share at the expected peak.",
    "trg_starter_feedings_ingredients_before": "A feeding uses the usual flour and water of its starter unless others are named; they belong to the owner of the starter.",
    "sp_extend_batch_stage": "Extends a stage by N minutes and re-plans the equipment queue of the kitchen (US-24).",
    "sp_pause_batch": "Pauses a batch in progress: its stages stop following the clock and its reminders to heat the oven are withdrawn.",
    "sp_resume_batch": "Resumes a paused batch: the running stages end later by the time of the pause; the following stages, the ready window and the reminders move with them.",
    "sp_start_batch_stage": "Starts a pending stage at a moment and re-plans the equipment queue of the kitchen; the first start moves the batch there; optionally leaves a push notification (US-23).",
    "sp_start_batch": "Starts the stages of the kitchen of a batch that can run now and re-plans the equipment queue (US-23).",
    "sp_complete_batch_stage": "Ends a running stage, starts the stages of the kitchen that can run now, completes the batch after its last stage and re-plans the equipment queue (US-23, US-31).",
    "fn_advance_batches": "Clock tick: ends the running stages of the batches that are not paused whose latest planned end has passed, starts the following ones and completes finished batches; returns the completed batches (US-23).",
    "fn_kitchen_date": "Date of a moment in the time zone of the kitchen of a user; history records, feedings and their stock movements use it.",
    "fn_batch_kneading_figures": "Dough weight, kneading cycles and starter amount per recipe of a batch, for the merged loaves and the ingredient scale of the batch (US-22).",
    "sp_skip_batch_stage": "Skips a pending stage, starts the stages that became ready and completes the batch when no stage is left open (US-23).",
    "fn_kitchen_today": "Current date in the time zone of the kitchen of a user; the current price, the data quality checks and the stock movements use it instead of the server date (US-12).",
    "fn_equipment_loads": "Splits loaves (ovens) or grams of dough (mixers) into loads of the equipment of a kitchen, the largest first, round after round; no rows if the kitchen has no such equipment (US-13, US-17, US-19).",
    "sp_schedule_equipment": "Re-plans the pending stages of all active batches of a kitchen: a stage starts when the previous stages of its item have taken their longest time and, for a load, when an oven or mixer that holds it is free and hot; the ready window runs from the shortest to the longest time of all stages; moves the reminders (US-17, US-19, US-20, US-24).",
    "sp_begin_batch_stage": "Marks a stage as started at a moment on the given equipment; used by the procedures that start stages (US-23).",
    "sp_start_ready_stages": "Starts every pending stage of the batches in progress of a kitchen whose previous stages are over and whose oven or mixer is free (US-23).",
    "sp_replan_planned_batches": "Rebuilds the plans of the planned batches of a kitchen after its equipment has changed (US-13).",
    "sp_publish_recipe": "Publishes an immutable JSON snapshot of the recipe to the shared library and returns its id (US-39).",
    "sp_anonymize_user": "Removes personal data and the workspace of a user; public contributions stay as \"Anonymous baker\" (GDPR).",
    "trg_set_updated_at": "Sets updated_at = now().",
    "trg_recipes_validate": "Parent is a recipe of the same owner; no cycles; depth <= 10; variant yield = parent yield; a recipe cannot move to another workspace.",
    "trg_flour_link_validate": "The flour of an ingredient or starter is from the catalog of the same owner.",
    "trg_recipe_ingredients_validate": "Ingredient of the same owner; replacing/removing lines only in a variant and only lines of the parent.",
    "trg_recipe_stages_validate": "Replacing/removing stages only in a variant and only stages of the parent; proof_mode only for proof stages.",
    "trg_batch_items_validate": "Recipe and starter of the item belong to the batch owner.",
    "trg_batch_stages_validate": "The recipe stage belongs to the recipe of the batch item.",
    "trg_reminders_validate": "Starter, item or stage of a reminder belong to its owner.",
    "trg_bake_records_validate": "The batch of a history record belongs to its owner.",
    "trg_bake_record_items_validate": "The recipe of a history item belongs to the owner of the record.",
    "trg_published_recipes_validate": "The source is a recipe of the author; snapshot and author of the publication are immutable.",
    "trg_content_reports_validate": "Only an administrator resolves a report; sets resolved_at.",
    "trg_batches_status_before": "Batch life cycle planned -> in_progress -> done | cancelled; sets actual_start_at and completed_at.",
    "trg_batches_status_after": "On done creates the history record; on done/cancelled cancels scheduled reminders.",
    "trg_batch_stages_progress_before": "Stage status follows the actual times (US-23).",
    "trg_batch_stages_progress_after": "The start of the first stage moves the batch to in_progress.",
    "trg_starter_feedings_schedule_before": "Computes the next feeding and the expected peak (US-28, US-30).",
    "trg_starter_feedings_schedule_after": "Replaces the scheduled feeding reminder of the starter (US-29).",
    "trg_published_recipes_status": "Publication status rules; sets unpublished_at; a publication removed by a moderator cannot be republished.",
    "trg_recipe_comments_edited": "Sets edited_at when the comment text changes.",
}

VIEW_DESC = {
    "v_users_masked": "Users without personal data in clear text: masked e-mail and name, dates without time. For the app_read role.",
    "v_ingredient_current_prices": "Price of each ingredient valid today; NULL - no price yet (US-12).",
    "v_recipe_effective_ingredients": "Full composition of every recipe and variant; is_inherited - the line comes from a parent (US-07, US-08).",
    "v_batch_stage_log": "Plan and actual times of the stages: start delay and deviation of the duration from the planned range (US-23, US-36).",
    "v_batch_log_completeness": "Per batch: number of stages and of stages with full actual times - the basis of KPI-1.",
    "v_public_catalog": "Published recipes with author name, number of comments and reactions (US-40).",
    "v_low_stock": "Ingredients with kept stock that are below their reorder level, or below zero when no level is set.",
    "v_data_quality_issues": "Data quality issues that depend on time or several tables: missing price, empty recipe, overdue batch, incomplete stage log, overdue feeding.",
    "mv_bake_statistics": "Per baker and recipe: number of bakes and loaves, average rating, average cost per loaf, first and last bake. Refreshed by fn_refresh_bake_statistics().",
}

ON_DELETE = {"a": "NO ACTION", "r": "RESTRICT", "c": "CASCADE", "n": "SET NULL", "d": "SET DEFAULT"}
KIND = {"f": "function", "p": "procedure"}


def q(sql: str):
    out = subprocess.run(["psql", "-X", "-tA", "-F", "\t", "-v", "ON_ERROR_STOP=1", "-c", sql],
                         check=True, capture_output=True, text=True).stdout
    return [line.split("\t") for line in out.splitlines() if line]


def esc(s: str) -> str:
    return s.replace("|", "\\|")


def main():
    base_tables = {r[0] for r in q("SELECT relname FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind = 'r'")}
    known = {t for t, _, _ in TABLES}
    missing = base_tables - known - {"__ef_migrations_history"}
    if missing:
        raise SystemExit(f"Tables without description: {sorted(missing)}")

    cols = defaultdict(list)
    for t, c, typ, notnull, default in q("""
        SELECT c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull,
               coalesce(pg_get_expr(d.adbin, d.adrelid), '')
        FROM pg_attribute a
        JOIN pg_class c ON c.oid = a.attrelid
        LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'v', 'm') AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY c.relname, a.attnum"""):
        cols[t].append((c, typ, notnull == "f", default))

    pk = defaultdict(list)
    for t, c in q("""
        SELECT cl.relname, a.attname FROM pg_constraint con
        JOIN pg_class cl ON cl.oid = con.conrelid
        JOIN LATERAL unnest(con.conkey) WITH ORDINALITY k(attnum, ord) ON true
        JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.attnum
        WHERE con.contype = 'p' AND cl.relnamespace = 'public'::regnamespace ORDER BY cl.relname, k.ord"""):
        pk[t].append(c)

    fks = defaultdict(list)
    fk_cols = defaultdict(dict)
    for t, name, col, ref_t, ref_c, deltype, deferrable in q("""
        SELECT cl.relname, con.conname, a.attname, rcl.relname, ra.attname, con.confdeltype, con.condeferrable
        FROM pg_constraint con
        JOIN pg_class cl ON cl.oid = con.conrelid
        JOIN pg_class rcl ON rcl.oid = con.confrelid
        JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = con.conkey[1]
        JOIN pg_attribute ra ON ra.attrelid = con.confrelid AND ra.attnum = con.confkey[1]
        WHERE con.contype = 'f' AND cl.relnamespace = 'public'::regnamespace ORDER BY cl.relname, con.conname"""):
        rule = ON_DELETE[deltype] + (", DEFERRABLE INITIALLY DEFERRED" if deferrable == "t" else "")
        fks[t].append((name, col, ref_t, ref_c, rule))
        fk_cols[t][col] = f"FK ({ref_t})"

    checks = defaultdict(list)
    for t, name, definition in q("""
        SELECT cl.relname, con.conname, pg_get_constraintdef(con.oid)
        FROM pg_constraint con JOIN pg_class cl ON cl.oid = con.conrelid
        WHERE con.contype = 'c' AND cl.relnamespace = 'public'::regnamespace ORDER BY cl.relname, con.conname"""):
        checks[t].append((name, definition.removeprefix("CHECK ")))

    indexes = defaultdict(list)
    unique_cols = defaultdict(set)
    for t, name, definition, is_unique, is_primary in q("""
        SELECT t.relname, i.relname, pg_get_indexdef(ix.indexrelid), ix.indisunique, ix.indisprimary
        FROM pg_index ix JOIN pg_class i ON i.oid = ix.indexrelid JOIN pg_class t ON t.oid = ix.indrelid
        WHERE t.relnamespace = 'public'::regnamespace ORDER BY t.relname, i.relname"""):
        if is_primary == "t":
            continue
        cols_part = definition[definition.index("(") + 1: definition.rindex(")")]
        where = definition.split(" WHERE ", 1)[1] if " WHERE " in definition else ""
        if where:
            cols_part = definition[definition.index("(") + 1: definition.index(") WHERE")]
        indexes[t].append((name, cols_part, is_unique == "t", where))
        if is_unique == "t" and "," not in cols_part and not where:
            unique_cols[t].add(cols_part.strip())

    triggers = defaultdict(list)
    for t, name, definition, func in q("""
        SELECT c.relname, tg.tgname, pg_get_triggerdef(tg.oid), p.proname
        FROM pg_trigger tg JOIN pg_class c ON c.oid = tg.tgrelid JOIN pg_proc p ON p.oid = tg.tgfoid
        WHERE NOT tg.tgisinternal AND c.relnamespace = 'public'::regnamespace ORDER BY c.relname, tg.tgname"""):
        when = definition.split(" ON ")[0].split(" ", 3)[-1]           # e.g. BEFORE UPDATE OF status
        when = when.replace(name + " ", "")
        triggers[t].append((name, when, FUNC_DESC[func]))

    w = sys.stdout.write
    w("# OneLoaf data dictionary\n\n")
    w("> Generated by `tools/generate_data_dictionary.py` from the schema created by the migrations: types, keys, constraints, "
      "indexes, triggers and reference values are read from the PostgreSQL system catalog.\n\n")
    w(f"**DBMS:** PostgreSQL 16. **Schema:** `public`. **Tables:** {len(TABLES)} "
      "(plus the service table `__ef_migrations_history` with the history of applied migrations). "
      "**Layers:** one transactional (OLTP) layer with views on top of it, see [design.md](design.md#data-layers).\n\n")
    w("## Conventions\n\n")
    w("- Table and column names are `snake_case`. Primary keys are `uuid` with `DEFAULT gen_random_uuid()`; reference tables use a text code.\n")
    w("- Points in time are `timestamp with time zone` (stored in UTC); dates without time are `date`.\n")
    w("- Money and quantities are `numeric(p,s)`: exact decimal arithmetic without `float` rounding errors.\n")
    w("- Classifications with attributes (units, currencies, stage types, categories, flour types) are reference tables with foreign keys. "
      "Closed sets of states the logic depends on (statuses, roles, reminder kinds) are `varchar(32)` with a CHECK `ck_<table>_<column>`.\n")
    w("- JSON (`jsonb`) is used only in three columns with a documented and checked structure: `recipes.variant_overrides`, "
      "`published_recipes.snapshot`, `chat_messages.tool_payload` (see [design.md](design.md#json-columns)).\n")
    w("- Constraint names: `pk_` primary key, `fk_<table>_<referenced>_<column>` foreign key, `ux_` unique index, "
      "`ix_` index, `ck_` CHECK, `trg_` trigger.\n\n")
    w("**Key:** PK - primary key, FK - foreign key (referenced table in brackets), UQ - unique value. "
      "**Data quality:** [C] - guaranteed by a database constraint or trigger, [M] - monitored by the view "
      "`v_data_quality_issues` (the rule depends on time or on several tables and cannot be a constraint).\n\n")

    w("## Tables\n\n| # | Table | Block | Purpose |\n|---|---|---|---|\n")
    for i, (t, block, purpose) in enumerate(TABLES, 1):
        w(f"| {i} | [`{t}`](#{t}) | {block} | {purpose} |\n")
    w("\nOther sections: [reference values](#reference-values), [views](#views), "
      "[functions and procedures](#functions-and-procedures)\n\n")

    for t, block, purpose in TABLES:
        w(f"## {t}\n\n**Block:** {block}. {purpose}\n\n")
        w("**Data quality expectations**\n\n")
        for item in QUALITY[t]:
            w(f"- {item}\n")
        w("\n| Column | Type | Null | Default | Key | Description |\n|---|---|---|---|---|---|\n")
        for c, typ, nullable, default in cols[t]:
            keys = []
            if c in pk[t]:
                keys.append("PK")
            if c in fk_cols[t]:
                keys.append(fk_cols[t][c])
            if c in unique_cols[t]:
                keys.append("UQ")
            desc = DESCRIPTIONS.get(t, {}).get(c) or COMMON.get(c)
            if desc is None:
                raise SystemExit(f"No description for {t}.{c}")
            w(f"| `{c}` | `{typ}` | {'yes' if nullable else 'no'} | {f'`{esc(default)}`' if default else ''} | "
              f"{', '.join(keys)} | {desc} |\n")
        w("\n")
        if len(pk[t]) > 1:
            w(f"Composite primary key: `({', '.join(pk[t])})`.\n\n")
        if fks[t]:
            w("**Foreign keys**\n\n| Constraint | Column | References | ON DELETE |\n|---|---|---|---|\n")
            for name, col, ref_t, ref_c, rule in fks[t]:
                w(f"| `{name}` | `{col}` | `{ref_t}.{ref_c}` | {rule} |\n")
            w("\n")
        if indexes[t]:
            w("**Indexes** (besides the primary key)\n\n| Index | Columns | Unique | Condition |\n|---|---|---|---|\n")
            for name, cols_part, uniq, where in indexes[t]:
                w(f"| `{name}` | `{cols_part}` | {'yes' if uniq else 'no'} | {f'`{esc(where)}`' if where else ''} |\n")
            w("\n")
        if checks[t]:
            w("**CHECK constraints**\n\n| Constraint | Condition |\n|---|---|\n")
            for name, definition in checks[t]:
                w(f"| `{name}` | `{esc(definition)}` |\n")
            w("\n")
        if triggers[t]:
            w("**Triggers**\n\n| Trigger | When | What it does |\n|---|---|---|\n")
            for name, when, desc in triggers[t]:
                w(f"| `{name}` | {when} | {esc(desc)} |\n")
            w("\n")

    w("## Reference values\n\nInserted by the `InitialSchema` migration (EF Core `HasData`, source "
      "`src/OneLoaf.Infrastructure/Persistence/ReferenceData.cs`) and included in `db/schema.sql`.\n\n")
    for t in ["units", "currencies", "stage_types", "ingredient_categories", "flour_types"]:
        names = [c for c, _, _, _ in cols[t]]
        order = "sort_order" if "sort_order" in names else "code"
        rows = q(f"SELECT {', '.join(names)} FROM {t} ORDER BY {order}")
        w(f"### {t}\n\n| {' | '.join(names)} |\n|{'---|' * len(names)}\n")
        for r in rows:
            w("| " + " | ".join({'t': 'yes', 'f': 'no'}.get(v, v) for v in r) + " |\n")
        w("\n")

    w("## Views\n\n")
    for v, kind in q("""
        SELECT c.relname, c.relkind
        FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('v', 'm') ORDER BY c.relname"""):
        w(f"### {v}\n\n{'Materialized view. ' if kind == 'm' else ''}{VIEW_DESC[v]}\n\n")
        w("| Column | Type |\n|---|---|\n")
        for c, typ, _, _ in cols[v]:
            w(f"| `{c}` | `{typ}` |\n")
        w("\n")

    w("## Functions and procedures\n\nTrigger functions are listed above in the sections of their tables.\n\n")
    w("| Name | Kind | Arguments | Result | Description |\n|---|---|---|---|---|\n")
    for name, kind, args, result, secdef in q("""
        SELECT p.proname, p.prokind, pg_get_function_identity_arguments(p.oid),
               coalesce(pg_get_function_result(p.oid), ''), p.prosecdef
        FROM pg_proc p
        WHERE p.pronamespace = 'public'::regnamespace AND p.prorettype <> 'trigger'::regtype
        ORDER BY p.prokind, p.proname"""):
        kind_txt = KIND.get(kind, kind) + (", SECURITY DEFINER" if secdef == "t" else "")
        if len(result) > 60:
            result = result.split("(")[0] + "(...)"
        args_txt = f"`{esc(args)}`" if args else "-"
        result_txt = f"`{esc(result)}`" if result else "-"
        w(f"| `{name}` | {kind_txt} | {args_txt} | {result_txt} | {esc(FUNC_DESC[name])} |\n")


if __name__ == "__main__":
    main()
