using System.Diagnostics;
using System.Diagnostics.Metrics;
using HabitTracker.Observability;
using HabitTracker.Worker.Models;

namespace HabitTracker.Worker.Services;

public static class WorkerTelemetry
{
    public const string MeterName = "HabitTracker.Worker";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("worker_job_duration", "s");
    private static readonly Histogram<double> Delay = Meter.CreateHistogram<double>("worker_job_delay", "s");
    private static readonly Counter<long> Retries = Meter.CreateCounter<long>("worker_job_http_retries");
    private static readonly Counter<long> ExpiredLeases = Meter.CreateCounter<long>("worker_job_lease_expired");
    private static long _pending;
    private static readonly ObservableGauge<long> Pending = Meter.CreateObservableGauge("tasks_pending_total", () => Interlocked.Read(ref _pending));

    public static Activity? StartJob(Job job)
    {
        var links = ActivityContext.TryParse(job.LastTraceParent, job.LastTraceState, out var saved)
            ? new[] { new ActivityLink(saved) } : null;
        // Сбрасываем родителя и текущую Activity: отложенная попытка должна начать новую трассу со ссылкой на исходную.
        var ambient = Activity.Current;
        try
        {
            Activity.Current = null;
            return Telemetry.ActivitySource.StartActivity("worker.job", ActivityKind.Internal,
                parentContext: default, tags: new ActivityTagsCollection
                {
                    ["job.id"] = job.Id.ToString(),
                    ["job.kind"] = Kind(job.Kind),
                    ["messaging.message.id"] = job.LastEventId?.ToString()
                }, links: links);
        }
        finally
        {
            // StartActivity уже установил новую Activity; восстанавливаем прежнюю только если новая не была создана.
            if (Activity.Current is null) Activity.Current = ambient;
        }
    }

    public static void SetPending(long count) => Interlocked.Exchange(ref _pending, count);
    public static void RecordDuration(string kind, string result, double seconds) =>
        Duration.Record(seconds, new("kind", Kind(kind)), new("result", Result(result)));
    public static void RecordDelay(string kind, double seconds) => Delay.Record(Math.Max(0, seconds), new KeyValuePair<string, object?>("kind", Kind(kind)));
    public static void RecordRetry(string kind) => Retries.Add(1, new KeyValuePair<string, object?>("kind", Kind(kind)));
    public static void RecordExpiredLease(string kind) => ExpiredLeases.Add(1, new KeyValuePair<string, object?>("kind", Kind(kind)));
    private static string Kind(string kind) => kind is JobKind.HabitReminder or JobKind.DailySummary or JobKind.MorningPlan or JobKind.EveningPending or JobKind.HabitReminderSnooze ? kind : "unknown";
    private static string Result(string result) => result is JobStatus.Completed or JobStatus.Skipped or JobStatus.Failed or JobStatus.Pending or "lease_lost" or "cancelled" ? result : "error";
}
