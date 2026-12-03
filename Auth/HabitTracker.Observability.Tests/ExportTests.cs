using System.Diagnostics;
using HabitTracker.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

public class ExportTests
{
    [Fact]
    public async Task ExceptionResponsePreservesCorrelationHeader()
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer();
        builder.AddObservability("webapi"); builder.Services.AddProblemDetails();
        await using var app = builder.Build(); app.UseObservability(); app.UseExceptionHandler();
        app.MapGet("/fail", string () => throw new InvalidOperationException("test"));
        await app.StartAsync();
        using var client = app.GetTestClient();
        var correlation = Guid.NewGuid().ToString();
        client.DefaultRequestHeaders.Add("X-Correlation-ID", correlation);
        using var response = await client.GetAsync("/fail");
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("X-Correlation-ID", out var values));
        Assert.Equal(correlation, Assert.Single(values));
    }
    [Fact]
    public async Task HttpScrapeHasBoundedLabelsAndQueryIsNotExported()
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer();
        builder.AddObservability("webapi");
        await using var app = builder.Build(); app.UseObservability();
        app.MapGet("/items/{id}", () => "ok"); await app.StartAsync();
        using var outbox = new System.Diagnostics.Metrics.Meter("HabitTracker.Outbox");
        var age = outbox.CreateObservableGauge("outbox.oldest.unpublished.age", () => 301d, "s");
        using var worker = new System.Diagnostics.Metrics.Meter("HabitTracker.Worker");
        var pending = worker.CreateObservableGauge("tasks_pending_total", () => 4L);
        var retry = worker.CreateCounter<long>("worker_job_http_retries"); retry.Add(1);
        var duration = worker.CreateHistogram<double>("worker_job_duration", "s"); duration.Record(2);
        var client = app.GetTestClient();
        var response = await client.GetAsync("/items/SECRET_MARKER?access_token=SECRET_MARKER");
        Assert.True(response.Headers.Contains("X-Correlation-ID"));
        var metrics = await client.GetStringAsync("/metrics");
        Assert.Contains("http_server_request_duration_seconds", metrics);
        Assert.Contains("http_route=\"/items/{id}\"", metrics);
        Assert.Contains("http_response_status_code=\"200\"", metrics);
        Assert.Contains("outbox_oldest_unpublished_age_seconds", metrics);
        Assert.Contains("tasks_pending_total", metrics);
        Assert.Contains("worker_job_http_retries_total", metrics);
        Assert.Contains("worker_job_duration_seconds", metrics);
        Assert.DoesNotContain("SECRET_MARKER", metrics);
    }
    [Fact]
    public void TraceProcessorRemovesQueryAndDatabaseDocuments()
    {
        using var activity = new Activity("operation").Start();
        activity.SetTag("url.full", "https://localhost/?access_token=SECRET_MARKER");
        activity.SetTag("db.statement", "SECRET_MARKER"); activity.SetTag("http.route", "/items/{id}");
        new SafeTraceProcessor().OnEnd(activity);
        Assert.DoesNotContain(activity.TagObjects, p => p.Value?.ToString()?.Contains("SECRET_MARKER") == true);
        Assert.Equal("/items/{id}", activity.GetTagItem("http.route"));
    }
}
