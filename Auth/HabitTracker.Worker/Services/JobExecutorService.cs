using System.Diagnostics;
using HabitTracker.Observability;
using System.Globalization;
using HabitTracker.Contracts;
using HabitTracker.Messaging;
using HabitTracker.Worker.Clients;
using HabitTracker.Worker.Configuration;
using HabitTracker.Worker.Data;
using HabitTracker.Worker.Models;
using Microsoft.Extensions.Options;

namespace HabitTracker.Worker.Services;

public sealed class JobExecutorService(
    JobExecutorRepository jobs,
    MongoOutbox outbox,
    MongoTransactions transactions,
    WorkerApiClient api,
    ScheduleRepository schedules,
    BootstrapReadiness readiness,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<JobExecutorService> logger) : BackgroundService
{
    internal string Owner { get; } = JobLease.NewOwner();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WaitReadyAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await jobs.ClaimAsync(Owner, clock.GetUtcNow().UtcDateTime,
                    TimeSpan.FromSeconds(options.Value.LeaseSeconds), stoppingToken);
                if (job is null)
                    await Task.Delay(TimeSpan.FromSeconds(options.Value.PollIntervalSeconds), clock, stoppingToken);
                else
                    await ExecuteOneAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Executor iteration failed");
                await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken);
            }
        }
    }

    internal async Task ExecuteOneAsync(Job job, CancellationToken stoppingToken)
    {
        var ambient = Activity.Current;
        var activity = WorkerTelemetry.StartJob(job);
        job.LastCorrelationId = Correlation(job);
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["jobId"] = job.Id,
            ["correlationId"] = job.LastCorrelationId,
            ["eventId"] = job.LastEventId
        });
        WorkerTelemetry.RecordDelay(job.Kind, (clock.GetUtcNow().UtcDateTime - job.DueAtUtc).TotalSeconds);
        var result = "error";
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var renewal = RenewLeaseAsync(job, lease);
        var started = clock.GetTimestamp();
        try
        {
            await ExecuteOwnedAsync(job, lease.Token);
            result = activity?.GetTagItem("job.result") as string ?? job.Status;
        }
        catch (LeaseLostException)
        {
            result = "lease_lost";
            logger.LogWarning("Job {JobId} lost lease", job.Id);
        }
        catch (OperationCanceledException) when (lease.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            result = "lease_lost";
            logger.LogWarning("Job {JobId} cancelled after loss of lease", job.Id);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            result = "cancelled";
            throw;
        }
        catch
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            WorkerTelemetry.RecordDuration(job.Kind, result, clock.GetElapsedTime(started).TotalSeconds);
            activity?.SetTag("job.result", result);
            await lease.CancelAsync();
            await renewal;
            logger.LogInformation("Job {JobId} ({Kind}) finished {Result} in {Duration} ms",
                job.Id, job.Kind, result, clock.GetElapsedTime(started).TotalMilliseconds);
            activity?.Dispose();
            Activity.Current = ambient;
        }
    }

    private async Task RenewLeaseAsync(Job job, CancellationTokenSource lease)
    {
        var interval = TimeSpan.FromSeconds(options.Value.LeaseRenewalSeconds);
        var duration = TimeSpan.FromSeconds(options.Value.LeaseSeconds);
        try
        {
            while (!lease.IsCancellationRequested)
            {
                await Task.Delay(interval, clock, lease.Token);
                if (await jobs.RenewLeaseAsync(job.Id, Owner, job.LeaseVersion, clock.GetUtcNow().UtcDateTime,
                    duration, lease.Token))
                    continue;

                await lease.CancelAsync();
                return;
            }
        }
        catch (OperationCanceledException) when (lease.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not renew lease for job {JobId}", job.Id);
            await lease.CancelAsync();
        }
    }

    private async Task ExecuteOwnedAsync(Job job, CancellationToken ct)
    {
        var zone = await GetTimeZoneAsync(job, ct);
        var requestStarted = clock.GetUtcNow();
        Eligibility result;
        try
        {
            result = await ReadEligibilityAsync(job, ct);
        }
        catch (WorkerApiNotFoundException)
        {
            await FinishAsync(job, JobStatus.Skipped, "not_found", ct);
            return;
        }
        catch (WorkerApiUnauthorizedException)
        {
            logger.LogError("Worker API rejected the configured key for job {JobId}", job.Id);
            await FinishAsync(job, JobStatus.Failed, "unauthorized", ct);
            return;
        }
        catch (WorkerApiContractException ex)
        {
            await FinishAsync(job, JobStatus.Failed, ex.Message, ct);
            return;
        }
        catch (WorkerApiTransientException ex)
        {
            WorkerTelemetry.RecordRetry(job.Kind);
            zone = await GetTimeZoneAsync(job, ct);
            var now = clock.GetUtcNow();
            var failures = job.HttpFailureCount + 1;
            if (job.Kind != JobKind.HabitReminderSnooze && !IsJobDate(job, zone, now))
                await FinishAsync(job, JobStatus.Skipped, "stale_local_date", ct, failures);
            else if (failures >= JobLease.MaxTransientHttpFailures)
                await FinishAsync(job, JobStatus.Failed, ex.Message, ct, failures);
            else
                await RetryAsync(job, zone, now + JobLease.Backoff(failures), ex.Message, ct, failures,
                    validateDate: job.Kind != JobKind.HabitReminderSnooze);
            return;
        }

        zone = await GetTimeZoneAsync(job, ct);
        zone = result.TimeZoneId ?? zone;
        var checkedAt = clock.GetUtcNow();
        if (!IsJobDate(job, zone, checkedAt))
            await FinishAsync(job, JobStatus.Skipped, "stale_local_date", ct);
        else if (result.V2Notification is not null)
            await CompleteV2Async(job, result.V2Notification, ct, result.Revision, zone);
        else if (result.Notification is not null)
            await CompleteAsync(job, result.Notification, ct, result.Revision, zone);
        else if (result.NextDueAt is { } next)
        {
            if (next <= requestStarted)
                await FinishAsync(job, JobStatus.Failed, "invalid_next_due", ct);
            else
                await RetryAsync(job, zone, next, "notDueYet", ct, revision: result.Revision);
        }
        else
            await FinishAsync(job, JobStatus.Skipped, "ineligible", ct, revision: result.Revision,
                scheduledDueAtUtc: result.ScheduledDueAtUtc);
    }

    private async Task<Eligibility> ReadEligibilityAsync(Job job, CancellationToken ct)
    {
        if (job.Kind is JobKind.HabitReminder or JobKind.HabitReminderSnooze)
        {
            var answer = await api.ReminderAsync(job.UserId, job.HabitKey, job.LocalDate, ct, job.Kind == JobKind.HabitReminderSnooze);
            var now = clock.GetUtcNow().UtcDateTime;
            if (job.Kind == JobKind.HabitReminderSnooze)
                return new(answer.Revision, null, null, V2Notification: answer.Eligible
                    ? new NotificationReadyV2(Guid.NewGuid(), now, Correlation(job), job.Id, job.UserId,
                        job.Kind, job.LocalDate, now, HabitId: job.HabitKey, HabitName: answer.HabitName,
                        OriginalNotificationId: job.OriginalNotificationId) : null, TimeZoneId: answer.TimeZoneId);
            return new(answer.Revision, answer.NextDueAtUtc, answer.Eligible
                ? new NotificationReadyV1(Guid.NewGuid(), now, Correlation(job), job.Id, job.UserId,
                    job.Kind, job.LocalDate, now, HabitId: job.HabitKey, HabitName: answer.HabitName)
                : null, answer.ScheduledDueAtUtc?.UtcDateTime, TimeZoneId: answer.TimeZoneId);
        }

        if (job.Kind is JobKind.MorningPlan or JobKind.EveningPending)
        {
            var answer = await api.DailyListAsync(job.UserId, job.Kind, job.LocalDate, ct);
            var now = clock.GetUtcNow().UtcDateTime;
            return new(answer.Revision, answer.NextDueAtUtc, null, V2Notification: answer.Eligible && answer.Items.Length > 0
                ? new NotificationReadyV2(Guid.NewGuid(), now, Correlation(job), job.Id, job.UserId, job.Kind,
                    job.LocalDate, now, Items: answer.Items) : null, TimeZoneId: answer.TimeZoneId);
        }
        var summary = await api.SummaryAsync(job.UserId, job.LocalDate, ct);
        var created = clock.GetUtcNow().UtcDateTime;
        return new(summary.Revision, summary.NextDueAtUtc, summary.Eligible
            ? new NotificationReadyV1(Guid.NewGuid(), created, Correlation(job), job.Id, job.UserId,
                job.Kind, job.LocalDate, created, Planned: summary.Planned, Completed: summary.Completed, Pending: summary.Pending)
            : null, TimeZoneId: summary.TimeZoneId);
    }

    private async Task<string> GetTimeZoneAsync(Job job, CancellationToken ct) =>
        (job.Kind is JobKind.HabitReminder or JobKind.HabitReminderSnooze
            ? await schedules.HabitTimeZoneAsync(job.HabitKey, ct)
            : await schedules.SummaryTimeZoneAsync(job.UserId, ct)) ?? job.TimeZoneId;

    private static bool IsJobDate(Job job, string zone, DateTimeOffset time) =>
        NotificationCalendar.LocalDate(time, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == job.LocalDate;

    private Task RetryAsync(Job job, string zone, DateTimeOffset due, string reason, CancellationToken ct,
        int? failures = null, long? revision = null, bool validateDate = true) =>
        !validateDate || IsJobDate(job, zone, due) && IsJobDate(job, zone, clock.GetUtcNow())
            ? RescheduleAsync(job, due.UtcDateTime, failures, reason, ct, revision)
            : FinishAsync(job, JobStatus.Skipped, "stale_local_date", ct, failures, revision);

    internal async Task CompleteAsync(Job job, NotificationReadyV1 notification, CancellationToken ct,
        long? revision = null, string? zone = null)
    {
        var status = await transactions.RunAsync(async session =>
        {
            var now = clock.GetUtcNow();
            var currentStatus = zone is null || IsJobDate(job, zone, now) ? JobStatus.Completed : JobStatus.Skipped;
            var finished = await jobs.FinishAsync(session, job.Id, Owner, job.LeaseVersion, now.UtcDateTime,
                currentStatus, currentStatus == JobStatus.Skipped ? "stale_local_date" : null, ct, revision: revision);
            if (!finished)
                throw new LeaseLostException();

            if (currentStatus == JobStatus.Completed)
                await outbox.InsertAsync(session, notification,
                    EventContext.Capture(notification.CorrelationId), ct);
            return currentStatus;
        }, ct);
        LogTransition(job, status);
    }

    private async Task CompleteV2Async(Job job, NotificationReadyV2 notification, CancellationToken ct, long revision, string zone)
    {
        var status = await transactions.RunAsync(async session =>
        {
            var now = clock.GetUtcNow();
            var valid = IsJobDate(job, zone, now);
            if (!await jobs.FinishAsync(session, job.Id, Owner, job.LeaseVersion, now.UtcDateTime,
                valid ? JobStatus.Completed : JobStatus.Skipped, valid ? null : "stale_local_date", ct, revision: revision))
                throw new LeaseLostException();
            if (valid) await outbox.InsertAsync(session, notification,
                EventContext.Capture(notification.CorrelationId), ct);
            return valid ? JobStatus.Completed : JobStatus.Skipped;
        }, ct);
        LogTransition(job, status);
    }

    private async Task FinishAsync(Job job, string status, string reason, CancellationToken ct,
        int? failures = null, long? revision = null, DateTime? scheduledDueAtUtc = null)
    {
        await transactions.RunAsync(async session =>
        {
            var finished = await jobs.FinishAsync(session, job.Id, Owner, job.LeaseVersion,
                clock.GetUtcNow().UtcDateTime, status, reason, ct, failures, revision, scheduledDueAtUtc);
            if (!finished)
                throw new LeaseLostException();
            return true;
        }, ct);
        LogTransition(job, status);
    }

    private async Task RescheduleAsync(Job job, DateTime due, int? failures, string reason, CancellationToken ct, long? revision)
    {
        await transactions.RunAsync(async session =>
        {
            var updated = await jobs.RescheduleAsync(session, job.Id, Owner, job.LeaseVersion,
                clock.GetUtcNow().UtcDateTime, due, failures, reason, ct, revision);
            if (!updated)
                throw new LeaseLostException();
            return true;
        }, ct);
        LogTransition(job, JobStatus.Pending);
    }

    private void LogTransition(Job job, string status)
    {
        job.Status = status;
        Activity.Current?.SetTag("job.result", status);
        if (status == JobStatus.Failed) Activity.Current?.SetStatus(ActivityStatusCode.Error);
        logger.LogInformation("Job {JobId} ({Kind}), correlation {CorrelationId}, transitioned to {Status}",
            job.Id, job.Kind, job.LastCorrelationId, status);
    }

    private static Guid Correlation(Job job) =>
        job.LastCorrelationId is { } id && id != Guid.Empty ? id : Guid.NewGuid();

    private sealed record Eligibility(long Revision, DateTimeOffset? NextDueAt, NotificationReadyV1? Notification,
        DateTime? ScheduledDueAtUtc = null, NotificationReadyV2? V2Notification = null, string? TimeZoneId = null);
}
