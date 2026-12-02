using System.Diagnostics;
using System.Diagnostics.Metrics;
using HabitTracker.Worker.Models;
using HabitTracker.Worker.Services;

namespace HabitTracker.Worker.Tests;

[Collection("worker-telemetry")]
public sealed class WorkerTelemetryTests
{
    [Fact]
    public void DelayedJobStartsNewTraceLinkedToScheduleEvenWithAmbientActivity()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "HabitTracker",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var schedule = new Activity("schedule").Start();
        var job = NewJob(schedule.Id);
        using var activity = WorkerTelemetry.StartJob(job);
        Assert.NotNull(activity);
        Assert.Equal(default, activity.ParentSpanId);
        Assert.NotEqual(schedule.TraceId, activity.TraceId);
        Assert.Equal(schedule.TraceId, Assert.Single(activity.Links).Context.TraceId);
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == "user.id");
    }

    [Fact]
    public void MetricsUseBoundedKindsAndResultsWithoutIdentifiers()
    {
        var measurements = new List<(string Name, double Value, KeyValuePair<string, object?>[] Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == WorkerTelemetry.MeterName) meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => measurements.Add((instrument.Name, value, tags.ToArray())));
        listener.Start();
        WorkerTelemetry.RecordDuration("untrusted-kind", "untrusted-result", 2);
        var sample = Assert.Single(measurements);
        Assert.Equal("worker_job_duration", sample.Name);
        Assert.Equal(2, sample.Value);
        Assert.Equal("unknown", sample.Tags.Single(tag => tag.Key == "kind").Value);
        Assert.Equal("error", sample.Tags.Single(tag => tag.Key == "result").Value);
    }

    private static Job NewJob(string? parent) => new()
    {
        Id = Guid.NewGuid(),
        Kind = JobKind.HabitReminder,
        UserId = "sensitive-user",
        HabitKey = "habit",
        LocalDate = "2026-12-02",
        TimeZoneId = "UTC",
        LastTraceParent = parent
    };
}
