# Frontend architecture

## 0. Approach in one paragraph

OneLoaf Web is a **Blazor WebAssembly single-page application** (standalone, served as static files, installable as a
PWA). The UI is **component-based**: dumb, reusable design-system components (`Ol*`) at the bottom, feature components
above them, and routable **pages** (containers) on top that connect components to state. Shared, cross-page data follows
the **Flux / Redux pattern** through **Fluxor**: pages dispatch actions, **effects** call typed API services, pure
**reducers** produce new immutable state, components re-render from **selectors**. The code is split into **feature
modules** (one Razor class library per business area) in a **feature-sliced** layout `Host → Features → Shared`, where a
layer may depend only on layers below it; rarely used features are **lazy-loaded** assemblies. All HTTP traffic goes
through one **request pipeline** of `DelegatingHandler`s (correlation id, bearer token, ProblemDetails → typed error,
logging). Business numbers are never computed in the browser: they come from the Core API.

## 1. Context

```mermaid
flowchart LR
    user([Baker / Visitor / Admin]) -->|browser, PWA| web[OneLoaf Web<br/>Blazor WebAssembly]
    web -->|/core/api/v1 · JWT| core[Core API]
    web -->|/assistant/api/v1 · JWT| asst[AI Assistant]
    web -->|/notify/api/v1 · JWT| notif[Notification]
    sw[Service worker] -.->|offline shell, cache| web
    notif -.->|Web Push| sw
    subgraph Caddy [Caddy — one origin, TLS]
      core
      asst
      notif
      static[/ static files of the SPA /]
    end
    static --> web
```

In production the SPA, the three APIs and Grafana sit behind **one origin** (Caddy), so there is no CORS in production.
In development the SPA runs on `http://localhost:5090` and calls the services on `:5080/:5081/:5082` (CORS for that
origin only).

## 2. Solution layout

```text
src/Web/
├── OneLoaf.Web/                         ← HOST (Blazor WebAssembly app, the only executable)
│   ├── Program.cs                       DI, Fluxor, HttpClients, features, logging
│   ├── App.razor                        Router + lazy loading + AuthorizeRouteView + ErrorBoundary
│   ├── Layout/                          MainLayout, AuthLayout, AppShell (bottom bar / rail / sidebar), NavItem
│   ├── Pages/                           Home, Login, Register, ConfirmEmail, ForgotPassword, ResetPassword, Settings, NotFound
│   ├── Account/                         AccountApi, AccountAccess (e-mail confirmation, passwords), SessionEffects, SessionRefresher, SettingsService (push, export, delete account)
│   ├── Home/                            HomeState (slice of the home page)
│   ├── Tour/                            TourHost, TourScript, TourState, TourApi (tour of the app)
│   └── wwwroot/
│       ├── index.html                   viewport meta, theme bootstrap script, service worker registration
│       ├── manifest.webmanifest, service-worker.js, service-worker.published.js, icons/
│       ├── css/tokens.css, css/components.css                ← design system (copied from docs/frontend/design-system)
│       ├── css/app.css, css/editor.css                       shell and shared page styles
│       ├── js/device.js, js/push.js, js/tour.js              device and theme, Web Push, tour highlight (ES modules)
│       └── appsettings.json, appsettings.Development.json    API base URLs only (no secrets)
├── OneLoaf.Web.Shared/                  ← SHARED layer (Razor class library)
│   ├── Api/                             ApiClient, ApiResult<T>, ApiError, handlers, ServiceEndpoints options
│   ├── Contracts/Core|Assistant|Notification/   request/response records (one file per resource)
│   ├── Auth/                            TokenStore, JwtAuthenticationStateProvider, SessionMonitor, SessionState slice
│   ├── State/                           global slices: Display, Notifications (toasts), Connectivity, Photos, Media (stage media)
│   ├── Reference/                       ReferenceApi (reference data, cached for the session)
│   ├── Device/                          DeviceContext (size class, orientation, pointer, motion, segments)
│   ├── Ui/                              design-system components: OlButton, OlTextField, OlSelect, OlDialog, …
│   ├── Forms/                           ObjectGraphValidation, ServerValidation (ProblemDetails → field errors), flour form
│   ├── Formatting/                      DisplayFormat (quantities, money, durations, dates in the interface language), MarkdownParser
│   └── Localization/                    L (texts), Language, Translations, LanguageService, Languages/ru/*.json
├── OneLoaf.Web.Features.Recipes/        ← FEATURE: recipes, editor, variants, calculator, ingredients, prices, kitchen, flours
├── OneLoaf.Web.Features.Production/     ← FEATURE: batches, new batch, batch execution, calendar, starters, feedings
├── OneLoaf.Web.Features.History/        ← FEATURE (lazy): bake records, rating, stage log, statistics, photos, analysis
├── OneLoaf.Web.Features.Assistant/      ← FEATURE (lazy): conversations, chat, plan card, confirm/decline, usage
└── OneLoaf.Web.Features.Library/        ← FEATURE (lazy): public catalog, detail, comments, reactions, copy, publish, moderation
tests/
├── OneLoaf.Web.UnitTests/               bUnit + xUnit v3: components, reducers, effects, handlers, contract and architecture tests
└── OneLoaf.Web.E2ETests/                Playwright for .NET: user journeys against the published app
```

Every feature library has the same inner structure:

```text
OneLoaf.Web.Features.Recipes/
├── Pages/          routable containers (@page), one folder per screen when it has sub-components
├── Components/     feature components (RecipeCard, RecipeIngredients, RecipeStages, StageLineEditor, …)
├── State/          Fluxor: one file per slice with its state record, actions and reducers; effects beside it
├── Services/       RecipesApi, CatalogApi (typed, over ApiClient)
├── Models/         form models (RecipeForm, KitchenForm, …) and their mapping to and from contracts
├── _Imports.razor
└── RecipesFeature.cs   public static IServiceCollection AddRecipesFeature(this IServiceCollection s)
```

### Dependency rules (checked by `tests/OneLoaf.Web.UnitTests/ArchitectureTests.cs`, ArchUnitNET)

```mermaid
flowchart TB
    host[OneLoaf.Web — Host] --> recipes[Features.Recipes]
    host --> production[Features.Production]
    host -.lazy.-> history[Features.History]
    host -.lazy.-> assistant[Features.Assistant]
    host -.lazy.-> library[Features.Library]
    recipes --> shared[OneLoaf.Web.Shared]
    production --> shared
    history --> shared
    assistant --> shared
    library --> shared
```

1. A feature never references another feature. Cross-feature navigation uses **routes** (`/recipes/{id}`), cross-feature
   data uses **contracts in Shared** or a **global action** in Shared (e.g. `BatchCreated` raised by the assistant and
   handled by Production).
2. `Shared` references no feature and no host.
3. `Ui` components do not inject API services or `IState<>` (dumb components) — checked by the test.
4. Pages are the only classes with `@page`; only `Services` classes use `ApiClient`.

## 3. Component model

```mermaid
flowchart TB
    subgraph Page["Page (container) — e.g. RecipeDetailPage  /recipes/{id}"]
      direction TB
      st[(IState&lt;RecipeDetailState&gt;)] --> page
      page[RecipeDetailPage.razor] -->|Dispatch OpenRecipe, ChangeLoaves| disp[IDispatcher]
    end
    page --> hdr[ShellTitle — title and actions in the top bar]
    page --> media[RecipeMediaGrid — feature component]
    page --> plan[Plan block: OlNumberStepper, start dialog]
    page --> ing[RecipeIngredients — feature component]
    page --> stages[RecipeStages — feature component]
    media --> viewer[RecipeMediaDialog]
    page --> sk[OlSkeleton while loading]
    page --> alert[OlAlert on error]
```

| Kind | Knows about | Example |
|---|---|---|
| **Design-system component** (`Shared/Ui`) | Only its parameters and `EventCallback`s; renders `ol-*` classes; owns its ARIA | `OlButton`, `OlTextField`, `OlPopover`, `OlSkeleton`, `OlDialog` |
| **Layout component** | Navigation, device class, session | `MainLayout`, `AppShell`, `NavItem`, `ShellTitle` |
| **Feature component** | Feature view models; may dispatch feature actions through a callback from the page | `RecipeIngredients`, `StageLineEditor`, `PlanCard`, `CurrentStageCard` |
| **Page (container)** | Route parameters, `IState<>`, `IDispatcher`, `NavigationManager` | `RecipesPage`, `BatchPage`, `AssistantPage` |

## 4. State management

### Local vs global

| Kind | Where | Examples |
|---|---|---|
| **Local** (component) | fields in the component, `EditContext` | form inputs before submit, an open/closed menu, the selected tab, chat input text |
| **Feature global** (Fluxor slice per feature) | `Features.*/State` | recipe list + filters, current recipe + calculator result, current batch, starters, history filters, conversation |
| **App global** (Fluxor slices in Shared) | `Shared/State`, `Shared/Auth` | `Session` (user, token expiry, role), `Display` (theme, scale, motion, size class), `Notifications` (toasts), `Connectivity` (online/offline) |

Rule of thumb: state goes global when two components that are not parent/child need it, when it must survive navigation
(the recipes filter when returning from a recipe), or when an async chain spans several pages.

### Flux flow

```mermaid
sequenceDiagram
    autonumber
    participant P as RecipeDetailPage
    participant D as Dispatcher
    participant E as RecipeDetailEffects
    participant A as RecipesApi
    participant R as Reducers of RecipeDetailState
    participant S as Store (RecipeDetailState)
    P->>D: Dispatch(ChangeLoaves(3))
    D->>R: reduce → Loaves = 3
    R-->>S: new state
    D->>E: effect waits for the end of the stepping (debounce)
    E->>D: Dispatch(LoadCalculation(input))
    D->>R: reduce → Scaled, Cost, Figures = Loading
    R-->>S: new state
    S-->>P: re-render (skeleton)
    E->>A: scaled recipe · cost · production figures (parallel)
    A-->>E: ApiResult<…> ×3
    E->>D: Dispatch(CalculationLoaded(input, scaled, cost, figures))
    D->>R: reduce → each result Loaded or Failed on its own
    R-->>S: new state
    S-->>P: re-render (quantities, cost table / alert per block)
```

### Slices

| Slice | State (records) | Main actions | Effects call |
|---|---|---|---|
| `Session` | `Status`, `User?`, `ExpiresAt`, `Error` | `Login`, `Register`, `LoggedIn`, `Logout`, `RefreshSession`, `SessionExpired` | `AccountApi` |
| `Display` | preferences (`Theme`, `Scale`, `ReduceMotion`), device (size class, orientation, pointer), collapsed navigation | `SetTheme`, `SetScale`, `SetReduceMotion`, `SetNavCollapsed`, `DeviceChanged` | `device.js`, `localStorage` |
| `Connectivity` | `IsOnline` | `ConnectivityChanged` | `device.js` |
| `Notifications` | `ImmutableList<Toast>` | `ShowToast`, `DismissToast` | timer |
| `Photos`, `StageMedia` | downloaded photos by key; media of recipe stages, uploads in progress, video links | `LoadStagePhotos`, `OpenStageVideo`, `UploadStageMedia`, `RemoveStageMedia` | `StageMediaApi` |
| `Home` (Host) | active and next batch, starters, reminders of the next 24 hours | `LoadHome` | `ApiClient` of the Core API and Notification |
| `Tour` (Host) | status (offer, running, paused), branch, step, the baker's first recipe, question and answer, used-up daily limit | `OfferTour`, `StartTour`, `GoToTourStep`, `PauseTour`, `ResumeTour`, `EndTour`, `AskTourQuestion` | `TourApi`, `tour.js`, `localStorage` |
| `Recipes`, `RecipeDetail`, `RecipeEditor`, `RecipePhoto`, `VariantCompare` | list (query, paging), current recipe with scaled quantities, cost, figures, timeline and start window, editor data, comparison | `LoadRecipes`, `SetRecipeQuery`, `OpenRecipe`, `ChangeLoaves`, `ChangeTimelineStart`, `PlanReadyBy`, `SaveRecipe`, `CreateVariant` | `RecipesApi` |
| `Catalog`, `Kitchen` | ingredients, selected ingredient with price history and stock ledger, flours, reference data, kitchen settings | `LoadIngredients`, `SaveIngredient`, `AddRecord`, `UpdatePrice`, `AdjustStock`, `SaveFlour`, `SaveKitchen` | `CatalogApi`, `ReferenceApi` |
| `Calendar`, `NewBatch`, `Batch` | batches and reminders of a week, form data and preview of a new batch, current batch | `LoadWeek`, `PreviewBatch` (debounced), `CreateBatch`, `OpenBatch`, `RunStageCommand`, `SetBatchPaused`, `CompleteBatch` | `ProductionApi` |
| `Starters` | starters, feedings of the selected one | `LoadStarters`, `LogFeeding`, `SaveStarter` | `ProductionApi` |
| `History`, `BakeRecord` (lazy) | records, filter, statistics, selected record with stage log and photos | `LoadHistory`, `RateBake`, `AnalyseBake` | `HistoryApi` |
| `Assistant` (lazy) | conversations, messages, proposal, sending, usage | `SendChatMessage`, `ConfirmProposal`, `DeclineProposal` | `AssistantApi` |
| `Library`, `Publication`, `Publish`, `Moderation`, `Admin` (lazy) | catalog page, search, publication with comments, reports, administration panel | `SearchLibrary`, `AddComment`, `SetReaction`, `CopyPublication`, `PublishRecipe`, `ReportContent`, `LoadAdminUsers`, `RunAdminAction` | `LibraryApi`, `AdminApi` |

Conventions:

- `Loadable<T>` = `NotAsked | Loading | Loaded(T) | Failed(ApiError)` (a small discriminated record hierarchy in Shared)
  — every view renders all four cases; this is how "loading states for all async operations" is enforced by types.
- Selectors are static functions over state (`RecipesSelectors.VisibleCards(state)`) that return derived values; the
  result is memoized by input reference.
- Cross-feature chain example: `ConfirmProposal` in the Assistant → the effect calls confirm → dispatches
  **`BatchCreated`** (an action in Shared) → the Production and Home slices load their batches again, and the plan card
  links to the new batch.

### Lazy-loaded features and Fluxor

Fluxor discovers features by assembly scanning at start-up, but a lazy assembly is not loaded yet. Lazy features
therefore register their slice **when they are loaded**: `App.razor` `OnNavigateAsync` matches the path against
`FeatureAssemblies.Lazy` → `LazyAssemblyLoader.LoadAssembliesAsync` → `LazyFeatureRegistry.Register(assembly)` (Shared).
The registry reads the same attributes the start-up scan uses — `[FeatureState]`, `[ReducerMethod]`, `[EffectMethod]` —
and calls `store.AddFeature(…)` / `store.AddEffect(…)`. Services the effects need beyond the start-up container (the
feature's typed API service) come from the assembly's `IFeatureModule.CreateServices`. Pages inject `IState<TState>` as
usual: `LazyState<TState>`, registered as the open generic after `AddFluxor`, finds the feature in the store on first
use. The host references the lazy projects only for the build; no type of theirs is used at start-up.

## 5. Routing

Routes, guards and lazy loading are listed in full in `screens-and-routes.md`. Summary:

```mermaid
flowchart LR
    anon[Anonymous] --> login[/login/] & register[/register/] & lib[/library · /library/:id/]
    login -->|JWT| home[/ — Home/]
    home --> recipes[/recipes/] --> recipe[/recipes/:id/] --> edit[/recipes/:id/edit/] & compare[/recipes/:id/compare/]
    home --> batches[/batches — calendar/] --> newb[/batches/new/] & batch[/batches/:id/]
    home --> starters[/starters/] --> newst[/starters/new/]
    home --> history[/history · /history/:id/]
    home --> assistant[/assistant · /assistant/:conversationId/]
    home --> settings[/settings · /settings/kitchen · /ingredients/]
    admin[Admin role] --> mod[/admin · /admin/users · /admin/content · /admin/reports/]
```

- `App.razor`: `<Router AppAssembly=… AdditionalAssemblies=@_assemblies OnNavigateAsync=…>` with `AuthorizeRouteView`
  (`RedirectToLogin` for anonymous users, `ForbiddenView` for a missing role), `NotFoundPage` for an unknown path and
  `<Navigating>` showing a skeleton while a lazy feature downloads.
- Pages use `[Authorize]` by default (an `_Imports.razor` attribute in each feature); anonymous pages use
  `[AllowAnonymous]` (`/login`, `/register`, `/confirm-email`, `/forgot-password`, `/reset-password`, `/library`,
  `/library/{id}`, `/not-found`).
- Query-string state for shareable views: `/recipes?search=rye&archived=true`, `/batches?week=2026-W48`
  (`[SupplyParameterFromQuery]`).

## 6. Request pipeline

```mermaid
flowchart LR
    svc[RecipesApi] --> client[ApiClient.GetAsync&lt;T&gt;]
    client --> h1[CorrelationIdHandler<br/>X-Correlation-ID]
    h1 --> h2[AuthTokenHandler<br/>Bearer from TokenStore]
    h2 --> h3[ProblemDetailsHandler<br/>non-2xx → ApiError,<br/>401 → RefreshSession]
    h3 --> h4[LoggingHandler<br/>method, path, status, ms]
    h4 --> net[(fetch)]
```

Three named `HttpClient`s (`core`, `assistant`, `notification`) share the handler chain and differ only in base address
(`ServiceEndpoints` options from `wwwroot/appsettings*.json`). `ApiClient` returns `ApiResult<T>`; it never throws for an
HTTP error. Details: `api-client.md`.

## 7. Cross-cutting

| Concern | Implementation |
|---|---|
| Authentication | `JwtAuthenticationStateProvider` reads claims from the token in `TokenStore` (memory + `sessionStorage`), checks `exp`; `SessionMonitor` dispatches `RefreshSession` 1 min before expiry and after a 401, `SessionRefresher` exchanges the HttpOnly refresh cookie for a new access token (`POST auth/refresh`, also at start-up when the tab has no token); `SessionExpired` follows only when the exchange fails (ADR-F07) |
| Errors | handler pipeline → `ApiError`; `AppErrorBoundary` in `MainLayout` with a recoverable error panel (*Try again*); `Notifications` toasts |
| Logging | `ILogger<T>`; `builder.Logging.SetMinimumLevel(Information)` in Release, `Debug` in Development; never logs tokens or bodies |
| Device / adaptive | `DeviceContext` (Shared/Device) + `device.js` → `Display` slice; CSS does the layout, C# only switches the navigation component and pane count |
| PWA / offline | the service worker caches the app shell; recipe and reference reads are network-first with a cached copy as fallback, so recipes opened before stay readable. The `Connectivity` slice shows an offline banner in the shell; a write made offline fails with the usual network error |
| Tour of the app | `TourHost` (Host/Tour) sits next to the shell in `MainLayout`. `TourScript` lists the steps (five, or seven for a baker new to sourdough) with the page each opens and the `data-tour` names it highlights; `tour.js` waits for those elements, dims the page around them and keeps the cut-outs in place on scroll and resize. The texts of the steps are part of the client, so the tour works without the assistant; only a typed question goes to `POST /tour/questions`. Progress is kept in `localStorage` (`oneloaf.tour`) |
| Localization | English and Russian (ADR-F13): `L.T` / `L.N` return the text in the language chosen in Settings (stored in `localStorage`, default: browser language); `DisplayFormat` formats durations, dates and unit codes in that language, numbers keep one format; currency comes from the API |
| Performance | lazy assemblies, paged lists (*Show more*), debounced calculator and preview requests, trimming on publish |
