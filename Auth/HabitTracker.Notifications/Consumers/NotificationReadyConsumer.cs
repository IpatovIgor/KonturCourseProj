using System.Diagnostics;
using HabitTracker.Observability;
using System.Globalization;
using HabitTracker.Contracts;
using HabitTracker.Notifications.Data;
using HabitTracker.Notifications.Models;
using HabitTracker.Notifications.Services;
using MassTransit;
using MongoDB.Bson;

namespace HabitTracker.Notifications.Consumers;

public sealed class NotificationReadyConsumer(NotificationRepository repository, INotificationDelivery delivery)
    : IConsumer<NotificationReadyV1>, IConsumer<NotificationReadyV2>
{
    public async Task Consume(ConsumeContext<NotificationReadyV1> context)
    {
        await SaveAndDeliverAsync(Validate(context.Message), context.Message.CorrelationId, context.CancellationToken);
    }

    public Task Consume(ConsumeContext<NotificationReadyV2> context) =>
        SaveAndDeliverAsync(Validate(context.Message), context.Message.CorrelationId, context.CancellationToken);

    private async Task SaveAndDeliverAsync(Notification notification, Guid correlationId, CancellationToken ct)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("notifications.deliver");
        activity?.SetBaggage("correlationId", correlationId.ToString("D"));
        activity?.SetTag("notification.id", notification.Id);
        activity?.SetTag("notification.kind", notification.Kind);
        Notification saved;
        using (var save = Telemetry.ActivitySource.StartActivity("mongodb.notifications.save", ActivityKind.Client))
        {
            save?.SetTag("db.system", "mongodb");
            save?.SetTag("notification.id", notification.Id);
            save?.SetTag("notification.kind", notification.Kind);
            try { saved = await repository.StoreAsync(notification, ct); }
            catch { save?.SetStatus(ActivityStatusCode.Error); throw; }
        }
        try
        {
            await delivery.SendAsync(saved, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            throw new NotificationDeliveryException(error);
        }
    }

    internal static Notification Validate(NotificationReadyV2 message)
    {
        var list = message.Kind is "morningPlan" or "eveningPending";
        var snooze = message.Kind == "habitReminderSnooze";
        if (!list && !snooze)
            throw new NotificationContractException("Unknown v2 notification kind.");
        // Общие идентификаторы и даты проверяем по тем же правилам, что и в контракте v1.
        Validate(new NotificationReadyV1(message.EventId, message.OccurredAtUtc, message.CorrelationId,
            message.NotificationId, message.UserId, "dailySummary", message.LocalDate, message.CreatedAtUtc,
            Planned: 0, Completed: 0, Pending: 0));
        if (list && (message.Items is not { Length: > 0 } || message.Items.Any(item => item is null ||
            !ObjectId.TryParse(item.HabitId, out _) || string.IsNullOrWhiteSpace(item.HabitName)) ||
            message.Items.Select(item => item.HabitId.ToLowerInvariant()).Distinct().Count() != message.Items.Length))
            throw new NotificationContractException("Invalid daily list payload.");
        if (snooze && (!ObjectId.TryParse(message.HabitId, out _) || string.IsNullOrWhiteSpace(message.HabitName) ||
            message.OriginalNotificationId is null || message.OriginalNotificationId == Guid.Empty ||
            message.OriginalNotificationId == message.NotificationId))
            throw new NotificationContractException("Invalid snoozed reminder payload.");
        return new Notification
        {
            Id = message.NotificationId.ToString("D"),
            UserId = ObjectId.Parse(message.UserId).ToString(),
            Kind = message.Kind,
            LocalDate = message.LocalDate,
            CreatedAtUtc = message.CreatedAtUtc,
            HabitId = snooze ? ObjectId.Parse(message.HabitId!).ToString() : null,
            HabitName = snooze ? message.HabitName : null,
            Items = list ? message.Items!.Select(item => new NotificationHabitItem(
                ObjectId.Parse(item.HabitId).ToString(), item.HabitName)).ToArray() : null,
            OriginalNotificationId = snooze ? message.OriginalNotificationId!.Value.ToString("D") : null
        };
    }

    internal static Notification Validate(NotificationReadyV1 message)
    {
        if (message.NotificationId == Guid.Empty || message.EventId == Guid.Empty || message.CorrelationId == Guid.Empty ||
            !ObjectId.TryParse(message.UserId, out var owner) || message.CreatedAtUtc.Kind != DateTimeKind.Utc ||
            message.OccurredAtUtc.Kind != DateTimeKind.Utc ||
            !DateOnly.TryParseExact(message.LocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new NotificationContractException("Invalid notification identifiers or dates.");

        var reminder = message.Kind == "habitReminder";
        ObjectId habitId = default;
        if (reminder)
        {
            if (!ObjectId.TryParse(message.HabitId, out habitId) || string.IsNullOrWhiteSpace(message.HabitName))
                throw new NotificationContractException("Invalid reminder payload.");
        }
        else if (message.Kind != "dailySummary" ||
                 message.Planned is not >= 0 || message.Completed is not >= 0 || message.Pending is not >= 0 ||
                 message.Planned - message.Completed != message.Pending)
        {
            throw new NotificationContractException("Unknown notification kind or invalid summary payload.");
        }

        return new Notification
        {
            Id = message.NotificationId.ToString("D"),
            UserId = owner.ToString(),
            Kind = message.Kind,
            LocalDate = message.LocalDate,
            CreatedAtUtc = message.CreatedAtUtc,
            HabitId = reminder ? habitId.ToString() : null,
            HabitName = reminder ? message.HabitName : null,
            Planned = reminder ? null : message.Planned,
            Completed = reminder ? null : message.Completed,
            Pending = reminder ? null : message.Pending
        };
    }
}

public sealed class NotificationContractException(string message) : Exception(message);

public sealed class NotificationDeliveryException(Exception cause)
    : Exception("SignalR notification delivery failed.", cause);
