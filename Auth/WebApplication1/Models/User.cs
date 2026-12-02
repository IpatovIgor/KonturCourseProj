using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace BackEnd.Models;

[BsonIgnoreExtraElements]
public class User
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string? Id { get; set; }

    [BsonElement("nickName")]
    public string NickName { get; set; } = string.Empty;

    [BsonElement("email")]
    public string Email { get; set; } = string.Empty;

    [BsonElement("passwordHash")]
    public string PasswordHash { get; set; } = string.Empty;

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [BsonElement("lastLoginAt")]
    public DateTime? LastLoginAt { get; set; }

    [BsonElement("summaryEnabled")]
    public bool SummaryEnabled { get; set; }
    [BsonElement("summaryLocalTime")]
    public string SummaryLocalTime { get; set; } = "21:00";
    [BsonElement("summaryRevision")]
    public long SummaryRevision { get; set; }

    [BsonElement("morningPlan")]
    public DailyListSetting MorningPlan { get; set; } = new() { LocalTime = "08:00" };
    [BsonElement("eveningPending")]
    public DailyListSetting EveningPending { get; set; } = new() { LocalTime = "20:00" };
    [BsonElement("calendarWriteRevision"), BsonIgnoreIfDefault]
    public long CalendarWriteRevision { get; set; }
    [BsonElement("calendarRevision"), BsonIgnoreIfDefault]
    public long CalendarRevision { get; set; }
    [BsonElement("calendarChangedAtUtc"), BsonIgnoreIfNull]
    public DateTime? CalendarChangedAtUtc { get; set; }

    public const string DefaultTimeZoneId = "Asia/Yekaterinburg";

    [BsonElement("timeZoneId")]
    public string TimeZoneId { get; set; } = DefaultTimeZoneId;

    [BsonElement("timeZoneLocked")]
    public bool TimeZoneLocked { get; set; }

    public bool ShouldSerializeMorningPlan() => HasDailyListSetting(MorningPlan, "08:00");
    public bool ShouldSerializeEveningPending() => HasDailyListSetting(EveningPending, "20:00");

    private static bool HasDailyListSetting(DailyListSetting setting, string defaultTime) =>
        setting.Enabled || setting.LocalTime != defaultTime || setting.FirstEligibleDate is not null
        || setting.Revision != 0 || setting.CalendarRevision != 0;
}

[BsonIgnoreExtraElements]
public sealed class DailyListSetting
{
    public bool Enabled { get; set; }
    public string LocalTime { get; set; } = "08:00";
    public string? FirstEligibleDate { get; set; }
    public long Revision { get; set; }
    [BsonIgnoreIfDefault]
    public long CalendarRevision { get; set; }
}
