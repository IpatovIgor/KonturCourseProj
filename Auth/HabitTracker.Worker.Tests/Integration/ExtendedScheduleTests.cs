using MongoDB.Bson;
using HabitTracker.Contracts;
using HabitTracker.Worker.Data;
using HabitTracker.Worker.Models;
using HabitTracker.Worker.Scheduling;
using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;

namespace HabitTracker.Worker.Tests.Integration;
[Trait("Category", "Integration")]
[Collection("worker-infra")]
public sealed class ExtendedScheduleTests(WorkerInfrastructureFixture fixture)
{
    private const string User = "507f1f77bcf86cd799439011";
    private ExtendedSchedules Service(TestClock clock) => new(fixture.Database,
        new MongoTransactions(fixture.MongoClient), new ScheduleCalculator(), clock);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReminderCalendarRepairSurvivesLegacyDataAndLateSettingEvent(bool hasOrigin)
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-01T12:30:00Z"));
        var user = ObjectId.GenerateNewId().ToString();
        var id = ObjectId.GenerateNewId().ToString();
        var origin = hasOrigin ? clock.Now.UtcDateTime : (DateTime?)null;
        var habits = fixture.Database.GetCollection<HabitSchedule>("habitSchedules");
        await habits.InsertOneAsync(new HabitSchedule
        {
            Id = id,
            UserId = user,
            Status = "active",
            Revision = 1,
            StartDate = "2026-11-01",
            ScheduleVersions = [new() { EffectiveFrom = "2026-11-01", DaysOfWeek = [1, 2, 3, 4, 5, 6, 7] }],
            ReminderEnabled = true,
            ReminderLocalTime = "18:45",
            TimeZoneId = "Etc/GMT+12",
            ReminderFirstEligibleDate = "2026-12-02",
            ReminderSettingsChangedAtUtc = origin,
            CalendarRevision = 3,
            NextLocalDate = "2026-12-02",
            NextDueAtUtc = DateTimeOffset.Parse("2026-12-03T06:45:00Z").UtcDateTime
        });
        // Прежняя версия Worker уже сохранила ревизию календаря, но оставила первую допустимую дату из старого пояса.
        await fixture.Database.GetCollection<UserCalendarProjection>("userCalendars").InsertOneAsync(new()
        {
            Id = user,
            TimeZoneId = "Etc/GMT+12",
            Revision = 3,
            ChangedAtUtc = clock.Now.UtcDateTime,
            ReconciliationPending = false,
            ReconciliationVersion = 1
        });
        var initializer = fixture.Services.GetRequiredService<MongoIndexInitializer>();
        await initializer.InitializeAsync(default);
        await Service(clock).TickAsync(default);
        var repaired = await habits.Find(x => x.Id == id).SingleAsync();
        Assert.Equal("2026-12-01", repaired.NextLocalDate);
        Assert.Equal(DateTimeOffset.Parse("2026-12-02T06:45:00Z").UtcDateTime, repaired.NextDueAtUtc);
        Assert.Equal(1, repaired.ReminderCalendarVersion);

        // Более новая ревизия настройки создана до события смены пояса; сохраняем пояс из актуальной ревизии календаря.
        var snapshot = new HabitTracker.Worker.Contracts.HabitScheduleSnapshot(user, id, 2, "active", "2026-11-01",
            [new("2026-11-01", [1, 2, 3, 4, 5, 6, 7])], "Pacific/Kiritimati", true, "18:45")
        { ReminderFirstEligibleDate = "2026-12-02", ReminderSettingsChangedAtUtc = origin, CalendarRevision = 2 };
        await new MongoTransactions(fixture.MongoClient).RunAsync(session =>
            new ScheduleProjector(new()).ApplyHabitAsync(session, habits, snapshot, null, Guid.NewGuid(), null, clock.Now, default), default);
        var updated = await habits.Find(x => x.Id == id).SingleAsync();
        Assert.Equal("Etc/GMT+12", updated.TimeZoneId);
        Assert.Equal(3, updated.CalendarRevision);
        Assert.Equal("2026-12-01", updated.NextLocalDate);
        Assert.Equal(origin, updated.ReminderSettingsChangedAtUtc);
        await initializer.InitializeAsync(default);
        Assert.False((await fixture.Database.GetCollection<UserCalendarProjection>("userCalendars").Find(x => x.Id == user).SingleAsync()).ReconciliationPending);
    }

    [Fact]
    public async Task StartupUpgradeRepairsAlreadyCurrentCalendarWithLegacyDateFloorOnlyOnce()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-11-19T16:00:00Z"));
        var user = ObjectId.GenerateNewId().ToString();
        var calendars = fixture.Database.GetCollection<BsonDocument>("userCalendars");
        var lists = fixture.Database.GetCollection<BsonDocument>("dailyListSchedules");
        var calendar = new UserCalendarProjection
        {
            Id = user,
            TimeZoneId = "America/Los_Angeles",
            Revision = 1,
            ChangedAtUtc = clock.Now.UtcDateTime,
            ReconciliationPending = false
        }.ToBsonDocument();
        calendar.Remove("ReconciliationVersion");
        await calendars.InsertOneAsync(calendar);
        var list = new DailyListSchedule
        {
            Id = user + ":eveningPending",
            UserId = user,
            Kind = JobKind.EveningPending,
            Revision = 1,
            Enabled = true,
            LocalTime = "20:00",
            TimeZoneId = "America/Los_Angeles",
            CalendarRevision = 1,
            FirstEligibleDate = "2026-11-20",
            NextLocalDate = "2026-11-20",
            NextDueAtUtc = DateTimeOffset.Parse("2026-11-21T04:00:00Z").UtcDateTime
        }.ToBsonDocument();
        list.Remove("CalendarFloorVersion");
        await lists.InsertOneAsync(list);
        var initializer = fixture.Services.GetRequiredService<MongoIndexInitializer>();
        await initializer.InitializeAsync(default);
        await Service(clock).TickAsync(default);
        var saved = await fixture.Database.GetCollection<DailyListSchedule>("dailyListSchedules").Find(x => x.UserId == user).SingleAsync();
        Assert.Equal("2026-11-19", saved.FirstEligibleDate);
        Assert.Equal(DateTimeOffset.Parse("2026-11-20T04:00:00Z").UtcDateTime, saved.NextDueAtUtc);
        Assert.Equal(1, saved.CalendarFloorVersion);
        await initializer.InitializeAsync(default);
        Assert.False((await fixture.Database.GetCollection<UserCalendarProjection>("userCalendars").Find(x => x.Id == user).SingleAsync()).ReconciliationPending);
    }

    [Fact]
    public async Task LegacySchedulesResumeInBoundedBatchesAndCalendarMarkerIsCleared()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-11-19T10:00:00Z"));
        var user = ObjectId.GenerateNewId().ToString();
        var rawHabits = fixture.Database.GetCollection<BsonDocument>("habitSchedules");
        var legacy = Enumerable.Range(0, 101).Select(_ => new HabitSchedule
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserId = user,
            Revision = 1,
            Status = "active",
            StartDate = "2026-11-01",
            ScheduleVersions = [],
            TimeZoneId = "UTC",
            ReminderLocalTime = "08:00",
            ReminderEnabled = false
        }.ToBsonDocument()).ToArray();
        foreach (var doc in legacy) doc.Remove("calendarRevision");
        await rawHabits.InsertManyAsync(legacy);
        var summary = new SummarySchedule { Id = user, Revision = 1, Enabled = false, LocalTime = "08:00", TimeZoneId = "UTC" }.ToBsonDocument();
        summary.Remove("calendarRevision");
        await fixture.Database.GetCollection<BsonDocument>("summarySchedules").InsertOneAsync(summary);
        var service = Service(clock);
        await service.ApplyCalendarAsync(new(user, "America/Los_Angeles", 1, clock.Now.UtcDateTime), default);
        await service.TickAsync(default);
        var habits = fixture.Database.GetCollection<HabitSchedule>("habitSchedules");
        Assert.Equal(100, await habits.CountDocumentsAsync(x => x.UserId == user && x.CalendarRevision == 1));
        var calendars = fixture.Database.GetCollection<UserCalendarProjection>("userCalendars");
        Assert.True((await calendars.Find(x => x.Id == user).SingleAsync()).ReconciliationPending);
        // Создаём сервис заново: незавершённое согласование календаря должно продолжиться после перезапуска процесса.
        await Service(clock).TickAsync(default);
        Assert.Equal(101, await habits.CountDocumentsAsync(x => x.UserId == user && x.CalendarRevision == 1));
        Assert.False((await calendars.Find(x => x.Id == user).SingleAsync()).ReconciliationPending);
        Assert.Equal("America/Los_Angeles", (await fixture.Database.GetCollection<SummarySchedule>("summarySchedules").Find(x => x.Id == user).SingleAsync()).TimeZoneId);
        var index = await calendars.Indexes.ListAsync();
        Assert.Contains(await index.ToListAsync(), x => x["name"] == "ix_calendar_reconciliation");
        await service.ApplyCalendarAsync(new(ObjectId.GenerateNewId().ToString(), "UTC", 0, null), default);
        Assert.False(await calendars.Find(x => x.Revision == 0 && x.ReconciliationPending).AnyAsync());
    }

    [Fact]
    public async Task TokyoDateFloorIsRecomputedForNearestLosAngelesDeadline()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-11-19T16:00:00Z"));
        var user = ObjectId.GenerateNewId().ToString();
        var service = Service(clock);
        await service.ApplyDailyAsync(new(user, JobKind.EveningPending, 1, true, "20:00", "Asia/Tokyo", "2026-11-20", 0), default);
        await service.ApplyCalendarAsync(new(user, "America/Los_Angeles", 1, clock.Now.UtcDateTime), default);
        await service.TickAsync(default);
        var list = await fixture.Database.GetCollection<DailyListSchedule>("dailyListSchedules").Find(x => x.UserId == user).SingleAsync();
        Assert.Equal("2026-11-19", list.FirstEligibleDate);
        Assert.Equal("2026-11-19", list.NextLocalDate);
        Assert.Equal(DateTimeOffset.Parse("2026-11-20T04:00:00Z").UtcDateTime, list.NextDueAtUtc);
        // Новое событие настройки со старой ревизией календаря не должно возвращать первую допустимую дату, рассчитанную для Токио.
        await service.ApplyDailyAsync(new(user, JobKind.EveningPending, 2, true, "20:00", "Asia/Tokyo", "2026-11-20", 0), default);
        list = await fixture.Database.GetCollection<DailyListSchedule>("dailyListSchedules").Find(x => x.UserId == user).SingleAsync();
        Assert.Equal("2026-11-19", list.NextLocalDate);
        Assert.Equal(1, list.CalendarRevision);
    }

    [Fact]
    public async Task TwoDailySchedulersCreateOneLogicalJob()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-11-19T10:00:00Z"));
        var user = ObjectId.GenerateNewId().ToString();
        await Service(clock).ApplyDailyAsync(new(user, JobKind.MorningPlan, 1, true, "10:01", "UTC", null, 0), default);
        clock.Now = clock.Now.AddMinutes(2);
        await Task.WhenAll(Service(clock).TickAsync(default), Service(clock).TickAsync(default));
        Assert.Single(await fixture.Database.GetCollection<Job>("jobs").Find(x => x.UserId == user).ToListAsync());
    }

    [Fact]
    public async Task DailyListSchedulesOnceAndCalendarChangeMovesNextDeadline()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-11-19T10:00:00Z"));
        var service = Service(clock);
        var user = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var jobs = fixture.Database.GetCollection<Job>("jobs");
        await service.ApplyDailyAsync(new(user, "morningPlan", 1, true, "10:30", "UTC", null, 0), default);
        await service.TickAsync(default);
        Assert.False(await jobs.Find(x => x.UserId == user).AnyAsync());

        clock.Now = clock.Now.AddMinutes(31);
        await service.TickAsync(default);
        await service.TickAsync(default);
        var job = await jobs.Find(x => x.UserId == user).SingleAsync();
        Assert.Equal("2026-11-19", job.LocalDate);
        Assert.Equal(JobKind.MorningPlan, job.Kind);

        await service.ApplyCalendarAsync(new(user, "Europe/Moscow", 1, clock.Now.UtcDateTime), default);
        await service.TickAsync(default);
        var schedule = await fixture.Database.GetCollection<DailyListSchedule>("dailyListSchedules")
            .Find(x => x.UserId == user).SingleAsync();
        Assert.Equal("2026-11-20", schedule.NextLocalDate);
        Assert.Equal(DateTimeOffset.Parse("2026-11-20T07:30:00Z").UtcDateTime, schedule.NextDueAtUtc);
        Assert.Single(await jobs.Find(x => x.UserId == user).ToListAsync());
    }

    [Fact]
    public async Task OlderCalendarDoesNotOverwriteNewerDailyListAndOlderSettingsAreIgnored()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-11-19T10:00:00Z"));
        var service = Service(clock);
        await fixture.Database.GetCollection<DailyListSchedule>("dailyListSchedules").DeleteManyAsync(x => x.UserId == User);
        await fixture.Database.GetCollection<UserCalendarProjection>("userCalendars").DeleteManyAsync(x => x.Id == User);
        await service.ApplyCalendarAsync(new(User, "UTC", 1, clock.Now.UtcDateTime), default);
        await service.ApplyDailyAsync(new(User, "morningPlan", 4, true, "08:00", "Asia/Yekaterinburg", "2026-11-20", 2), default);
        await service.ApplyDailyAsync(new(User, "morningPlan", 3, true, "07:00", "UTC", null, 1), default);
        var saved = await fixture.Database.GetCollection<DailyListSchedule>("dailyListSchedules").Find(x => x.UserId == User).SingleAsync();
        Assert.Equal("Asia/Yekaterinburg", saved.TimeZoneId);
        Assert.Equal(2, saved.CalendarRevision);
        Assert.Equal("08:00", saved.LocalTime);
        Assert.Equal("2026-11-20", saved.NextLocalDate);
    }

    [Fact]
    public async Task SnoozeRequiresCompletedOwnedReminderAndIsIdempotent()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-11-19T10:00:00Z"));
        var service = Service(clock);
        var id = Guid.NewGuid();
        var user = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var jobs = fixture.Database.GetCollection<Job>("jobs");
        await jobs.InsertOneAsync(new Job
        {
            Id = id,
            UserId = user,
            Kind = JobKind.HabitReminder,
            HabitKey = "habit",
            LocalDate = "2026-11-19",
            TimeZoneId = "UTC",
            DueAtUtc = clock.Now.UtcDateTime,
            Status = JobStatus.Completed,
            LastUpdatedAtUtc = clock.Now.UtcDateTime
        });
        var message = new ReminderSnoozedV1(Guid.NewGuid(), clock.Now.UtcDateTime, Guid.NewGuid(), id, user,
            "habit", "2026-11-19", clock.Now.AddMinutes(30).UtcDateTime);
        await Assert.ThrowsAsync<HabitTracker.Worker.Contracts.InvalidScheduleException>(() => service.SnoozeAsync(message with { UserId = User }, default));
        await service.SnoozeAsync(message, default);
        await service.SnoozeAsync(message with { EventId = Guid.NewGuid() }, default);
        var repeat = await jobs.Find(x => x.UserId == user && x.Kind == JobKind.HabitReminderSnooze).SingleAsync();
        Assert.Equal(id, repeat.OriginalNotificationId);
        Assert.Equal(message.DueAtUtc, repeat.DueAtUtc);
    }
}
