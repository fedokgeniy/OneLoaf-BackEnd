using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using OneLoaf.Web.Account;
using OneLoaf.Web.Pages;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Device;

namespace OneLoaf.Web.UnitTests.Pages;

public sealed class AccountLinkPagesTests : BunitContext
{
    private readonly Links _links = new();

    public AccountLinkPagesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IAccountAccess>(_links);
        Services.AddScoped<DeviceContext>();
    }

    [Fact]
    public void ConfirmEmail_LinkFromTheLetter_ConfirmsAndOffersToSignIn()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("confirm-email?token=letter-token");

        var cut = Render<ConfirmEmailPage>();

        cut.WaitForAssertion(() => Assert.Contains("is confirmed", cut.Find(".ol-alert--success").TextContent, StringComparison.Ordinal));
        Assert.Equal("letter-token", _links.Token);
    }

    [Fact]
    public void ResetPassword_UsedLink_OffersANewOne()
    {
        _links.Result = ApiResult.Fail(ApiError.FromStatus(422));
        Services.GetRequiredService<NavigationManager>().NavigateTo("reset-password?token=letter-token");
        var cut = Render<ResetPasswordPage>();

        cut.FindAll("input[type=password]")[0].Change("Wheat-Bread-2027!");
        cut.FindAll("input[type=password]")[1].Change("Wheat-Bread-2027!");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Get a new link", cut.Markup, StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void ForgotPassword_AnyAddress_SaysTheLetterIsOnItsWay()
    {
        var cut = Render<ForgotPasswordPage>();

        cut.Find("input[type=email]").Change("baker@example.com");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("baker@example.com", cut.Find(".ol-alert--success").TextContent, StringComparison.Ordinal));
    }

    private sealed class Links : IAccountAccess
    {
        public ApiResult Result { get; set; } = ApiResult.Ok;

        public string? Token { get; private set; }

        public Task<ApiResult> ConfirmEmailAsync(string token, CancellationToken ct = default)
        {
            Token = token;
            return Task.FromResult(Result);
        }

        public Task<ApiResult> ResendConfirmationAsync(string email, CancellationToken ct = default) => Task.FromResult(Result);

        public Task<ApiResult> RequestPasswordResetAsync(string email, CancellationToken ct = default) => Task.FromResult(Result);

        public Task<ApiResult> ResetPasswordAsync(string token, string password, CancellationToken ct = default) => Task.FromResult(Result);

        public Task<ApiResult> ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct = default) =>
            Task.FromResult(Result);
    }
}
