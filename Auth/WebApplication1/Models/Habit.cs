using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace BackEnd.Models;

[BsonIgnoreExtraElements]
public sealed class Habit
{
    [BsonId]
    public ObjectId Id { get; set; }

    [BsonElement("userId")]
    public ObjectId UserId { get; set; }

    [BsonElement("name")]
    public string Name { get; set; } = "";

    [BsonElement("description")]
    public string? Description { get; set; }

    [BsonElement("startDate")]
    public string StartDate { get; set; } = "";

    [BsonElement("scheduleVersions")]
    public List<HabitSchedule> ScheduleVersions { get; set; } = [];

    [BsonElement("status")]
    public string Status { get; set; } = "active";

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; }

    [BsonElement("updatedAt")]
    public DateTime UpdatedAt { get; set; }

    [BsonElement("archivedAt")]
    public DateTime? ArchivedAt { get; set; }

    [BsonElement("archivedDate")]
    public string? ArchivedDate { get; set; }

    [BsonElement("reminderEnabled")]
    public bool ReminderEnabled { get; set; }
    [BsonElement("reminderLocalTime")]
    public string ReminderLocalTime { get; set; } = "20:00";
    [BsonElement("reminderFirstEligibleDate"), BsonIgnoreIfNull]
    public string? ReminderFirstEligibleDate { get; set; }

    [BsonElement("reminderSettingsChangedAtUtc"), BsonIgnoreIfNull]
    public DateTime? ReminderSettingsChangedAtUtc { get; set; }

    [BsonElement("pauses")]
    public List<HabitPause> Pauses { get; set; } = [];

    public bool ShouldSerializePauses() => Pauses.Count != 0;

    [BsonElement("revision")]
    public long Revision { get; set; }
}

public sealed record HabitSchedule(
    [property: BsonElement("effectiveFrom")] string EffectiveFrom,
    [property: BsonElement("daysOfWeek")] int[] DaysOfWeek);

public sealed class HabitCompletion
{
    [BsonId]
    public ObjectId Id { get; set; }

    [BsonElement("userId")]
    public ObjectId UserId { get; set; }

    [BsonElement("habitId")]
    public ObjectId HabitId { get; set; }

    [BsonElement("date")]
    public string Date { get; set; } = "";

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; }
}

public sealed record HabitPause(
    [property: BsonElement("from")] string From,
    [property: BsonElement("to")] string To)
{
    [BsonElement("closed"), BsonIgnoreIfDefault]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Closed { get; init; }
}
