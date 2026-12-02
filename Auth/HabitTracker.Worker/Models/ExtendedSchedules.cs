using MongoDB.Bson.Serialization.Attributes;
namespace HabitTracker.Worker.Models;
public sealed class UserCalendarProjection
{
    [BsonId] public required string Id { get; set; }
    public required string TimeZoneId { get; set; }
    public long Revision { get; set; }
    public DateTime? ChangedAtUtc { get; set; }
    public bool ReconciliationPending { get; set; }
    public int ReconciliationVersion { get; set; }
}
public sealed class DailyListSchedule
{
    [BsonGuidRepresentation(MongoDB.Bson.GuidRepresentation.Standard)]
    public Guid? LastEventId { get; set; }
    [BsonGuidRepresentation(MongoDB.Bson.GuidRepresentation.Standard)]
    public Guid? LastCorrelationId { get; set; }
    public string? LastTraceParent { get; set; }
    public string? LastTraceState { get; set; }
    [BsonId] public required string Id { get; set; }
    public required string UserId { get; set; }
    public required string Kind { get; set; }
    public long Revision { get; set; }
    public bool Enabled { get; set; }
    public required string LocalTime { get; set; }
    public required string TimeZoneId { get; set; }
    public string? FirstEligibleDate { get; set; }
    public long CalendarRevision { get; set; }
    public int CalendarFloorVersion { get; set; }
    public DateTime? NextDueAtUtc { get; set; }
    public string? NextLocalDate { get; set; }
}
