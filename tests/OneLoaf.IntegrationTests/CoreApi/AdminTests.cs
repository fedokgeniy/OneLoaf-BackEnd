using System.Net;
using System.Net.Http.Json;
using OneLoaf.CoreApi.Application.Admin;
using OneLoaf.CoreApi.Application.Auth;
using OneLoaf.CoreApi.Application.Common;
using OneLoaf.CoreApi.Application.Library;
using OneLoaf.Domain;
using OneLoaf.IntegrationTests.Infrastructure;

namespace OneLoaf.IntegrationTests.CoreApi;

/// <summary>Administration panel: overview, accounts and the content of the library.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class AdminTests(ApiFixture fixture)
{
    private const string Users = "/api/v1/admin/users";
    private const string Login = "/api/v1/auth/login";
    private const string Refresh = "/api/v1/auth/refresh";
    private static readonly Guid Admin = new("00000000-0000-4000-a001-0000000000a5");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_NotAnAdministrator_GetsForbiddenEverywhere()
    {
        using var boris = fixture.CreateClientAs(Seed.Boris);

        using var overview = await boris.GetAsync("/api/v1/admin/overview", Ct);
        using var users = await boris.GetAsync(Users, Ct);
        using var block = await boris.PostAsync($"{Users}/{Seed.Anna}/block", null, Ct);
        using var delete = await boris.DeleteAsync($"{Users}/{Seed.Anna}", Ct);
        using var comments = await boris.GetAsync("/api/v1/admin/comments", Ct);

        Assert.All([overview, users, block, delete, comments], r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
    }

    [Fact]
    public async Task BlockUser_SignedInUser_LosesSignInAndRefreshUntilUnblocked()
    {
        using var admin = fixture.CreateClientAs(Admin, UserRole.Admin);
        var user = await fixture.Api.RegisterAsync("Blocked baker");
        using var browser = fixture.Api.CreateClient();
        using var signedIn = await browser.PostAsJsonAsync(Login, new LoginRequest(user.Email, user.Password), CoreApiFactory.Json, Ct);
        using var refreshed = await browser.PostAsync(Refresh, null, Ct);

        using var blocked = await admin.PostAsync($"{Users}/{user.Id}/block", null, Ct);
        var found = await (await admin.GetAsync($"{Users}?search={user.Email}", Ct)).ReadAsync<PagedResult<AdminUserDto>>();
        using var refreshAfter = await browser.PostAsync(Refresh, null, Ct);
        using var loginAfter = await browser.PostAsJsonAsync(Login, new LoginRequest(user.Email, user.Password), CoreApiFactory.Json, Ct);
        using var unblocked = await admin.PostAsync($"{Users}/{user.Id}/unblock", null, Ct);
        using var loginAgain = await browser.PostAsJsonAsync(Login, new LoginRequest(user.Email, user.Password), CoreApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);
        Assert.NotNull(Assert.Single(found.Items).BlockedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfter.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, loginAfter.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, unblocked.StatusCode);
        Assert.Equal(HttpStatusCode.OK, loginAgain.StatusCode);
    }

    [Fact]
    public async Task ChangeUsers_OwnAccountAndLastAdministrator_AreProtected()
    {
        using var admin = fixture.CreateClientAs(Admin, UserRole.Admin);
        using var outsider = fixture.CreateClientAs(Guid.NewGuid(), UserRole.Admin);
        var user = await fixture.Api.RegisterAsync();

        using var self = await admin.PostAsync($"{Users}/{Admin}/block", null, Ct);
        using var lastAdmin = await outsider.PutAsJsonAsync($"{Users}/{Admin}/role", new SetUserRoleRequest(UserRole.User), CoreApiFactory.Json, Ct);
        using var promoted = await admin.PutAsJsonAsync($"{Users}/{user.Id}/role", new SetUserRoleRequest(UserRole.Admin), CoreApiFactory.Json, Ct);
        var asAdmin = await (await admin.GetAsync($"{Users}?search={user.Email}", Ct)).ReadAsync<PagedResult<AdminUserDto>>();
        using var demoted = await admin.PutAsJsonAsync($"{Users}/{user.Id}/role", new SetUserRoleRequest(UserRole.User), CoreApiFactory.Json, Ct);
        using var missing = await admin.PostAsync($"{Users}/{Guid.NewGuid()}/block", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, lastAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, promoted.StatusCode);
        Assert.Equal(UserRole.Admin, Assert.Single(asAdmin.Items).Role);
        Assert.Equal(HttpStatusCode.NoContent, demoted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task DeleteUser_Account_IsAnonymizedAndLeavesTheList()
    {
        using var admin = fixture.CreateClientAs(Admin, UserRole.Admin);
        var user = await fixture.Api.RegisterAsync();
        using var client = fixture.Api.CreateClient();
        var before = await (await admin.GetAsync("/api/v1/admin/overview", Ct)).ReadAsync<AdminOverviewDto>();

        using var deleted = await admin.DeleteAsync($"{Users}/{user.Id}", Ct);
        var after = await (await admin.GetAsync("/api/v1/admin/overview", Ct)).ReadAsync<AdminOverviewDto>();
        var found = await (await admin.GetAsync($"{Users}?search={user.Email}", Ct)).ReadAsync<PagedResult<AdminUserDto>>();
        using var login = await client.PostAsJsonAsync(Login, new LoginRequest(user.Email, user.Password), CoreApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(before.Users - 1, after.Users);
        Assert.Empty(found.Items);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Content_PublicationAndComment_AreListedAndTheCommentRemoved()
    {
        using var admin = fixture.CreateClientAs(Admin, UserRole.Admin);
        using var anna = fixture.CreateClientAs(Seed.Anna);
        using var boris = fixture.CreateClientAs(Seed.Boris);
        using var visitor = fixture.Api.CreateClient();
        var published = await (await anna.PostAsync($"/api/v1/recipes/{Seed.R1}/publish", null, Ct)).ReadAsync<PublishResponse>();
        var text = $"Admin panel {Guid.NewGuid():N}";
        var comment = await (await boris.PostAsJsonAsync($"/api/v1/library/{published.PublishedRecipeId}/comments", new CommentRequest(text),
            CoreApiFactory.Json, Ct)).ReadAsync<CommentDto>();

        var publications = await (await admin.GetAsync("/api/v1/admin/publications?pageSize=100", Ct)).ReadAsync<PagedResult<AdminPublicationDto>>();
        var comments = await (await admin.GetAsync($"/api/v1/admin/comments?search={text}", Ct)).ReadAsync<PagedResult<AdminCommentDto>>();
        using var removed = await admin.DeleteAsync($"/api/v1/admin/comments/{comment.Id}", Ct);
        using var again = await admin.DeleteAsync($"/api/v1/admin/comments/{comment.Id}", Ct);
        var visible = await (await visitor.GetAsync($"/api/v1/library/{published.PublishedRecipeId}/comments", Ct)).ReadAsync<PagedResult<CommentDto>>();
        await anna.PostAsync($"/api/v1/library/{published.PublishedRecipeId}/unpublish", null, Ct);

        Assert.Contains(publications.Items, p => p.Id == published.PublishedRecipeId && p.Status == PublicationStatus.Published);
        Assert.Equal(comment.Id, Assert.Single(comments.Items).Id);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.DoesNotContain(visible.Items, c => c.Id == comment.Id);
    }
}
