# OneLoaf AI assistant

The assistant is a chat inside OneLoaf, a web application for home sourdough bakers. It answers questions about the
baker's own recipes, costs, batches, starters and bakes, and prepares batches and recipes that the baker then confirms.

Live application: <https://1loaf.duckdns.org> (the chat is the *Assistant* item of the menu, after registration).

## What it is for

A baker plans by thinking backwards from "bread on the table on Saturday morning": which recipe, how many loaves, when
to start, what it costs, is the starter ready. OneLoaf has a form for each of these steps. The assistant lets the baker
say it in one sentence, in English or Russian, and get the same result the forms would give.

## What it can do

| Request | Example | Result |
|---|---|---|
| Plan a batch | "Plan 2 loaves of Country sourdough for tomorrow, start at 08:00" | a plan with the timeline, the ready window and the cost, saved only after **Confirm** |
| Calculate | "How much does one loaf cost?", "When do I start to be ready on Saturday at 09:00?" | cost breakdown, timeline, start window, dough weight and kneading cycles |
| Look up | "When should I feed my starter?", "How did the price of my flour change?" | recipes, ingredients with prices and stock, starters, data that is missing |
| Suggest a recipe | "Add a simple beginner sourdough recipe" | a complete recipe, saved only after **Confirm** |
| Analyse a bake | the *Ask the assistant* button on a bake record | probable causes of the result from the stage log and the baker's comment |
| Answer during the tour | a question about the screen the tour of the app is showing | a short explanation of the screen, without the baker's data |

Two rules shape everything else:

1. **The model does not do arithmetic.** Every number in an answer comes from a tool that calls the backend: the model
   refers to a value of a tool result and the service inserts it (late binding of numbers); a number the model types
   itself is checked against the tool results.
2. **The model does not save anything.** It can only propose; the batch or recipe is created when the baker presses
   **Confirm**.

## Documents

| Document | Contents |
|---|---|
| [Architecture and model](architecture.md) | components and request flow (diagrams), the 14 tools, preprocessing, safeguards, the reserve model, the choice of the model with reasons and measurements |
| [Prompts](prompts.md) | the system prompt with a comment on every rule, the prompt templates, typical dialogs |
| [Dialog examples](dialogs.md) | 17 recorded dialogs with the real model, including incorrect requests and how the assistant reacts |
| [Limitations](limitations.md) | what the assistant cannot do and must not do, and what enforces it |
| [User guide](user-guide.md) | how a baker uses the chat, step by step |
| [Evidence](evidence.md) | tool use, monitoring, logs, tests and screenshots |
| [Developer guide](developer-guide.md) | how to add a tool, change a prompt, add a model or provider, and run the tests and the load scenario |
| [API reference](../api/reference/assistant.md) | all 10 operations of the assistant service with recorded request/response examples; [OpenAPI](../api/reference/assistant.openapi.json); [integration guide](../api/guides/assistant.md) |

## Criteria: where it is implemented and how to check

| Stated in the criterion | Where it is implemented | How to check |
|---|---|---|
| Repository | <https://github.com/fedokgeniy/OneLoaf-BackEnd> (public; no keys or tokens in it) | open the link; the *Secret scan (gitleaks)* job of the `security` workflow runs on every push |
| Deployed application | <https://1loaf.duckdns.org> | open it, register, open *Assistant*; health: <https://1loaf.duckdns.org/assistant/health/ready> |
| Description of the assistant: purpose and abilities | this page | read above; try the examples of the [user guide](user-guide.md) |
| Architecture: diagram | [architecture.md](architecture.md) § Components, § One message | compare with `src/Services/Assistant` (three projects: API, Application, Infrastructure) |
| Choice of the model with reasons | [architecture.md](architecture.md) § Model | model id in `AnthropicClaudeClient.cs` and `Anthropic__Model`; measurements in [dialogs.md](dialogs.md) § Totals |
| System prompt with explanations | [prompts.md](prompts.md) § System prompt | the prompt itself: `src/Services/Assistant/OneLoaf.Assistant.Application/Prompts/system.md` |
| At least 3 prompt templates | [prompts.md](prompts.md) § Templates (8 templates) | `Prompts/system.md`, `Prompts/analysis.md`, `Prompts/tour.md`, `Chat/Prompts.cs` |
| Typical dialogs | [prompts.md](prompts.md) § Typical dialogs | repeat them in the chat |
| API description | [API reference](../api/reference/assistant.md), [OpenAPI](../api/reference/assistant.openapi.json) | Swagger UI of the running service: `/swagger` (local `http://localhost:5081/swagger`) |
| Limitations | [limitations.md](limitations.md) | dialogs 5 and 11–16 in [dialogs.md](dialogs.md) |
| User guide | [user-guide.md](user-guide.md) | follow it in the deployed application |
| At least 10 dialog examples, with incorrect requests | [dialogs.md](dialogs.md): 17 dialogs, 7 of them incorrect or out of scope | send the same messages in the chat; answers vary in wording, not in numbers |
| Tool use (3 and more) | 14 tools: [architecture.md](architecture.md) § Tools, `src/Services/Assistant/OneLoaf.Assistant.Application/Tools` | [evidence.md](evidence.md) § Tool use; `GET /api/v1/conversations/{id}/messages?includeTools=true` shows every call |
| Monitoring | token, request and cost counters, dashboard, alert: [evidence.md](evidence.md) § Monitoring | `/metrics` of the service; `deploy/grafana/dashboards/oneloaf-overview.json`, `deploy/prometheus/alerts.yml` |
| Tests | `tests/OneLoaf.Assistant.UnitTests` (15), `tests/OneLoaf.IntegrationTests/Assistant` (4): [evidence.md](evidence.md) § Tests | `dotnet test tests/OneLoaf.Assistant.UnitTests`; the `assistant` workflow in GitHub Actions |

## Run it locally

```bash
cp .env.example .env        # set the passwords, the JWT keys and Anthropic__ApiKey
docker compose up -d --build
```

The assistant listens on `http://localhost:5081` (Swagger UI at `/swagger`), the web client on `http://localhost:8090`
with `docker compose --profile web up -d web`. The API key is read from the environment only; it is in no file of the
repository.
