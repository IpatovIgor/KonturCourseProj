using HabitTracker.Contracts;
using HabitTracker.Notifications.Consumers;
using HabitTracker.Notifications.Data;
using HabitTracker.Notifications.Models;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace HabitTracker.Notifications.Tests;

[Trait("Category", "Integration")]
public sealed class NotificationRepositoryCompatibilityTests : IAsyncLifetime
{
    private static readonly DateTime Created = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly IMongoDatabase _database = new MongoClient(
        Environment.GetEnvironmentVariable("KONTUR_TEST_MONGO_URI")
        ?? throw new InvalidOperationException("Set KONTUR_TEST_MONGO_URI to run repository integration tests."))
        .GetDatabase("notification_compat_" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => _database.Client.DropDatabaseAsync(_database.DatabaseNamespace.DatabaseName);

    [Theory]
    [InlineData("dailySummary")]
    [InlineData("habitReminder")]
    public async Task StoreV1RemainsReadableByStrictRollbackModel(string kind)
    {
        var repository = new NotificationRepository(_database, TimeProvider.System);
        var message = new NotificationReadyV1(Guid.NewGuid(), Created, Guid.NewGuid(), Guid.NewGuid(),
            "507f1f77bcf86cd799439011", kind, "2026-11-15", Created,
            HabitId: "507f1f77bcf86cd799439012", HabitName: "Reading", Planned: 2, Completed: 1, Pending: 1);
        var notification = NotificationReadyConsumer.Validate(message);

        await repository.StoreAsync(notification, default);
        await repository.StoreAsync(notification, default);

        var raw = await Raw(notification.Id);
        var rollback = BsonSerializer.Deserialize<LegacyNotification>(raw);
        Assert.False(raw.Contains("items"));
        Assert.False(raw.Contains("originalNotificationId"));
        Assert.Equal(notification.Id, rollback.Id);
        Assert.Equal(kind, rollback.Kind);
        Assert.Equal(notification.HabitName, rollback.HabitName);
        Assert.Equal(notification.Planned, rollback.Planned);
    }

    [Fact]
    public async Task StoreV2RetainsListAndOriginalIdentity()
    {
        var repository = new NotificationRepository(_database, TimeProvider.System);
        var list = new NotificationReadyV2(Guid.NewGuid(), Created, Guid.NewGuid(), Guid.NewGuid(),
            "507f1f77bcf86cd799439011", "morningPlan", "2026-11-15", Created,
            Items: [new("507f1f77bcf86cd799439012", "Reading")]);
        var originalId = Guid.NewGuid();
        var snooze = list with
        {
            NotificationId = Guid.NewGuid(),
            Kind = "habitReminderSnooze",
            Items = null,
            HabitId = "507f1f77bcf86cd799439012",
            HabitName = "Reading",
            OriginalNotificationId = originalId
        };

        await repository.StoreAsync(NotificationReadyConsumer.Validate(list), default);
        await repository.StoreAsync(NotificationReadyConsumer.Validate(snooze), default);
        await repository.EnsureIndexesAsync(default);

        Assert.Equal("Reading", (await Raw(list.NotificationId.ToString()))["items"].AsBsonArray.Single()["HabitName"].AsString);
        Assert.Equal(originalId.ToString(), (await Raw(snooze.NotificationId.ToString()))["originalNotificationId"].AsString);
    }

    [Fact]
    public async Task StartupRepairsOnlyExplicitNullExtensionsOnLegacyKindsAndIsIdempotent()
    {
        var collection = _database.GetCollection<BsonDocument>("notifications");
        var legacy = Legacy("legacy", "dailySummary");
        legacy["items"] = BsonNull.Value;
        legacy["originalNotificationId"] = BsonNull.Value;
        var reminder = Legacy("reminder", "habitReminder");
        reminder["items"] = BsonNull.Value;
        reminder["originalNotificationId"] = BsonNull.Value;
        var realValues = Legacy("real", "habitReminder");
        realValues["items"] = new BsonArray { new BsonDocument("HabitName", "Reading") };
        realValues["originalNotificationId"] = "original";
        realValues["snoozeDueAtUtc"] = Created.AddMinutes(30);
        var mixed = Legacy("mixed", "habitReminder");
        mixed["items"] = BsonNull.Value;
        mixed["originalNotificationId"] = "original";
        var v2 = Legacy("v2", "morningPlan");
        v2["items"] = BsonNull.Value;
        v2["originalNotificationId"] = BsonNull.Value;
        var clean = Legacy("clean", "dailySummary");
        var arrayWithNull = Legacy("array", "habitReminder");
        arrayWithNull["items"] = new BsonArray { BsonNull.Value };
        await collection.InsertManyAsync([legacy, reminder, realValues, mixed, v2, clean, arrayWithNull]);
        var repository = new NotificationRepository(_database, TimeProvider.System);

        await repository.EnsureIndexesAsync(default);

        foreach (var id in new[] { "legacy", "reminder" })
        {
            var repaired = await Raw(id);
            Assert.False(repaired.Contains("items"));
            Assert.False(repaired.Contains("originalNotificationId"));
            Assert.Equal(id, BsonSerializer.Deserialize<LegacyNotification>(repaired).Id);
        }
        Assert.Equal(realValues, await Raw("real"));
        Assert.Equal(v2, await Raw("v2"));
        Assert.Equal(clean, await Raw("clean"));
        Assert.Equal(arrayWithNull, await Raw("array"));
        var repairedMixed = await Raw("mixed");
        Assert.False(repairedMixed.Contains("items"));
        Assert.Equal("original", repairedMixed["originalNotificationId"].AsString);
        var first = await collection.Find(FilterDefinition<BsonDocument>.Empty).Sort("{_id:1}").ToListAsync();
        await repository.EnsureIndexesAsync(default);
        Assert.Equal(first, await collection.Find(FilterDefinition<BsonDocument>.Empty).Sort("{_id:1}").ToListAsync());
    }

    private Task<BsonDocument> Raw(string id) => _database.GetCollection<BsonDocument>("notifications")
        .Find(new BsonDocument("_id", id)).SingleAsync();

    private static BsonDocument Legacy(string id, string kind) => new()
    {
        { "_id", id }, { "userId", "507f1f77bcf86cd799439011" }, { "kind", kind },
        { "localDate", "2026-11-15" }, { "createdAtUtc", Created }, { "readAtUtc", BsonNull.Value },
        { "planned", 2 }, { "completed", 1 }, { "pending", 1 }
    };

    // Схема уведомления v1 до добавления расширенных полей: неизвестные поля намеренно не игнорируются.
    public sealed class LegacyNotification
    {
        [BsonId] public required string Id { get; init; }
        [BsonElement("userId")] public required string UserId { get; init; }
        [BsonElement("kind")] public required string Kind { get; init; }
        [BsonElement("localDate")] public required string LocalDate { get; init; }
        [BsonElement("createdAtUtc")] public required DateTime CreatedAtUtc { get; init; }
        [BsonElement("readAtUtc")] public DateTime? ReadAtUtc { get; init; }
        [BsonElement("habitId"), BsonIgnoreIfNull] public string? HabitId { get; init; }
        [BsonElement("habitName"), BsonIgnoreIfNull] public string? HabitName { get; init; }
        [BsonElement("planned"), BsonIgnoreIfNull] public int? Planned { get; init; }
        [BsonElement("completed"), BsonIgnoreIfNull] public int? Completed { get; init; }
        [BsonElement("pending"), BsonIgnoreIfNull] public int? Pending { get; init; }
    }
}
