using System.Text.Json.Serialization;

namespace HabitTracker.Contracts;

public interface IVersionedEvent
{
    Guid EventId { get; }
    DateTime OccurredAtUtc { get; }
    Guid CorrelationId { get; }
}

public sealed record ScheduleVersionV1(string EffectiveFrom, int[] DaysOfWeek);

public sealed record HabitChangedV1(
    Guid EventId, DateTime OccurredAtUtc, Guid CorrelationId, string UserId, string HabitId, long Revision,
    string Change, string Status, string StartDate, ScheduleVersionV1[] ScheduleVersions,
    string TimeZoneId, bool ReminderEnabled, string ReminderLocalTime) : IVersionedEvent
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReminderFirstEligibleDate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ReminderSettingsChangedAtUtc { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long CalendarRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PauseIntervalV1[]? Pauses { get; init; }
}

public sealed record SummarySettingsChangedV1(
    Guid EventId, DateTime OccurredAtUtc, Guid CorrelationId, string UserId, long Revision, bool Enabled,
    string LocalTime, string TimeZoneId) : IVersionedEvent
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long CalendarRevision { get; init; }
}

public sealed record NotificationReadyV1(
    Guid EventId, DateTime OccurredAtUtc, Guid CorrelationId, Guid NotificationId, string UserId, string Kind,
    string LocalDate, DateTime CreatedAtUtc, string? HabitId = null, string? HabitName = null,
    int? Planned = null, int? Completed = null, int? Pending = null) : IVersionedEvent;

public sealed record PauseIntervalV1(string From, string To);
public sealed record NotificationHabitItemV1(string HabitId, string HabitName);
public sealed record DailyListSettingsChangedV1(Guid EventId, DateTime OccurredAtUtc, Guid CorrelationId,
    string UserId, string Kind, long Revision, bool Enabled, string LocalTime, string TimeZoneId,
    string? FirstEligibleDate, long CalendarRevision = 0) : IVersionedEvent;
public sealed record TimeZoneChangedV1(Guid EventId, DateTime OccurredAtUtc, Guid CorrelationId,
    string UserId, string TimeZoneId, long CalendarRevision, DateTime ChangedAtUtc) : IVersionedEvent;
public sealed record ReminderSnoozedV1(Guid EventId, DateTime OccurredAtUtc, Guid CorrelationId,
    Guid NotificationId, string UserId, string HabitId, string LocalDate, DateTime DueAtUtc) : IVersionedEvent;
public sealed record NotificationReadyV2(Guid EventId, DateTime OccurredAtUtc, Guid CorrelationId,
    Guid NotificationId, string UserId, string Kind, string LocalDate, DateTime CreatedAtUtc,
    string? HabitId = null, string? HabitName = null, int? Planned = null, int? Completed = null,
    int? Pending = null, NotificationHabitItemV1[]? Items = null, Guid? OriginalNotificationId = null) : IVersionedEvent;
