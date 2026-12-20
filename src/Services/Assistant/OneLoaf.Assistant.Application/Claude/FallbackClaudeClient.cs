using Microsoft.Extensions.Logging;
using OneLoaf.Assistant.Application.Chat;
using OneLoaf.SharedKernel.Exceptions;

namespace OneLoaf.Assistant.Application.Claude;

/// <summary>
/// Sends a request to the main model and, when it is unavailable (timeout, 429, 5xx, network), once to the reserve
/// one. Both sit behind <see cref="IClaudeClient"/>, so the reserve can be another model or another provider. Without
/// a reserve the failure of the main model goes to the caller as before.
/// </summary>
public sealed partial class FallbackClaudeClient(
    IClaudeClient primary, IClaudeClient? reserve, IAssistantTelemetry telemetry, ILogger<FallbackClaudeClient> logger)
    : IClaudeClient, IDisposable
{
    /// <inheritdoc />
    public async Task<ClaudeResponse> SendAsync(ClaudeRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await primary.SendAsync(request, cancellationToken);
        }
        catch (ExternalServiceUnavailableException ex) when (reserve is not null)
        {
            LogFallback(logger, ex.InnerException?.GetType().Name ?? ex.GetType().Name);
            telemetry.FallbackUsed();
            return await reserve.SendAsync(request, cancellationToken) with { Fallback = true };
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        (primary as IDisposable)?.Dispose();
        (reserve as IDisposable)?.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The main model is unavailable ({Reason}); the reserve model answers")]
    private static partial void LogFallback(ILogger logger, string reason);
}
