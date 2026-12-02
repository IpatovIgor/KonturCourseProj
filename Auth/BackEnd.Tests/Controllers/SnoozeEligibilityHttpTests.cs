using System.Net;
using System.Net.Http.Json;

namespace BackEnd.Tests.Controllers;

public sealed partial class HabitsHttpTests
{
    [MongoFact]
    public async Task ChangingZoneRecomputesDailyListFloorInSnapshotAndEligibility()
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "list-floor@example.com");
        client.DefaultRequestHeaders.Add("X-Worker-Key", "worker-test-key");
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Asia/Tokyo" });
        await CreateHabitAsync(client);
        app.Clock.Now = DateTimeOffset.Parse("2026-11-02T13:00:00Z");
        await client.PutAsJsonAsync("/api/profile/daily-list-settings/morning-plan",
            new { enabled = true, localTime = "08:00" });
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "America/Los_Angeles" });
        var page = await ReadAsync(await client.GetAsync("/internal/v1/daily-list-schedules"));
        var morning = page["items"]!.AsArray().Single(item => item!["kind"]!.GetValue<string>() == "morningPlan")!;
        Assert.Equal("2026-11-02", morning["firstEligibleDate"]!.GetValue<string>());
        app.Clock.Now = DateTimeOffset.Parse("2026-11-02T16:00:00Z");
        var eligibility = await ReadAsync(await client.GetAsync($"/internal/v1/users/{morning["userId"]}/daily-lists/morningPlan?date=2026-11-02"));
        Assert.True(eligibility["eligible"]!.GetValue<bool>());
    }
    [MongoTheory]
    [InlineData("completed")]
    [InlineData("paused")]
    [InlineData("archived")]
    [InlineData("disabled")]
    [InlineData("nextDay")]
    public async Task SnoozeEligibilityUsesCurrentHabitAndLocalDate(string change)
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "snooze-eligibility@example.com");
        client.DefaultRequestHeaders.Add("X-Worker-Key", "worker-test-key");
        var habit = await CreateHabitAsync(client);
        var profile = await ReadAsync(await client.GetAsync("/api/profile"));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(habit + "/reminder",
            new { enabled = true, localTime = "23:00" })).StatusCode);
        var route = $"/internal/v1/users/{profile["id"]}/habits/{habit.Split('/')[^1]}/reminder?date=2026-11-02&snooze=true";
        Assert.True((await ReadAsync(await client.GetAsync(route)))["eligible"]!.GetValue<bool>());

        switch (change)
        {
            case "completed":
                Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(habit + "/completions/2026-11-02", null)).StatusCode);
                break;
            case "paused":
                Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(habit + "/pause",
                    new { from = "2026-11-02", to = "2026-11-02" })).StatusCode);
                break;
            case "archived":
                Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(habit)).StatusCode);
                break;
            case "disabled":
                Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(habit + "/reminder",
                    new { enabled = false, localTime = "23:00" })).StatusCode);
                break;
            case "nextDay":
                app.Clock.Now = app.Clock.Now.AddDays(1);
                break;
        }
        Assert.False((await ReadAsync(await client.GetAsync(route)))["eligible"]!.GetValue<bool>());
    }
}

public sealed class MongoTheoryAttribute : TheoryAttribute
{
    public MongoTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KONTUR_TEST_MONGO_URI")))
            Skip = "Set KONTUR_TEST_MONGO_URI to an isolated MongoDB replica set.";
    }
}
