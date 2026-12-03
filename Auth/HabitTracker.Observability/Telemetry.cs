using System.Diagnostics;

namespace HabitTracker.Observability;

public static class Telemetry
{
    public const string SourceName = "HabitTracker";
    public static readonly ActivitySource ActivitySource = new(SourceName);
}
