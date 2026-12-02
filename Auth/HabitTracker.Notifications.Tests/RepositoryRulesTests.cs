using HabitTracker.Notifications.Consumers;
using HabitTracker.Notifications.Data;
using HabitTracker.Notifications.Models;
using HabitTracker.Notifications.Services;
using HabitTracker.Tests;
using MongoDB.Driver;
using Moq;

namespace HabitTracker.Notifications.Tests;

public sealed class RepositoryRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("owner", "habitReminder", true)]
    [InlineData("other", "habitReminder", false)]
    [InlineData("owner", "dailySummary", false)]
    public async Task StoreUsesInsertOnlyFieldsAndRejectsConflictingIdentity(string savedOwner, string savedKind, bool compatible)
    {
        var db = new MongoStub();
        var rows = db.Collection<Notification>("notifications");
        var incoming = NewNotification("owner", "habitReminder");
        rows.Reads.Enqueue([NewNotification(savedOwner, savedKind)]);
        var repository = new NotificationRepository(db.Database.Object, new Clock());
        if (compatible) Assert.Equal("owner", (await repository.StoreAsync(incoming, default)).UserId);
        else await Assert.ThrowsAsync<NotificationContractException>(() => repository.StoreAsync(incoming, default));
        var update = Assert.Single(rows.Updates).Update;
        Assert.False(update.Contains("$set"));
        Assert.Equal("owner", update["$setOnInsert"]["userId"].AsString);
        Assert.False(update["$setOnInsert"].AsBsonDocument.Contains("items"));
    }

    [Fact]
    public async Task HistoryReturnsBoundedPageCursorAndOwnerScopedUnreadCount()
    {
        var db = new MongoStub();
        var rows = db.Collection<Notification>("notifications");
        var item = NewNotification("owner", "habitReminder");
        rows.Reads.Enqueue([item, item]);
        rows.Mock.Setup(x => x.CountDocumentsAsync(It.IsAny<FilterDefinition<Notification>>(),
            It.IsAny<CountOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(2);
        var page = await new NotificationRepository(db.Database.Object, new Clock()).HistoryAsync("owner", 1,
            new NotificationCursor(Now.AddSeconds(1), Guid.NewGuid().ToString()), default);
        Assert.Single(page.Items);
        Assert.NotNull(page.NextCursor);
        Assert.Equal(2, page.UnreadCount);
    }

    [Theory]
    [InlineData(1, false, true)]
    [InlineData(0, true, true)]
    [InlineData(0, false, false)]
    public async Task ReadAcknowledgementIsIdempotentAndOwnerScoped(int changed, bool exists, bool result)
    {
        var db = new MongoStub();
        var rows = db.Collection<Notification>("notifications");
        rows.MatchedCount = changed;
        if (exists) rows.Projection(new MongoDB.Bson.BsonDocument("_id", "id"));
        var repository = new NotificationRepository(db.Database.Object, new Clock());
        Assert.Equal(result, await repository.MarkReadAsync("owner", "id", default));
        var write = Assert.Single(rows.Updates);
        Assert.Equal("owner", write.Filter["userId"].AsString);
        Assert.Equal("id", write.Filter["_id"].AsString);
        Assert.Equal(Now, write.Update["$set"]["readAtUtc"].ToUniversalTime());
    }

    private static Notification NewNotification(string owner, string kind) => new()
    {
        Id = "a1",
        UserId = owner,
        Kind = kind,
        LocalDate = "2026-12-02",
        CreatedAtUtc = Now,
        HabitId = "habit",
        HabitName = "Reading"
    };

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
