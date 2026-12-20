namespace OneLoaf.Web.Shared.Contracts.Core;

/// <summary>Counters of the administration overview (<c>GET /admin/overview</c>).</summary>
public sealed record AdminOverviewDto(int Users, int NewUsers, int BlockedUsers, int Recipes, int Publications, int Batches, int OpenReports);

/// <summary>An account in the administration panel (<c>GET /admin/users</c>).</summary>
public sealed record AdminUserDto(
    Guid Id, string Email, string DisplayName, string Role, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt, DateTimeOffset? BlockedAt);

/// <summary><c>PUT /admin/users/{id}/role</c> body: user or admin.</summary>
public sealed record SetUserRoleRequest(string Role);

/// <summary>A publication in the administration panel (<c>GET /admin/publications</c>).</summary>
public sealed record AdminPublicationDto(
    Guid Id, string Title, string AuthorName, string Status, DateTimeOffset PublishedAt, int CommentCount, string? RemovedReason);

/// <summary>A comment in the administration panel (<c>GET /admin/comments</c>).</summary>
public sealed record AdminCommentDto(Guid Id, Guid PublishedRecipeId, string PublicationTitle, string AuthorName, string Body, DateTimeOffset CreatedAt);
