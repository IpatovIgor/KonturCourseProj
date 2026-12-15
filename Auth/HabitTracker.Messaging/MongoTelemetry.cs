using System.Collections.Concurrent;
using System.Diagnostics;
using HabitTracker.Observability;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;

namespace HabitTracker.Messaging;

/// <summary>Трассировка команд без содержимого документов, адресов и учётных данных.</summary>
public static class MongoTelemetry
{
    public static MongoClientSettings WithTelemetry(this MongoClientSettings settings)
    {
        var pending = new ConcurrentDictionary<int, Activity>();
        settings.ClusterConfigurator += cluster =>
        {
            cluster.Subscribe<CommandStartedEvent>(e =>
            {
                var ambient = Activity.Current;
                var span = Telemetry.ActivitySource.StartActivity("mongo.command", ActivityKind.Client);
                Activity.Current = ambient;
                if (span is null) return;
                span.SetTag("db.system", "mongodb");
                span.SetTag("db.operation", e.CommandName);
                if (!pending.TryAdd(e.RequestId, span)) span.Dispose();
            });
            cluster.Subscribe<CommandSucceededEvent>(e => Finish(e.RequestId, false));
            cluster.Subscribe<CommandFailedEvent>(e => Finish(e.RequestId, true));
        };
        return settings;

        void Finish(int request, bool failed)
        {
            if (!pending.TryRemove(request, out var span)) return;
            if (failed) span.SetStatus(ActivityStatusCode.Error);
            span.Dispose();
        }
    }
}
