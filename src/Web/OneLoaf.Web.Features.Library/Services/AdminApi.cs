using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.Features.Library.Services;

/// <summary>Typed client of the administration panel (administrators only).</summary>
public interface IAdminApi
{
    /// <summary>Rows an administration list shows.</summary>
    const int PageSize = 100;

    /// <summary><c>GET admin/overview</c>.</summary>
    Task<ApiResult<AdminOverviewDto>> GetOverviewAsync(CancellationToken ct = default);

    /// <summary><c>GET admin/users?search=</c>.</summary>
    Task<ApiResult<PagedResult<AdminUserDto>>> ListUsersAsync(string? search, CancellationToken ct = default);

    /// <summary><c>POST admin/users/{id}/block</c> or <c>/unblock</c>.</summary>
    Task<ApiResult> SetBlockedAsync(Guid userId, bool blocked, CancellationToken ct = default);

    /// <summary><c>PUT admin/users/{id}/role</c>.</summary>
    Task<ApiResult> SetRoleAsync(Guid userId, string role, CancellationToken ct = default);

    /// <summary><c>DELETE admin/users/{id}</c>.</summary>
    Task<ApiResult> DeleteUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary><c>GET admin/publications?search=</c>.</summary>
    Task<ApiResult<PagedResult<AdminPublicationDto>>> ListPublicationsAsync(string? search, CancellationToken ct = default);

    /// <summary><c>POST admin/library/{id}/remove</c>.</summary>
    Task<ApiResult> RemovePublicationAsync(Guid publicationId, string reason, CancellationToken ct = default);

    /// <summary><c>GET admin/comments?search=</c>.</summary>
    Task<ApiResult<PagedResult<AdminCommentDto>>> ListCommentsAsync(string? search, CancellationToken ct = default);

    /// <summary><c>DELETE admin/comments/{id}</c>.</summary>
    Task<ApiResult> RemoveCommentAsync(Guid commentId, CancellationToken ct = default);
}

/// <inheritdoc cref="IAdminApi"/>
public sealed class AdminApi(ApiClientFactory api) : IAdminApi
{
    private const string Root = "api/v1/admin";

    /// <inheritdoc />
    public Task<ApiResult<AdminOverviewDto>> GetOverviewAsync(CancellationToken ct = default) =>
        api.Core.GetAsync<AdminOverviewDto>($"{Root}/overview", ct);

    /// <inheritdoc />
    public Task<ApiResult<PagedResult<AdminUserDto>>> ListUsersAsync(string? search, CancellationToken ct = default) =>
        api.Core.GetAsync<PagedResult<AdminUserDto>>(List("users", search), ct);

    /// <inheritdoc />
    public Task<ApiResult> SetBlockedAsync(Guid userId, bool blocked, CancellationToken ct = default) =>
        api.Core.PostAsync($"{Root}/users/{userId}/{(blocked ? "block" : "unblock")}", ct);

    /// <inheritdoc />
    public Task<ApiResult> SetRoleAsync(Guid userId, string role, CancellationToken ct = default) =>
        api.Core.PutAsync($"{Root}/users/{userId}/role", new SetUserRoleRequest(role), ct);

    /// <inheritdoc />
    public Task<ApiResult> DeleteUserAsync(Guid userId, CancellationToken ct = default) =>
        api.Core.DeleteAsync($"{Root}/users/{userId}", ct);

    /// <inheritdoc />
    public Task<ApiResult<PagedResult<AdminPublicationDto>>> ListPublicationsAsync(string? search, CancellationToken ct = default) =>
        api.Core.GetAsync<PagedResult<AdminPublicationDto>>(List("publications", search), ct);

    /// <inheritdoc />
    public Task<ApiResult> RemovePublicationAsync(Guid publicationId, string reason, CancellationToken ct = default) =>
        api.Core.PostAsync($"{Root}/library/{publicationId}/remove", new RemovePublicationRequest(reason), ct);

    /// <inheritdoc />
    public Task<ApiResult<PagedResult<AdminCommentDto>>> ListCommentsAsync(string? search, CancellationToken ct = default) =>
        api.Core.GetAsync<PagedResult<AdminCommentDto>>(List("comments", search), ct);

    /// <inheritdoc />
    public Task<ApiResult> RemoveCommentAsync(Guid commentId, CancellationToken ct = default) =>
        api.Core.DeleteAsync($"{Root}/comments/{commentId}", ct);

    private static string List(string name, string? search) =>
        Url.Build($"{Root}/{name}", ("search", search), ("pageSize", IAdminApi.PageSize));
}
