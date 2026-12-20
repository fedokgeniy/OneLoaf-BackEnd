using OneLoaf.Web.Features.Library.Services;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.UnitTests.Library;

internal sealed class AdminApiStub : IAdminApi
{
    public static readonly AdminUserDto Baker =
        new(Guid.NewGuid(), "baker@example.com", "Test baker", "user", DateTimeOffset.UnixEpoch, null, null);

    public static readonly AdminPublicationDto Publication =
        new(Guid.NewGuid(), "Country sourdough", "Anna", "published", DateTimeOffset.UnixEpoch, 2, null);

    public List<string> Calls { get; } = [];

    public Task<ApiResult<AdminOverviewDto>> GetOverviewAsync(CancellationToken ct = default) =>
        Task.FromResult<ApiResult<AdminOverviewDto>>(new ApiResult<AdminOverviewDto>.Success(new AdminOverviewDto(12, 3, 1, 40, 5, 70, 2)));

    public Task<ApiResult<PagedResult<AdminUserDto>>> ListUsersAsync(string? search, CancellationToken ct = default) =>
        Task.FromResult(Page(Baker));

    public Task<ApiResult> SetBlockedAsync(Guid userId, bool blocked, CancellationToken ct = default) => Done($"blocked:{blocked}");

    public Task<ApiResult> SetRoleAsync(Guid userId, string role, CancellationToken ct = default) => Done($"role:{role}");

    public Task<ApiResult> DeleteUserAsync(Guid userId, CancellationToken ct = default) => Done("delete");

    public Task<ApiResult<PagedResult<AdminPublicationDto>>> ListPublicationsAsync(string? search, CancellationToken ct = default) =>
        Task.FromResult(Page(Publication));

    public Task<ApiResult> RemovePublicationAsync(Guid publicationId, string reason, CancellationToken ct = default) => Done($"remove:{reason}");

    public Task<ApiResult<PagedResult<AdminCommentDto>>> ListCommentsAsync(string? search, CancellationToken ct = default) =>
        Task.FromResult(Page<AdminCommentDto>());

    public Task<ApiResult> RemoveCommentAsync(Guid commentId, CancellationToken ct = default) => Done("comment");

    private static ApiResult<PagedResult<T>> Page<T>(params T[] items) =>
        new ApiResult<PagedResult<T>>.Success(new PagedResult<T>(items, 1, IAdminApi.PageSize, items.Length));

    private Task<ApiResult> Done(string call)
    {
        Calls.Add(call);
        return Task.FromResult<ApiResult>(new ApiResult.Success());
    }
}
