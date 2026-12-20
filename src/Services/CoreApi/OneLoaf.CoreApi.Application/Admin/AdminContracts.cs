using OneLoaf.CoreApi.Application.Common;
using OneLoaf.Domain;

namespace OneLoaf.CoreApi.Application.Admin;

/// <summary>Counters of the administration overview.</summary>
/// <param name="Users">Accounts, without the deleted ones.</param>
/// <param name="NewUsers">Accounts registered in the last seven days.</param>
/// <param name="BlockedUsers">Blocked accounts.</param>
/// <param name="Recipes">Recipes of all workspaces.</param>
/// <param name="Publications">Published recipes in the library.</param>
/// <param name="Batches">Batches of all workspaces.</param>
/// <param name="OpenReports">Reports that wait for a decision.</param>
public sealed record AdminOverviewDto(int Users, int NewUsers, int BlockedUsers, int Recipes, int Publications, int Batches, int OpenReports);

/// <summary>Query of a searchable administration list.</summary>
/// <param name="Search">Part of the e-mail or name of a user, of the title of a publication or of the text of a comment.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Page size.</param>
public sealed record AdminListQuery(string? Search = null, int Page = 1, int PageSize = Paging.DefaultPageSize);

/// <summary>An account as an administrator sees it.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Role">Role.</param>
/// <param name="CreatedAt">Registration time.</param>
/// <param name="LastLoginAt">Last login, if any.</param>
/// <param name="BlockedAt">When the account was blocked; null while it may sign in.</param>
public sealed record AdminUserDto(
    Guid Id, string Email, string DisplayName, UserRole Role, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt, DateTimeOffset? BlockedAt);

/// <summary>Body of <c>PUT /admin/users/{id}/role</c>.</summary>
/// <param name="Role">New role.</param>
public sealed record SetUserRoleRequest(UserRole Role);

/// <summary>A publication of the library as an administrator sees it.</summary>
/// <param name="Id">Publication id.</param>
/// <param name="Title">Title.</param>
/// <param name="AuthorName">Display name of the author.</param>
/// <param name="Status">Status.</param>
/// <param name="PublishedAt">Publication time.</param>
/// <param name="CommentCount">Visible comments.</param>
/// <param name="RemovedReason">Reason of the removal by a moderator.</param>
public sealed record AdminPublicationDto(
    Guid Id, string Title, string AuthorName, PublicationStatus Status, DateTimeOffset PublishedAt, int CommentCount, string? RemovedReason);

/// <summary>A visible comment of the library as an administrator sees it.</summary>
/// <param name="Id">Comment id.</param>
/// <param name="PublishedRecipeId">Publication.</param>
/// <param name="PublicationTitle">Title of the publication.</param>
/// <param name="AuthorName">Display name of the author.</param>
/// <param name="Body">Text.</param>
/// <param name="CreatedAt">Creation time.</param>
public sealed record AdminCommentDto(Guid Id, Guid PublishedRecipeId, string PublicationTitle, string AuthorName, string Body, DateTimeOffset CreatedAt);

/// <summary>What the rules of the user actions need to know about an account.</summary>
/// <param name="Role">Role.</param>
/// <param name="IsBlocked">The account is blocked.</param>
public sealed record AdminUserState(UserRole Role, bool IsBlocked);

/// <summary>Data access of the administration panel.</summary>
public interface IAdminRepository
{
    /// <summary>Counters of the overview; new accounts are counted from <paramref name="newSince"/>.</summary>
    Task<AdminOverviewDto> GetOverviewAsync(DateTimeOffset newSince, CancellationToken cancellationToken);

    /// <summary>Accounts, newest first; deleted accounts are left out.</summary>
    Task<PagedResult<AdminUserDto>> ListUsersAsync(AdminListQuery query, CancellationToken cancellationToken);

    /// <summary>State of an account, or null when it does not exist or was deleted.</summary>
    Task<AdminUserState?> GetUserStateAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Number of administrators that may sign in, without the given account.</summary>
    Task<int> CountOtherActiveAdminsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Blocks the account at the given time and ends its sessions, or lifts the block with null.</summary>
    Task SetBlockedAsync(Guid userId, DateTimeOffset? blockedAt, CancellationToken cancellationToken);

    /// <summary>Changes the role.</summary>
    Task SetRoleAsync(Guid userId, UserRole role, CancellationToken cancellationToken);

    /// <summary>Removes the personal data, the sessions and the workspace of the account (<c>sp_anonymize_user</c>).</summary>
    Task AnonymizeAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Publications of every status, newest first.</summary>
    Task<PagedResult<AdminPublicationDto>> ListPublicationsAsync(AdminListQuery query, CancellationToken cancellationToken);

    /// <summary>Visible comments, newest first.</summary>
    Task<PagedResult<AdminCommentDto>> ListCommentsAsync(AdminListQuery query, CancellationToken cancellationToken);

    /// <summary>Hides a comment; false when it does not exist or is already hidden.</summary>
    Task<bool> RemoveCommentAsync(Guid commentId, CancellationToken cancellationToken);
}
