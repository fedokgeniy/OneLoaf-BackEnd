using Fluxor;
using OneLoaf.Web.Features.Library.Services;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Reference;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.State.Notifications;

namespace OneLoaf.Web.Features.Library.State;

/// <summary>Publication page (US-40–42, LR-11): the snapshot, reactions and comments; counts always come from the API.</summary>
[FeatureState(Name = "Publication")]
public sealed record PublicationState(
    Guid? Id,
    Loadable<PublishedRecipeDto> Publication,
    Loadable<PagedList<CommentDto>> Comments,
    string? Running)
{
    private PublicationState()
        : this(null, Loadable<PublishedRecipeDto>.Idle, Loadable<PagedList<CommentDto>>.Idle, null)
    {
    }

    /// <summary>The own ingredients, loaded when the recipe is about to be saved; null before that.</summary>
    public IReadOnlyList<IngredientDto>? MyIngredients { get; init; }

    /// <summary>Why the own ingredients could not be loaded; null otherwise.</summary>
    public ApiError? MyIngredientsError { get; init; }

    /// <summary>Names of the stage types by code; empty until the reference data is loaded.</summary>
    public IReadOnlyDictionary<string, string> StageTypes { get; init; } = new Dictionary<string, string>();
}

/// <summary>Intent: open a publication.</summary>
public sealed record OpenPublication(Guid Id);

/// <summary>Result: names of the stage types.</summary>
public sealed record PublicationStageTypesLoaded(IReadOnlyDictionary<string, string> StageTypes);

/// <summary>Result: publication.</summary>
public sealed record PublicationLoaded(Guid Id, Loadable<PublishedRecipeDto> Publication);

/// <summary>Result: comments (first page, or the next one appended when <paramref name="Append"/>).</summary>
public sealed record CommentsLoaded(Guid Id, Loadable<PagedList<CommentDto>> Comments);

/// <summary>Intent: next page of comments.</summary>
public sealed record LoadMoreComments;

/// <summary>Intent: add a comment.</summary>
public sealed record AddComment(string Body);

/// <summary>Result: comment added.</summary>
public sealed record CommentAdded(Guid PublicationId, CommentDto Comment);

/// <summary>Intent: remove an own comment.</summary>
public sealed record RemoveComment(Guid CommentId);

/// <summary>Intent: set (or with null remove) the own reaction.</summary>
public sealed record SetReaction(string? Reaction);

/// <summary>Intent: load the own ingredients, to match them to those of the recipe before it is saved.</summary>
public sealed record PrepareCopy;

/// <summary>Result: the own ingredients.</summary>
public sealed record CopyIngredientsLoaded(IReadOnlyList<IngredientDto> Ingredients);

/// <summary>Result: the own ingredients could not be loaded.</summary>
public sealed record CopyIngredientsFailed(ApiError Error);

/// <summary>Intent: save the recipe to the own recipes with the chosen ingredients.</summary>
public sealed record CopyPublication(CopyPublicationRequest Request);

/// <summary>Intent: report the publication or one of its comments.</summary>
public sealed record ReportContent(string Reason, Guid? CommentId);

/// <summary>Result: report sent.</summary>
public sealed record ContentReported(Guid PublicationId);

/// <summary>Intent: unpublish (author only).</summary>
public sealed record UnpublishPublication;

/// <summary>Result: unpublished; the page returns to the library.</summary>
public sealed record PublicationUnpublished(Guid Id);

/// <summary>Result: a command of a publication finished (successfully or not) — <see cref="Error"/> tells which.</summary>
public sealed record PublicationCommandDone(Guid? PublicationId, string Command, ApiError? Error);

/// <summary>Reducers of <see cref="PublicationState"/>.</summary>
public static class PublicationReducers
{
    /// <summary>Opening another publication starts empty; the same one reloads in place.</summary>
    [ReducerMethod]
    public static PublicationState OnOpen(PublicationState state, OpenPublication action) =>
        state.Id == action.Id
            ? state with { Publication = state.Publication.Reload(), Comments = state.Comments.Reload() }
            : new PublicationState(action.Id, new Loadable<PublishedRecipeDto>.Loading(null), new Loadable<PagedList<CommentDto>>.Loading(null), null)
            {
                StageTypes = state.StageTypes,
            };

    /// <summary>Stage type names.</summary>
    [ReducerMethod]
    public static PublicationState OnStageTypes(PublicationState state, PublicationStageTypesLoaded action) =>
        state with { StageTypes = action.StageTypes };

    /// <summary>Publication.</summary>
    [ReducerMethod]
    public static PublicationState OnLoaded(PublicationState state, PublicationLoaded action) =>
        action.Id == state.Id ? state with { Publication = action.Publication } : state;

    /// <summary>Comments.</summary>
    [ReducerMethod]
    public static PublicationState OnComments(PublicationState state, CommentsLoaded action) =>
        action.Id == state.Id ? state with { Comments = action.Comments, Running = state.Running == nameof(LoadMoreComments) ? null : state.Running } : state;

    /// <summary>Commands mark what is running.</summary>
    [ReducerMethod(typeof(LoadMoreComments))]
    public static PublicationState OnMore(PublicationState state) => state with { Running = nameof(LoadMoreComments) };

    /// <summary>Adding a comment.</summary>
    [ReducerMethod(typeof(AddComment))]
    public static PublicationState OnAdd(PublicationState state) => state with { Running = nameof(AddComment) };

    /// <summary>Removing a comment.</summary>
    [ReducerMethod(typeof(RemoveComment))]
    public static PublicationState OnRemove(PublicationState state) => state with { Running = nameof(RemoveComment) };

    /// <summary>Reacting.</summary>
    [ReducerMethod(typeof(SetReaction))]
    public static PublicationState OnReact(PublicationState state) => state with { Running = nameof(SetReaction) };

    /// <summary>The own ingredients arrived for the matching dialog.</summary>
    [ReducerMethod]
    public static PublicationState OnCopyIngredients(PublicationState state, CopyIngredientsLoaded action) =>
        state with { MyIngredients = action.Ingredients, MyIngredientsError = null };

    /// <summary>The own ingredients could not be loaded: the dialog says why and offers to retry.</summary>
    [ReducerMethod]
    public static PublicationState OnCopyIngredientsFailed(PublicationState state, CopyIngredientsFailed action) =>
        state with { MyIngredients = null, MyIngredientsError = action.Error };

    /// <summary>The dialog opens again: the own ingredients are loaded afresh.</summary>
    [ReducerMethod(typeof(PrepareCopy))]
    public static PublicationState OnPrepareCopy(PublicationState state) => state with { MyIngredients = null, MyIngredientsError = null };

    /// <summary>Copying.</summary>
    [ReducerMethod(typeof(CopyPublication))]
    public static PublicationState OnCopy(PublicationState state) => state with { Running = nameof(CopyPublication) };

    /// <summary>Reporting.</summary>
    [ReducerMethod(typeof(ReportContent))]
    public static PublicationState OnReport(PublicationState state) => state with { Running = nameof(ReportContent) };

    /// <summary>Unpublishing.</summary>
    [ReducerMethod(typeof(UnpublishPublication))]
    public static PublicationState OnUnpublish(PublicationState state) => state with { Running = nameof(UnpublishPublication) };

    /// <summary>A command of the shown publication finished.</summary>
    [ReducerMethod]
    public static PublicationState OnDone(PublicationState state, PublicationCommandDone action) =>
        action.PublicationId == state.Id ? state with { Running = null } : state;

    /// <summary>The new comment goes on top; the count is reloaded from the API with the publication.</summary>
    [ReducerMethod]
    public static PublicationState OnCommentAdded(PublicationState state, CommentAdded action) =>
        action.PublicationId == state.Id && state.Comments.Value is { } comments
            ? state with { Comments = new Loadable<PagedList<CommentDto>>.Loaded(comments with { Items = comments.Items.Insert(0, action.Comment) }) }
            : state;

    /// <summary>The library list shows the change after a reload.</summary>
    [ReducerMethod(typeof(PublicationUnpublished))]
    public static LibraryState ListAfterUnpublish(LibraryState state) => state with { List = Loadable<PagedList<LibraryItemDto>>.Idle };
}

/// <summary>Side effects of the publication page.</summary>
public sealed class PublicationEffects(ILibraryApi api, IReferenceApi reference, IState<PublicationState> state)
{
    /// <summary>Publication and comments in parallel.</summary>
    [EffectMethod]
    public async Task HandleOpen(OpenPublication action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var comments = api.ListCommentsAsync(action.Id, 1);
        var stageTypes = state.Value.StageTypes.Count == 0 ? reference.GetStageTypesAsync() : null;
        dispatcher.Dispatch(new PublicationLoaded(action.Id, (await api.GetAsync(action.Id)).ToLoadable()));
        dispatcher.Dispatch(new CommentsLoaded(action.Id, ToComments(await comments, null)));
        if (stageTypes is not null && await stageTypes is ApiResult<IReadOnlyList<StageTypeDto>>.Success { Value: var types })
        {
            dispatcher.Dispatch(new PublicationStageTypesLoaded(types.ToDictionary(t => t.Code, t => t.Name)));
        }
    }

    /// <summary>Next page of comments.</summary>
    [EffectMethod(typeof(LoadMoreComments))]
    public async Task HandleMore(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value is not { Id: { } id, Comments.Value: { HasMore: true } comments })
        {
            dispatcher.Dispatch(new PublicationCommandDone(state.Value.Id, nameof(LoadMoreComments), null));
            return;
        }

        var more = await api.ListCommentsAsync(id, comments.Page + 1);
        if (more is ApiResult<PagedResult<CommentDto>>.Failure { Error: var error })
        {
            dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
        }

        dispatcher.Dispatch(new CommentsLoaded(id, ToComments(more, comments)));
    }

    /// <summary>Adds a comment.</summary>
    [EffectMethod]
    public async Task HandleAdd(AddComment action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value.Id is not { } id)
        {
            dispatcher.Dispatch(new PublicationCommandDone(null, nameof(AddComment), null));
            return;
        }

        switch (await api.AddCommentAsync(id, action.Body))
        {
            case ApiResult<CommentDto>.Success { Value: var comment }:
                dispatcher.Dispatch(new CommentAdded(id, comment));
                dispatcher.Dispatch(new PublicationCommandDone(id, nameof(AddComment), null));
                await ReloadPublication(id, dispatcher);
                break;
            case ApiResult<CommentDto>.Failure { Error: var error }:
                dispatcher.Dispatch(new PublicationCommandDone(id, nameof(AddComment), error));
                break;
        }
    }

    /// <summary>Removes an own comment and reloads the comments.</summary>
    [EffectMethod]
    public async Task HandleRemove(RemoveComment action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value.Id is not { } id)
        {
            dispatcher.Dispatch(new PublicationCommandDone(null, nameof(RemoveComment), null));
            return;
        }

        if (await api.RemoveCommentAsync(id, action.CommentId) is ApiResult.Failure { Error: var error })
        {
            dispatcher.Dispatch(new PublicationCommandDone(id, nameof(RemoveComment), error));
            dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
            return;
        }

        dispatcher.Dispatch(new PublicationCommandDone(id, nameof(RemoveComment), null));
        if (state.Value.Id == id)
        {
            dispatcher.Dispatch(new OpenPublication(id));
        }
    }

    /// <summary>Sets the reaction; the counts are reloaded from the API.</summary>
    [EffectMethod]
    public async Task HandleReact(SetReaction action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value.Id is not { } id)
        {
            dispatcher.Dispatch(new PublicationCommandDone(null, nameof(SetReaction), null));
            return;
        }

        var result = await api.SetReactionAsync(id, action.Reaction);
        if (result is ApiResult.Failure { Error: var error })
        {
            dispatcher.Dispatch(new PublicationCommandDone(id, nameof(SetReaction), error));
            dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
            return;
        }

        await ReloadPublication(id, dispatcher);
        dispatcher.Dispatch(new PublicationCommandDone(id, nameof(SetReaction), null));
    }

    /// <summary>Loads the own ingredients for the matching dialog.</summary>
    [EffectMethod(typeof(PrepareCopy))]
    public async Task HandlePrepareCopy(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.ListIngredientsAsync())
        {
            case ApiResult<IReadOnlyList<IngredientDto>>.Success { Value: var ingredients }:
                dispatcher.Dispatch(new CopyIngredientsLoaded(ingredients));
                break;
            case ApiResult<IReadOnlyList<IngredientDto>>.Failure { Error: var error }:
                dispatcher.Dispatch(new CopyIngredientsFailed(error));
                break;
        }
    }

    /// <summary>Saves the recipe to the user's recipes.</summary>
    [EffectMethod]
    public async Task HandleCopy(CopyPublication action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value.Id is not { } id)
        {
            dispatcher.Dispatch(new PublicationCommandDone(null, nameof(CopyPublication), null));
            return;
        }

        switch (await api.CopyAsync(id, action.Request))
        {
            case ApiResult<RecipeDto>.Success { Value: var recipe }:
                dispatcher.Dispatch(new PublicationCommandDone(id, nameof(CopyPublication), null));
                dispatcher.Dispatch(new ShowToast(Toast.Success(L.T("{0} saved to your recipes", recipe.Title), L.T("Open"), $"recipes/{recipe.Id}")));
                dispatcher.Dispatch(new RecipesChanged());
                break;
            case ApiResult<RecipeDto>.Failure { Error: var error }:
                dispatcher.Dispatch(new PublicationCommandDone(id, nameof(CopyPublication), error));
                break;
        }
    }

    /// <summary>Reports the publication or a comment.</summary>
    [EffectMethod]
    public async Task HandleReport(ReportContent action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value.Id is not { } id)
        {
            dispatcher.Dispatch(new PublicationCommandDone(null, nameof(ReportContent), null));
            return;
        }

        switch (await api.ReportAsync(id, new ReportRequest(action.Reason, action.CommentId)))
        {
            case ApiResult<ReportCreatedResponse>.Success:
                dispatcher.Dispatch(new PublicationCommandDone(id, nameof(ReportContent), null));
                dispatcher.Dispatch(new ContentReported(id));
                dispatcher.Dispatch(new ShowToast(Toast.Success(L.T("Thanks, a moderator will look at it"))));
                break;
            case ApiResult<ReportCreatedResponse>.Failure { Error: var error }:
                dispatcher.Dispatch(new PublicationCommandDone(id, nameof(ReportContent), error));
                break;
        }
    }

    /// <summary>Unpublishes (author only).</summary>
    [EffectMethod(typeof(UnpublishPublication))]
    public async Task HandleUnpublish(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (state.Value.Id is not { } id)
        {
            dispatcher.Dispatch(new PublicationCommandDone(null, nameof(UnpublishPublication), null));
            return;
        }

        if (await api.UnpublishAsync(id) is ApiResult.Failure { Error: var error })
        {
            dispatcher.Dispatch(new PublicationCommandDone(id, nameof(UnpublishPublication), error));
            dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
            return;
        }

        dispatcher.Dispatch(new PublicationCommandDone(id, nameof(UnpublishPublication), null));
        dispatcher.Dispatch(new ShowToast(Toast.Info(L.T("Removed from the library"))));
        dispatcher.Dispatch(new PublicationUnpublished(id));
    }

    private async Task ReloadPublication(Guid id, IDispatcher dispatcher)
    {
        if (await api.GetAsync(id) is ApiResult<PublishedRecipeDto>.Success { Value: var publication })
        {
            dispatcher.Dispatch(new PublicationLoaded(id, new Loadable<PublishedRecipeDto>.Loaded(publication)));
        }
    }

    private static Loadable<PagedList<CommentDto>> ToComments(ApiResult<PagedResult<CommentDto>> result, PagedList<CommentDto>? previous) => result switch
    {
        ApiResult<PagedResult<CommentDto>>.Success { Value: var page } =>
            new Loadable<PagedList<CommentDto>>.Loaded(previous is null ? PagedList.From(page) : previous.Append(page)),
        ApiResult<PagedResult<CommentDto>>.Failure { Error: var error } when previous is null => new Loadable<PagedList<CommentDto>>.Failed(error),
        _ => new Loadable<PagedList<CommentDto>>.Loaded(previous!),
    };
}
