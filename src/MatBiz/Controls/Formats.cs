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

    /// <summary>"gerade eben", "vor 12 Sekunden", "vor 1 Minute"; from an hour on the time: "heute, 08:02". A clock that was set back makes it "gerade eben", never the future.</summary>
    public static string Ago(DateTimeOffset value)
    {
        var time = AppClock.UtcNow - value;
        return time switch
        {
            { TotalSeconds: < 2 } => T("gerade eben", "just now"),
            { TotalMinutes: < 1 } => F("vor {0} Sekunden", "{0} seconds ago", (int)time.TotalSeconds),
            { TotalMinutes: < 2 } => T("vor 1 Minute", "1 minute ago"),
            { TotalHours: < 1 } => F("vor {0} Minuten", "{0} minutes ago", (int)time.TotalMinutes),
            _ => When(value) is var when && char.IsUpper(when[0]) && DateOnly.FromDateTime(value.ToLocalTime().Date).DayNumber >= AppClock.Today.DayNumber - 1 ? char.ToLower(when[0], Shown) + when[1..] : when,
        };
    }

    /// <summary>An amount with the sign of its currency: "1.249,00 €", "CHF 1'249.00"; a price with more places keeps them ("0,0815 €"). The minus is a real one.</summary>
    public static string Money(decimal amount, string? currency = "EUR")
    {
        var format = (NumberFormatInfo)Shown.NumberFormat.Clone();
        format.CurrencySymbol = currency?.ToUpperInvariant() switch
        {
            "EUR" or null or "" => "€",
            "USD" => "$",
            "GBP" => "£",
            var other => other,
        };
        format.CurrencyDecimalDigits = PlacesOf(amount, atLeast: 2);
        return amount.ToString("C", format).Replace('-', '−');
    }

    /// <summary>A share of the server (0.124) in per cent with one place: "12,4 %". The minus is a real one.</summary>
    public static string Percent(decimal share) => (share * 100).ToString("0.0", Shown).Replace('-', '−') + "\u00a0%";

    /// <summary>A number as a person writes it into a field: "14,50" with <paramref name="places"/> 2, "2,5" without; empty for none.</summary>
    public static string Number(decimal? value, int places = 0) => value is { } number ? number.ToString("F" + PlacesOf(number, places), Shown) : "";

    /// <summary>A quantity: "10", "2,5", "1.200".</summary>
    public static string Quantity(decimal value) => value.ToString("N" + PlacesOf(value, 0), Shown).Replace('-', '−');

    /// <summary>"24.12.2026".</summary>
    public static string Date(DateOnly? value) => value?.ToString("d", Shown) ?? "";

    /// <summary>
    /// What a person typed as a number, in either way of writing it: "1.234,50", "1234.5", "14,50". A sign that can only part thousands in the language of the program does ("1.200" in German); behind a
    /// leading 0 it parts none ("0.125").
    /// Null: it is none.
    /// </summary>
    public static decimal? ReadNumber(string? text)
    {
        var typed = new string([.. (text ?? "").Where(letter => !char.IsWhiteSpace(letter) && letter is not ('\'' or '’'))]).Replace('−', '-');
        var (comma, dot) = (typed.LastIndexOf(','), typed.LastIndexOf('.'));
        var isGerman = Shown.NumberFormat.NumberDecimalSeparator == ",";
        var last = Math.Max(comma, dot);
        var isDecimal = last >= 0 && ((comma >= 0 && dot >= 0) || !IsGrouped(typed, last, isGerman ? '.' : ','));
        if (isDecimal && typed.Count(letter => letter == typed[last]) > 1)
        {
            return null; // "1.5.3"
        }

        var number = isDecimal ? $"{Digits(typed[..last])}.{typed[(last + 1)..]}" : Digits(typed);
        return typed.Length > 0 && decimal.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

        static string Digits(string part) => part.Replace(".", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal);
        static bool IsGrouped(string typed, int last, char group) => typed[last] == group && typed.TrimStart('-').Split(group) is [{ Length: >= 1 and <= 3 } first, .. var rest] && first[0] != '0' && rest.All(part => part.Length == 3);
    }

    /// <summary>"640 KB", "2,4 MB".</summary>
    public static string Size(long bytes) => bytes < 1024 * 1024
        ? $"{Math.Ceiling(bytes / 1024.0).ToString("N0", Shown)} KB"
        : $"{(bytes / 1024.0 / 1024.0).ToString("N1", Shown)} MB";

    /// <summary><see cref="When(DateTimeOffset)"/> or "–".</summary>
    public static string When(DateTimeOffset? value) => value is { } moment ? When(moment) : "–";

    /// <summary>The places a number has, at least so many and at most six.</summary>
    private static int PlacesOf(decimal value, int atLeast)
    {
        var places = atLeast;
        while (places < 6 && decimal.Round(value, places) != value)
        {
            places++;
        }

        return places;
    }

    /// <summary>"16.11." in German, "Nov 16" in English.</summary>
    private static string DayAndMonth(DateTimeOffset local) => local.ToString(IsGerman ? "dd.MM." : "MMM d", Shown);
}
