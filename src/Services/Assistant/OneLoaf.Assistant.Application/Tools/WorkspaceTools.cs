using System.Text.Json;
using OneLoaf.Assistant.Application.Claude;
using static OneLoaf.Assistant.Application.Tools.ToolInput;

namespace OneLoaf.Assistant.Application.Tools;

/// <summary><c>list_starters</c>.</summary>
public sealed class ListStartersTool(ICoreApiClient coreApi) : CoreApiTool(coreApi)
{
    /// <inheritdoc />
    public override ClaudeToolDefinition Definition { get; } = new(ToolNames.ListStarters,
        "The baker's starters with last feeding, next feeding and expected peak.", Schema(new { }));

    /// <inheritdoc />
    protected override string? BuildPath(JsonElement input, out string? problem)
    {
        problem = null;
        return $"{CoreApiRoutes.Starters}?pageSize=100";
    }
}

/// <summary><c>find_ingredients</c>.</summary>
public sealed class FindIngredientsTool(ICoreApiClient coreApi) : CoreApiTool(coreApi)
{
    private const int MaxResults = 10;

    /// <inheritdoc />
    public override ClaudeToolDefinition Definition { get; } = new(ToolNames.FindIngredients,
        "Finds the baker's ingredients by words of the name: id, unit, today's price and the stock. Use it to resolve an ingredient name to its id.",
        Schema(new { query = new { type = "string", description = "Words of the ingredient name." } }));

    /// <inheritdoc />
    protected override string? BuildPath(JsonElement input, out string? problem)
    {
        problem = null;
        var path = $"{CoreApiRoutes.Ingredients}?pageSize={MaxResults}";
        return GetString(input, "query") is { Length: > 0 } search ? $"{path}&search={Query(search)}" : path;
    }
}

/// <summary><c>get_ingredient_prices</c>.</summary>
public sealed class GetIngredientPricesTool(ICoreApiClient coreApi) : CoreApiTool(coreApi)
{
    /// <inheritdoc />
    public override ClaudeToolDefinition Definition { get; } = new(ToolNames.GetIngredientPrices,
        "Price history of an ingredient, newest first, with the change in percent.",
        Schema(new { ingredientId = new { type = "string", format = "uuid" } }, "ingredientId"));

    /// <inheritdoc />
    protected override string? BuildPath(JsonElement input, out string? problem)
    {
        problem = "ingredientId must be a UUID.";
        return TryGetGuid(input, "ingredientId", out var id) ? $"{CoreApiRoutes.Ingredients}/{id}/prices" : null;
    }
}

/// <summary><c>get_missing_data</c>.</summary>
public sealed class GetMissingDataTool(ICoreApiClient coreApi) : CoreApiTool(coreApi)
{
    /// <inheritdoc />
    public override ClaudeToolDefinition Definition { get; } = new(ToolNames.GetMissingData,
        "Data quality warnings: missing prices, recipes without ingredients or stages, overdue batches and starters.", Schema(new { }));

    /// <inheritdoc />
    protected override string? BuildPath(JsonElement input, out string? problem)
    {
        problem = null;
        return CoreApiRoutes.Warnings;
    }
}

/// <summary><c>get_bake_analysis_data</c>: record with feedback, the planned vs actual stage log and the comments of the batch (US-54).</summary>
public sealed class GetBakeAnalysisDataTool(ICoreApiClient coreApi) : IAssistantTool
{
    /// <inheritdoc />
    public ClaudeToolDefinition Definition { get; } = new(ToolNames.GetBakeAnalysisData,
        "A bake record (items, rating, comment), its stage log (planned vs actual times, deviations in minutes, temperatures) and the comments the baker wrote during the batch.",
        Schema(new { bakeRecordId = new { type = "string", format = "uuid" } }, "bakeRecordId"));

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(JsonElement input, ToolContext context, CancellationToken cancellationToken)
    {
        if (!TryGetGuid(input, "bakeRecordId", out var id))
        {
            return ToolResult.Error("bakeRecordId must be a UUID.");
        }

        var record = await coreApi.SendAsync(HttpMethod.Get, $"{CoreApiRoutes.BakeRecords}/{id}", null, cancellationToken);
        if (!record.IsSuccess)
        {
            return CoreApiTool.ToResult(record);
        }

        var log = await coreApi.SendAsync(HttpMethod.Get, $"{CoreApiRoutes.BakeRecords}/{id}/stage-log", null, cancellationToken);
        if (!log.IsSuccess)
        {
            return CoreApiTool.ToResult(log);
        }

        using var recordJson = JsonDocument.Parse(record.Body);
        using var logJson = JsonDocument.Parse(log.Body);
        var comments = await GetBatchCommentsAsync(recordJson.RootElement, cancellationToken);
        return new ToolResult(JsonSerializer.Serialize(
            new { record = recordJson.RootElement, stageLog = logJson.RootElement, batchComments = comments }), false);
    }

    private async Task<JsonElement> GetBatchCommentsAsync(JsonElement record, CancellationToken cancellationToken)
    {
        if (record.TryGetProperty("batchId", out var batchId) && batchId.ValueKind == JsonValueKind.String)
        {
            var batch = await coreApi.SendAsync(HttpMethod.Get, $"{CoreApiRoutes.Batches}/{batchId.GetString()}", null, cancellationToken);
            if (batch.IsSuccess)
            {
                using var batchJson = JsonDocument.Parse(batch.Body);
                if (batchJson.RootElement.TryGetProperty("comments", out var comments) && comments.ValueKind == JsonValueKind.Array)
                {
                    return JsonSerializer.SerializeToElement(comments.EnumerateArray()
                        .Select(c => new { text = c.GetProperty("text").GetString(), writtenAt = c.GetProperty("createdAt").GetString() }));
                }
            }
        }

        return JsonSerializer.SerializeToElement(Array.Empty<object>());
    }
}
