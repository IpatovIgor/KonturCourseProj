using HabitTracker.Messaging;
using HabitTracker.Contracts;
using HabitTracker.Worker.Data;
using MassTransit;

namespace HabitTracker.Worker.Consumers;

public sealed class DailyListSettingsChangedConsumer(ExtendedSchedules schedules) : IConsumer<DailyListSettingsChangedV1>
{
    public Task Consume(ConsumeContext<DailyListSettingsChangedV1> context)
    {
        var message = context.Message;
        return schedules.ApplyDailyAsync(new(message.UserId, message.Kind, message.Revision,
            message.Enabled, message.LocalTime, message.TimeZoneId, message.FirstEligibleDate,
            message.CalendarRevision), context.CancellationToken, message.EventId, EventContext.Capture(message.CorrelationId));
    }
}

public sealed class TimeZoneChangedConsumer(ExtendedSchedules schedules) : IConsumer<TimeZoneChangedV1>
{
    public Task Consume(ConsumeContext<TimeZoneChangedV1> context)
    {
        var message = context.Message;
        return schedules.ApplyCalendarAsync(new(message.UserId, message.TimeZoneId,
            message.CalendarRevision, message.ChangedAtUtc), context.CancellationToken);
    }
}

public sealed class ReminderSnoozedConsumer(ExtendedSchedules schedules) : IConsumer<ReminderSnoozedV1>
{
    public Task Consume(ConsumeContext<ReminderSnoozedV1> context) =>
        schedules.SnoozeAsync(context.Message, context.CancellationToken);
}
