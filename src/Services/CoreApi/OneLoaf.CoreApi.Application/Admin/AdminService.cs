using FluentValidation;
using Microsoft.Extensions.Logging;
using OneLoaf.CoreApi.Application.Common;
using OneLoaf.Domain;
using OneLoaf.Messaging;
using OneLoaf.Messaging.Contracts;
using OneLoaf.SharedKernel.Exceptions;
using OneLoaf.SharedKernel.Security;

namespace OneLoaf.CoreApi.Application.Admin;

/// <summary>Administration panel: overview, accounts and the content of the library.</summary>
public sealed partial class AdminService(
    IAdminRepository admin,
    ICurrentUser currentUser,
    IEventPublisher events,
    TimeProvider timeProvider,
    ILogger<AdminService> logger)
{
    private const string UserNotFoundMessage = "User not found.";
    private const string OwnAccountMessage = "An administrator cannot do this to the own account.";
    private const string LastAdminMessage = "The last administrator cannot be blocked, deleted or made a user.";
    private static readonly TimeSpan NewUserPeriod = TimeSpan.FromDays(7);

    /// <summary>Counters of the overview.</summary>
    public Task<AdminOverviewDto> GetOverviewAsync(CancellationToken cancellationToken) =>
        admin.GetOverviewAsync(timeProvider.GetUtcNow() - NewUserPeriod, cancellationToken);

    /// <summary>Accounts.</summary>
    public Task<PagedResult<AdminUserDto>> ListUsersAsync(AdminListQuery query, CancellationToken cancellationToken) =>
        admin.ListUsersAsync(query, cancellationToken);

    /// <summary>Publications of every status.</summary>
    public Task<PagedResult<AdminPublicationDto>> ListPublicationsAsync(AdminListQuery query, CancellationToken cancellationToken) =>
        admin.ListPublicationsAsync(query, cancellationToken);

    /// <summary>Visible comments.</summary>
    public Task<PagedResult<AdminCommentDto>> ListCommentsAsync(AdminListQuery query, CancellationToken cancellationToken) =>
        admin.ListCommentsAsync(query, cancellationToken);

    /// <summary>Closes the sign-in of an account and ends its sessions.</summary>
    public async Task BlockAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await ChangeableAsync(userId, cancellationToken);
        if (user.IsBlocked)
        {
            return;
        }

        await KeepAnAdminAsync(userId, user, cancellationToken);
        await admin.SetBlockedAsync(userId, timeProvider.GetUtcNow(), cancellationToken);
        LogBlocked(logger, currentUser.Id, userId);
    }

    /// <summary>Opens the sign-in of a blocked account.</summary>
    public async Task UnblockAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await admin.GetUserStateAsync(userId, cancellationToken) ?? throw new NotFoundException(UserNotFoundMessage);
        if (user.IsBlocked)
        {
            await admin.SetBlockedAsync(userId, null, cancellationToken);
            LogUnblocked(logger, currentUser.Id, userId);
        }
    }

    /// <summary>Makes an account an administrator or a user.</summary>
    public async Task SetRoleAsync(Guid userId, SetUserRoleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await ChangeableAsync(userId, cancellationToken);
        if (user.Role == request.Role)
        {
            return;
        }

        if (request.Role != UserRole.Admin)
        {
            await KeepAnAdminAsync(userId, user, cancellationToken);
        }

        await admin.SetRoleAsync(userId, request.Role, cancellationToken);
        LogRoleChanged(logger, currentUser.Id, userId, request.Role);
    }

    /// <summary>Deletes an account: its personal data and workspace go, its publications stay without a name.</summary>
    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await ChangeableAsync(userId, cancellationToken);
        await KeepAnAdminAsync(userId, user, cancellationToken);
        await admin.AnonymizeAsync(userId, cancellationToken);
        LogDeleted(logger, currentUser.Id, userId);
        await events.PublishAsync(new AccountDeleted(userId, timeProvider.GetUtcNow()), cancellationToken);
    }

    /// <summary>Hides a comment of the library.</summary>
    public async Task RemoveCommentAsync(Guid commentId, CancellationToken cancellationToken)
    {
        if (!await admin.RemoveCommentAsync(commentId, cancellationToken))
        {
            throw new NotFoundException("Comment not found.");
        }
    }

    private async Task<AdminUserState> ChangeableAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (userId == currentUser.Id)
        {
            throw new ConflictException(OwnAccountMessage);
        }

        return await admin.GetUserStateAsync(userId, cancellationToken) ?? throw new NotFoundException(UserNotFoundMessage);
    }

    private async Task KeepAnAdminAsync(Guid userId, AdminUserState user, CancellationToken cancellationToken)
    {
        if (user.Role == UserRole.Admin && !user.IsBlocked
            && await admin.CountOtherActiveAdminsAsync(userId, cancellationToken) == 0)
        {
            throw new ConflictException(LastAdminMessage);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Administrator {AdminId} blocked user {UserId}")]
    private static partial void LogBlocked(ILogger logger, Guid adminId, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Administrator {AdminId} unblocked user {UserId}")]
    private static partial void LogUnblocked(ILogger logger, Guid adminId, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Administrator {AdminId} set the role of user {UserId} to {Role}")]
    private static partial void LogRoleChanged(ILogger logger, Guid adminId, Guid userId, UserRole role);

    [LoggerMessage(Level = LogLevel.Information, Message = "Administrator {AdminId} deleted user {UserId}")]
    private static partial void LogDeleted(ILogger logger, Guid adminId, Guid userId);
}

/// <summary>Validates <see cref="AdminListQuery"/>.</summary>
public sealed class AdminListQueryValidator : AbstractValidator<AdminListQuery>
{
    /// <summary>Longest search text.</summary>
    public const int MaxSearchLength = 100;

    /// <summary>Creates the rules.</summary>
    public AdminListQueryValidator()
    {
        this.AddPagingRules(x => x.Page, x => x.PageSize);
        RuleFor(x => x.Search).MaximumLength(MaxSearchLength);
    }
}

/// <summary>Validates <see cref="SetUserRoleRequest"/>.</summary>
public sealed class SetUserRoleRequestValidator : AbstractValidator<SetUserRoleRequest>
{
    /// <summary>Creates the rules.</summary>
    public SetUserRoleRequestValidator() => RuleFor(x => x.Role).IsInEnum();
}
