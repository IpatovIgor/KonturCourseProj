using System.Text.Json.Serialization;
using HabitTracker.Notifications.Models;

namespace HabitTracker.Notifications.Contracts;

public sealed record NotificationDto(
    string Id, string Kind, string LocalDate, DateTime CreatedAtUtc, DateTime? ReadAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HabitId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HabitName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Planned,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Completed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Pending,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NotificationHabitItem[]? Items = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OriginalNotificationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? SnoozeDueAtUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CorrelationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TraceId = null)
{
    public static NotificationDto FromSignalR(Notification value, string? correlationId, string? traceId) =>
        From(value) with { CorrelationId = correlationId, TraceId = traceId };

    public static NotificationDto From(Notification value) => new(
        value.Id, value.Kind, value.LocalDate, value.CreatedAtUtc, value.ReadAtUtc,
        value.HabitId, value.HabitName, value.Planned, value.Completed, value.Pending, value.Items, value.OriginalNotificationId, value.SnoozeDueAtUtc);
}

public sealed record NotificationPage(IReadOnlyList<NotificationDto> Items, string? NextCursor, long UnreadCount);
