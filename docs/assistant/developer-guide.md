# Developer guide

How to extend the assistant: a new tool, a changed prompt, another model or provider. Paths are relative to
`src/Services/Assistant/`. The structure of the service is described in [architecture.md](architecture.md).

## Where things are

| Task | Place |
|---|---|
| a tool | `OneLoaf.Assistant.Application/Tools/` |
| tool names | `Tools/ToolNames.cs` |
| Core API paths the tools call | `Tools/CoreApiRoutes.cs` |
| registration of tools and services | `OneLoaf.Assistant.Application/DependencyInjection.cs` |
| prompt texts | `OneLoaf.Assistant.Application/Prompts/*.md`, `Chat/Prompts.cs` |
| preprocessing of a message | `Chat/MessagePreprocessor.cs` |
| the tool loop | `Chat/ChatService.cs` |
| late binding of numbers and the check of typed numbers | `Verification/NumberBinder.cs`, `Verification/NumberProvenanceVerifier.cs` |
| limits and prices | `Budget/AssistantOptions.cs`, `Budget/UsageGuard.cs` |
| model clients | `Claude/IClaudeClient.cs`, `Claude/FallbackClaudeClient.cs`, `OneLoaf.Assistant.Infrastructure/Claude/AnthropicClaudeClient.cs` |
| metrics | `OneLoaf.Assistant.Infrastructure/AssistantMetrics.cs` |

## Add a tool

A tool is one class that implements `IAssistantTool`. The loop, the registry and the Claude client do not change.

1. **Decide what it reads.** A tool calls one endpoint of the Core API with the baker's token. If the endpoint does not
   exist, add it to the Core API first: the assistant has no access to the database and never calculates.
2. **Add the name** to `Tools/ToolNames.cs` and, for a new path, the route to `Tools/CoreApiRoutes.cs`.
3. **Write the class.** For a `GET` endpoint derive from `CoreApiTool` and implement two members:

   ```csharp
   /// <summary><c>get_batch</c>.</summary>
   public sealed class GetBatchTool(ICoreApiClient coreApi) : CoreApiTool(coreApi)
   {
       /// <inheritdoc />
       public override ClaudeToolDefinition Definition { get; } = new(ToolNames.GetBatch,
           "A batch with its stages and their planned and actual times. Use it for questions about a running batch.",
           Schema(new { batchId = new { type = "string", format = "uuid" } }, "batchId"));

       /// <inheritdoc />
       protected override string? BuildPath(JsonElement input, out string? problem)
       {
           problem = "batchId must be a UUID.";
           return TryGetGuid(input, "batchId", out var id) ? $"{CoreApiRoutes.Batches}/{id}" : null;
       }
   }
   ```

   `Definition` is what the model sees; `BuildPath` validates the arguments the model sent and returns the path, or
   `null` with a message the model can act on. The helpers of `ToolInput` (`TryGetGuid`, `TryGetInt`, `TryGetInstant`,
   `GetString`, `Schema`) cover the usual argument types. A tool that needs more than one call or a request body
   implements `IAssistantTool` directly, as `ProposeBatchTool` does.
4. **Register it** in `AddAssistantApplication`: `services.AddScoped<IAssistantTool, GetBatchTool>();`.
5. **Tell the model when to use it**, if the description alone is not enough: one rule in `Prompts/system.md`.
6. **Test it** in `tests/OneLoaf.Assistant.UnitTests`: add the tool to `Registry()`, script the model to call it and
   check the Core API path and the error for bad arguments (`Tools_ValidateInputAndMapCoreApiErrors` is the pattern).
7. **Document it**: the tool table of [architecture.md](architecture.md).

Rules a tool must keep:

| Rule | Reason |
|---|---|
| it does not write | a batch or a recipe is created only by the confirm endpoint; a tool that prepares something stores a proposal through `IPendingActionStore` |
| it returns the JSON of the Core API unchanged, with descriptive field names | the service turns the JSON into the references the model writes (`t1.total`), and the check accepts a typed number only when it occurs in a tool result |
| it returns errors as `ToolResult.Error`, never throws for bad input | the model reads the error and corrects the call |
| its description says what it returns and when to use it | the description is the only thing the model knows about the tool |
| its name and schema stay stable | tool definitions are part of the cached prompt prefix; every change invalidates the cache once |

## Change or add a prompt

Prompt texts are Markdown files embedded in the assembly (`Prompts/*.md`, picked up by the project file) and read once
by `Chat/Prompts.cs`.

1. Edit `Prompts/system.md` (chat) or `Prompts/analysis.md` (bake analysis). One rule per line, imperative, with the
   reason in [prompts.md](prompts.md), not in the prompt.
2. Keep everything that varies out of the system prompt: the date, the time zone and the language go to the context
   line (`Prompts.Context`), which is sent after the cached part.
3. A new prompt is a new file in `Prompts/` and a new property in `Prompts.cs` (`Read("Prompts.<file>.md")`).
4. A text the service writes itself (a notice, a fixed answer) is a constant in `Prompts.cs`, not a prompt.
5. Run the unit tests, then replay the dialogs the rule concerns against the real model (see below) and update
   [prompts.md](prompts.md) and, when an answer changed, [dialogs.md](dialogs.md).

A rule that must hold is not left to the prompt alone: add a check in code, as the number check, the AI notice and the
message preprocessing do.

## Change the preprocessing

`MessagePreprocessor.Prepare` returns the cleaned text, the detected language and the injection flag.

| Change | Where |
|---|---|
| another tag that a message must not forge | the list in `StructureTagRegex` |
| another injection phrasing | `InjectionRegex`; add the phrase to `Preprocessor_CleansTheTextDetectsTheLanguageAndFlagsInjections` |
| another language named in the context line | `DetectLanguage` and `LanguageName` |

The flag only counts and logs. Blocking a message on a pattern would also block a baker who asks what a system prompt
is, so the defence is the wrapper, the rules and the absence of writing tools.

## Change the model, add a reserve or another provider

| Change | How |
|---|---|
| another Claude model | `Anthropic__Model`, and its prices in `Assistant__Pricing__*`; the client sends thinking disabled, so the model must accept that |
| another reserve model | `Anthropic__FallbackModel` and `Assistant__FallbackPricing__*`; empty switches the reserve off |
| another provider as the reserve | a class that implements `IClaudeClient` for that provider: it maps `ClaudeRequest` (system text, context, tool definitions, messages with text, tool-use and tool-result blocks) to the provider's request and its answer to `ClaudeResponse`, and throws `ExternalServiceUnavailableException` on a timeout, `429` or `5xx`. Register it as the second argument of `FallbackClaudeClient` in `OneLoaf.Assistant.Infrastructure/DependencyInjection.cs` |

After any of these, replay the dialogs: tool selection and rule following are properties of the model, not of the code.

## Settings

| Variable | Default | Meaning |
|---|---|---|
| `Anthropic__ApiKey` | — | API key, only in the environment |
| `Anthropic__Model` | `claude-haiku-5-5` | main model |
| `Anthropic__FallbackModel` | `claude-haiku-4-5` in the compose files | reserve model |
| `Anthropic__MaxTokens` | 4096 | output limit of one model call |
| `Anthropic__TimeoutSeconds` | 60 | timeout of one model call |
| `Anthropic__MaxRetries` | 1 | retries of the main model before the reserve |
| `Assistant__DailyRequestLimit` | 50 | messages per baker per day |
| `Assistant__DailyTokenLimit` | 200000 | tokens per baker per day |
| `Assistant__MessagesPerMinute` | 10 | messages per baker per minute |
| `Assistant__MonthlyBudgetUsd` | 4.5 | spend of the whole service per month |
| `Assistant__MaxToolRounds` | 6 | tool rounds per message |
| `Assistant__HistoryWindow` | 20 | previous messages sent to the model |
| `Assistant__Pricing__*`, `Assistant__FallbackPricing__*` | prices of the two models | USD per million tokens, for the limits and the cost metric |

## Run and test

```powershell
docker compose up -d db migrator rabbitmq redis core-api assistant
dotnet test tests/OneLoaf.Assistant.UnitTests
dotnet test tests/OneLoaf.ArchitectureTests
dotnet test tests/OneLoaf.IntegrationTests --filter "FullyQualifiedName~Assistant"
```

| Suite | Uses the real model | What it covers |
|---|---|---|
| unit tests | no, a scripted model | preprocessing, the loop, the number check, limits, the reserve model, the tools |
| architecture tests | no | layer rules, and that the limits in these documents equal the code |
| integration tests | no, a scripted model | the service with PostgreSQL, Redis and the Core API in containers |
| recorded dialogs | yes | behaviour of the real model; replay as in [evidence.md](evidence.md) § Reproduce a dialog |

### Load scenario

`tests/load/assistant.js` (k6) runs 10 bakers for one minute against the conversation list, the messages of a
conversation and the usage endpoint, with one account.

```powershell
k6 run -e EMAIL=baker@example.test -e PASSWORD=... tests/load/assistant.js
k6 run -e EMAIL=baker@example.test -e PASSWORD=... -e CHAT=1 tests/load/assistant.js
```

Without `CHAT=1` no model is called. With it every virtual user sends one message, 10 at the same moment: this is the
limit of 10 messages per minute of one account, and it costs about 0.01 USD. The thresholds are p95 below 1 s for the
endpoints of the service, p95 below 20 s for an answer of the model and less than 1 % failed requests. The answer time
is the time of the model and the Core API calls it asks for; the service adds the checks around them.
