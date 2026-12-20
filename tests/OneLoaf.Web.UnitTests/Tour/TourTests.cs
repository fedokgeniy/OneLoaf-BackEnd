using Fluxor;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OneLoaf.Web.Account;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Auth;
using OneLoaf.Web.Shared.Device;
using OneLoaf.Web.Tour;
using OneLoaf.Web.UnitTests.Api;

namespace OneLoaf.Web.UnitTests.Tour;

public sealed class TourTests : BunitContext
{
    private readonly TourApiStub _api = new();

    [Fact]
    public void Offer_ShowMeTheApp_WalksFiveStepsToTheBakersRecipe()
    {
        var cut = RenderTour(withRecipe: true);
        Dispatch(new OfferTour());
        cut.WaitForAssertion(() => Assert.Contains("Want a quick look around?", cut.Markup, StringComparison.Ordinal));

        Click(cut, "Show me the app");
        cut.WaitForAssertion(() => Assert.Contains("Step 1 of 5", cut.Markup, StringComparison.Ordinal));
        Click(cut, "Next: a recipe");

        cut.WaitForAssertion(() => Assert.Contains("Step 2 of 5", cut.Markup, StringComparison.Ordinal));
        Assert.EndsWith($"recipes/{TourTestServices.RecipeId}", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        Assert.Contains("Opening Recipes", cut.Markup, StringComparison.Ordinal);

        cut.InvokeAsync(() => cut.Instance.OnShown(4));
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".tour-panel__num").Count));
    }

    [Fact]
    public void Ask_AnswerThenDailyLimit_ShowsAnswerAndSwitchesTheFieldOff()
    {
        var cut = RenderTour(withRecipe: false);
        Dispatch(new StartTour(TourBranch.Sourdough));
        cut.WaitForAssertion(() => Assert.Contains("Step 1 of 7", cut.Markup, StringComparison.Ordinal));

        Click(cut, "Where is my account?");
        cut.WaitForAssertion(() => Assert.Contains("Each stage has a shortest and a longest duration.", cut.Find(".tour-panel__answer").TextContent, StringComparison.Ordinal));
        Assert.Equal([("Where is my account?", "menu")], _api.Questions);

        _api.LimitUsedUp = true;
        cut.Find("#tour-question").Input("And the theme?");
        cut.Find("form.tour-panel__ask").Submit();

        cut.WaitForAssertion(() => Assert.Contains("No more questions today", cut.Markup, StringComparison.Ordinal));
        Assert.True(cut.Find("#tour-question").HasAttribute("disabled"));
        Assert.Contains("Step 1 of 7", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Restored_PausedTour_ResumesOnItsStepAndEscEndsIt()
    {
        var cut = RenderTour(withRecipe: false);
        Dispatch(new TourRestored("paused|Basic|2"));
        cut.WaitForAssertion(() => Assert.Contains("Tour paused", cut.Markup, StringComparison.Ordinal));

        Click(cut, "Resume");
        cut.WaitForAssertion(() => Assert.Contains("Step 3 of 5", cut.Markup, StringComparison.Ordinal));
        Assert.EndsWith("batches", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);

        cut.InvokeAsync(cut.Instance.OnEscape);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".tour-panel, .tour-pill")));
        Assert.Equal("done", Services.GetRequiredService<IState<TourState>>().Value.Progress);
    }

    private static void Click(IRenderedComponent<TourHost> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text).Click();

    private void Dispatch(object action) => Services.GetRequiredService<IDispatcher>().Dispatch(action);

    private IRenderedComponent<TourHost> RenderTour(bool withRecipe)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<AuthEvents>();
        Services.AddSingleton<TokenStore>();
        Services.AddSingleton(PipelineFactory.Json);
        Services.AddSingleton<IHttpClientFactory>(new Clients());
        Services.AddSingleton(NullLogger<ApiClient>.Instance);
        Services.AddScoped<ApiClientFactory>();
        Services.AddScoped<AccountApi>();
        Services.AddScoped<SessionRefresher>();
        Services.AddScoped<DeviceContext>();
        Services.AddSingleton<IStageMediaApi>(new StageMediaApiStub());
        Services.AddTour(_api, withRecipe);
        Services.AddFluxor(o => o.ScanAssemblies(typeof(TourHost).Assembly, typeof(SessionState).Assembly));
        Render<Fluxor.Blazor.Web.StoreInitializer>();
        return Render<TourHost>();
    }

    private sealed class Clients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new() { BaseAddress = new Uri("http://localhost/") };
    }
}
