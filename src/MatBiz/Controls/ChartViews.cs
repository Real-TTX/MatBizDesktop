using MatBiz.Contracts.Home;
using MatBiz.Contracts.Reports;
using MatBiz.Core.Business;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>The charts of the server as <see cref="MatChart"/> draws them: its values, its texts, nothing computed.</summary>
internal static class ChartViews
{
    /// <summary>The chart of a tile or of a stored view. Lists a newer or older server leaves out are empty ones.</summary>
    public static MatChartData DataOf(ChartTile chart, string? category = null, string? total = null) => new(chart.Type switch
    {
        ChartType.Line => MatChartKind.Line,
        ChartType.Ring => MatChartKind.Ring,
        _ => MatChartKind.Bar,
    }, chart.Labels ?? [], [.. (chart.Series ?? []).Select(series => new MatChartSeries(series.Name, series.Values ?? [], series.Texts ?? [], series.IsComparison))])
    {
        Partial = chart.Partial, Category = category, Total = total,
    };

    /// <summary>A figure over time beside the year before.</summary>
    public static MatChartData DataOf(SeriesDto series)
    {
        var points = series.Points ?? [];
        var values = ReportService.ValuesOf(series);
        var running = points.ToList().FindIndex(point => point.Runs);
        // the texts say "–" where the server has no value; the drawing leaves a place for it
        return new MatChartData(MatChartKind.Bar, [.. points.Select(point => point.Label)],
        [
            new MatChartSeries(series.Name, values, [.. points.Take(values.Count).Select(point => Text(point.Value, series.Currency))]),
            new MatChartSeries(series.LastYearName, [.. points.Select(point => point.LastYear ?? 0)], [.. points.Select(point => Text(point.LastYear, series.Currency))], IsComparison: true),
        ])
        {
            Partial = running < 0 ? null : running, Category = T("Zeitraum", "Period"),
        };
    }

    /// <summary>An amount in its currency, or a number of documents; a dash for none.</summary>
    public static string Text(decimal? value, string currency, bool isCount = false) => value is not { } known ? "–" : isCount ? Formats.Quantity(known) : Formats.Money(known, currency);

    /// <summary>A share as the server gives it (0.124) in per cent: "12,4 %"; a dash for none.</summary>
    public static string Share(decimal? share) => share is { } known ? Formats.Percent(known) : "–";

    /// <summary>A change: "+12,4 %".</summary>
    public static string Change(decimal? change) => (change > 0 ? "+" : "") + Share(change);
}
