# User flows and navigation

## 1. Navigation map

```mermaid
flowchart TB
    start((Open app)) --> hasToken{valid token<br/>in session?}
    hasToken -- no --> login[/login/]
    hasToken -- yes --> home[/ Home/]
    start -.public link.-> library[/library/]
    login <--> register[/register/]
    register -->|letter| confirm[/confirm-email/] --> login
    login --> forgot[/forgot-password/] -->|letter| reset[/reset-password/] --> login
    login -->|success| ret{returnUrl?}
    ret -- yes --> back[requested page]
    ret -- no --> home

    subgraph nav [Main navigation — always visible]
      home
      recipes[/recipes/]
      batches[/batches — calendar/]
      starters[/starters/]
      assistant[/assistant/]
      library
      ingredients[/ingredients/]
      history[/history/]
      kitchen[/settings/kitchen/]
      settings[/settings/]
    end

    recipes --> recipe[/recipes/:id/]
    recipes --> newRecipe[/recipes/new/]
    recipe --> edit[/recipes/:id/edit/]
    recipe --> compare[/recipes/:id/compare/]
    recipe -->|Plan a batch| newBatch[/batches/new?recipeId=/]
    recipe -->|Publish| publish[[Publish dialog]]
    recipe -->|Create variant| variant[[Variant dialog]] --> edit
    batches --> newBatch --> batch[/batches/:id/]
    home -->|Open batch| batch
    batch -->|batch done| historyRec[/history/:id/]
    starters --> newStarter[/starters/new/]
    starters --> feed[[Log feeding sheet]]
    history --> historyRec
    historyRec -->|Ask the assistant| analysis[[Analysis panel]]
    assistant -->|Confirm plan| batch
    library --> libDetail[/library/:id/]
    libDetail -->|Save to my recipes| recipe
    settings --> kitchen[/settings/kitchen/]
    account([account menu]) -->|Sign out| login
    admin([admin]) --> reports[/admin · users · content · reports/]
```

Back navigation: browser back always works (real routes); detail pages also have a back button in the top bar on
compact. Deep links work after a reload (static host serves `index.html` for unknown paths).

## 2. Flow — sign up and first recipe (US-01, US-05, US-10, US-12, US-13)

```mermaid
flowchart LR
    a[/register/] -->|valid form| b[POST /auth/register]
    b -->|emailConfirmed| c[POST /auth/login] --> d[Home — empty states]
    b -->|letter sent| m[Check your e-mail] -->|link in the letter| n[/confirm-email/] -->|POST /auth/confirm-email| l[/login/] --> c
    d -->|My kitchen| e[/settings/kitchen/] -->|Save settings| d
    d -->|Ingredients| f[/ingredients/] -->|New ingredient + price| f
    d -->|Recipes → New recipe| g[/recipes/new/] -->|ingredients, stages, Save| h[/recipes/:id/]
    h --> i{cost complete?}
    i -- no --> j[warning: prices missing → link to /ingredients] --> f
    i -- yes --> k[cost, timeline, figures shown]
```

Validation errors: client-side (required, ranges, min ≤ max duration) before the request, server `errors` mapped to the
same fields after it.

### 2a. Flow — tour of the app

```mermaid
flowchart LR
    reg[registered] --> offer{offer of the assistant}
    menu[account menu: Take the tour] --> s1
    offer -- Not now --> home[Home]
    offer -- Show me the app --> s1[menu]
    offer -- "I'm new to sourdough too" --> s1
    s1 --> s2[recipe or recipe list] --> s3[Batches] --> s4[Assistant] --> s5[summary]
    s1 -.->|7 steps| st[starters] -.-> s2
    s2 -.->|7 steps| pr[proofing] -.-> s3
    s5 -- Plan my first bake --> chat[/assistant/]
    s5 -- Done --> stay[stays on the page]
```

On every step the baker can ask about the screen (`POST /tour/questions`), go back, pause the tour to a pill and
resume it, or end it with Esc. A failed answer or a used-up daily limit does not stop the tour.

## 3. Flow — plan and bake a batch manually (US-20, US-23, US-24, US-31, US-32)

```mermaid
sequenceDiagram
    autonumber
    actor B as Baker
    participant UI as Web
    participant C as Core API
    B->>UI: Recipe → "Plan a batch"
    UI->>UI: /batches/new?recipeId=…  (form prefilled)
    loop while editing (debounced 400 ms)
        UI->>C: POST /batches/preview
        C-->>UI: plan: ready window, cost, cycles, starter, stages
    end
    B->>UI: Save batch
    UI->>C: POST /batches
    C-->>UI: 201 batch (planned)
    UI->>UI: navigate /batches/:id, toast "Batch saved"
    B->>UI: Start
    UI->>C: POST …/stages/{id}/start
    C-->>UI: batch in progress, plan counted from now
    loop every stage
        UI->>UI: countdown to plannedEndMaxAt
        opt the baker steps in
            B->>UI: Ready (end earlier) or Add time
            UI->>C: POST …/stages/{id}/complete · /extend {minutes:30}
            C-->>UI: updated batch (next stage running, recalculated times)
        end
        C->>C: clock: the time is over → stage done, next stage started, push "… has started"
        UI->>C: GET /batches/{id} when the countdown reaches zero
    end
    C-->>UI: last stage ended → batch done, bake record created by the DB
    UI->>UI: toast "Batch completed — rate it in your history" + link /history/:id
    B->>UI: rating 4 + comment → Save
    UI->>C: PATCH /bake-records/{id}
```

The baker presses one button to bake: stages are not confirmed by hand, because the duration of a stage already
covers everything the recipe asks for in it. Errors on the way: 409 "stage already running" → reload batch; 422 "oven capacity not set" → alert with link to kitchen.

## 4. Flow — batch through the assistant (UC-01: US-34, US-35)

```mermaid
sequenceDiagram
    autonumber
    actor B as Baker
    participant UI as Web (Assistant page)
    participant A as AI Assistant
    participant C as Core API
    B->>UI: "Create a batch of 3 white loaves for tomorrow at 12"
    UI->>A: POST /conversations/{id}/messages
    UI->>UI: typing indicator, composer stays usable
    A->>C: tools (find recipe, preview batch) with the baker's JWT
    A-->>UI: message + pendingAction{create_batch, plan, expiresAt} + disclaimer
    UI->>UI: PlanCard: amounts, starter, cycles, ready window, total cost — "Nothing is saved until you confirm"
    alt Confirm
        B->>UI: Confirm plan
        UI->>A: POST …/actions/{actionId}/confirm
        A-->>UI: {batchId}
        UI->>UI: dispatch BatchCreated → the card says "Saved as a batch." with "Open the batch"
    else Change
        B->>UI: "Make it 4 loaves instead"
        UI->>A: POST …/messages (new plan replaces the old card)
    else Decline / expired
        UI->>A: POST …/decline  (or card shows "Expired — ask again")
    end
```

Alternatives: recipe not found → assistant lists similar recipes (rendered as text); 503 → alert + "Use the manual form"
(`/batches/new`); 429 → "limit reached" with the reset time from `usage/me`.

## 5. Flow — analyse a bake (UC-02: US-36)

`/history/:id` → "Ask the assistant" → `POST /assistant/api/v1/bake-records/{id}/analysis` → analysis panel with
"Informational only — based on your stage log and comment". 422 (no feedback yet) → focus the comment field with the
message "Add a comment about the result first". 503 → record unchanged, retry later.

## 6. Flow — starter feeding (US-27, US-28, US-29, US-30)

`/starters` → card "Log feeding" → sheet (compact) / dialog (medium+) with the flour and water ingredients (the usual ones proposed), their grams, kept, temperature, fed at (now)
→ `POST /starters/{id}/feedings` → card shows next feeding, expected peak and the amount after the feeding; reminder is
created by the backend. *Starter kept* is proposed by the API: the reserve plus the ripe starter no batch has used. The
backend takes flour and water from the stock of the ingredients of the feeding and prices the starter from them. Until the peak the card says *ripening until …*;
after it the usable share (two thirds unless changed) is the stock of the starter's own ingredient, which recipes and
batches use. Push permission is requested in Settings → Reminders, never automatically.

## 6a. Flow — stock: purchase, bake, correct (ST-01 – ST-07)

```mermaid
flowchart LR
    a[/ingredients/] -->|select ingredient| b[Add record]
    b -->|packs × pack size, amount, date| c[POST /ingredients/:id/records]
    c --> d[price of that date and stock from the API; stock is kept from now on]
    b -.Only price.-> c2[price of that date only; the stock is untouched]
    d --> e[/batches/new/]
    e -->|preview| f{stock check<br/>in the preview}
    f -- enough --> g[POST /batches → the API takes the ingredients]
    f -- shortages --> h[Reduce to N loaves · Bake from what is in stock · plan anyway]
    h -->|loaves or ingredientScale offered by the API| e
    g --> i[/batches/:id/]
    i -->|Cancel or Delete| j{The ingredients<br/>were already used?}
    j -- no --> k[ingredientsUsed=false → the API returns them to the stock]
    j -- yes --> l[the consumption stays in the ledger]
    a -->|Correct stock: counted quantity + reason| m[POST /ingredients/:id/stock-adjustments]
```

The client never adds or subtracts quantities: after every command it loads the ingredient list and the ledger again.
An ingredient whose stock is not kept is ignored by the stock check and is not consumed; the switch is in the ingredient form.

## 6b. Flow — recipe through the assistant (AS-01)

"Add a recipe for a beginner" → the assistant calls its `propose_recipe` tool and answers with a recipe card: ingredients
with quantities, *New ingredient* badges, stages → **Save recipe** → `POST /conversations/{id}/actions/{actionId}/confirm`
→ the Core API creates the recipe and the missing ingredients (without prices) in one transaction → toast and card link
to the recipe; the recipe list and the ingredient list reload. **Decline** discards the proposal. The quantities are the
assistant's suggestion and are labelled so; the cost stays incomplete until the baker adds prices.

## 7. Flow — public library (US-39–US-42, LR-11)

Visitor: `/library` (search) → `/library/:id` → a "Sign in to copy and comment" card replaces the comment form → `/login?returnUrl=…`.
Baker: react (toggle), comment, **Save to my recipes** → dialog that matches the ingredients of the recipe to the own ones (use an own ingredient instead, or add it with what is on the shelf) → message with an **Open** link to the new `/recipes/:id`; **Report** → dialog with a
reason. Owner on their publication: **Remove from library** in the More menu. Admin: **Administration** in the
navigation → `/admin` (counters) → tab **Reports** → open report → Reject (keep) or Remove; tab **Users** → search → ⋯ → Block,
Make an administrator or Delete the account → confirm; tab **Content** → search → Remove a publication (with a reason) or a
comment.

## 8. Flow — session and errors

```mermaid
stateDiagram-v2
    [*] --> Anonymous
    Anonymous --> SignedIn: login 200 (access token + refresh cookie)
    Anonymous --> SignedIn: app start, POST /auth/refresh 200
    SignedIn --> SignedIn: API 2xx / 4xx (not 401)
    SignedIn --> Refreshing: 1 min before exp, or a 401
    Refreshing --> SignedIn: POST /auth/refresh 200 → new access token
    Refreshing --> Anonymous: refresh 401 → toast "session ended", keep returnUrl
    SignedIn --> Anonymous: Sign out (POST /auth/logout revokes the refresh token, clear token, clear SW cache)
    SignedIn --> Anonymous: Delete account confirmed
```
