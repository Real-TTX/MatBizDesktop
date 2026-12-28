using System.Globalization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Modules;
using MatBiz.Contracts.Shell;

namespace MatBiz.Core.Business;

/// <summary>The keys of the entries that belong to no module.</summary>
public static class NavKeys
{
    /// <summary>"Heute", the first page; the server calls it the same.</summary>
    public const string Today = "today";

    /// <summary>"Aufgaben": the server's page of the points; there only when its menu names it.</summary>
    public const string Todos = "todos";

    /// <summary>"Suche".</summary>
    public const string Search = "search";

    /// <summary>"Verbindungen", below the line.</summary>
    public const string Connections = "connections";

    /// <summary>"Einstellungen" of this computer, below the line.</summary>
    public const string Settings = "settings";

    /// <summary>The drafts that wait for the server, behind a row at the foot of the menu; it has no entry.</summary>
    public const string Outbox = "outbox";

    /// <summary>The page behind the version; it has no entry.</summary>
    public const string About = "about";
}

/// <summary>One entry of the menu at the left.</summary>
/// <param name="Key">What stays the same between two answers: <c>MenuItemDto.Key</c>, or the one of <see cref="ClientModules"/> (they are the same).</param>
/// <param name="ModuleId">The module it belongs to; <c>kernel</c> for one of the server itself.</param>
/// <param name="Area">The group; null for the entries above the groups.</param>
/// <param name="Label">The word that is read, in the language of the server's account when the server sent it.</param>
/// <param name="Icon">An icon of the sprite.</param>
/// <param name="Right">The right the entry needs; null when the server decided it already.</param>
/// <param name="Order">Its place in the group.</param>
/// <param name="WebHref">Its page at the server (a local path).</param>
public sealed record NavEntry(string Key, string ModuleId, ModuleArea? Area, string Label, string Icon, string? Right, int Order, string? WebHref)
{
    /// <summary>This client has no page for it: the default browser opens <see cref="WebHref"/>.</summary>
    public bool OpensInBrowser { get; init; }

    /// <summary>The count at the entry, asked whenever the menu is drawn or records changed; null, or an answer of null or 0, shows none.</summary>
    public Func<int?>? Badge { get; init; }

    /// <summary>What the count means: a warning and an error are tinted, every other tone is quiet.</summary>
    public MenuBadgeTone BadgeTone { get; init; } = MenuBadgeTone.Plain;

    /// <summary>The count in words, for a screen reader and the tooltip of the rail ("3 überfällig"); null reads the number.</summary>
    public string? BadgeName { get; init; }
}

/// <summary>A group of the menu: an area with a title and at least one entry.</summary>
public sealed record NavGroup(ModuleArea Area, string Title, IReadOnlyList<NavEntry> Items);

/// <summary>
/// The menu at the left as data: what the open company has switched on and the person may use. It comes from the server's menu (<c>GET menu</c>); a server without one, or one that is away, gives
/// way to the modules of <c>GET me</c> and the table <see cref="ClientModules"/>. Pure logic, the window draws it.
/// </summary>
public sealed record NavModel(IReadOnlyList<NavEntry> Top, IReadOnlyList<NavGroup> Groups)
{
    private const string Kernel = "kernel";

    /// <summary>Every entry in the order of the menu.</summary>
    public IEnumerable<NavEntry> Entries => Top.Concat(Groups.SelectMany(group => group.Items));

    public NavEntry? Find(string? key) => Entries.FirstOrDefault(entry => entry.Key == key);

    /// <summary>
    /// The entry a page of the server belongs to (<c>/invoicing/Invoices</c>): the one with this very address, or else the one with this path. Null: no entry leads there.
    /// </summary>
    public NavEntry? EntryOf(string? href)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }

        return Entries.FirstOrDefault(entry => string.Equals(entry.WebHref, href, StringComparison.OrdinalIgnoreCase))
            ?? Entries.FirstOrDefault(entry => entry.WebHref is { } own && string.Equals(PathOf(own), PathOf(href), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The menu of the open company. An entry of a module shows only while the module is in <paramref name="me"/>: the menu may be the answer of a moment before.
    /// </summary>
    /// <param name="me">Who is signed in and what they may use; null without a connection.</param>
    /// <param name="menu">The server's menu; null when it has none or did not answer.</param>
    /// <param name="hasPage">Whether this client has a page for a key; the entries without one open in the browser.</param>
    public static NavModel Build(MeDto? me, MenuDto? menu, Func<string, bool>? hasPage = null)
    {
        var today = new NavEntry(NavKeys.Today, Kernel, null, T("Heute", "Today"), "home", null, 0, "/");
        if (me?.Company is null)
        {
            return new NavModel([today], []);
        }

        // a key stands once: the window finds its page by it
        var keys = new HashSet<string>(StringComparer.Ordinal) { NavKeys.Today, NavKeys.Search, NavKeys.Connections, NavKeys.Settings, NavKeys.About };
        var modules = me.Modules.Select(module => module.Id).Append(Kernel).ToHashSet(StringComparer.Ordinal);

        List<NavEntry> Shown(IEnumerable<NavEntry> entries) =>
        [
            .. entries.Where(entry => modules.Contains(entry.ModuleId) && !string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Label) && keys.Add(entry.Key))
                .Select(entry => entry with { OpensInBrowser = hasPage?.Invoke(entry.Key) != true }),
        ];

        var top = Shown(EntriesOf(menu?.Top, null));
        var search = new NavEntry(NavKeys.Search, Kernel, null, T("Suche", "Search"), "search", null, int.MaxValue, "/Search");
        var groups = menu is null
            ? ClientModules.EntriesOf(me).GroupBy(entry => entry.Area ?? ModuleArea.Operations).OrderBy(group => group.Key).Select(group => new NavGroup(group.Key, TitleOf(group.Key), Shown(group)))
            : (menu.Groups ?? []).Select(group => new NavGroup(group.Area, string.IsNullOrWhiteSpace(group.Title) ? TitleOf(group.Area) : group.Title, Shown(EntriesOf(group.Items, group.Area))));
        return new NavModel([today, .. top, search], [.. groups.Where(group => group.Items.Count > 0)]);
    }

    public static string TitleOf(ModuleArea area) => area switch
    {
        ModuleArea.Sales => T("Verkauf", "Sales"),
        ModuleArea.Goods => T("Ware", "Goods"),
        ModuleArea.Finance => T("Finanzen", "Finance"),
        _ => T("Betrieb", "Operations"),
    };

    /// <summary>The entries of a part of the server's menu. The menu here has one level: the parent of a submenu gives way to the pages below it.</summary>
    private static IEnumerable<NavEntry> EntriesOf(IReadOnlyList<MenuItemDto>? items, ModuleArea? area) =>
        (items ?? []).SelectMany(item => item.Children is { Count: > 0 } children ? children.Select(child => child with { Icon = child.Icon ?? item.Icon }) : [item])
        .Select((item, at) => new NavEntry(item.Key, item.ModuleId, area, item.Title, item.Icon ?? "", null, at, item.Href)
        {
            Badge = CountOf(item.Badge) is { } count ? () => count : null,
            BadgeTone = item.Badge?.Tone ?? MenuBadgeTone.Plain,
            BadgeName = NameOf(item.Badge),
        });

    /// <summary>The number of a badge; "99+" is one more than 99, which reads the same. A dot has none.</summary>
    private static int? CountOf(MenuBadgeDto? badge) =>
        badge?.Text is { Length: > 0 } text && int.TryParse(text.TrimEnd('+'), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? (text.EndsWith('+') ? count + 1 : count) : null;

    /// <summary>The modules word it differently: "3 überfällig" or only "fällig".</summary>
    private static string? NameOf(MenuBadgeDto? badge) => badge switch
    {
        null => null,
        { Label: not { Length: > 0 } } => badge.Text,
        _ when badge.Label.Any(char.IsAsciiDigit) => badge.Label,
        _ => $"{badge.Text} {badge.Label}",
    };

    private static string PathOf(string href) => href.Split('?', '#')[0].TrimEnd('/');
}

/// <summary>
/// What a module looks like in the menu while the server's own menu is not there. The keys are the ones of the server's menu, so a page is registered once for both ways.
/// </summary>
public static class ClientModules
{
    /// <summary>The entries of the modules a person may use, area by area. A module this client does not know has one entry with the server's name, which leads to its start page.</summary>
    public static IEnumerable<NavEntry> EntriesOf(MeDto me)
    {
        ArgumentNullException.ThrowIfNull(me);
        var order = 0;
        foreach (var module in me.Modules.OrderBy(module => AreaOf(module.Area)).ThenBy(module => module.Order).ThenBy(module => module.Id, StringComparer.Ordinal))
        {
            var known = Of(module.Id);
            foreach (var row in known.Count > 0 ? known : [new Row(module.Id, module.Name, module.Icon, null, "/" + module.Id)])
            {
                if (row.Right is null || me.Rights.Contains(row.Right))
                {
                    yield return new NavEntry(row.Key, module.Id, AreaOf(module.Area), row.Label, row.Icon, row.Right, order++, row.Href);
                }
            }
        }
    }

    /// <summary>The word of an entry without the server; null for a key this client does not know.</summary>
    public static string? LabelOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Of(key.Split('.')[0]).FirstOrDefault(row => row.Key == key)?.Label;
    }

    private static ModuleArea AreaOf(string area) => Enum.TryParse<ModuleArea>(area, ignoreCase: true, out var known) && Enum.IsDefined(known) ? known : ModuleArea.Operations;

    private static IReadOnlyList<Row> Of(string module) => module switch
    {
        ModuleIds.Contacts => [new("contacts.Menu.Customers", T("Kunden", "Customers"), "users", "contacts.read", "/contacts?role=customer")],
        ModuleIds.Sales =>
        [
            new("sales.Menu.Quotes", T("Angebote", "Quotes"), "file-text", "sales.quotes.read", "/sales/Quotes"),
            new("sales.Menu.Orders", T("Aufträge", "Orders"), "clipboard", "sales.orders.read", "/sales/Orders"),
            new("sales.Menu.Deliveries", T("Lieferscheine", "Delivery notes"), "route", "sales.deliveries.read", "/sales/Deliveries"),
        ],
        ModuleIds.Invoicing => [new("invoicing.Menu.Invoices", T("Rechnungen", "Invoices"), "currency", "invoicing.read", "/invoicing/Invoices")],
        ModuleIds.Items => [new("items.Menu.Items", T("Artikel", "Items"), "tag", "items.read", "/items")],
        ModuleIds.Stock => [new("stock.Menu.Stock", T("Lager", "Stock"), "box", "stock.read", "/stock")],
        ModuleIds.Purchasing => [new("purchasing.Menu.Orders", T("Einkauf", "Purchasing"), "export", "purchasing.read", "/purchasing")],
        ModuleIds.Channels => [new("channels.Menu.Channels", T("Vertriebskanäle", "Sales channels"), "store", null, "/channels")],
        ModuleIds.Payments => [new("payments.Menu.Payments", T("Zahlungen", "Payments"), "dollar", "payments.read", "/payments/Payments")],
        ModuleIds.Tax => [new("tax.Module.Name", T("Steuer", "Tax"), "percent", "tax.read", "/tax")],
        ModuleIds.Reports => [new("reports.Module.Name", T("Auswertungen", "Reports"), "bar-chart", "reports.read", "/reports")],
        _ => [],
    };

    private sealed record Row(string Key, string Label, string Icon, string? Right, string Href);
}
