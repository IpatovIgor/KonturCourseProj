using System.Globalization;

namespace HabitTracker.Contracts;

public static class ReminderCalendar
{
    // Момент изменения настройки в UTC остаётся однозначным при смене часового пояса, в отличие от локальной даты в старом поясе.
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
