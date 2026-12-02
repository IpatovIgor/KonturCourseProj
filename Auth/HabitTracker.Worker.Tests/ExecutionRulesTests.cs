using System.Net;
using System.Net.Http.Json;
using HabitTracker.Contracts;
using HabitTracker.Messaging;
using HabitTracker.Tests;
using HabitTracker.Worker.Clients;
using HabitTracker.Worker.Configuration;
using HabitTracker.Worker.Contracts;
using HabitTracker.Worker.Data;
using HabitTracker.Worker.Models;
using HabitTracker.Worker.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HabitTracker.Worker.Tests;

[Collection("worker-telemetry")]
public sealed class ExecutionRulesTests
{
    [Theory]
    [InlineData("dailySummary", 200, true, 0, "completed")]
    [InlineData("habitReminder", 200, true, 0, "completed")]
    [InlineData("habitReminderSnooze", 200, true, 0, "completed")]
    [InlineData("morningPlan", 200, true, 0, "completed")]
    [InlineData("eveningPending", 200, true, 0, "completed")]
    [InlineData("dailySummary", 200, false, 0, "skipped")]
    [InlineData("dailySummary", 404, false, 0, "skipped")]
    [InlineData("dailySummary", 401, false, 0, "failed")]
    [InlineData("dailySummary", 503, false, 0, "pending")]
    [InlineData("dailySummary", 429, false, 7, "failed")]
    public async Task EligibilityDeterminesDurableStateAndOnlyCompletedJobsEmitNotifications(
        string kind, int code, bool eligible, int failures, string expected)
    {
        var db = new MongoStub();
        db.Transaction<string>();
        db.Transaction<bool>();
        var jobs = db.Collection<Job>("jobs");
        var events = db.Collection<OutboxEvent>("outboxEvents");
        db.Collection<HabitSchedule>("habitSchedules").Projection<string>();
        db.Collection<SummarySchedule>("summarySchedules").Projection<string>();
        using var http = new HttpClient(new Handler(kind, code, eligible));
        var options = Options.Create(new WorkerOptions());
        using var executor = new JobExecutorService(new JobExecutorRepository(db.Database.Object),
            new MongoOutbox(db.Database.Object), new MongoTransactions(db.Client.Object),
            new WorkerApiClient(http, options), new ScheduleRepository(db.Database.Object), new BootstrapReadiness(),
            options, new Clock(), NullLogger<JobExecutorService>.Instance);
        var job = new Job
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            UserId = "507f1f77bcf86cd799439011",
            HabitKey = "507f1f77bcf86cd799439012",
            LocalDate = "2026-12-02",
            TimeZoneId = "UTC",
            DueAtUtc = DateTime.Parse("2026-12-02T12:00:00Z").ToUniversalTime(),
            Status = JobStatus.Running,
            HttpFailureCount = failures,
            LeaseVersion = 2,
            OriginalNotificationId = Guid.NewGuid()
        };
        await executor.ExecuteOneAsync(job, default);
        Assert.Equal(expected, job.Status);
        Assert.Equal(expected, Assert.Single(jobs.Updates).Update["$set"]["status"].AsString);
        Assert.Equal(expected == "completed" ? 1 : 0, events.Inserted.Count);
        if (events.Inserted.Count > 0) Assert.Equal(job.LastCorrelationId, events.Inserted[0].Context.CorrelationId);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-12-02T12:00:00Z");
    }

    private sealed class Handler(string kind, int code, bool eligible) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = new HttpResponseMessage((HttpStatusCode)code);
            if (code == 200)
            {
                response.Content = kind switch
                {
                    JobKind.HabitReminder or JobKind.HabitReminderSnooze => JsonContent.Create(new ReminderEligibility(eligible, "Reading", 1) { TimeZoneId = "UTC" }),
                    JobKind.MorningPlan or JobKind.EveningPending => JsonContent.Create(new DailyListEligibility(eligible,
                        [new NotificationHabitItemV1("507f1f77bcf86cd799439012", "Reading")], 1)
                    { TimeZoneId = "UTC" }),
                    _ => JsonContent.Create(new SummaryEligibility(eligible, 2, 1, 1, 1) { TimeZoneId = "UTC" })
                };
            }
            return Task.FromResult(response);
        }
    }
}
