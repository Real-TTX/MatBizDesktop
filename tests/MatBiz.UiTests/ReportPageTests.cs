using System.Net;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
        await TestData.UntilAsync(() => page.Chart!.Rows.Count == 14); // weeks, as the server gives them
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

    /// <summary>Who may not read contacts gets the reports without them, and no word about something that is missing.</summary>
    [AvaloniaFact]
    public async Task Without_the_right_to_contacts_nothing_is_missing()
    {
        var window = await OpenAsync();
        Biz.Rights = [.. SampleCompany.Me().Rights.Where(right => right != ContactService.ReadRight)];
        await Session.RefreshAsync();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.Forbidden, "GET reports/top/contacts", "forbidden");
        window.Show(ReportService.MenuKey);
        var page = Assert.IsType<ReportsPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Chart is not null && !page.IsLoading);
        await SettledAsync(window);
        Assert.False(page.Page.Message.HasMessage);
        Assert.DoesNotContain("Beste Kunden", TextsOf(page));
        Assert.Contains("Beste Artikel", TextsOf(page));
        Assert.Empty(Biz.CallsOf("GET reports/top/contacts"));
        WindowTests.Close(window);
    }

    /// <summary>The server is there and says no: that is no lost connection, and the browser may help.</summary>
    [AvaloniaFact]
    public async Task A_refused_view_says_why_and_leads_to_the_browser()
    {
        List<string> opened = [];
        Ui.OpenExternalForTests = opened.Add;
        var window = await OpenAsync();
        Refuse(HttpStatusCode.UnprocessableEntity, "measure_unknown");
        var page = await ViewAsync(window);
        await TestData.UntilAsync(() => page.Page.Body is MatEmptyState);
        await SettledAsync(window);
        var texts = TextsOf(page);
        Assert.Contains(texts, text => text.StartsWith("Words of the server", StringComparison.Ordinal));
        Assert.DoesNotContain("Keine Verbindung", texts);
        TestData.Keep(window, "report-refused");
        WindowTests.Click(page.Page.Body!.GetVisualDescendants().OfType<Button>().Single());
        Assert.EndsWith($"/reports/Views/Run?id={SampleReports.Customers:D}", Uri.UnescapeDataString(Assert.Single(opened)), StringComparison.Ordinal);

        // it is there again, and then the right is gone: the figures go too
        Biz.Trouble = null;
        await AskAgainAsync();
        await TestData.UntilAsync(() => page.Table is not null);
        Refuse(HttpStatusCode.Forbidden, "forbidden");
        await AskAgainAsync();
        await TestData.UntilAsync(() => page.Table is null);
        await SettledAsync(window);
        Assert.Contains("Dafür fehlt dir das Recht.", TextsOf(page));

        // without an answer it is the connection
        Biz.Trouble = HttpStatusCode.BadGateway;
        await AskAgainAsync();
        await TestData.UntilAsync(() => TextsOf(page).Contains("Keine Verbindung"));
        WindowTests.Close(window);
        void Refuse(HttpStatusCode status, string code) => (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (status, "GET reports/views/", code);
    }

    [AvaloniaFact]
    public async Task A_link_opens_the_period_it_names()
    {
        List<string> opened = [];
        Ui.OpenExternalForTests = opened.Add;
        var window = await OpenAsync();
        foreach (var (query, kind, subtitle) in new[] { ("?period=year", 3, "2026"), ("?period=quarter&day=2026-02-03", 2, "1. Quartal 2026"), ("", 1, "Dezember 2026") })
        {
            window.OpenHref("/reports" + query);
            var page = Assert.IsType<ReportsPage>(window.CurrentPage);
            await TestData.UntilAsync(() => page.Chart is not null && !page.IsLoading);
            Assert.Equal((kind, query.Length > 0 ? query : "?period=month"), (page.PeriodSwitch.SelectedIndex, Biz.CallsOf("GET reports/summary")[^1].Query));
            Assert.StartsWith(subtitle, page.Page.Subtitle, StringComparison.Ordinal);
        }

        Assert.Equal(["?period=year", "?period=quarter&day=2026-02-03", "?period=month"], Biz.CallsOf("GET reports/summary").Select(call => call.Query)); // each period is asked for once
        var shown = window.CurrentPage;
        window.OpenHref("/reports?period=custom&from=2026-01-05&to=2026-02-11");
        window.OpenHref("/reports?period=month&day=soon");
        Assert.Same(shown, window.CurrentPage);
        Assert.Equal(2, opened.Count);
        Assert.EndsWith("/reports?period=custom&from=2026-01-05&to=2026-02-11", Uri.UnescapeDataString(opened[0]), StringComparison.Ordinal);
        WindowTests.Close(window);
    }

    /// <summary>Somebody writes an invoice: the figures change, and the person stays where they were.</summary>
    [AvaloniaFact]
    public async Task Other_figures_leave_the_place_and_the_keyboard()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        window.Show(ReportService.MenuKey);
        var page = Assert.IsType<ReportsPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.ViewButtons.Count == 3 && !page.IsLoading);
        await SettledAsync(window);
        var button = page.ViewButtons[1];
        button.Focus(NavigationMethod.Tab);
        await TestData.SettleAsync(3);
        var sheet = Assert.IsType<ScrollViewer>(page.Page.Body);
        var place = sheet.Offset.Y;
        Assert.True(place > 0);
        Biz.ReportsInstead = Changed("reports/summary", node => node["figures"]![0]!["value"] = 42000);
        await AskAgainAsync();
        await TestData.UntilAsync(() => TextsOf(page).Contains("42.000,00 €"));
        await TestData.SettleAsync(3);
        Assert.Equal(place, ((ScrollViewer)page.Page.Body!).Offset.Y, 1.0);
        Assert.NotSame(button, page.ViewButtons[1]);
        Assert.True(page.ViewButtons[1].IsFocused);
        WindowTests.Close(window);
    }

    /// <summary>The same for whoever only looks: no focus brings the place back by itself.</summary>
    [AvaloniaFact]
    public async Task Other_figures_and_the_way_back_from_a_view_leave_the_place()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        window.Show(ReportService.MenuKey);
        var page = Assert.IsType<ReportsPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.ViewButtons.Count == 3 && !page.IsLoading);
        await SettledAsync(window);
        var sheet = Assert.IsType<ScrollViewer>(page.Page.Body);
        Assert.False(sheet.IsKeyboardFocusWithin);
        sheet.Offset = new Avalonia.Vector(0, 150);
        await TestData.SettleAsync(2);
        Assert.Equal(150, sheet.Offset.Y, 1.0);
        Biz.ReportsInstead = Changed("reports/summary", node => node["figures"]![0]!["value"] = 42000);
        await AskAgainAsync();
        await TestData.UntilAsync(() => TextsOf(page).Contains("42.000,00 €"));
        await TestData.SettleAsync(3);
        Assert.Equal(150, sheet.Offset.Y, 1.0);

        WindowTests.Click(page.ViewButtons[0]);
        await SettledAsync(window);
        window.GoBack();
        await SettledAsync(window);
        await TestData.SettleAsync(3);
        Assert.Same(page, window.CurrentPage);
        Assert.Equal(150, sheet.Offset.Y, 1.0);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Other_figures_of_a_view_leave_its_table_with_the_chosen_row()
    {
        var window = await OpenAsync();
        var page = await ViewAsync(window);
        await TestData.UntilAsync(() => page.Table is not null && !page.IsLoading);
        await SettledAsync(window);
        var (table, chart) = (page.Table, page.Chart);
        table!.List.SelectedIndex = 3;
        table.FocusChosen();
        await TestData.SettleAsync(2);
        Biz.ReportsInstead = Changed($"reports/views/{SampleReports.Customers:D}/result", node =>
        {
            node["rows"]![3]!["value"] = 34000;
            node["currency"] = "CHF";
        });
        await AskAgainAsync();
        await TestData.UntilAsync(() => TextsOf(page).Any(text => text.StartsWith("34.000,00", StringComparison.Ordinal)));
        await SettledAsync(window);
        Assert.Equal((table, chart, 3), (page.Table, page.Chart, page.Table!.List.SelectedIndex));
        Assert.True(table.IsKeyboardFocusWithin);
        Assert.False(chart!.TableButton.IsVisible); // the table stands below
        Assert.DoesNotContain(TextsOf(table), text => text.EndsWith('€')); // the currency is the one of the new answer
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Two_quick_clicks_go_one_period_back()
    {
        var window = await OpenAsync();
        window.Show(ReportService.MenuKey);
        var page = Assert.IsType<ReportsPage>(window.CurrentPage);
        await TestData.UntilAsync(() => page.Chart is not null && !page.IsLoading);
        page.PreviousButton.Focus(NavigationMethod.Tab);
        var held = Biz.HoldCall("GET reports/summary");
        WindowTests.Click(page.PreviousButton);
        await TestData.SettleAsync(2);
        Assert.False(page.PreviousButton.IsEnabled || page.NextButton.IsEnabled); // they count from what is shown
        held.SetResult();
        await TestData.UntilAsync(() => page.Page.Subtitle == "November 2026");
        await SettledAsync(window);
        Assert.True(page.PreviousButton is { IsEnabled: true, IsFocused: true });

        // the server is away: back to what is shown, and the arrows are on again
        Biz.GoOffline();
        WindowTests.Click(page.PreviousButton);
        await TestData.UntilAsync(() => !page.IsLoading);
        Assert.Equal(("November 2026", true), (page.Page.Subtitle, page.PreviousButton.IsEnabled));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_view_that_is_gone_takes_its_note_with_it()
    {
        var window = await OpenAsync();
        Biz.ReportsInstead = Changed($"reports/views/{SampleReports.Customers:D}/result", node => node["leftOut"] = 2);
        var page = await ViewAsync(window);
        await TestData.UntilAsync(() => page.Page.Message.HasMessage);
        Assert.Contains("2026", page.Page.Subtitle, StringComparison.Ordinal);
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.NotFound, "GET reports/views/", "not_found");
        await AskAgainAsync();
        await TestData.UntilAsync(() => page.Page.Body is MatEmptyState);
        Assert.Equal((false, "Umsatz nach Kunde · Dieses Jahr"), (page.Page.Message.HasMessage, page.Page.Subtitle));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_low_window_leaves_the_table_of_a_view_enough_room()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (1100, 600);
        var page = await ViewAsync(window);
        await TestData.UntilAsync(() => page.Table is not null);
        await SettledAsync(window);
        await TestData.SettleAsync(3);
        Assert.InRange(page.Table!.Bounds.Height, 299, 400);
        var sheet = Assert.IsType<ScrollViewer>(page.Page.Body);
        Assert.True(sheet.Extent.Height > sheet.Viewport.Height);
        TestData.Keep(window, "report-view-low");
        sheet.Offset = new Vector(0, 2000);
        await SettledAsync(window);
        TestData.Keep(window, "report-view-low-below");

        // in a high one it takes the rest, and nothing scrolls
        window.Height = 1000;
        await SettledAsync(window);
        await TestData.SettleAsync(3);
        Assert.True(page.Table.Bounds.Height > 400);
        Assert.Equal(sheet.Viewport.Height, sheet.Extent.Height, 1.0);
        WindowTests.Close(window);
    }

    private static async Task<ReportViewPage> ViewAsync(MainWindow window)
    {
        window.Show(ReportService.MenuKey);
        await TestData.UntilAsync(() => window.CurrentPage is ReportsPage { ViewButtons.Count: 3 });
        WindowTests.Click(((ReportsPage)window.CurrentPage!).ViewButtons[0]);
        return Assert.IsType<ReportViewPage>(window.CurrentPage);
    }

    /// <summary>The server was away for a moment: every page asks again.</summary>
    private async Task AskAgainAsync()
    {
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        await TestData.SettleAsync(2);
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.SettleAsync(2);
    }

    /// <summary>The answer of the sample to one question, with something else in it.</summary>
    private static Func<string, string, string?> Changed(string path, Action<JsonNode> change) => (asked, query) =>
    {
        if (asked != path || SampleReports.Answer(asked, name => query.TrimStart('?').Split('&').Select(part => part.Split('=')).FirstOrDefault(part => part[0] == name)?[1]) is not { } answer)
        {
            return null;
        }

        var node = JsonNode.Parse(answer)!;
        change(node);
        return node.ToJsonString();
    };

    private static HomeDto Home(ChartTile chart) => SampleCompany.Home(SampleCompany.Id, HomePeriod.Month, null, []) with
    {
        Tiles = [new TileDto("x.chart", TileKind.Chart, "Verlauf") { Chart = chart }],
    };

    private static MatChart? ChartOf(MainWindow window) => window.CurrentPage is TodayPage page ? page.GetVisualDescendants().OfType<MatChart>().FirstOrDefault() : null;

    private static List<string> TextsOf(Control control) => [.. control.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "")];
}
