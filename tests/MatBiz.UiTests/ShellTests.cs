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
    private const string Orders = "sales.Menu.Orders";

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
        Assert.Equal(["Heute", "Aufgaben", "Suche", "Kunden", "Angebote", "Aufträge", "Lieferscheine", "Rechnungen", "Artikel", "Lager", "Einkauf", "Vertriebskanäle", "Zahlungen", "Steuer", "Auswertungen", "Verbindungen", "Einstellungen"], Labels(window));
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
        Assert.Equal(["Heute", "Aufgaben", "Suche", "Kunden", "Angebote", "Aufträge", "Lieferscheine", "Artikel", "Verbindungen", "Einstellungen"], Labels(window));
        Assert.Equal("Heute", window.Menu.Current?.Label);
        Assert.Equal("„Lager“ steht dir in Alpenklang Handels GmbH nicht zur Verfügung.", Today(window).Message.Text);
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
        Assert.Equal("„Kunden“ steht dir in Klangwerk HiFi GmbH nicht zur Verfügung.", Today(window).Message.Text);
        await TestData.UntilAsync(() => Labels(window) is ["Heute", "Aufgaben", "Suche", "Artikel", "Verbindungen", "Einstellungen"]);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_page_whose_right_is_missing_in_the_other_company_says_so_and_one_only_its_menu_names_comes_back()
    {
        PageRegistry.Register(Orders, () => new TextBlock { Text = "Aufträge", Tag = Session.Company!.Name });
        var window = await OpenAsync();
        await ClickAsync(window, Orders);

        // the module is on, whether the page is there only the menu of the other company says: "Heute" waits for it without a word, then the page is back
        _biz.Rights = ["sales.quotes.read"];
        var menu = _biz.HoldCall("GET menu");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage);
        await TestData.SettleAsync();
        Assert.False(Today(window).Message.HasMessage);
        menu.SetResult();
        await TestData.UntilAsync(() => window.CurrentPage is TextBlock { Tag: "Alpenklang Handels GmbH" });
        Assert.Equal((Orders, Orders), (window.CurrentKey, window.Menu.Current?.Key));

        // the menu does not have it: a sentence says why the person is on "Heute"
        _biz.Shell.Missing.Add("menu");
        menu = _biz.HoldCall("GET menu");
        ShellService.Reset(); // the first company's menu is not known any more, as on the first visit
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.UntilAsync(() => _biz.CallsOf("GET menu")[^1].Company == SampleCompany.Id.ToString("D"));
        menu.SetResult();
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage { Message.HasMessage: true });
        Assert.Equal("„Aufträge“ steht dir in Klangwerk HiFi GmbH nicht zur Verfügung.", Today(window).Message.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_menu_of_the_last_visit_is_no_answer_until_the_server_does_not_give_one()
    {
        PageRegistry.Register(Orders, () => new TextBlock { Text = "Aufträge", Tag = Session.Company!.Name });
        _biz.Rights = ["sales.quotes.read"];
        var window = await OpenAsync();

        // the other company was open today, and its menu had no orders then
        var full = SampleCompany.Menu(SampleCompany.OtherId);
        _biz.MenuInstead = full with { Groups = [.. full.Groups.Select(group => group with { Items = [.. group.Items.Where(item => item.Key != Orders)] })] };
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => !window.IsLoading && Session.Company?.Id == SampleCompany.OtherId && window.Model.Find(Orders) is null);
        _biz.MenuInstead = null;
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.UntilAsync(() => !window.IsLoading && window.Model.Find(Orders) is not null);
        await ClickAsync(window, Orders);

        // it has them by now: no word before its menu is here, then the page
        var menu = _biz.HoldCall("GET menu");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage);
        await TestData.SettleAsync();
        Assert.False(Today(window).Message.HasMessage);
        menu.SetResult();
        await TestData.UntilAsync(() => window.CurrentPage is TextBlock { Tag: "Alpenklang Handels GmbH" });

        // a server that does not answer: the menu of the last time counts
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.UntilAsync(() => window.CurrentPage is TextBlock { Tag: "Klangwerk HiFi GmbH" } && !window.IsLoading);
        ShellService.Remember(Session.Access!.KeyId, SampleCompany.OtherId, full with { Groups = [] });
        (_biz.Trouble, _biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, "GET menu");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage { Message.HasMessage: true });
        Assert.Equal("„Aufträge“ steht dir in Alpenklang Handels GmbH nicht zur Verfügung.", Today(window).Message.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Who_goes_on_meanwhile_is_not_called_back_to_the_page_of_the_company_before()
    {
        PageRegistry.Register(Orders, () => new TextBlock { Text = "Aufträge" });
        var window = await OpenAsync();
        await ClickAsync(window, Orders);
        _biz.Rights = ["sales.quotes.read"];
        var menu = _biz.HoldCall("GET menu");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage);
        window.ShowSettings();
        menu.SetResult();
        await TestData.UntilAsync(() => !window.IsLoading && window.Model.Find(Orders) is not null);
        Assert.IsType<SettingsPage>(window.CurrentPage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_menu_stays_where_it_is_when_an_entry_opens_the_browser()
    {
        var window = await OpenAsync();
        window.Height = 600;
        await TestData.SettleAsync();
        var entry = window.Menu.Find("reports.Module.Name") ?? window.Menu.Entries.Last(item => window.Model.Find(item.Key!)?.OpensInBrowser == true);
        var groups = entry.GetVisualAncestors().OfType<ScrollViewer>().First();
        Assert.True(groups.Extent.Height > groups.Viewport.Height, "the menu has to be longer than its room");
        groups.Offset = new Vector(0, groups.Extent.Height - groups.Viewport.Height);
        await TestData.SettleAsync();
        var offset = groups.Offset.Y;
        Assert.True(offset > 0);
        await ClickAsync(window, entry.Key!);
        await TestData.SettleAsync();
        Assert.Single(_data.Opened);
        Assert.Equal((offset, NavKeys.Today), (groups.Offset.Y, window.Menu.Current?.Key));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task With_one_company_the_browser_opens_the_page_itself()
    {
        _biz.Companies = [.. _biz.Companies.Where(company => company.Id == SampleCompany.Id)];
        var window = await OpenAsync();
        await ClickAsync(window, Stock);
        Assert.Equal([$"{Server}/stock"], _data.Opened);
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
        Assert.Equal(12, Signs(window).Count);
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
        Assert.Equal([InBrowser("/invoicing/Invoices"), InBrowser("/Todos")], _data.Opened);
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
        Assert.Equal([InBrowser($"/Open/invoicing.invoice/{id}")], _data.Opened);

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
        Assert.Equal(["Heute", "Suche", "Kunden", "Angebote", "Aufträge", "Lieferscheine", "Rechnungen", "Artikel", "Lager", "Einkauf", "Vertriebskanäle", "Zahlungen", "Steuer", "Auswertungen", "Verbindungen", "Einstellungen"], Labels(window));
        await ClickAsync(window, "payments.Menu.Payments");
        Assert.Equal([InBrowser("/payments/Payments")], _data.Opened);

        // the module is on, but the person may not use it any more
        PageRegistry.Register(Stock, () => new TextBlock { Text = "Lager" });
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => window.Model.Find(Stock) is { OpensInBrowser: false });
        await ClickAsync(window, Stock);
        Assert.Equal(Stock, window.CurrentKey);
        _biz.Rights = ["items.read"];
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage);
        Assert.Equal("„Lager“ steht dir in Klangwerk HiFi GmbH nicht zur Verfügung.", Today(window).Message.Text);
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
            "Umsatz Dezember", "+12,4 %", "zum Vormonat", "Offene Forderungen", "3 überfällig", "Umsatz netto", "41.109,24 €", "Zu erledigen", "RE-2026-0412 ist 9 Tage überfällig",
            "Studio Nordlicht · 1.904,00 € · 1. Mahnung vorbereitet", "Mahnen", "Letzte Belege", "Hotel Hafenblick KG", "Versendet", "Unter Meldebestand", "2 / 10",
        }, new HashSet<string>(texts));
        Assert.Equal(2, texts.Count(text => text == "41.109,24 €")); // December in the figure and in the chart: the same money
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
        Assert.Equal([InBrowser("/invoicing/Invoices"), InBrowser("/payments/Dunning"), InBrowser("/Open/invoicing.invoice/0198c1a0-0000-7000-8000-000000000431"), InBrowser("/Todos")], _data.Opened);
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
        Assert.Equal(12, page.GetVisualDescendants().OfType<Button>().Count(button => button.Tag is string));
        WindowTests.Click(ButtonOf(page, "Rechnungen"));
        Assert.Equal([InBrowser("/invoicing/Invoices")], _data.Opened);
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
        LetTimePass();
        page.DoneButtons[2].Focus(NavigationMethod.Tab);
        WindowTests.Click(page.DoneButtons[2]);
        await TestData.UntilAsync(() => page.Message.HasMessage);
        Assert.Equal((MatInfoSeverity.Error, 4), (page.Message.Severity, page.Rows));
        Assert.True(page.DoneButtons[2].IsFocused); // it was off while it asked: the keyboard is back at the same point

        // the list is drawn anew while the server thinks: the focus goes to the button of the point; and it stays where the person went meanwhile
        LetTimePass();
        var refused = _biz.HoldCall($"POST todos/{page.DoneButtons[2].Tag}/close");
        var pressed = page.DoneButtons[2];
        WindowTests.Click(pressed);
        page.PeriodSwitch.SelectedIndex = 3;
        await TestData.UntilAsync(() => TextsOf(page).Contains("Umsatz 2026") && page.DoneButtons[2] != pressed);
        refused.SetResult();
        await TestData.UntilAsync(() => page.Message.HasMessage && page.DoneButtons[2].IsFocused);
        LetTimePass();
        refused = _biz.HoldCall($"POST todos/{page.DoneButtons[2].Tag}/close");
        WindowTests.Click(page.DoneButtons[2]);
        window.Menu.Entries[0].Focus(NavigationMethod.Tab);
        refused.SetResult();
        await TestData.UntilAsync(() => page.Message.HasMessage);
        Assert.True(window.Menu.Entries[0].IsFocused);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_second_press_never_closes_the_next_point()
    {
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        var page = Today(window);
        await TestData.UntilAsync(() => page.Rows == 5 && page.DoneButtons[0].IsEnabled && !window.IsLoading);

        // a double and a triple click: the server is fast, and the next point stands under the pointer when the second press comes
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.UntilAsync(() => page.Rows == 4 && !window.IsLoading);
        for (var press = 0; press < 2; press++)
        {
            AppClock.Pin(AppClock.UtcNow.AddMilliseconds(200));
            WindowTests.Click(page.DoneButtons[0]);
            await TestData.SettleAsync();
        }

        Assert.Equal((4, 1), (page.Rows, Closings()));

        // a press of its own closes its point
        LetTimePass();
        page.DoneButtons[0].Focus(NavigationMethod.Tab);
        Hold(page.DoneButtons[0], Key.Enter);
        await TestData.UntilAsync(() => page.Rows == 3 && !window.IsLoading);
        Assert.True(page.DoneButtons[0].IsFocused);

        // Enter is still held: the keyboard repeats it at the next point, however long that takes
        for (var repeat = 0; repeat < 3; repeat++)
        {
            LetTimePass();
            Hold(page.DoneButtons[0], Key.Enter);
            await TestData.SettleAsync();
        }

        Assert.Equal((3, 2), (page.Rows, Closings()));
        Release(page.DoneButtons[0], Key.Enter);
        Hold(page.DoneButtons[0], Key.Enter);
        await TestData.UntilAsync(() => page.Rows == 2 && !window.IsLoading);
        Assert.Equal(3, Closings());
        WindowTests.Close(window);

        int Closings() => _biz.Calls.Count(call => call.Name.StartsWith("POST todos/", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Points_ticked_off_one_after_the_other_are_all_closed()
    {
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        var page = Today(window);
        await TestData.UntilAsync(() => page.Rows == 5 && page.DoneButtons[0].IsEnabled && !window.IsLoading);
        var ids = page.DoneButtons.Select(button => (Guid)button.Tag!).ToList();

        // a slow server: the press on another row is one of its own, the list has not moved
        var held = _biz.HoldCall($"POST todos/{ids[3]}/close");
        WindowTests.Click(page.DoneButtons[3]);
        AppClock.Pin(AppClock.UtcNow.AddMilliseconds(100));
        WindowTests.Click(page.DoneButtons[4]);
        await TestData.UntilAsync(() => Closings().Contains(ids[4]) && !IsShown(ids[4]));
        held.SetResult();
        await TestData.UntilAsync(() => page.Rows == 3 && !window.IsLoading);

        // the rows above the closed one have not moved: a press there counts at once
        LetTimePass();
        WindowTests.Click(page.DoneButtons[2]);
        await TestData.UntilAsync(() => page.Rows == 2 && !window.IsLoading);
        AppClock.Pin(AppClock.UtcNow.AddMilliseconds(100));

        // then somebody presses the same place every 0.3 s: what is ignored does not begin the time anew
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.UntilAsync(() => page.Rows == 1 && !window.IsLoading);
        for (var press = 0; press < 2; press++)
        {
            AppClock.Pin(AppClock.UtcNow.AddMilliseconds(300));
            WindowTests.Click(page.DoneButtons[0]);
            await TestData.SettleAsync();
        }

        await TestData.UntilAsync(() => page.Rows == 0);
        Assert.Equal(ids.Order(), Closings().Order());
        WindowTests.Close(window);

        bool IsShown(Guid id) => page.DoneButtons.Any(button => id.Equals(button.Tag));

        List<Guid> Closings() => [.. _biz.Calls.Where(call => call.Name.StartsWith("POST todos/", StringComparison.Ordinal)).Select(call => Guid.Parse(call.Name.Split('/')[1]))];
    }

    [AvaloniaFact]
    public async Task The_keyboard_comes_back_to_a_point_the_server_did_not_answer_for()
    {
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        var page = Today(window);
        await TestData.UntilAsync(() => page.Rows == 5 && page.DoneButtons[0].IsEnabled && !window.IsLoading);

        // the server goes away with the call: the message comes, the sync finds out and every button is off
        _biz.GoOffline();
        page.DoneButtons[2].Focus(NavigationMethod.Tab);
        Press(page.DoneButtons[2], Key.Enter);
        await TestData.UntilAsync(() => page.Message.HasMessage && page.DoneButtons.All(button => !button.IsEnabled));
        Assert.Null(window.FocusManager!.GetFocusedElement() as Button);
        _biz.GoOnline();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => page.DoneButtons.All(button => button.IsEnabled));
        Assert.True(page.DoneButtons[2].IsFocused);

        // who went on meanwhile stays there
        _biz.GoOffline();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => page.DoneButtons.All(button => !button.IsEnabled));
        window.Menu.Entries[0].Focus(NavigationMethod.Tab);
        _biz.GoOnline();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => page.DoneButtons.All(button => button.IsEnabled));
        Assert.True(window.Menu.Entries[0].IsFocused);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_point_on_its_way_stays_off_while_the_sync_goes_on()
    {
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        var page = Today(window);
        await TestData.UntilAsync(() => page.Rows == 5 && page.DoneButtons[0].IsEnabled && !window.IsLoading);
        var call = $"POST todos/{page.DoneButtons[0].Tag}/close";
        _biz.HomeInstead = SampleCompany.Home(SampleCompany.Id, HomePeriod.Year);
        var held = _biz.HoldCall(call);
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.UntilAsync(() => _biz.CallsOf(call).Count == 1);
        Assert.Equal([false, true, true, true, true], page.DoneButtons.Select(button => button.IsEnabled));

        // a sync and a list that is drawn anew say nothing about the call; the list is the one the server made before
        Assert.True(await SyncService.SyncNowAsync());
        page.PeriodSwitch.SelectedIndex = 3;
        await TestData.UntilAsync(() => TextsOf(page).Contains("Umsatz 2026"));
        Assert.Equal([false, true, true, true, true], page.DoneButtons.Select(button => button.IsEnabled));
        LetTimePass();
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.SettleAsync();
        Assert.Single(_biz.CallsOf(call));

        held.SetResult();
        await TestData.UntilAsync(() => page.Rows == 4 && page.DoneButtons.All(button => button.IsEnabled));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_is_said_about_one_company_does_not_stand_above_the_next()
    {
        PageRegistry.Register(Stock, () => new TextBlock { Text = "Lager" });
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        var page = Today(window);
        await TestData.UntilAsync(() => page.Rows == 5 && page.DoneButtons[0].IsEnabled && !window.IsLoading);

        // a no that was read, and one that comes when the other company is open
        (_biz.Trouble, _biz.TroubleOnly) = (HttpStatusCode.UnprocessableEntity, "POST todos");
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.UntilAsync(() => page.Message.HasMessage);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => !window.IsLoading && page.Rows == 0);
        Assert.False(page.Message.HasMessage);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => page.Rows == 5 && page.DoneButtons[0].IsEnabled && !window.IsLoading);
        LetTimePass();
        var call = $"POST todos/{page.DoneButtons[0].Tag}/close";
        var asked = _biz.CallsOf(call).Count;
        var held = _biz.HoldCall(call);
        WindowTests.Click(page.DoneButtons[0]);
        await TestData.UntilAsync(() => _biz.CallsOf(call).Count == asked + 1);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => !window.IsLoading && page.Rows == 0);
        held.SetResult();
        await TestData.SettleAsync();
        Assert.False(page.Message.HasMessage);

        // the sentence about a page that is gone is there after the switch, and goes with the next one
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.UntilAsync(() => !window.IsLoading && page.Rows == 5);
        await ClickAsync(window, Stock);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.CurrentPage == page && !window.IsLoading);
        Assert.Equal("„Lager“ steht dir in Alpenklang Handels GmbH nicht zur Verfügung.", page.Message.Text);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.UntilAsync(() => !window.IsLoading && page.Rows == 5);
        Assert.False(page.Message.HasMessage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_404_of_a_proxy_leaves_the_menu_and_the_figures()
    {
        var window = await OpenAsync();
        var page = Today(window);
        (_biz.Trouble, _biz.TroubleCode, _biz.TroubleOnly) = (HttpStatusCode.NotFound, null, "GET home");
        await AskAgain("GET home");
        Assert.Equal(("Guten Morgen, Anna", 5), (page.Title, page.Rows));
        Assert.Contains("Umsatz Dezember", TextsOf(page));

        _biz.TroubleOnly = "GET menu";
        await AskAgain("GET menu");
        Assert.Contains("Aufgaben", Labels(window)); // only the server's menu names it
        Assert.Equal(3, window.Menu.Find("invoicing.Menu.Invoices")!.Badge);
        WindowTests.Close(window);

        async Task AskAgain(string call)
        {
            var asked = _biz.CallsOf(call).Count;
            await Session.RefreshAsync();
            await TestData.UntilAsync(() => _biz.CallsOf(call).Count > asked && !window.IsLoading);
        }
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
        await TestData.UntilAsync(() => !window.IsLoading && Labels(window).Count == 10);
        Assert.Equal(("Montag, 14. Dezember 2026 · Heute ist nichts fällig", 0), (page.Subtitle, page.Rows));
        Assert.DoesNotContain("41.109,24 €", TextsOf(page));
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
        await TestData.UntilAsync(() => Labels(window).Count == 17 && !window.IsLoading);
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
        Assert.Equal([InBrowser("/Open/sales.quote/0198c1a0-0000-7000-8000-000000000191")], _data.Opened);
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
        await TestData.UntilAsync(() => _biz.CallsOf("GET search")[^1] is { Query: "?q=RE-2026&perType=50" } last && last.Company == SampleCompany.OtherId.ToString("D") && !page.IsLoading);
        Assert.Empty(page.Rows);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_search_the_server_did_not_answer_says_so_and_is_asked_again()
    {
        FakeNotes.Register();
        _biz.MoreModules = [FakeNotes.Module];
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        window.ShowSearch();
        await TestData.SettleAsync();
        var page = (SearchPage)window.CurrentPage!;

        // the server has a problem: nobody searched, so nobody may read that there is nothing; Enter asks again and opens what comes
        (_biz.Trouble, _biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, "GET search");
        page.Field.Text = "nordlicht";
        await TestData.UntilAsync(() => _biz.CallsOf("GET search").Count == 1 && !page.IsLoading);
        Assert.Equal("Der Server antwortet nicht, mit Enter fragst du ihn noch einmal.", (page.Page.Body as TextBlock)?.Text);
        TestData.Keep(window, "search-unanswered");
        _biz.Trouble = null;
        _data.Opened.Clear();
        Press(page.Field, Key.Enter);
        await TestData.UntilAsync(() => page.Rows.Count > 0 && !page.IsLoading && _data.Opened.Count > 0);
        Assert.Equal([InBrowser("/Open/contacts.contact/0198c1a0-0000-7000-8000-000000000011")], _data.Opened);
        Assert.Equal(2, _biz.CallsOf("GET search").Count);

        // Enter that is held down opens it once
        Hold(page.Field, Key.Enter);
        Hold(page.Field, Key.Enter);
        Hold(page.Field, Key.Enter);
        Release(page.Field, Key.Enter);
        await TestData.SettleAsync();
        Assert.Equal(2, _data.Opened.Count);

        // away, and this computer knows nothing of these words: it says who did not answer and who did
        _biz.GoOffline();
        await SyncService.SyncNowAsync();
        page.Field.Text = "nord";
        await TestData.UntilAsync(() => page.Rows.Count == 0 && !page.IsLoading);
        Assert.Equal("Der Server antwortet nicht, und auf diesem Computer gibt es zu „nord“ keine Treffer.", (page.Page.Body as TextBlock)?.Text);

        // the connection is back: the page asks by itself, once
        var asked = _biz.CallsOf("GET search").Count;
        _biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => page.Rows.Count == 6 && !page.IsLoading);
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.SettleAsync();
        Assert.Equal(asked + 1, _biz.CallsOf("GET search").Count);
        Assert.DoesNotContain(TextsOf(page), text => text.Contains("Server", StringComparison.Ordinal));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Enter_asks_a_server_that_was_away_as_the_page_says()
    {
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        window.ShowSearch();
        await TestData.SettleAsync();
        var page = (SearchPage)window.CurrentPage!;
        _biz.GoOffline();
        await SyncService.SyncNowAsync();
        page.Field.Text = "nordlicht";
        await TestData.UntilAsync(() => page.Page.Body is TextBlock && !page.IsLoading);
        Assert.Equal("Der Server antwortet nicht, mit Enter fragst du ihn noch einmal.", ((TextBlock)page.Page.Body!).Text);

        // the server is back, the sync has not noticed yet: Enter asks it, and the sync hears of it
        _biz.GoOnline();
        var asked = _biz.CallsOf("GET search").Count;
        Assert.Equal(SyncState.Offline, SyncService.Status.State);
        _data.Opened.Clear();
        Press(page.Field, Key.Enter);
        await TestData.UntilAsync(() => page.Rows.Count > 0 && !page.IsLoading && _data.Opened.Count > 0);
        Assert.Equal(asked + 1, _biz.CallsOf("GET search").Count);
        await TestData.UntilAsync(() => SyncService.CanWrite);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Hits_of_this_computer_are_marked_and_a_cut_group_has_no_exact_number()
    {
        FakeNotes.Register();
        _biz.MoreModules = [FakeNotes.Module];
        for (var at = 0; at < 60; at++)
        {
            _biz.Notes().AddOnServer($"Nord {at:00}");
        }

        _biz.Notes().AddOnServer("Hotel anrufen");
        SyncService.Start();
        var window = await OpenAsync();
        Assert.True(await SyncService.SyncNowAsync());
        _biz.GoOffline();
        await SyncService.SyncNowAsync();
        window.ShowSearch();
        await TestData.SettleAsync();
        var page = (SearchPage)window.CurrentPage!;
        page.Field.Text = "nord";
        await TestData.UntilAsync(() => page.Rows.Count == 50 && !page.IsLoading);
        const string mark = "Der Server antwortet nicht, das sind die Treffer auf diesem Computer.";
        var texts = TextsOf(page);
        Assert.Contains(mark, texts);
        Assert.Contains("50+", texts); // there may be more
        Assert.DoesNotContain("50", texts);
        TestData.Keep(window, "search-this-computer");

        page.Field.Text = "hotel";
        await TestData.UntilAsync(() => page.Rows.Count == 1 && !page.IsLoading);
        Assert.Contains("1", TextsOf(page)); // fewer than the most: this is all there is here
        page.Rows[0].Focus(NavigationMethod.Tab);

        // the server is back: its own hits, without the mark, and the keyboard is not lost with the row that is gone
        _biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => TextsOf(page).Contains("Hotel Hafenblick KG") && !page.IsLoading);
        Assert.DoesNotContain(mark, TextsOf(page));
        Assert.True(page.Field.IsFocused);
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

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var window = TopLevel.GetTopLevel(target)!;
        Hold(target, key, modifiers);
        Release(target.IsAttachedToVisualTree() ? target : window, key, modifiers); // the page may be another one by now, the window hears of the key all the same
    }

    /// <summary>The key goes down, or the keyboard repeats it because it is held.</summary>
    private static void Hold(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    private static void Release(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = modifiers, Source = target });

    /// <summary>Longer than a double click: the next press is one of its own.</summary>
    private static void LetTimePass() => AppClock.Pin(AppClock.UtcNow.AddSeconds(2));

    /// <summary>The address of a page for the browser: the person has two companies, so it names the one that is open here.</summary>
    private static string InBrowser(string path) => $"{Server}/Company/Open/{SampleCompany.Id:D}?returnUrl={Uri.EscapeDataString(path)}";

    /// <summary>The person allows this computer as soon as the code is shown.</summary>
    private sealed class Approval(FakeMatBiz biz) : IProgress<MatDeviceStart>
    {
        public void Report(MatDeviceStart value) => biz.Approve();
    }
}
