using System.Globalization;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Controls;

/// <summary>
/// Times the way a person says them, in the language of the program: "Heute, 10:24", "Gestern, 20:00". Times are local and measured against
/// <see cref="AppClock"/> (pinned in the snapshots).
/// </summary>
public static class Formats
{
    private static CultureInfo Shown => CultureInfo.CurrentCulture;

    /// <summary>"Heute, 10:24", "Gestern, 20:00", "Morgen, 20:00", "Mo., 16.11., 20:00" (this week), "12.11.2025, 09:14".</summary>
    public static string When(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        var today = AppClock.Today;
        var time = local.ToString("t", Shown);
        var days = DateOnly.FromDateTime(local.Date).DayNumber - today.DayNumber;
        return days switch
        {
            0 => F("Heute, {0}", "Today, {0}", time),
            -1 => F("Gestern, {0}", "Yesterday, {0}", time),
            1 => F("Morgen, {0}", "Tomorrow, {0}", time),
            > 1 and < 7 => F("{0}., {1}, {2}", "{0}, {1}, {2}", Shown.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek).TrimEnd('.'), DayAndMonth(local), time),
            _ => local.Year == today.Year ? $"{DayAndMonth(local)}, {time}" : $"{local.ToString("d", Shown)}, {time}",
        };
    }

    /// <summary><see cref="When(DateTimeOffset)"/> or "–".</summary>
    public static string When(DateTimeOffset? value) => value is { } moment ? When(moment) : "–";

    /// <summary>"16.11." in German, "Nov 16" in English.</summary>
    private static string DayAndMonth(DateTimeOffset local) => local.ToString(IsGerman ? "dd.MM." : "MMM d", Shown);
}
