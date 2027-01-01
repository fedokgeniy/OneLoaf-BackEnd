using OneLoaf.Web.Shared.Ui.Icons;

namespace OneLoaf.Web.Account;

/// <summary>Feature points of the pitch panel on the account pages that have no own message (links from letters).</summary>
public static class AccountPoints
{
    /// <summary>The points of the sign-in page.</summary>
    public static IReadOnlyList<(IconName Icon, string Text)> Items =>
    [
        (IconName.Batches, L.T("Plan batches with planned and actual stage times")),
        (IconName.Calculator, L.T("Know the full cost: flour, energy, packaging, loss")),
        (IconName.Bell, L.T("Never miss a starter feeding")),
        (IconName.Assistant, L.T("Ask the AI assistant — numbers come from the calculator")),
    ];
}
