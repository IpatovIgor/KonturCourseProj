using HabitTracker.Worker.Contracts;
using HabitTracker.Worker.Models;
using HabitTracker.Worker.Scheduling;
using MongoDB.Driver;

namespace HabitTracker.Worker.Data;

public sealed class ScheduleProjector(ScheduleCalculator calculator)
{
    public async Task<bool> ApplyHabitAsync(
        IClientSessionHandle session,
        IMongoCollection<HabitSchedule> collection,
        HabitScheduleSnapshot snapshot,
        Guid? eventId, Guid correlationId, string? traceParent,
        DateTimeOffset now, CancellationToken ct, string? traceState = null)
    {
        var calendar = await collection.Database.GetCollection<UserCalendarProjection>("userCalendars")
            .Find(session, x => x.Id == snapshot.UserId).FirstOrDefaultAsync(ct);
        if (calendar is not null && calendar.Revision > snapshot.CalendarRevision)
            snapshot = snapshot with { TimeZoneId = calendar.TimeZoneId, CalendarRevision = calendar.Revision };
        var existing = await collection.Find(session, Builders<HabitSchedule>.Filter.Eq(x => x.Id, snapshot.HabitId))
            .FirstOrDefaultAsync(ct);
        if (existing is not null && snapshot.Revision <= existing.Revision)
            return false;
        if (existing is not null && existing.CalendarRevision > snapshot.CalendarRevision)
            snapshot = snapshot with { TimeZoneId = existing.TimeZoneId, CalendarRevision = existing.CalendarRevision };

        var model = ToModel(snapshot, eventId, correlationId, traceParent, traceState);
        if (existing is not null && SameCalendar(existing, model))
            model = WithDue(model, existing.NextDueAtUtc, existing.NextLocalDate);
        else
        {
            var due = calculator.NextHabitDue(model, now, afterLocalDate: null);
            if (snapshot.CalendarRevision > (existing?.CalendarRevision ?? 0) && due is not null && due.DueAtUtc <= now.UtcDateTime)
                due = calculator.NextHabitDue(model, now, due.LocalDate);
            model = WithDue(model, due?.DueAtUtc, due?.LocalDate);
        }

        await collection.ReplaceOneAsync(session,
            Builders<HabitSchedule>.Filter.Eq(x => x.Id, model.Id),
            model, new ReplaceOptions { IsUpsert = true }, ct);
        return true;
    }

    public async Task<bool> ApplySummaryAsync(
        IClientSessionHandle session,
        IMongoCollection<SummarySchedule> collection,
        SummaryScheduleSnapshot snapshot,
        Guid? eventId, Guid correlationId, string? traceParent,
        DateTimeOffset now, CancellationToken ct, string? traceState = null)
    {
        var calendar = await collection.Database.GetCollection<UserCalendarProjection>("userCalendars")
            .Find(session, x => x.Id == snapshot.UserId).FirstOrDefaultAsync(ct);
        if (calendar is not null && calendar.Revision > snapshot.CalendarRevision)
            snapshot = snapshot with { TimeZoneId = calendar.TimeZoneId, CalendarRevision = calendar.Revision };
        var existing = await collection.Find(session, Builders<SummarySchedule>.Filter.Eq(x => x.Id, snapshot.UserId))
            .FirstOrDefaultAsync(ct);
        if (existing is not null && snapshot.Revision <= existing.Revision)
            return false;
        if (existing is not null && existing.CalendarRevision > snapshot.CalendarRevision)
            snapshot = snapshot with { TimeZoneId = existing.TimeZoneId, CalendarRevision = existing.CalendarRevision };

        var model = new SummarySchedule
        {
            Id = snapshot.UserId,
            Revision = snapshot.Revision,
            CalendarRevision = snapshot.CalendarRevision,
            Enabled = snapshot.Enabled,
            LocalTime = snapshot.LocalTime,
            TimeZoneId = snapshot.TimeZoneId,
            LastEventId = eventId,
            LastCorrelationId = correlationId,
            LastTraceParent = traceParent,
            LastTraceState = traceState
        };
        var due = calculator.NextSummaryDue(model, now, afterLocalDate: null);
        if (snapshot.CalendarRevision > (existing?.CalendarRevision ?? 0) && due is not null && due.DueAtUtc <= now.UtcDateTime)
            due = calculator.NextSummaryDue(model, now, due.LocalDate);
        if (due is not null)
            model = WithDue(model, due.DueAtUtc, due.LocalDate);

        await collection.ReplaceOneAsync(session,
            Builders<SummarySchedule>.Filter.Eq(x => x.Id, model.Id),
            model, new ReplaceOptions { IsUpsert = true }, ct);
        return true;
    }

    private static bool SameCalendar(HabitSchedule a, HabitSchedule b) =>
        a.Status == b.Status && a.StartDate == b.StartDate && a.TimeZoneId == b.TimeZoneId &&
        a.ReminderEnabled == b.ReminderEnabled && a.ReminderLocalTime == b.ReminderLocalTime &&
        a.ReminderFirstEligibleDate == b.ReminderFirstEligibleDate &&
        a.ReminderSettingsChangedAtUtc == b.ReminderSettingsChangedAtUtc &&
        a.ReminderCalendarVersion == b.ReminderCalendarVersion &&
        a.Pauses.SequenceEqual(b.Pauses) &&
        a.ScheduleVersions.Count == b.ScheduleVersions.Count &&
        a.ScheduleVersions.Zip(b.ScheduleVersions).All(pair =>
            pair.First.EffectiveFrom == pair.Second.EffectiveFrom &&
            pair.First.DaysOfWeek.SequenceEqual(pair.Second.DaysOfWeek));

    private static HabitSchedule ToModel(HabitScheduleSnapshot s, Guid? eventId, Guid correlationId, string? traceParent, string? traceState) => new()
    {
        Id = s.HabitId,
        UserId = s.UserId,
        Revision = s.Revision,
        CalendarRevision = s.CalendarRevision,
        Pauses = s.Pauses ?? [],
        Status = s.Status,
        StartDate = s.StartDate,
        ScheduleVersions = s.ScheduleVersions
            .Select(v => new ScheduleVersion { EffectiveFrom = v.EffectiveFrom, DaysOfWeek = v.DaysOfWeek })
            .ToArray(),
        TimeZoneId = s.TimeZoneId,
        ReminderEnabled = s.ReminderEnabled,
        ReminderLocalTime = s.ReminderLocalTime,
        ReminderFirstEligibleDate = s.ReminderFirstEligibleDate,
        ReminderSettingsChangedAtUtc = s.ReminderSettingsChangedAtUtc,
        ReminderCalendarVersion = s.CalendarRevision > 0 ? 1 : 0,
        LastEventId = eventId,
        LastCorrelationId = correlationId,
        LastTraceParent = traceParent,
        LastTraceState = traceState
    };

    private static HabitSchedule WithDue(HabitSchedule h, DateTime? dueAtUtc, string? localDate) => new()
    {
        Id = h.Id,
        UserId = h.UserId,
        Revision = h.Revision,
        CalendarRevision = h.CalendarRevision,
        Pauses = h.Pauses,
        Status = h.Status,
        StartDate = h.StartDate,
        ScheduleVersions = h.ScheduleVersions,
        TimeZoneId = h.TimeZoneId,
        ReminderEnabled = h.ReminderEnabled,
        ReminderLocalTime = h.ReminderLocalTime,
        ReminderFirstEligibleDate = h.ReminderFirstEligibleDate,
        ReminderSettingsChangedAtUtc = h.ReminderSettingsChangedAtUtc,
        ReminderCalendarVersion = h.ReminderCalendarVersion,
        NextDueAtUtc = dueAtUtc,
        NextLocalDate = localDate,
        LastEventId = h.LastEventId,
        LastCorrelationId = h.LastCorrelationId,
        LastTraceParent = h.LastTraceParent,
        LastTraceState = h.LastTraceState
    };

    private static SummarySchedule WithDue(SummarySchedule s, DateTime dueAtUtc, string localDate) => new()
    {
        Id = s.Id,
        Revision = s.Revision,
        CalendarRevision = s.CalendarRevision,
        Enabled = s.Enabled,
        LocalTime = s.LocalTime,
        TimeZoneId = s.TimeZoneId,
        NextDueAtUtc = dueAtUtc,
        NextLocalDate = localDate,
        LastEventId = s.LastEventId,
        LastCorrelationId = s.LastCorrelationId,
        LastTraceParent = s.LastTraceParent,
        LastTraceState = s.LastTraceState
    };
}
