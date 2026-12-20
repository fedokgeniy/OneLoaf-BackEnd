using Fluxor;
using OneLoaf.Web.Features.Library.Services;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.State.Notifications;

namespace OneLoaf.Web.Features.Library.State;

/// <summary>What an administrator does to an account or to a piece of content.</summary>
public enum AdminActionKind
{
    /// <summary>Close the sign-in of an account.</summary>
    Block,

    /// <summary>Open the sign-in of an account.</summary>
    Unblock,

    /// <summary>Make an account an administrator.</summary>
    MakeAdmin,

    /// <summary>Make an administrator a user.</summary>
    MakeUser,

    /// <summary>Delete an account.</summary>
    DeleteUser,

    /// <summary>Remove a publication from the library.</summary>
    RemovePublication,

    /// <summary>Hide a comment.</summary>
    RemoveComment,
}

/// <summary>Administration panel: overview, accounts and the content of the library.</summary>
[FeatureState(Name = "Admin")]
public sealed record AdminState(
    Loadable<AdminOverviewDto> Overview,
    string? UserSearch,
    Loadable<PagedResult<AdminUserDto>> Users,
    string? ContentSearch,
    Loadable<PagedResult<AdminPublicationDto>> Publications,
    Loadable<PagedResult<AdminCommentDto>> Comments,
    Guid? Busy)
{
    private AdminState()
        : this(Loadable<AdminOverviewDto>.Idle, null, Loadable<PagedResult<AdminUserDto>>.Idle, null,
            Loadable<PagedResult<AdminPublicationDto>>.Idle, Loadable<PagedResult<AdminCommentDto>>.Idle, null)
    {
    }
}

/// <summary>Intent: load the counters.</summary>
public sealed record LoadAdminOverview;

/// <summary>Result: counters.</summary>
public sealed record AdminOverviewLoaded(Loadable<AdminOverviewDto> Overview);

/// <summary>Intent: load the accounts that match the search.</summary>
public sealed record LoadAdminUsers(string? Search);

/// <summary>Result: accounts.</summary>
public sealed record AdminUsersLoaded(string? Search, Loadable<PagedResult<AdminUserDto>> Users);

/// <summary>Intent: load the publications and the comments that match the search.</summary>
public sealed record LoadAdminContent(string? Search);

/// <summary>Result: publications.</summary>
public sealed record AdminPublicationsLoaded(string? Search, Loadable<PagedResult<AdminPublicationDto>> Publications);

/// <summary>Result: comments.</summary>
public sealed record AdminCommentsLoaded(string? Search, Loadable<PagedResult<AdminCommentDto>> Comments);

/// <summary>Intent: an action on the account, publication or comment <paramref name="Id"/>; <paramref name="Reason"/> for a removed publication.</summary>
public sealed record RunAdminAction(AdminActionKind Kind, Guid Id, string? Reason = null);

/// <summary>Result: the action is over (or failed with <see cref="Error"/>).</summary>
public sealed record AdminActionDone(AdminActionKind Kind, Guid Id, ApiError? Error);

/// <summary>Reducers of <see cref="AdminState"/>.</summary>
public static class AdminReducers
{
    /// <summary>Loading the counters.</summary>
    [ReducerMethod(typeof(LoadAdminOverview))]
    public static AdminState OnLoadOverview(AdminState state) => state with { Overview = state.Overview.Reload() };

    /// <summary>Counters loaded.</summary>
    [ReducerMethod]
    public static AdminState OnOverviewLoaded(AdminState state, AdminOverviewLoaded action) => state with { Overview = action.Overview };

    /// <summary>Loading accounts.</summary>
    [ReducerMethod]
    public static AdminState OnLoadUsers(AdminState state, LoadAdminUsers action) =>
        state with { UserSearch = action.Search, Users = state.Users.Reload() };

    /// <summary>Accounts loaded.</summary>
    [ReducerMethod]
    public static AdminState OnUsersLoaded(AdminState state, AdminUsersLoaded action) =>
        action.Search == state.UserSearch ? state with { Users = action.Users } : state;

    /// <summary>Loading content.</summary>
    [ReducerMethod]
    public static AdminState OnLoadContent(AdminState state, LoadAdminContent action) =>
        state with { ContentSearch = action.Search, Publications = state.Publications.Reload(), Comments = state.Comments.Reload() };

    /// <summary>Publications loaded.</summary>
    [ReducerMethod]
    public static AdminState OnPublicationsLoaded(AdminState state, AdminPublicationsLoaded action) =>
        action.Search == state.ContentSearch ? state with { Publications = action.Publications } : state;

    /// <summary>Comments loaded.</summary>
    [ReducerMethod]
    public static AdminState OnCommentsLoaded(AdminState state, AdminCommentsLoaded action) =>
        action.Search == state.ContentSearch ? state with { Comments = action.Comments } : state;

    /// <summary>An action runs.</summary>
    [ReducerMethod]
    public static AdminState OnRun(AdminState state, RunAdminAction action) => state with { Busy = action.Id };

    /// <summary>The action is over.</summary>
    [ReducerMethod(typeof(AdminActionDone))]
    public static AdminState OnDone(AdminState state) => state with { Busy = null };
}

/// <summary>Side effects of the administration panel.</summary>
public sealed class AdminEffects(IAdminApi api, IState<AdminState> state)
{
    /// <summary>Counters.</summary>
    [EffectMethod(typeof(LoadAdminOverview))]
    public async Task HandleLoadOverview(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        dispatcher.Dispatch(new AdminOverviewLoaded((await api.GetOverviewAsync()).ToLoadable()));
    }

    /// <summary>Accounts.</summary>
    [EffectMethod]
    public async Task HandleLoadUsers(LoadAdminUsers action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        dispatcher.Dispatch(new AdminUsersLoaded(action.Search, (await api.ListUsersAsync(action.Search)).ToLoadable()));
    }

    /// <summary>Publications and comments.</summary>
    [EffectMethod]
    public async Task HandleLoadContent(LoadAdminContent action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var publications = api.ListPublicationsAsync(action.Search);
        var comments = api.ListCommentsAsync(action.Search);
        dispatcher.Dispatch(new AdminPublicationsLoaded(action.Search, (await publications).ToLoadable()));
        dispatcher.Dispatch(new AdminCommentsLoaded(action.Search, (await comments).ToLoadable()));
    }

    /// <summary>Runs the action, says how it went and reloads the list it changed.</summary>
    [EffectMethod]
    public async Task HandleRun(RunAdminAction action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var result = action.Kind switch
        {
            AdminActionKind.Block => await api.SetBlockedAsync(action.Id, true),
            AdminActionKind.Unblock => await api.SetBlockedAsync(action.Id, false),
            AdminActionKind.MakeAdmin => await api.SetRoleAsync(action.Id, "admin"),
            AdminActionKind.MakeUser => await api.SetRoleAsync(action.Id, "user"),
            AdminActionKind.DeleteUser => await api.DeleteUserAsync(action.Id),
            AdminActionKind.RemovePublication => await api.RemovePublicationAsync(action.Id, action.Reason ?? string.Empty),
            AdminActionKind.RemoveComment => await api.RemoveCommentAsync(action.Id),
            _ => throw new InvalidOperationException(),
        };
        var error = result is ApiResult.Failure { Error: var failure } ? failure : null;
        dispatcher.Dispatch(new AdminActionDone(action.Kind, action.Id, error));
        dispatcher.Dispatch(new ShowToast(error is null ? Toast.Success(Done(action.Kind)) : Toast.Error(error)));
        if (action.Kind is AdminActionKind.RemovePublication or AdminActionKind.RemoveComment)
        {
            dispatcher.Dispatch(new LoadAdminContent(state.Value.ContentSearch));
        }
        else
        {
            dispatcher.Dispatch(new LoadAdminUsers(state.Value.UserSearch));
        }
    }

    private static string Done(AdminActionKind kind) => kind switch
    {
        AdminActionKind.Block => L.T("Account blocked"),
        AdminActionKind.Unblock => L.T("Account unblocked"),
        AdminActionKind.MakeAdmin => L.T("The account is now an administrator"),
        AdminActionKind.MakeUser => L.T("The account is now a user"),
        AdminActionKind.DeleteUser => L.T("Account deleted"),
        AdminActionKind.RemovePublication => L.T("Publication removed"),
        _ => L.T("Comment removed"),
    };
}
