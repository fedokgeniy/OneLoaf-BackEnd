using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Assistant;

namespace OneLoaf.Web.Tour;

/// <summary>Calls of the tour to the Assistant service.</summary>
public interface ITourApi
{
    /// <summary><c>POST tour/questions</c>: 503 when the model is unavailable, 429 over the daily limit.</summary>
    Task<ApiResult<TourAnswerDto>> AskAsync(string question, string screen, CancellationToken ct = default);

    /// <summary><c>GET usage/me</c>.</summary>
    Task<ApiResult<UsageDto>> GetUsageAsync(CancellationToken ct = default);
}

/// <inheritdoc />
public sealed class TourApi(ApiClientFactory api) : ITourApi
{
    /// <inheritdoc />
    public Task<ApiResult<TourAnswerDto>> AskAsync(string question, string screen, CancellationToken ct = default) =>
        api.Assistant.PostAsync<TourQuestionRequest, TourAnswerDto>("api/v1/tour/questions", new TourQuestionRequest(question, screen), ct);

    /// <inheritdoc />
    public Task<ApiResult<UsageDto>> GetUsageAsync(CancellationToken ct = default) =>
        api.Assistant.GetAsync<UsageDto>("api/v1/usage/me", ct);
}
