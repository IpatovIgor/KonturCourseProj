using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;

namespace HabitTracker.Observability;

public static class ObservabilityExtensions
{
    public static void AddObservability(this WebApplicationBuilder builder, string service)
    {
        builder.Services.AddSerilog((_, config) => config.MinimumLevel.Information()
         .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
         .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
         .Enrich.FromLogContext().Enrich.With<TraceEnricher>()
         .Enrich.WithProperty("service", service).Enrich.WithProperty("environment", builder.Environment.EnvironmentName)
         .WriteTo.Console(new SafeJsonFormatter()));
        builder.Services.AddOpenTelemetry().ConfigureResource(r => r.AddService(service))
         .WithTracing(t => t.AddSource(Telemetry.SourceName, "MassTransit")
          .SetSampler(new AlwaysOnSampler())
          .AddAspNetCoreInstrumentation(o => { o.RecordException = false; })
          .AddHttpClientInstrumentation(o => { o.RecordException = false; })
          .AddProcessor(new SafeTraceProcessor()).AddOtlpExporter())
         .WithMetrics(m => m.AddAspNetCoreInstrumentation()
          .AddMeter("HabitTracker.Outbox", "HabitTracker.Worker")
          .AddPrometheusExporter());
    }
    public static void UseObservability(this WebApplication app)
    {
        app.UseMiddleware<CorrelationMiddleware>();
        app.MapPrometheusScrapingEndpoint();
    }
}

// Neither HTTP URLs/query strings nor DB statements/documents leave the process.
public sealed class SafeTraceProcessor : BaseProcessor<Activity>
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
 { "http.request.method", "http.method", "http.route", "http.response.status_code", "http.status_code", "network.protocol.version", "server.address", "server.port", "db.system", "db.operation", "messaging.system", "messaging.operation", "messaging.operation.type", "messaging.destination.name", "notification.id", "notification.kind", "job.id", "job.kind", "job.result", "correlationId", "kind", "result" };
    public override void OnEnd(Activity activity)
    {
        foreach (var key in activity.TagObjects.Select(t => t.Key).ToArray())
            if (!Allowed.Contains(key)) activity.SetTag(key, null);
        // ActivityEvent attributes are read-only in .NET 8. The required Collector
        // transform removes exception messages/ToString stacks before Jaeger storage.
        if (activity.Status == ActivityStatusCode.Error) activity.SetStatus(ActivityStatusCode.Error);
    }
}
