using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace HabitTracker.Worker.Models;

public static class JobStatus
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

public static class JobKind
{
    public const string HabitReminder = "habitReminder";
    public const string DailySummary = "dailySummary";
    public const string MorningPlan = "morningPlan";
    public const string EveningPending = "eveningPending";
    public const string HabitReminderSnooze = "habitReminderSnooze";
}

[BsonIgnoreExtraElements]
public sealed class Job
{
    [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid Id { get; init; }

    [BsonElement("originalNotificationId"), BsonIgnoreIfNull]
    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid? OriginalNotificationId { get; init; }

    [BsonElement("kind")]
    public required string Kind { get; init; }

    [BsonElement("userId")]
    public required string UserId { get; init; }

    [BsonElement("habitKey")]
    public required string HabitKey { get; init; }    // Идентификатор привычки; для сводки — пустая строка.

    [BsonElement("localDate")]
    public required string LocalDate { get; init; }   // Локальная дата в формате YYYY-MM-DD.

    [BsonElement("scheduleRevision")]
    public long ScheduleRevision { get; init; }

    [BsonElement("dueAtUtc")]
    public DateTime DueAtUtc { get; init; }

    [BsonElement("scheduledDueAtUtc"), BsonIgnoreIfNull]
    public DateTime? ScheduledDueAtUtc { get; init; }

    [BsonElement("timeZoneId")]
    public required string TimeZoneId { get; init; }

    [BsonElement("status")]
    public string Status { get; set; } = JobStatus.Pending;

    [BsonElement("attempts")]
    public int Attempts { get; set; }

    [BsonElement("httpFailureCount")]
    public int HttpFailureCount { get; set; }

    [BsonElement("leaseOwner")]
    public string? LeaseOwner { get; set; }

    [BsonElement("leaseUntil")]
    public DateTime? LeaseUntil { get; set; }

    [BsonElement("leaseVersion")]
    public int LeaseVersion { get; set; }

    [BsonElement("lastErrorCode")]
    public string? LastErrorCode { get; set; }

    [BsonElement("lastEventId"), BsonGuidRepresentation(GuidRepresentation.Standard), BsonIgnoreIfNull]
    public Guid? LastEventId { get; init; }

    [BsonElement("lastCorrelationId"), BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid? LastCorrelationId { get; set; }

    [BsonElement("lastTraceState")]
    public string? LastTraceState { get; init; }

    [BsonElement("lastTraceParent")]
    public string? LastTraceParent { get; set; }

    [BsonElement("lastUpdated")]
    public DateTime LastUpdatedAtUtc { get; set; }
}
