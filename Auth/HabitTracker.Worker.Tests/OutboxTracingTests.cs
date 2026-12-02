using System.Diagnostics;
using HabitTracker.Contracts;
using HabitTracker.Messaging;

namespace HabitTracker.Worker.Tests;

public sealed class OutboxTracingTests
{
    [Fact]
    public void DispatchContinuesSavedExecutionTraceAndCapturesCurrentOutgoingContext()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "HabitTracker",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var execution = new Activity("job").Start();
        var correlation = Guid.NewGuid();
        var saved = EventContext.Capture(correlation);
        var now = DateTime.UtcNow;
        var message = new NotificationReadyV1(Guid.NewGuid(), now, correlation, Guid.NewGuid(),
            "user", "dailySummary", "2026-12-02", now, Planned: 0, Completed: 0, Pending: 0);
        var item = OutboxEvent.Create(message, saved);
        using var unrelated = new Activity("other").SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom()).Start();
        using var dispatch = OutboxPublisher.StartPublishActivity(item);
        Assert.NotNull(dispatch);
        Assert.Equal(execution.TraceId, dispatch.TraceId);
        Assert.Equal(execution.SpanId, dispatch.ParentSpanId);
        Assert.Empty(dispatch.Links);
        var outgoing = EventContext.Capture(correlation);
        Assert.Equal(dispatch.Id, outgoing.TraceParent);
        Assert.Equal(saved.CorrelationId, outgoing.CorrelationId);
    }
}
