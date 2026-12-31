using System.Globalization;
using System.Text.Json;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Reports;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain.Reports;

namespace MatBiz.Core.Business;

/// <summary>What a server answers about the reports of the sample company: the revenue is the one of "Heute", month by month, beside the year before.</summary>
internal static class SampleReports
{
    /// <summary>The view with every column.</summary>
    public static readonly Guid Customers = new("0198c1a0-0000-7000-8000-000000000801");

    public static readonly Guid Kinds = new("0198c1a0-0000-7000-8000-000000000802");

    public static readonly Guid Months = new("0198c1a0-0000-7000-8000-000000000803");

    internal static readonly decimal[] ThisYear = [26218.49m, 23865.55m, 30168.07m, 32016.81m, 30840.34m, 34621.85m, 33445.38m, 28235.29m, 36050.42m, 37058.82m, 36571.43m, 41109.24m];
    private static readonly decimal[] LastYear = [21848.70m, 24117.65m, 25630.25m, 27815.13m, 29411.76m, 28991.60m, 31932.77m, 26470.59m, 30588.24m, 33277.31m, 34873.95m, 36554.62m];

    private const string Currency = "EUR";

    /// <summary>The answer as JSON; null: there is no such thing.</summary>
    public static string? Answer(string path, Func<string, string?> valueOf)
    {
        var kind = ReportPeriods.ParseKind(valueOf("period")) ?? PeriodKind.Month;
        var day = DateOnly.TryParseExact(valueOf("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var asked) ? asked : AppClock.Today;
        return path.Split('/') switch
        {
            ["reports", "summary"] => JsonSerializer.Serialize(Summary(kind, day), ReportJson.Default.SummaryDto),
            ["reports", "series"] => JsonSerializer.Serialize(Series(kind, day), ReportJson.Default.SeriesDto),
            ["reports", "top", "contacts"] => JsonSerializer.Serialize(TopContacts(kind, day), ReportJson.Default.ListRankingRowDto),
            ["reports", "top", "items"] => JsonSerializer.Serialize(TopItems(kind, day), ReportJson.Default.ListRankingRowDto),
            ["reports", "views"] => JsonSerializer.Serialize([.. Views()], ReportJson.Default.ListViewDto),
            ["reports", "views", var id, "result"] when Guid.TryParse(id, out var view) && Result(view) is { } result => JsonSerializer.Serialize(result, ReportJson.Default.ReportResultDto),
            _ => null,
        };
    }

    private static CultureInfo Culture => CultureInfo.GetCultureInfo(CoreLanguage.IsGerman ? "de-DE" : "en-GB");

    private static string Money(decimal amount)
    {
        var format = (NumberFormatInfo)Culture.NumberFormat.Clone();
        format.CurrencySymbol = "€";
        return amount.ToString("C2", format).Replace('-', '−');
    }

    private static ReportPeriodDto PeriodOf(PeriodKind kind, DateOnly day)
    {
        var (from, to) = kind switch
        {
            PeriodKind.Week => (day.AddDays(-(((int)day.DayOfWeek + 6) % 7)), day.AddDays(6 - (((int)day.DayOfWeek + 6) % 7))),
            PeriodKind.Quarter => (new DateOnly(day.Year, (((day.Month - 1) / 3) * 3) + 1, 1), new DateOnly(day.Year, (((day.Month - 1) / 3) * 3) + 1, 1).AddMonths(3).AddDays(-1)),
            PeriodKind.Year => (new DateOnly(day.Year, 1, 1), new DateOnly(day.Year, 12, 31)),
            _ => (new DateOnly(day.Year, day.Month, 1), new DateOnly(day.Year, day.Month, 1).AddMonths(1).AddDays(-1)),
        };
        var name = kind switch
        {
            PeriodKind.Week => $"{T("KW", "Week")} {ISOWeek.GetWeekOfYear(day.ToDateTime(TimeOnly.MinValue))}",
            PeriodKind.Quarter => T($"{((day.Month - 1) / 3) + 1}. Quartal {day.Year}", $"Q{((day.Month - 1) / 3) + 1} {day.Year}"),
            PeriodKind.Year => day.Year.ToString(CultureInfo.InvariantCulture),
            _ => day.ToString("MMMM yyyy", Culture),
        };
        return new ReportPeriodDto(kind, from, to, name, AppClock.Today >= from && AppClock.Today < to);
    }

    private static decimal RevenueOf(PeriodKind kind, ReportPeriodDto period, decimal[] year) => kind switch
    {
        PeriodKind.Week => year == ThisYear ? 9120.50m : 8110.40m,
        PeriodKind.Quarter => year.Skip(period.From.Month - 1).Take(3).Sum(),
        PeriodKind.Year => year.Sum(),
        _ => year[period.From.Month - 1],
    };

    private static SummaryDto Summary(PeriodKind kind, DateOnly day)
    {
        var period = PeriodOf(kind, day);
        var (now, before) = (RevenueOf(kind, period, ThisYear), RevenueOf(kind, period, LastYear));
        var length = period.To.DayNumber - period.From.DayNumber + 1;
        FigureDto Figure(string measure, string title, decimal value, decimal previous, decimal lastYear, decimal toPrevious, decimal toLastYear) =>
            new(measure, title, value, previous, lastYear) { PreviousChange = toPrevious, LastYearChange = toLastYear };
        return new SummaryDto
        {
            Period = period, Currency = Currency, CancelledInvoices = 1,
            PreviousFrom = period.From.AddDays(-length), PreviousTo = period.From.AddDays(-1), LastYearFrom = period.From.AddYears(-1), LastYearTo = period.To.AddYears(-1),
            Figures =
            [
                Figure(ReportMeasures.Revenue, T("Umsatz netto", "Net revenue"), now, 36571.43m, before, 0.124m, 0.125m),
                Figure(ReportMeasures.Orders, T("Auftragseingang", "Order intake"), 38400m, 41250m, 35100m, -0.069m, 0.094m),
                Figure(ReportMeasures.Payments, T("Zahlungseingang", "Payments received"), 33980.75m, 31200m, 34600m, 0.089m, -0.018m),
                Figure(ReportMeasures.Expense, T("Ausgaben", "Expenses"), 18240.10m, 17610m, 16200m, 0.036m, 0.126m),
                new FigureDto(ReportMeasures.Invoices, T("Rechnungen", "Invoices"), 23, 21, 20) { IsCount = true },
                new FigureDto(ReportMeasures.Average, T("Rechnung im Schnitt", "Average invoice"), 1787.36m, 1741.50m, 1827.73m),
            ],
        };
    }

    private static SeriesDto Series(PeriodKind kind, DateOnly day)
    {
        var period = PeriodOf(kind, day);
        List<SeriesPointDto> points = [];
        if (kind == PeriodKind.Quarter)
        {
            // weeks, as the server gives them: the first and the last one end with the quarter
            for (var from = period.From; from <= period.To;)
            {
                var sunday = from.AddDays((7 - (int)from.DayOfWeek) % 7);
                var to = sunday < period.To ? sunday : period.To;
                var part = (to.DayNumber - from.DayNumber + 1) / 7m;
                points.Add(new SeriesPointDto(from, to, $"{T("KW", "W")} {ISOWeek.GetWeekOfYear(from.ToDateTime(TimeOnly.MinValue))}", from > AppClock.Today ? null : Math.Round(ThisYear[from.Month - 1] / 4.35m * part, 2),
                    Math.Round(LastYear[from.Month - 1] / 4.35m * part, 2), AppClock.Today >= from && AppClock.Today < to));
                from = to.AddDays(1);
            }
        }
        else if (kind == PeriodKind.Year)
        {
            for (var month = period.From; month < period.To; month = month.AddMonths(1))
            {
                var end = month.AddMonths(1).AddDays(-1);
                points.Add(new SeriesPointDto(month, end, month.ToString("MMM", Culture).TrimEnd('.'), month > AppClock.Today ? null : ThisYear[month.Month - 1], LastYear[month.Month - 1], AppClock.Today >= month && AppClock.Today < end));
            }
        }
        else
        {
            var length = period.To.DayNumber - period.From.DayNumber + 1;
            for (var at = 0; at < length; at++)
            {
                var date = period.From.AddDays(at);
                var isFree = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
                points.Add(new SeriesPointDto(date, date, date.ToString(kind == PeriodKind.Week ? "ddd d." : "%d", Culture), date > AppClock.Today ? null : isFree ? 0 : 900 + (at * 7 % 11 * 210.5m),
                    date.AddYears(-1).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 0 : 800 + (at * 5 % 13 * 165.25m), date == AppClock.Today));
            }
        }

        var year = period.From.Year;
        return new SeriesDto(ReportMeasures.Revenue, T("Umsatz netto", "Net revenue"), kind switch { PeriodKind.Quarter => PeriodGrain.Week, PeriodKind.Year => PeriodGrain.Month, _ => PeriodGrain.Day }, period, Currency,
            year.ToString(CultureInfo.InvariantCulture), (year - 1).ToString(CultureInfo.InvariantCulture), points);
    }

    private static List<RankingRowDto> TopContacts(PeriodKind kind, DateOnly day)
    {
        decimal[] shares = [0.282m, 0.194m, 0.141m, 0.087m, 0.052m];
        var revenue = RevenueOf(kind, PeriodOf(kind, day), ThisYear);
        return [.. SampleCompany.Contacts().Take(shares.Length).Select((contact, at) => new RankingRowDto(contact.Id, contact.Name, null, Math.Round(revenue * shares[at], 2), shares[at], null))];
    }

    private static List<RankingRowDto> TopItems(PeriodKind kind, DateOnly day)
    {
        decimal[] shares = [0.318m, 0.162m, 0.118m, 0.071m, 0.034m];
        var revenue = RevenueOf(kind, PeriodOf(kind, day), ThisYear);
        return [.. SampleCompany.Items().Take(shares.Length).Select((item, at) => new RankingRowDto(item.Id, item.Name, item.Number, Math.Round(revenue * shares[at], 2), shares[at], 12 - at))];
    }

    private static IEnumerable<ViewDto> Views()
    {
        ViewDto View(Guid id, string name, string summary, int position, string groupBy, string display) =>
            new(id, name, position == 1, true, true, position, new ViewDefinition { GroupBy = groupBy, Display = display }, 1) { Summary = summary };
        yield return View(Customers, T("Kunden im Vergleich", "Customers compared"), T("Umsatz nach Kunde · Dieses Jahr", "Revenue by customer · This year"), 1, ReportGroups.Contact, ReportDisplays.Bar);
        yield return View(Kinds, T("Womit wir verdienen", "What we earn with"), T("Umsatz nach Artikel · Dieses Jahr", "Revenue by item · This year"), 2, ReportGroups.Item, ReportDisplays.Ring);
        yield return View(Months, T("Umsatz im Verlauf", "Revenue over time"), T("Umsatz nach Monat · Dieses Jahr", "Revenue by month · This year"), 3, ReportGroups.Month, ReportDisplays.Line);
    }

    private static ReportResultDto? Result(Guid view)
    {
        var period = PeriodOf(PeriodKind.Year, AppClock.Today);
        (string Name, decimal Value, decimal? Compared)[] rows;
        ChartType type;
        if (view == Customers)
        {
            (type, rows) = (ChartType.Bar, [.. SampleCompany.Contacts().Take(5).Select((contact, at) => (contact.Name, new[] { 109980.20m, 75660.35m, 54990.10m, 33930.45m, -1190m }[at], (decimal?)new[] { 91200m, 81340.50m, 40110m, 0, 2380 }[at]))]);
        }
        else if (view == Kinds)
        {
            (type, rows) = (ChartType.Ring, [(T("Lautsprecher", "Speakers"), 160540.20m, null), (T("Plattenspieler", "Turntables"), 121660.35m, null), (T("Montage", "Installation"), 74990.10m, null), (T("Übrige", "Others"), 33011.04m, null)]);
        }
        else if (view == Months)
        {
            (type, rows) = (ChartType.Line, [.. ThisYear.Select((value, at) => (new DateOnly(2026, at + 1, 1).ToString("MMM", Culture).TrimEnd('.'), value, (decimal?)LastYear[at]))]);
        }
        else
        {
            return null;
        }

        var total = rows.Sum(row => row.Value);
        var compares = type != ChartType.Ring;
        ReportRowDto Row(string name, decimal value, decimal? compared) => new(name, value, compared, compared > 0 ? Math.Round((value - compared.Value) / compared.Value, 3) : null, compares ? null : Math.Round(value / total, 3));
        List<ChartSeries> series = [new(compares ? "2026" : T("Umsatz netto", "Net revenue"), [.. rows.Select(row => row.Value)], [.. rows.Select(row => Money(row.Value))])];
        if (compares)
        {
            series.Add(new ChartSeries("2025", [.. rows.Select(row => row.Compared ?? 0)], [.. rows.Select(row => Money(row.Compared ?? 0))], IsComparison: true));
        }

        return new ReportResultDto
        {
            Period = period, Compared = compares ? PeriodOf(PeriodKind.Year, AppClock.Today.AddYears(-1)) : null, Currency = Currency,
            Columns =
            [
                new ReportColumnDto("name", view == Customers ? T("Kunde", "Customer") : view == Kinds ? T("Artikel", "Item") : T("Monat", "Month"), false), new ReportColumnDto("value", T("Umsatz netto", "Net revenue"), true),
                .. compares ? new[] { new ReportColumnDto("compared", "2025", true), new ReportColumnDto("change", T("Änderung", "Change"), true) } : [new ReportColumnDto("share", T("Anteil", "Share"), true)],
            ],
            Rows = [.. rows.Select(row => Row(row.Name, row.Value, row.Compared))], Total = Row("", total, compares ? rows.Sum(row => row.Compared ?? 0) : null),
            Chart = new ChartTile(type, [.. rows.Select(row => row.Name)], series) { Partial = view == Months ? AppClock.Today.Month - 1 : null },
        };
    }
}
