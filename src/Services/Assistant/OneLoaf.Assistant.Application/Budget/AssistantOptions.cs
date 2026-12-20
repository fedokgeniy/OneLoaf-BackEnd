using System.ComponentModel.DataAnnotations;

namespace OneLoaf.Assistant.Application.Budget;

/// <summary>Prices per million tokens used to compute the cost of a turn.</summary>
public sealed class PricingOptions
{
    /// <summary>Input tokens.</summary>
    [Range(0, 1000)]
    public decimal InputPerMTok { get; set; } = 0.10m;

    /// <summary>Output tokens.</summary>
    [Range(0, 1000)]
    public decimal OutputPerMTok { get; set; } = 0.50m;

    /// <summary>Input tokens read from the cache.</summary>
    [Range(0, 1000)]
    public decimal CacheReadPerMTok { get; set; } = 0.01m;

    /// <summary>Input tokens written to the cache.</summary>
    [Range(0, 1000)]
    public decimal CacheWritePerMTok { get; set; } = 0.125m;
}

/// <summary>Limits and loop settings of the assistant (<c>Assistant__*</c>).</summary>
public sealed class AssistantOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Assistant";

    /// <summary>Messages per user per day.</summary>
    [Range(1, 100_000)]
    public int DailyRequestLimit { get; set; } = 50;

    /// <summary>Tokens per user per day.</summary>
    [Range(1, 100_000_000)]
    public int DailyTokenLimit { get; set; } = 200_000;

    /// <summary>Global spend per calendar month, USD; requests stop when it is reached.</summary>
    [Range(0, 100_000)]
    public decimal MonthlyBudgetUsd { get; set; } = 4.5m;

    /// <summary>Tool rounds per message.</summary>
    [Range(1, 20)]
    public int MaxToolRounds { get; set; } = 6;

    /// <summary>Previous messages sent as context.</summary>
    [Range(0, 200)]
    public int HistoryWindow { get; set; } = 20;

    /// <summary>Messages per user per minute.</summary>
    [Range(1, 1000)]
    public int MessagesPerMinute { get; set; } = 10;

    /// <summary>Token prices.</summary>
    [Required]
    public PricingOptions Pricing { get; set; } = new();

    /// <summary>Token prices of the reserve model (<c>Anthropic__FallbackModel</c>); the defaults are those of Claude Haiku 4.5.</summary>
    [Required]
    public PricingOptions FallbackPricing { get; set; } = new() { InputPerMTok = 1.00m, OutputPerMTok = 5.00m, CacheReadPerMTok = 0.10m, CacheWritePerMTok = 1.25m };
}
