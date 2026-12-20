# Frontend decisions (ADR-F)

Each record has the same parts: context, decision, consequences. The numbers are stable: the code cites them in
comments.

## ADR-F01 Blazor WebAssembly standalone SPA

**Context.** The approved topic fixes Blazor; the general frontend requirements ask for an SPA.
**Decision.** Standalone WebAssembly with the PWA template, no server render modes. The comparison of the options is in
[tech-stack.md](tech-stack.md) §1.
**Consequences.** Static hosting; a larger first load, reduced by trimming, compression, lazy assemblies and the
service-worker cache; no prerendering.

## ADR-F02 Fluxor for global state, component state for local

**Context.** Several screens react to the same change (a batch created by the assistant appears on Home and in the
calendar).
**Decision.** Fluxor slices per feature and application slices in Shared; `Loadable<T>` for every asynchronous value.
The options are compared in [tech-stack.md](tech-stack.md) §2, the slices are listed in
[architecture.md](architecture.md) §4.
**Consequences.** Predictable data flow, reducers and effects are tested without rendering; some boilerplate per action.

## ADR-F03 Feature modules as Razor class libraries, feature-sliced dependencies

**Context.** One developer, five functional areas; a page of one area must not depend on the internals of another.
**Decision.** `Host → Features.* → Shared`, no feature-to-feature references, enforced by an ArchUnitNET test.
**Consequences.** A feature can be loaded lazily; features communicate only through routes and actions in Shared.

## ADR-F04 Lazy loading of History, Assistant and Library

**Context.** History, the assistant and the library are not opened in every session; recipes and batches are.
**Decision.** `BlazorWebAssemblyLazyLoad` and `LazyAssemblyLoader` in `Router.OnNavigateAsync`; Recipes and Production
load eagerly. A lazy feature adds its Fluxor features, reducers and effects to the running store when its assembly is
loaded, and its `IFeatureModule` supplies the services of its effects.
**Consequences.** A smaller first download; the first visit of a lazy route shows a skeleton while the assembly loads.

## ADR-F05 Own design-system component kit, no third-party UI library

**Context.** The design system and the mockups exist and are checked against WCAG 2.1 AA.
**Decision.** `Ol*` components over `components.css`. The options are compared in [tech-stack.md](tech-stack.md) §3,
the components are listed in [design-system-in-blazor.md](design-system-in-blazor.md) §2.
**Consequences.** The screens match the mockups and the checked contrast; the accessibility of every component is the
project's own responsibility.

## ADR-F06 Hand-written contract records + contract tests on recorded examples

**Context.** The API is described by OpenAPI 3.1 documents; generators handle 3.1 nullability unevenly.
**Decision.** C# records in `Shared/Contracts`, `System.Text.Json` source generation, and a test that deserializes the
recorded 2xx examples of the operations the client reads with unmapped members disallowed.
**Consequences.** The types are readable and trimming-safe; drift is caught by CI when the backend regenerates the
examples.

## ADR-F07 Token storage: access token in memory + sessionStorage, refresh token in an HttpOnly cookie

**Context.** The API issues 60-minute access tokens and a rotating refresh token that it sets as an `HttpOnly`,
`SameSite=Strict` cookie.
**Decision.** The access token is kept in memory and `sessionStorage` (it survives a reload), never in `localStorage`.
The client never sees the refresh token: `SessionRefresher` calls `POST auth/refresh` with the browser's cookies at
start-up when the tab has no access token, one minute before the access token ends (`SessionMonitor`) and once after a
401; only the three auth calls are sent with credentials. When the exchange fails the session ends: toast, sign-in page
with `returnUrl`.
**Consequences.** A baker stays signed in across tabs and browser restarts for as long as the refresh token lives; a
script injected into the page can use the access token of the open tab but cannot take the sign-in with it.

## ADR-F08 Same-origin production hosting

**Context.** The three APIs are already served by Caddy under `/core`, `/assistant` and `/notify`.
**Decision.** The web container is served by the same Caddy at `/` ([tech-stack.md](tech-stack.md) §6). Development
uses CORS for `http://localhost:5090` only.
**Consequences.** No CORS in production; one TLS certificate.

## ADR-F09 E2E tests with recorded API examples as route mocks

**Context.** End-to-end tests against the real services need a database, a message broker and the Claude API.
**Decision.** Playwright intercepts `**/api/v1/**` and answers from the recorded examples in `docs/api/examples`.
**Consequences.** Fast, deterministic CI without Claude or a database; the wiring of the client to the running services
is not covered by these tests.

## ADR-F10 No charts

**Context.** The figures the client shows (history statistics, the cost of a recipe, the progress of a batch) are few
and come ready from the API.
**Decision.** No chart library and no chart component: the figures are tables and stat tiles, the progress of a batch
is a row of stage segments drawn with CSS from tokens.
**Consequences.** No extra download; every figure is readable as text by assistive technology.

## ADR-F11 Assistant replies: an own Markdown subset rendered as elements

**Context.** The assistant answers in Markdown (lists, bold, headings). Shown as plain text the markers are noise; inserting
converted HTML would execute whatever the model writes.
**Decision.** `MarkdownParser` reads the subset the assistant uses (paragraphs, headings, bulleted and numbered lists,
fenced code, bold, italic, inline code, http/https links) into a tree of text pieces, and `MarkdownText` builds elements
from it with the render tree. No `MarkupString`, no HTML passes through; unknown syntax stays text. Both live in
`OneLoaf.Web.Shared`, so the chat and the bake analysis on `/history/{id}` render replies the same way.
**Consequences.** No new dependency and no download size; tables and nested lists are not rendered (they stay readable
text). A library such as Markdig was rejected because it produces HTML that must then be sanitised.

## ADR-F12 Stock figures and offers come from the API

**Context.** The stock of an ingredient, what a batch takes and what the stock is enough for are business numbers.
**Decision.** The client shows `stock`, `isLowStock` and the batch `stock` check (`shortages`, `maxLoaves`, `maxScale`) as
returned and sends only the baker's choice: the loaves or the `ingredientScale` offered by the API, and
`ingredientsUsed` when a batch is cancelled or deleted. After every purchase, correction or batch the list and the
ledger are loaded again instead of being updated in the client.
**Consequences.** Same rule as for cost and timeline (rule 1); one more request after each command.

## ADR-F13 Interface languages: English text as the key, one JSON folder per language

**Context.** The interface is offered in English and Russian. Texts live in components, in form models (DataAnnotations
messages), in Fluxor effects and in static formatters, three of the feature assemblies are loaded lazily, and the
component tests assert the English texts.
**Decision.** The static facade `L` (`OneLoaf.Web.Shared/Localization`) returns a text in the language of the user:
`L.T("Save changes")`, `L.T("Rated {0}/5", rating)`, `L.N(count, "{0} loaf", "{0} loaves")` for counted texts with the
plural rule of the language, `L.C(text, context)` for a word with two meanings, `L.Unit(code)` for unit codes of the
API and `L.Dates` for month and day names. The English text is the key, so English needs no file and a text without a
translation is shown in English. A language is a folder of flat JSON files embedded in the shared assembly
(`Localization/Languages/ru/*.json`, one file per feature). `LanguageService` picks the language before the first
render — the choice stored in `localStorage`, else the browser language, else English — and a change of language
reloads the page, so no component subscribes to it. DataAnnotations messages stay constants and are translated where
they enter the validation store (`ObjectGraphValidation`). English names of reference data from the API (stage types,
ingredient categories, flour types, units) are translated the same way; user data and the `detail` of a server error
are shown as received.
**Alternatives.** `IStringLocalizer` with `.resx` files and satellite assemblies: the standard of ASP.NET Core, but it
needs dependency injection in static formatters, form models and reducers, satellite assemblies of lazily loaded
features are not loaded with them, and the amount of ICU data loaded depends on the browser language. Identifier keys
(`History.Empty.Title`): every text is then read in two places and every component test changes.
**Consequences.** One mechanism for markup, code and validation; adding a language is a new folder and one line in
`Language.All`. A unit test reads the sources and fails when a text of the code has no Russian translation, when a
translation loses a placeholder or when a counted text has not three forms. The wording of an English text and its key
change together. Texts of all languages are downloaded with the shared assembly (tens of kilobytes).

## Libraries deliberately not used

The libraries in use are listed in [tech-stack.md](tech-stack.md) §5. Not used: any UI component library (MudBlazor,
Radzen, Syncfusion, Telerik, Blazorise, FluentUI), jQuery or any JS framework, Newtonsoft.Json, Blazored.LocalStorage
(a small JS interop is used instead), AutoMapper, chart libraries, analytics and trackers, CDN-loaded scripts other than
Google Fonts.

All package versions are managed centrally in `Directory.Packages.props`; lock files are committed
(`RestorePackagesWithLockFile`).
