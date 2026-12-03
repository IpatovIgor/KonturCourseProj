using HabitTracker.Worker.Models;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace HabitTracker.Worker.Tests.Scheduling;

public sealed class BsonCompatibilityTests
{
    [Fact]
    public void DefaultHabitProjectionHasOnlyLegacyFields()
    {
        var document = new HabitSchedule
        {
            Id = "habit",
            UserId = "owner",
            Status = "active",
            StartDate = "2026-11-02",
            ScheduleVersions = [],
            TimeZoneId = "UTC",
            ReminderLocalTime = "20:00"
        }.ToBsonDocument();
        Assert.Empty(document.Names.Except(new[] { "_id", "userId", "revision", "status", "startDate",
            "scheduleVersions", "timeZoneId", "reminderEnabled", "reminderLocalTime", "reminderFirstEligibleDate",
            "nextDueAtUtc", "nextLocalDate", "lastEventId", "lastCorrelationId", "lastTraceState", "lastTraceParent" }));
    }

    [Fact]
    public void DefaultSummaryProjectionHasOnlyLegacyFields()
    {
        var document = new SummarySchedule { Id = "owner", LocalTime = "21:00", TimeZoneId = "UTC" }.ToBsonDocument();
        Assert.Empty(document.Names.Except(new[] { "_id", "revision", "enabled", "localTime", "timeZoneId",
            "nextDueAtUtc", "nextLocalDate", "lastEventId", "lastCorrelationId", "lastTraceState", "lastTraceParent" }));
    }

    [Fact]
    public void ActivatedProjectionsPreserveCalendarAndPauseData()
    {
        var habit = new HabitSchedule
        {
            Id = "habit",
            UserId = "owner",
            Status = "active",
            StartDate = "2026-11-02",
            ScheduleVersions = [],
            TimeZoneId = "UTC",
            ReminderLocalTime = "20:00",
            CalendarRevision = 2,
            Pauses = [new("2026-11-02", "2026-11-03")]
        };
        var read = BsonSerializer.Deserialize<HabitSchedule>(habit.ToBsonDocument());
        Assert.Equal(2, read.CalendarRevision);
        Assert.Equal("2026-11-02", Assert.Single(read.Pauses).From);
        var summary = new SummarySchedule { Id = "owner", LocalTime = "21:00", TimeZoneId = "UTC", CalendarRevision = 2 };
        Assert.Equal(2, BsonSerializer.Deserialize<SummarySchedule>(summary.ToBsonDocument()).CalendarRevision);
    }
}
