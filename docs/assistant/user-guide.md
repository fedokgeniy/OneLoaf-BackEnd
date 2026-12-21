# User guide

How a baker uses the assistant in the OneLoaf web application: <https://1loaf.duckdns.org>.

## Before the first question

1. Register (**Create an account**) and sign in.
2. Add at least one recipe (**Recipes → New recipe**) with its ingredients and stages. The assistant works with your own
   recipes; without them it can only suggest a new one.
3. For costs: give your ingredients prices (**Ingredients → Add record**) and fill in **My kitchen** (oven, electricity
   tariff, packaging). Without them a cost is shown as incomplete.
4. Set your time zone in **My kitchen**. "Tomorrow at 8" is understood in that zone.

## The chat

Open **Assistant** in the menu.

![The chat with a plan to confirm](img/chat-plan-card.jpg)

- The list on the left holds your conversations. **New chat** starts another one; **Delete conversation** in the ⋯ menu
  of the top bar deletes the open conversation with all its messages.
- Type in the field at the bottom and press the arrow or **Enter**; **Shift + Enter** starts a new line. On a touch
  device Enter starts a new line and the arrow sends.
- Under the field you see how many of today's 50 requests are used.
- The first answer of a conversation tells you that an AI is answering.
- You can write in English or in Russian; the answer comes in the same language.

## What to ask

| You want | Say something like | You get |
|---|---|---|
| to plan a bake | "Plan 2 loaves of Country sourdough for tomorrow, start at 08:00" | the timeline, the ready window, the cost and a card to confirm |
| to be ready at a time | "I need the Country rye ready on Saturday at 09:00. When do I start?" | the start window |
| the cost | "How much does one loaf of Country sourdough cost?" | the breakdown: ingredients, electricity, packaging, loss |
| to know what is missing | "Which prices are missing?" | the list of ingredients without a price and other gaps |
| the starter schedule | "When should I feed my starter?" | the next feeding and the expected peak |
| a price history | "How did the price of my bread flour change?" | the prices with the change in percent |
| a new recipe | "Add a simple beginner sourdough recipe for one loaf" | a complete recipe and a card to confirm |

Name the recipe as it is called in your list. If several recipes match, the assistant lists them and asks which one.

## Confirming a plan or a recipe

When the assistant prepares a batch or a recipe, a card appears under its answer.

- **Confirm plan** saves the batch (or the recipe). Only then does it appear in **Batches** (or **Recipes**), and a
  message in the chat says that it is saved.
- **Decline** discards the proposal. Nothing is saved.
- A card is valid for 30 minutes; the time is shown on it. After that, ask again.

Read the card before confirming. Its figures come from the same calculation as the planning form, but it is your batch.
A recipe the assistant suggested is its own idea from general baking practice: edit it after saving if you bake
differently, and add prices for its new ingredients.

## Analysing a bake

1. Finish a batch (**Complete batch**); it appears in **History**.
2. Open the bake, rate it and write what went wrong or right.
3. Press **Ask the assistant**. The analysis compares the planned and the actual times of the stages with your comment
   and lists probable causes with suggestions. It is stored with the bake; **Ask the assistant again** replaces it.

The analysis is as good as the log. Start the batch when you really begin; after that the stages follow the clock.
When a stage really ends earlier or needs longer, finish it early or add time on the batch screen.

## What it will not do

![A request outside the scope](img/chat-refusal.jpg)

- It answers only about baking and your OneLoaf data.
- It does not change or delete anything; use the forms for that.
- It gives no guarantees about allergens or food safety. Answers that do not come from your data are marked
  "General information, not based on your data".
- Every figure in an answer is inserted by OneLoaf from your data; the assistant only chooses which one to show. A
  `[?]` means the assistant wrote a figure that could not be traced to your data, and it was removed; a `—` stands for
  a value your data does not have yet.

The full list is in [limitations.md](limitations.md).

## When something goes wrong

| You see | Meaning | What to do |
|---|---|---|
| "Too many messages. Wait a minute and try again." | more than 10 messages in a minute | wait a minute |
| a message about the daily limit | 50 requests or the daily tokens are used | continue tomorrow, or use the forms |
| "The assistant is temporarily unavailable…" | the AI service did not answer in time | try again later; **Batches → New batch** does the same planning |
| "The proposal has expired or was already used." | the card is older than 30 minutes or was already confirmed | ask for the plan again |
| "I could not finish this request in a reasonable number of steps." | the request needed too many lookups | ask for one thing at a time |
