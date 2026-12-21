using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OneLoaf.Assistant.Application.Budget;
using OneLoaf.Assistant.Application.Claude;
using OneLoaf.Assistant.Application.Tools;
using OneLoaf.Assistant.Application.Verification;
using OneLoaf.Domain;
using OneLoaf.SharedKernel.Exceptions;
using OneLoaf.SharedKernel.Security;

namespace OneLoaf.Assistant.Application.Chat;

/// <summary>
/// The conversation loop (US-34 - US-38): Claude chooses tools, the tools call the Core API with the baker's token,
/// numbers in the final answer are checked against the tool results, and nothing is saved without confirmation.
/// </summary>
public sealed partial class ChatService(
    IConversationRepository conversations,
    IClaudeClient claude,
    ToolRegistry tools,
    ICoreApiClient coreApi,
    IPendingActionStore pendingActions,
    UsageGuard usageGuard,
    AssistantOptions options,
    TimeProvider timeProvider,
    ICurrentUser currentUser,
    IAssistantTelemetry telemetry,
    ILogger<ChatService> logger)
{
    /// <summary>Message for a missing conversation.</summary>
    public const string NotFoundMessage = "The conversation was not found.";

    /// <summary>Message for a proposal that is unknown, expired, used or of another user.</summary>
    public const string ActionGoneMessage = "The proposal has expired or was already used.";

    private const int TitleLength = 60;
    private static readonly System.Text.CompositeFormat NumberCorrectionFormat = System.Text.CompositeFormat.Parse(Prompts.NumberCorrection);

    /// <summary>Conversations of the current user.</summary>
    public Task<IReadOnlyList<ConversationDto>> ListAsync(CancellationToken cancellationToken) =>
        conversations.ListAsync(currentUser.Id, cancellationToken);

    /// <summary>Starts a conversation.</summary>
    public Task<ConversationDto> CreateAsync(CreateConversationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return conversations.CreateAsync(currentUser.Id, string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim(), cancellationToken);
    }

    /// <summary>Deletes a conversation and its messages.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await conversations.DeleteAsync(currentUser.Id, id, cancellationToken))
        {
            throw new NotFoundException(NotFoundMessage);
        }
    }

    /// <summary>Messages of a conversation.</summary>
    public async Task<IReadOnlyList<MessageDto>> GetMessagesAsync(Guid id, MessageListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await EnsureOwnedAsync(id, cancellationToken);
        return await conversations.GetMessagesAsync(id, query.IncludeTools, cancellationToken);
    }

    /// <summary>Handles one message of the baker.</summary>
    public async Task<ChatReplyDto> SendAsync(Guid id, SendMessageRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureOwnedAsync(id, cancellationToken);
        await usageGuard.EnsureAllowedAsync(cancellationToken);

        var history = await conversations.GetMessagesAsync(id, includeTools: false, cancellationToken);
        var prepared = MessagePreprocessor.Prepare(request.Content);
        var content = prepared.Text;
        telemetry.MessageReceived(prepared.Language, prepared.Suspicious);
        if (prepared.Suspicious)
        {
            LogSuspicious(logger, id, currentUser.Id);
        }

        await conversations.AddMessageAsync(id, new NewMessage(ChatRole.User, content), cancellationToken);
        await conversations.SetTitleIfEmptyAsync(id, content.Length <= TitleLength ? content : content[..TitleLength], cancellationToken);

        var zone = await GetTimeZoneAsync(cancellationToken);
        var messages = history.TakeLast(options.HistoryWindow)
            .Where(m => m.Content.Length > 0)
            .SkipWhile(m => m.Role != ChatRole.User)
            .Select(m => m.Role == ChatRole.User
                ? ClaudeMessage.Text(ClaudeRole.User, MessagePreprocessor.Wrap(m.Content))
                : ClaudeMessage.Text(ClaudeRole.Assistant, m.Content))
            .Append(ClaudeMessage.Text(ClaudeRole.User, MessagePreprocessor.Wrap(content)))
            .ToList();

        var turn = new Turn(new ToolContext(currentUser.Id, id)) { TimeZone = zone };
        var culture = NumberBinder.CultureFor(prepared.Language);
        var context = Prompts.Context(timeProvider.GetUtcNow(), zone, MessagePreprocessor.LanguageName(prepared.Language));
        var claudeRequest = new ClaudeRequest(Prompts.System, context, tools.Definitions, messages);
        string answer;
        IReadOnlyList<string> unverified;
        int references;
        try
        {
            var draft = await RunLoopAsync(claudeRequest, messages, turn, cancellationToken);

            // Numbers the model was given: the baker's messages and the context (today's date, the time, the UTC offset).
            var userTexts = history.Where(m => m.Role == ChatRole.User).Select(m => m.Content).Append(content).Append(context).ToList();
            var (bound, check) = BindAndVerify(draft, turn, userTexts, zone, culture);
            if (bound.Broken.Count > 0 || bound.Empty.Count > 0 || !check.IsValid)
            {
                LogCorrection(logger, id, check.Unverified, bound.Broken, bound.Empty);
                messages.Add(ClaudeMessage.Text(ClaudeRole.Assistant, draft));
                messages.Add(ClaudeMessage.Text(ClaudeRole.User, string.Format(CultureInfo.InvariantCulture, NumberCorrectionFormat,
                    Listed(check.Unverified), Listed(bound.Broken), Listed(bound.Empty))));
                draft = await RunLoopAsync(claudeRequest, messages, turn, cancellationToken);
                (bound, check) = BindAndVerify(draft, turn, userTexts, zone, culture);
            }

            answer = bound.Text;
            references = bound.Bound;
            unverified = [.. bound.Broken, .. check.Unverified];
            if (unverified.Count > 0)
            {
                LogUnverified(logger, id, unverified.Count);
            }
        }
        catch
        {
            if (turn.TotalTokens > 0)
            {
                await usageGuard.RecordAsync(turn.TotalTokens, turn.CostUsd, CancellationToken.None);
            }

            throw;
        }

        // The first answer of a conversation says that an AI is answering, whether or not the model remembered to.
        if (!history.Any(m => m.Role == ChatRole.Assistant) && !AiMentionRegex().IsMatch(answer))
        {
            answer = $"{(prepared.Language == "ru" ? Prompts.AiNoticeRussian : Prompts.AiNotice)} {answer}";
        }

        var cost = turn.CostUsd;
        var stored = await conversations.AddMessageAsync(id,
            new NewMessage(ChatRole.Assistant, answer, InputTokens: turn.InputTokens, OutputTokens: turn.OutputTokens), cancellationToken);
        await usageGuard.RecordAsync(turn.TotalTokens, cost, cancellationToken);
        LogTurn(logger, id, turn.ToolCalls.Count, references, turn.InputTokens, turn.OutputTokens);

        return new ChatReplyDto(stored, turn.Context.PendingAction, turn.ToolCalls,
            turn.ToolCalls.Count == 0 ? Prompts.AdviceDisclaimer : null, unverified,
            new TurnUsageDto(turn.InputTokens, turn.OutputTokens, cost));
    }

    /// <summary>
    /// Saves the proposal through the Core API (US-34): a batch with source = assistant, or a recipe together with
    /// the ingredients the baker does not have yet.
    /// </summary>
    public async Task<ConfirmActionResponse> ConfirmAsync(Guid conversationId, Guid actionId, CancellationToken cancellationToken)
    {
        var action = await GetOwnActionAsync(conversationId, actionId, cancellationToken);
        if (!await pendingActions.DeleteAsync(actionId, cancellationToken))
        {
            throw new ConflictException(ActionGoneMessage);
        }

        var isRecipe = action.Kind == PendingActionKinds.CreateRecipe;
        using var payload = JsonDocument.Parse(action.Payload);
        var response = await coreApi.SendAsync(HttpMethod.Post, isRecipe ? CoreApiRoutes.RecipeDrafts : CoreApiRoutes.Batches,
            payload.RootElement, cancellationToken);
        if (!response.IsSuccess)
        {
            throw new ConflictException(CoreApiTool.ProblemText(response));
        }

        using var created = JsonDocument.Parse(response.Body);
        var id = (isRecipe ? created.RootElement.GetProperty("recipe") : created.RootElement).GetProperty("id").GetGuid();
        await conversations.AddMessageAsync(conversationId,
            new NewMessage(ChatRole.Assistant, isRecipe ? Prompts.RecipeSavedMessage : Prompts.BatchSavedMessage), cancellationToken);
        LogConfirmed(logger, action.Kind, id, currentUser.Id);
        return isRecipe ? new ConfirmActionResponse(null, id) : new ConfirmActionResponse(id);
    }

    /// <summary>Discards a proposal; nothing is saved (UC-01 alternative flow A2).</summary>
    public async Task DeclineAsync(Guid conversationId, Guid actionId, CancellationToken cancellationToken)
    {
        await GetOwnActionAsync(conversationId, actionId, cancellationToken);
        await pendingActions.DeleteAsync(actionId, cancellationToken);
    }

    /// <summary>
    /// Runs Claude with tools until it answers or the round limit is reached; returns the final text. Tool calls and
    /// their results are appended to <paramref name="messages"/>, so a later request still carries them.
    /// </summary>
    internal async Task<string> RunLoopAsync(ClaudeRequest request, List<ClaudeMessage> messages, Turn turn, CancellationToken cancellationToken)
    {
        for (var round = 0; round <= options.MaxToolRounds; round++)
        {
            var response = await claude.SendAsync(request with { Messages = messages }, cancellationToken);
            turn.Add(response, usageGuard.Cost(response));
            if (response.StopReason == StopReasons.Refusal)
            {
                return Prompts.RefusalAnswer;
            }

            if (response.StopReason != StopReasons.ToolUse || response.ToolUses.Count == 0)
            {
                return response.Text.Length == 0 ? Prompts.RoundLimitAnswer : response.Text;
            }

            if (round == options.MaxToolRounds)
            {
                break;
            }

            messages.Add(new ClaudeMessage(ClaudeRole.Assistant, response.Content));
            var results = new List<ClaudeBlock>();
            foreach (var use in response.ToolUses)
            {
                var result = await tools.ExecuteAsync(use.Name, use.Input, turn.Context, cancellationToken);
                turn.Record(use.Name, result);
                var shown = turn.TimeZone is { } zone ? ToolTimes.ToLocal(result.Content, zone) : result.Content;
                results.Add(new ClaudeToolResultBlock(use.Id, result.IsError ? shown : turn.Reference(shown), result.IsError));
                await conversations.AddMessageAsync(turn.Context.ConversationId, new NewMessage(ChatRole.Tool,
                    result.IsError ? "error" : "ok", use.Name,
                    JsonSerializer.Serialize(new { input = use.Input, output = Parse(result.Content) })), cancellationToken);
            }

            messages.Add(new ClaudeMessage(ClaudeRole.User, results));
        }

        return Prompts.RoundLimitAnswer;
    }

    private static (BindingResult Bound, VerificationResult Check) BindAndVerify(
        string draft, Turn turn, IReadOnlyList<string> userTexts, TimeZoneInfo zone, CultureInfo culture)
    {
        var check = NumberProvenanceVerifier.Verify(NumberBinder.WithoutReferences(draft), turn.ToolOutputs, userTexts, zone);
        return (NumberBinder.Bind(NumberProvenanceVerifier.Redact(draft, check.Unverified), turn.References, culture), check);
    }

    private static string Listed(IReadOnlyList<string> items) => items.Count == 0 ? "none" : string.Join(", ", items);

    private static JsonElement Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(json);
        }
    }

    private async Task<TimeZoneInfo> GetTimeZoneAsync(CancellationToken cancellationToken)
    {
        var response = await coreApi.SendAsync(HttpMethod.Get, CoreApiRoutes.KitchenSettings, null, cancellationToken);
        if (response.IsSuccess)
        {
            using var settings = JsonDocument.Parse(response.Body);
            if (settings.RootElement.TryGetProperty("timeZone", out var tz) && tz.GetString() is { } id
                && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            {
                return zone;
            }
        }

        return TimeZoneInfo.Utc;
    }

    private async Task EnsureOwnedAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await conversations.GetAsync(currentUser.Id, id, cancellationToken) is null)
        {
            throw new NotFoundException(NotFoundMessage);
        }
    }

    private async Task<PendingAction> GetOwnActionAsync(Guid conversationId, Guid actionId, CancellationToken cancellationToken)
    {
        await EnsureOwnedAsync(conversationId, cancellationToken);
        var action = await pendingActions.GetAsync(actionId, cancellationToken);
        if (action is null || action.UserId != currentUser.Id || action.ConversationId != conversationId
            || action.ExpiresAt <= timeProvider.GetUtcNow())
        {
            throw new ConflictException(ActionGoneMessage);
        }

        return action;
    }

    /// <summary>The answer already says that an AI is speaking (English or Russian).</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\bAI\b|\bИИ\b|искусственн", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex AiMentionRegex();

    [LoggerMessage(Level = LogLevel.Information, Message = "Conversation {ConversationId}: {ToolCalls} tool calls, {References} references bound, {InputTokens} in / {OutputTokens} out")]
    private static partial void LogTurn(ILogger logger, Guid conversationId, int toolCalls, int references, int inputTokens, int outputTokens);

    [LoggerMessage(Level = LogLevel.Information, Message = "Conversation {ConversationId}: correction requested, typed numbers {Unverified}, broken references {Broken}, empty references {Empty}")]
    private static partial void LogCorrection(ILogger logger, Guid conversationId, IReadOnlyList<string> unverified, IReadOnlyList<string> broken, IReadOnlyList<string> empty);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conversation {ConversationId}: {Count} unverified numbers removed")]
    private static partial void LogUnverified(ILogger logger, Guid conversationId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conversation {ConversationId}: the message of {UserId} looks like a prompt injection")]
    private static partial void LogSuspicious(ILogger logger, Guid conversationId, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Proposal {Kind} saved from the assistant as {EntityId} for {UserId}")]
    private static partial void LogConfirmed(ILogger logger, string kind, Guid entityId, Guid userId);
}

/// <summary>Accumulated state of one turn: tokens, tool calls and tool outputs.</summary>
internal sealed class Turn(ToolContext context)
{
    public ToolContext Context { get; } = context;

    /// <summary>The baker's time zone: tool results are shown to the model in it.</summary>
    public TimeZoneInfo? TimeZone { get; init; }

    public int InputTokens { get; private set; }

    public int OutputTokens { get; private set; }

    public int CacheTokens { get; private set; }

    public int TotalTokens => InputTokens + OutputTokens + CacheTokens;

    public decimal CostUsd { get; private set; }

    public List<ToolCallDto> ToolCalls { get; } = [];

    public List<string> ToolOutputs { get; } = [];

    /// <summary>Values of this turn's tool results by reference (<c>t1.total</c>).</summary>
    public Dictionary<string, JsonElement> References { get; } = new(StringComparer.Ordinal);

    private int _results;

    /// <summary>Numbers the next tool result and returns it as the flat list of references the model reads.</summary>
    public string Reference(string json) => NumberBinder.Flatten(json, $"t{++_results}", References);

    public void Add(ClaudeResponse response, decimal costUsd)
    {
        CostUsd += costUsd;
        InputTokens += response.InputTokens;
        OutputTokens += response.OutputTokens;
        CacheTokens += response.CacheReadTokens + response.CacheWriteTokens;
    }

    public void Record(string tool, ToolResult result)
    {
        ToolCalls.Add(new ToolCallDto(tool, !result.IsError));
        if (!result.IsError)
        {
            ToolOutputs.Add(result.Content);
        }
    }
}
