using System.Net.Http.Json;

namespace HabitTracker.Notifications.Services;

public interface IAccountCalendar
{
    Task<string> TimeZoneAsync(string userId, CancellationToken ct);
}

public sealed class AccountCalendarClient(HttpClient http, IConfiguration config) : IAccountCalendar
{
    public async Task<string> TimeZoneAsync(string userId, CancellationToken ct)
    {
        var baseUrl = config["WorkerApi:BaseUrl"];
        var key = config["WorkerApi:SharedKey"];
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(key))
            throw new HttpRequestException("Account calendar endpoint is not configured.");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            baseUrl.TrimEnd('/') + "/internal/v1/users/" + Uri.EscapeDataString(userId) + "/calendar");
        request.Headers.Add("X-Worker-Key", key);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var calendar = await response.Content.ReadFromJsonAsync<Calendar>(cancellationToken: ct)
            ?? throw new HttpRequestException("Account calendar response was empty.");
        return calendar.TimeZoneId;
    }

    private sealed record Calendar(string TimeZoneId);
}
