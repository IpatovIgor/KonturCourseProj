using HabitTracker.Contracts;
using HabitTracker.Messaging;
using HabitTracker.Tests;
using MongoDB.Driver;
using Moq;

namespace HabitTracker.Worker.Tests;

public sealed class OutboxRulesTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 4)]
    [InlineData(20, 300)]
    public async Task RetryIsBoundedAndFencedByCurrentLease(int attempts, int delay)
    {
        var db = new MongoStub();
        var events = db.Collection<OutboxEvent>("outboxEvents");
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var created = OutboxEvent.Create(new NotificationReadyV1(Guid.NewGuid(), now, Guid.NewGuid(), Guid.NewGuid(),
            "owner", "dailySummary", "2026-12-02", now, Planned: 0, Completed: 0, Pending: 0), EventContext.Capture(Guid.NewGuid()));
        var item = new OutboxEvent
        {
            Id = created.Id,
            Contract = created.Contract,
            Payload = created.Payload,
            Headers = created.Headers,
            Attempts = attempts,
            LeaseOwner = "publisher",
            LeaseVersion = 2
        };
        var outbox = new MongoOutbox(db.Database.Object);
        await outbox.RetryAsync(item, now, default);
        var retry = Assert.Single(events.Updates);
        Assert.Equal("publisher", retry.Filter["leaseOwner"].AsString);
        Assert.Equal(2, retry.Filter["leaseVersion"].AsInt64);
        Assert.Equal(now.AddSeconds(delay), retry.Update["$set"]["nextAttemptAt"].ToUniversalTime());
        await outbox.PublishedAsync(item, now, default);
        Assert.Equal("published", events.Updates[1].Update["$set"]["status"].AsString);
        Assert.Equal(now, events.Updates[1].Update["$set"]["publishedAt"].ToUniversalTime());
    }

    [Fact]
    public async Task EmptyOutboxChecksExpiredLeaseBeforePendingAndHasNoOldestTimestamp()
    {
        var db = new MongoStub();
        var events = db.Collection<OutboxEvent>("outboxEvents");
        var filters = new List<string>();
        events.Mock.Setup(x => x.FindOneAndUpdateAsync(It.IsAny<FilterDefinition<OutboxEvent>>(),
                It.IsAny<UpdateDefinition<OutboxEvent>>(), It.IsAny<FindOneAndUpdateOptions<OutboxEvent, OutboxEvent>>(), It.IsAny<CancellationToken>()))
            .Callback((FilterDefinition<OutboxEvent> filter, UpdateDefinition<OutboxEvent> _,
                FindOneAndUpdateOptions<OutboxEvent, OutboxEvent> _, CancellationToken _) =>
                filters.Add(CollectionStub<OutboxEvent>.Render(filter)["status"].AsString))
            .ReturnsAsync((OutboxEvent)null!);
        events.Projection<DateTime?>();
        var outbox = new MongoOutbox(db.Database.Object);
        Assert.Null(await outbox.ClaimAsync("owner", DateTime.UtcNow, default));
        Assert.Equal(new[] { "publishing", "pending" }, filters);
        Assert.Null(await outbox.OldestUnpublishedAsync(default));
    }
}
