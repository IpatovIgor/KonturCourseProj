using HabitTracker.Worker.Services;
using HabitTracker.Observability;
using System.Diagnostics;
using HabitTracker.Worker.Models;
using MongoDB.Driver;

namespace HabitTracker.Worker.Data;

public interface IPendingJobCounter
{
    Task<long> CountPendingAsync(CancellationToken ct);
}

public sealed class JobExecutorRepository(IMongoDatabase database) : IPendingJobCounter
{
    private readonly IMongoCollection<Job> _jobs = database.GetCollection<Job>("jobs");

    public async Task<long> CountPendingAsync(CancellationToken ct)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("mongodb.jobs.count_pending", ActivityKind.Client);
        return await _jobs.CountDocumentsAsync(x => x.Status == JobStatus.Pending,
            new CountOptions { MaxTime = TimeSpan.FromSeconds(2) }, ct);
    }

    // Захват: pending с DueAtUtc <= now ИЛИ running с истёкшим lease.
    public async Task<Job?> ClaimAsync(string owner, DateTime now, TimeSpan lease, CancellationToken ct)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("mongodb.jobs.claim", ActivityKind.Client);
        var claimable = Builders<Job>.Filter.Or(
            Builders<Job>.Filter.And(
                Builders<Job>.Filter.Eq(x => x.Status, JobStatus.Pending),
                Builders<Job>.Filter.Lte(x => x.DueAtUtc, now)),
            Builders<Job>.Filter.And(
                Builders<Job>.Filter.Eq(x => x.Status, JobStatus.Running),
                Builders<Job>.Filter.Lte(x => x.LeaseUntil, now)));

        var update = Builders<Job>.Update
            .Set(x => x.Status, JobStatus.Running)
            .Set(x => x.LeaseOwner, owner)
            .Set(x => x.LeaseUntil, now + lease)
            .Inc(x => x.LeaseVersion, 1)
            .Inc(x => x.Attempts, 1)
            .Set(x => x.LastUpdatedAtUtc, now);

        var job = await _jobs.FindOneAndUpdateAsync(claimable, update, new()
        {
            Sort = Builders<Job>.Sort.Ascending(x => x.DueAtUtc).Ascending(x => x.Id),
            ReturnDocument = ReturnDocument.Before
        }, ct);
        if (job is null) return null;
        if (job.Status == JobStatus.Running) WorkerTelemetry.RecordExpiredLease(job.Kind);
        job.Status = JobStatus.Running;
        job.LeaseOwner = owner;
        job.LeaseUntil = now + lease;
        job.LeaseVersion++;
        job.Attempts++;
        job.LastUpdatedAtUtc = now;
        return job;
    }

    // Продлеваем аренду только при действующем владении и совпадении её версии.
    public async Task<bool> RenewLeaseAsync(Guid id, string owner, int leaseVersion, DateTime now, TimeSpan lease, CancellationToken ct)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("mongodb.jobs.update", ActivityKind.Client);
        var filter = OwnedRunning(id, owner, leaseVersion, now);
        var update = Builders<Job>.Update.Set(x => x.LeaseUntil, now + lease);
        var result = await _jobs.UpdateOneAsync(filter, update, cancellationToken: ct);
        return result.MatchedCount == 1;
    }

    // Завершить задание может только владелец действующей аренды с совпадающей версией.
    public async Task<bool> FinishAsync(
        IClientSessionHandle session, Guid id, string owner, int leaseVersion, DateTime now,
        string status, string? errorCode, CancellationToken ct, int? httpFailureCount = null, long? revision = null,
        DateTime? scheduledDueAtUtc = null)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("mongodb.jobs.update", ActivityKind.Client);
        var filter = OwnedRunning(id, owner, leaseVersion, now);
        var update = Builders<Job>.Update
            .Set(x => x.Status, status)
            .Set(x => x.LastErrorCode, errorCode)
            .Set(x => x.LastUpdatedAtUtc, now)
            .Unset(x => x.LeaseOwner)
            .Unset(x => x.LeaseUntil);
        if (httpFailureCount is { } count)
            update = update.Set(x => x.HttpFailureCount, count);
        if (revision is { } checkedRevision)
            update = update.Set(x => x.ScheduleRevision, checkedRevision);
        if (scheduledDueAtUtc is { } scheduled)
            update = update.Set(x => x.ScheduledDueAtUtc, scheduled);
        var result = await _jobs.UpdateOneAsync(session, filter, update, cancellationToken: ct);
        return result.MatchedCount == 1;
    }

    // Перенести задание на новый срок может только владелец действующей аренды с совпадающей версией.
    public async Task<bool> RescheduleAsync(
        IClientSessionHandle session, Guid id, string owner, int leaseVersion, DateTime now,
        DateTime nextDueAtUtc, int? httpFailureCount, string? errorCode, CancellationToken ct, long? revision = null)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("mongodb.jobs.update", ActivityKind.Client);
        var filter = OwnedRunning(id, owner, leaseVersion, now);
        var update = Builders<Job>.Update
            .Set(x => x.Status, JobStatus.Pending)
            .Set(x => x.DueAtUtc, nextDueAtUtc)
            .Set(x => x.LastErrorCode, errorCode)
            .Set(x => x.LastUpdatedAtUtc, now)
            .Unset(x => x.LeaseOwner)
            .Unset(x => x.LeaseUntil);
        if (httpFailureCount is { } count)
            update = update.Set(x => x.HttpFailureCount, count);
        if (revision is { } checkedRevision)
            update = update.Set(x => x.ScheduleRevision, checkedRevision);
        if (errorCode == "notDueYet")
            update = update.Set(x => x.ScheduledDueAtUtc, nextDueAtUtc);
        var result = await _jobs.UpdateOneAsync(session, filter, update, cancellationToken: ct);
        return result.MatchedCount == 1;
    }

    private static FilterDefinition<Job> OwnedRunning(Guid id, string owner, int leaseVersion, DateTime now) =>
        Builders<Job>.Filter.And(
            Builders<Job>.Filter.Eq(x => x.Id, id),
            Builders<Job>.Filter.Eq(x => x.Status, JobStatus.Running),
            Builders<Job>.Filter.Eq(x => x.LeaseOwner, owner),
            Builders<Job>.Filter.Eq(x => x.LeaseVersion, leaseVersion),
            Builders<Job>.Filter.Gt(x => x.LeaseUntil, now));
}
