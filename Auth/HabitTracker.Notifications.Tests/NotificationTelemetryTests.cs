using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using HabitTracker.Notifications.Hubs;
using HabitTracker.Notifications.Services;
using System.Text.Json;
using HabitTracker.Notifications.Contracts;
using HabitTracker.Notifications.Models;

namespace HabitTracker.Notifications.Tests;

public sealed class NotificationTelemetryTests
{
    [Fact]
    public async Task SignalRSendIsChildOfConsumerWithSafeTagsAndMatchingTrace()
    {
        Activity? sentSpan = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "HabitTracker",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var consumer = new Activity("consumer").Start();
        var correlation = Guid.NewGuid().ToString();
        consumer.SetBaggage("correlationId", correlation);
        var hub = new RecordingHub((_, args) =>
        {
            sentSpan = Activity.Current;
            var dto = Assert.IsType<NotificationDto>(Assert.Single(args));
            Assert.Equal(correlation, dto.CorrelationId);
            Assert.Equal(consumer.TraceId.ToString(), dto.TraceId);
        });
        await new NotificationDelivery(hub).SendAsync(new Notification
        {
            Id = Guid.NewGuid().ToString(),
            UserId = "private-user",
            Kind = "habitReminder",
            LocalDate = "2026-12-02",
            CreatedAtUtc = DateTime.UtcNow,
            HabitName = "private-form-content"
        }, default);
        Assert.NotNull(sentSpan);
        Assert.Equal(consumer.SpanId, sentSpan.ParentSpanId);
        Assert.Equal("signalr.NotificationReceived", sentSpan.OperationName);
        Assert.DoesNotContain(sentSpan.TagObjects, tag => Equals(tag.Value, "private-user") || Equals(tag.Value, "private-form-content"));
    }

    private sealed class RecordingHub(Action<string, object?[]> send) : IHubContext<NotificationsHub>
    {
        public IHubClients Clients { get; } = new RecordingClients(send);
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingClients(Action<string, object?[]> send) : IHubClients, IClientProxy
    {
        public IClientProxy All => this;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Client(string connectionId) => this;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => this;
        public IClientProxy Group(string groupName) => this;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => this;
        public IClientProxy User(string userId) => this;
        public IClientProxy Users(IReadOnlyList<string> userIds) => this;
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            send(method, args);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void DiagnosticsAreIncludedOnlyInSignalREvent()
    {
        var notification = new Notification
        {
            Id = Guid.NewGuid().ToString(),
            UserId = "private-user",
            Kind = "dailySummary",
            LocalDate = "2026-12-02",
            CreatedAtUtc = DateTime.UtcNow
        };
        var correlation = Guid.NewGuid().ToString();
        var signalR = JsonSerializer.Serialize(NotificationDto.FromSignalR(notification, correlation, "trace-id"));
        Assert.Contains(correlation, signalR);
        Assert.Contains("trace-id", signalR);
        var rest = JsonSerializer.Serialize(NotificationDto.From(notification));
        Assert.DoesNotContain("CorrelationId", rest);
        Assert.DoesNotContain("TraceId", rest);
        Assert.DoesNotContain("private-user", rest);
    }
}
