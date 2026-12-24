using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Shell;
using MatBiz.Contracts.Todos;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>The menu of the company, "Heute" and the search as a person uses them. The server is in memory (<see cref="FakeMatBiz"/>), no browser opens.</summary>
public sealed class ShellTests : IDisposable
{
    private const string Server = "https://biz.example.com";
    private const string Customers = "contacts.Menu.Customers";
    private const string Stock = "stock.Menu.Stock";

    private readonly TestData _data = new();
    private readonly FakeMatBiz _biz = new() { MoreModules = [] };

    public ShellTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        ShellService.RegisterKinds();
    }

    public void Dispose()
    {
        _data.Dispose();
        _biz.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------------------- the menu

    [AvaloniaFact]
    public async Task Switching_the_company_rebuilds_the_sidebar_and_leaves_a_page_that_is_gone()
    {
        var made = new List<string>();
        Control Page(string name)
        {
            made.Add($"{name} of {Session.Company!.Name}");
            return new TextBlock { Text = name };
        }

        PageRegistry.Register(Stock, () => Page("Lager"));
        PageRegistry.Register(Customers, () => Page("Kunden"));
        var window = await OpenAsync();
        Assert.Equal(["Heute", "Aufgaben", "Suche", "Kunden", "Angebote", "Aufträge", "Rechnungen", "Artikel", "Lager", "Einkauf", "Vertriebskanäle", "Zahlungen", "Steuer", "Auswertungen", "Verbindungen", "Einstellungen"], Labels(window));
        Assert.Equal([null, "Verkauf", "Ware", "Finanzen"], window.Menu.Model!.Sections.Select(section => section.Title));
        Assert.Empty(window.Menu.Model.Problems());

        // a page is made once and kept
        await ClickAsync(window, Customers);
        var customers = window.CurrentPage;
        await ClickAsync(window, Stock);
        Assert.Equal((Stock, "Lager"), (window.Menu.CurrentKey, (window.CurrentPage as TextBlock)?.Text));
        await ClickAsync(window, Customers);
        Assert.Same(customers, window.CurrentPage);
        await ClickAsync(window, Stock);

        // the other company has no stock
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage && !window.IsLoading);
        Assert.Equal(["Heute", "Aufgaben", "Suche", "Kunden", "Angebote", "Aufträge", "Artikel", "Verbindungen", "Einstellungen"], Labels(window));
        Assert.Equal("Heute", window.Menu.Current?.Label);
        Assert.Equal("„Lager“ ist in Alpenklang Handels GmbH nicht eingeschaltet.", Today(window).Message.Text);
        TestData.Keep(window, "shell-page-gone");
        window.GoBack();
        await TestData.SettleAsync();
        Assert.IsType<TodayPage>(window.CurrentPage); // the pages of the company before are no way back

        // the sentence goes with the page; a page both have is made anew, it holds the records of the other one
        await ClickAsync(window, Customers);
        Assert.NotSame(customers, window.CurrentPage);
        window.ShowToday();
        await TestData.SettleAsync();
        Assert.False(Today(window).Message.HasMessage);
        await ClickAsync(window, Customers);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.UntilAsync(() => made.Count == 4 && !window.IsLoading);
        Assert.Equal((Customers, "Kunden"), (window.CurrentKey, (window.CurrentPage as TextBlock)?.Text));
        Assert.Equal(["Kunden of Klangwerk HiFi GmbH", "Lager of Klangwerk HiFi GmbH", "Kunden of Alpenklang Handels GmbH", "Kunden of Klangwerk HiFi GmbH"], made);

        // somebody switches the module off while its page is open
        _biz.Modules = ["items"];
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage);
        Assert.Equal("„Kunden“ ist in Klangwerk HiFi GmbH nicht eingeschaltet.", Today(window).Message.Text);
        await TestData.UntilAsync(() => Labels(window) is ["Heute", "Aufgaben", "Suche", "Artikel", "Verbindungen", "Einstellungen"]);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_rail_keeps_every_entry_reachable()
    {
        PageRegistry.Register(Customers, () => new TextBlock { Text = "Kunden" });
        var window = await OpenAsync();
        Assert.Equal(248, window.Menu.Bounds.Width);
        Assert.Equal(["Finanzen", "Verkauf", "Ware"], Titles(window));
        var labels = window.Menu.Entries.Select(item => item.Label).ToList();

        // a browser entry says so by a sign between the label and the count, and to a screen reader; the counts stand below each other
        Assert.Equal(11, Signs(window).Count);
        Assert.Null(AutomationProperties.GetHelpText(window.Menu.Find(Customers)!));
        Assert.Equal("Öffnet sich im Browser", AutomationProperties.GetHelpText(window.Menu.Find(Stock)!));
        Assert.Equal("Öffnet sich im Browser", ToolTip.GetTip(window.Menu.Find(Stock)!));
        var counts = window.Menu.Entries.Where(item => item.BadgeText is not null).ToDictionary(item => item.Key!, item => Part<Border>(item, "Count"));
        Assert.Equal(["invoicing.Menu.Invoices", "sales.Menu.Quotes", "todos"], counts.Keys.Order());
        Assert.Single(counts.Values.Select(count => Math.Round(RightOf(count, window))).Distinct());

        // under 900 px the menu is 210 wide, and also the longest name and a long count fit
        window.Width = 880;
        await TestData.SettleAsync();
        Assert.Equal((210, 11), (window.Menu.Bounds.Width, Signs(window).Count));
        foreach (var count in new[] { 120, 88 })
        {
            window.Menu.SetBadge("channels.Menu.Channels", count, MatTone.Danger, $"{count} Fehler");
            await TestData.SettleAsync();
            Assert.Equal(10, Signs(window).Count); // the sign gives way, not the name
            foreach (var item in window.Menu.Entries)
            {
                var label = Part<TextBlock>(item, "Label");
                Assert.False(label.TextLayout.TextLines[0].HasCollapsed, $"{item.Label} is cut off at {label.Bounds.Width}");
                Assert.All(item.GetVisualDescendants().OfType<Control>().Where(part => part.Name is "External" or "Count" && part.IsEffectivelyVisible), part => Assert.True(RightOf(part, window) <= 210 - 12));
            }
        }

        var widths = window.Menu.Entries.Select(item => $"{item.Label} {item.Bounds.Width}").ToList();
        Assert.True(window.Menu.Entries.Select(item => item.Bounds.Width).Distinct().Count() == 1, string.Join(", ", widths)); // so the counts and the signs stand below each other
        TestData.Keep(window, "shell-narrow");

        // the rail: icons with a tooltip that names the entry and its count, lines in place of the titles, dots in place of the counts, no signs
        window.Width = 1320;
        await TestData.SettleAsync();
        Assert.Equal(11, Signs(window).Count);
        window.ToggleSidebar();
        await TestData.SettleAsync();
        Assert.Equal(68, window.Menu.Bounds.Width);
        Assert.Empty(Titles(window));
        Assert.Empty(Signs(window));
        Assert.Equal(labels, window.Menu.Entries.Select(item => item.Label));
        Assert.All(window.Menu.Entries, item => Assert.StartsWith(item.Label, (string)ToolTip.GetTip(item)!, StringComparison.Ordinal));
        Assert.All(window.Menu.Entries, item => Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Focusable));
        Assert.Equal("Rechnungen, 3 überfällig", ToolTip.GetTip(window.Menu.Find("invoicing.Menu.Invoices")!));
        Assert.All(counts, count => Assert.True(Part<Border>(window.Menu.Find(count.Key)!, "Dot").IsVisible && !count.Value.IsVisible));
        TestData.Keep(window, "shell-rail");

        // the keyboard walks through all of them
        window.Menu.Entries[0].Focus();
        for (var at = 1; at < labels.Count; at++)
        {
            Press(window.Menu.Entries[at - 1], Key.Down);
            Assert.True(window.Menu.Entries[at].IsFocused, labels[at]);
        }

        await ClickAsync(window, Customers);
        Assert.Equal("Kunden", (window.CurrentPage as TextBlock)?.Text);

        window.ToggleSidebar();
        await TestData.SettleAsync();
        Assert.Equal(11, Signs(window).Count);
        Assert.Equal("Öffnet sich im Browser", ToolTip.GetTip(window.Menu.Find(Stock)!));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_entry_without_a_page_opens_the_browser_and_the_page_stays()
    {
        PageRegistry.Register(Customers, () => new TextBlock { Text = "Kunden" });
        PageRegistry.RegisterRecord("contacts.contact", Customers, id => new TextBlock { Text = $"Kunde {id}" });
        var window = await OpenAsync();
        await ClickAsync(window, Customers);
        await ClickAsync(window, "invoicing.Menu.Invoices");
        await ClickAsync(window, "todos");
        Assert.Equal([$"{Server}/invoicing/Invoices", $"{Server}/Todos"], _data.Opened);
        Assert.Equal(("Kunden", Customers), ((window.CurrentPage as TextBlock)?.Text, window.Menu.Current?.Key));

        // an address of the server: the page of this program when it has one
        _data.Opened.Clear();
        window.ShowToday();
        var id = Guid.NewGuid();
        window.OpenHref("/contacts?role=customer");
        Assert.Equal(Customers, window.CurrentKey);
        window.OpenHref($"/Open/contacts.contact/{id}");
        Assert.Equal((Customers, $"Kunde {id}"), (window.CurrentKey, (window.CurrentPage as TextBlock)?.Text));
        Assert.Empty(_data.Opened);
        window.OpenHref($"/Open/invoicing.invoice/{id}");
        window.OpenHref("https://evil.example.com/");
        window.OpenHref("//evil.example.com/");
        Assert.Equal([$"{Server}/Open/invoicing.invoice/{id}"], _data.Opened);

        // back through the pages of this program, then "Heute"
        Press(window, Key.Escape);
        Assert.Equal("Kunden", (window.CurrentPage as TextBlock)?.Text);
        window.GoBack();
        Assert.IsType<TodayPage>(window.CurrentPage);
        window.Show("nothing.Menu.Nothing"); // a key the menu does not have
        Assert.IsType<TodayPage>(window.CurrentPage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_count_of_the_program_takes_the_place_of_the_servers_and_follows_the_cache()
    {
        FakeNotes.Register();
        var note = _biz.Notes().AddOnServer("Eins");
        PageRegistry.Register("sales.Menu.Quotes", () => new Panel(), () => Cache.Count<NoteDto>(), MenuBadgeTone.Error, count => $"{count} offen");
        _biz.MoreModules = [FakeNotes.Module];
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => window.Menu.Find("sales.Menu.Quotes")!.Badge == 1);
        var item = window.Menu.Find("sales.Menu.Quotes")!;
        Assert.Equal((MatTone.Danger, "1 offen"), (item.BadgeTone, item.BadgeName));

        _biz.Notes().DeleteOnServer(note.Id);
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => item.BadgeText is null);
        Assert.Same(item, window.Menu.Find("sales.Menu.Quotes")); // the menu was not drawn anew for it
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Without_the_menu_endpoint_the_window_shows_the_modules()
    {
        _biz.Shell.Missing.Add("menu");
        var window = await OpenAsync();
        Assert.Equal(["Heute", "Suche", "Kunden", "Angebote", "Aufträge", "Rechnungen", "Artikel", "Lager", "Einkauf", "Vertriebskanäle", "Zahlungen", "Steuer", "Auswertungen", "Verbindungen", "Einstellungen"], Labels(window));
        await ClickAsync(window, "payments.Menu.Payments");
        Assert.Equal([$"{Server}/payments/Payments"], _data.Opened);

        // the module is on, but the person may not use it any more
        PageRegistry.Register(Stock, () => new TextBlock { Text = "Lager" });
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => window.Model.Find(Stock) is { OpensInBrowser: false });
        await ClickAsync(window, Stock);
        Assert.Equal(Stock, window.CurrentKey);
        _biz.Rights = ["items.read"];
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage);
        Assert.Equal("Für „Lager“ fehlt dir in Klangwerk HiFi GmbH das Recht.", Today(window).Message.Text);
        Assert.DoesNotContain("Lager", Labels(window));
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- Heute

    [AvaloniaFact]
    public async Task Today_greets_and_lists_what_needs_doing()
    {
        var window = await OpenAsync();
        var page = Today(window);
        Assert.Equal(("Guten Morgen, Anna", "Montag, 14. Dezember 2026 · 5 Dinge brauchen dich heute"), (page.Title, page.Subtitle));
        var texts = TextsOf(page);
        Assert.Superset(new HashSet<string>
        {
            "Umsatz Dezember", "48.920,00 €", "+12,4 %", "zum Vormonat", "Offene Forderungen", "3 überfällig", "Umsatz netto", "41.109,24 €", "Zu erledigen", "RE-2026-0412 ist 9 Tage überfällig",
            "Studio Nordlicht · 1.904,00 € · 1. Mahnung vorbereitet", "Mahnen", "Letzte Belege", "Hotel Hafenblick KG", "Versendet", "Unter Meldebestand", "2 / 10",
        }, new HashSet<string>(texts));
        Assert.Equal(5, page.Rows);
        Assert.True(page.PeriodSwitch.IsEffectivelyVisible);
        Assert.Equal(["Woche", "Monat", "Quartal", "Jahr"], page.PeriodSwitch.Items.OfType<ListBoxItem>().Select(item => (string)item.Content!));
        Assert.Equal(1, page.PeriodSwitch.SelectedIndex);

        // another period: the server is asked for it, once
        var asked = _biz.CallsOf("GET home").Count;
        page.PeriodSwitch.SelectedIndex = 3;
        await TestData.UntilAsync(() => TextsOf(page).Contains("Umsatz 2026"));
        Assert.Equal((asked + 1, "?period=year"), (_biz.CallsOf("GET home").Count, _biz.CallsOf("GET home")[^1].Query));

        // what a click opens: the address of the tile, of the point, of the row
        _data.Opened.Clear();
        WindowTests.Click(ButtonOf(page, "Offene Forderungen: 17.384,50 €"));
        WindowTests.Click(ButtonOf(page, "Mahnen: RE-2026-0412 ist 9 Tage überfällig"));
        WindowTests.Click(ButtonOf(page, "RE-2026-0431, Hotel Hafenblick KG, 3.867,50 €, Versendet"));
        WindowTests.Click(ButtonOf(page, "Zu erledigen: Alle Aufgaben"));
        Assert.Equal([$"{Server}/invoicing/Invoices", $"{Server}/payments/Dunning", $"{Server}/Open/invoicing.invoice/0198c1a0-0000-7000-8000-000000000431", $"{Server}/Todos"], _data.Opened);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Today_without_the_endpoint_shows_no_empty_cards()
    {
        _biz.Shell.Missing.Add("home");
        var window = await OpenAsync();
        var page = Today(window);
        Assert.Equal(("Guten Morgen, Anna", "Montag, 14. Dezember 2026 · Klangwerk HiFi GmbH"), (page.Title, page.Subtitle));
        Assert.False(page.PeriodSwitch.IsEffectivelyVisible);
        Assert.Equal(0, page.Rows);
        Assert.Empty(page.GetVisualDescendants().OfType<MatStatTile>());

        // no page in this program yet: every way leads to the browser and says so; with a page only the own ones stand there
        Assert.Equal(11, page.GetVisualDescendants().OfType<Button>().Count(button => button.Tag is string));
        WindowTests.Click(ButtonOf(page, "Rechnungen"));
        Assert.Equal([$"{Server}/invoicing/Invoices"], _data.Opened);
        WindowTests.Close(window);

        PageRegistry.Register(Customers, () => new TextBlock { Text = "Kunden" });
        window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => !window.IsLoading && Today(window).Body is not null);
        var link = Assert.Single(Today(window).GetVisualDescendants().OfType<Button>(), button => button.Tag is string);
        WindowTests.Click(link);
        Assert.Equal(Customers, window.CurrentKey);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_todo_is_closed_on_today_and_leaves_the_list()
    {
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        var page = Today(window);
        await TestData.UntilAsync(() => page.Rows == 5 && page.DoneButtons[0].IsEnabled && !window.IsLoading);
        Assert.Equal("Erledigt: RE-2026-0412 ist 9 Tage überfällig", AutomationProperties.GetName(page.DoneButtons[0]));

        // an answer that was on its way when the point was closed does not bring it back
        var held = _biz.HoldCall("GET home");
        page.PeriodSwitch.SelectedIndex = 0;
        await TestData.UntilAsync(() => window.IsLoading);
        var id = (Guid)page.DoneButtons[0].Tag!;
        page.DoneButtons[0].Focus(NavigationMethod.Tab);
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.UntilAsync(() => page.Rows == 4);
        Assert.Single(_biz.CallsOf($"POST todos/{id}/close"));
        Assert.Equal("Montag, 14. Dezember 2026 · 4 Dinge brauchen dich heute", page.Subtitle);
        held.SetResult();
        await TestData.UntilAsync(() => !window.IsLoading);
        Assert.Equal(4, page.Rows);
        Assert.DoesNotContain("RE-2026-0412 ist 9 Tage überfällig", TextsOf(page));
        Assert.True(page.DoneButtons[0].IsFocused); // the keyboard goes on with the next one
        await TestData.UntilAsync(() => window.Menu.Find("todos")!.Badge == 4);

        // without the server the button is off, nothing is kept for later
        _biz.GoOffline();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => page.DoneButtons.All(button => !button.IsEnabled));
        Assert.Equal(4, page.Rows); // what is known stays readable
        _biz.GoOnline();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => page.DoneButtons.All(button => button.IsEnabled));

        // a no of the server is told on the page, and the point stays
        (_biz.Trouble, _biz.TroubleOnly) = (HttpStatusCode.UnprocessableEntity, "POST todos");
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.UntilAsync(() => page.Message.HasMessage);
        Assert.Equal((MatInfoSeverity.Error, 4), (page.Message.Severity, page.Rows));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Today_leaves_out_what_it_does_not_know_and_stays_short()
    {
        var home = SampleCompany.Home();
        var many = Enumerable.Range(0, 400).Select(at => home.Todos[0] with { Id = Guid.NewGuid(), Title = $"Punkt {at}", ActionHref = null }).ToList();
        _biz.HomeInstead = home with
        {
            DueCount = 400,
            Todos = many,
            Tiles =
            [
                new TileDto("x.map", (TileKind)42, "Karte"), new TileDto("x.empty", TileKind.List, "Leer") { List = new ListTile([new ListColumn("Nummer")], []) },
                new TileDto("x.broken", TileKind.Kpi, "Kaputt") { Failed = true }, new TileDto("x.icon", TileKind.Kpi, "Neues Zeichen") { Icon = "an-icon-of-tomorrow", Kpi = new KpiTile("7") },
                new TileDto("x.meter", TileKind.Meter, "Stand") { Meter = new MeterTile([new MeterRow("Ohne Ende", null, 5, 0, TileTone.None, "5")]) },
                new TileDto("x.chart", TileKind.Chart, "Verlauf") { Chart = new ChartTile(ChartType.Bar, [], []) },
                new TileDto("kernel.todos", TileKind.Todos, "Zu erledigen") { Todos = new TodoTile(400) },
            ],
        };
        var window = await OpenAsync();
        var page = Today(window);
        var texts = TextsOf(page);
        Assert.DoesNotContain("Karte", texts);
        Assert.DoesNotContain("Verlauf", texts);
        Assert.Superset(new HashSet<string> { "Kaputt", "Konnte nicht geladen werden.", "Leer", "Noch keine Einträge.", "Neues Zeichen", "7", "Ohne Ende", "Zu erledigen", "400", "Alle Aufgaben" }, new HashSet<string>(texts));
        Assert.Equal(10, page.Rows);
        TestData.Keep(window, "today-unknown");

        // the same answer again: nothing is drawn anew
        var first = page.DoneButtons[0];
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => _biz.CallsOf("GET home").Count >= 2 && !window.IsLoading);
        Assert.NotNull(TopLevel.GetTopLevel(page.DoneButtons[0]));
        Assert.Equal(AutomationProperties.GetName(first), AutomationProperties.GetName(page.DoneButtons[0]));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_answer_for_the_company_before_is_not_shown()
    {
        var window = await OpenAsync();
        var page = Today(window);
        var home = _biz.HoldCall("GET home");
        var menu = _biz.HoldCall("GET menu");
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => window.IsLoading);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        home.SetResult();
        menu.SetResult();
        await TestData.UntilAsync(() => !window.IsLoading && Labels(window).Count == 9);
        Assert.Equal(("Montag, 14. Dezember 2026 · Heute ist nichts fällig", 0), (page.Subtitle, page.Rows));
        Assert.DoesNotContain("48.920,00 €", TextsOf(page));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_key_that_ends_in_the_middle_leads_to_the_sign_in()
    {
        PageRegistry.Register(Customers, () => new TextBlock { Text = "Kunden" });
        SyncService.Start();
        var window = await OpenAsync();
        await ClickAsync(window, Customers);
        _biz.RemoveDevice();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage { ActionButton: not null });
        Assert.Equal(["Heute", "Verbindungen", "Einstellungen"], Labels(window));
        Assert.Equal("Heute", Today(window).Title);
        Assert.False(Today(window).Message.HasMessage); // no module is off, the sentence of the page says what to do
        Assert.Contains("Neu verbinden", LabelsIn(Today(window)));
        window.ShowSearch(); // nothing to find
        Assert.IsType<TodayPage>(window.CurrentPage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_start_without_the_server_shows_the_menu_of_the_last_time()
    {
        SyncService.Start();
        var window = await OpenAsync();
        await TestData.UntilAsync(() => ShellService.LastMenu() is not null);
        Assert.True(await SyncService.SyncNowAsync());
        WindowTests.Close(window);
        await SyncService.StopAsync();
        Session.Reset();
        _biz.GoOffline();

        window = await TestData.WindowAsync();
        Assert.Equal(["Heute", "Verbindungen", "Einstellungen"], Labels(window));
        SyncService.Start();
        await ConnectionService.OpenLastAsync();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => Labels(window).Count == 16 && !window.IsLoading);
        Assert.Contains("Aufgaben", Labels(window)); // only the server's menu names it
        Assert.Equal("Guten Morgen, Anna", Today(window).Title);
        Assert.NotNull(Today(window).Body);
        TestData.Keep(window, "today-offline-start");

        // the server is back: "Heute" comes by itself
        _biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => Today(window).Rows == 5);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Coming_back_to_the_window_after_a_while_asks_again()
    {
        var window = await OpenAsync();
        var asked = _biz.CallsOf("GET home").Count;
        void ComeBack() => typeof(WindowBase).GetMethod("HandleActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
        ComeBack();
        await TestData.SettleAsync();
        Assert.Equal(asked, _biz.CallsOf("GET home").Count); // the answer is a moment old
        AppClock.Pin(AppClock.UtcNow.AddMinutes(5));
        ComeBack();
        await TestData.UntilAsync(() => _biz.CallsOf("GET home").Count == asked + 1 && !window.IsLoading);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the search

    [AvaloniaFact]
    public async Task The_search_finds_records_and_enter_opens_the_first_hit()
    {
        PageRegistry.Register(Customers, () => new TextBlock { Text = "Kunden" });
        PageRegistry.RegisterRecord("contacts.contact", Customers, id => new TextBlock { Text = "Kunde", Tag = id });
        var window = await OpenAsync();
        Press(window, Key.F, Ui.CommandKey.Modifier);
        await TestData.SettleAsync();
        var page = (SearchPage)window.CurrentPage!;
        Assert.True(page.Field.IsFocused);
        Assert.Equal("Suche", window.Menu.Current?.Label);

        page.Field.Text = "nord";
        await TestData.UntilAsync(() => page.Rows.Count == 6 && !page.IsLoading);
        var texts = TextsOf(page);
        Assert.Superset(new HashSet<string> { "Kontakte", "Studio Nordlicht", "K-00011 · Hamburg", "Angebote", "Rechnungen", "Artikel", "Plattenspieler Nordic One" }, new HashSet<string>(texts));

        // the arrow keys go through the hits of every kind and back to the field
        Press(page.Field, Key.Down);
        Assert.True(page.Rows[0].IsFocused);
        Press(page.Rows[0], Key.End);
        Assert.True(page.Rows[^1].IsFocused);
        Press(page.Rows[^1], Key.Home);
        Press(page.Rows[0], Key.Up);
        Assert.True(page.Field.IsFocused);

        // a hit without a page here opens at the server, one with a page here
        WindowTests.Click(page.Rows[2]);
        Assert.Equal([$"{Server}/Open/sales.quote/0198c1a0-0000-7000-8000-000000000191"], _data.Opened);
        Press(page.Field, Key.Enter);
        await TestData.SettleAsync();
        Assert.Equal((Customers, new Guid("0198c1a0-0000-7000-8000-000000000011")), (window.CurrentKey, (window.CurrentPage as TextBlock)?.Tag));

        // back: the words and the hits are still there
        window.GoBack();
        await TestData.SettleAsync();
        Assert.Same(page, window.CurrentPage);
        Assert.Equal(("nord", 6), (page.Field.Text, page.Rows.Count));

        // Enter right after typing: the first hit of these words, not of the ones before
        var asked = _biz.CallsOf("GET search").Count;
        _biz.HoldCall("GET search"); // the question of the typing: Enter does not wait for it
        page.Field.Text = "hotel";
        await TestData.UntilAsync(() => _biz.CallsOf("GET search").Count == asked + 1);
        var held = _biz.HoldCall("GET search");
        Press(page.Field, Key.Enter);
        await TestData.UntilAsync(() => _biz.CallsOf("GET search").Count == asked + 2);
        Assert.Same(page, window.CurrentPage);
        held.SetResult();
        await TestData.UntilAsync(() => window.CurrentPage is TextBlock);
        Assert.Equal(new Guid("0198c1a0-0000-7000-8000-000000000013"), (window.CurrentPage as TextBlock)?.Tag);
        window.GoBack();
        await TestData.SettleAsync();

        // nothing found: one sentence, no card and no picture
        page.Field.Text = "xylophon";
        await TestData.UntilAsync(() => page.Rows.Count == 0 && !page.IsLoading);
        Assert.Equal("Zu „xylophon“ gibt es keine Treffer.", (page.Page.Body as TextBlock)?.Text);
        _data.Opened.Clear();
        Press(page.Field, Key.Enter);
        await TestData.SettleAsync();
        Assert.Empty(_data.Opened);
        Assert.Same(page, window.CurrentPage);

        // another company: its own records
        page.Field.Text = "rechnung RE-2026";
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        page.Field.Text = "RE-2026";
        await TestData.UntilAsync(() => _biz.CallsOf("GET search")[^1] is { Query: "?q=RE-2026" } last && last.Company == SampleCompany.OtherId.ToString("D") && !page.IsLoading);
        Assert.Empty(page.Rows);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the keys and the cards

    [Theory]
    [InlineData(false, Key.D1, PhysicalKey.Digit1, KeyModifiers.Control, "Today")]
    [InlineData(false, Key.F, PhysicalKey.F, KeyModifiers.Control, "Search")]
    [InlineData(false, Key.OemComma, PhysicalKey.Comma, KeyModifiers.Control, "Settings")]
    [InlineData(false, Key.B, PhysicalKey.B, KeyModifiers.Control, "FoldMenu")]
    [InlineData(false, Key.Left, PhysicalKey.ArrowLeft, KeyModifiers.Alt, "Back")]
    [InlineData(false, Key.F, PhysicalKey.F, KeyModifiers.Control | KeyModifiers.Alt, "None")] // AltGr
    [InlineData(false, Key.F, PhysicalKey.F, KeyModifiers.Control | KeyModifiers.Shift, "None")]
    [InlineData(false, Key.F, PhysicalKey.F, KeyModifiers.None, "None")]
    [InlineData(false, Key.OemOpenBrackets, PhysicalKey.BracketLeft, KeyModifiers.Control, "None")]
    [InlineData(true, Key.D1, PhysicalKey.Digit1, KeyModifiers.Meta, "Today")]
    [InlineData(true, Key.F, PhysicalKey.F, KeyModifiers.Meta, "Search")]
    [InlineData(true, Key.OemComma, PhysicalKey.Comma, KeyModifiers.Meta, "Settings")]
    [InlineData(true, Key.B, PhysicalKey.B, KeyModifiers.Meta, "FoldMenu")]
    [InlineData(true, Key.OemOpenBrackets, PhysicalKey.BracketLeft, KeyModifiers.Meta, "Back")]
    [InlineData(true, Key.OemSemicolon, PhysicalKey.BracketLeft, KeyModifiers.Meta, "Back")] // the same key of a German keyboard
    [InlineData(true, Key.Left, PhysicalKey.ArrowLeft, KeyModifiers.Alt, "None")] // a word to the left in a field
    [InlineData(true, Key.F, PhysicalKey.F, KeyModifiers.Control, "None")]
    public void The_keys_are_the_ones_of_each_system(bool isMac, Key key, PhysicalKey physical, KeyModifiers modifiers, string command) =>
        Assert.Equal(command, Shortcuts.Of(key, physical, modifiers, isMac).ToString());

    [Fact]
    public void Cards_fill_every_row()
    {
        string Rows(int count, double width, bool isFilled = true) => string.Join(' ', TileGrid.RowsOf(count, width, 220, 4, isFilled));
        Assert.Equal(["4", "3 2", "3 3", "4 3", "3 3 3"], new[] { 4, 5, 6, 7, 9 }.Select(count => Rows(count, 1008)));
        Assert.Equal(["2 2", "3 2", "1"], [Rows(4, 460), Rows(5, 800), Rows(1, 1008)]);
        Assert.Equal(("1 1", "4 1", ""), (Rows(2, 100), Rows(5, 1008, isFilled: false), Rows(0, 1008)));
    }

    // ---------------------------------------------------------------------------------------------------------------- helpers

    /// <summary>The window of somebody who is signed in, with the menu and "Heute" of the company.</summary>
    private async Task<MainWindow> OpenAsync()
    {
        Assert.NotNull(await ConnectionService.ConnectAsync(Server, _ => { }, new Approval(_biz)));
        var window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => !window.IsLoading && Labels(window).Count > 3 && Today(window).Body is not null);
        return window;
    }

    private static TodayPage Today(MainWindow window) => Assert.IsType<TodayPage>(window.CurrentPage);

    private static List<string> Labels(MainWindow window) => [.. window.Menu.Entries.Select(item => item.Label)];

    /// <summary>The titles of the groups a person sees now.</summary>
    private static IEnumerable<string> Titles(MainWindow window) => TextsOf(window.Menu).Intersect(["Verkauf", "Ware", "Finanzen"]).Order();

    private static List<MatIcon> Signs(MainWindow window) => [.. window.Menu.GetVisualDescendants().OfType<MatIcon>().Where(icon => icon.Name == "External" && icon.IsEffectivelyVisible)];

    private static T Part<T>(MatNavItem item, string name)
        where T : Control => item.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);

    private static double RightOf(Control control, MainWindow window) => control.TranslatePoint(new Point(control.Bounds.Width, 0), window.Menu)!.Value.X;

    private static Button ButtonOf(Control page, string name) => page.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);

    private static List<string> TextsOf(Control root) => [.. root.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text ?? "")];

    private static IEnumerable<string> LabelsIn(Control root) => root.GetVisualDescendants().OfType<Button>().Select(button => button.Content).OfType<MatIconLabel>().Select(label => label.Text);

    private static async Task ClickAsync(MainWindow window, string key)
    {
        WindowTests.Click(window.Menu.Find(key)!);
        await TestData.SettleAsync(4);
    }

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    /// <summary>The person allows this computer as soon as the code is shown.</summary>
    private sealed class Approval(FakeMatBiz biz) : IProgress<MatDeviceStart>
    {
        public void Report(MatDeviceStart value) => biz.Approve();
    }
}
