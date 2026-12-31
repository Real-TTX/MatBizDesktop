using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Reports;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Reports;

namespace MatBiz.Core.Business;

/// <summary>The reports of the server (<c>GET reports/…</c>). Every figure, sum, share and change is the server's: nothing is computed here, and nothing is kept, so without the server there are none.</summary>
public static class ReportService
{
    /// <summary>The entry of the menu.</summary>
    public const string MenuKey = "reports.Module.Name";

    /// <summary>The periods a person switches between.</summary>
    public static IReadOnlyList<PeriodKind> Kinds { get; } = [PeriodKind.Week, PeriodKind.Month, PeriodKind.Quarter, PeriodKind.Year];

    /// <summary>The figures of the period that holds <paramref name="day"/> (null: today), the revenue over time, the best customers and items and the stored views.</summary>
    public static async Task<ServerAnswer<ReportOverview>> OverviewAsync(PeriodKind kind, DateOnly? day = null, CancellationToken ct = default)
    {
        var period = $"period={ReportPeriods.NameOf(kind)}" + (day is { } at ? $"&day={at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" : "");
        var summary = await ShellService.AskAsync($"reports/summary?{period}", ReportJson.Default.SummaryDto, ct, tellsRefusal: true).ConfigureAwait(false);
        if (summary.Value is not { } figures)
        {
            return new ServerAnswer<ReportOverview>(summary.State) { Reason = summary.Reason };
        }

        var views = ShellService.AskAsync("reports/views", ReportJson.Default.ListViewDto, ct);
        if (!(figures.Figures ?? []).Any(figure => figure.Measure == ReportMeasures.Revenue))
        {
            var stored = await views.ConfigureAwait(false);
            return stored.State == AnswerState.Outdated
                ? new ServerAnswer<ReportOverview>(AnswerState.Outdated)
                : new ServerAnswer<ReportOverview>(AnswerState.Here, new ReportOverview(figures, null, null, null, stored.Value) { IsIncomplete = stored.State == AnswerState.NotReached });
        }

        var series = ShellService.AskAsync($"reports/series?measure={ReportMeasures.Revenue}&{period}", ReportJson.Default.SeriesDto, ct);
        var contacts = Session.Can(ContactService.ReadRight) // without it the server refuses them, and nothing is missing
            ? ShellService.AskAsync($"reports/top/contacts?{period}", ReportJson.Default.ListRankingRowDto, ct)
            : Task.FromResult(new ServerAnswer<List<RankingRowDto>>(AnswerState.Missing));
        var items = ShellService.AskAsync($"reports/top/items?{period}", ReportJson.Default.ListRankingRowDto, ct);
        await Task.WhenAll(views, series, contacts, items).ConfigureAwait(false);
        AnswerState[] states = [views.Result.State, series.Result.State, contacts.Result.State, items.Result.State];
        return states.Contains(AnswerState.Outdated)
            ? new ServerAnswer<ReportOverview>(AnswerState.Outdated)
            : new ServerAnswer<ReportOverview>(AnswerState.Here, new ReportOverview(figures, series.Result.Value, contacts.Result.Value, items.Result.Value, views.Result.Value) { IsIncomplete = states.Contains(AnswerState.NotReached) });
    }

    /// <summary>What a stored view shows now.</summary>
    public static Task<ServerAnswer<ReportResultDto>> ResultAsync(Guid view, CancellationToken ct = default) =>
        ShellService.AskAsync($"reports/views/{view:D}/result", ReportJson.Default.ReportResultDto, ct, tellsRefusal: true);

    /// <summary>The server said the same once more: what is shown can stay.</summary>
    public static bool IsSame(ReportOverview? one, ReportOverview? other) => IsSame(one, other, ReportJson.Default.ReportOverview);

    /// <inheritdoc cref="IsSame(ReportOverview?, ReportOverview?)"/>
    public static bool IsSame(ReportResultDto? one, ReportResultDto? other) => IsSame(one, other, ReportJson.Default.ReportResultDto);

    private static bool IsSame<T>(T? one, T? other, JsonTypeInfo<T> json)
        where T : class => one is not null && other is not null && JsonSerializer.Serialize(one, json) == JsonSerializer.Serialize(other, json);

    /// <summary>The points of a series that have a value or lie before one: those that lie ahead have no place in a chart.</summary>
    public static IReadOnlyList<decimal> ValuesOf(SeriesDto series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var last = (series.Points ?? []).ToList().FindLastIndex(point => point.Value is not null);
        return [.. (series.Points ?? []).Take(last + 1).Select(point => point.Value ?? 0)];
    }
}
