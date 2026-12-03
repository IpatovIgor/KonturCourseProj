using System.Diagnostics;
using System.Text.Json;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Parsing;

namespace HabitTracker.Observability;

// Only operational fields are allowed. Arbitrary logger scopes, exception messages and
// third-party structured payloads must never become credentials or user documents in stdout.
public sealed class SafeJsonFormatter : ITextFormatter
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
 { "service", "environment", "correlationId", "traceId", "spanId", "jobId", "kind", "result", "status", "duration", "route", "method", "eventId", "contract", "notificationId", "elapsedMs" };
    public void Format(LogEvent logEvent, TextWriter output)
    {
        var fields = new Dictionary<string, object?> { ["timestamp"] = logEvent.Timestamp.UtcDateTime.ToString("O"), ["level"] = logEvent.Level.ToString() };
        var safe = logEvent.Properties.Where(p => Allowed.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        foreach (var pair in safe) fields[char.ToLowerInvariant(pair.Key[0]) + pair.Key[1..]] = pair.Value is ScalarValue scalar ? scalar.Value : pair.Value.ToString();
        // Render the template using only the allowed operational fields.
        using var message = new StringWriter();
        foreach (var token in logEvent.MessageTemplate.Tokens)
        {
            if (token is PropertyToken property && !safe.ContainsKey(property.PropertyName)) message.Write("[redacted]");
            else token.Render(safe, message);
        }
        fields["message"] = message.ToString();
        if (logEvent.Exception is { } error)
            fields["exception"] = new { type = error.GetType().FullName, stackTrace = error.StackTrace };
        output.WriteLine(JsonSerializer.Serialize(fields));
    }
}

internal sealed class TraceEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent evt, ILogEventPropertyFactory factory)
    {
        if (Activity.Current is not { } activity) return;
        evt.AddPropertyIfAbsent(factory.CreateProperty("traceId", activity.TraceId.ToString()));
        evt.AddPropertyIfAbsent(factory.CreateProperty("spanId", activity.SpanId.ToString()));
    }
}
