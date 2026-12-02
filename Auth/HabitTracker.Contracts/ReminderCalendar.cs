using System.Globalization;

namespace HabitTracker.Contracts;

public static class ReminderCalendar
{
    // The setting's UTC origin survives date-line changes; a date recorded in an old zone does not.
    public static string? FirstEligibleDate(DateTime? settingsChangedAtUtc, string localTime, string zone,
        string? legacyFirstEligibleDate, long calendarRevision)
    {
        if (settingsChangedAtUtc is not { } changed)
            return calendarRevision == 0 ? legacyFirstEligibleDate : null;
        var instant = new DateTimeOffset(changed);
        var date = NotificationCalendar.LocalDate(instant, zone);
        if (NotificationCalendar.DueAtUtc(date, TimeOnly.ParseExact(localTime, "HH:mm", CultureInfo.InvariantCulture), zone) < instant)
            date = date.AddDays(1);
        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
