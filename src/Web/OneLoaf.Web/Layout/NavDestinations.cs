using OneLoaf.Web.Shared.Ui.Icons;

namespace OneLoaf.Web.Layout;

/// <summary>A destination of the main navigation.</summary>
/// <param name="Href">Base-relative route (empty string is Home).</param>
/// <param name="Text">Label.</param>
/// <param name="Icon">Icon.</param>
public sealed record NavDestination(string Href, string Text, IconName Icon);

/// <summary>Destinations per navigation pattern (screens-and-routes.md § Navigation).</summary>
public static class NavDestinations
{
    /// <summary>Home.</summary>
    public static readonly NavDestination Home = new(string.Empty, L.T("Home"), IconName.Home);

    /// <summary>Recipes.</summary>
    public static readonly NavDestination Recipes = new("recipes", L.T("Recipes"), IconName.Recipes);

    /// <summary>Batches (calendar).</summary>
    public static readonly NavDestination Batches = new("batches", L.T("Batches"), IconName.Batches);

    /// <summary>Starters.</summary>
    public static readonly NavDestination Starters = new("starters", L.T("Starters"), IconName.Starter);

    /// <summary>Assistant.</summary>
    public static readonly NavDestination Assistant = new("assistant", L.T("Assistant"), IconName.Sparkle);

    /// <summary>Library.</summary>
    public static readonly NavDestination Library = new("library", L.T("Library"), IconName.Books);

    /// <summary>History.</summary>
    public static readonly NavDestination History = new("history", L.T("History"), IconName.History);

    /// <summary>Ingredients.</summary>
    public static readonly NavDestination Ingredients = new("ingredients", L.T("Ingredients"), IconName.Wheat);

    /// <summary>Kitchen settings: oven, mixer, tariffs and the other figures the calculator uses.</summary>
    public static readonly NavDestination Kitchen = new("settings/kitchen", L.T("My kitchen"), IconName.Kitchen);

    /// <summary>Settings.</summary>
    public static readonly NavDestination Settings = new("settings", L.T("Settings"), IconName.Settings);

    /// <summary>Administration panel, shown to administrators only.</summary>
    public static readonly NavDestination Admin = new("admin", L.T("Admin panel"), IconName.User);

    /// <summary>Phone bottom bar: four items, followed by the More button.</summary>
    public static IReadOnlyList<NavDestination> BottomBar { get; } = [Home, Batches, Recipes, Assistant];

    /// <summary>Phone More sheet: what does not fit in the bottom bar.</summary>
    public static IReadOnlyList<NavDestination> More { get; } = [Starters, Ingredients, Library, History, Kitchen, Settings];

    /// <summary>Tablet rail and desktop sidebar: the groups, separated by dividers.</summary>
    public static IReadOnlyList<IReadOnlyList<NavDestination>> Groups { get; } =
        [[Home, Batches, Starters], [Recipes, Ingredients, Library], [Assistant, History]];

    /// <summary>Names the tour highlights each group of <see cref="Groups"/> by.</summary>
    public static IReadOnlyList<string> GroupTours { get; } = ["nav-today", "nav-bake", "nav-help"];
}
