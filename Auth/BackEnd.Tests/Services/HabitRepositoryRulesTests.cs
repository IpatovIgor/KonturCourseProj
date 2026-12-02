using BackEnd.Data;
using BackEnd.Models;
using BackEnd.Services;
using HabitTracker.Messaging;
using HabitTracker.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace BackEnd.Tests.Services;

public sealed class HabitRepositoryRulesTests
{
    private readonly MongoStub _db = new();
    private readonly CollectionStub<User> _users;
    private readonly CollectionStub<Habit> _habits;
    private readonly CollectionStub<HabitCompletion> _marks;
    private readonly CollectionStub<OutboxEvent> _events;
    private readonly HabitRepository _repository;
    private readonly User _user = new() { Id = ObjectId.GenerateNewId().ToString(), TimeZoneId = "UTC" };

    public HabitRepositoryRulesTests()
    {
        _users = _db.Collection<User>("users");
        _habits = _db.Collection<Habit>("habits");
        _marks = _db.Collection<HabitCompletion>("habitCompletions");
        _events = _db.Collection<OutboxEvent>("outboxEvents");
        _repository = new HabitRepository(_db.Database.Object, Options.Create(new MongoDbSettings { UsersCollectionName = "users" }),
            new MongoOutbox(_db.Database.Object), new Clock(), new RequestEventContext(new HttpContextAccessor()),
            Options.Create(new NotificationFeatures { HabitExtensionsEnabled = true }));
    }

    [Fact]
    public async Task CreateLocksTimeZoneAndAtomicallyAddsCreatedEvent()
    {
        _db.Transaction<Habit>();
        _users.Reads.Enqueue([_user]);
        var habit = NewHabit();
        var result = await _repository.CreateAsync(habit.UserId, profile =>
        {
            Assert.Same(_user, profile);
            return habit;
        }, default);
        Assert.Same(habit, result);
        Assert.Same(habit, Assert.Single(_habits.Inserted));
        Assert.NotNull(result.ReminderSettingsChangedAtUtc);
        Assert.Contains(_users.Updates, w => w.Update.TryGetValue("$set", out var fields) && fields.AsBsonDocument.Contains("timeZoneLocked"));
        Assert.Single(_events.Inserted);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("archived")]
    public async Task SaveUsesOwnerAndRevisionFenceAndPublishesSavedSnapshot(string status)
    {
        _db.Transaction<bool>();
        var habit = NewHabit();
        habit.Status = status;
        habit.ArchivedDate = status == "archived" ? "2026-12-02" : null;
        _users.Reads.Enqueue([_user]);
        FilterDefinition<Habit>? filter = null;
        UpdateDefinition<Habit>? update = null;
        _habits.Mock.Setup(x => x.FindOneAndUpdateAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<Habit>>(),
                It.IsAny<UpdateDefinition<Habit>>(), It.IsAny<FindOneAndUpdateOptions<Habit, Habit>>(), It.IsAny<CancellationToken>()))
            .Callback((IClientSessionHandle _, FilterDefinition<Habit> f, UpdateDefinition<Habit> u,
                FindOneAndUpdateOptions<Habit, Habit> _, CancellationToken _) =>
            { filter = f; update = u; })
            .ReturnsAsync(habit);
        Assert.True(await _repository.TrySaveAsync(habit, default));
        var rendered = CollectionStub<Habit>.Render(filter!);
        Assert.Equal(habit.UserId, rendered["userId"].AsObjectId);
        Assert.Equal("active", rendered["status"].AsString);
        Assert.True(rendered.Contains("$or"));
        Assert.Equal(1, CollectionStub<Habit>.Render(update!)["$inc"]["revision"].AsInt64);
        Assert.Single(_events.Inserted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReminderWriteHandlesNoChangeAndRecordsFirstEligibleDate(bool changed)
    {
        _db.Transaction<Habit?>();
        var habit = NewHabit();
        _habits.Reads.Enqueue([habit]);
        _users.Reads.Enqueue([_user]);
        var updates = new List<UpdateDefinition<Habit>>();
        _habits.Mock.Setup(x => x.FindOneAndUpdateAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<Habit>>(),
            It.IsAny<UpdateDefinition<Habit>>(), It.IsAny<FindOneAndUpdateOptions<Habit, Habit>>(), It.IsAny<CancellationToken>()))
            .Callback((IClientSessionHandle _, FilterDefinition<Habit> _, UpdateDefinition<Habit> update,
                FindOneAndUpdateOptions<Habit, Habit> _, CancellationToken _) => updates.Add(update))
            .ReturnsAsync(habit);
        var settings = new NotificationSettings(true, changed ? "21:00" : "20:00");
        Assert.Same(habit, await _repository.SaveReminderAsync(habit.UserId, habit.Id, settings, default));
        Assert.Equal(changed ? 1 : 0, _events.Inserted.Count);
        if (changed)
            Assert.Equal("2026-12-02", CollectionStub<Habit>.Render(Assert.Single(updates))["$set"]["reminderFirstEligibleDate"].AsString);
        else
            Assert.Empty(updates);
    }

    [Fact]
    public async Task CompletionRemovalPublishesOnlyWhenAStoredMarkWasRemoved()
    {
        _db.Transaction<bool>();
        var habit = NewHabit();
        _habits.Reads.Enqueue([habit]);
        _users.Reads.Enqueue([_user]);
        _marks.Mock.Setup(x => x.DeleteOneAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<HabitCompletion>>(),
            It.IsAny<DeleteOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(new DeleteResult.Acknowledged(1));
        _habits.Mock.Setup(x => x.FindOneAndUpdateAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<Habit>>(),
            It.IsAny<UpdateDefinition<Habit>>(), It.IsAny<FindOneAndUpdateOptions<Habit, Habit>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(habit);
        await _repository.SetCompletionAsync(habit.UserId, habit.Id, "2026-12-02", false,
            h => { Assert.Same(habit, h); return DateTime.UtcNow; }, default);
        Assert.Single(_events.Inserted);
        Assert.Empty(await _repository.GetCompletionsAsync(habit.UserId, habit.Id, "2026-12-01", "2026-12-02", default));
        _habits.Reads.Enqueue([habit]);
        Assert.Same(habit, await _repository.GetAsync(habit.UserId, habit.Id, default));
        _habits.Reads.Enqueue([habit]);
        Assert.Single(await _repository.GetActiveAsync(habit.UserId, default));
    }

    private Habit NewHabit() => new()
    {
        Id = ObjectId.GenerateNewId(),
        UserId = ObjectId.Parse(_user.Id),
        Name = "Reading",
        ReminderEnabled = true,
        StartDate = "2026-12-01",
        ScheduleVersions = [new("2026-12-01", [1, 2, 3, 4, 5, 6, 7])]
    };

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-12-02T12:00:00Z");
    }
}
