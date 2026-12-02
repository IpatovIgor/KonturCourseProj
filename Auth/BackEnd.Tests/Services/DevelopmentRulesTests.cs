using BackEnd.Data;
using BackEnd.Models;
using BackEnd.Services;
using HabitTracker.Messaging;
using HabitTracker.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace BackEnd.Tests.Services;

public sealed class DevelopmentRulesTests
{
    private readonly MongoStub _db = new();
    private readonly CollectionStub<User> _users;
    private readonly CollectionStub<Habit> _habits;
    private readonly CollectionStub<HabitCompletion> _marks;
    private readonly CollectionStub<OutboxEvent> _events;
    private readonly DevelopmentFeatures _service;
    private readonly User _owner = new() { Id = ObjectId.GenerateNewId().ToString(), TimeZoneId = "UTC" };

    public DevelopmentRulesTests()
    {
        _users = _db.Collection<User>("users");
        _habits = _db.Collection<Habit>("habits");
        _marks = _db.Collection<HabitCompletion>("habitCompletions");
        _events = _db.Collection<OutboxEvent>("outboxEvents");
        var settings = Options.Create(new MongoDbSettings { UsersCollectionName = "users" });
        _service = new DevelopmentFeatures(_db.Database.Object, settings, new MongoOutbox(_db.Database.Object),
            new RequestEventContext(new HttpContextAccessor()), Options.Create(new NotificationFeatures()),
            new Clock(), new WorkerScheduleRepository(_db.Database.Object, settings));
    }

    [Theory]
    [InlineData("morning-plan", "morningPlan")]
    [InlineData("evening-pending", "eveningPending")]
    public async Task ChangedListSettingIncrementsRevisionAndPublishesOneEvent(string kind, string canonical)
    {
        _db.Transaction<NotificationSettings>();
        _users.Reads.Enqueue([_owner]);
        var value = new NotificationSettings(true, "21:00");
        Assert.Equal(value, await _service.SaveSettingAsync(_owner.Id!, kind, value, default));
        var update = Assert.Single(_users.Updates).Update["$set"][canonical];
        var stored = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<DailyListSetting>(update.AsBsonDocument);
        Assert.Equal(1, stored.Revision);
        Assert.True(stored.Enabled);
        Assert.Equal("21:00", stored.LocalTime);
        Assert.Single(_events.Inserted);
    }

    [Fact]
    public async Task IdenticalSettingDoesNotWriteOrPublish()
    {
        _db.Transaction<NotificationSettings>();
        _users.Reads.Enqueue([_owner]);
        var setting = _service.GetSetting(_owner, "morningPlan");
        Assert.Equal(setting, await _service.SaveSettingAsync(_owner.Id!, "morningPlan", setting, default));
        Assert.Empty(_users.Updates);
        Assert.Empty(_events.Inserted);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("")]
    [InlineData("Europe/Missing")]
    public async Task InvalidTimeZoneIsRejectedBeforeWriting(string zone)
    {
        await Assert.ThrowsAsync<HabitApiException>(() => _service.ChangeTimeZoneAsync(_owner.Id!, zone, default));
        Assert.Empty(_events.Inserted);
    }

    [Fact]
    public async Task ExistingTimeZoneIsIdempotent()
    {
        _db.Transaction<User>();
        _users.Reads.Enqueue([_owner]);
        Assert.Same(_owner, await _service.ChangeTimeZoneAsync(_owner.Id!, "UTC", default));
        Assert.Empty(_events.Inserted);
    }

    [Fact]
    public async Task PauseClosesEarlierIntervalsAndPublishesScheduleRevision()
    {
        _db.Transaction<PauseResponse>();
        _users.Reads.Enqueue([_owner]);
        var habit = NewHabit();
        habit.Pauses = [new("2026-11-29", "2026-12-05")];
        _habits.Reads.Enqueue([habit]);
        var result = await _service.SavePauseAsync(_owner.Id!, habit.Id, new("2026-12-02", "2026-12-04"), default);
        Assert.Equal(new HabitPause("2026-12-02", "2026-12-04"), result.Current);
        Assert.Contains(result.History, p => p.Closed && p.From == "2026-11-29" && p.To == "2026-12-01");
        Assert.Equal(1, Assert.Single(_habits.Replaced).Revision);
        Assert.Single(_events.Inserted);
    }

    [Fact]
    public async Task PauseCannotCoverExistingCompletion()
    {
        _db.Transaction<PauseResponse>();
        _users.Reads.Enqueue([_owner]);
        var habit = NewHabit();
        _habits.Reads.Enqueue([habit]);
        _marks.Projection(new BsonDocument("_id", ObjectId.GenerateNewId()));
        await Assert.ThrowsAsync<HabitApiException>(() => _service.SavePauseAsync(_owner.Id!, habit.Id,
            new("2026-12-02", "2026-12-04"), default));
        Assert.Empty(_habits.Replaced);
        Assert.Empty(_events.Inserted);
    }

    [Theory]
    [InlineData("2026-12-01", "2026-12-04")]
    [InlineData("2026-12-04", "2026-12-03")]
    public async Task InvalidPauseDatesAreRejected(string from, string to)
    {
        _db.Transaction<PauseResponse>();
        _users.Reads.Enqueue([_owner]);
        var habit = NewHabit();
        _habits.Reads.Enqueue([habit]);
        await Assert.ThrowsAsync<HabitApiException>(() => _service.SavePauseAsync(_owner.Id!, habit.Id, new(from, to), default));
        Assert.Empty(_habits.Replaced);
    }

    [Fact]
    public async Task StatisticsCountsPausedAndArchivedDaysCorrectly()
    {
        _db.Transaction<OverallStatistics>();
        var habit = NewHabit();
        habit.Pauses = [new("2026-12-01", "2026-12-01")];
        _habits.Reads.Enqueue([habit]);
        _marks.Reads.Enqueue([new() { HabitId = habit.Id, Date = "2026-11-30" }]);
        var result = await _service.StatisticsAsync(_owner, "2026-11-30", "2026-12-02", default);
        Assert.Equal(2, result.PlannedDays);
        Assert.Equal(1, result.CompletedDays);
        Assert.Equal(1, result.PendingDays);
        Assert.Equal(50m, result.CompletionRatePercent);
        Assert.Equal(0, result.Days[1].PlannedDays);
        Assert.Single(result.Habits);
    }

    [Theory]
    [InlineData("2026-12-03", "2026-12-03")]
    [InlineData("2026-12-02", "2026-12-01")]
    public async Task StatisticsRejectsFutureAndReversedRange(string from, string to)
    {
        _db.Transaction<OverallStatistics>();
        await Assert.ThrowsAsync<HabitApiException>(() => _service.StatisticsAsync(_owner, from, to, default));
    }

    [Fact]
    public async Task CalendarAndListPagesHaveStableCursorAndBothListKinds()
    {
        _users.Reads.Enqueue([_owner, new User { Id = ObjectId.GenerateNewId().ToString() }]);
        var page = await _service.CalendarPageAsync(null, 1, default);
        Assert.Equal(_owner.Id, page.NextCursor);
        Assert.Single(page.Items);
        _users.Reads.Enqueue([_owner]);
        var lists = await _service.DailyListPageAsync(null, 10, default);
        Assert.Null(lists.NextCursor);
        Assert.Equal(new[] { "morningPlan", "eveningPending" }, lists.Items.Select(x => x.Kind));
        _users.Reads.Enqueue([_owner]);
        Assert.Equal("UTC", (await _service.ReadCalendarAsync(_owner.Id!, default)).TimeZoneId);
    }

    private Habit NewHabit() => new()
    {
        Id = ObjectId.GenerateNewId(),
        UserId = ObjectId.Parse(_owner.Id),
        Name = "Reading",
        StartDate = "2026-11-30",
        ScheduleVersions = [new("2026-11-30", [1, 2, 3, 4, 5, 6, 7])]
    };

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-12-02T12:00:00Z");
    }
}
