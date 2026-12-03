using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace BackEnd.Tests.Controllers;

public sealed partial class HabitsHttpTests
{
    [MongoFact]
    public async Task ReminderReturnsToEarlierCalendarDateWithoutResavingSettings() => await EarlierCalendarDate(false);

    [MongoFact]
    public async Task LegacyReminderReturnsToEarlierCalendarDateWithoutResavingSettings() => await EarlierCalendarDate(true);

    [MongoFact]
    public async Task DisabledExtensionsUpdateExistingReminderOriginAndCreateOriginForActivatedCalendar()
    {
        using var app = new HabitsApplication(extensionsEnabled: false);
        using var client = app.CreateClient();
        await LoginAsync(client, "reminder-flag-off@example.com");
        client.DefaultRequestHeaders.Add("X-Worker-Key", "worker-test-key");
        var database = app.Services.GetRequiredService<IMongoDatabase>();
        var owner = (await database.GetCollection<BsonDocument>("users").Find(FilterDefinition<BsonDocument>.Empty).SingleAsync())["_id"].AsObjectId.ToString();
        await database.GetCollection<BsonDocument>("users").UpdateOneAsync(new BsonDocument("_id", ObjectId.Parse(owner)),
            new BsonDocument("$set", new BsonDocument
            {
                { "calendarRevision", 1L },
                { "calendarChangedAtUtc", DateTimeOffset.Parse("2026-11-01T10:00:00Z").UtcDateTime }
            }));
        var existing = await CreateHabitAsync(client);
        var existingId = ObjectId.Parse(existing.Split('/')[^1]);
        await database.GetCollection<BsonDocument>("habits").UpdateOneAsync(new BsonDocument("_id", existingId),
            new BsonDocument("$set", new BsonDocument("reminderSettingsChangedAtUtc", DateTimeOffset.Parse("2026-11-01T09:00:00Z").UtcDateTime)));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(existing + "/reminder", new { enabled = true, localTime = "00:15" })).StatusCode);
        using var create = await client.PostAsJsonAsync("/api/habits", new
        {
            name = "New reminder",
            daysOfWeek = new[] { 1, 2, 3, 4, 5, 6, 7 },
            reminder = new { enabled = true, localTime = "00:15" }
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var page = await ReadAsync(await client.GetAsync("/internal/v1/habit-schedules"));
        foreach (var snapshot in page["items"]!.AsArray())
        {
            Assert.Equal(app.Clock.Now.UtcDateTime, snapshot!["reminderSettingsChangedAtUtc"]!.GetValue<DateTime>());
            var route = $"/internal/v1/users/{owner}/habits/{snapshot["habitId"]}/reminder?date=2026-11-02";
            Assert.False((await ReadAsync(await client.GetAsync(route)))["eligible"]!.GetValue<bool>());
        }
        Assert.Equal(2, page["items"]!.AsArray().Count);
    }

    private async Task EarlierCalendarDate(bool legacy)
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        app.Clock.Now = DateTimeOffset.Parse("2026-12-01T12:30:00Z");
        await LoginAsync(client, "reminder-date-return@example.com");
        client.DefaultRequestHeaders.Add("X-Worker-Key", "worker-test-key");
        async Task Zone(string zone) => Assert.Equal(HttpStatusCode.OK,
            (await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = zone })).StatusCode);
        await Zone("Etc/GMT+12");
        using var created = await client.PostAsJsonAsync("/api/habits", new { name = "Reading", daysOfWeek = new[] { 1, 2, 3, 4, 5, 6, 7 } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var habit = created.Headers.Location!.OriginalString;
        await Zone("Pacific/Kiritimati");
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(habit + "/reminder", new { enabled = true, localTime = "18:45" })).StatusCode);
        await Zone("Etc/GMT+12");
        var snapshot = Assert.Single((await ReadAsync(await client.GetAsync("/internal/v1/habit-schedules")))["items"]!.AsArray())!;
        Assert.NotNull(snapshot["reminderSettingsChangedAtUtc"]);
        if (legacy)
            await app.Services.GetRequiredService<IMongoDatabase>().GetCollection<BsonDocument>("habits")
                .UpdateOneAsync(new BsonDocument("_id", ObjectId.Parse(snapshot["habitId"]!.GetValue<string>())),
                    new BsonDocument("$unset", new BsonDocument("reminderSettingsChangedAtUtc", "")));
        var route = $"/internal/v1/users/{snapshot["userId"]}/habits/{snapshot["habitId"]}/reminder?date=2026-12-01";
        var early = await ReadAsync(await client.GetAsync(route));
        Assert.Equal("notDueYet", early["reason"]?.GetValue<string>());
        Assert.Equal(DateTimeOffset.Parse("2026-12-02T06:45:00Z"), early["nextDueAtUtc"]!.GetValue<DateTimeOffset>());
        app.Clock.Now = DateTimeOffset.Parse("2026-12-02T06:45:00Z");
        Assert.True((await ReadAsync(await client.GetAsync(route)))["eligible"]!.GetValue<bool>());
    }
}
