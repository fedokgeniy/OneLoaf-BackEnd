# Changelog and release notes

All notable changes to the OneLoaf backend API. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [semantic versioning](guides/versioning.md). Dates are UTC.

## [Unreleased]

### Added

- **Tour question**: `POST /tour/questions` (Assistant) answers one question about the screen the tour of the app is
  showing (`screen` is one of `menu`, `recipe`, `recipes`, `batches`, `starters`, `proofing`, `assistant`, `finish`).
  No tool is called and nothing is stored or changed; the question counts against the daily limit of `GET /usage/me`
  (`429` when it is used up, `503` when the model is unavailable).
- **Administration panel** (administrators only): `GET /admin/overview` gives the counters of the application;
  `GET /admin/users` lists the accounts with a search by e-mail and name; `POST /admin/users/{id}/block` and
  `/unblock` close and open the sign-in of an account, `PUT /admin/users/{id}/role` makes it an administrator or a
  user, `DELETE /admin/users/{id}` deletes its personal data and workspace and leaves its publications without a
  name. `GET /admin/publications` and `GET /admin/comments` list the content of the library,
  `DELETE /admin/comments/{id}` hides a comment. An administrator cannot change the own account, and the last
  administrator stays (`409`).
- A blocked account gets `403` from `POST /auth/login` and `401` from `POST /auth/refresh`; its sessions end with
  the block, an access token issued before lives until it expires.
- **E-mail confirmation** (US-01): registration sends a letter with a link valid for 24 hours;
  `POST /auth/confirm-email` confirms the address and `POST /auth/resend-confirmation` sends a new letter.
- **Password reset and change** (US-02): `POST /auth/forgot-password` sends a link valid for one hour,
  `POST /auth/reset-password` sets the new password and revokes every sign-in, `POST /auth/change-password` changes the
  password of the signed-in user and revokes the other sign-ins.
- Events `account.email-confirmation-requested` and `account.password-reset-requested`; the Notification service turns
  them into letters with links to the web application (`Notification__WebBaseUrl`). While no SMTP server is
  configured (`Smtp__Host` empty), a new account counts as confirmed at once and `POST /auth/register` answers
  `emailConfirmed: true`; otherwise `false` and the letter is sent.
- **Pause of a batch**: `POST /batches/{id}/pause` stops the clock of a batch in progress and `POST /batches/{id}/resume`
  starts it again; the running stages, the following stages, the ready window and the reminders move by the time of
  the pause. A batch carries `pausedAt`; stage actions on a paused batch answer `409`, and its reminders are neither
  sent nor listed by `GET /reminders` until it is resumed.
- **Comments of a batch**: `POST /batches/{id}/comments` and `PUT /batches/{id}/comments/{commentId}` answer with the
  comment, `DELETE` with `204`; a batch carries its `comments` (text and the moment it was written), oldest first.
  Comments are written once the batch is started (`409` before).
- A stage carries `pausedSeconds`, the time it stood still while its batch was paused; the stage log and a variant saved
  from the batch leave it out of the actual duration.
- **Session refresh** (US-02): the sign-in sets a rotating refresh token as an `HttpOnly`, `SameSite=Strict` cookie;
  `POST /auth/refresh` exchanges it for a new access token. A token used again more than 30 seconds after its exchange
  revokes the whole sign-in. CORS allows credentials for the configured origins.
- **Ingredient stock**: a ledger of purchases (packs × pack size), batch consumption and returns, starter feedings and
  corrections; `POST /ingredients/{id}/records` stores a price and a purchase in one request (or only the price),
  `POST /ingredients/{id}/stock-adjustments`, `GET /ingredients/{id}/stock-movements`; ingredients show their stock and
  a low-stock flag. A batch preview reports shortages at its planned start with two offers (fewer loaves, scaled dough).
- **Prices can be corrected**: `PUT` and `DELETE /ingredients/{id}/prices/{priceId}`; one price per day.
- **Starter as an ingredient**: every starter has an ingredient (`ingredientId`), is fed from flour and water
  ingredients, and its usable share (`usableShare`, default two thirds) reaches the stock when it is ripe.
- **A feeding names its flour and water**: `POST /starters/{id}/feedings` takes `flourIngredientId` and
  `waterIngredientId` (default: the usual ones of the starter) and takes them from the stock. **The price of a starter
  is what it was fed**: after every feeding the cost of the fed starter (flour and water at their prices of that day,
  the kept starter at its previous price) becomes the price of its ingredient, so recipes with a starter have a cost.
- **Assistant**: a fourteenth tool, `find_ingredients`, resolves an ingredient name to its id, price and stock; tool
  results reach the model in the baker's time zone; the first answer of a conversation always says that an AI is
  answering; requests outside baking and the workspace are declined.
- **Photos in the library and the history**: `GET /library/{id}/photo` (anonymous) returns the photo of the recipe a
  publication was made from, `hasPhoto` marks such publications; a bake record in the list names its first crumb photo
  (`coverPhotoId`).
- **Ingredient choices when a published recipe is copied**: `POST /library/{id}/copy` takes an optional body that, per
  ingredient of the recipe, names an own ingredient to use instead (same unit) or the quantity of a new one on the shelf;
  the copy is one transaction.
- **Photos of ingredients and recipes**: `PUT`, `GET` and `DELETE …/photo` (one photo each, same checks as crumb photos).
- **Recipe drafts**: `POST /recipes/drafts` creates a recipe together with its missing ingredients in one transaction;
  the assistant proposes such a recipe (`create_recipe` action) and saves it only after the confirmation.
- **Save a batch as a variant** (US-25): `POST /batches/{id}/save-as-variant` creates a variant of the batch item's recipe
  with the measured durations of finished stages and the changed or extended durations of the others; `422` when the
  batch followed the recipe.
- **Crumb photos** (US-51): upload (`multipart/form-data`, JPEG/PNG/WebP checked by file signature, up to 5 MB and 10 per
  record), list, download and delete; bake records show their photos and the list shows `photoCount`. Files live in the
  configured storage (`Storage__Provider`: a volume or an S3 bucket), the database keeps the key.


### Fixed

- Completing or cancelling a batch ends its running stages, so its oven and mixer are free for the other batches.
- Saving the kitchen settings rebuilds the plans of the planned batches only when the equipment changed; durations
  changed in a planned batch are no longer lost when a tariff or the time zone is saved.
- `PATCH /bake-records/{id}` refreshes the statistics, so `GET /bake-records/statistics` shows the new rating at once.
- A request with a missing list or reason (`POST /recipes`, `POST /batches`, `POST /library/{id}/reports`,
  `POST /calculations/oven-loading`) answers `400` with the field errors instead of `500`.
- `POST /batches` and `/batches/preview` no longer fail when the only short ingredient has a zero quantity in the recipe.
- `GET /library/{id}` reports `hasPhoto` only for a published recipe, the state in which the photo is served.
- A starter that is made inactive loses its scheduled feeding reminder; the ingredient of a starter cannot get a name
  longer than a starter name (`422`).
- `POST /auth/register` rejects the reserved domain of deleted accounts.
- Skipping the last open stage of a running batch completes the batch and creates its history record
  (`POST /batches/{id}/stages/{stageId}/skip`); a stage that is no longer pending answers `409`.
- `GET /batches/{id}/kneading-plan` applies the ingredient scale of the batch to the merged dough weight and cycles.
- The history record of a batch baked with reduced ingredients costs what that batch cost, and its date is the local
  date of the kitchen; feedings, their stock movements and the price of a starter use the local date as well.
- A feeding entered for an earlier time no longer cancels the reminder of the latest feeding.
- Deleting an account by an administrator removes its kitchen equipment.
- Assistant: usage counts cache tokens and the tokens of a turn that failed after the model answered; a tool that fails
  returns an error to the model instead of ending the turn; requests to the Core API that change data are not retried;
  a reminder whose stage was moved later is not sent early.

### Changed

- `POST /bake-records/{id}/analysis` (Assistant) also gives the model the comments the baker wrote during the batch (US-54).
- **Late binding of numbers** (Assistant, `POST /conversations/{id}/messages` and `POST /bake-records/{id}/analysis`):
  the model no longer types the numbers of the baker's data. Each tool result is shown to it as references
  (`t2.total`), the answer refers to them (`{{t2.total}}`) and the service inserts the exact values, formatted for the
  language of the conversation. Numbers the model still types are checked as before. `unverifiedNumbers` now lists
  typed numbers without a source and references to nothing (`t2.totl`), both shown as `[?]`; a reference to a value
  the data does not have is shown as `—`. The response shape is unchanged.
- `POST /auth/login` answers `403` with the type `email-not-confirmed` until the e-mail address of the account is
  confirmed; accounts created before this change count as confirmed.
- `POST /auth/logout` no longer needs an access token: it revokes the refresh tokens of the sign-in and removes the
  cookie, so signing out works with an expired access token.
- Cancelling or deleting a batch takes `ingredientsUsed`: when false, the ingredients return to the stock.
- A starter requires its time to peak (`riseHours`).
- The starter reminder of a batch item is a reminder to **feed** the starter: the request takes `remindToFeedStarter`
  instead of `starterReminderMinutes`, and the reminder is due the time to peak of the starter before kneading (the
  response still reports that lead as `starterReminderMinutes`).
- The assistant uses `claude-haiku-5-5` by default (`Anthropic__Model`), with thinking switched off; the default token
  prices of the cost accounting follow that model (`Assistant__Pricing__*`).

## [1.0.0] — 2026-11-23

First complete version of all three services under `/api/v1`.

### Added

- **Notification service**: push subscriptions (`POST/DELETE /push/subscriptions`, upsert by endpoint), VAPID public
  key, test push, `GET /reminders`; reminder pipeline (scheduler with `FOR UPDATE SKIP LOCKED` and Redis in-flight
  markers, RabbitMQ dispatcher, Web Push and e-mail channels, retry queue and dead-letter queue); pushes for planned and
  completed batches and starter feedings.
- **Shared library** (US-39–42): publish snapshots, anonymous search and detail, comments, reactions, copy into the
  workspace, reports; **moderation** (LR-11) for administrators.
- **Oven loading** suggestion (US-19) and **CSV export** of recipes and bake records (US-50).
- Redis-backed HybridCache in the Core API for reference data, calculations (invalidated on any write of the user) and
  library pages.
- OpenAPI documents with descriptions of every model and parameter, admin-only operations marked; relative server URL
  so Swagger UI works behind the reverse proxy prefix.
- Observability stack for production: Prometheus alerts, Alertmanager → Telegram, Loki, provisioned Grafana dashboard,
  metrics `oneloaf_reminders_*`, `oneloaf_ai_*`, `oneloaf_cache_*`.
- Security workflow (gitleaks, Trivy for dependencies, configuration and images) and a k6 load test.

### Changed

- Enum query parameters (`status` of batches, reports and reminders) take the same snake_case values as JSON
  (`?status=in_progress`); unknown values are a `400` listing the allowed ones. Previously such filters failed to bind.
- JSON numbers are strict: numeric strings (`"3"`) are rejected with `400`.
- Problem details of framework-generated errors (401, 403, unmatched routes, binding failures) use the OneLoaf problem
  types instead of the generic RFC 9110 links.
- Business rules enforced by database triggers return their message in `detail` (status `422` or `409`).

## [0.3.0] — 2026-11-22

### Added

- **AI Assistant service** (US-34–38): conversations, messages with Claude tool calling over the Core API with the
  baker's token, batch proposals confirmed or declined by the baker, number provenance check, bake analysis, usage and
  budgets (per-user daily limits, global monthly budget, 10 messages/minute).

## [0.2.0] — 2026-11-21

### Added

- Batches with stage execution (start, complete, skip, extend, change durations, reset), kneading plan, starters and
  feedings, baking history with ratings, stage log and statistics, RabbitMQ events `batch.planned`, `batch.completed`,
  `starter.fed`, `account.deleted`.

## [0.1.0] — 2026-11-20

### Added

- Core API foundation: registration, login (RS256 JWT), logout, profile, account deletion; problem details, correlation
  ids, health checks, metrics, Swagger UI.
- Workspace: kitchen settings, flours, ingredients with price history, recipes with variants, scaling and comparison,
  the calculator (cost, timeline, start window, production figures) backed by the database functions, warnings.
