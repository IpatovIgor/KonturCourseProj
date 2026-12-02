using System.Security.Cryptography;
using System.Text;
using BackEnd.Data;
using BackEnd.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BackEnd.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[ServiceFilter(typeof(WorkerKeyFilter))]
[Route("internal/v1")]
public sealed class WorkerController(WorkerSchedules schedules, DevelopmentFeatures features) : ControllerBase
{
    [HttpGet("habit-schedules")]
    public Task<SchedulePage<HabitScheduleSnapshot>> HabitPage(CancellationToken ct,
        [FromQuery] string? after = null, [FromQuery] int limit = 100) =>
        schedules.HabitPageAsync(Cursor(after), limit, ct);

    [HttpGet("summary-schedules")]
    public Task<SchedulePage<SummaryScheduleSnapshot>> SummaryPage(CancellationToken ct,
        [FromQuery] string? after = null, [FromQuery] int limit = 100) =>
        schedules.SummaryPageAsync(Cursor(after), limit, ct);

    [HttpGet("users/{userId}/habits/{habitId}/reminder")]
    public Task<ReminderEligibility> Reminder(string userId, string habitId, [FromQuery] string date, CancellationToken ct, [FromQuery] bool snooze = false) =>
        schedules.ReminderAsync(WorkerSchedules.ParseId(userId), WorkerSchedules.ParseId(habitId), date, ct, snooze);

    [HttpGet("users/{userId}/summary")]
    public Task<SummaryEligibility> Summary(string userId, [FromQuery] string date, CancellationToken ct) =>
        schedules.SummaryAsync(WorkerSchedules.ParseId(userId), date, ct);

    [HttpGet("daily-list-schedules")]
    public Task<SchedulePage<DailyListScheduleSnapshot>> DailyLists(CancellationToken ct, [FromQuery] string? after = null, [FromQuery] int limit = 100) =>
        features.DailyListPageAsync(Cursor(after), limit, ct);
    [HttpGet("user-calendars")]
    public Task<SchedulePage<UserCalendarSnapshot>> Calendars(CancellationToken ct, [FromQuery] string? after = null, [FromQuery] int limit = 100) =>
        features.CalendarPageAsync(Cursor(after), limit, ct);
    [HttpGet("users/{userId}/calendar")]
    public Task<UserCalendarSnapshot> Calendar(string userId, CancellationToken ct) => features.ReadCalendarAsync(userId, ct);
    [HttpGet("users/{userId}/daily-lists/{kind}")]
    public Task<DailyListEligibility> DailyList(string userId, string kind, [FromQuery] string date, CancellationToken ct) => features.DailyListAsync(userId, kind, date, ct);

    private string? Cursor(string? after) => after ?? (Request.Query.ContainsKey("after") ? "" : null);
}

public sealed class WorkerKeyFilter(IConfiguration configuration) : IAuthorizationFilter
{
    private readonly byte[]? _expected = configuration["WorkerApi:SharedKey"] is { Length: > 0 } key
        ? Digest(key) : null;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var supplied = context.HttpContext.Request.Headers["X-Worker-Key"];
        if (_expected is null || supplied.Count != 1
            || !CryptographicOperations.FixedTimeEquals(_expected, Digest(supplied[0]!)))
            context.Result = new UnauthorizedResult();
    }

    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
