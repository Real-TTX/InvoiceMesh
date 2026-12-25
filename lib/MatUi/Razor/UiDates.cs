// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using System.Globalization;

namespace MatUi.Razor;

/// <summary>
/// Dates as the pages show them, in the language of the texts (<see cref="UiTexts"/>: German "3. Nov. 2026", English "Nov 3, 2026"), in <see cref="Zone"/> (the
/// time zone of the server unless the app sets another at its start; the data keeps UTC).
/// </summary>
public static class UiDates
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The zone the dates are shown in (default: the server's, <c>TZ</c>); an app may set it once at its start.</summary>
    public static TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    public static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public static DateOnly Today => DateOnly.FromDateTime(Local(DateTime.UtcNow));

    /// <summary>"Heute", "Gestern", the weekday within a week, else "3. Nov. 2026": the heading of a group of a list by day.</summary>
    public static string DayHeading(DateTime utc)
    {
        var day = DateOnly.FromDateTime(Local(utc));
        var today = Today;
        var days = today.DayNumber - day.DayNumber;
        return days switch
        {
            0 => UiTexts.Get("Dates.Today"),
            1 => UiTexts.Get("Dates.Yesterday"),
            > 1 and < 7 => UiTexts.Get("Dates.Weekdays").Split('|')[(int)day.DayOfWeek],
            _ => DayText(day, today),
        };
    }

    /// <summary>A time in a list: "14:28" today, "Gestern, 17:56", else "3. Nov., 09:14".</summary>
    public static string Short(DateTime utc)
    {
        var local = Local(utc);
        var day = DateOnly.FromDateTime(local);
        var today = Today;
        var time = local.ToString("HH:mm", Invariant);
        return (today.DayNumber - day.DayNumber) switch
        {
            0 => time,
            1 => UiTexts.Format("Dates.YesterdayAt", time),
            _ => UiTexts.Format("Dates.At", DayText(day, today), time),
        };
    }

    /// <summary>"3. Nov." / "Nov 3", with the year when it is not this year's.</summary>
    private static string DayText(DateOnly day, DateOnly today)
    {
        var month = UiTexts.Get("Dates.Months").Split('|')[day.Month - 1];
        return day.Year == today.Year
            ? UiTexts.Format("Dates.Day", day.Day, month)
            : UiTexts.Format("Dates.DayYear", day.Day, month, day.Year.ToString(Invariant));
    }

    /// <summary>A full stamp: "14.11.2026, 13:47" / "2026-11-14, 13:47".</summary>
    public static string Stamp(DateTime? utc) => utc is null ? "–" : Local(utc.Value).ToString(UiTexts.Get("Dates.Stamp"), Invariant);

    /// <summary>"vor 3 Minuten" / "3 minutes ago", hours, days.</summary>
    public static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        if (span < TimeSpan.FromMinutes(1))
        {
            return UiTexts.Get("Dates.JustNow");
        }

        if (span < TimeSpan.FromHours(1))
        {
            var minutes = (int)span.TotalMinutes;
            return minutes == 1 ? UiTexts.Get("Dates.MinuteAgo") : UiTexts.Format("Dates.MinutesAgo", minutes);
        }

        if (span < TimeSpan.FromDays(1))
        {
            var hours = (int)span.TotalHours;
            return hours == 1 ? UiTexts.Get("Dates.HourAgo") : UiTexts.Format("Dates.HoursAgo", hours);
        }

        var total = (int)span.TotalDays;
        return total == 1 ? UiTexts.Get("Dates.DayAgo") : UiTexts.Format("Dates.DaysAgo", total);
    }

    /// <summary>The ISO day of a date in the local zone (the key of a group in a list).</summary>
    public static string DayKey(DateTime utc) => DateOnly.FromDateTime(Local(utc)).ToString("yyyy-MM-dd", Invariant);
}
