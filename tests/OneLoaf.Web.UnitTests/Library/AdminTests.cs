using Bunit.TestDoubles;
using Fluxor;
using Microsoft.Extensions.DependencyInjection;
using OneLoaf.Web.Features.Library;
using OneLoaf.Web.Features.Library.Pages;
using OneLoaf.Web.Features.Library.Services;
using OneLoaf.Web.Shared.Auth;

namespace OneLoaf.Web.UnitTests.Library;

public sealed class AdminTests : BunitContext
{
    private readonly AdminApiStub _api = new();

    public AdminTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(TimeProvider.System);
        Services.AddScoped<OneLoaf.Web.Shared.Device.DeviceContext>();
        Services.AddSingleton<IAdminApi>(_api);
        Services.AddSingleton<ILibraryApi>(new LibraryTests.Api());
        Services.AddSingleton<OneLoaf.Web.Shared.Reference.IReferenceApi>(new OneLoaf.Web.UnitTests.Recipes.ReferenceApiStub());
        Services.AddSingleton<OneLoaf.Web.Shared.Api.IStageMediaApi>(new OneLoaf.Web.UnitTests.Api.StageMediaApiStub());
        Services.AddFluxor(o => o.ScanAssemblies(typeof(SessionState).Assembly, typeof(LibraryFeature).Assembly));
        AddAuthorization().SetAuthorized("Admin").SetRoles("admin");
        Render<Fluxor.Blazor.Web.StoreInitializer>();
    }

    [Fact]
    public void Overview_Loaded_ShowsCountersAndTheWayToReports()
    {
        var cut = Render<AdminOverviewPage>();

        cut.WaitForAssertion(() => Assert.Contains("3 new in 7 days", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(4, cut.FindAll("[role=tab]").Count);
        Assert.NotNull(cut.Find("a[href='admin/reports']"));
    }

    [Fact]
    public void Users_DeleteAccount_IsSentOnlyAfterConfirmation()
    {
        var cut = Render<AdminUsersPage>();
        cut.WaitForAssertion(() => Assert.Contains(AdminApiStub.Baker.Email, cut.Find("tbody tr").TextContent, StringComparison.Ordinal));

        cut.Find("tbody .ol-popover > button").Click();
        cut.FindAll("[role=menuitem]").First(b => b.TextContent.Contains("Delete the account", StringComparison.Ordinal)).Click();

        Assert.Empty(_api.Calls);
        cut.FindAll("dialog button, .ol-dialog button").First(b => b.TextContent.Trim() == "Delete the account").Click();
        cut.WaitForAssertion(() => Assert.Equal(["delete"], _api.Calls));
    }

    [Fact]
    public void Content_RemovePublicationWithoutReason_AsksForReasonAndSendsNothing()
    {
        var cut = Render<AdminContentPage>();
        cut.WaitForAssertion(() => cut.Find("tbody tr"));

        cut.Find("tbody button").Click();
        cut.Find("form#remove-publication-form").Submit();

        Assert.Contains("Give a reason", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(_api.Calls);

        cut.Find("#remove-publication-reason").Input("Advertising");
        cut.Find("form#remove-publication-form").Submit();
        cut.WaitForAssertion(() => Assert.Equal(["remove:Advertising"], _api.Calls));
    }
}
