using Microsoft.Playwright;

namespace OneLoaf.Web.E2ETests;

/// <summary>Home, new batch, batch, calendar and starters on recorded API answers at phone and desktop width (US-20–31, US-43).</summary>
public sealed class ProductionScreensTests(WebAppFixture app) : IClassFixture<WebAppFixture>
{
    private static readonly string ScreenshotDir = Path.Combine(AppContext.BaseDirectory, "TestResults", "screenshots");

    [Theory]
    [InlineData(360, 640)]
    [InlineData(1440, 900)]
    public async Task ProductionScreens_RecordedData_Render(int width, int height)
    {
        Assert.SkipWhen(WebAppFixture.WebRoot is null, $"Set {WebAppFixture.WebRootVariable} to the published wwwroot.");
        await using var context = await app.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            // Route mocks do not see requests made by the service worker; the app works without it.
            ServiceWorkers = ServiceWorkerPolicy.Block,
            BaseURL = app.BaseAddress.ToString(),
            ViewportSize = new ViewportSize { Width = width, Height = height },
        });
        var page = await context.NewPageAsync();
        var (batchStatus, batch) = RecordedApi.Case("core-api", "GetBatch", "typical");
        var batchId = (string)batch!["id"]!;

        // Playwright tries the most recently registered route first: generic patterns before specific ones.
        await Route(page, "**/api/v1/auth/login", "core-api", "Login", "typical", login: true);
        await Route(page, "**/api/v1/batches?*", "core-api", "ListBatches", "calendar range");
        await Route(page, "**/api/v1/recipes?*", "core-api", "ListRecipes", "typical");
        await Route(page, "**/api/v1/starters?*", "core-api", "ListStarters", "typical");
        await Route(page, "**/api/v1/starters/*/feedings?*", "core-api", "ListFeedings", "typical");
        await Route(page, "**/api/v1/flours?*", "core-api", "ListFlours", "typical");
        await Route(page, "**/api/v1/bake-records?*", "core-api", "ListBakeRecords", "typical");
        await Route(page, "**/api/v1/reminders?*", "notification", "ListReminders", "upcoming");
        await Route(page, "**/api/v1/batches/preview", "core-api", "PreviewBatch", "typical");
        await Route(page, $"**/api/v1/batches/{batchId}/kneading-plan", "core-api", "GetKneadingPlan", "typical");
        await RecordedApi.RouteAsync(page, $"**/api/v1/batches/{batchId}", batchStatus, batch);

        await page.GotoAsync("/login");
        await page.GetByLabel("E-mail").FillAsync("docs.baker.f71fcafd8@example.com");
        await page.GetByLabel("Password").FillAsync("Rye-Bread-2026!");
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Next 24 hours" })).ToBeVisibleAsync();
        await Shot(page, "home", width);
        await Accessibility.AssertNoSeriousViolationsAsync(page, "home");

        await page.GotoAsync("/batches/new");
        await page.GetByLabel("Batch name").FillAsync("Saturday market");
        await page.GetByLabel("Batch name").PressAsync("Tab");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add recipe" }).ClickAsync();
        await page.Locator("dialog select").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Add", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Next: check the plan" }).ClickAsync();
        await Assertions.Expect(page.Locator(".preview__stats")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Show the plan" }).ClickAsync();
        await Assertions.Expect(page.Locator(".plan-row").First).ToBeVisibleAsync();
        await Shot(page, "new-batch", width);
        await Accessibility.AssertNoSeriousViolationsAsync(page, "new-batch");

        await page.GotoAsync($"/batches/{batchId}");
        await Assertions.Expect(page.Locator(".plan-row").First).ToBeVisibleAsync();
        await Shot(page, "batch", width);
        await Accessibility.AssertNoSeriousViolationsAsync(page, "batch");

        // The week of the recorded batch, so the test does not depend on when the examples were recorded.
        var plannedStart = DateTimeOffset.Parse((string)batch["plannedStartAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        var week = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{System.Globalization.ISOWeek.GetYear(plannedStart.UtcDateTime)}-W{System.Globalization.ISOWeek.GetWeekOfYear(plannedStart.UtcDateTime):00}");
        await page.GotoAsync($"/batches?week={week}");
        await Assertions.Expect(page.Locator(".calendar__batch").First).ToBeVisibleAsync();
        await Shot(page, "calendar", width);
        await Accessibility.AssertNoSeriousViolationsAsync(page, "calendar");

        await page.GotoAsync("/starters");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Log feeding" }).First).ToBeVisibleAsync();
        await Shot(page, "starters", width);
        await Accessibility.AssertNoSeriousViolationsAsync(page, "starters");
    }

    private static async Task Route(IPage page, string pattern, string service, string operation, string caseName, bool login = false)
    {
        var (status, body) = RecordedApi.Case(service, operation, caseName);
        await RecordedApi.RouteAsync(page, pattern, status, login ? RecordedApi.WithReadableToken(body!) : body);
    }

    private static async Task Shot(IPage page, string name, int width)
    {
        Directory.CreateDirectory(ScreenshotDir);
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, $"{name}-{width}.png"), FullPage = true });
    }
}
