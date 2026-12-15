# Screens, routes and story coverage

Mockups are in `docs/frontend/mockups/` (open the `.html` files in a browser; they load the design-system CSS from
`../design-system/`). Each screen has Phone, Phone · dark, Tablet and Desktop boards unless noted. Phone boards show the
first screenful only; content that continues below (more fields, more cost lines, the stage list) belongs to the same
scrolling page.

Auth: **A** = signed-in baker, **P** = public (anonymous allowed), **Adm** = admin role.

## Route table

| Route | Page (feature) | Auth | Mockups | Stories | Endpoints |
|---|---|---|---|---|---|
| `/login` | `LoginPage` (Host) | P | `Login-*` | US-02 | `POST /core/api/v1/auth/login` |
| `/register` | `RegisterPage` (Host) | P | `Register-*` | US-01, LR-01/02 | `POST /auth/register` then login |
| `/` | `HomePage` (Host) | A | `Home-*`, `Home-Phone-16x9` | US-23, US-28, US-31 | `GET /me`, `GET /batches?status=running`, `GET /starters`, `GET /bake-records?pageSize=3`, `GET /bake-records/statistics`, `GET /notify/api/v1/reminders` |
| `/recipes` | `RecipesPage` (Recipes) — cards with the photo of the loaf | A | `Main` (phone), `Recipes-*`, `Recipes-Foldable`, `Recipes-Phone-offline`, `Calculator-Ultrawide` | US-05, US-07, US-37 (filter) | `GET /recipes?search=&includeArchived=&minProteinPercent=&page=`, `GET /recipes/{id}/photo` for the cards |
| `/recipes/new`, `/recipes/{id}/edit` | `RecipeEditorPage` (Recipes) — a new recipe starts with the usual stages of a loaf (autolyse, mixing, bulk fermentation, pre-shaping, shaping, proofing, baking, cooling) named after the stage types of the API, to change or remove; the title is edited in the top bar on desktops, rows are reordered by dragging or from the menu of a row, the fields that block a save are listed above the form, and leaving with unsaved changes asks first | A | `RecipeEditor-*` | US-05, US-09, US-10 | `GET /recipes/{id}`, `POST /recipes`, `PUT /recipes/{id}`, `GET/POST /ingredients`, `GET/PUT/DELETE /recipes/{id}/photo`, `GET /reference/units`, `/reference/stage-types`, `/reference/ingredient-categories`, `POST /recipe-stages/{stageId}/media`, `GET/DELETE /stage-media/{id}` |
| `/recipes/{id}` | `RecipeDetailPage` (Recipes) — photos and videos of the recipe and its stages; the plan block (loaves, start or "ready by", ready window, cost, Plan a batch); one table with the ingredients, their cost and the kitchen costs; the stages along a line with their start times, each opening to its instructions, hands-on time and media | A | `Calculator-*`, `Calculator-Desktop-dark` | US-06, US-14–18, US-47–49, US-52, US-11 | `GET /recipes/{id}`, `/scaled?loaves=`, `/cost?loaves=&asOf=`, `/production-figures?loaves=`, `/timeline?start=`, `/start-window?readyAt=` |
| `/recipes/{id}/variant` | `CreateVariantDialog` on the detail page | A | — (DS Dialog) | US-07 | `POST /recipes/{id}/variants` |
| `/recipes/{id}/compare` | `VariantComparePage` (Recipes) | A | `VariantCompare-*` | US-08 | `GET /recipes/{id}/comparison` |
| `/recipes/{id}/publish` | `PublishPage` (Library, lazy) — publish dialog opened from the recipe page | A | `Publish-Tablet` | US-39 | `POST /recipes/{id}/publish` |
| `/ingredients` | `IngredientsPage` (Recipes) — list with price and stock + card with a photo, *Add record* and the tabs Prices · Stock | A | `Ingredients-*` (the photo, the record dialog, the Stock tab and the flour dialogs extend the mockup) | US-10, US-11, US-12, ST-01 – ST-08 | `GET/POST/PUT/DELETE /ingredients`, `GET /ingredients/{id}/prices`, `PUT/DELETE /ingredients/{id}/prices/{priceId}`, `POST /ingredients/{id}/records`, `GET /ingredients/{id}/stock-movements`, `POST /ingredients/{id}/stock-adjustments`, `GET/PUT/DELETE /ingredients/{id}/photo`, `GET/POST/PUT/DELETE /flours`, `GET /reference/flour-types`, `GET /warnings` |
| `/settings/kitchen` | `KitchenPage` (Recipes) — titled *My kitchen* | A | `Kitchen-*` | US-13, US-47, US-48, US-49 | `GET/PUT /kitchen-settings`, `GET /reference/currencies` |
| `/batches` | `CalendarPage` (Production) — week view | A | `Calendar-*` | US-26 | `GET /batches?from=&to=`, `GET /notify/api/v1/reminders` |
| `/batches/new` | `NewBatchPage` (Production) | A | `NewBatch-*`, `NewBatch-Phone-21x9` | US-20, US-52, US-18, US-29, ST-05 | `POST /batches/preview` (debounced, with the stock check), `POST /batches`, `GET /recipes/{id}/start-window?readyAt=` (Ready by mode), `GET /recipes`, `GET /starters` |
| `/batches/{id}` | `BatchPage` (Production) — the top bar carries the name, the status, the ready window, the count of finished stages, the legend of the stage status dots and the ⋯ menu (*Save as recipe variant*, *Cancel batch*, *Delete batch*); the left column shows what to do now (*Now* / *Up first*: a card per current stage with the countdown or the planned time, the instructions and the actions) and *About this batch* (a line per recipe that unfolds into its ingredients in the quantities of the batch, the total cost); a stage with photos or a video shows their previews on its card, and a preview opens the *Media* tab of the right column: the photo or the video player with its caption and all the materials of the stage (the tab is always there and follows the current stage; a photo or a video can be added to the stage right there, and it is kept with the stage of the recipe); the right column is the *Plan*: dense rows, each with a dot on the lane of its recipe that shows the status of the stage, that unfold into the planned and actual times and the instructions, with the finished stages of a batch in progress folded into one row. A batch with several recipes lists the plan *By recipe* (the default for a planned batch) or *By time* (one list in the order of the planned start with a lane per recipe beside the rows, the default for a batch in progress); from 64em the page fits the screen and the two columns scroll separately | A | `Batch-*`, `Batch-Phone-landscape`, `Batch-Watch` | US-23, US-24, US-21, US-22, US-31, US-25, ST-04 | `GET /batches/{id}`, `GET /batches/{id}/ingredients`, `POST …/stages/{stageId}/start\|complete\|skip\|extend\|reset`, `PATCH …/stages/{stageId}`, `GET /batches/{id}/kneading-plan`, `POST /batches/{id}/complete\|cancel?ingredientsUsed=\|save-as-variant`, `DELETE /batches/{id}?ingredientsUsed=`, `POST /recipe-stages/{stageId}/media`, `GET /stage-media/{id}`, `POST /stage-media/{id}/link` |
| `/starters` | `StartersPage` (Production) — a grid of jar cards (`StarterJar`): the front shows the jar, the name, the state (*Ripening*, *At peak*, *Overdue*, *Not fed yet*, *Resting*) and the starter ready for dough, the back the schedule and the actions; the card turns on hover, tap and keyboard focus; the feeding log opens under the cards | A | `Starters-*` | US-27, US-28, US-30 | `GET /starters`, `GET/POST /starters/{id}/feedings` |
| `/starters/new`, `/starters/{id}/edit` | `StarterEditorPage` (Production) | A | `NewStarter-*` | US-27, US-29, ST-06, ST-08 | `POST/PUT /starters`, `GET /ingredients` |
| `/history` | `HistoryPage` (History, lazy) — list + filters + stats; the photos of a bake are shown only in its record | A | `History-*` | US-31, US-33 | `GET /bake-records?recipeId=&from=&to=&minRating=`, `GET /bake-records/statistics` |
| `/history/{id}` | `BakeRecordPage` (History) — rating, comment, stage log, photos, analysis, *Delete bake* with a confirmation | A | `History-Desktop` (detail pane) | US-32, US-36, US-51 | `GET/PATCH/DELETE /bake-records/{id}`, `GET /bake-records/{id}/stage-log`, photos, `POST /assistant/api/v1/bake-records/{id}/analysis` |
| `/assistant`, `/assistant/{conversationId}` | `AssistantPage` (Assistant, lazy) | A | `Assistant-*`, `Assistant-Phone-keyboard` | US-34, US-35, US-37, US-38, AS-01, AS-02, LR-10, LR-12 | `GET/POST /conversations`, `GET/POST /conversations/{id}/messages`, `POST …/actions/{actionId}/confirm\|decline`, `GET /usage/me` |
| `/library` | `LibraryPage` (Library, lazy) — cards with the photo of the loaf | P | `Library-*` | US-40 | `GET /library?search=&page=`, `GET /library/{id}/photo` for the cards |
| `/library/{id}` | `LibraryDetailPage` (Library) | P (actions A) | `LibraryDetail-*` | US-40, US-41, US-42, LR-11 | `GET /library/{id}`, `GET/POST /library/{id}/comments`, `PUT/DELETE /library/{id}/reactions/me`, `POST /library/{id}/copy`, `POST /library/{id}/reports`, `POST /library/{id}/unpublish` (owner) |
| `/admin/reports` | `ModerationPage` (Library, lazy) | Adm | — (DS table + Dialog; no mockup) | LR-11 | `GET /admin/reports?status=`, `POST /admin/reports/{id}/resolve` (`remove` takes the content down, `reject` keeps it) |
| `/settings` | `SettingsPage` (Host) — Display (theme, scale, motion, interface language), Reminders, Account | A | `Settings-*` | US-04, US-29, US-50, adaptive UI settings | `GET /me`, `DELETE /me`, `GET /export/*.csv`, push: `GET /notify/api/v1/push/vapid-public-key`, `POST/DELETE /push/subscriptions`, `POST /push/test` |
| `/offline` | `OfflinePage` (Host) | P | `Recipes-Phone-offline` (banner) | US-44 | — |
| `*` | `NotFoundPage` (Host) | P | — | — | — |

Components and states: `Components-States` board = the component library with all interactive states.

## Navigation

| Size class | Pattern | Items |
|---|---|---|
| compact (phones) | bottom bar, 5 items + top bar avatar menu | Home · Recipes · Batches · Starters · Assistant; the avatar menu (top bar "Profile and settings") holds Library, History, Ingredients, My kitchen, Settings, **Sign out** |
| medium (tablets, phone landscape) | navigation rail | Home, Recipes, Batches, Starters, Assistant, Library, History at the top; Ingredients and My kitchen pinned to the bottom; the avatar menu keeps Settings and Sign out |
| expanded+ (desktop, ultrawide) | espresso sidebar | Home, Recipes, Batches, Starters, Assistant, Library, History at the top; Ingredients and My kitchen pinned to the bottom; the avatar menu keeps Settings and Sign out |
| watch | single column + menu button | current batch stage only |

## Story coverage (Must = M, Should = S, Could = C)

| Story | P | Screen | Notes |
|---|---|---|---|
| US-01 Register | M | `/register` | after 201 log in automatically; privacy notice checkbox required |
| US-02 Log in / out | M | `/login`, avatar menu, rail, sidebar | same message for wrong e-mail and wrong password (the API already returns one) |
| US-03 Own data only | M | all | 404 from the API → `NotFoundPage`; never show ids from other users |
| US-04 Delete account | S | `/settings` → Account | confirm dialog with password (`DELETE /me` body); 403 shows "The password is incorrect." under the field; success signs out |
| US-05 Recipe CRUD | M | `/recipes`, editor | list: search (debounced), paging ("Show more recipes"), archived filter, filter kept in the address bar; cards show title, "Variant of …", loaves, last change, Archived badge (the list API has no photo, cost or hydration); editor: ingredients and stages as editable lists with add/remove/reorder (buttons + keyboard, no drag-only); *New ingredient* adds an ingredient to the catalog without leaving the editor and gives it a line; every stage has *Copy*; a saved recipe gets a photo of the loaf, shown on the recipe page |
| US-06 Scale to N | M | recipe detail stepper | `GET /scaled?loaves=`; stepping is debounced (300 ms), 1–1000 loaves as the cost endpoint accepts |
| US-07 Variant | M | detail → Create variant | list shows "Variant of …"; editor marks inherited rows |
| US-08 Compare | S | `/recipes/{id}/compare` | "Changes only / All lines" segmented control |
| US-09 Optional, proof mode + °C | S | editor stage row | chips Warm/Cold + temperature field |
| US-10 Ingredients + units | M | `/ingredients`, editor | unit select from `/reference/units` |
| US-11 Flour catalog | S | `/ingredients` form and detail, recipe header | *Add flour* next to the flour-details select opens a dialog (name, type, protein, grind, notes) and selects the new flour; the detail pane edits and deletes the flour details; a duplicate name (409) is shown under the name; protein % shown in the recipe header ("Bread flour · 12.8 % protein") |
| US-12 Price history | M | `/ingredients` card, tab Prices | a price is entered with *Add record* (with *Only price* when nothing was bought for the stock); every row can be edited (dialog, 409 duplicate date → field error) and deleted (confirmation that costs fall back to the previous price) |
| US-13 My kitchen | M | `/settings/kitchen` | lists of ovens (capacity, power, heat-up time) and mixers (bowl capacity), cost settings |
| US-14 Cost | M | detail → Cost tab | lines exactly as returned, including the API's `total` line; total tile = API `total`; incomplete cost lists `missingPrices` with a link to Ingredients |
| US-15 Prices as of | M | detail → "Prices as of" date | `asOf` param |
| US-16 Timeline + ready window | M | detail → Timeline tab, stats | "Start at" (default: next full hour) → `GET /timeline?start=`; Ready tile shows `readyFrom–readyTo` with "next day" |
| US-17 Kneading cycles | M | detail stats | |
| US-18 Starter amount | M | detail stats, new batch | |
| US-47 Packaging | M | cost table line | |
| US-48 Loss | M | cost table line | |
| US-49 Labor | S | cost table line (only when the API returns a `labor` line) + kitchen field | |
| US-52 Plan backwards | S | new batch "Plan by: Start time / Ready by" | `POST /batches/preview` has no `readyAt`: in *Ready by* mode call `GET /recipes/{id}/start-window?readyAt=` for each recipe, show the start window, use the latest common start as `plannedStartAt` (user may pick earlier inside the window), then preview |
| US-19 Oven loading | C | batch figures "(2 oven loads)" | `POST /calculations/oven-loading` |
| US-20 Create batch | M | `/batches/new` | preview on every change (debounce 400 ms) |
| US-23 Start the batch, stages by the clock | M | `/batches/{id}` | *Start* on the first stage starts the batch. A running stage shows the time left until its `plannedEndMaxAt` (a countdown, the largest thing on the card); the API ends it there and starts the next one, and the page asks for the batch again when the time is over. *Ready* ends the stage earlier. A batch of several recipes shows one running stage per recipe |
| US-21 Adjust / reset stage | S | stage item overflow menu → dialog | `OlDialog` with min/max fields + "Reset to recipe" |
| US-22 Merge kneads | S | batch figures + `kneading-plan` | show "2 cycles · merged: …" explanation from the API |
| US-24 Extend a stage | S | stage item | *Ready* on the left, *Add time* on the right and a slider under them that chooses the minutes (half an hour by default); the countdown and the following stages move with it. A stage that has not started has *Start* and *Adjust* instead: shorter or longer |
| US-26 Calendar | S | `/batches` | week navigation, today, status legend; a batch carries the status as a dot of the legend colour with the status as its accessible name; an agenda of day rows up to 90em, seven columns from 90em |
| US-25 Save as variant | C | batch overflow menu | |
| US-27 Create starter | M | `/starters/new` | |
| US-28 Feeding + next | M | `/starters` log feeding sheet | |
| US-29 Reminders | M | new batch switch *Remind me to feed the starter in time*, starter form, settings → push subscription | the feeding reminder of a batch comes the time to peak of its starter before kneading (the form shows that time; the API schedules it); Web Push permission asked only after the switch is pressed; the device is registered with `POST /push/subscriptions` (the same call returns the id needed to unsubscribe); *Send test*; browsers without push see an explanation |
| US-30 Expected peak | S | starter card | |
| US-31 Auto record | M | history list after batch complete | completing a batch resets the history list and statistics, so the new record appears on the next visit |
| US-32 Rating + comment | M | `/history/{id}` | 1–5 radio group in a fieldset (arrow keys, "4 of 5" labels) plus *No rating*; `PATCH` with null clears a value |
| US-33 Filter history | C | `/history` chips + filters | recipe chips from `/bake-records/statistics`, *Rating 4+* chip (`minRating=4`), *From* / *To* dates; per-recipe statistics table; paging ("Show more bakes") |
| US-51 Crumb photo | C | `/history/{id}` | JPEG / PNG / WebP up to 5 MB (checked before upload, 422 from the API shown inline); photos are fetched with the bearer token and shown as data URLs; delete per photo |
| US-34 Batch from chat | M | `/assistant` | plan card + Confirm / Decline; 409 marks the proposal expired; after Confirm a toast links to `/batches/{id}` and the batch lists reload |
| AS-01 Recipe from chat | S | `/assistant` | the assistant proposes a complete recipe as a card: ingredients with quantities, *New ingredient* badges for the ones that will be added without a price, stages; nothing is saved until *Save recipe*; after it a toast and the card link to `/recipes/{id}` and to Ingredients for the prices |
| AS-02 Formatted answers | S | `/assistant` | assistant messages are rendered from Markdown (paragraphs, headings, lists, bold, italic, code, links) as elements built from parsed text; HTML in a reply is shown as text, links are limited to http and https |
| US-35 Numbers from tools | M | `/assistant` | show `unverifiedNumbers` warning if the API returns any |
| US-36 Analyse bake | M | `/history/{id}` → Ask the assistant | 422 shows the API `detail` and focuses the comment field; 429 / 503 inline; the analysis is stored by the assistant and shown with "Informational only" |
| US-37 Search recipes / flour filter | S | `/assistant`, `/recipes` | `/recipes`: "Minimum flour protein" segmented control (any, ≥ 11, ≥ 12, ≥ 13 %) → `minProteinPercent` |
| US-38 Substitutions | S | `/assistant` | render `disclaimer` under the answer ("Informational only") |
| US-39 Publish / unpublish | S | publish dialog, library detail (owner) | the API publishes a snapshot of the recipe (no body): the dialog shows the title and description that will be public; the author removes it with *Remove from library* |
| US-40 Browse catalog | S | `/library` | works signed out (public layout with a "Sign in to copy and comment" notice); search; paging ("Show more recipes") |
| US-41 Comment, react | S | `/library/{id}` | like / love / want to bake as toggle buttons (`aria-pressed`); counts are reloaded from the API after each change; own comments can be deleted |
| US-42 Copy | C | `/library/{id}` | *Save to my recipes* opens a dialog that matches every ingredient of the recipe to the own catalog: use an own ingredient instead (another name for the same flour makes no duplicate) or add it, with what is on the shelf; then the new recipe opens and the recipe list reloads |
| LR-11 Report / moderate | — | `/library/{id}` Report, `/admin/reports` | report the publication or a comment with a reason; administrators decide each open report with a reason (409 "already decided" reloads the queue) |
| US-43 360 px phone | M | all | Playwright at 360×640 |
| US-44 PWA offline | S | all | installable (manifest, icons); the published service worker caches the app shell and recipe reads (network first); offline banner; cached recipe data is dropped on sign out |
| US-50 CSV export | C | `/settings` → Export my data | recipes and bake history: `GET /export/*.csv` with the token through the pipeline, saved as a file by the browser |
| ST-01 Record a purchase | S | `/ingredients` → *Add record* | one dialog for what was bought: packs × size of one pack + amount paid + date; the price of that date is created or replaced and the stock grows; the first record starts keeping the stock; *Only price* records the price and leaves the stock alone |
| ST-02 See the stock | S | `/ingredients` list and tab Stock | stock in the ingredient unit from the API; *Low stock* as badge with icon and text; ingredients whose stock is not kept show no stock |
| ST-03 Correct the stock | S | tab Stock → *Correct stock* | counted quantity + required reason; the API writes the difference |
| ST-04 Batch takes and returns ingredients | S | `/batches/new`, `/batches/{id}` | creating a batch takes the ingredients (API); *Cancel batch* and *Delete batch* (in the ⋯ menu of the top bar) ask "The ingredients were already used" and send `ingredientsUsed` |
| ST-05 Not enough in stock | S | `/batches/new` preview, assistant plan card | the preview lists the missing ingredients and offers *Reduce to N loaves* and *Bake from what is in stock* (same loaves, less dough); both figures come from `stock.maxLoaves` and `stock.maxScale` of the API; planning anyway is allowed |
| ST-06 Feedings take flour and water | S | `/starters/new`, `/starters/{id}/edit`, `/starters` log feeding sheet | the usual flour of a starter is a flour ingredient, the water an optional water ingredient; the feeding form proposes them and lets the baker name another flour or water for this feeding; the API takes the feeding from their stock and sets the price of the starter from their prices (an unpriced starter shows *Priced at feeding* in `/ingredients`) |
| ST-07 Keep or ignore the stock | S | ingredient form | switch *Keep the stock of this ingredient* and the reorder level; an ingredient without it is not consumed and not checked |
| ST-08 Starter as an ingredient, ripening | S | `/starters`, `/starters/{id}/edit`, `/ingredients` | a starter is also an ingredient with the same name (created by the API) and can be used in recipes; *Time to peak* is required and *Usable when ripe* (default two thirds) is set per starter; the card shows *ripening until …* and then the ripe grams in stock; the feeding form proposes *Starter kept* from the API (reserve + unused ripe starter); a batch preview counts the starter that is ripe at the planned start |
| PH-01 Photos | C | `/ingredients` card, recipe editor and recipe page | one photo per ingredient (the pack) and per recipe (the loaf): JPEG, PNG or WebP up to 5 MB, replace and remove; loaded with the token and shown as a data URL |
