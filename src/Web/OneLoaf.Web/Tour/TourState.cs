using System.Globalization;
using Fluxor;
using Microsoft.AspNetCore.Components;
using OneLoaf.Web.Features.Recipes.Services;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Assistant;
using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.Tour;

/// <summary>Where the tour is.</summary>
public enum TourStatus
{
    /// <summary>Not shown.</summary>
    Hidden,

    /// <summary>The assistant offers the tour.</summary>
    Offer,

    /// <summary>A step is shown.</summary>
    Running,

    /// <summary>Folded to a pill; the page is free to use.</summary>
    Paused,
}

/// <summary>Which tour the baker chose.</summary>
public enum TourBranch
{
    /// <summary>Five steps about the app.</summary>
    Basic,

    /// <summary>Seven steps: the basics of starters and proofing are added.</summary>
    Sourdough,
}

/// <summary>Tour slice: the step shown and the question asked on it.</summary>
[FeatureState(Name = "Tour")]
public sealed record TourState(TourStatus Status, TourBranch Branch, int Index)
{
    private TourState()
        : this(TourStatus.Hidden, TourBranch.Basic, 0)
    {
    }

    /// <summary>The baker's first recipe was looked up; <see cref="RecipeId"/> is null when there is none.</summary>
    public bool RecipeResolved { get; init; }

    /// <summary>Recipe the recipe steps open.</summary>
    public Guid? RecipeId { get; init; }

    /// <summary>The page of the step is open and its elements are highlighted.</summary>
    public bool Ready { get; init; }

    /// <summary>The question asked on this step.</summary>
    public string? Question { get; init; }

    /// <summary>The assistant is answering.</summary>
    public bool Asking { get; init; }

    /// <summary>The answer.</summary>
    public string? Answer { get; init; }

    /// <summary>Why no answer came.</summary>
    public ApiError? AnswerError { get; init; }

    /// <summary>The daily number of questions, set when it is used up.</summary>
    public int? UsedUpLimit { get; init; }

    /// <summary>Steps of the chosen tour.</summary>
    public IReadOnlyList<TourStep> Steps => TourScript.Steps(Branch, RecipeId);

    /// <summary>Text kept in <c>localStorage</c>: the status, the branch and the step.</summary>
    public string Progress => Status switch
    {
        TourStatus.Offer => "offer",
        TourStatus.Running or TourStatus.Paused => string.Create(CultureInfo.InvariantCulture, $"paused|{Branch}|{Index}"),
        _ => "done",
    };
}

/// <summary>Intent: read the stored progress when the app shell appears.</summary>
public sealed record RestoreTour;

/// <summary>The stored progress.</summary>
public sealed record TourRestored(string Progress);

/// <summary>Intent: let the assistant offer the tour (after registration).</summary>
public sealed record OfferTour;

/// <summary>Intent: start the tour from its first step.</summary>
public sealed record StartTour(TourBranch Branch);

/// <summary>The baker's first recipe, or null.</summary>
public sealed record TourRecipeResolved(Guid? RecipeId);

/// <summary>Today's usage of the assistant.</summary>
public sealed record TourUsageLoaded(UsageDto Usage);

/// <summary>Intent: show a step.</summary>
public sealed record GoToTourStep(int Index);

/// <summary>The elements of the step are on the screen.</summary>
public sealed record TourStepShown;

/// <summary>Intent: fold the tour to a pill.</summary>
public sealed record PauseTour;

/// <summary>Intent: return to the step the tour was paused on.</summary>
public sealed record ResumeTour;

/// <summary>Intent: close the tour or decline the offer.</summary>
public sealed record EndTour;

/// <summary>Intent: ask the assistant about the current screen.</summary>
public sealed record AskTourQuestion(string Question);

/// <summary>The assistant answered.</summary>
public sealed record TourQuestionAnswered(string Answer);

/// <summary>No answer came.</summary>
public sealed record TourQuestionFailed(ApiError Error);

/// <summary>Pure reducers of <see cref="TourState"/>.</summary>
public static class TourReducers
{
    /// <summary>Stored progress, unless the tour is already on the screen.</summary>
    [ReducerMethod]
    public static TourState OnRestored(TourState state, TourRestored action)
    {
        if (state.Status != TourStatus.Hidden)
        {
            return state;
        }

        var parts = action.Progress.Split('|');
        if (parts[0] == "offer")
        {
            return state with { Status = TourStatus.Offer };
        }

        if (parts is ["paused", var branch, var index] && Enum.TryParse<TourBranch>(branch, out var parsed)
            && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var step) && step < TourScript.Count(parsed))
        {
            return state with { Status = TourStatus.Paused, Branch = parsed, Index = step };
        }

        return state;
    }

    /// <summary>Offer.</summary>
    [ReducerMethod(typeof(OfferTour))]
    public static TourState OnOffer(TourState state) => state with { Status = TourStatus.Offer };

    /// <summary>First step.</summary>
    [ReducerMethod]
    public static TourState OnStart(TourState state, StartTour action) =>
        Step(state with { Status = TourStatus.Running, Branch = action.Branch }, 0);

    /// <summary>First recipe.</summary>
    [ReducerMethod]
    public static TourState OnRecipeResolved(TourState state, TourRecipeResolved action) =>
        state with { RecipeResolved = true, RecipeId = action.RecipeId };

    /// <summary>Daily limit.</summary>
    [ReducerMethod]
    public static TourState OnUsageLoaded(TourState state, TourUsageLoaded action) =>
        state with { UsedUpLimit = action.Usage.Requests >= action.Usage.RequestLimit ? action.Usage.RequestLimit : null };

    /// <summary>Another step.</summary>
    [ReducerMethod]
    public static TourState OnGoTo(TourState state, GoToTourStep action) =>
        action.Index < 0 || action.Index >= TourScript.Count(state.Branch) ? state : Step(state, action.Index);

    /// <summary>Highlighted.</summary>
    [ReducerMethod(typeof(TourStepShown))]
    public static TourState OnShown(TourState state) => state with { Ready = true };

    /// <summary>Paused.</summary>
    [ReducerMethod(typeof(PauseTour))]
    public static TourState OnPause(TourState state) =>
        state.Status == TourStatus.Running ? state with { Status = TourStatus.Paused } : state;

    /// <summary>Resumed on the same step.</summary>
    [ReducerMethod(typeof(ResumeTour))]
    public static TourState OnResume(TourState state) =>
        state.Status == TourStatus.Paused ? state with { Status = TourStatus.Running, Ready = false } : state;

    /// <summary>Closed.</summary>
    [ReducerMethod(typeof(EndTour))]
    public static TourState OnEnd(TourState state) => Step(state with { Status = TourStatus.Hidden }, 0);

    /// <summary>Question sent.</summary>
    [ReducerMethod]
    public static TourState OnAsk(TourState state, AskTourQuestion action) =>
        state with { Question = action.Question, Asking = true, Answer = null, AnswerError = null };

    /// <summary>Answer.</summary>
    [ReducerMethod]
    public static TourState OnAnswered(TourState state, TourQuestionAnswered action) =>
        state with { Asking = false, Answer = action.Answer };

    /// <summary>No answer.</summary>
    [ReducerMethod]
    public static TourState OnFailed(TourState state, TourQuestionFailed action) =>
        state with { Asking = false, AnswerError = action.Error };

    private static TourState Step(TourState state, int index) =>
        state with { Index = index, Ready = false, Question = null, Asking = false, Answer = null, AnswerError = null };
}

/// <summary>Side effects of the tour: stored progress, the page of a step, the questions.</summary>
public sealed class TourEffects(
    IState<TourState> state, TourBridge bridge, ITourApi api, IRecipesApi recipes, NavigationManager navigation)
{
    /// <summary>Reads the stored progress.</summary>
    [EffectMethod(typeof(RestoreTour))]
    public async Task HandleRestore(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        dispatcher.Dispatch(new TourRestored(await bridge.ReadAsync()));
    }

    /// <summary>Keeps the offer for the first sign-in on this device.</summary>
    [EffectMethod(typeof(OfferTour))]
    public Task HandleOffer(IDispatcher dispatcher) => bridge.WriteAsync(state.Value.Progress);

    /// <summary>Looks up what the tour needs, then opens the first step.</summary>
    [EffectMethod(typeof(StartTour))]
    public async Task HandleStart(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        await PrepareAsync(dispatcher);
        await OpenAsync();
    }

    /// <summary>Opens the page of the step.</summary>
    [EffectMethod(typeof(GoToTourStep))]
    public Task HandleGoTo(IDispatcher dispatcher) => OpenAsync();

    /// <summary>Returns to the page of the paused step.</summary>
    [EffectMethod(typeof(ResumeTour))]
    public async Task HandleResume(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        await PrepareAsync(dispatcher);
        await OpenAsync();
    }

    /// <summary>Stores the pause.</summary>
    [EffectMethod(typeof(PauseTour))]
    public Task HandlePause(IDispatcher dispatcher) => bridge.WriteAsync(state.Value.Progress);

    /// <summary>Stores that the tour is over, so it is not offered again.</summary>
    [EffectMethod(typeof(EndTour))]
    public Task HandleEnd(IDispatcher dispatcher) => bridge.WriteAsync(state.Value.Progress);

    /// <summary>Asks the assistant; a 429 with the daily limit used up switches the question field off.</summary>
    [EffectMethod]
    public async Task HandleAsk(AskTourQuestion action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var current = state.Value;
        var result = await api.AskAsync(action.Question, current.Steps[current.Index].Screen);
        switch (result)
        {
            case ApiResult<TourAnswerDto>.Success { Value: var answer }:
                dispatcher.Dispatch(new TourQuestionAnswered(answer.Answer));
                break;
            case ApiResult<TourAnswerDto>.Failure { Error: var error }:
                if (error.Kind == ApiErrorKind.RateLimited && await api.GetUsageAsync() is ApiResult<UsageDto>.Success { Value: var usage })
                {
                    dispatcher.Dispatch(new TourUsageLoaded(usage));
                }

                dispatcher.Dispatch(new TourQuestionFailed(error));
                break;
        }
    }

    private async Task PrepareAsync(IDispatcher dispatcher)
    {
        if (!state.Value.RecipeResolved)
        {
            var list = await recipes.ListAsync(RecipeQuery.None, 1);
            dispatcher.Dispatch(new TourRecipeResolved(
                list is ApiResult<PagedResult<RecipeSummaryDto>>.Success { Value.Items: [var first, ..] } ? first.Id : null));
        }

        if (await api.GetUsageAsync() is ApiResult<UsageDto>.Success { Value: var usage })
        {
            dispatcher.Dispatch(new TourUsageLoaded(usage));
        }
    }

    private async Task OpenAsync()
    {
        var current = state.Value;
        if (current.Status != TourStatus.Running)
        {
            return;
        }

        await bridge.WriteAsync(current.Progress);
        var route = current.Steps[current.Index].Route;
        var path = navigation.ToBaseRelativePath(navigation.Uri).Split('?', '#')[0].TrimEnd('/');
        if (route is not null && !string.Equals(path, route, StringComparison.OrdinalIgnoreCase))
        {
            navigation.NavigateTo(route);
        }
    }
}
