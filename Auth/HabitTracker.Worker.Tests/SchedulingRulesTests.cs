using HabitTracker.Contracts;
using HabitTracker.Tests;
using HabitTracker.Worker.Configuration;
using HabitTracker.Worker.Contracts;
using HabitTracker.Worker.Data;
using HabitTracker.Worker.Models;
using HabitTracker.Worker.Scheduling;
using HabitTracker.Worker.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HabitTracker.Worker.Tests;

public sealed class SchedulingRulesTests
{
    private const string User = "507f1f77bcf86cd799439011";
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-02T12:00:00Z");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SchedulerCreatesDueJobsAndAdvancesEachCalendar(bool compareAndSwapSucceeds)
    {
        var db = new MongoStub();
        db.Transaction<bool>();
        var habits = db.Collection<HabitSchedule>("habitSchedules");
        var summaries = db.Collection<SummarySchedule>("summarySchedules");
        var jobs = db.Collection<Job>("jobs");
        var correlation = Guid.NewGuid();
        habits.Reads.Enqueue([new HabitSchedule
        {
            Id = "habit", UserId = User, Status = "active", StartDate = "2026-12-01",
            ScheduleVersions = [new() { EffectiveFrom = "2026-12-01", DaysOfWeek = [1, 2, 3, 4, 5, 6, 7] }],
            ReminderEnabled = true, ReminderLocalTime = "10:00", TimeZoneId = "UTC",
            NextLocalDate = "2026-12-02", NextDueAtUtc = Now.AddHours(-2).UtcDateTime,
            LastCorrelationId = correlation, Revision = 4
        }]);
        summaries.Reads.Enqueue([new SummarySchedule
        {
            Id = User, Enabled = true, LocalTime = "11:00", TimeZoneId = "UTC",
            NextLocalDate = "2026-12-02", NextDueAtUtc = Now.AddHours(-1).UtcDateTime, Revision = 5
        }]);
        habits.MatchedCount = summaries.MatchedCount = compareAndSwapSucceeds ? 1 : 0;
        using var scheduler = new SchedulerService(new ScheduleRepository(db.Database.Object), new JobRepository(db.Database.Object),
            new ScheduleCalculator(), new MongoTransactions(db.Client.Object), new BootstrapReadiness(),
            Options.Create(new WorkerOptions()), new Clock(), NullLogger<SchedulerService>.Instance);
        await scheduler.TickAsync(default);
        Assert.Equal(compareAndSwapSucceeds ? 2 : 3, habits.ReadCount);
        Assert.Equal(compareAndSwapSucceeds ? 1 : 2, summaries.ReadCount);
        Assert.Equal(2, jobs.Inserted.Count);
        var reminder = Assert.Single(jobs.Inserted, x => x.Kind == JobKind.HabitReminder);
        Assert.Equal(correlation, reminder.LastCorrelationId);
        Assert.Equal(4, reminder.ScheduleRevision);
        Assert.Equal("2026-12-03", Assert.Single(habits.Updates).Update["$set"]["nextLocalDate"].AsString);
        Assert.Equal("2026-12-03", Assert.Single(summaries.Updates).Update["$set"]["nextLocalDate"].AsString);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DailySettingsUseAuthoritativeCalendarAndDoNotReplayElapsedDay(bool enabled)
    {
        var db = new MongoStub();
        db.Transaction<bool>();
        var lists = db.Collection<DailyListSchedule>("dailyListSchedules");
        var calendars = db.Collection<UserCalendarProjection>("userCalendars");
        calendars.Reads.Enqueue([new() { Id = User, Revision = 3, TimeZoneId = "UTC", ChangedAtUtc = Now.UtcDateTime }]);
        var service = new ExtendedSchedules(db.Database.Object, new MongoTransactions(db.Client.Object), new(), new Clock());
        await service.ApplyDailyAsync(new(User, JobKind.MorningPlan, 2, enabled, "10:00", "Asia/Yekaterinburg", null, 1), default);
        var saved = Assert.Single(lists.Replaced);
        Assert.Equal(3, saved.CalendarRevision);
        Assert.Equal("UTC", saved.TimeZoneId);
        Assert.Equal(enabled ? "2026-12-03" : null, saved.NextLocalDate);
        lists.Reads.Enqueue([saved]);
        await service.ApplyDailyAsync(new(User, JobKind.MorningPlan, 1, true, "10:00", "UTC", null), default);
        Assert.Single(lists.Replaced);
    }

    [Fact]
    public async Task CalendarIgnoresOldEventsAndMarksNewRevisionForReconciliation()
    {
        var db = new MongoStub();
        db.Transaction<bool>();
        var calendars = db.Collection<UserCalendarProjection>("userCalendars");
        var service = new ExtendedSchedules(db.Database.Object, new MongoTransactions(db.Client.Object), new(), new Clock());
        await service.ApplyCalendarAsync(new(User, "UTC", 2, Now.UtcDateTime), default);
        var saved = Assert.Single(calendars.Replaced);
        Assert.True(saved.ReconciliationPending);
        calendars.Reads.Enqueue([saved]);
        await service.ApplyCalendarAsync(new(User, "UTC", 1, Now.UtcDateTime), default);
        Assert.Single(calendars.Replaced);
    }

    [Fact]
    public async Task SnoozeRetainsOriginalIdentityAndOnlyCreatesOneLogicalRepeat()
    {
        var db = new MongoStub();
        db.Transaction<bool>();
        var jobs = db.Collection<Job>("jobs");
        db.Collection<UserCalendarProjection>("userCalendars");
        var id = Guid.NewGuid();
        var original = new Job
        {
            Id = id,
            UserId = User,
            Kind = JobKind.HabitReminder,
            HabitKey = "habit",
            LocalDate = "2026-12-02",
            TimeZoneId = "UTC",
            Status = JobStatus.Completed
        };
        jobs.Reads.Enqueue([original]);
        var message = new ReminderSnoozedV1(Guid.NewGuid(), Now.UtcDateTime, Guid.NewGuid(), id, User,
            "habit", "2026-12-02", Now.AddMinutes(30).UtcDateTime);
        var service = new ExtendedSchedules(db.Database.Object, new MongoTransactions(db.Client.Object), new(), new Clock());
        await service.SnoozeAsync(message, default);
        var saved = Assert.Single(jobs.Inserted);
        Assert.Equal(id, saved.OriginalNotificationId);
        Assert.Equal(message.DueAtUtc, saved.DueAtUtc);
        Assert.Equal(message.CorrelationId, saved.LastCorrelationId);
        jobs.Reads.Enqueue([original]);
        jobs.Projection(new MongoDB.Bson.BsonDocument("_id", saved.Id.ToString()));
        await service.SnoozeAsync(message, default);
        Assert.Single(jobs.Inserted);
    }

    [Fact]
    public async Task DueDailyListCreatesOneJobAndAdvancesToTomorrow()
    {
        var db = new MongoStub();
        db.Transaction<bool>();
        db.Collection<UserCalendarProjection>("userCalendars");
        var lists = db.Collection<DailyListSchedule>("dailyListSchedules");
        var jobs = db.Collection<Job>("jobs");
        var list = new DailyListSchedule
        {
            Id = User + ":morningPlan",
            UserId = User,
            Kind = JobKind.MorningPlan,
            TimeZoneId = "UTC",
            LocalTime = "10:00",
            Enabled = true,
            NextLocalDate = "2026-12-02",
            NextDueAtUtc = Now.AddHours(-2).UtcDateTime
        };
        lists.Reads.Enqueue([list]);
        lists.Reads.Enqueue([list]);
        await new ExtendedSchedules(db.Database.Object, new MongoTransactions(db.Client.Object), new(), new Clock()).TickAsync(default);
        Assert.Equal(JobKind.MorningPlan, Assert.Single(jobs.Inserted).Kind);
        Assert.Equal("2026-12-03", Assert.Single(lists.Replaced).NextLocalDate);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
