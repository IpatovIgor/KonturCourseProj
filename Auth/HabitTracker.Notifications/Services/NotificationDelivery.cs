using System.Diagnostics;
using HabitTracker.Observability;
using HabitTracker.Notifications.Contracts;
using HabitTracker.Notifications.Hubs;
using HabitTracker.Notifications.Models;
using Microsoft.AspNetCore.SignalR;

namespace HabitTracker.Notifications.Services;

public interface INotificationDelivery
{
    Task SendAsync(Notification notification, CancellationToken ct);
}

public sealed class NotificationDelivery(IHubContext<NotificationsHub> hub) : INotificationDelivery
{
    public async Task SendAsync(Notification notification, CancellationToken ct)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("signalr.NotificationReceived", ActivityKind.Producer);
        activity?.SetTag("notification.id", notification.Id);
        activity?.SetTag("notification.kind", notification.Kind);
        var current = Activity.Current;
        var dto = NotificationDto.FromSignalR(notification,
            current?.GetBaggageItem("correlationId"), current?.TraceId.ToString());
        try
        {
            await hub.Clients.User(notification.UserId).SendAsync(NotificationsHub.ReceivedEvent, dto, ct);
        }
        catch
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
    }
}
