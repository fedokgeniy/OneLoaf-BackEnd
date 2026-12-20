using Microsoft.Extensions.DependencyInjection;
using OneLoaf.Web.Features.Recipes.Services;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Assistant;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Tour;
using OneLoaf.Web.UnitTests.Recipes;

namespace OneLoaf.Web.UnitTests.Tour;

internal sealed class TourApiStub : ITourApi
{
    public const int Limit = 50;

    public List<(string Question, string Screen)> Questions { get; } = [];

    public bool LimitUsedUp { get; set; }

    public Task<ApiResult<TourAnswerDto>> AskAsync(string question, string screen, CancellationToken ct = default)
    {
        Questions.Add((question, screen));
        return Task.FromResult(LimitUsedUp
            ? ApiResult<TourAnswerDto>.Fail(ApiError.FromStatus(429))
            : ApiResult<TourAnswerDto>.Ok(new TourAnswerDto("Each stage has a shortest and a longest duration.")));
    }

    public Task<ApiResult<UsageDto>> GetUsageAsync(CancellationToken ct = default) =>
        Task.FromResult(ApiResult<UsageDto>.Ok(new UsageDto(new DateOnly(2026, 12, 20), LimitUsedUp ? Limit : 1, Limit, 0, 100_000, 0m)));
}

internal static class TourTestServices
{
    public static readonly Guid RecipeId = Guid.Parse("7f0c2a5e-1111-4222-8333-444455556666");

    public static IServiceCollection AddTour(this IServiceCollection services, ITourApi api, bool withRecipe = false)
    {
        services.AddScoped<TourBridge>();
        services.AddSingleton(api);
        services.AddSingleton<IRecipesApi>(new Recipes(withRecipe));
        return services;
    }

    private sealed class Recipes(bool withRecipe) : RecipesApiStub
    {
        public override Task<ApiResult<PagedResult<RecipeSummaryDto>>> ListAsync(RecipeQuery query, int page, CancellationToken ct = default)
        {
            IReadOnlyList<RecipeSummaryDto> items = withRecipe
                ? [new RecipeSummaryDto(RecipeId, "Country sourdough", null, 2, false, DateTimeOffset.UnixEpoch)]
                : [];
            return Task.FromResult(ApiResult<PagedResult<RecipeSummaryDto>>.Ok(new PagedResult<RecipeSummaryDto>(items, 1, 20, items.Count)));
        }
    }
}
