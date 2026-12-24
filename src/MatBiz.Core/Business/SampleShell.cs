using System.Globalization;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Records;
using MatBiz.Contracts.Shell;
using MatBiz.Contracts.Todos;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>The menu, "Heute" and the search of the sample company, as its server would answer: figures, points and records of a small shop for hi-fi.</summary>
internal static partial class SampleCompany
{
    /// <summary>The answer of <c>GET menu</c>: the entries of the modules that are on, with their counts.</summary>
    public static MenuDto Menu(Guid? company = null, IReadOnlyCollection<string>? only = null, IReadOnlyCollection<Guid>? closed = null)
    {
        var me = Me(company, only);
        var due = Todos(company, only, closed).Count(todo => todo.IsDue);
        MenuItemDto[] top =
        [
            new("today", T("Heute", "Today"), "/", "home", "kernel", null, [], []),
            new("todos", T("Aufgaben", "Tasks"), "/Todos", "list-checks", "kernel", due == 0 ? null : new MenuBadgeDto(due.ToString(CultureInfo.InvariantCulture), MenuBadgeTone.Warn, T("fällig", "due")), [], []),
        ];
        MenuItemDto[] manage = [new("settings", T("Einstellungen", "Settings"), "/Settings", "settings", "kernel", null, [], ["/Company"])];
        return new MenuDto(
            top,
            [
                .. ClientModules.EntriesOf(me).GroupBy(entry => entry.Area!.Value).Select(group => new MenuGroupDto(group.Key, NavModel.TitleOf(group.Key),
                    [.. group.Select(entry => new MenuItemDto(entry.Key, entry.Label, entry.WebHref!, entry.Icon, entry.ModuleId, company == OtherId ? null : BadgeOf(entry.Key), [], []))])),
            ],
            manage);
    }

    /// <summary>The answer of <c>GET home</c>: a tile stands there when its module is on, a point as long as nobody closed it.</summary>
    public static HomeDto Home(Guid? company = null, HomePeriod? period = null, IReadOnlyCollection<string>? only = null, IReadOnlyCollection<Guid>? closed = null)
    {
        var me = Me(company, only);
        var today = AppClock.Today;
        var todos = Todos(company, only, closed);
        var chosen = period ?? HomePeriods.Default;
        TileDto[] tiles =
        [
            .. Tiles(chosen, todos.Count, me.Modules.Any(on => on.Id == "sales")).Where(tile => tile.Id.Split('.')[0] is var module && (module == "kernel" ? todos.Count > 0 : company != OtherId && me.Modules.Any(on => on.Id == module))),
        ];
        return new HomeDto($"{T("Guten Morgen", "Good morning")}, {me.Person!.Name.Split(' ')[0]}", today.ToString("D", Culture), todos.Count(todo => todo.IsDue), chosen, new DateOnly(today.Year, today.Month, 1), today, tiles, [.. todos.Take(5)])
        {
            Today = today,
        };
    }

    /// <summary>The answer of <c>POST todos/{id}/close</c>; null: there is no such point.</summary>
    public static TodoDto? Close(Guid id, Guid? company = null) =>
        Todos(company).Find(todo => todo.Id == id) is { } todo ? todo with { State = TodoState.Done, ClosedBy = TodoClosedBy.Person, ClosedUtc = AppClock.UtcNow, Revision = todo.Revision + 1 } : null;

    /// <summary>The answer of <c>GET search</c>: the records with every word in their title or the line below it, at most <paramref name="perType"/> of a kind (the server's own number is ten).</summary>
    public static SearchResultDto Search(string text, Guid? company = null, IReadOnlyCollection<string>? only = null, int perType = 10)
    {
        var words = (CacheKinds.Fold(text) ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (text.Trim().Length < ShellService.ShortestSearch)
        {
            return SearchResultDto.Empty;
        }

        var me = Me(company, only);
        return new SearchResultDto(text.Trim(),
        [
            .. Known().Where(group => me.Modules.Any(on => on.Id == group.Type.Split('.')[0]))
                .Select(group => group with { Items = [.. group.Items.Where(item => words.All(word => CacheKinds.Fold($"{item.Title} {item.Subtitle}").Contains(word, StringComparison.Ordinal))).Take(Math.Clamp(perType, 1, ShellService.MostOfAKind))] })
                .Where(group => group.Items.Count > 0),
        ]);
    }

    private static CultureInfo Culture => CultureInfo.GetCultureInfo(CoreLanguage.IsGerman ? "de-DE" : "en-GB");

    private static string Money(decimal amount)
    {
        var format = (NumberFormatInfo)Culture.NumberFormat.Clone();
        format.CurrencySymbol = "€";
        return amount.ToString("C2", format).Replace('-', '−');
    }

    private static MenuBadgeDto? BadgeOf(string key) => key switch
    {
        "sales.Menu.Quotes" => new MenuBadgeDto("7", MenuBadgeTone.Accent, T("7 offen", "7 open")),
        "invoicing.Menu.Invoices" => new MenuBadgeDto("3", MenuBadgeTone.Error, T("3 überfällig", "3 overdue")),
        _ => null,
    };

    private static List<TodoDto> Todos(Guid? company = null, IReadOnlyCollection<string>? only = null, IReadOnlyCollection<Guid>? closed = null)
    {
        if (company == OtherId)
        {
            return [];
        }

        var me = Me(company, only);
        var today = AppClock.Today;
        TodoDto Todo(int number, string module, string kind, string title, string line, string action, string href, string icon, TodoSeverity severity, int dueIn) =>
            new(new Guid($"0198c1a0-0000-7000-8000-0000000007{number:00}"), $"{module}.{kind}.{number}", module, $"{module}.{kind}", title, line, null, null, action, href, icon, severity, today.AddDays(dueIn), null, null,
                TodoState.Open, null, null, IsOwn: false, IsDue: dueIn <= 0, new DateTimeOffset(today.AddDays(-1), new TimeOnly(8, 0), TimeSpan.Zero), 1);

        List<TodoDto> all =
        [
            Todo(1, "invoicing", "overdue", T("RE-2026-0412 ist 9 Tage überfällig", "RE-2026-0412 is 9 days overdue"),
                $"Studio Nordlicht · {Money(1904)} · {T("1. Mahnung vorbereitet", "1st reminder prepared")}", T("Mahnen", "Remind"), "/payments/Dunning", "alert", TodoSeverity.Urgent, -9),
            Todo(2, "sales", "expiring", T("Angebot AN-2026-0188 läuft morgen ab", "Quote AN-2026-0188 expires tomorrow"),
                $"Café Elbblick · {Money(6480)} · {T("seit 12 Tagen ohne Antwort", "no answer for 12 days")}", T("Nachfassen", "Follow up"), "/sales/Quotes", "file-text", TodoSeverity.Warn, 0),
            Todo(3, "purchasing", "expected", T("Wareneingang B-2026-0073 erwartet", "Goods receipt B-2026-0073 expected"),
                $"{T("Audiovertrieb Süd", "Audio Sales South")} · {T("14 Positionen · heute", "14 lines · today")}", T("Buchen", "Book"), "/purchasing/Receive", "download", TodoSeverity.Info, 0),
            Todo(4, "tax", "return", T("Umsatzsteuer-Voranmeldung November", "VAT return November"),
                $"{T("fällig am 10.01.2027 · Zahllast", "due on 10/01/2027 · payable")} {Money(3218.40m)}", T("Prüfen", "Check"), "/tax", "percent", TodoSeverity.Info, 0),
            Todo(5, "purchasing", "inbox", T("2 E-Rechnungen im Eingang", "2 e-invoices in the inbox"),
                $"Lieferant24 GmbH · {T("Stadtwerke Hamburg", "City Utilities Hamburg")}", T("Öffnen", "Open"), "/purchasing", "mail", TodoSeverity.Info, 0),
        ];
        all.RemoveAll(todo => closed?.Contains(todo.Id) == true || me.Modules.All(on => on.Id != todo.Module));
        return all;
    }

    private static TileDto[] Tiles(HomePeriod period, int open, bool sells)
    {
        // every revenue is net, and the figure of a period is the sum of its months in the chart beside it
        decimal[] months = [26218.49m, 23865.55m, 30168.07m, 32016.81m, 30840.34m, 34621.85m, 33445.38m, 28235.29m, 36050.42m, 37058.82m, 36571.43m, 41109.24m];
        var (name, before, revenue) = period switch
        {
            HomePeriod.Week => (T("Umsatz diese Woche", "Revenue this week"), T("zur Vorwoche", "on last week"), 9120.50m),
            HomePeriod.Quarter => (T("Umsatz 4. Quartal", "Revenue Q4"), T("zum Vorquartal", "on last quarter"), months[9..].Sum()),
            HomePeriod.Year => (T("Umsatz 2026", "Revenue 2026"), T("zum Vorjahr", "on last year"), months.Sum()),
            _ => (T("Umsatz Dezember", "Revenue December"), T("zum Vormonat", "on last month"), months[11]),
        };
        string[] names = ["Jan", "Feb", T("Mär", "Mar"), "Apr", T("Mai", "May"), "Jun", "Jul", "Aug", "Sep", T("Okt", "Oct"), "Nov", T("Dez", "Dec")];
        return
        [
            new("invoicing.revenue", TileKind.Kpi, name) { Icon = "chart-column", Href = "/reports", Kpi = new KpiTile(Money(revenue), T("+12,4 %", "+12.4 %"), TileTone.Ok, before) },
            new("invoicing.open", TileKind.Kpi, T("Offene Forderungen", "Outstanding")) { Icon = "currency", Href = "/invoicing/Invoices", Kpi = new KpiTile(Money(17384.50m), Note: Money(4210), Pill: T("3 überfällig", "3 overdue"), PillTone: TileTone.Error) },
            new("sales.openQuotes", TileKind.Kpi, T("Offene Angebote", "Open quotes")) { Icon = "file-text", Href = "/sales/Quotes", Kpi = new KpiTile(Money(31750), Note: T("7 Angebote · 2 laufen diese Woche ab", "7 quotes · 2 expire this week")) },
            new("stock.value", TileKind.Kpi, T("Lagerwert", "Stock value")) { Icon = "box", Href = "/stock", Kpi = new KpiTile(Money(126480), Pill: T("5 unter Meldebestand", "5 below reorder level"), PillTone: TileTone.Warn) },
            new("reports.revenue", TileKind.Chart, T("Umsatz netto", "Net revenue"))
            {
                Icon = "chart-bar", Href = "/reports", MoreText = T("Auswertungen", "Reports"), Size = TileSize.Wide,
                Chart = new ChartTile(ChartType.Bar, names, [new ChartSeries("2026", months, [.. months.Select(Money)])]) { Partial = 11 },
            },
            new("kernel.todos", TileKind.Todos, T("Zu erledigen", "To do")) { Icon = "list-checks", Href = "/Todos", MoreText = T("Alle Aufgaben", "All tasks"), Size = TileSize.Wide, Todos = new TodoTile(open) },
            new("invoicing.latest", TileKind.List, T("Letzte Belege", "Latest documents"))
            {
                Icon = "file-text", Href = "/invoicing/Invoices", MoreText = T("Alle Belege", "All documents"), Size = TileSize.Wide,
                List = new ListTile(
                    [new(T("Nummer", "Number")), new(T("Kunde", "Customer")), new(T("Betrag", "Amount"), IsNumber: true)],
                    [.. new ListRow[]
                    {
                        new(["RE-2026-0431", "Hotel Hafenblick KG", Money(3867.50m)], "/Open/invoicing.invoice/0198c1a0-0000-7000-8000-000000000431", T("Versendet", "Sent"), TileTone.Info),
                        new(["AU-2026-0297", "Thomas Brandt", Money(1249)], "/Open/sales.order/0198c1a0-0000-7000-8000-000000000297", T("Bestätigt", "Confirmed"), TileTone.Accent),
                        new(["RE-2026-0430", "Studio Nordlicht", Money(892.50m)], "/Open/invoicing.invoice/0198c1a0-0000-7000-8000-000000000430", T("Bezahlt", "Paid"), TileTone.Ok),
                        new(["AN-2026-0193", "Café Elbblick", Money(6480)], "/Open/sales.quote/0198c1a0-0000-7000-8000-000000000193", T("Entwurf", "Draft")),
                        new(["GS-2026-0012", "Praxis Dr. Albers", Money(-238)], "/Open/invoicing.creditNote/0198c1a0-0000-7000-8000-000000000012", T("Gutschrift", "Credit note"), TileTone.Info),
                    }.Where(row => sells || row.Href!.Contains("/invoicing.", StringComparison.Ordinal))]),
            },
            new("stock.low", TileKind.Meter, T("Unter Meldebestand", "Below reorder level"))
            {
                Icon = "box", Href = "/stock/Reorder", MoreText = T("Nachbestellen", "Reorder"), Size = TileSize.Wide,
                Meter = new MeterTile(
                [
                    new(T("Lautsprecherkabel 2×2,5 mm² (50 m)", "Speaker cable 2×2.5 mm² (50 m)"), T("Hauptlager", "Main store"), 2, 10, TileTone.Error, "2 / 10"),
                    new(T("Phono-Vorverstärker PV-20", "Phono preamplifier PV-20"), T("Hauptlager", "Main store"), 2, 5, TileTone.Warn, "2 / 5"),
                    new(T("Plattenspieler-Riemen Typ B", "Turntable belt type B"), T("Werkstatt", "Workshop"), 10, 20, TileTone.Warn, "10 / 20"),
                    new(T("Netzleiste 8-fach", "Power strip, 8 sockets"), T("Hauptlager", "Main store"), 4, 6, TileTone.Ok, "4 / 6"),
                ]),
            },
        ];
    }

    private static IEnumerable<SearchGroupDto> Known()
    {
        static SearchGroupDto Group(string type, string title, string icon, params (int Number, string Title, string Subtitle)[] records) => new(type, title, icon,
        [
            .. records.Select(record => (Id: new Guid($"0198c1a0-0000-7000-8000-{record.Number:000000000000}"), record.Title, record.Subtitle))
                .Select(record => new RecordSummaryDto(new RecordRef(type, record.Id), record.Title, record.Subtitle, icon, $"/Open/{type}/{record.Id}")),
        ]);
        yield return Group("contacts.contact", T("Kontakte", "Contacts"), "users",
            (11, "Studio Nordlicht", "K-00011 · Hamburg"), (12, "Café Elbblick", "K-00012 · Hamburg"), (13, "Hotel Hafenblick KG", "K-00013 · Kiel"), (14, T("Nordwind Akustik GmbH", "Nordwind Acoustics Ltd"), "K-00014 · Flensburg"));
        yield return Group("sales.quote", T("Angebote", "Quotes"), "file-text",
            (188, "AN-2026-0188", $"Café Elbblick · {Money(6480)}"), (191, "AN-2026-0191", $"{T("Nordwind Akustik GmbH", "Nordwind Acoustics Ltd")} · {Money(2310)}"));
        yield return Group("sales.order", T("Aufträge", "Orders"), "clipboard", (297, "AU-2026-0297", $"Thomas Brandt · {Money(1249)}"));
        yield return Group("invoicing.invoice", T("Rechnungen", "Invoices"), "currency",
            (412, "RE-2026-0412", $"Studio Nordlicht · {Money(1904)}"), (430, "RE-2026-0430", $"Studio Nordlicht · {Money(892.50m)}"), (431, "RE-2026-0431", $"Hotel Hafenblick KG · {Money(3867.50m)}"));
        yield return Group("items.item", T("Artikel", "Items"), "tag",
            (521, T("Plattenspieler Nordic One", "Turntable Nordic One"), $"A-10521 · {Money(899)}"), (522, T("Phono-Vorverstärker PV-20", "Phono preamplifier PV-20"), $"A-10522 · {Money(149)}"));
    }
}
