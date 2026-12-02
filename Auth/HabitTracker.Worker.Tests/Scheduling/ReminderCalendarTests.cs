using HabitTracker.Worker.Models;
using HabitTracker.Worker.Scheduling;

namespace HabitTracker.Worker.Tests.Scheduling;

public sealed class ReminderCalendarTests
{
    [Theory]
    [InlineData(true, 3, "2026-12-01")]
    [InlineData(false, 3, "2026-12-01")]
    [InlineData(false, 0, "2026-12-02")]
    public void EarlierLocalDateRecomputesOriginAndFallsBackForLegacyData(bool hasOrigin, long calendarRevision, string expected)
    {
        var schedule = new HabitSchedule
        {
            Id = "h",
            UserId = "u",
            Status = "active",
            StartDate = "2026-11-01",
            ScheduleVersions = [new() { EffectiveFrom = "2026-11-01", DaysOfWeek = [1, 2, 3, 4, 5, 6, 7] }],
            ReminderEnabled = true,
            ReminderLocalTime = "18:45",
            TimeZoneId = "Etc/GMT+12",
            ReminderFirstEligibleDate = "2026-12-02",
            CalendarRevision = calendarRevision,
            ReminderSettingsChangedAtUtc = hasOrigin ? DateTimeOffset.Parse("2026-12-01T12:30:00Z").UtcDateTime : null
        };
        var due = new ScheduleCalculator().NextHabitDue(schedule, DateTimeOffset.Parse("2026-12-01T12:31:00Z"), null);
        Assert.Equal(expected, due?.LocalDate);
        Assert.Equal(DateTimeOffset.Parse(expected + "T18:45:00-12:00").UtcDateTime, due?.DueAtUtc);
    }

    [Theory]
    [InlineData("2026-12-01T06:44:59Z", "2026-11-30")]
    [InlineData("2026-12-01T06:45:00Z", "2026-11-30")]
    [InlineData("2026-12-01T06:45:01Z", "2026-12-01")]
    public void ReminderOriginPreservesExactDeadlineBoundary(string origin, string expected) =>
        Assert.Equal(expected, HabitTracker.Contracts.ReminderCalendar.FirstEligibleDate(
            DateTimeOffset.Parse(origin).UtcDateTime, "18:45", "Etc/GMT+12", "2099-01-01", 2));
}
