using System.Net;
using System.Net.Http.Json;

namespace BackEnd.Tests.Controllers;

public sealed partial class HabitsHttpTests
{
    [MongoFact]
    public async Task ExpiredPauseDoesNotReactivateWhenCalendarMovesBack()
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "pause-expired-calendar@example.com");
        app.Clock.Now = DateTimeOffset.Parse("2026-11-02T12:00:00Z");
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Etc/GMT+12" });
        var habit = await CreateHabitAsync(client);
        await client.PutAsJsonAsync(habit + "/pause", new { from = "2026-11-02", to = "2026-11-02" });
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Pacific/Kiritimati" });
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Etc/GMT+12" });
        var after = await ReadAsync(await client.GetAsync(habit + "/pause"));
        Assert.Null(after["current"]);
        await client.DeleteAsync(habit + "/pause");
        Assert.Single((await ReadAsync(await client.GetAsync(habit + "/pause")))["history"]!.AsArray());
    }

    [MongoFact]
    public async Task CancellingFuturePauseAfterCalendarMovesBackPreservesClosedHistory()
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "pause-history-calendar@example.com");
        app.Clock.Now = DateTimeOffset.Parse("2026-11-02T12:00:00Z");
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Etc/GMT+12" });
        var habit = await CreateHabitAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(habit + "/pause",
            new { from = "2026-11-02", to = "2026-11-02" })).StatusCode);
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Pacific/Kiritimati" });
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(habit + "/pause",
            new { from = "2026-11-05", to = "2026-11-05" })).StatusCode);
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Etc/GMT+12" });
        var shifted = await ReadAsync(await client.GetAsync(habit + "/pause"));
        Assert.Equal("2026-11-05", shifted["current"]!["from"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(habit + "/pause")).StatusCode);
        var after = await ReadAsync(await client.GetAsync(habit + "/pause"));
        Assert.Null(after["current"]);
        Assert.Equal("2026-11-02", Assert.Single(after["history"]!.AsArray())!["from"]!.GetValue<string>());
        // Повторная отмена не должна возобновлять паузу или удалять уже закрытый интервал.
        await client.DeleteAsync(habit + "/pause");
        Assert.Single((await ReadAsync(await client.GetAsync(habit + "/pause")))["history"]!.AsArray());
    }

    [MongoFact]
    public async Task PauseRejectsCompletionAnywhereInRangeAfterCalendarMovesBack()
    {
        using var app = new HabitsApplication();
        using var client = app.CreateClient();
        await LoginAsync(client, "pause-completed-calendar@example.com");
        app.Clock.Now = DateTimeOffset.Parse("2026-11-02T12:00:00Z");
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Etc/GMT+12" });
        var created = await client.PostAsJsonAsync("/api/habits", new { name = "Daily", daysOfWeek = new[] { 1, 2, 3, 4, 5, 6, 7 } });
        var habit = created.Headers.Location!.OriginalString;
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Pacific/Kiritimati" });
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(habit + "/completions/2026-11-03", null)).StatusCode);
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Etc/GMT+12" });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(habit + "/pause",
            new { from = "2026-11-02", to = "2026-11-04" })).StatusCode);
        await client.PutAsJsonAsync("/api/profile/timezone", new { timeZoneId = "Pacific/Kiritimati" });
        var stats = await ReadAsync(await client.GetAsync("/api/statistics?from=2026-11-03&to=2026-11-03"));
        Assert.Equal(1, stats["completedDays"]!.GetValue<int>());
    }
}
