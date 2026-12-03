using System.Text.Json.Serialization;

namespace HabitTracker.Worker.Contracts;

public sealed record SchedulePage<T>([property: JsonRequired] IReadOnlyList<T> Items, [property: JsonRequired] string? NextCursor);

public sealed record HabitScheduleSnapshot(
    [property: JsonRequired] string UserId,
    [property: JsonRequired] string HabitId,
    [property: JsonRequired] long Revision,
    [property: JsonRequired] string Status,
    [property: JsonRequired] string StartDate,
    [property: JsonRequired] ScheduleVersionSnapshot[] ScheduleVersions,
    [property: JsonRequired] string TimeZoneId,
    [property: JsonRequired] bool ReminderEnabled,
    [property: JsonRequired] string ReminderLocalTime)
{
    public string? ReminderFirstEligibleDate { get; init; }
    public DateTime? ReminderSettingsChangedAtUtc { get; init; }
    public long CalendarRevision { get; init; }
    public HabitTracker.Contracts.PauseIntervalV1[] Pauses { get; init; } = [];
}

public sealed record ScheduleVersionSnapshot([property: JsonRequired] string EffectiveFrom, [property: JsonRequired] int[] DaysOfWeek);

public sealed record SummaryScheduleSnapshot(
    [property: JsonRequired] string UserId,
    [property: JsonRequired] long Revision,
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] string LocalTime,
    [property: JsonRequired] string TimeZoneId)
{
    public long CalendarRevision { get; init; }
}

public sealed record ReminderEligibility(
    [property: JsonRequired] bool Eligible,
    [property: JsonRequired] string HabitName,
    [property: JsonRequired] long Revision)
{
    public string? TimeZoneId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? NextDueAtUtc { get; init; }
    public DateTimeOffset? ScheduledDueAtUtc { get; init; }
}

public sealed record SummaryEligibility(
    [property: JsonRequired] bool Eligible,
    [property: JsonRequired] int Planned,
    [property: JsonRequired] int Completed,
    [property: JsonRequired] int Pending,
    [property: JsonRequired] long Revision)
{
    public string? TimeZoneId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? NextDueAtUtc { get; init; }
}

public sealed record DailyListScheduleSnapshot(string UserId, string Kind, long Revision, bool Enabled,
    string LocalTime, string TimeZoneId, string? FirstEligibleDate, long CalendarRevision = 0);
public sealed record UserCalendarSnapshot(string UserId, string TimeZoneId, long CalendarRevision, DateTime? ChangedAtUtc);
public sealed record DailyListEligibility(bool Eligible, HabitTracker.Contracts.NotificationHabitItemV1[] Items, long Revision)
{
    public string? TimeZoneId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? NextDueAtUtc { get; init; }
}
