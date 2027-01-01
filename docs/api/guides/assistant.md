# AI Assistant

The assistant is a chat with Anthropic Claude (model from configuration, default `claude-haiku-5-5`) that answers
baking questions with the baker's own data and can prepare batches. The description for readers who are not
integrating with the API (purpose, prompts, recorded dialogs, limitations, user guide) is in
[docs/assistant](../../assistant/README.md).

## Conversation flow (UC-01)

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as Assistant
    participant L as Claude
    participant Core as Core API
    C->>A: POST /conversations/{id}/messages {content}
    A->>A: budget + rate limit check (Redis)
    A->>L: system prompt + tools + history
    L-->>A: tool_use find_recipes {query}
    A->>Core: GET /api/v1/recipes?search=… (baker's token)
    Core-->>A: recipes
    A->>L: tool_result
    L-->>A: tool_use propose_batch {recipeId, loaves, start}
    A->>Core: POST /api/v1/batches/preview (nothing saved)
    Core-->>A: plan with cost and timeline
    A->>A: store pending action (Redis, 30 min)
    A->>L: tool_result {actionId, plan} as references (t2.plan.totalCost, …)
    L-->>A: text with references to the plan ({{t2.plan.totalCost}})
    A->>A: insert the referenced values, check numbers the model typed itself
    A-->>C: 200 {message, pendingAction, toolCalls, usage}
    C->>A: POST /conversations/{id}/actions/{actionId}/confirm
    A->>Core: POST /api/v1/batches (source = assistant)
    A-->>C: 200 {batchId}
```

At most 6 tool rounds per message. The tools are read-only except `propose_batch` and `propose_recipe`, which only
*propose*.

| Tool | Core API call |
|---|---|
| `find_recipes`, `get_recipe` | recipe list / effective recipe |
| `calculate_cost`, `calculate_timeline`, `calculate_start_window`, `calculate_production_figures` | calculator endpoints |
| `find_ingredients`, `get_ingredient_prices` | ingredients by name with price and stock, price history |
| `list_starters`, `get_missing_data` | starters, warnings |
| `preview_batch_plan`, `propose_batch` | batch preview (+ pending action) |
| `propose_recipe` | ingredient list, to mark the ingredients the baker does not have yet (+ pending action) |
| `get_bake_analysis_data` | bake record, stage log and the comments of the batch |

## Numbers come only from tools

The model does not type the numbers of the baker's data. Each tool result is shown to it as a flat list of references
(`"t2.total": 11.22`), the model writes `{{t2.total}}` (`|time` and `|date` for timestamps), and the service inserts
the exact value, formatted for the language of the conversation (late binding of numbers). A number the model types
itself must appear in a tool result of the same turn (or in the user's message). When the answer has a typed number
without a source, a reference to nothing or a reference to an empty value, the assistant asks the model once to
correct it; an unsourced number or a reference to nothing still left is shown as `[?]` and listed in `unverifiedNumbers`
(normally empty), and an empty value is shown as `—`. General advice that is not based on the baker's data
comes with a `disclaimer`. The first answer of a conversation says that it is an AI: when the model does not write it,
the service puts "I am the OneLoaf AI assistant." before the answer. Times in tool results are shown to the model in
the baker's time zone, so answers carry local clock times.

## Pending actions

`pendingAction.kind` is `create_batch` or `create_recipe`. For a batch, `plan` is the plan exactly as the Core API
computed it. For a recipe, `plan` is the recipe the assistant wrote (title, yield, ingredients with `isNew`, stages): its
quantities are the assistant's suggestion, the only numbers it may choose itself. Show the proposal and offer
**Confirm** / **Decline**.

| Call | Result |
|---|---|
| `POST …/actions/{actionId}/confirm` | `200 {batchId}`; the batch is created with `source: assistant` |
| `POST …/actions/{actionId}/confirm` (recipe) | `200 {recipeId}`; `POST /recipes/drafts` creates the recipe and the missing ingredients, without prices, in one transaction |
| `POST …/actions/{actionId}/decline` | `204`; nothing is saved |
| either, after 30 minutes or a second time | `409` |

## Bake analysis (UC-02)

`POST /api/v1/bake-records/{id}/analysis` reads the record and its stage log through the Core API, asks Claude for
probable causes, stores the text in the record and returns it. `422` when the record has no rating or comment yet,
`503` when Claude is unavailable (the record is unchanged).

## Limits and failures

| Situation | Response |
|---|---|
| more than 10 messages per minute | `429`, `Retry-After` |
| daily requests/tokens of the user or monthly budget reached | `429` with the reason in `detail` |
| Claude timeout, rate limit, 5xx or network error | `503 service-unavailable`, `Retry-After`; offer the planning form |
| tool call fails (e.g. recipe not found) | the model gets the error as a tool result and explains it |

`POST /api/v1/tour/questions` answers a question asked during the tour of the app: the request names the screen the
tour is showing (`screen`), the model gets a description of that screen instead of tools, and the answer is a few
plain sentences. Nothing is stored and nothing in the workspace can change; the question counts as one request of the
daily limit and has the same `429` and `503` answers as a chat message.

`GET /api/v1/usage/me` shows today's usage. Conversations and messages (including tool calls, `?includeTools=true`)
are stored for audit and can be deleted with the conversation.

## Privacy

Only the baker's own data reaches the model, through tools that run with the baker's token. Message contents are never
written to logs; logs carry ids, token counts and the correlation id.
