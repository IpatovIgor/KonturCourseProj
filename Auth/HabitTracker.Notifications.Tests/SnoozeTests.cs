using HabitTracker.Contracts;
using HabitTracker.Messaging;
using HabitTracker.Notifications.Data;
using HabitTracker.Notifications.Models;
using HabitTracker.Notifications.Services;
using MongoDB.Bson;
using MongoDB.Driver;

namespace HabitTracker.Notifications.Tests;

[Trait("Category", "Integration")]
public sealed class SnoozeTests
{
    private const string Owner = "507f1f77bcf86cd799439011";
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero).AddTicks(1234);
    private static readonly DateTime ExpectedDue = DateTimeOffset.FromUnixTimeMilliseconds(Now.ToUnixTimeMilliseconds()).AddMinutes(30).UtcDateTime;

    [Fact]
    public async Task ConcurrentRequestsPersistOneDeadlineAndOutboxEvent()
    {
        var client = new MongoClient(Environment.GetEnvironmentVariable("KONTUR_TEST_MONGO_URI")
            ?? throw new InvalidOperationException("KONTUR_TEST_MONGO_URI is required."));
        var database = client.GetDatabase("notifications_snooze_" + Guid.NewGuid().ToString("N"));
        try
        {
            var clock = new FixedClock();
            var repository = new NotificationRepository(database, clock);
            var outbox = new MongoOutbox(database);
            await repository.EnsureIndexesAsync(default);
            await outbox.EnsureIndexesAsync(default);
            var id = Guid.NewGuid().ToString("D");
            await repository.StoreAsync(new Notification
            {
                Id = id,
                UserId = Owner,
                Kind = "habitReminder",
                LocalDate = "2026-12-01",
                CreatedAtUtc = Now.UtcDateTime,
                HabitId = "507f1f77bcf86cd799439012",
                HabitName = "Reading"
            }, default);
            var service = new SnoozeService(repository, database, outbox, new Calendar(), clock);
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => service.RequestAsync(Owner, id, default)));
            Assert.All(results, result =>
            {
                Assert.Equal(202, result.Status);
                Assert.Equal(ExpectedDue, result.DueAtUtc);
            });
            var events = await database.GetCollection<OutboxEvent>("outboxEvents").Find(FilterDefinition<OutboxEvent>.Empty).ToListAsync();
            Assert.Single(events);
            Assert.Equal(nameof(ReminderSnoozedV1), events[0].Contract);
            Assert.Equal(ExpectedDue, (await repository.FindOwnedAsync(Owner, id, default))!.SnoozeDueAtUtc);
            Assert.Equal(404, (await service.RequestAsync("507f1f77bcf86cd799439013", id, default)).Status);
        }
        finally
        {
            await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName);
        }
    }

    [Fact]
    public async Task OutboxFailureRollsBackDeadlineAndOldDateIsRejected()
    {
        var client = new MongoClient(Environment.GetEnvironmentVariable("KONTUR_TEST_MONGO_URI")
            ?? throw new InvalidOperationException("KONTUR_TEST_MONGO_URI is required."));
        var database = client.GetDatabase("notifications_snooze_" + Guid.NewGuid().ToString("N"));
        try
        {
            var repository = new NotificationRepository(database, new FixedClock());
            var id = Guid.NewGuid().ToString("D");
            await repository.StoreAsync(new Notification
            {
                Id = id,
                UserId = Owner,
                Kind = "habitReminder",
                LocalDate = "2026-12-01",
                CreatedAtUtc = Now.UtcDateTime,
                HabitId = "507f1f77bcf86cd799439012",
                HabitName = "Reading"
            }, default);
            await database.CreateCollectionAsync("outboxEvents");
            await database.RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "collMod", "outboxEvents" },
                { "validator", new BsonDocument("rejectAll", new BsonDocument("$exists", true)) }
            });
            var service = new SnoozeService(repository, database, new MongoOutbox(database), new Calendar(), new FixedClock());
            await Assert.ThrowsAsync<MongoWriteException>(() => service.RequestAsync(Owner, id, default));
            Assert.Null((await repository.FindOwnedAsync(Owner, id, default))!.SnoozeDueAtUtc);
            var oldId = Guid.NewGuid().ToString("D");
            await repository.StoreAsync(new Notification
            {
                Id = oldId,
                UserId = Owner,
                Kind = "habitReminder",
                LocalDate = "2026-11-30",
                CreatedAtUtc = Now.UtcDateTime,
                HabitId = "507f1f77bcf86cd799439012",
                HabitName = "Reading"
            }, default);
            Assert.Equal(409, (await service.RequestAsync(Owner, oldId, default)).Status);
        }
        finally
        {
            await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName);
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Calendar : IAccountCalendar
    {
        public Task<string> TimeZoneAsync(string userId, CancellationToken ct) => Task.FromResult("Asia/Yekaterinburg");
    }
}
