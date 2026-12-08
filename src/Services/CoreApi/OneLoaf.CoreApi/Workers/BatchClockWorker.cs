using OneLoaf.CoreApi.Application.Batches;

namespace OneLoaf.CoreApi.Workers;

/// <summary>
/// Runs <see cref="BatchClock"/> every <see cref="Interval"/>: stages of started batches end and start on time even
/// when nobody has the application open.
/// </summary>
public sealed partial class BatchClockWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<BatchClockWorker> logger) : BackgroundService
{
    /// <summary>
    /// Time between two ticks. Stage durations are whole minutes, so a stage ends at most this much after its time;
    /// the tick itself is one indexed query that usually finds nothing.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BatchClock>().RunOnceAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRunFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Batch clock run failed")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
