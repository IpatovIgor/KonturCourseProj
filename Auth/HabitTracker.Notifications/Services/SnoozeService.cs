using HabitTracker.Contracts;
using HabitTracker.Messaging;
using HabitTracker.Notifications.Data;
using HabitTracker.Notifications.Models;
using MongoDB.Driver;

namespace HabitTracker.Notifications.Services;

public sealed record SnoozeResult(int Status, DateTime? DueAtUtc = null);

public sealed class SnoozeService(NotificationRepository repository, IMongoDatabase database,
    MongoOutbox outbox, IAccountCalendar calendar, TimeProvider clock)
{
    public async Task<SnoozeResult> RequestAsync(string owner, string id, CancellationToken ct)
    {
        var original = await repository.FindOwnedAsync(owner, id, ct);
        if (original is null)
            return new(404);
        if (original.Kind != "habitReminder")
            return new(409);
        if (original.SnoozeDueAtUtc is { } existing)
            return new(202, existing);
        string zone;
        try
        {
            zone = await calendar.TimeZoneAsync(owner, ct);
        }
        catch (Exception error) when (error is HttpRequestException || error is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new(503);
        }

        // MongoDB хранит даты с точностью до миллисекунд; заранее отбрасываем меньшие доли секунды, чтобы сохранённое и возвращённое время совпадали.
        var now = DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        if (NotificationCalendar.LocalDate(now, zone).ToString("yyyy-MM-dd") != original.LocalDate)
            return new(409);
        var due = now.AddMinutes(30).UtcDateTime;
        var context = EventContext.Capture(Guid.NewGuid());
        using var session = await database.Client.StartSessionAsync(cancellationToken: ct);
        return await session.WithTransactionAsync(async (transaction, token) =>
        {
            var notifications = database.GetCollection<Notification>("notifications");
            var saved = await notifications.Find(transaction, item => item.Id == id && item.UserId == owner)
                .FirstOrDefaultAsync(token);
            if (saved is null)
                return new SnoozeResult(404);
            if (saved.SnoozeDueAtUtc is { } persisted)
                return new SnoozeResult(202, persisted);
            await notifications.UpdateOneAsync(transaction, item => item.Id == id,
                Builders<Notification>.Update.Set(item => item.SnoozeDueAtUtc, due), cancellationToken: token);
            var message = new ReminderSnoozedV1(Guid.NewGuid(), now.UtcDateTime, context.CorrelationId,
                Guid.Parse(id), owner, saved.HabitId!, saved.LocalDate, due);
            await outbox.InsertAsync(transaction, message, context, token);
            return new SnoozeResult(202, due);
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
    }
}
