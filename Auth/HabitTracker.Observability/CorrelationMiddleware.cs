using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace HabitTracker.Observability;

public sealed class CorrelationMiddleware(RequestDelegate next, ILogger<CorrelationMiddleware> logger)
{
    private static readonly object Key = new();
    public static Guid GetOrCreate(HttpContext http)
    {
        if (http.Items.TryGetValue(Key, out var saved) && saved is Guid id) return id;
        var header = http.Request.Headers["X-Correlation-ID"];
        var correlation = header.Count == 1 && Guid.TryParse(header[0], out var supplied) && supplied != Guid.Empty ? supplied : Guid.NewGuid();
        http.Items[Key] = correlation;
        return correlation;
    }
    public async Task InvokeAsync(HttpContext http)
    {
        var correlation = GetOrCreate(http);
        http.Response.Headers["X-Correlation-ID"] = correlation.ToString();
        http.Response.OnStarting(() =>
        {
            http.Response.Headers["X-Correlation-ID"] = correlation.ToString();
            return Task.CompletedTask;
        });
        using var scope = logger.BeginScope(new Dictionary<string, object> { { "correlationId", correlation } });
        var started = Stopwatch.GetTimestamp();
        try { await next(http); }
        finally
        {
            logger.LogInformation("HTTP {method} {route} {status} in {duration} ms", http.Request.Method,
             (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched", http.Response.StatusCode,
             Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
