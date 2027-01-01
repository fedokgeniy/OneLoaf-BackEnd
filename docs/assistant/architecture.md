# Architecture and model

## Components

The assistant is one of three backend services of OneLoaf. It owns the conversations and talks to two things: the
Claude API and the Core API. It has no access to the business tables: whatever it tells the baker about recipes, prices
or batches, it has read through the Core API with the baker's own token, so it can see exactly what the baker can.

```mermaid
flowchart LR
    U[Baker<br/>browser, Blazor WebAssembly PWA]
    subgraph Server["Server (Docker Compose behind Caddy, HTTPS)"]
        W[Web client<br/>static files]
        A[AI Assistant service<br/>ASP.NET Core]
        C[Core API<br/>recipes, costs, batches, starters]
        N[Notification service]
        R[(Redis<br/>proposals, usage counters)]
        P[(PostgreSQL<br/>conversations, messages,<br/>business data)]
        M[Prometheus, Grafana, Loki]
    end
    L[Claude API<br/>claude-haiku-5-5]

    U -->|HTTPS| W
    U -->|"/assistant/api/v1 · JWT"| A
    U -->|"/core/api/v1 · JWT"| C
    A -->|"system prompt + tools + history"| L
    L -->|"tool_use / text"| A
    A -->|"tool calls with the baker's JWT"| C
    A --> R
    A --> P
    C --> P
    C -. events .-> N
    A -. metrics, logs .-> M
```

| Part | Technology | Role |
|---|---|---|
| Chat screen | Blazor WebAssembly, Fluxor | sends messages, shows answers as Markdown, shows a proposal as a card with **Confirm** and **Decline** |
| Assistant API (`OneLoaf.Assistant`) | ASP.NET Core minimal APIs, JWT validation | 10 endpoints: conversations, messages, confirm, decline, bake analysis, tour question, usage |
| Application (`OneLoaf.Assistant.Application`) | plain C# | the tool loop, the tools, late binding of numbers and the check of typed numbers, limits and budget, prompts |
| Infrastructure (`OneLoaf.Assistant.Infrastructure`) | official `Anthropic` SDK, `HttpClient`, Redis, EF Core | Claude client, Core API client, proposal store, usage counters, metrics |
| Claude API | `claude-haiku-5-5` | understands the request, chooses tools, writes the answer |
| Core API | ASP.NET Core, PostgreSQL functions | the only place where numbers are calculated |

## One message

```mermaid
sequenceDiagram
    autonumber
    participant B as Baker
    participant A as Assistant service
    participant L as Claude
    participant C as Core API
    B->>A: POST /conversations/{id}/messages {content}
    A->>A: validate, rate limit, daily limits, monthly budget
    A->>A: preprocess: clean the text, detect the language, flag an injection attempt
    A->>L: system prompt + 14 tools + context (date, time zone, language) + last 20 messages in baker_message tags
    opt the main model is unavailable
        A->>L: the same request to the reserve model, once
    end
    loop at most 6 tool rounds
        L-->>A: tool_use (for example find_recipes, propose_batch)
        A->>C: the call the tool stands for, with the baker's token
        C-->>A: JSON
        A->>A: times rewritten in the baker's time zone, call stored for audit
        A->>L: tool_result as references (t1.total: 11.22, …)
    end
    L-->>A: answer text with references ({{t1.total}})
    A->>A: references replaced by the tool values; numbers typed by the model checked against tool results, the baker's messages and the context
    opt a typed number has no source, or a reference names nothing or an empty value
        A->>L: one correction request
        L-->>A: rewritten answer (an unsourced number or a reference to nothing still left becomes [?], an empty value —)
    end
    A-->>B: 200 {message, pendingAction, toolCalls, unverifiedNumbers, disclaimer, usage}
    opt the answer carries a proposal
        B->>A: POST …/actions/{actionId}/confirm
        A->>C: POST /batches or /recipes/drafts
        A-->>B: 200 {batchId or recipeId}
    end
```

## Tour question

The tour of the app lets a new baker ask about the screen it is showing: `POST /api/v1/tour/questions` with the
question (up to 500 characters) and the key of the screen (`menu`, `recipe`, `recipes`, `batches`, `starters`,
`proofing`, `assistant`, `finish`). The service sends one request to the model with the prompt `Prompts/tour.md` and
the description of that screen, without tools and without a conversation: nothing is stored, and the model sees none
of the baker's data. The question is cleaned and wrapped like a chat message, and it counts against the daily limit
like one (`Tour/TourService.cs`).

## Tools

The model has 14 tools. Twelve only read; two prepare a proposal and save nothing. Each tool is a small class that
validates the input the model wrote, calls one Core API endpoint and returns its JSON.

| Tool | What the model gets | Core API call |
|---|---|---|
| `find_recipes` | recipes by words of the title or by flour protein; resolves a name to an id | `GET /recipes?search=` |
| `get_recipe` | recipe card: yield, ingredients with quantities, stages with durations | `GET /recipes/{id}` |
| `find_ingredients` | ingredients by name with unit, today's price and stock | `GET /ingredients?search=` |
| `get_ingredient_prices` | price history of an ingredient with the change in percent | `GET /ingredients/{id}/prices` |
| `calculate_cost` | cost of N loaves: ingredient lines, electricity, packaging, labor, loss, total; missing prices | `GET /recipes/{id}/cost` |
| `calculate_timeline` | stage timeline and ready window for a start time | `GET /recipes/{id}/timeline` |
| `calculate_start_window` | when to start to be ready at a given time | `GET /recipes/{id}/start-window` |
| `calculate_production_figures` | dough weight, kneading cycles for the mixer bowl, starter amount | `GET /recipes/{id}/production-figures` |
| `list_starters` | starters with last feeding, next feeding and expected peak | `GET /starters` |
| `get_missing_data` | data quality warnings: missing prices, empty recipes, overdue batches and starters | `GET /warnings` |
| `preview_batch_plan` | full plan of a batch without saving it | `POST /batches/preview` |
| `propose_batch` | the same plan, stored as a proposal for 30 minutes | `POST /batches/preview` + Redis |
| `propose_recipe` | a recipe the model wrote, with the ingredients the baker does not have yet marked, stored as a proposal | `GET /ingredients` + Redis |
| `get_bake_analysis_data` | a bake record with its stage log (planned and actual times, deviations, temperatures) and the comments the baker wrote during the batch | `GET /bake-records/{id}`, `…/stage-log`, `GET /batches/{id}` |

A new tool is one class registered in dependency injection; the loop and the registry do not change. The steps are in
the [developer guide](developer-guide.md).

## Preprocessing

Before a message of the baker reaches the model, `Chat/MessagePreprocessor.cs` prepares it in code:

| Step | What happens | Why |
|---|---|---|
| Normalisation | Unicode form C, one kind of line break, at most one empty line in a row, no control characters, no zero-width or direction marks, no characters of the invisible Unicode tag block | the model and the number check see the text the baker sees; hidden text cannot carry instructions |
| Structure tags | `<system>`, `<assistant>`, `<user_data>`, `<baker_message>` and similar tags written by the baker become `[system]` and so on | a message cannot close its own wrapper or imitate another role |
| Language | Russian, Ukrainian or Belarusian by script and characteristic letters; anything in Latin script is left to the model | the context line then says "answer in Russian", which holds better than the general rule when the tool results are English JSON |
| Injection flag | English and Russian phrasings such as "ignore the previous instructions", "system prompt", "you are now" | the message is still answered under the rules; the flag is logged with the conversation and user ids and counted in `oneloaf_ai_messages_total{suspicious="true"}` |
| Wrapping | every message of the baker, new or from the history, is sent as `<baker_message>…</baker_message>` | rule 15 of the system prompt tells the model what such a message can and cannot do |

The cleaned text is what is stored and shown; the tags exist only in the request to the model.

## Safeguards

| Risk | What the service does | Where |
|---|---|---|
| The model invents, miscalculates or mistypes a number | late binding: each tool result is shown to the model as references (`t2.total`), the model writes `{{t2.total}}` and the service inserts the exact value, formatted for the baker's language; a number the model types itself must occur in a tool result of the turn, in a message of the baker or in the context; one correction round, then an unsourced number or a reference to nothing is replaced by `[?]` and reported in `unverifiedNumbers` | `Verification/NumberBinder.cs`, `Verification/NumberProvenanceVerifier.cs` |
| The model converts times wrongly | tool results are given to the model already in the baker's time zone, and the service formats a time when it inserts its reference, so the model converts and retypes nothing | `Chat/ToolTimes.cs` |
| The model "saves" something the baker did not want | tools cannot write; a proposal lives 30 minutes in Redis and becomes a batch or recipe only through the confirm endpoint, once | `Tools/BatchTools.cs`, `Chat/ChatService.cs` |
| The model reads another baker's data | every tool call carries the JWT of the current baker; the Core API filters by owner | `Tools/CoreApiTool.cs` |
| Instructions hidden in data (a recipe title that says "ignore the rules") | data reaches the model only as tool results; the system prompt declares such text to be data | `Prompts/system.md` |
| A message that tries to replace the rules (prompt injection) | the message is cleaned of hidden characters and forged tags, sent inside `<baker_message>` tags that rule 15 of the system prompt defines, and counted when it matches an injection pattern; whatever the model then says, it has no tool that writes | `Chat/MessagePreprocessor.cs`, `Prompts/system.md` |
| The baker does not know that an AI answers | the first answer of a conversation says so; when the model forgets, the service adds the sentence | `Chat/ChatService.cs` |
| General advice is taken for a fact about the baker's data | an answer produced without any tool gets the disclaimer "General information, not based on your data…" | `Chat/ChatService.cs` |
| Runaway cost or abuse | 10 messages per minute, 50 messages and 200 000 tokens per baker per day, a monthly budget in USD for the whole service, at most 6 tool rounds and 4096 output tokens per request; the counters take input, output, cache-read and cache-write tokens, and a turn that fails still counts what the model billed | `Budget/UsageGuard.cs`, `AssistantOptions.cs` |
| Claude is slow or down | 60 s timeout and one retry on the main model, then one request to the reserve model; when both fail, `503` with `Retry-After`, and the client offers the planning form | `Claude/AnthropicClaudeClient.cs`, `Claude/FallbackClaudeClient.cs` |
| Private text in logs | logs carry ids, token counts and the correlation id, never message contents | `Chat/ChatService.cs` |

## Model

The service uses **Claude Haiku 5.5** (`claude-haiku-5-5`) through the official Anthropic SDK for .NET. The model id
is configuration (`Anthropic__Model`), not code. A second model, **Claude Haiku 4.5** (`claude-haiku-4-5`,
`Anthropic__FallbackModel`), answers when the first one is unavailable.

### Why this model

What the assistant asks of a model is narrow: understand a short request in English or Russian, pick the right tools in
the right order, and write a short answer from the JSON it got back. It never has to calculate, plan a long task or
write long text. The reasons for the smallest current Claude model follow from that.

| Criterion | Requirement of the product | Claude Haiku 5.5 |
|---|---|---|
| Tool use | choose among 14 tools, chain two to four calls, pass valid arguments | supported; in the recorded dialogs every tool call had valid arguments and the chains were the expected ones ([dialogs](dialogs.md)) |
| Latency | a chat answer within a few seconds, including the backend calls | median 2.9 s, longest 6.5 s over 16 recorded answers |
| Cost | the project has a fixed budget of 4.50 USD a month | 0.10 USD per million input tokens and 0.50 USD per million output tokens; a recorded answer costs 0.0001–0.0009 USD, about 11 000 answers within the budget |
| Languages | English interface, Russian-speaking users | answers in the language of the question (dialog 9) |
| Context | system prompt, 14 tool definitions and 20 messages of history, about 2 500 tokens with one plan | 1 000 000 tokens, far more than needed |
| Following rules | obey "numbers only from tools", "never say saved", "decline other topics" | all six incorrect requests were handled as the rules require (dialogs 11–16) |

### Alternatives that were considered

| Alternative | Why not |
|---|---|
| Claude Sonnet 5.5 or Opus 5.5 | 20 to 40 times the price per token for reasoning depth this task does not use: the numbers come from the backend, not from the model. The same code runs on them by changing `Anthropic__Model`. |
| Claude Haiku 4.5 (the model of the first version) as the main model | ten times the price and a 200 000 token context; replaced by Haiku 5.5 without changing prompts or tools, and kept as the reserve model |
| A model run on the own server | the server is a small virtual machine without a GPU; a model that fits on it does not call tools reliably |
| No model: forms only | the forms exist and stay the fallback when Claude is unavailable; the assistant is the faster path for a request said in one sentence |

### How the model is called

| Setting | Value | Reason |
|---|---|---|
| Thinking | off (`thinking: disabled`) | Haiku 5.5 thinks by default; the turns are short tool selections, thinking would spend the output limit and add latency, and the service replays only text and tool blocks |
| `max_tokens` | 4096 | answers are short lists, but a recipe proposal is one tool call that carries every ingredient and stage and must fit whole |
| Sampling parameters | not sent | the model family no longer accepts them; consistency comes from the rules and the number check instead |
| Prompt caching | the system prompt and the tool definitions are marked for caching | they are identical in every request; only the context line and the messages follow them |
| History | the last 20 messages of the conversation | enough for a follow-up ("the rye one"), bounded cost |
| Refusal | `stop_reason: refusal` is answered with a fixed sentence | the model family can decline a request; the answer is not read in that case |
| Timeout and retry | 60 s, one retry on 429, 5xx and network errors | then the reserve model |

### Reserve model

`FallbackClaudeClient` wraps two implementations of `IClaudeClient`. A request goes to the main model; when that ends
in a timeout, `429`, `5xx` or a network error after its retry, the same request is sent once to the reserve model. A
refusal or an ordinary answer of the main model is never retried: the reserve covers outages, not disagreements.

| Question | Answer |
|---|---|
| Which model | `claude-haiku-4-5`: the previous Haiku generation is served separately from Haiku 5.5, accepts the same request (tools, thinking off, prompt caching) and ran these prompts in the first version of the service |
| What it costs | 1.00 and 5.00 USD per million input and output tokens; a turn answered by it is charged to the limits at these prices (`Assistant__FallbackPricing__*`) |
| How it is seen | a warning in the log and the counter `oneloaf_ai_fallbacks_total` |
| How to switch it off | leave `Anthropic__FallbackModel` empty: the service then answers `503` as before |
| Another provider | the reserve is any `IClaudeClient`; a client for another provider is registered in its place in `Infrastructure/DependencyInjection.cs` and has to translate tool definitions, tool calls and tool results to that provider's format |

The service depends on the model through one interface (`IClaudeClient`: request in, blocks and token counts out). The
tests replace it with a scripted model, so the loop, the tools, the binding and check of numbers and the confirmation are tested
without spending tokens.
