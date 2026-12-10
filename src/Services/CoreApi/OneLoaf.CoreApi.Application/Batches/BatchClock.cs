using Microsoft.Extensions.Logging;
using OneLoaf.Messaging;
using OneLoaf.Messaging.Contracts;

namespace OneLoaf.CoreApi.Application.Batches;

/// <summary>
/// Moves started batches on with the clock (US-23): a stage whose time is over ends, the next one starts, and a batch
/// whose last stage ended is completed (US-31). One run serves the batches of all users; it is one database call.
/// </summary>
public sealed partial class BatchClock(
    IBatchRepository batches,
    IEventPublisher events,
    TimeProvider timeProvider,
    ILogger<BatchClock> logger)
{
    /// <summary>Runs one tick; returns the number of batches it completed.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var completed = await batches.AdvanceAsync(now, cancellationToken);
        if (completed.Count == 0)
        {
            return 0;
        }

        await batches.RefreshStatisticsAsync(cancellationToken);
        foreach (var batch in completed)
        {
            LogCompleted(logger, batch.BatchId, batch.OwnerId);
            await events.PublishAsync(new BatchCompleted(batch.BatchId, batch.OwnerId, batch.BakeRecordId, now), cancellationToken);
        }

        return completed.Count;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Batch {BatchId} of {UserId} completed when its last stage ended")]
    private static partial void LogCompleted(ILogger logger, Guid batchId, Guid userId);
}
