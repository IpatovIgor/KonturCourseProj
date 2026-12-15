using BackEnd.Data;
using BackEnd.Models;
using HabitTracker.Contracts;
using HabitTracker.Messaging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace BackEnd.Services;

public sealed record DailyListScheduleSnapshot(string UserId, string Kind, long Revision, bool Enabled,
    string LocalTime, string TimeZoneId, string? FirstEligibleDate, long CalendarRevision);
public sealed record UserCalendarSnapshot(string UserId, string TimeZoneId, long CalendarRevision, DateTime? ChangedAtUtc);
public sealed record DailyListEligibility(bool Eligible, NotificationHabitItemV1[] Items, long Revision,
    string? Reason = null, DateTimeOffset? NextDueAtUtc = null, string? TimeZoneId = null);
public sealed record PauseRequest(string From, string To);
public sealed record TimeZoneRequest(string TimeZoneId);
public sealed record PauseResponse(HabitPause? Current, IReadOnlyList<HabitPause> History);
public sealed record StatisticsCounts(int PlannedDays, int CompletedDays, int MissedDays, int PendingDays, decimal? CompletionRatePercent);
public sealed record StatisticsDay(string Date, int PlannedDays, int CompletedDays, int MissedDays, int PendingDays, decimal? CompletionRatePercent);
public sealed record StatisticsHabit(string HabitId, string Name, int PlannedDays, int CompletedDays, int MissedDays, int PendingDays, decimal? CompletionRatePercent);
public sealed record OverallStatistics(string From, string To, int PlannedDays, int CompletedDays, int MissedDays,
    int PendingDays, decimal? CompletionRatePercent, StatisticsDay[] Days, StatisticsHabit[] Habits);

public sealed class DevelopmentFeatures(IMongoDatabase database, IOptions<MongoDbSettings> settings,
    MongoOutbox outbox, RequestEventContext events, IOptions<NotificationFeatures> features,
    TimeProvider clock, WorkerScheduleRepository schedules)
{
    private IMongoCollection<User> Users => database.GetCollection<User>(settings.Value.UsersCollectionName);
    private IMongoCollection<Habit> Habits => database.GetCollection<Habit>("habits");
    private IMongoCollection<HabitCompletion> Marks => database.GetCollection<HabitCompletion>("habitCompletions");
    public static string Kind(string kind) => kind switch
    {
        "morning-plan" or "morningPlan" => "morningPlan",
        "evening-pending" or "eveningPending" => "eveningPending",
        _ => throw HabitApiException.Validation("Неизвестный вид списка")
    };
    private static DailyListSetting Setting(User user, string kind) => kind == "morningPlan" ? user.MorningPlan : user.EveningPending;
    public static UserCalendarSnapshot Calendar(User user) => new(user.Id!, user.TimeZoneId, user.CalendarRevision, user.CalendarChangedAtUtc);
    public static object Profile(User user) => new { user.Id, user.NickName, user.Email, user.TimeZoneId, user.CalendarRevision, CanChangeTimeZone = true };
    public NotificationSettings GetSetting(User user, string kind)
    {
        var value = Setting(user, Kind(kind));
        return new(value.Enabled, value.LocalTime);
    }
    public Task<NotificationSettings> SaveSettingAsync(string owner, string kind, NotificationSettings value, CancellationToken ct)
    {
        kind = Kind(kind);
        var context = events.Capture();
        return database.InSnapshotAsync(async (session, token) =>
        {
            var user = await Users.Find(session, u => u.Id == owner).SingleAsync(token);
            var old = Setting(user, kind);
            if (old.Enabled == value.Enabled && old.LocalTime == value.LocalTime) return value;
            var next = new DailyListSetting
            {
                Enabled = value.Enabled,
                LocalTime = value.LocalTime,
                Revision = old.Revision + 1,
                CalendarRevision = user.CalendarRevision,
                FirstEligibleDate = value.FirstEligibleDate(clock.GetUtcNow(), user.TimeZoneId)
            };
            var update = kind == "morningPlan" ? Builders<User>.Update.Set(u => u.MorningPlan, next)
                : Builders<User>.Update.Set(u => u.EveningPending, next);
            await Users.UpdateOneAsync(session, u => u.Id == owner, update, cancellationToken: token);
            if (features.Value.NotificationsEnabled)
                await outbox.InsertAsync(session, new DailyListSettingsChangedV1(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime,
                    context.CorrelationId, owner, kind, next.Revision, value.Enabled, value.LocalTime, user.TimeZoneId,
                    next.FirstEligibleDate, user.CalendarRevision), context, token);
            return value;
        }, ct);
    }
    public Task<User> ChangeTimeZoneAsync(string owner, string zone, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(zone) || zone != "UTC" && !zone.Contains('/'))
                throw new TimeZoneNotFoundException();
            TimeZoneInfo.FindSystemTimeZoneById(zone);
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw HabitApiException.Validation("Укажите поддерживаемый часовой пояс IANA");
        }
        var context = events.Capture();
        return database.InSnapshotAsync(async (session, token) =>
        {
            var user = await Users.Find(session, u => u.Id == owner).SingleAsync(token);
            if (user.TimeZoneId == zone) return user;
            var now = clock.GetUtcNow().UtcDateTime;
            // Закрываем завершённые интервалы до смены пояса: сдвиг локальной даты назад не должен возобновить старую паузу.
            var oldToday = Date(user);
            await Habits.UpdateManyAsync(session,
                Builders<Habit>.Filter.Eq(h => h.UserId, ObjectId.Parse(owner)) &
                Builders<Habit>.Filter.ElemMatch(h => h.Pauses, Builders<HabitPause>.Filter.Lt(p => p.To, oldToday)),
                Builders<Habit>.Update.Set("pauses.$[expired].closed", true),
                new UpdateOptions
                {
                    ArrayFilters = [new BsonDocumentArrayFilterDefinition<BsonDocument>(
                    new BsonDocument("expired.to", new BsonDocument("$lt", oldToday)))]
                }, token);
            user = await Users.FindOneAndUpdateAsync(session, Builders<User>.Filter.Eq(u => u.Id, owner),
                Builders<User>.Update.Set(u => u.TimeZoneId, zone).Set(u => u.CalendarChangedAtUtc, now).Inc(u => u.CalendarRevision, 1),
                new FindOneAndUpdateOptions<User> { ReturnDocument = ReturnDocument.After }, token);
            await outbox.InsertAsync(session, new TimeZoneChangedV1(Guid.NewGuid(), now, context.CorrelationId,
                owner, zone, user.CalendarRevision, now), context, token);
            return user;
        }, ct);
    }
    public Task<PauseResponse> ReadPauseAsync(User user, ObjectId id, CancellationToken ct) => database.InSnapshotAsync(async (session, token) =>
    {
        var habit = await OwnedHabitAsync(session, user.Id!, id, token);
        return PauseView(habit, Date(user));
    }, ct);
    private static HabitPause? CurrentPause(Habit habit, string today)
    {
        var latest = habit.Pauses.LastOrDefault(p => !p.Closed);
        return latest is not null && string.CompareOrdinal(latest.To, today) >= 0 ? latest : null;
    }
    private static PauseResponse PauseView(Habit habit, string today) => new(CurrentPause(habit, today), habit.Pauses.ToArray());
    private string Date(User user) => NotificationCalendar.LocalDate(clock.GetUtcNow(), user.TimeZoneId).ToString("yyyy-MM-dd");
    private async Task<Habit> OwnedHabitAsync(IClientSessionHandle session, string owner, ObjectId id, CancellationToken ct) =>
        await Habits.Find(session, h => h.Id == id && h.UserId == ObjectId.Parse(owner)).FirstOrDefaultAsync(ct) ?? throw HabitApiException.NotFound();
    public Task<PauseResponse> SavePauseAsync(string owner, ObjectId id, PauseRequest? request, CancellationToken ct)
    {
        var context = events.Capture();
        return database.InSnapshotAsync(async (session, token) =>
        {
            var user = await Users.Find(session, u => u.Id == owner).SingleAsync(token);
            var habit = await OwnedHabitAsync(session, owner, id, token);
            if (habit.Status != "active") throw HabitApiException.Archived();
            await Users.UpdateOneAsync(session, u => u.Id == owner, Builders<User>.Update.Inc(u => u.CalendarWriteRevision, 1), cancellationToken: token);
            var today = Date(user);
            var current = CurrentPause(habit, today);
            if (request is not null)
            {
                var from = HabitService.ParseDate(request.From); var to = HabitService.ParseDate(request.To);
                if (to < from || string.CompareOrdinal(request.To, today) < 0 ||
                    (string.CompareOrdinal(request.From, today) < 0 && current?.From != request.From))
                    throw HabitApiException.Validation("Пауза должна начинаться сегодня или позже");
                var markFilter = Builders<HabitCompletion>.Filter;
                if (await Marks.Find(session, markFilter.Eq(m => m.UserId, habit.UserId) &
                    markFilter.Eq(m => m.HabitId, id) & markFilter.Gte(m => m.Date, request.From) &
                    markFilter.Lte(m => m.Date, request.To)).AnyAsync(token))
                    throw HabitApiException.Validation("В выбранном периоде уже есть отметка. Измените даты паузы");
            }
            var next = habit.Pauses.Where(p => !ReferenceEquals(p, current))
                .Select(p => p with { Closed = true }).ToList();
            if (current is not null && string.CompareOrdinal(current.From, today) < 0)
            {
                var yesterday = HabitService.ParseDate(today).AddDays(-1).ToString("yyyy-MM-dd");
                if (request is null || request.From != current.From) next.Add(new(current.From, yesterday) { Closed = true });
            }
            if (request is not null) next.Add(new(request.From, request.To));
            habit.Pauses = next;
            habit.Revision++;
            habit.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await Habits.ReplaceOneAsync(session, h => h.Id == id && h.UserId == habit.UserId, habit, cancellationToken: token);
            if (features.Value.NotificationsEnabled)
                await outbox.InsertAsync(session, HabitScheduleSnapshot.From(habit, user.TimeZoneId, user.CalendarRevision)
                    .AsEvent("edited", clock.GetUtcNow().UtcDateTime, context), context, token);
            return PauseView(habit, today);
        }, ct);
    }
    public async Task<SchedulePage<DailyListScheduleSnapshot>> DailyListPageAsync(string? after, int limit, CancellationToken ct)
    {
        var page = await UserPageAsync(after, limit, ct);
        return new(page.Items.SelectMany(user => new[] { "morningPlan", "eveningPending" }.Select(kind =>
        {
            var s = Setting(user, kind);
            return new DailyListScheduleSnapshot(user.Id!, kind, s.Revision, s.Enabled, s.LocalTime, user.TimeZoneId, FirstEligibleDate(user, s), user.CalendarRevision);
        })).ToArray(), page.NextCursor);
    }
    public async Task<SchedulePage<UserCalendarSnapshot>> CalendarPageAsync(string? after, int limit, CancellationToken ct)
    {
        var page = await UserPageAsync(after, limit, ct);
        return new(page.Items.Select(Calendar).ToArray(), page.NextCursor);
    }
    private async Task<SchedulePage<User>> UserPageAsync(string? after, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 200) throw HabitApiException.Validation("Размер страницы должен быть от 1 до 200");
        var items = await schedules.SummaryPageAsync(after is null ? null : WorkerSchedules.ParseId(after), limit + 1, ct);
        var more = items.Count > limit; if (more) items.RemoveAt(limit);
        return new(items, more ? items[^1].Id : null);
    }
    public async Task<UserCalendarSnapshot> ReadCalendarAsync(string id, CancellationToken ct) => Calendar(
        await Users.Find(u => u.Id == WorkerSchedules.ParseId(id).ToString()).FirstOrDefaultAsync(ct)
            ?? throw new HabitApiException(404, "user_not_found", "Пользователь не найден"));
    private static string? FirstEligibleDate(User user, DailyListSetting setting)
    {
        if (setting.CalendarRevision == user.CalendarRevision) return setting.FirstEligibleDate;
        if (user.CalendarChangedAtUtc is not { } changed) return null;
        var day = NotificationCalendar.LocalDate(new DateTimeOffset(changed), user.TimeZoneId);
        if (NotificationCalendar.DueAtUtc(day, TimeOnly.ParseExact(setting.LocalTime, "HH:mm"), user.TimeZoneId).UtcDateTime <= changed)
            day = day.AddDays(1);
        return day.ToString("yyyy-MM-dd");
    }
    public async Task<DailyListEligibility> DailyListAsync(string id, string kind, string date, CancellationToken ct)
    {
        kind = Kind(kind); var day = HabitService.ParseDate(date);
        var (user, habits, marks) = await schedules.ReadSummaryAsync(WorkerSchedules.ParseId(id), date, ct);
        if (user is null) throw new HabitApiException(404, "user_not_found", "Пользователь не найден");
        var setting = Setting(user, kind);
        var result = new DailyListEligibility(false, [], setting.Revision, TimeZoneId: user.TimeZoneId);
        if (!setting.Enabled || date != Date(user) || string.CompareOrdinal(date, FirstEligibleDate(user, setting)) < 0) return result;
        var due = NotificationCalendar.DueAtUtc(day, TimeOnly.ParseExact(setting.LocalTime, "HH:mm"), user.TimeZoneId);
        if (user.CalendarChangedAtUtc is { } changed && due.UtcDateTime <= changed) return result;
        if (due > clock.GetUtcNow()) return result with { Reason = "notDueYet", NextDueAtUtc = due };
        var items = habits.Where(h => HabitService.IsScheduled(h, day, date) && (kind == "morningPlan" || !marks.Contains(h.Id)))
            .OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).Select(h => new NotificationHabitItemV1(h.Id.ToString(), h.Name)).ToArray();
        return result with { Eligible = items.Length > 0, Items = items };
    }
    public Task<OverallStatistics> StatisticsAsync(User owner, string? from, string? to, CancellationToken ct) => database.InSnapshotAsync(async (session, token) =>
    {
        var today = HabitService.ParseDate(Date(owner));
        var first = from is null && to is null ? today.AddDays(-29) : HabitService.ParseDate(from ?? "");
        var last = from is null && to is null ? today : HabitService.ParseDate(to ?? "");
        if (last < first || last > today || last.DayNumber - first.DayNumber >= 366) throw HabitApiException.Validation("Некорректный период статистики");
        var id = ObjectId.Parse(owner.Id);
        var habits = await Habits.Find(session, h => h.UserId == id).ToListAsync(token);
        var marks = (await Marks.Find(session, m => m.UserId == id && string.Compare(m.Date, first.ToString("yyyy-MM-dd")) >= 0 && string.Compare(m.Date, last.ToString("yyyy-MM-dd")) <= 0).ToListAsync(token))
            .Select(m => (m.HabitId, m.Date)).ToHashSet();
        var dates = Enumerable.Range(first.DayNumber, last.DayNumber - first.DayNumber + 1).Select(DateOnly.FromDayNumber).ToArray();
        var rows = habits.SelectMany(h => dates.Where(d => (h.ArchivedDate is null || string.CompareOrdinal(d.ToString("yyyy-MM-dd"), h.ArchivedDate) <= 0) && HabitService.IsScheduled(h, d, d.ToString("yyyy-MM-dd")))
            .Select(d => new { Habit = h, Date = d.ToString("yyyy-MM-dd"), Status = marks.Contains((h.Id, d.ToString("yyyy-MM-dd"))) ? "completed" : d == today ? "pending" : "missed" })).ToArray();
        StatisticsCounts Count(IEnumerable<string> statuses)
        {
            var all = statuses.ToArray(); var completed = all.Count(s => s == "completed");
            return new(all.Length, completed, all.Count(s => s == "missed"), all.Count(s => s == "pending"), all.Length == 0 ? null : Math.Round(100m * completed / all.Length, 2, MidpointRounding.AwayFromZero));
        }
        var counts = Count(rows.Select(r => r.Status));
        var days = dates.Select(d => { var date = d.ToString("yyyy-MM-dd"); var n = Count(rows.Where(r => r.Date == date).Select(r => r.Status)); return new StatisticsDay(date, n.PlannedDays, n.CompletedDays, n.MissedDays, n.PendingDays, n.CompletionRatePercent); }).ToArray();
        var byHabit = habits.Select(h => { var n = Count(rows.Where(r => r.Habit.Id == h.Id).Select(r => r.Status)); return new StatisticsHabit(h.Id.ToString(), h.Name, n.PlannedDays, n.CompletedDays, n.MissedDays, n.PendingDays, n.CompletionRatePercent); })
            .OrderByDescending(h => h.MissedDays).ThenBy(h => h.Name).ThenBy(h => h.HabitId).ToArray();
        return new OverallStatistics(first.ToString("yyyy-MM-dd"), last.ToString("yyyy-MM-dd"), counts.PlannedDays, counts.CompletedDays, counts.MissedDays, counts.PendingDays, counts.CompletionRatePercent, days, byHabit);
    }, ct);
}
