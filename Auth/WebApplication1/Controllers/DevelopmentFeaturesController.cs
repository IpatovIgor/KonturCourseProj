using System.IdentityModel.Tokens.Jwt;
using BackEnd.Models;
using BackEnd.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace BackEnd.Controllers;

[ApiController]
[Authorize]
public sealed class DevelopmentFeaturesController(HabitService habits, DevelopmentFeatures features, IOptions<NotificationFeatures> options) : ControllerBase, IActionFilter
{
    [NonAction]
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (!HttpMethods.IsGet(Request.Method) && !options.Value.HabitExtensionsEnabled)
            context.Result = NotFound();
    }
    [NonAction]
    public void OnActionExecuted(ActionExecutedContext context) { }
    [HttpGet("api/features")]
    public object Features() => new { options.Value.HabitExtensionsEnabled };
    private Task<User> Owner(CancellationToken ct) => habits.GetOwnerAsync(User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, ct);
    [HttpGet("api/profile")]
    public async Task<object> Profile(CancellationToken ct) => DevelopmentFeatures.Profile(await Owner(ct));
    [HttpPut("api/profile/timezone")]
    public async Task<object> TimeZone(TimeZoneRequest request, CancellationToken ct) => DevelopmentFeatures.Profile(await features.ChangeTimeZoneAsync((await Owner(ct)).Id!, request.TimeZoneId, ct));
    [HttpGet("api/profile/daily-list-settings/{kind}")]
    [NotificationSettingsEndpoint]
    public async Task<NotificationSettings> Settings(string kind, CancellationToken ct) => features.GetSetting(await Owner(ct), kind);
    [HttpPut("api/profile/daily-list-settings/{kind}")]
    [NotificationSettingsEndpoint]
    public async Task<NotificationSettings> Settings(string kind, NotificationSettingsRequest request, CancellationToken ct) => await features.SaveSettingAsync((await Owner(ct)).Id!, kind, request.Validate(), ct);
    [HttpGet("api/habits/{id}/pause")]
    public async Task<PauseResponse> Pause(string id, CancellationToken ct) => await features.ReadPauseAsync(await Owner(ct), WorkerSchedules.ParseId(id), ct);
    [HttpPut("api/habits/{id}/pause")]
    public async Task<PauseResponse> Pause(string id, PauseRequest request, CancellationToken ct) => await features.SavePauseAsync((await Owner(ct)).Id!, WorkerSchedules.ParseId(id), request, ct);
    [HttpDelete("api/habits/{id}/pause")]
    public async Task<IActionResult> EndPause(string id, CancellationToken ct)
    {
        await features.SavePauseAsync((await Owner(ct)).Id!, WorkerSchedules.ParseId(id), null, ct);
        return NoContent();
    }
    [HttpGet("api/statistics")]
    public async Task<OverallStatistics> Statistics([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct) =>
        await features.StatisticsAsync(await Owner(ct), from ?? (Request.Query.ContainsKey("from") ? "" : null), to ?? (Request.Query.ContainsKey("to") ? "" : null), ct);
}
