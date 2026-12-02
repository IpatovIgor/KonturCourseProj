using HabitTracker.Worker.Data;

namespace HabitTracker.Worker.Services;

public sealed class PendingJobsMetricsService(
    IPendingJobCounter jobs,
    BootstrapReadiness readiness,
    TimeProvider clock,
    ILogger<PendingJobsMetricsService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await readiness.WaitReadyAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            await SampleAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken);
        }
    }

    internal async Task SampleAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var count = await jobs.CountPendingAsync(timeout.Token).WaitAsync(timeout.Token);
            WorkerTelemetry.SetPending(count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Pending jobs metric sample failed");
        }
    }
}
