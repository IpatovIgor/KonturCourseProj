using System.Net;
using System.Net.Http.Json;
using BackEnd.Services;
using BackEnd.Data;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace BackEnd.Tests.Controllers;

public sealed partial class HabitsHttpTests
{
    [MongoFact]
    public async Task ProfileDailyListsAndPauseFollowCurrentCalendar()
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "features@example.com");
        client.DefaultRequestHeaders.Add("X-Worker-Key", "worker-test-key");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/profile")).StatusCode);
        var habit = await CreateHabitAsync(client);
        await AssertSettingsAsync(await client.GetAsync("/api/profile/daily-list-settings/morning-plan"), false, "08:00");
        await AssertSettingsAsync(await client.PutAsJsonAsync("/api/profile/daily-list-settings/morning-plan",
            new { enabled = true, localTime = "08:00" }), true, "08:00");
        var page = await ReadAsync(await client.GetAsync("/internal/v1/daily-list-schedules"));
        var user = page["items"]!.AsArray()[0]!["userId"]!.GetValue<string>();
        app.Clock.Now = app.Clock.Now.AddHours(8);
        var morning = await ReadAsync(await client.GetAsync($"/internal/v1/users/{user}/daily-lists/morningPlan?date=2026-11-02"));
        Assert.True(morning["eligible"]!.GetValue<bool>());
        Assert.Single(morning["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(habit + "/pause", new { from = "2026-11-02", to = "2026-11-03" })).StatusCode);
        Assert.Empty((await ReadAsync(await client.GetAsync("/api/habits/today")))["items"]!.AsArray());
        var history = await ReadAsync(await client.GetAsync(habit + "/history"));
        Assert.Equal("paused", history["days"]!.AsArray()[0]!["status"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync(habit + "/completions/2026-11-02", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(habit + "/pause")).StatusCode);
        Assert.Single((await ReadAsync(await client.GetAsync("/api/habits/today")))["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Europe/Moscow" })).StatusCode);
        Assert.Equal("Europe/Moscow", (await ReadAsync(await client.GetAsync("/api/profile")))["timeZoneId"]!.GetValue<string>());
        Assert.Equal(1L, (await ReadAsync(await client.GetAsync($"/internal/v1/users/{user}/calendar")))["calendarRevision"]!.GetValue<long>());
        var stats = await ReadAsync(await client.GetAsync("/api/statistics?from=2026-11-02&to=2026-11-02"));
        Assert.Equal(1, stats["plannedDays"]!.GetValue<int>());
    }

    [MongoFact]
    public async Task ChangedCalendarRejectsStaleWriteAndPreservesMarks()
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "calendar-race@example.com");
        var habit = await CreateHabitAsync(client);
        var profile = await ReadAsync(await client.GetAsync("/api/profile"));
        var oldOwner = await app.Services.GetRequiredService<IUserRepository>().GetByIdAsync(profile["id"]!.GetValue<string>(), default);
        var changed = await ReadAsync(await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "UTC" }));
        Assert.Equal(1L, changed["calendarRevision"]!.GetValue<long>());
        var unchanged = await ReadAsync(await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "UTC" }));
        Assert.Equal(1L, unchanged["calendarRevision"]!.GetValue<long>());
        using var scope = app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<HabitService>();
        var error = await Assert.ThrowsAsync<HabitApiException>(() => service.SetCompletionAsync(oldOwner!, ObjectId.Parse(habit.Split('/')[^1]), "2026-11-02", true, default));
        Assert.Equal("calendar_changed", error.Code);
        Assert.Equal(0, await app.CountCompletionsAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Russian Standard Time" })).StatusCode);
    }

    [MongoFact]
    public async Task DailyListsStatisticsAndPauseRespectOwnershipAndDates()
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "lists-owner@example.com");
        client.DefaultRequestHeaders.Add("X-Worker-Key", "worker-test-key");
        var habit = await CreateHabitAsync(client);
        var profile = await ReadAsync(await client.GetAsync("/api/profile"));
        var id = profile["id"]!.GetValue<string>();
        await client.PutAsJsonAsync("/api/profile/daily-list-settings/evening-pending", new { enabled = true, localTime = "20:00" });
        app.Clock.Now = app.Clock.Now.AddHours(20);
        var route = $"/internal/v1/users/{id}/daily-lists/eveningPending?date=2026-11-02";
        Assert.Single((await ReadAsync(await client.GetAsync(route)))["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(habit + "/completions/2026-11-02", null)).StatusCode);
        Assert.False((await ReadAsync(await client.GetAsync(route)))["eligible"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(habit + "/pause", new { from = "2026-11-02", to = "2026-11-03" })).StatusCode);
        var stats = await ReadAsync(await client.GetAsync("/api/statistics?from=2026-11-02&to=2026-11-02"));
        Assert.Equal(100m, stats["completionRatePercent"]!.GetValue<decimal>());
        Assert.Equal(1, stats["days"]!.AsArray()[0]!["completedDays"]!.GetValue<int>());
        await LoginAsync(client, "lists-other@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(habit + "/pause")).StatusCode);
        Assert.Equal(0, (await ReadAsync(await client.GetAsync("/api/statistics")))["plannedDays"]!.GetValue<int>());
    }
}
