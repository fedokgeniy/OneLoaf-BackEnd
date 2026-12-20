# Frontend testing

| Level | Project | Tools | Runs in CI |
|---|---|---|---|
| Component + unit | `tests/OneLoaf.Web.UnitTests` | xUnit v3, **bUnit**, fakes for API services | every push (`web.yml`) |
| Contract | same project, `Contracts/` | recorded `docs/api/examples/**/*.json` | every push |
| Architecture | same project, `ArchitectureTests.cs` | ArchUnitNET | every push |
| E2E | `tests/OneLoaf.Web.E2ETests` | **Playwright for .NET**, Chromium, route mocks from recorded examples | every push (headless) |
| Accessibility | e2e project | axe-core injected by Playwright | every push |

Coverage gate for `OneLoaf.Web.Shared` and the feature libraries: **70 %** lines (`COVERAGE_THRESHOLD` of `web.yml`,
the same threshold as the backend). The host project, which only composes pages, is outside the coverage scope
(`web.runsettings`).

## 1. Required by the topic: ≥ 3 key component tests (bUnit)

| Test class | Component | What it proves |
|---|---|---|
| `OlTextFieldTests` | `OlTextField` | label is linked to the input; error state sets `aria-invalid` + `aria-describedby`; suffix renders; two-way binding updates the model |
| `CurrentStageCardTests` | `CurrentStageCard` (Production) | a stage that has not started → Start, and Skip from the ⋯ menu, with the instructions open; the recipe disc names the recipe; a running stage → countdown, the mark of the readiness bar at its end when the time is over, Ready, and Add time by the minutes of the slider in its popover; callbacks fire with the stage; a stage with media → a preview per photo and video, the count note, the pressed one raised |
| `StageMediaEditorTests` | `StageMediaEditor` (Recipes) | a file chosen for a stage that is not stored yet waits for the save and can be dropped |
| `AssistantTests` | `PlanCard`, `AssistantPage` (Assistant) | the card shows start, loaves, starter amount, kneading cycles, ready window and total cost from the mapped `BatchDto`; Confirm raises its callback; a reply with a proposal saves nothing until Confirm, then the card links to `/batches/{id}` and `BatchCreated` is dispatched; 503 keeps the draft and offers the manual form; the recorded `SendMessage` plan maps to a batch |
| `NewBatchFormTests` | `NewBatchPage` form | a form without a name and a recipe lists what is missing and sends nothing; a recipe is previewed after the delay with the figures of the API; a rejection of the loaves by the server appears under the recipes; *Ready by* plans at the latest common start |
| `LoginPageTests` | `LoginPage` | 401 shows one generic message; success stores the token and navigates to `returnUrl`; empty fields show validation and send nothing |
| `LibraryTests` | `LibraryPage`, `LibraryDetailPage`, `PublishPage`, `ModerationPage` | signed out the recipe is readable and actions ask to sign in; a reaction is sent and its count comes back from the API; copy opens the new recipe; comment and report validation; publish opens the publication; a moderation decision needs a reason |
| `AdminTests` | `AdminOverviewPage`, `AdminUsersPage`, `AdminContentPage` | the counters and the tabs are shown; an account is deleted only after the confirmation; removing a publication needs a reason |
| `TourTests` | `TourHost` | the offer starts five steps and the second opens the baker's recipe; an answer is shown and a used-up daily limit switches the question field off while the tour goes on; a paused tour resumes on its step and Esc ends it |
| `SettingsPageTests` | `SettingsPage` | the theme switch updates the display preferences; deleting the account needs the password, a 403 shows under the field, success signs out |
| `LazyFeatureRegistryTests` | `LazyFeatureRegistry` | a feature assembly registered at run time gets its state, reducers and effects in the running store (once); its effects call the API |

Plus unit tests without rendering: `RecipesStateTests`, `RecipeDetailStateTests`, `HistoryReducersTests` and
`GlobalStateTests` (reducers and effects), `ApiPipelineTests` (problem type or status → `ApiError.Kind`, a 401 of an
authenticated request ends the session, `Retry-After` parsed, no connection → network error), `SessionMonitorTests`
(refresh before the token ends and after a 401), `DisplayFormatTests` (quantities, money, durations, windows over
midnight), `MarkdownTests` (the Markdown subset of assistant replies) and `TranslationsTests` (every text has its
Russian translation).

bUnit setup: `BunitContext` with `Services.AddFluxor(o => o.ScanAssemblies(...))` or a fake `IState<T>` for dumb
components; `JSInterop.Mode = JSRuntimeMode.Loose` for `device.js`; `BunitNavigationManager` for navigation asserts;
fake API services registered in `Services`.

## 2. Contract tests

`RecordedExamplesTests` — a `[Theory]` over the operations the client reads (an `operation → type` table in the test):
every recorded 2xx response body of the operation is deserialized into the mapped record with
`UnmappedMemberHandling.Disallow`; it fails when the backend adds or renames a field or the client mistyped one.

## 3. E2E journeys

Route mocks: a `RecordedApi` helper loads `docs/api/examples/<service>/<OperationId>.json` and registers
`page.RouteAsync("**/api/v1/recipes/*/cost*", …)` with the recorded status and body (ids in URLs are matched by pattern).
The app under test is `dotnet publish`-ed once per run (Release, trimmed — the same bundle as the image) and served by
the `WebAppFixture` (a `WebApplication` with static files and `MapFallbackToFile("index.html")` on a free local port).
The fixture reads the published `wwwroot` from `ONELOAF_E2E_WEB_ROOT`; without it the journeys are skipped, so the
backend workflows, which run every test project of the solution, are not affected. Recorded access tokens are redacted
and expire, so the journeys replace the token of the recorded login response with an unsigned token carrying the
recorded user's claims (the client reads claims only; the services verify signatures).

```powershell
dotnet publish src/Web/OneLoaf.Web -c Release -o artifacts/web
pwsh tests/OneLoaf.Web.E2ETests/bin/Debug/net10.0/playwright.ps1 install chromium
$env:ONELOAF_E2E_WEB_ROOT = "$PWD/artifacts/web/wwwroot"; dotnet test tests/OneLoaf.Web.E2ETests
```

| Journey | Checks |
|---|---|
| `SignInJourneyTests.SignIn_RecordedLogin_ShowsShellAndSignsOut` at 360×640, 768×1024, 1440×900 | protected route redirects to `/login`; recorded login; exactly one main navigation (bottom bar / rail / sidebar) with `aria-current="page"` on Home; screenshot; Sign out (account menu, on phones the More sheet) clears the token and returns to `/login` |
| `SignInJourneyTests.SignIn_WrongPassword_ShowsOneGenericMessage` | recorded 401 → one generic message in an alert, no redirect |
| `RecipeCostJourneyTests.RecipeCost_ThreeLoaves_ShowsRecordedTotalAndLines` at 360×640, 768×1024, 1440×900 | list → "Country sourdough" → loaves 3 → the cost request carries `loaves=3`; the total tile shows the recorded `total`; electricity, packaging and loss lines visible; full-page screenshot |
| `RecipesJourneyTests.Recipes_RecordedList_ShowsCardsAndSearches` at 360×640, 768×1024, 1440×900 | recorded `ListRecipes` → card linked to the recipe; full-page screenshot; typing a search sends `search=` to the API and puts it in the address bar |
| `CatalogScreensTests` at 360×640 and 1440×900 | ingredients with price history, kitchen settings and variant comparison render from recorded answers; full-page screenshots |
| `ProductionScreensTests.ProductionScreens_RecordedData_Render` at 360×640 and 1440×900 | Home, new batch with the API preview, batch page, week calendar and starters render from recorded answers; full-page screenshots |
| `HistoryAssistantScreensTests.HistoryAndAssistant_RecordedData_PlanIsSavedOnlyOnConfirm` at 360×640 and 1440×900 | history list with statistics, bake record with the rating group and stage log, assistant plan card; Confirm is the only call that saves the batch |
| `LibrarySettingsScreensTests.LibraryAndSettings_RecordedData_Render` at 360×640 and 1440×900 | signed out: library list and recipe with comments; signed in: settings, the dark theme applies to `<html>` |

## 4. Accessibility and responsive checks

- axe-core (`Deque.AxeCore.Playwright`, WCAG 2.0/2.1 A and AA rules) runs on every screen the e2e tests screenshot
  (`Accessibility.AssertNoSeriousViolationsAsync`): zero serious or critical violations, light and dark.
- The e2e browser contexts block the service worker: Playwright route mocks do not see requests a service worker makes.
- Screenshots of the pages at 360×640, 768×1024 and 1440×900 (the settings page also in the dark theme) are attached
  as CI artifacts (visual review, not pixel diffs).

## 5. Lazy loading (ADR-F04)

Measured on the Release publish (Brotli files in `_framework`): History 30.1 KB, Assistant 27.6 KB and Library 35.5 KB —
93 KB of the 479 KB of the app's own assemblies (19 %) are no longer part of the first download; they are fetched on
the first visit of their routes. The e2e journeys open `/history`, `/assistant` and `/library` from a cold start, so
every lazy path is exercised.
