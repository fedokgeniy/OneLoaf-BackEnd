# Concepts

The model behind the API, in the order a baker meets it.

## Workspace and isolation

Everything a user creates — flours, ingredients and their prices, recipes, starters, batches, history, conversations —
is their private **workspace**. Only the shared **library** is public. See [authentication](authentication.md#per-user-isolation).

## Kitchen settings

One per user: a list of **ovens** (loaves per load, power, time to reach the working temperature) and a list of
**mixers** (bowl capacity), the electricity tariff, packaging cost per loaf, loss rate, labour rate, currency and IANA
time zone. They feed the cost (electricity of every oven load and of heating the ovens up, packaging, labour, loss
lines) and the plan of a batch: the kneads, the oven loads and the time each of them can start.

## Catalog: flours, ingredients, prices, stock

- A **flour** has a type (`wheat`, `rye`, `spelt`, …) and protein percent; recipes can be filtered by protein (US-37).
- An **ingredient** has a category (`flour`, `water`, `salt`, `starter`, `yeast`, …) and a unit (`g`, `kg`, `ml`, `l`,
  `pcs`); a flour ingredient links to a flour. Categories decide what counts as flour and liquid for hydration.
- **Prices** form a history per ingredient (`effectiveFrom`). A cost uses the price valid on its date, so the cost of a
  bake in September stays as it was even after a price change in October. A price entered by mistake can be replaced
  (`PUT …/prices/{priceId}`) or deleted; there is one price per ingredient and date.
- **Stock** is a ledger per ingredient (`GET /ingredients/{id}/stock-movements`); the stock is the sum of the
  movements, in the ingredient unit. A **record** (`POST …/records`: packs × pack size for an amount) sets the price of
  its date and adds to the stock; with `priceOnly` it sets only the price. A **correction** (`POST …/stock-adjustments`) sets the stock to the counted
  quantity. Creating a batch takes its ingredients, re-planning changes the stock by the difference, and cancelling or
  deleting a batch with `ingredientsUsed=false` returns them. A starter feeding takes flour and water from the
  ingredients named in the feeding (`flourIngredientId`, `waterIngredientId`; by default the usual ones of the starter).
- The **price of a starter is what it was fed**. After every feeding the API stores the cost of the fed starter as the
  price of its ingredient for that day: flour and water at their prices of the day, the starter that was kept at the
  price the starter had before. Water without an ingredient costs nothing. No price is written when no flour is named
  or a named ingredient has no price in the currency of the kitchen.
- A **starter is also an ingredient** (`starter.ingredientId`, category `starter`, same name): recipes use it. After a
  feeding the starter ripens until `expectedPeakAt` (`riseHours` is required); then `usableShare` (two thirds by
  default) of flour + water + kept becomes the stock of that ingredient, and the rest stays for the next feeding. The
  next feeding returns the ripe starter that is left: `suggestedKeptG` is the reserve plus what no batch used. A batch
  is checked against the stock at its planned start, so a starter fed today counts for a batch tomorrow.
- Ingredients and recipes have one **photo** each (`PUT/GET/DELETE …/photo`, multipart field `file`; `hasPhoto` in the
  DTOs). A recipe stage has up to 6 **photos and videos** that show how to do it (`POST /recipe-stages/{stageId}/media`,
  multipart `file` and optional `caption`; JPEG, PNG or WebP up to 5 MB, MP4 or WebM up to 50 MB). They come in `media`
  of the stages of a recipe and of a batch; a batch stage names its recipe stage in `recipeStageId`, so a file can be
  added while the batch runs. A file is read with the bearer token (`GET /stage-media/{id}`) or, for a
  player that cannot send it, through `POST /stage-media/{id}/link`: a signed address that works for 30 minutes. The files of a stage are deleted with the stage and with its recipe. Only ingredients with `trackStock = true` are consumed and checked: the first
  purchase or correction switches it on, and `PUT /ingredients/{id}` can switch it off. `isLowStock` and the
  `low_stock` warning report a stock below `reorderLevel` (or below zero).
- A batch **preview** returns the stock check: `stock.shortages`, `stock.maxLoaves` (loaves the stock covers at full
  quantities, one-item batches) and `stock.maxScale`. Sending `ingredientScale` below 1 keeps the loaves and bakes
  from what is in stock: starter amount, kneading cycles, ingredient cost and consumption shrink with it.

## Recipes and variants

A **recipe** has a yield (loaves, loaf weight), ingredient lines and ordered **stages** (mix, autolyse, bulk
fermentation, fold, preshape, shape, proof, bake, cool) with a min–max duration, active (hands-on) time, temperature,
proof mode (`warm`/`cold`, only for `proof` stages) and oven/mixer use.

A **variant** is a child recipe that stores only its differences: replaced or removed lines and stages, added ones.
`GET /recipes/{id}` of a variant returns the *effective* recipe with `isInherited` per line; `PUT` takes the full
effective content and the server stores the diff. `GET /recipes/{id}/comparison` shows what differs from the parent.
A recipe with variants cannot be deleted (`409`) — archive it.

## Calculations

All numbers come from PostgreSQL functions called by the Core API — never from the client or the language model:

| Function | Endpoint |
|---|---|
| `fn_recipe_cost` | `GET /recipes/{id}/cost` — ingredient, electricity, packaging, labour, loss and total lines |
| `fn_recipe_timeline`, `fn_recipe_ready_window` | `GET /recipes/{id}/timeline` |
| `fn_recipe_start_window` | `GET /recipes/{id}/start-window` |
| `fn_dough_weight_g`, `fn_kneading_cycles`, `fn_starter_amount_g` | `GET /recipes/{id}/production-figures` |
| `sp_build_batch_plan`, `sp_extend_batch_stage` | batch create / preview / extend |
| `sp_start_batch_stage`, `sp_complete_batch_stage`, `fn_advance_batches` | stage start / complete and the clock that moves a started batch on |
| `sp_publish_recipe` | `POST /recipes/{id}/publish` |

A result is **incomplete** when an input is missing (a price, the oven power); the response says which instead of
guessing. Results are cached per user for 10 minutes and dropped on any change of that user's data.

## Starters

A **starter** has hydration, feeding mode (`regular`, `weekly`, `fridge`) and interval. Recording a **feeding**
recomputes the next feeding and expected peak, and reschedules the feeding reminder (database trigger).

## Batches and stages

A **batch** bakes one or more recipes (items, with loaves and an optional starter) from a planned start. Creating it
runs `sp_build_batch_plan`: every stage gets a planned window, the starter amount and kneading cycles are computed, the
cost is frozen at the price date, and **reminders** are scheduled.

The plan follows the equipment of the kitchen. A stage that uses the mixer or the oven is planned once per **load**
(`loadNo` of `loadCount`): the dough is split by the bowl capacities, the loaves by the oven capacities, and every load
names its mixer or oven (`equipmentName`) and its `doughWeightG` or `loaves`. Loads on different ovens or mixers run at
the same time; a load that has no free oven or mixer waits for one, and the next stage of the item starts after the
last load. All planned and running batches of a kitchen share one queue, so a change in one batch (a later start, an
extended stage, a cancellation) moves the waiting loads of the others. An oven with a heat-up time is switched on that
early: the load carries `preheatStartAt` and the baker gets an `oven_preheat` reminder. A kitchen without ovens or
mixers is planned with one stage per recipe stage and no waiting.

```mermaid
stateDiagram-v2
    [*] --> planned
    planned --> in_progress: first stage started
    in_progress --> done: last stage ended (creates a bake record)
    planned --> cancelled
    in_progress --> cancelled
```

Stage states: `pending → running → done`, or `pending → skipped`. A pending stage can get new durations
(`PATCH`) or have them reset to the recipe's; pending and running stages can be extended. Later stages move with them.

**A started batch follows the clock.** The baker starts it once (`start` on its first stage); the plan is then counted
from that moment, and the first stage of every recipe in the batch runs. A running stage ends by itself at its
`plannedEndMaxAt` — the longest duration of the stage, which already covers everything the recipe asks for in it — and
the next stage starts at the same moment. The Core API checks this every 20 seconds for all users, also when nobody
has the application open, and leaves a `stage_start` reminder for every stage it started. The baker steps in only to
end a stage before its time is over (`complete`) or to give it more time (`extend`). When the last stage ends, the
batch becomes `done` and gets its bake record; `POST /batches/{id}/complete` remains for ending a batch early.

**A batch can be paused.** `POST /batches/{id}/pause` stops the clock of a batch in progress: nothing ends or starts,
stage actions answer `409`, the batch carries `pausedAt`, and its reminders wait: they are neither sent nor listed. `POST /batches/{id}/resume` starts the clock again: the
running stages end later by the time of the pause, and the following stages, the ready window and the reminders move
with them. The baker can leave notes in the plan (`/batches/{id}/comments`); each keeps the moment it was written.

## History

A completed batch gets a **bake record**: loaves, cost, and the **stage log** with planned vs actual times and
deviations. The baker rates it (1–5), comments and attaches crumb photos (US-51); the assistant can analyse it (US-36).
A batch that went differently from the recipe can be saved as a new **variant** with the real durations (US-25). Statistics aggregate ratings
and deviations per recipe. Everything exports to CSV.

## Reminders and notifications

Reminders (`starter_feeding`, `before_kneading`, `stage_start`, `oven_preheat`) are rows in the database, created by procedures and
triggers. The Notification service polls them, publishes `reminder.due` to RabbitMQ and delivers by Web Push (or
e-mail) — see [architecture](../architecture/overview.md#reminder-pipeline).

## Library

**Publishing** stores an immutable JSON **snapshot** of the effective recipe; later edits of the recipe do not change
it. Anyone can browse published recipes; users comment, react (`like`, `love`, `want_to_bake`), **copy** a recipe into
their workspace (ingredients matched by name or created) and **report** content. Administrators resolve reports by
removing the content or rejecting the report; a removed publication cannot be published again.

## Assistant

A chat with Claude that uses tools over the user's own data and never invents numbers. See the [assistant guide](assistant.md).
