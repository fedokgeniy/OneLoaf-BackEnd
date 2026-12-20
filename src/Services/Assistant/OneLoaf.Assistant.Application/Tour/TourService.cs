using FluentValidation;
using Microsoft.Extensions.Logging;
using OneLoaf.Assistant.Application.Budget;
using OneLoaf.Assistant.Application.Chat;
using OneLoaf.Assistant.Application.Claude;

namespace OneLoaf.Assistant.Application.Tour;

/// <summary>A question asked during the tour of the app.</summary>
/// <param name="Question">The baker's question.</param>
/// <param name="Screen">What the tour is showing: one of <see cref="TourScreens.All"/>.</param>
public sealed record TourQuestionRequest(string Question, string Screen);

/// <summary>The assistant's answer to a tour question.</summary>
/// <param name="Answer">Plain text.</param>
public sealed record TourAnswerDto(string Answer);

/// <summary>Screens the tour stops at and what the baker sees on each.</summary>
public static class TourScreens
{
    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.Ordinal)
    {
        ["menu"] = "the main menu. It has three groups: Home, Batches and Starters (today's baking); Recipes, Ingredients and "
                   + "Library (what the baker bakes from); Assistant and History (help and records). Below them are My kitchen and "
                   + "the account menu with the theme, the language, Settings and Sign out.",
        ["recipe"] = "a recipe page. Its top row has four cells: Loaves, Start, Ready (a time range) and Cost, and the button "
                     + "Plan a batch. Below are the ingredients with amounts and costs, the kitchen costs and the stages with "
                     + "their start times and durations.",
        ["recipes"] = "the list of the baker's recipes, which is still empty. The button New recipe opens the editor, and the "
                      + "Library has public recipes that can be copied.",
        ["batches"] = "the Batches page: a calendar of planned and running batches and the button New batch.",
        ["starters"] = "the Starters item of the menu and the Starters page: each starter with its last feeding and when the "
                       + "next one is due.",
        ["proofing"] = "the stages of a recipe. Rising and proofing stages have a temperature and a shortest and a longest "
                       + "duration, which is why the ready time is a range.",
        ["assistant"] = "the Assistant page: a chat where the baker asks for a plan or a recipe. A proposal appears as a card "
                        + "with Confirm and Decline; nothing is saved before Confirm.",
        ["finish"] = "the end of the tour. The baker can plan a first bake with the assistant or start the tour again from the "
                     + "account menu.",
    };

    /// <summary>Known screen keys.</summary>
    public static IReadOnlyCollection<string> All => Descriptions.Keys;

    /// <summary>Description of a screen for the model.</summary>
    public static string Describe(string screen) => Descriptions[screen];
}

/// <summary>Validates <see cref="TourQuestionRequest"/>.</summary>
public sealed class TourQuestionRequestValidator : AbstractValidator<TourQuestionRequest>
{
    /// <summary>Longest tour question.</summary>
    public const int MaxQuestionLength = 500;

    /// <summary>Creates the rules.</summary>
    public TourQuestionRequestValidator()
    {
        RuleFor(x => x.Question).NotEmpty().Must(q => q is null || MessagePreprocessor.Prepare(q).Text.Length > 0)
            .MaximumLength(MaxQuestionLength);
        RuleFor(x => x.Screen).Must(s => s is not null && TourScreens.All.Contains(s))
            .WithMessage("Unknown tour screen.");
    }
}

/// <summary>
/// Answers a question asked during the tour: one request to the model with the description of the screen, without
/// tools and without a stored conversation. Counts against the daily limit like a chat message.
/// </summary>
public sealed partial class TourService(IClaudeClient claude, UsageGuard usageGuard, ILogger<TourService> logger)
{
    /// <summary>Answers the question.</summary>
    public async Task<TourAnswerDto> AnswerAsync(TourQuestionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await usageGuard.EnsureAllowedAsync(cancellationToken);

        var prepared = MessagePreprocessor.Prepare(request.Question);
        var context = $"The tour is showing {TourScreens.Describe(request.Screen)}";
        if (MessagePreprocessor.LanguageName(prepared.Language) is { } language)
        {
            context += $" The question is written in {language}: answer in {language}.";
        }

        var response = await claude.SendAsync(
            new ClaudeRequest(Prompts.Tour, context, [], [ClaudeMessage.Text(ClaudeRole.User, MessagePreprocessor.Wrap(prepared.Text))]),
            cancellationToken);
        await usageGuard.RecordAsync(response.InputTokens + response.OutputTokens + response.CacheReadTokens + response.CacheWriteTokens,
            usageGuard.Cost(response), cancellationToken);
        LogAnswered(logger, request.Screen, response.InputTokens, response.OutputTokens);

        var answer = response.StopReason == StopReasons.Refusal || response.Text.Length == 0 ? Prompts.RefusalAnswer : response.Text;
        return new TourAnswerDto(answer);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Tour question on {Screen} answered: {InputTokens} in / {OutputTokens} out")]
    private static partial void LogAnswered(ILogger logger, string screen, int inputTokens, int outputTokens);
}
