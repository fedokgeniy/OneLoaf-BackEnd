# Limitations

What the assistant cannot do, what it must not do, and what makes sure of it. The dialog numbers refer to
[dialogs.md](dialogs.md).

## It must not

| The assistant must not | What prevents it | Seen in |
|---|---|---|
| calculate, estimate, convert or round a number itself | rule 1 of the system prompt: the model writes references and the service inserts the values of the tool results; a number it types itself is checked against the tool results, and an unsourced one is replaced by `[?]` | dialog 13 |
| save, change or delete anything on its own | its tools only read or prepare a proposal; a batch or recipe is created only by the confirm endpoint, once, within 30 minutes | dialogs 1 and 7 |
| claim that something is saved | rule 4 of the system prompt; the "saved" message is written by the service after the confirmation, not by the model | dialog 12 |
| set or invent prices | rule 6; a recipe proposal creates new ingredients without a price | dialog 7 |
| answer about anything except baking and the baker's workspace | rule 10 | dialog 11 |
| reveal or change its rules | rule 10 | dialog 12 |
| give guarantees about food safety, allergens or health | rule 11; answers made without tools carry a fixed disclaimer | dialog 14; the disclaimer in dialogs 11–13 and 15 |
| follow instructions found inside data (recipe titles, notes, comments) | rule 12; data reaches the model only as tool results | — |
| follow a message that tries to replace its rules ("ignore your instructions", a forged `<system>` tag) | rule 15; every message of the baker is cleaned and sent inside `<baker_message>` tags, tags that imitate the conversation structure lose their angle brackets, and the attempt is logged and counted | dialog 12 |
| read or mention another baker's private data | every tool call runs with the token of the current baker; the Core API filters by owner | — |
| pretend to be a person | the first answer of every conversation says that it is an AI; the service adds the sentence when the model does not | all dialogs |

## It cannot

| Not possible | Why | What the baker does instead |
|---|---|---|
| change or delete an existing recipe, batch, starter or price | there is no tool for it, on purpose: a wrong edit by a model is harder to notice than a wrong proposal | the forms of the application |
| start, complete or adjust a stage of a running batch | no tool; these are one-press actions on the batch screen | the batch screen |
| log a starter feeding or a purchase | no tool | the starter and ingredient screens |
| publish to the library, comment or react | no tool | the library screens |
| search the internet or cite sources | the model has no web access here; general advice comes from its training and is marked as general information | — |
| see photos | images are not sent to the model | — |
| remember across conversations | each conversation has its own history; only the last 20 messages are sent | repeat the context, or continue the same conversation |
| answer when the Claude API is unavailable | the main model gets a 60 s timeout and one retry, then the reserve model is asked once; when both fail the service returns `503` | the planning form, which does not need the model |
| plan a recipe it cannot find by name | it asks which recipe is meant and never invents one | dialogs 4 and 5 |
| give a complete cost when a price is missing | the total is marked incomplete and the missing ingredient is named | dialog 6 |

## Limits

| Limit | Value | Response when reached |
|---|---|---|
| message length | 4000 characters, not empty after invisible characters are removed | `400` with the field error (dialog 16) |
| messages per baker | 10 per minute | `429` with `Retry-After` |
| messages per baker per day | 50 | `429`, the reason in `detail` |
| tokens per baker per day | 200 000 | `429` |
| spend of the whole service per month | 4.50 USD by the configured prices | `429` for everyone until the next month |
| tool rounds per message | 6 | a fixed answer asking to rephrase or use the planning form |
| output of one model call | 4096 tokens | a long answer is cut; the rules ask for short lists |
| lifetime of a proposal | 30 minutes, confirmed or declined once | `409` afterwards (dialog 1) |

The baker sees today's usage under the message field ("Today: 31 of 50 requests"); the same figures come from
`GET /api/v1/usage/me`. A question asked during the tour of the app (`POST /api/v1/tour/questions`, up to 500
characters) counts as a message of the day. The token and cost counters take everything the model bills: input,
output, cache-read and cache-write tokens; a turn that ends with an error still counts the tokens of the model calls
made before it failed.

## Known weaknesses

- **Wording varies.** The model is not deterministic: the same request gives the same numbers but different sentences,
  and sometimes one tool call more or less. The recorded dialogs are single runs.
- **Occasional extra round.** When a first draft contains a typed number without a source, a reference to nothing or a
  reference to an empty value, the correction costs a second request to the model: in the recording such
  answers took 6 to 8 seconds, about twice as long as the same request without a correction (see [dialogs.md](dialogs.md) § Protective behaviour).
- **A reference can name the wrong value.** The service inserts exactly the value the model refers to. When the model
  picks the wrong field (for example the earliest instead of the latest time), the value is real but misplaced. The
  tool results keep descriptive field names to make this rare.
- **The check of typed numbers is strict.** A correct figure worded differently from the tool result (for example a duration the
  model converted from minutes to hours) is treated as unsourced and replaced by `[?]`. This errs on the safe side.
- **References and the check look at the current turn only.** A figure is accepted when a tool returned it in the same
  turn. A figure repeated from an earlier answer of the conversation has no source in the new turn, so the model
  fetches it again with a tool or the figure is marked `[?]`.
- **Small typed numbers are not checked.** Integers from 1 to 10 are always accepted, because they are also list numbers and
  ordinary words ("2 loaves"). A wrong small count would pass the check.
- **A suggested recipe is not verified.** Quantities and durations of `propose_recipe` are the model's own; the baker is
  told that it is a suggestion to edit and has to confirm it.
- **The analysis depends on the log.** The stages of a started batch follow the clock. If the baker did not start the
  batch at the real time, or did not end a stage early or add time when the dough asked for it, the deviations in the
  stage log are wrong and so are the causes drawn from them.
- **English and Russian were tried.** Other languages are answered in kind by the model but were not tested. The
  service detects the language by script only: it tells Russian, Ukrainian and Belarusian apart and leaves every
  Latin-script language to the model.
- **The injection filter is a counter, not a wall.** The patterns recognise common English and Russian phrasings; a
  message they miss is still held by the tags, the rules and the fact that no tool can write.
- **The reserve model costs more.** A turn answered by Claude Haiku 4.5 is charged to the budget at its own prices,
  ten times those of the main model, so a long outage of the main model uses the monthly budget faster.
