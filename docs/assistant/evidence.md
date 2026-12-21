# Evidence

What shows that the assistant uses tools, is monitored and is tested. Everything here can be repeated on a local stack
(`docker compose up -d --build`) or seen in the deployed application.

## Tool use

The model has 14 tools (list in [architecture.md](architecture.md#tools)); each is a class in
`src/Services/Assistant/OneLoaf.Assistant.Application/Tools`, registered in `DependencyInjection.cs`.

### In the recorded dialogs

Eleven different tools were called in the 18 dialogs of [dialogs.md](dialogs.md), up to four in one answer:

| Tool | Dialogs |
|---|---|
| `find_recipes` | 1–6, 9, 14, 18 |
| `propose_batch` | 1, 4, 18 |
| `calculate_cost` | 1, 2, 6, 9 |
| `calculate_production_figures` | 1 |
| `calculate_start_window` | 3 |
| `propose_recipe` | 7 |
| `list_starters` | 8 |
| `find_ingredients`, `get_ingredient_prices` | 10 |
| `get_recipe` | 14 |
| `get_bake_analysis_data` | 17 |

The response of every message lists the calls of that turn:

```json
"toolCalls": [ { "name": "find_recipes", "succeeded": true }, { "name": "propose_batch", "succeeded": true } ]
```

### In the stored conversation

Every tool call is stored with its input and output and can be read back
(`GET /api/v1/conversations/{id}/messages?includeTools=true`). Dialog 10, as stored (outputs shortened):

```text
user      | How did the price of my bread flour change?
tool      | find_ingredients       | {"input": {"query": "bread flour"},
                                      "output": {"items": [{"id": "6e5da3e5-…", "name": "Bread flour", "stock": 3000.0, "unitCode": "g", …}]}}
tool      | get_ingredient_prices  | {"input": {"ingredientId": "6e5da3e5-…"},
                                      "output": [{"price": 9.0, "currency": "EUR", "unitPrice": 0.0018, "perQuantity": 5000.0,
                                                  "changePercent": null, "effectiveFrom": "2026-11-20"}]}
assistant | I am the OneLoaf AI assistant. Your bread flour price history has only one entry, so there's no change to report yet. …
```

The figures of the answer (9 EUR per 5000 g, effective from 20 November 2026) are the values `price`, `perQuantity`
and `effectiveFrom` of the tool output: the model referred to them and the service inserted them. The stored output is
the Core API JSON; the model saw the same values as a flat list of references (`t2.0.price`, `t2.0.effectiveFrom`, …).

### In the logs

The service writes one structured line per answer and one per confirmed proposal (no message text, only ids, counts and
the names of references):

```text
2026-12-21T12:50:41.842Z  Conversation 51f22a3d-…: 3 tool calls, 0 references bound, 1424 in / 279 out
2026-12-21T12:51:24.284Z  Conversation 21237f8c-…: correction requested, typed numbers [], broken references [], empty references ["t2.plan.totalCost"]
2026-12-21T12:51:26.285Z  Conversation 21237f8c-…: 2 tool calls, 12 references bound, 10168 in / 1231 out
2026-12-03T21:34:01.397Z  Proposal "create_batch" saved from the assistant as d5989e72-… for 19e6660e-…
2026-12-03T21:23:39.337Z  Conversation 1ebf96fb-…: 1 unverified numbers removed                (warning)
```

The first line is an answer without numbers (the question which recipe is meant, dialog 4). The second and third are
the next turn of the same dialog: the draft referred to the empty total cost of the plan, the service asked for one
correction, and the final answer had 12 values inserted from the tool results (corrections are described in
[dialogs.md](dialogs.md#protective-behaviour-seen-in-other-runs)). The last line is the service replacing by `[?]` what
was still wrong after a correction: a number the model typed without a source or a reference to nothing.

### In the interface

A proposal made with `propose_batch` is shown as a card; the batch is created by **Confirm plan**, not by the model.

![Plan card with Confirm and Decline](img/chat-plan-card.jpg)

A request outside the scope is declined without any tool call and carries the fixed disclaimer.

![Refusal of an off-topic request and of a false "saved"](img/chat-refusal.jpg)

## Monitoring

### Metrics

The service exports five counters of its own on `/metrics` (OpenTelemetry, Prometheus format) next to the standard
HTTP and runtime metrics:

```text
# HELP oneloaf_ai_requests_total Assistant turns sent to Claude.
oneloaf_ai_requests_total{otel_scope_name="OneLoaf"} 5
# HELP oneloaf_ai_tokens_total Tokens billed by Claude.
oneloaf_ai_tokens_total{otel_scope_name="OneLoaf"} 28406
# HELP oneloaf_ai_cost_usd_total Cost of the assistant by the configured prices.
oneloaf_ai_cost_usd_total{otel_scope_name="OneLoaf"} 0.005138
```

`oneloaf_ai_messages_total` counts the messages of bakers with the labels `language` (`ru`, `uk`, `be`, `latin`,
`unknown`) and `suspicious` (`true` when the text matched an injection pattern); `oneloaf_ai_fallbacks_total` counts the
requests answered by the reserve model. Both appear after the first event.

(Read from the local service after five answers; the counters start at zero when the service starts.)

| What | Where |
|---|---|
| counters | `src/Services/Assistant/OneLoaf.Assistant.Infrastructure/AssistantMetrics.cs` |
| scraping | `deploy/prometheus/prometheus.yml`, job `assistant` |
| dashboard | `deploy/grafana/dashboards/oneloaf-overview.json`: panels *AI cost (24 h)* and *Assistant tokens and requests*, with latency and error panels per service |
| alert | `deploy/prometheus/alerts.yml`: `AiDailyCostHigh` when the cost of 24 hours exceeds 0.50 USD; `ServiceDown`, `HighErrorRate`, `HighLatency` cover the service itself |
| logs | structured JSON to Loki (`deploy/loki/loki.yml`), searchable by `CorrelationId`, which every error response also carries |

### Usage and budget

The same token counts feed the limits, kept in Redis: per baker per day and for the whole service per month.

```http
GET /api/v1/usage/me
```

```json
{ "day": "2026-12-21", "requests": 12, "requestLimit": 50, "tokens": 180386, "tokenLimit": 200000, "costUsd": 0.00839 }
```

(The second demo baker after the recording of [dialogs.md](dialogs.md); the token count includes cached prompt tokens,
which is why the first demo baker reached the daily limit.) The chat shows the first two figures under the message field.

## Tests

| Suite | What it proves | Run |
|---|---|---|
| `tests/OneLoaf.Assistant.UnitTests` (15 tests) | preprocessing of a message (hidden characters, forged tags, language, injection flag), the wrapping of the baker's messages, the reserve model answering when the main one is down; the tool loop with a scripted model: recipe found, batch proposed, pending action returned; an invented number gets one correction and is then redacted; refusal, round limit and unknown tool; confirm saves through the Core API, decline and an expired proposal fail; a proposed recipe marks new ingredients and is saved only on confirm; the number verifier; daily limit and monthly budget; tool input validation and error mapping; tool times shown in the baker's zone | `dotnet test tests/OneLoaf.Assistant.UnitTests` |
| `tests/OneLoaf.IntegrationTests/Assistant` (4 tests) | the real services with PostgreSQL, Redis and RabbitMQ in containers and a scripted model: a plan made with tools and confirmed becomes a batch with source `assistant`; Claude unavailable gives `503`; a tour question is answered without tools and counted in the usage; another user's conversation gives `404` | `dotnet test tests/OneLoaf.IntegrationTests` |
| documentation check (`tests/OneLoaf.ArchitectureTests`) | the limits written in these documents (message length, output tokens, timeout, daily limits, tool rounds, history) equal the constants and defaults of the code | `dotnet test tests/OneLoaf.ArchitectureTests` |
| load scenario (`tests/load/assistant.js`) | 10 bakers at once on the endpoints of the service, optionally with one real chat message each | [developer guide](developer-guide.md) |
| contract check | the OpenAPI document of the service equals the committed one; every operation has a recorded example | same run |
| CI | build, unit and integration tests and a coverage gate on every push (workflow `assistant`); images and dependencies are scanned by the workflow `security` | GitHub Actions |

The tests use a scripted model on purpose: they are deterministic and cost nothing. The behaviour of the real model is
shown by the recorded dialogs.

## Reproduce a dialog

```bash
# sign in
TOKEN=$(curl -s https://1loaf.duckdns.org/core/api/v1/auth/login \
  -H 'Content-Type: application/json' -d '{"email":"<you>","password":"<password>"}' | jq -r .accessToken)

# start a conversation and send a message
CONV=$(curl -s -X POST https://1loaf.duckdns.org/assistant/api/v1/conversations \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d '{}' | jq -r .id)
curl -s -X POST https://1loaf.duckdns.org/assistant/api/v1/conversations/$CONV/messages \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"content":"How much does one loaf of Country sourdough cost?"}' | jq '{text: .message.content, toolCalls, usage}'

# see the tool calls with their inputs and outputs
curl -s "https://1loaf.duckdns.org/assistant/api/v1/conversations/$CONV/messages?includeTools=true" \
  -H "Authorization: Bearer $TOKEN" | jq '.[] | {role, toolName}'
```
