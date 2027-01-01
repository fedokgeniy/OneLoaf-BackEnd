# How the client works with the APIs

The full contract lives in `docs/api/`: OpenAPI 3.1 per service (`reference/*.openapi.json`, readable version in
`reference/*.md`), guides (`guides/authentication.md`, `errors.md`, `pagination.md`, `assistant.md`, `idempotency.md`) and
**recorded real exchanges** for every operation (`examples/<service>/<OperationId>.json`: method, path, request body,
status, response body, typical case + edge cases). This file says how the Blazor client uses them.

## 1. Services and base URLs

| Service | Production (same origin, Caddy strips the prefix) | Development | Named HttpClient |
|---|---|---|---|
| Core API | `/core` | `http://localhost:5080` | `core` |
| AI Assistant | `/assistant` | `http://localhost:5081` | `assistant` |
| Notification | `/notify` | `http://localhost:5082` | `notification` |

`wwwroot/appsettings.json` (committed, no secrets):

```json
{ "Api": { "Core": "/core/", "Assistant": "/assistant/", "Notification": "/notify/" } }
```

`wwwroot/appsettings.Development.json`:

```json
{ "Api": { "Core": "http://localhost:5080/", "Assistant": "http://localhost:5081/", "Notification": "http://localhost:5082/" } }
```

Relative values are resolved against `builder.HostEnvironment.BaseAddress`. Paths in services are written without a
leading slash (`api/v1/recipes`) so they append to the base address.

## 2. Pipeline

`AddOneLoafApi` (`Shared/Api/ApiServiceCollectionExtensions.cs`, called from `Program.cs`) binds `ServiceEndpoints` to
the `Api` section and registers one named `HttpClient` per service (`ServiceNames.All`: `core`, `assistant`,
`notification`) with the same chain of handlers:

```csharp
services.AddHttpClient(name, (sp, client) =>
        client.BaseAddress = sp.GetRequiredService<IOptions<ServiceEndpoints>>().Value.For(name, appBaseAddress))
    .AddHttpMessageHandler<CorrelationIdHandler>()
    .AddHttpMessageHandler<AuthTokenHandler>()
    .AddHttpMessageHandler<ProblemDetailsHandler>()
    .AddHttpMessageHandler<LoggingHandler>();
```

`ApiClientFactory` (scoped) gives an `ApiClient` per service over `IHttpClientFactory`: `Core`, `Assistant`,
`Notification`.

| Handler | Does |
|---|---|
| `CorrelationIdHandler` | adds `X-Correlation-ID` (new GUID "N" per request); the same id is shown in error toasts |
| `AuthTokenHandler` | adds `Authorization: Bearer …` from `TokenStore` when a token exists and is not expired |
| `ProblemDetailsHandler` | for non-2xx reads `application/problem+json` into `ProblemDetailsDto`, wraps it in `ApiError` (attached to the response via `HttpRequestOptions`), and reports a **401** of a request that carried a token to `SessionMonitor`, which dispatches `RefreshSession` |
| `LoggingHandler` | `ILogger` line: method, path, status, elapsed ms (never headers or bodies) |

`ApiClient` (Shared/Api), the main methods:

```csharp
public Task<ApiResult<T>> GetAsync<T>(string path, CancellationToken ct = default);
public Task<ApiResult<T>> PostAsync<TBody, T>(string path, TBody body, CancellationToken ct = default);
public Task<ApiResult> PostAsync<TBody>(string path, TBody body, CancellationToken ct = default);   // 204
public Task<ApiResult<T>> PostEmptyAsync<T>(string path, CancellationToken ct = default);
public Task<ApiResult<T>> PutAsync<TBody, T>(string path, TBody body, CancellationToken ct = default);
public Task<ApiResult<T>> PatchAsync<TBody, T>(string path, TBody body, CancellationToken ct = default);
public Task<ApiResult> DeleteAsync(string path, CancellationToken ct = default);
public Task<ApiResult<T>> PostFileAsync<T>(string path, Stream file, string fileName, string contentType, CancellationToken ct = default);
public Task<ApiResult<FileDownload>> DownloadAsync(string path, CancellationToken ct = default);   // CSV export, photos
```

`PostWithCookiesAsync` and `PostEmptyWithCookiesAsync` send the browser's cookies and are used only by the three auth
calls (login, refresh, logout).

- A `<video>` element cannot send the bearer token, so a video of a stage is played through a link: `POST /stage-media/{id}/link` returns an address that is signed and works for 30 minutes (a pre-signed URL of the object storage, or the stream endpoint of the Core API). `StageMediaApi` makes a relative address absolute against the Core API base URL; `StageMediaState` keeps the link; the batch page asks for one whenever the video on screen has none, also after the link has expired, and a failed request is shown in the viewer with *Try again*. Photos are downloaded with the token as every other photo and kept in `PhotosState`.
- JSON: `System.Text.Json` with `JsonSerializerDefaults.Web` and
  `JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)` (`ApiJsonOptions`), over the **source-generated**
  `SharedJsonContext` (trimming-safe).
- Network failure (`HttpRequestException`, `TaskCanceledException` not caused by the caller) → `ApiError.Network`.
- `ApiResult<T>` is a success with its value or a failure with its `ApiError`; no exceptions for HTTP errors.

## 3. Errors → UI

`ApiError` = `Kind` (from the ProblemDetails `type` suffix), `Status`, `Title`, `Detail`, `FieldErrors`
(`IReadOnlyDictionary<string, string[]>`), `CorrelationId`, `RetryAfter`.

| `type` / status | Kind | UI behaviour |
|---|---|---|
| `validation` 400 | `Validation` | `ServerValidation` puts `FieldErrors` into the form's `ValidationMessageStore`: the camelCase paths of the API (`items[0].loaves`) are matched to the fields of the form model; the errors are also listed above the form |
| `bad-request` 400 | `BadRequest` | "The request was not accepted." with the `detail` |
| `unauthorized` 401 | `Unauthorized` | on login: inline "E-mail or password is wrong"; elsewhere: one silent `POST auth/refresh` with the refresh cookie; only when that fails: session cleared, toast "Your session has ended. Please sign in again.", redirect `/login?returnUrl=…` |
| `forbidden` 403 | `Forbidden` | toast `detail`; for delete account or change password with a wrong password: field error on the password |
| `email-not-confirmed` 403 | `EmailNotConfirmed` | on login only: notice "Confirm your e-mail address" with *Send the letter again* |
| `not-found` 404 | `NotFound` | detail pages show an empty state ("Recipe not found", "Batch not found"); list actions: toast and reload |
| `conflict` 409 | `Conflict` | show `detail` (duplicate name / stage already running / proposal used) and reload the affected state |
| `business-rule` 422 | `BusinessRule` | inline `OlAlert` with `detail` near the action (e.g. "Set the oven capacity first" with a link to `/settings/kitchen`) |
| `too-many-requests` 429 | `RateLimited` | sign-in: "Too many sign-in attempts. Try again in N s." from `Retry-After`; assistant: the reason from `detail` (per-minute or daily limit) |
| `service-unavailable` 503 | `Unavailable` | assistant: error alert + **"Use the manual form"** link to `/batches/new` (risk R1, UC-01 A3); push: explain; retry button after `Retry-After` |
| `internal` 500 | `Server` | error toast with the correlation id ("Reference: …") |
| network | `Network` | the usual error of the action with the text "No connection to the server. Check your internet connection."; the shell shows the offline banner while `Connectivity` is offline; recipe reads come from the service-worker cache when the network fails |

Global last net: `AppErrorBoundary` in `MainLayout` catches rendering exceptions, logs them with `ILogger` and shows a
recoverable error panel (*Try again*); it recovers on navigation.

## 4. Contracts (data types)

The OpenAPI documents are **3.1** (type arrays for nullable). Code generators for C# handle 3.1 unevenly, so the request
and response types are **hand-written C# records** in `OneLoaf.Web.Shared/Contracts/{Core,Assistant,Notification}/`,
one file per area of the API, with nullable reference types matching the schema's `required` list.

Correctness is guaranteed by **contract tests**: `tests/OneLoaf.Web.UnitTests/Contracts/RecordedExamplesTests.cs` loads
every `docs/api/examples/**/*.json`, takes each `responseBody` of a 2xx case and deserializes it into the mapped record
type with `JsonSerializerOptions { UnmappedMemberHandling = Disallow }` and the source-generated context. A missing or
misspelled property fails the test.

```csharp
public sealed record CostBreakdownDto(
    Guid RecipeId, int Loaves, DateOnly AsOf, string Currency, bool IsComplete,
    IReadOnlyList<CostLineDto> Lines, decimal? Total, IReadOnlyList<MissingPriceDto> MissingPrices);

public sealed record CostLineDto(int LineNo, string Type, Guid? IngredientId, string Description,
    decimal? Quantity, string? Unit, decimal? UnitPrice, decimal? Amount, bool IsComplete);
```

- Money and quantities are `decimal` (the API sends decimals with many digits); dates `DateOnly`, instants
  `DateTimeOffset`, durations in minutes `int`.
- Codes from reference endpoints (`unit`, `stageTypeCode`, `currency`) stay `string` and are resolved against cached
  reference data; the closed sets the client branches on (`batch.status`, stage `status`, `pendingAction.kind`, cost
  line `type`) stay `string` too and are compared with named constants, so an unknown value is shown as text.
- The assistant's `pendingAction.plan` is a `JsonElement` in the OpenAPI document; for `kind = create_batch` it has the
  shape of a batch (see `examples/assistant/SendMessage.json`), for `create_recipe` the shape of a recipe draft. It is
  mapped to its contract at once in `AssistantApi` — the only `JsonElement` of API data in the client.
- Paged lists: `PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)`.
- Form models (`Features/*/Models/*Form.cs`) are separate mutable classes with DataAnnotations; mapping form ↔ request
  record is explicit (`ToRequest()`), never by reflection.

## 5. Typed API services

A service is a class over `ApiClientFactory` with one method per call:

```csharp
public Task<ApiResult<ProductionFiguresDto>> GetProductionFiguresAsync(Guid id, int loaves, CancellationToken ct = default) =>
    api.Core.GetAsync<ProductionFiguresDto>(Url.Build($"api/v1/recipes/{id}/production-figures", ("loaves", loaves)), ct);
```

| Service (where) | Endpoints |
|---|---|
| `AccountApi` (Host) | `auth/register`, `auth/login`, `auth/refresh`, `auth/logout`, `auth/confirm-email`, `auth/resend-confirmation`, `auth/forgot-password`, `auth/reset-password`, `auth/change-password` |
| `SettingsService` (Host) | `me` (DELETE), `export/recipes.csv`, `export/bake-records.csv`; Notification: `push/vapid-public-key`, `push/subscriptions`, `push/test` |
| `TourApi` (Host) | Assistant: `tour/questions`, `usage/me` |
| `ReferenceApi` (Shared, cached for the session) | `reference/units`, `currencies`, `stage-types`, `ingredient-categories`, `flour-types` |
| `StageMediaApi` (Shared — used by the recipe editor and the batch screen) | `recipe-stages/{stageId}/media` (POST, multipart `file` + `caption`), `stage-media/{id}` get/delete, `stage-media/{id}/link` |
| `RecipesApi` (Recipes) | `recipes` list/get/create/update/delete, `archive`, `unarchive`, `variants`, `comparison`, `scaled`, `cost`, `timeline`, `start-window`, `production-figures`, `photo` |
| `CatalogApi` (Recipes) | `ingredients` with `prices`, `records`, `stock-movements`, `stock-adjustments` and `photo`; `flours`, `kitchen-settings`, `warnings` |
| `ProductionApi` (Production) | `batches` list/get/create/preview/complete/cancel/delete/pause/resume/save-as-variant, `ingredients`, `kneading-plan`, `comments`, stage start/complete/skip/extend/patch/reset; `starters` with `feedings`; Notification: `reminders` |
| `HistoryApi` (History) | `bake-records` list/get/patch/delete, `statistics`, `stage-log`, `photos`; Assistant: `bake-records/{id}/analysis` |
| `AssistantApi` (Assistant) | `conversations` list/create/delete, `messages` get/post, `actions/{id}/confirm`, `decline`, `usage/me` |
| `LibraryApi` (Library) | `library` search/get/photo/comments/reactions/copy/reports/unpublish, `recipes/{id}/publish`, `admin/reports` with `resolve` |
| `AdminApi` (Library) | `admin/overview`, `admin/users` list/block/unblock/role/delete, `admin/publications`, `admin/comments` list/delete, `admin/library/{id}/remove` |

The home page reads its batches, starters and reminders in the effect of its own slice (`HomeState`), through the same
`ApiClientFactory`.

## 6. Rules that matter in the UI

- **No client arithmetic on business numbers** (rule 1). Totals, per-loaf cost, ready windows and cycles are displayed as
  returned. Formatting only: `1 500 g` (narrow no-break space thousands), `6.05 EUR`, `3–4 h`, `02:00–04:00` with
  "next day" when the date differs.
- The API has no `Idempotency-Key`: a submit button is disabled while its request runs (see `guides/idempotency.md`).
- Assistant: the first answer states that it is an AI (LR-10) and is rendered as returned; the `disclaimer` stands
  under the message; a non-empty `unverifiedNumbers` adds a warning that some numbers could not be checked.
- An assistant answer can take several seconds: the thread shows a typing indicator until it arrives.
- Mock server for work without the backend: `docs/api/tools/mock-server.md` (Prism). The e2e tests do not use Prism; they
  serve recorded examples through Playwright routing (`testing.md`).
