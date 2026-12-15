using System.Net;
using System.Net.Http.Json;
using BackEnd.Data;
using BackEnd.Models;
using BackEnd.Services;
using BackEnd.Tests.Services;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace BackEnd.Tests.Controllers;

public sealed partial class HabitsHttpTests
{
    [MongoFact]
    public async Task DisabledExtensionsOrdinaryWritesPreserveLegacyBsonShape()
    {
        using var app = new HabitsApplication(extensionsEnabled: false);
        using var client = app.CreateClient();
        await LoginAsync(client, "legacy-shape@example.com");
        var db = app.Services.GetRequiredService<IMongoDatabase>();
        async Task AssertLegacyShape()
        {
            var user = await db.GetCollection<BsonDocument>("users").Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
            Assert.Empty(user.Names.Except(BsonCompatibilityTests.LegacyUserFields));
            foreach (var habit in await db.GetCollection<BsonDocument>("habits").Find(FilterDefinition<BsonDocument>.Empty).ToListAsync())
                Assert.Empty(habit.Names.Except(BsonCompatibilityTests.LegacyHabitFields));
        }
        await AssertLegacyShape();
        var path = await CreateHabitAsync(client);
        await AssertLegacyShape();
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(path,
            new { name = "Edited", daysOfWeek = new[] { 1, 3, 5 } })).StatusCode);
        await AssertLegacyShape();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(path + "/completions/2026-11-02", null)).StatusCode);
        await AssertLegacyShape();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(path + "/completions/2026-11-02")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(path + "/reminder", new { enabled = true, localTime = "20:00" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/profile/summary-settings", new { enabled = true, localTime = "21:00" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(path)).StatusCode);
        await AssertLegacyShape();
    }

    [MongoFact]
    public async Task DisabledExtensionsStillValidateActivatedCalendarRevision()
    {
        using var app = new HabitsApplication(extensionsEnabled: false);
        using var client = app.CreateClient();
        await LoginAsync(client, "activated-calendar@example.com");
        var path = await CreateHabitAsync(client);
        var db = app.Services.GetRequiredService<IMongoDatabase>();
        await db.GetCollection<User>("users").UpdateOneAsync(FilterDefinition<User>.Empty,
            Builders<User>.Update.Set(u => u.CalendarRevision, 1));
        var user = (await db.GetCollection<User>("users").Find(FilterDefinition<User>.Empty).SingleAsync());
        using var scope = app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<HabitService>();
        var id = ObjectId.Parse(path.Split('/')[^1]);
        await service.SetCompletionAsync(user, id, "2026-11-02", true, default);
        Assert.Equal(1, await app.CountCompletionsAsync());
        // После отключения функции устаревший запрос должен отклоняться, даже если раньше она была включена.
        user.CalendarRevision = 0;
        var error = await Assert.ThrowsAsync<HabitApiException>(() => service.SetCompletionAsync(user, id, "2026-11-02", false, default));
        Assert.Equal("calendar_changed", error.Code);
        Assert.Equal(1, await app.CountCompletionsAsync());
    }
}
