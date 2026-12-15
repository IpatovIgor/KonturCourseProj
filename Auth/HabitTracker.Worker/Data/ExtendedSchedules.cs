using HabitTracker.Messaging;
using System.Globalization;
using HabitTracker.Contracts;
using HabitTracker.Worker.Contracts;
using HabitTracker.Worker.Models;
using HabitTracker.Worker.Scheduling;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace HabitTracker.Worker.Data;

public sealed class ExtendedSchedules(IMongoDatabase database, MongoTransactions transactions,
    ScheduleCalculator calculator, TimeProvider clock)
{
    public Task ApplyCalendarAsync(UserCalendarSnapshot snapshot, CancellationToken ct) => transactions.RunAsync(async session =>
    {
        if (!ObjectId.TryParse(snapshot.UserId, out _) || snapshot.CalendarRevision < 0)
            throw new InvalidScheduleException("Invalid user calendar");
        TimeZoneInfo.FindSystemTimeZoneById(snapshot.TimeZoneId);
        var collection = database.GetCollection<UserCalendarProjection>("userCalendars");
        var old = await collection.Find(session, x => x.Id == snapshot.UserId).FirstOrDefaultAsync(ct);
        if (old is not null && old.Revision >= snapshot.CalendarRevision) return false;
        await collection.ReplaceOneAsync(session, x => x.Id == snapshot.UserId, new UserCalendarProjection
        { Id = snapshot.UserId, TimeZoneId = snapshot.TimeZoneId, Revision = snapshot.CalendarRevision, ChangedAtUtc = snapshot.ChangedAtUtc, ReconciliationPending = snapshot.CalendarRevision > 0, ReconciliationVersion = 2 },
            new ReplaceOptions { IsUpsert = true }, ct);
        return true;
    }, ct);

    public Task ApplyDailyAsync(DailyListScheduleSnapshot snapshot, CancellationToken ct, Guid? eventId = null, EventContext? eventContext = null) => transactions.RunAsync(async session =>
    {
        if (!ObjectId.TryParse(snapshot.UserId, out _) || snapshot.Revision < 0 || snapshot.CalendarRevision < 0 ||
            !TimeOnly.TryParseExact(snapshot.LocalTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidScheduleException("Invalid daily list settings");
        if (snapshot.Kind is not (JobKind.MorningPlan or JobKind.EveningPending))
            throw new InvalidScheduleException("Unknown daily list kind");
        var collection = database.GetCollection<DailyListSchedule>("dailyListSchedules");
        var id = snapshot.UserId + ":" + snapshot.Kind;
        var old = await collection.Find(session, x => x.Id == id).FirstOrDefaultAsync(ct);
        if (old is not null && old.Revision >= snapshot.Revision) return false;
        var calendar = await database.GetCollection<UserCalendarProjection>("userCalendars")
            .Find(session, x => x.Id == snapshot.UserId).FirstOrDefaultAsync(ct);
        if (old is not null && old.CalendarRevision > snapshot.CalendarRevision &&
            (calendar is null || old.CalendarRevision > calendar.Revision))
            snapshot = snapshot with
            {
                TimeZoneId = old.TimeZoneId,
                CalendarRevision = old.CalendarRevision,
                FirstEligibleDate = old.FirstEligibleDate
            };
        var model = new DailyListSchedule
        {
            Id = id,
            LastEventId = eventId,
            LastCorrelationId = eventContext?.CorrelationId,
            LastTraceParent = eventContext?.TraceParent,
            LastTraceState = eventContext?.TraceState,
            UserId = snapshot.UserId,
            Kind = snapshot.Kind,
            Revision = snapshot.Revision,
            Enabled = snapshot.Enabled,
            LocalTime = snapshot.LocalTime,
            TimeZoneId = calendar is not null && calendar.Revision > snapshot.CalendarRevision ? calendar.TimeZoneId : snapshot.TimeZoneId,
            FirstEligibleDate = calendar is not null && calendar.Revision > snapshot.CalendarRevision
                ? FirstEligibleDate(calendar, snapshot.LocalTime) : snapshot.FirstEligibleDate,
            CalendarRevision = Math.Max(calendar?.Revision ?? 0, snapshot.CalendarRevision),
            CalendarFloorVersion = 1
        };
        SetNext(model, clock.GetUtcNow(), null);
        await collection.ReplaceOneAsync(session, x => x.Id == id, model, new ReplaceOptions { IsUpsert = true }, ct);
        return true;
    }, ct);

    public Task SnoozeAsync(ReminderSnoozedV1 message, CancellationToken ct) => transactions.RunAsync(async session =>
    {
        if (message.EventId == Guid.Empty || message.CorrelationId == Guid.Empty || message.NotificationId == Guid.Empty ||
            message.DueAtUtc.Kind != DateTimeKind.Utc || message.OccurredAtUtc.Kind != DateTimeKind.Utc ||
            message.DueAtUtc != message.OccurredAtUtc.AddMinutes(30))
            throw new InvalidScheduleException("Invalid snooze");
        var jobs = database.GetCollection<Job>("jobs");
        var original = await jobs.Find(session, x => x.Id == message.NotificationId).FirstOrDefaultAsync(ct);
        if (original is null || original.Kind != JobKind.HabitReminder || original.Status != JobStatus.Completed ||
            original.UserId != message.UserId || original.HabitKey != message.HabitId || original.LocalDate != message.LocalDate)
            throw new InvalidScheduleException("Invalid original reminder");
        var calendar = await database.GetCollection<UserCalendarProjection>("userCalendars")
            .Find(session, x => x.Id == message.UserId).FirstOrDefaultAsync(ct);
        var zone = calendar?.TimeZoneId ?? original.TimeZoneId;
        var exists = await jobs.Find(session, x => x.UserId == message.UserId && x.Kind == JobKind.HabitReminderSnooze &&
            x.HabitKey == message.HabitId && x.LocalDate == message.LocalDate).AnyAsync(ct);
        if (!exists) await jobs.InsertOneAsync(session, new Job
        {
            Id = Guid.NewGuid(),
            UserId = message.UserId,
            Kind = JobKind.HabitReminderSnooze,
            HabitKey = message.HabitId,
            OriginalNotificationId = message.NotificationId,
            LocalDate = message.LocalDate,
            DueAtUtc = message.DueAtUtc,
            TimeZoneId = zone,
            ScheduleRevision = original.ScheduleRevision,
            Status = JobStatus.Pending,
            LastEventId = message.EventId,
            LastCorrelationId = message.CorrelationId,
            LastTraceParent = EventContext.Capture(message.CorrelationId).TraceParent,
            LastTraceState = EventContext.Capture(message.CorrelationId).TraceState,
            LastUpdatedAtUtc = clock.GetUtcNow().UtcDateTime
        }, cancellationToken: ct);
        return true;
    }, ct);

    public async Task TickAsync(CancellationToken ct)
    {
        // Сохранённый признак незавершённого согласования и ограниченные порции записей позволяют продолжить работу после сбоя без перебора всех аккаунтов.
        var pending = await database.GetCollection<UserCalendarProjection>("userCalendars")
            .Find(x => x.ReconciliationPending && x.Revision > 0).SortBy(x => x.Id).Limit(20).ToListAsync(ct);
        foreach (var calendar in pending) await ReconcileCalendarAsync(calendar, ct);
        var now = clock.GetUtcNow();
        var collection = database.GetCollection<DailyListSchedule>("dailyListSchedules");
        var due = await collection.Find(x => x.Enabled && x.NextDueAtUtc != null && x.NextDueAtUtc <= now.UtcDateTime).Limit(100).ToListAsync(ct);
        foreach (var item in due) await transactions.RunAsync(async session =>
        {
            var current = await collection.Find(session, x => x.Id == item.Id).FirstOrDefaultAsync(ct);
            if (current is null || current.NextDueAtUtc > now.UtcDateTime || !current.Enabled) return false;
            if (current.NextLocalDate != NotificationCalendar.LocalDate(now, current.TimeZoneId).ToString("yyyy-MM-dd"))
                SetNext(current, now, null);
            if (current.NextDueAtUtc <= now.UtcDateTime)
            {
                await new JobRepository(database).UpsertPendingAsync(session, new Job
                {
                    Id = Guid.NewGuid(),
                    UserId = current.UserId,
                    Kind = current.Kind,
                    HabitKey = "",
                    LocalDate = current.NextLocalDate!,
                    DueAtUtc = current.NextDueAtUtc!.Value,
                    TimeZoneId = current.TimeZoneId,
                    ScheduleRevision = current.Revision,
                    Status = JobStatus.Pending,
                    LastEventId = current.LastEventId,
                    LastCorrelationId = current.LastCorrelationId,
                    LastTraceParent = current.LastTraceParent,
                    LastTraceState = current.LastTraceState,
                    LastUpdatedAtUtc = now.UtcDateTime
                }, ct);
                SetNext(current, now, current.NextLocalDate);
            }
            await collection.ReplaceOneAsync(session, x => x.Id == current.Id, current, cancellationToken: ct);
            return true;
        }, ct);
    }

    private async Task ReconcileCalendarAsync(UserCalendarProjection calendar, CancellationToken ct)
    {
        var habits = database.GetCollection<HabitSchedule>("habitSchedules");
        var habitFilter = HabitCalendarFilter(calendar);
        using var cursor = await habits.Find(habitFilter).Limit(100).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct)) foreach (var habit in cursor.Current)
            {
                var doc = habit.ToBsonDocument();
                doc["timeZoneId"] = calendar.TimeZoneId;
                doc["calendarRevision"] = calendar.Revision;
                var model = BsonSerializer.Deserialize<HabitSchedule>(doc);
                var now = clock.GetUtcNow();
                var slot = calculator.NextHabitDue(model, now, null);
                if (slot is not null && slot.DueAtUtc <= (calendar.ChangedAtUtc ?? now.UtcDateTime))
                    slot = calculator.NextHabitDue(model, now, slot.LocalDate);
                await habits.UpdateOneAsync(Builders<HabitSchedule>.Filter.Eq(x => x.Id, habit.Id) &
                    Builders<HabitSchedule>.Filter.Eq(x => x.Revision, habit.Revision) & HabitCalendarFilter(calendar),
                    Builders<HabitSchedule>.Update.Set(x => x.TimeZoneId, calendar.TimeZoneId).Set(x => x.CalendarRevision, calendar.Revision)
                        .Set(x => x.ReminderCalendarVersion, 1)
                        .Set(x => x.NextDueAtUtc, slot?.DueAtUtc).Set(x => x.NextLocalDate, slot?.LocalDate), cancellationToken: ct);
            }
        var summaries = database.GetCollection<SummarySchedule>("summarySchedules");
        var summary = await summaries.Find(Builders<SummarySchedule>.Filter.Eq(x => x.Id, calendar.Id) & OlderCalendar<SummarySchedule>(calendar.Revision)).FirstOrDefaultAsync(ct);
        if (summary is not null)
        {
            var now = clock.GetUtcNow(); var date = NotificationCalendar.LocalDate(now, calendar.TimeZoneId);
            var due = NotificationCalendar.DueAtUtc(date, TimeOnly.ParseExact(summary.LocalTime, "HH:mm"), calendar.TimeZoneId);
            if (due.UtcDateTime <= (calendar.ChangedAtUtc ?? now.UtcDateTime)) { date = date.AddDays(1); due = NotificationCalendar.DueAtUtc(date, TimeOnly.ParseExact(summary.LocalTime, "HH:mm"), calendar.TimeZoneId); }
            await summaries.UpdateOneAsync(Builders<SummarySchedule>.Filter.Eq(x => x.Id, summary.Id) &
                Builders<SummarySchedule>.Filter.Eq(x => x.Revision, summary.Revision) & OlderCalendar<SummarySchedule>(calendar.Revision),
                Builders<SummarySchedule>.Update.Set(x => x.TimeZoneId, calendar.TimeZoneId).Set(x => x.CalendarRevision, calendar.Revision)
                    .Set(x => x.NextDueAtUtc, summary.Enabled ? due.UtcDateTime : null).Set(x => x.NextLocalDate, summary.Enabled ? date.ToString("yyyy-MM-dd") : null), cancellationToken: ct);
        }
        var lists = database.GetCollection<DailyListSchedule>("dailyListSchedules");
        foreach (var list in await lists.Find(ListCalendarFilter(calendar)).Limit(100).ToListAsync(ct))
        {
            list.FirstEligibleDate = FirstEligibleDate(calendar, list.LocalTime);
            list.CalendarFloorVersion = 1;
            list.TimeZoneId = calendar.TimeZoneId; list.CalendarRevision = calendar.Revision;
            SetNext(list, clock.GetUtcNow(), null);
            if (list.NextDueAtUtc <= calendar.ChangedAtUtc) SetNext(list, clock.GetUtcNow(), list.NextLocalDate);
            await lists.ReplaceOneAsync(Builders<DailyListSchedule>.Filter.Eq(x => x.Id, list.Id) &
                Builders<DailyListSchedule>.Filter.Eq(x => x.Revision, list.Revision) & ListCalendarFilter(calendar), list, cancellationToken: ct);
        }
        if (!await habits.Find(habitFilter).AnyAsync(ct) &&
            !await summaries.Find(Builders<SummarySchedule>.Filter.Eq(x => x.Id, calendar.Id) & OlderCalendar<SummarySchedule>(calendar.Revision)).AnyAsync(ct) &&
            !await lists.Find(ListCalendarFilter(calendar)).AnyAsync(ct))
            await database.GetCollection<UserCalendarProjection>("userCalendars").UpdateOneAsync(
                x => x.Id == calendar.Id && x.Revision == calendar.Revision,
                Builders<UserCalendarProjection>.Update.Set(x => x.ReconciliationPending, false), cancellationToken: ct);
    }

    private static FilterDefinition<HabitSchedule> HabitCalendarFilter(UserCalendarProjection calendar)
    {
        var f = Builders<HabitSchedule>.Filter;
        return f.Eq(x => x.UserId, calendar.Id) & (OlderCalendar<HabitSchedule>(calendar.Revision) |
            (f.Eq(x => x.CalendarRevision, calendar.Revision) &
                (f.Lt(x => x.ReminderCalendarVersion, 1) | f.Exists(x => x.ReminderCalendarVersion, false))));
    }

    private static FilterDefinition<DailyListSchedule> ListCalendarFilter(UserCalendarProjection calendar)
    {
        var f = Builders<DailyListSchedule>.Filter;
        return f.Eq(x => x.UserId, calendar.Id) & (OlderCalendar<DailyListSchedule>(calendar.Revision) |
            (f.Eq(x => x.CalendarRevision, calendar.Revision) &
                (f.Lt(x => x.CalendarFloorVersion, 1) | f.Exists(x => x.CalendarFloorVersion, false))));
    }

    // Сравнение MongoDB не выбирает документы без поля; в старых расписаниях поле calendarRevision отсутствовало, поэтому проверяем и его наличие.
    private static FilterDefinition<T> OlderCalendar<T>(long revision) =>
        Builders<T>.Filter.Lt("CalendarRevision", revision) | Builders<T>.Filter.Exists("CalendarRevision", false);

    private static string? FirstEligibleDate(UserCalendarProjection calendar, string time)
    {
        if (calendar.ChangedAtUtc is not { } changed) return null;
        var date = NotificationCalendar.LocalDate(new DateTimeOffset(changed), calendar.TimeZoneId);
        if (NotificationCalendar.DueAtUtc(date, TimeOnly.ParseExact(time, "HH:mm"), calendar.TimeZoneId).UtcDateTime <= changed)
            date = date.AddDays(1);
        return date.ToString("yyyy-MM-dd");
    }

    private static void SetNext(DailyListSchedule list, DateTimeOffset now, string? after)
    {
        if (!list.Enabled) { list.NextDueAtUtc = null; list.NextLocalDate = null; return; }
        var date = NotificationCalendar.LocalDate(now, list.TimeZoneId);
        if (after is not null && DateOnly.ParseExact(after, "yyyy-MM-dd", CultureInfo.InvariantCulture) >= date)
            date = DateOnly.ParseExact(after, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(1);
        if (list.FirstEligibleDate is { } first && DateOnly.ParseExact(first, "yyyy-MM-dd", CultureInfo.InvariantCulture) > date)
            date = DateOnly.ParseExact(first, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        list.NextLocalDate = date.ToString("yyyy-MM-dd");
        list.NextDueAtUtc = NotificationCalendar.DueAtUtc(date, TimeOnly.ParseExact(list.LocalTime, "HH:mm"), list.TimeZoneId).UtcDateTime;
    }
}
