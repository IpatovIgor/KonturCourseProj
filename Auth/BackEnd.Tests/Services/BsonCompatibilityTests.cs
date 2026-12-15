using BackEnd.Models;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace BackEnd.Tests.Services;

public sealed class BsonCompatibilityTests
{
    // Наборы полей зафиксированы по строгим моделям до расширения схемы, независимо от текущих настроек сериализации.
    internal static readonly string[] LegacyUserFields =
        ["_id", "nickName", "email", "passwordHash", "createdAt", "lastLoginAt", "summaryEnabled",
         "summaryLocalTime", "summaryRevision", "timeZoneId", "timeZoneLocked"];
    internal static readonly string[] LegacyHabitFields =
        ["_id", "userId", "name", "description", "startDate", "scheduleVersions", "status", "createdAt",
         "updatedAt", "archivedAt", "archivedDate", "reminderEnabled", "reminderLocalTime",
         "reminderFirstEligibleDate", "revision"];

    [Fact]
    public void DefaultUserCanBeReadByStrictLegacyReader()
    {
        var document = new User { Id = ObjectId.GenerateNewId().ToString() }.ToBsonDocument();
        Assert.Empty(document.Names.Except(LegacyUserFields));
        var read = BsonSerializer.Deserialize<User>(document);
        Assert.Equal("08:00", read.MorningPlan.LocalTime);
        Assert.Equal("20:00", read.EveningPending.LocalTime);
    }

    [Fact]
    public void DefaultHabitCanBeReadByStrictLegacyReader()
    {
        var document = new Habit { Id = ObjectId.GenerateNewId(), ScheduleVersions = [new("2026-11-02", [1])] }.ToBsonDocument();
        Assert.Empty(document.Names.Except(LegacyHabitFields));
        Assert.Empty(document["scheduleVersions"][0].AsBsonDocument.Names.Except(["effectiveFrom", "daysOfWeek"]));
    }

    [Fact]
    public void ActivatedFieldsSurviveBsonRoundTrip()
    {
        var user = new User { CalendarRevision = 2, CalendarWriteRevision = 3, CalendarChangedAtUtc = DateTime.UtcNow };
        user.MorningPlan.Revision = 1;
        user.EveningPending.LocalTime = "22:00";
        var read = BsonSerializer.Deserialize<User>(user.ToBsonDocument());
        Assert.Equal(2, read.CalendarRevision);
        Assert.Equal(3, read.CalendarWriteRevision);
        Assert.NotNull(read.CalendarChangedAtUtc);
        Assert.Equal(1, read.MorningPlan.Revision);
        Assert.Equal("22:00", read.EveningPending.LocalTime);
        var habit = BsonSerializer.Deserialize<Habit>(new Habit { Pauses = [new("2026-11-02", "2026-11-03")] }.ToBsonDocument());
        Assert.Single(habit.Pauses);
    }
}
