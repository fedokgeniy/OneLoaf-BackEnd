using System.Diagnostics.Metrics;
using OneLoaf.Assistant.Application.Chat;
using OneLoaf.ServiceDefaults.Constants;

namespace OneLoaf.Assistant.Infrastructure;

/// <summary>
/// Counters of the assistant: <c>oneloaf.ai.requests</c>, <c>oneloaf.ai.tokens</c>, <c>oneloaf.ai.cost.usd</c>,
/// <c>oneloaf.ai.messages</c> (by language and injection flag) and <c>oneloaf.ai.fallbacks</c>.
/// </summary>
public sealed class AssistantMetrics : IAssistantTelemetry
{
    private readonly Counter<long> _messages;
    private readonly Counter<long> _fallbacks;
    private readonly Counter<long> _requests;
    private readonly Counter<long> _tokens;
    private readonly Counter<double> _cost;

    /// <summary>Creates the counters on the OneLoaf meter.</summary>
    public AssistantMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        var meter = meterFactory.Create(Meters.OneLoaf);
        _requests = meter.CreateCounter<long>("oneloaf.ai.requests", description: "Assistant turns sent to Claude.");
        _tokens = meter.CreateCounter<long>("oneloaf.ai.tokens", description: "Tokens billed by Claude.");
        _messages = meter.CreateCounter<long>("oneloaf.ai.messages", description: "Messages of bakers by detected language and injection flag.");
        _fallbacks = meter.CreateCounter<long>("oneloaf.ai.fallbacks", description: "Requests answered by the reserve model.");
        _cost = meter.CreateCounter<double>("oneloaf.ai.cost.usd", description: "Cost of the assistant by the configured prices.");
    }

    /// <inheritdoc />
    public void MessageReceived(string language, bool suspicious) =>
        _messages.Add(1, new KeyValuePair<string, object?>("language", language), new KeyValuePair<string, object?>("suspicious", suspicious));

    /// <inheritdoc />
    public void FallbackUsed() => _fallbacks.Add(1);

    /// <summary>A finished turn.</summary>
    public void Turn(long tokens, decimal costUsd)
    {
        _requests.Add(1);
        _tokens.Add(tokens);
        _cost.Add((double)costUsd);
    }
}
