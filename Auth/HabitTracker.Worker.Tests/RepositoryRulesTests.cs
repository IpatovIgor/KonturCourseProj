using HabitTracker.Contracts;
using HabitTracker.Messaging;
using HabitTracker.Tests;
using HabitTracker.Worker.Contracts;
using HabitTracker.Worker.Data;
using HabitTracker.Worker.Models;
using HabitTracker.Worker.Scheduling;
using MongoDB.Driver;
using Moq;

namespace HabitTracker.Worker.Tests;

public sealed class RepositoryRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TerminalAndRetryWritesRequireCurrentUnexpiredLease(bool ownsLease)
    {
        var db = new MongoStub();
        var jobs = db.Collection<Job>("jobs");
        jobs.MatchedCount = ownsLease ? 1 : 0;
        var repository = new JobExecutorRepository(db.Database.Object);
        var id = Guid.NewGuid();
        Assert.Equal(ownsLease, await repository.RenewLeaseAsync(id, "owner", 3, Now, TimeSpan.FromMinutes(2), default));
        Assert.Equal(ownsLease, await repository.FinishAsync(db.Session.Object, id, "owner", 3, Now,
            JobStatus.Completed, null, default, 2, 7, Now));
        Assert.Equal(ownsLease, await repository.RescheduleAsync(db.Session.Object, id, "owner", 3, Now,
            Now.AddMinutes(1), 2, "notDueYet", default, 8));
        foreach (var write in jobs.Updates)
        {
            Assert.Equal("owner", write.Filter["leaseOwner"].AsString);
            Assert.Equal(3, write.Filter["leaseVersion"].AsInt32);
            Assert.Equal("running", write.Filter["status"].AsString);
            Assert.Equal(Now, write.Filter["leaseUntil"]["$gt"].ToUniversalTime());
        }
        var finished = jobs.Updates[1].Update;
        Assert.Equal("completed", finished["$set"]["status"].AsString);
        Assert.Equal(7, finished["$set"]["scheduleRevision"].AsInt64);
        Assert.True(finished["$unset"].AsBsonDocument.Contains("leaseOwner"));
        Assert.Equal(Now.AddMinutes(1), jobs.Updates[2].Update["$set"]["scheduledDueAtUtc"].ToUniversalTime());
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("running")]
    public async Task ClaimIncrementsFenceAndReturnsTheClaimedOwner(string oldStatus)
    {
        var db = new MongoStub();
        var jobs = db.Collection<Job>("jobs");
        var previous = new Job { Kind = JobKind.DailySummary, UserId = "user", HabitKey = "", LocalDate = "2026-12-02", TimeZoneId = "UTC", Status = oldStatus, LeaseVersion = 2, Attempts = 4 };
        jobs.Mock.Setup(x => x.FindOneAndUpdateAsync(It.IsAny<FilterDefinition<Job>>(), It.IsAny<UpdateDefinition<Job>>(),
                It.IsAny<FindOneAndUpdateOptions<Job, Job>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previous);
        var claimed = await new JobExecutorRepository(db.Database.Object).ClaimAsync("second", Now, TimeSpan.FromMinutes(2), default);
        Assert.NotNull(claimed);
        Assert.Equal(3, claimed.LeaseVersion);
        Assert.Equal(5, claimed.Attempts);
        Assert.Equal("second", claimed.LeaseOwner);
        Assert.Equal(Now.AddMinutes(2), claimed.LeaseUntil);
    }

    [Theory]
    [InlineData("pending", 0, null, true)]
    [InlineData("pending", 2, "unavailable", true)]
    [InlineData("running", 0, null, false)]
    [InlineData("completed", 0, null, true)]
    [InlineData("skipped", 0, "ineligible", true)]
    public async Task ScheduleRefreshRespectsRunningJobsAndPreservesBackoff(string status, int failures, string? error, bool advanced)
    {
        var db = new MongoStub();
        var jobs = db.Collection<Job>("jobs");
        var old = new Job
        {
            UserId = "user",
            HabitKey = "habit",
            LocalDate = "2026-12-02",
            TimeZoneId = "UTC",
            Kind = JobKind.HabitReminder,
            Status = status,
            HttpFailureCount = failures,
            LastErrorCode = error,
            ScheduleRevision = 1,
            DueAtUtc = Now.AddMinutes(5),
            ScheduledDueAtUtc = Now
        };
        jobs.Reads.Enqueue([old]);
        var next = new Job
        {
            UserId = "user",
            HabitKey = "habit",
            LocalDate = "2026-12-02",
            Kind = JobKind.HabitReminder,
            ScheduleRevision = 2,
            DueAtUtc = Now.AddMinutes(1),
            ScheduledDueAtUtc = Now.AddMinutes(1),
            TimeZoneId = "UTC"
        };
        Assert.Equal(advanced, await new JobRepository(db.Database.Object).UpsertPendingAsync(db.Session.Object, next, default));
        if (status is "completed" or "running") Assert.Empty(jobs.Updates);
        else
        {
            var update = Assert.Single(jobs.Updates).Update["$set"];
            Assert.Equal(failures > 0 ? old.DueAtUtc : next.DueAtUtc, update["dueAtUtc"].ToUniversalTime());
            Assert.Equal(2, update["scheduleRevision"].AsInt64);
            if (status == "skipped") Assert.Equal("pending", update["status"].AsString);
        }
    }

    [Fact]
    public async Task NewLogicalJobIsInsertedAndOldRevisionIsIgnored()
    {
        var db = new MongoStub();
        var jobs = db.Collection<Job>("jobs");
        jobs.Reads.Enqueue([]);
        jobs.Reads.Enqueue([new Job { Kind = JobKind.DailySummary, UserId = "user", HabitKey = "", LocalDate = "2026-12-02", TimeZoneId = "UTC", ScheduleRevision = 9 }]);
        var repository = new JobRepository(db.Database.Object);
        var next = new Job { Kind = JobKind.DailySummary, UserId = "user", HabitKey = "", LocalDate = "2026-12-02", TimeZoneId = "UTC", ScheduleRevision = 2 };
        Assert.True(await repository.UpsertPendingAsync(db.Session.Object, next, default));
        Assert.Same(next, Assert.Single(jobs.Inserted));
        Assert.True(await repository.UpsertPendingAsync(db.Session.Object, next, default));
        Assert.Empty(jobs.Updates);
    }

    [Fact]
    public async Task ProjectorPreservesConsumedSlotAndRejectsDuplicateRevision()
    {
        var db = new MongoStub();
        db.Collection<UserCalendarProjection>("userCalendars");
        var habits = db.Collection<HabitSchedule>("habitSchedules");
        var projector = new ScheduleProjector(new ScheduleCalculator());
        var snapshot = new HabitScheduleSnapshot("user", "habit", 1, "active", "2026-12-01",
            [new("2026-12-01", [1, 2, 3, 4, 5, 6, 7])], "UTC", true, "20:00")
        { ReminderFirstEligibleDate = "2026-12-01" };
        var correlation = Guid.NewGuid();
        Assert.True(await projector.ApplyHabitAsync(db.Session.Object, habits.Mock.Object, snapshot,
            Guid.NewGuid(), correlation, null, Now, default, "vendor=1"));
        var first = Assert.Single(habits.Replaced);
        Assert.Equal("2026-12-02", first.NextLocalDate);
        Assert.Equal("vendor=1", first.LastTraceState);
        habits.Reads.Enqueue([first]);
        Assert.False(await projector.ApplyHabitAsync(db.Session.Object, habits.Mock.Object, snapshot,
            null, correlation, null, Now, default));
        habits.Reads.Enqueue([first]);
        Assert.True(await projector.ApplyHabitAsync(db.Session.Object, habits.Mock.Object, snapshot with { Revision = 2 },
            null, correlation, null, Now, default));
        Assert.Equal(first.NextDueAtUtc, habits.Replaced[1].NextDueAtUtc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SummaryProjectionUsesLatestCalendarAndSkipsElapsedSlot(bool enabled)
    {
        var db = new MongoStub();
        var calendars = db.Collection<UserCalendarProjection>("userCalendars");
        calendars.Reads.Enqueue([new UserCalendarProjection { Id = "user", Revision = 2, TimeZoneId = "UTC" }]);
        var summaries = db.Collection<SummarySchedule>("summarySchedules");
        var snapshot = new SummaryScheduleSnapshot("user", 1, enabled, "10:00", "Asia/Yekaterinburg");
        Assert.True(await new ScheduleProjector(new ScheduleCalculator()).ApplySummaryAsync(db.Session.Object,
            summaries.Mock.Object, snapshot, null, Guid.NewGuid(), null, Now, default));
        var saved = Assert.Single(summaries.Replaced);
        Assert.Equal("UTC", saved.TimeZoneId);
        Assert.Equal(2, saved.CalendarRevision);
        Assert.Equal(enabled ? "2026-12-03" : null, saved.NextLocalDate);
    }
}
