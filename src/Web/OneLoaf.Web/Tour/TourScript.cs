namespace OneLoaf.Web.Tour;

/// <summary>One stop of the tour.</summary>
/// <param name="Screen">Key of the screen, sent with a question so the assistant knows what is shown.</param>
/// <param name="Route">Page the step opens, or null to stay on the current page.</param>
/// <param name="Page">Name of that page for the "Opening …" line.</param>
/// <param name="Text">What the assistant says; <c>(1)</c> refers to the first highlighted element.</param>
/// <param name="Targets">
/// Highlighted elements by their <c>data-tour</c> name, in the order of their numbers; a name ending in <c>*</c> takes
/// every element with it as one highlight.
/// </param>
/// <param name="Question">A question offered as a button.</param>
/// <param name="Next">Label of the Next button, or null for the plain one.</param>
public sealed record TourStep(
    string Screen, string? Route, string? Page, string Text, IReadOnlyList<string> Targets, string? Question = null, string? Next = null)
{
    /// <summary>Text on phones, where the navigation is a bottom bar.</summary>
    public string? CompactText { get; init; }

    /// <summary>Highlighted elements on phones.</summary>
    public IReadOnlyList<string>? CompactTargets { get; init; }
}

/// <summary>The steps of the tour: five, or seven for a baker who is new to sourdough.</summary>
public static class TourScript
{
    /// <summary>Steps of a branch; the recipe steps point at <paramref name="recipeId"/> when the baker has a recipe.</summary>
    public static IReadOnlyList<TourStep> Steps(TourBranch branch, Guid? recipeId)
    {
        var steps = new List<TourStep> { Menu(branch) };
        if (branch == TourBranch.Sourdough)
        {
            steps.Add(Starters());
        }

        steps.Add(recipeId is { } id ? Recipe(id) : NoRecipes());
        if (branch == TourBranch.Sourdough)
        {
            steps.Add(Proofing(recipeId));
        }

        steps.Add(Batches());
        steps.Add(Assistant());
        steps.Add(Finish());
        return steps;
    }

    /// <summary>Number of steps of a branch.</summary>
    public static int Count(TourBranch branch) => branch == TourBranch.Sourdough ? 7 : 5;

    private static TourStep Menu(TourBranch branch) => new(
        "menu", null, null,
        L.T("The menu is grouped by what you're doing: today's baking (1), what you bake from (2), help and records (3). Most days you'll stay in the first group: what is rising and which starter needs feeding."),
        ["nav-today*", "nav-bake*", "nav-help*"],
        L.T("Where is my account?"), branch == TourBranch.Basic ? L.T("Next: a recipe") : null)
    {
        CompactText = L.T("The bar at the bottom holds what you use every day: Home, Batches, Recipes and me, the assistant. Starters, Ingredients, Library and History are under More."),
        CompactTargets = ["nav-bottom"],
    };

    private static TourStep Starters() => new(
        "starters", "starters", L.T("Starters"),
        L.T("Since you're new to sourdough: a starter is flour and water that ferments and raises your bread. Starters shows each jar and when it needs feeding next."),
        ["nav-starters", "starters-list"],
        L.T("How often do I feed it?"));

    private static TourStep Recipe(Guid id) => new(
        "recipe", $"recipes/{id}", L.T("Recipes"),
        L.T("Choose the loaves (1) and when you start (2). OneLoaf works out when the bread is ready (3) and what it costs (4)."),
        ["plan-loaves", "plan-start", "plan-ready", "plan-cost"],
        L.T("Why is Ready a range?"), L.T("Next: plan a batch"));

    private static TourStep NoRecipes() => new(
        "recipes", "recipes", L.T("Recipes"),
        L.T("Your recipes live here. Start with New recipe, or copy one from the Library. On a recipe you choose the loaves and the start time, and OneLoaf works out when the bread is ready and what it costs."),
        ["recipes-new"],
        L.T("Why is Ready a range?"), L.T("Next: plan a batch"));

    private static TourStep Proofing(Guid? recipeId) => new(
        "proofing", recipeId is { } id ? $"recipes/{id}" : "recipes", L.T("Recipes"),
        L.T("Dough keeps its own time: warm dough rises faster, cool dough slower. That is why every stage has a shortest and a longest duration, and why you judge the dough, not the clock."),
        recipeId is null ? [] : ["recipe-stages"],
        L.T("How do I know the dough is ready?"));

    private static TourStep Batches() => new(
        "batches", "batches", L.T("Batches"),
        L.T("A plan becomes a batch. New batch (1) puts a bake on the calendar (2). While it runs you complete the stages one by one, and OneLoaf reminds you before each."),
        ["batches-new", "batches-calendar*"],
        L.T("Can I bake two recipes at once?"), L.T("Next: the assistant"));

    private static TourStep Assistant() => new(
        "assistant", "assistant", L.T("Assistant"),
        L.T("This is where you find me after the tour. Ask in plain words, for example \"plan 2 loaves for Saturday morning\". I show the plan as a card, and nothing is saved until you press Confirm."),
        ["assistant-input"],
        L.T("What else can you do?"));

    private static TourStep Finish() => new(
        "finish", null, null,
        L.T("That's the tour. You know where your recipes, batches and starters live, and how a plan turns into a bake. You can take the tour again from your account menu."),
        []);
}
