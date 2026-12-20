using System.Globalization;
using OneLoaf.Assistant.Application.Budget;
using OneLoaf.Assistant.Application.Chat;
using OneLoaf.Assistant.Infrastructure.Claude;

namespace OneLoaf.ArchitectureTests;

/// <summary>The limits written in the assistant documentation are those of the code.</summary>
public sealed class AssistantDocsTests
{
    [Fact]
    public void AssistantDocs_Limits_EqualTheCode()
    {
        var anthropic = new AnthropicOptions();
        var assistant = new AssistantOptions();
        var tokensPerDay = assistant.DailyTokenLimit.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', ' ');
        var budget = assistant.MonthlyBudgetUsd.ToString("0.00", CultureInfo.InvariantCulture);
        var limitations = Read("limitations.md");
        var architecture = Read("architecture.md");

        string[] inLimitations =
        [
            $"| message length | {ChatLimits.MaxMessageLength} characters",
            $"| messages per baker | {assistant.MessagesPerMinute} per minute",
            $"| messages per baker per day | {assistant.DailyRequestLimit} |",
            $"| tokens per baker per day | {tokensPerDay} |",
            $"| spend of the whole service per month | {budget} USD",
            $"| tool rounds per message | {assistant.MaxToolRounds} |",
            $"| output of one model call | {anthropic.MaxTokens} tokens",
            $"a {anthropic.TimeoutSeconds} s timeout",
            $"only the last {assistant.HistoryWindow} messages",
        ];
        string[] inArchitecture =
        [
            $"| `max_tokens` | {anthropic.MaxTokens} |",
            $"| Timeout and retry | {anthropic.TimeoutSeconds} s,",
            $"{anthropic.TimeoutSeconds} s timeout",
            $"{anthropic.MaxTokens} output tokens per request",
            $"| History | the last {assistant.HistoryWindow} messages",
            $"`{anthropic.Model}`",
        ];

        Assert.All(inLimitations, expected => Assert.Contains(expected, limitations, StringComparison.Ordinal));
        Assert.All(inArchitecture, expected => Assert.Contains(expected, architecture, StringComparison.Ordinal));
    }

    private static string Read(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OneLoaf.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName, "docs", "assistant", name));
    }
}
