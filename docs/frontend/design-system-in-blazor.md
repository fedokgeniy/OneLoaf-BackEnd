# The design system in Blazor

Source of truth: `docs/frontend/design-system/` — `tokens.json` (all values), `tokens.css` (the same values as custom
properties, light + dark), `components.css` (all `ol-*` classes), `icons/*.svg`, `logos/*.svg`, guideline pages
(`README.md`, `layout-and-devices.md`, `accessibility-and-settings.md`, `requirements-compliance.md`) and one page per
component (`components/*.md`). The mockups (`mockups/*.html`) show the screens built from these classes. The boards use
some inline layout for the static drawing; in the app that layout is `.razor.css` with tokens.

## 1. CSS architecture (three layers)

| Layer | File | Rule |
|---|---|---|
| 1 Tokens | `wwwroot/css/tokens.css` (copy of `design-system/tokens.css`) | only custom properties; themes via `[data-theme="dark"]`; never edited in `wwwroot` — a token changes in `design-system/tokens.json` and `tokens.css` together and is copied by the sync script |
| 2 Components | `wwwroot/css/components.css` (copy of `design-system/components.css`) | the `ol-*` classes; shared by all features; a change is made in `docs/frontend/design-system/` and copied by the sync script |
| 3 App + isolation | `wwwroot/css/app.css` (shell, page grid helpers, transitions), `wwwroot/css/editor.css` (form pages) + `*.razor.css` per component | tokens only, `em` breakpoints, no hex, no px font sizes; `::deep` only to style child `Ol*` components on purpose |

`index.html` loads `css/tokens.css`, `css/components.css`, `css/app.css`, `css/editor.css`, then
`OneLoaf.Web.styles.css` (the bundled CSS isolation output). Fonts: `components.css` imports Google Fonts (Cormorant
Garamond, DM Sans); `index.html` has `<link rel="preconnect">` for both font hosts. `scripts/sync-design-system.ps1`
copies `tokens.css`, `components.css`, the icons and the logos from `docs/frontend/design-system/` into `wwwroot` and
generates the `IconName` enum from the icon files, so there is one source; CI runs it with `-Check`.

## 2. Component kit (`OneLoaf.Web.Shared/Ui`)

Each component wraps the classes of one design-system component page, owns its ARIA and exposes parameters for the
states shown on the `Components-States` board. Feature components that follow a design-system page are listed with
their feature.

| Razor component | DS page / classes | Key parameters | States and behaviour |
|---|---|---|---|
| `OlButton` | Button · `.ol-btn` `--primary/--secondary/--ghost/--danger`, `--lg`, `--block`, `.is-loading` | `Variant`, `Size`, `Block`, `Loading`, `Disabled`, `Type`, `OnClick`, `Icon`, `ChildContent` | default, hover, focus, pressed, disabled, loading (`aria-busy`, label kept for screen readers) |
| `OlIconButton` | `.ol-icon-btn` | `Icon`, `Label` (required → `aria-label`), `Danger` | as button; 44px target |
| `OlLink` | `.ol-link` | `Href`, `ChildContent` | 44px hit area |
| `OlIcon` | `.ol-icon` + `icons/*.svg` | `Name` (enum `IconName`), `Size` | decorative by default (`aria-hidden`) |
| `OlTextField` | TextField · `.ol-field` `.ol-input` `.ol-field__suffix` `__help` `__error` | `Label`, `Value`/`ValueChanged` (InputBase<T>), `Suffix`, `Help`, `Placeholder`, `InputMode` | default, hover, focus, error (`aria-invalid`, `aria-describedby` → error id), disabled |
| `OlNumberField` | same, `.ol-num` | `Label`, `HideLabel`, `Suffix`, `Help`, `Placeholder`; int or decimal, nullable or not | as above |
| `OlNumberStepper` | `.ol-field` + `.ol-num` with − / + buttons | `Label`, `Value`/`ValueChanged`, `Min`, `Max`, `Step`, `DecreaseLabel`, `IncreaseLabel`, `Help` | the loaves field of the recipe page; both buttons are labelled |
| `OlSelect`, `OlTextArea` | `.ol-select`, `.ol-textarea` | InputBase<T> | as above |
| `OlFieldMessage` | `.ol-field__error` | `Model`, `Field`, `Id` | validation messages of a field for controls that are not form inputs |
| `OlCheckbox`, `OlSwitch` | SelectionControls · `.ol-check` `.ol-switch` | label as content, value | checked, unchecked, disabled, focus; the switch has `role="switch"` |
| `OlRating` | radio group of stars in a fieldset | `Label`, value 1–5 or none | arrow keys move between the options; every star has a text label |
| `OlSegmented` | SegmentedControl · `.ol-segmented` `--fill` | `Options`, `Value`, `Fill`, `Label` | selected (`aria-pressed`), hover, focus |
| `OlTabs` | Tabs · `.ol-tabs` `.ol-tab` | `Label`, `Tabs`, `ActiveId`/`ActiveIdChanged` | tab list with roving tabindex, Left/Right/Home/End move and select; the page renders the panels |
| `OlChip` | Chip · `.ol-chip` | `Pressed`/`PressedChanged`, `Disabled` | a toggle button (`aria-pressed`); selected, default, hover, disabled; wraps on narrow screens |
| status badges (markup in the pages) | StatusBadge · `.ol-badge--…` | — | the status as a word, never colour alone |
| `OlAlert` | Alert · `.ol-alert--info/success/warning/danger` | `Kind`, `Title`, `ChildContent`, `CorrelationId`, `Action` | `role="alert"` for danger, `status` otherwise; the icon repeats the meaning |
| `OlToast` (+ `OlToastHost` in `Shared/State/Notifications`) | `.ol-toast` | `OlToast`: `Message`, `IsError`, `CorrelationId`, `ActionText`, `ActionHref`, `OnDismiss`; `OlToastHost` connects it to the `Notifications` slice (outside `Ui`, which stays free of `IState<>`) | live region; errors carry the correlation id and `role="alert"` |
| `RecipeCard` (Recipes), library cards | RecipeCard · `.ol-card` `__media` `__body` `__title` `__meta`, `--interactive` | view model of the card | media 3:2 with `object-fit: cover`; the whole card is one link |
| `OlStatTile` | StatTile · `.ol-stat` | `Label`, `Value`, `Hint`, `Loading`, `Error` | a skeleton line while loading, a dash with the reason on an error |
| tables (markup in the pages) | cost and stock tables · `.ol-table-wrap` `.ol-table` | — | header `scope`, caption; stacked rows on compact |
| `OlPopover` | Popover and menu · `.ol-popover` `__panel` `--menu` | `Trigger`, `ChildContent`, `Label`, `ButtonClass`, `Menu`, `Above`, `Disabled` | a button that opens a small panel beside itself (`aria-expanded`): a menu of rare actions (`role="menu"`, closes after a choice), a hint or a slider; closes on Esc and on a click outside |
| `CurrentStageCard` (Production) | StageItem · `.now-card` `--running/--planned/--over` | stage view model, `Recipe` and `RecipeNo` (the numbered disc of the recipe before the name in a batch with several recipes), `Now` (current time from the page), `OnStart`, `OnComplete`, `OnSkip`, `OnAdjust` (stage + minutes), `OnReset` | the stage to work on now: a running stage shows a countdown (`role="timer"`) with the latest end beside it and a readiness bar (`.now-card__bar`: the window between the earliest and the latest end the API sent, a mark for the current time, the same in words for screen readers), then *Ready* and *Add time*; when the time is over the card turns to the danger colour with an alert icon and the words *Time is over*; a stage that has not started shows its planned time, a note when to heat the oven, and *Start*, *Adjust* and *Skip* behind the ⋯ menu; the oven or mixer with its load and the temperature are chips with icons; instructions longer than four lines fold behind *Show more*; the planned and actual times and the added minutes are in the help popover; the time slider opens in a popover; `Photos`, `SelectedMediaId` and `OnOpenMedia` add a row of previews of the photos and videos of the stage (`.now-card__media`) under the instructions, each a button that names what it shows |
| `BatchPlan` (Production) | `.plan` `.plan-row` `.lane` | `Items`, `ByTime`, `FoldFinished`, `CurrentIds`, `Switch`, `Tabs` | the plan of a batch as dense rows (start, stage, equipment, duration) that unfold into the planned and actual times and the instructions; a lane per recipe beside the rows with a dot on every stage of the recipe that shows its status by shape and colour (hollow planned, tinted running, filled done, joined by a line of the same colour; the status word stays for screen readers, and `StageLegend` names the dots); the rows of the stages to work on now are filled across the lanes (warning tint for a running stage, primary tint for the one to start); finished stages of a batch in progress fold into one row |
| `OlMediaPicker` | `.ol-media-picker` | `Busy`, `OnSelected` (file + caption) | a caption field and a file button for a photo (JPEG, PNG, WebP up to 5 MB) or a video (MP4, WebM up to 50 MB); the size is checked before anything is sent, an error is announced under the row |
| `StageMediaViewer` (Production) | `.media` | `Stage`, `Recipe`, `Selected`, `Photos`, `VideoSrc`, `Failed`, `OnRetry`, `Tabs`, `RecipeHref`, `Busy`, `OnUpload`, `OnSelect` | the photos and videos of a stage beside the current stage cards: a 16:9 box with the photo or the video player (native controls and full screen), the caption, and all the materials of the stage as previews with their captions, the open one outlined; a skeleton until the photo or the link of the video arrives, and an alert with *Try again* when it does not (`Failed`); under them `OlMediaPicker` adds a photo or a video to the stage while the batch runs; without media, an empty state that offers the picker, or the recipe editor (`RecipeHref`) when the stage has no recipe stage |
| `StageMediaEditor` (Recipes) | `.stage-media` | `StageName`, `Items`, `Pending`, `Photos`, `Busy`, `OnUpload` (file + caption), `OnRemove`, `OnRemovePending` | photos and videos of one stage in the recipe editor, shown under the stage whether its details are open or not: the attached files with a remove button each, `OlMediaPicker` to add another; a file chosen for a stage that is not stored yet (a new recipe, a new stage) waits in the list and is uploaded when the recipe is saved |
| `OlCardPhoto` | Card · `.ol-card__media` | `Src`, `Loading` | photo of a card (3:2), a quiet placeholder while it loads (`Loading`), and nothing for a card without a photo |
| `OlDialog` | Dialog · `.ol-dialog` `.ol-scrim` `__handle` | `Open`, `Title`, `OnClose`, `Foot` | bottom sheet on compact, centred on medium+; focus trap, Esc, return focus |
| `OlConfirmDialog` | Dialog · on top of `OlDialog` | `Open`, `Title`, `ConfirmText`, `Busy`, `OnConfirm`, `OnClose` | confirmation of a destructive action: what is removed, *Keep it* and the danger button |
| `OlEmptyState` | EmptyState · `.ol-empty` | `Title`, `Text`, `Action` | |
| `OlSkeleton` | Skeleton · `.ol-skeleton` | `Variant` (text, card, row, stat), `Count` | `aria-hidden`, parent has `aria-busy="true"` |
| `OlTopBar`, `ShellTitle` | TopBar · `.ol-topbar` | `Title`, `Leading`, `Actions`; a page sets the title and the actions of the bar with `ShellTitle` | |
| `OlPhotoPicker` | `.ol-photo-thumb` | `Src`, `Alt`, `AddLabel`, `Loading`, `Busy`, `OnSelected`, `OnRemove` | one photo of an ingredient or a recipe: the image or a placeholder with the actions to add, replace and remove |
| `MarkdownText` | — | `Text` | an assistant reply written in Markdown, built as elements from the parsed text (ADR-F11) |
| `AppShell`, `NavItem` (Layout) | Navigation · `.ol-nav--bottom/--rail/--sidebar` | items from `NavDestinations` | `aria-current="page"` on the current item; icon-only items keep their text for screen readers and get a tooltip |
| `AssistantPage`, `ConversationList`, `PlanCard` (Assistant feature) | AssistantChat · `.ol-chat` and the message, composer and plan styles of the feature | | the thread starts at the top and grows down (`role="log"`, polite live region); three dots while the answer comes; the composer stays above the keyboard |
| Display block of `SettingsPage` (Host) | DisplaySettings | | theme, scale, reduce motion, interface language; applied at once |

Icons: `OlIcon` renders the SVG of an `IconName` inline, so it inherits `currentColor`; the enum and the SVG bodies are
generated from `icons/*.svg` by the sync script.

## 3. Themes, scale, motion

- `index.html` runs a tiny inline script **before** Blazor starts: reads `oneloaf.display` from `localStorage`
  (`{theme, scale, motion}`), sets `data-theme`, `data-scale`, `data-motion` on `<html>`; `theme = system` →
  `prefers-color-scheme`. No flash of the wrong theme.
- `Display` slice mirrors these values; `SetTheme` / `SetScale` / `SetReduceMotion` effects call `device.js` to update the
  attributes and `localStorage`. Scale steps: 90 / 100 / 125 / 150 (`html { font-size: calc(100% * var(--ol-user-scale)) }`).
- Transitions in `app.css` are wrapped in `@media (prefers-reduced-motion: no-preference)` and disabled when
  `[data-motion="reduce"]`.
- `<meta name="theme-color">` updated by `device.js` for light/dark.

## 4. Size classes and the shell

`device.js` registers `matchMedia` listeners for the size-class queries of `layout-and-devices.md` (`37.5em`, `64em`,
`90em`, `160em`, phone landscape `(orientation: landscape) and (max-height: 30em)`), `pointer: coarse`, `hover`,
`prefers-*`, `horizontal-viewport-segments: 2`, and `visualViewport` resize; it calls a `[JSInvokable]` method on a
`DotNetObjectReference<DeviceContext>` which dispatches `DeviceChanged`.

`AppShell` (Layout) chooses the navigation component from `Display.SizeClass`:

| SizeClass | Navigation | Main area |
|---|---|---|
| Watch | the bottom bar of Compact | single column |
| Compact | `OlTopBar` (page title) + bottom bar (4 items + More, which opens a sheet) | single column, bottom padding = bar height + safe area |
| Medium (and phone landscape) | rail with grouped items and the account menu | 2-column grids, list–detail stays stacked unless the page opts in |
| Expanded / Large | sidebar with grouped items and the account menu; collapses to icons (`Display.NavCollapsed`) | list–detail split (`.ol-split`) |
| Ultra | sidebar, as above | four panes on the recipe screen (`Calculator-Ultrawide`) |

CSS does all layout (`.ol-shell`, `.ol-split`, `.ol-cards`, `.ol-show-compact`, `.ol-show-medium`); C# only decides which
navigation component is rendered and whether a dialog is a sheet.

## 5. Keyboard and viewport

- `<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover, interactive-widget=resizes-content">`
- Full-height screens use `min-height: 100dvh`; the composer and sticky submit bars use
  `padding-bottom: max(var(--space-3), env(safe-area-inset-bottom))`.
- Fallback for browsers without `interactive-widget`: `device.js` sets `--ol-keyboard-inset` from
  `window.innerHeight - visualViewport.height`; the composer adds it to its bottom offset.
- When the composer gets focus the thread scrolls so the last message stays visible (`scrollIntoView({block: "end"})`).
- Chat thread order: oldest at the top; the thread starts at the top of the panel and grows downwards (short threads
  are not anchored to the bottom).

## 6. Accessibility checklist per component / page

- Landmarks: `header`, `nav` (label "Main"), `main` (one per page, `id="main"` + skip link), `aside` for side panels.
- Page title: `<PageTitle>` = "Recipe name · OneLoaf"; focus moves to the `h1` after navigation (`FocusOnNavigate`).
- Forms: label for every field, `aria-describedby` for help and errors, error summary with links to fields on submit.
- Live regions: toasts (`polite`), assistant replies (`polite`), stage timers (no live updates more often than once a
  minute), validation summary (`assertive` only on submit).
- Dialogs: `role="dialog"`, `aria-modal`, labelled by the title, focus trap, Esc closes, focus returns to the opener.
- Lists of actions on cards: one primary per card; destructive actions need confirmation.
- Contrast: only token pairs from the design system (checked); `--primary` text is not used on `--surface-sunken`.
- Keyboard: every action reachable; tabs and segmented controls with arrow keys; no drag-only interaction (rows of
  ingredients and stages can be dragged, and the menu of each row has Move up / Move down).

## 7. PWA

- `manifest.webmanifest`: name OneLoaf, `display: standalone`, theme colours light/dark, icons 192/512 + maskable
  (from `logos/heart-terra.svg`).
- `service-worker.published.js`: the template's asset cache + a cache of `GET /core/api/v1/recipes…` and
  `/reference…` responses, network-first with the cached copy as fallback, cleared on sign out; nothing else of the
  APIs and no non-GET request is cached.
- Offline: the `Connectivity` slice follows `navigator.onLine`; the shell shows the banner of `Recipes-Phone-offline`
  above the content. Writes are not disabled: a write made offline fails with the usual network error.
- Web Push: Settings → Reminders asks permission only on the user's click, subscribes with the VAPID key from
  `GET /notify/api/v1/push/vapid-public-key`, posts the subscription; the service worker shows the notification and
  focuses / opens `/batches/{id}` or `/starters` from its data.
