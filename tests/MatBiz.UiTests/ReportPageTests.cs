using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MatBiz.Contracts.Home;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Reports;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>The charts (X-07): the one of "Heute", the page "Auswertungen" and a stored view. The numbers and their texts are the server's.</summary>
public sealed class ReportPageTests : RecordWorld
{
    [AvaloniaFact]
    public async Task A_chart_tile_is_drawn_and_its_table_has_the_texts_of_the_server()
    {
        var window = await OpenAsync();
        ChartSeries[] series = [new("2026", [1200.5m, -80, 40], ["1.200,50 €", "−80,00 €", "40,00 €"]), new("2025", [900, 20], ["900,00 €", "20,00 €"], IsComparison: true)];
        foreach (var type in new[] { ChartType.Bar, ChartType.Line, ChartType.Ring })
        {
            ChartSeries[] ring = [new("Umsatz", [1200.5m, 80, 40], ["1.200,50 €", "80,00 €", "40,00 €"])];
            Biz.HomeInstead = Home(new ChartTile(type, ["Okt", "Nov", "Dez"], type == ChartType.Ring ? ring : series) { Partial = type == ChartType.Ring ? null : 2 });
            window.Show(ContactPages.Key);
            await SettledAsync(window);
            window.ShowToday();
            await TestData.UntilAsync(() => ChartOf(window)?.Data?.Kind.ToString() == type.ToString());
            var chart = ChartOf(window)!;
            Assert.True(chart.CanDraw);
            Assert.Equal("1.200,50 €", chart.Rows[0].Texts[0]);
            WindowTests.Click(chart.TableButton);
            await SettledAsync(window);
            Assert.Equal(3, chart.Table!.ItemCount);
            Assert.Contains("1.200,50 €", chart.Table.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));
            WindowTests.Click(chart.TableButton);
        }

        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Today_draws_the_revenue_and_keeps_the_table_when_it_is_drawn_anew()
    {
        var window = await OpenAsync();
        await TestData.UntilAsync(() => ChartOf(window) is not null);
        var chart = ChartOf(window)!;
        Assert.Equal((12, "41.109,24 €", 11), (chart.Rows.Count, chart.Rows[11].Texts[0], chart.Data!.Partial));
        WindowTests.Click(chart.TableButton);
        WindowTests.Click(((TodayPage)window.CurrentPage!).DoneButtons[0]);
        await TestData.UntilAsync(() => ChartOf(window) is { } other && other != chart);
        Assert.True(ChartOf(window)!.IsTable);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Without_values_the_tile_says_so()
    {
        var window = await OpenAsync();
        Biz.HomeInstead = Home(new ChartTile(ChartType.Bar, [], []));
        window.Show(ContactPages.Key);
        window.ShowToday();
        await TestData.UntilAsync(() => ChartOf(window)?.Data?.Labels.Count == 0);
        await SettledAsync(window);
        Assert.Contains("Keine Werte", TextsOf(window));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_reports_show_the_figures_of_the_server_and_another_period()
    {
        var window = await OpenAsync();
        window.OpenHref("/reports"); // the link of the tile
        await SettledAsync(window);
        var page = Assert.IsType<ReportsPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Chart is not null && !page.IsLoading);
        Assert.StartsWith("Dezember 2026", page.Page.Subtitle, StringComparison.Ordinal);
        var texts = TextsOf(window);
        Assert.Contains("41.109,24 €", texts);
        Assert.Contains("+12,5\u00a0%", texts); // the share as the server gave it
        Assert.Contains("Ø 1.787,36 €", texts);
        Assert.Contains("Beste Kunden", texts);
        Assert.Equal(["2026", "2025"], page.Chart!.Data!.Series.Select(series => series.Name));

        WindowTests.Click(page.PreviousButton);
        await TestData.UntilAsync(() => page.Page.Subtitle == "November 2026");
        page.PeriodSwitch.SelectedIndex = 3;
        await TestData.UntilAsync(() => page.Page.Subtitle?.StartsWith("2026", StringComparison.Ordinal) == true && page.Chart!.Rows.Count == 12);
        Assert.Equal(3, Biz.CallsOf("GET reports/summary").Count);

        // the table of the chart stays when another period comes
        WindowTests.Click(page.Chart!.TableButton);
        page.PeriodSwitch.SelectedIndex = 2;
        await TestData.UntilAsync(() => page.Chart!.Rows.Count == 3);
        Assert.True(page.Chart!.IsTable);
        TestData.Keep(window, "reports-table");
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        await SettledAsync(window);
        TestData.Keep(window, "reports-small");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_stored_view_has_its_chart_and_every_column_with_the_sums()
    {
        var window = await OpenAsync();
        window.Show(ReportService.MenuKey);
        await TestData.UntilAsync(() => window.CurrentPage is ReportsPage { ViewButtons.Count: 3 });
        WindowTests.Click(((ReportsPage)window.CurrentPage!).ViewButtons[0]);
        await SettledAsync(window);
        var page = Assert.IsType<ReportViewPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Table is not null);
        await SettledAsync(window);
        Assert.Equal((6, true), (page.Table!.ItemCount, page.Chart!.CanDraw));
        var texts = TextsOf(page.Table);
        foreach (var text in new[] { "Kunde", "Änderung", "Summe", "−1.190,00 €", "–" })
        {
            Assert.Contains(text, texts);
        }

        window.GoBack();
        await TestData.UntilAsync(() => window.CurrentPage is ReportsPage { ViewButtons.Count: 3 });
        WindowTests.Click(((ReportsPage)window.CurrentPage!).ViewButtons[1]);
        page = Assert.IsType<ReportViewPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Chart is not null);
        Assert.Equal((MatChartKind.Ring, "390.201,69 €"), (page.Chart!.Data!.Kind, page.Chart.Data.Total));
        TestData.Keep(window, "report-ring");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Without_the_server_there_are_no_figures_and_with_another_company_none_of_the_first()
    {
        var window = await OpenAsync();
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        window.Show(ReportService.MenuKey);
        await SettledAsync(window);
        var page = Assert.IsType<ReportsPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Page.Body is MatEmptyState);
        Assert.Contains("Auswertungen brauchen den Server.", TextsOf(page));
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => page.Chart is not null);

        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.SettleAsync();
        Assert.IsType<TodayPage>(window.CurrentPage);
        Assert.Null(TopLevel.GetTopLevel(page));
        WindowTests.Close(window);
    }

    private static HomeDto Home(ChartTile chart) => SampleCompany.Home(SampleCompany.Id, HomePeriod.Month, null, []) with
    {
        Tiles = [new TileDto("x.chart", TileKind.Chart, "Verlauf") { Chart = chart }],
    };

    private static MatChart? ChartOf(MainWindow window) => window.CurrentPage is TodayPage page ? page.GetVisualDescendants().OfType<MatChart>().FirstOrDefault() : null;

    private static List<string> TextsOf(Control control) => [.. control.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "")];
}
