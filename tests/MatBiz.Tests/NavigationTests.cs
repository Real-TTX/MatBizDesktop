using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Modules;
using MatBiz.Contracts.Shell;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Tests;

/// <summary>The menu at the left as data: from the server's menu, and without one from the modules of <c>me</c>. No window, no browser.</summary>
public sealed class NavigationTests : IDisposable
{
    private readonly TestData _data = new();

    /// <summary>The groups as the package asks for them.</summary>
    private static readonly string[] Groups =
    [
        "Verkauf: Kunden, Angebote, Aufträge, Lieferscheine, Rechnungen",
        "Ware: Artikel, Lager, Einkauf, Vertriebskanäle",
        "Finanzen: Zahlungen, Steuer, Auswertungen",
    ];

    /// <summary>What a server writes: three groups, an administration that stays in the browser, counts as text.</summary>
    private const string Answer = """
        {
          "top": [
            {"key":"today","title":"Heute","href":"/","icon":"home","moduleId":"kernel","badge":null,"children":[],"also":[]},
            {"key":"todos","title":"Aufgaben","href":"/Todos","icon":"list-checks","moduleId":"kernel","badge":{"text":"4","tone":"Warn","label":"fällig"},"children":[],"also":[]}
          ],
          "groups": [
            {"area":"Sales","title":"Verkauf","items":[
              {"key":"contacts.Menu.Customers","title":"Kunden","href":"/contacts?role=customer","icon":"users","moduleId":"contacts","badge":null,"children":[],"also":["/contacts"]},
              {"key":"sales.Menu.Quotes","title":"Angebote","href":"/sales/Quotes","icon":"file-text","moduleId":"sales","badge":{"text":"7","tone":"Accent","label":"7 offen"},"children":[],"also":[]},
              {"key":"sales.Menu.Orders","title":"Aufträge","href":"/sales/Orders","icon":"clipboard","moduleId":"sales","badge":null,"children":[],"also":[]},
              {"key":"sales.Menu.Deliveries","title":"Lieferscheine","href":"/sales/Deliveries","icon":"route","moduleId":"sales","badge":null,"children":[],"also":[]},
              {"key":"invoicing.Menu.Invoices","title":"Rechnungen","href":"/invoicing/Invoices","icon":"currency","moduleId":"invoicing","badge":{"text":"3","tone":"Error","label":"3 überfällig"},"children":[],"also":[]}]},
            {"area":"Goods","title":"Ware","items":[
              {"key":"items.Menu.Items","title":"Artikel","href":"/items","icon":"tag","moduleId":"items","badge":null,"children":[],"also":[]},
              {"key":"stock.Menu.Stock","title":"Lager","href":"/stock","icon":"box","moduleId":"stock","badge":null,"children":[],"also":[]},
              {"key":"purchasing.Menu.Orders","title":"Einkauf","href":"/purchasing","icon":"export","moduleId":"purchasing","badge":null,"children":[],"also":[]},
              {"key":"channels.Menu.Channels","title":"Vertriebskanäle","href":"/channels","icon":"store","moduleId":"channels","badge":null,"children":[],"also":[]}]},
            {"area":"Finance","title":"Finanzen","items":[
              {"key":"payments.Menu.Payments","title":"Zahlungen","href":"/payments/Payments","icon":"dollar","moduleId":"payments","badge":null,"children":[],"also":[]},
              {"key":"tax.Module.Name","title":"Steuer","href":"/tax","icon":"percent","moduleId":"tax","badge":null,"children":[],"also":[]},
              {"key":"reports.Module.Name","title":"Auswertungen","href":"/reports","icon":"bar-chart","moduleId":"reports","badge":null,"children":[],"also":[]}]}
          ],
          "manage": [{"key":"settings","title":"Einstellungen","href":"/Settings","icon":"settings","moduleId":"kernel","badge":null,"children":[],"also":[]}]
        }
        """;

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_sidebar_shows_exactly_the_enabled_modules_in_their_groups()
    {
        var model = NavModel.Build(SampleCompany.Me(), Menu());
        Assert.Equal(["Heute", "Aufgaben", "Suche"], model.Top.Select(entry => entry.Label));
        Assert.Equal(Groups, GroupsOf(model));
        Assert.DoesNotContain(model.Entries, entry => entry.WebHref == "/Settings"); // what the web calls administration stays there

        // the counts and what they mean
        Assert.Equal((4, MenuBadgeTone.Warn, "4 fällig"), CountOf(model.Find("todos")!));
        Assert.Equal((7, MenuBadgeTone.Accent, "7 offen"), CountOf(model.Find("sales.Menu.Quotes")!));
        Assert.Equal((3, MenuBadgeTone.Error, "3 überfällig"), CountOf(model.Find("invoicing.Menu.Invoices")!));
        Assert.Null(model.Find("items.Menu.Items")!.Badge);

        // the pictures show the same menu
        Assert.Equal(Groups, GroupsOf(NavModel.Build(SampleCompany.Me(), SampleCompany.Menu())));
    }

    [Fact]
    public void Without_the_menu_endpoint_the_modules_of_me_build_the_same_sidebar()
    {
        var asked = NavModel.Build(SampleCompany.Me(), Menu());
        var built = NavModel.Build(SampleCompany.Me(), menu: null);
        Assert.Equal(["Heute", "Suche"], built.Top.Select(entry => entry.Label)); // "Aufgaben" stands there only when a server names it
        Assert.Equal(Groups, GroupsOf(built));

        // the same keys, icons and addresses: a page is registered once for both ways
        Assert.Equal(asked.Groups.SelectMany(group => group.Items).Select(entry => (entry.Key, entry.ModuleId, entry.Area, entry.Icon, entry.WebHref)),
            built.Groups.SelectMany(group => group.Items).Select(entry => (entry.Key, entry.ModuleId, entry.Area, entry.Icon, entry.WebHref)));

        // a module this client has never heard of has an entry with the server's name; one of an unknown area stands with the operations
        var me = SampleCompany.Me() with { Modules = [new MeModuleDto("rental", "Verleih", "goods", "calendar", 50), new MeModuleDto("space", "Raumfahrt", "orbit", "star", 1)], Rights = [] };
        Assert.Equal(["Ware: Verleih", "Betrieb: Raumfahrt"], GroupsOf(NavModel.Build(me, null)));
        Assert.Equal(("rental", "/rental", "calendar"), NavModel.Build(me, null).Find("rental") is { } rental ? (rental.Key, rental.WebHref, rental.Icon) : default);
    }

    [Fact]
    public void A_module_that_is_off_has_no_entry_and_an_empty_group_no_title()
    {
        // the menu is the answer of a moment before: the modules of me decide
        var me = SampleCompany.Me(null, ["contacts", "items", "stock"]);
        foreach (var menu in new[] { Menu(), null })
        {
            var model = NavModel.Build(me, menu);
            Assert.Equal(["Verkauf: Kunden", "Ware: Artikel, Lager"], GroupsOf(model));
        }

        // without the menu the client looks at the rights itself
        var some = SampleCompany.Me() with { Rights = ["contacts.read", "sales.orders.read"] };
        Assert.Equal(["Verkauf: Kunden, Aufträge", "Ware: Vertriebskanäle"], GroupsOf(NavModel.Build(some, null)));

        // no company, no server: only the first page
        Assert.Equal(["Heute"], NavModel.Build(SampleCompany.Me() with { Company = null, Modules = [] }, Menu()).Entries.Select(entry => entry.Label));
        Assert.Equal(["Heute"], NavModel.Build(null, null).Entries.Select(entry => entry.Label));
    }

    [Fact]
    public void A_module_without_a_page_in_the_client_opens_in_the_browser()
    {
        Session.OpenSample();
        var model = NavModel.Build(SampleCompany.Me(), Menu(), key => key == "contacts.Menu.Customers");
        Assert.Equal(["today", "search", "contacts.Menu.Customers"], model.Entries.Where(entry => !entry.OpensInBrowser).Select(entry => entry.Key));
        Assert.Equal(InCompany("/invoicing/Invoices"), ShellService.WebUrlOf(model.Find("invoicing.Menu.Invoices")!));
        Assert.Equal(InCompany("/Todos"), ShellService.WebUrlOf(model.Find("todos")!));
        Assert.Equal(InCompany("/stock"), ShellService.WebUrlOf(model.Find("stock.Menu.Stock")! with { WebHref = null })); // the start page of its module

        // a record, whatever its page is
        var id = new Guid("0198c1a0-0000-7000-8000-000000000431");
        Assert.Equal(InCompany("/Open/invoicing.invoice/0198c1a0-0000-7000-8000-000000000431"), ShellService.WebUrlOf("invoicing.invoice", id));

        // the address of the page is one value, whatever stands in it
        Assert.Equal($"{SampleCompany.ServerUrl}/Company/Open/{SampleCompany.Id:D}?returnUrl=%2Fcontacts%3Frole%3Dcustomer%26q%3Da%2520b", ShellService.WebUrlOf("/contacts?role=customer&q=a%20b"));

        // the person of the sample company has two: the browser may work in the other one
        static string InCompany(string path) => $"{SampleCompany.ServerUrl}/Company/Open/{SampleCompany.Id:D}?returnUrl={Uri.EscapeDataString(path)}";
    }

    [Theory]
    [InlineData("https://evil.example.com/")]
    [InlineData("//evil.example.com/")]
    [InlineData("/\\evil.example.com/")]
    [InlineData("@evil.example.com/")]
    [InlineData(".evil.example.com/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows")]
    [InlineData("/stock\r\nX: y")]
    [InlineData("")]
    [InlineData(null)]
    public void An_address_of_the_server_never_leads_somewhere_else(string? href)
    {
        Session.OpenSample();
        Assert.Null(ShellService.WebUrlOf(href));
    }

    [Fact]
    public void Without_a_server_there_is_no_address() => Assert.Null(ShellService.WebUrlOf("/stock"));

    [Fact]
    public void A_menu_of_another_server_does_not_break_the_sidebar()
    {
        MenuItemDto Item(string key, string title, string module, string? icon = "box", MenuBadgeDto? badge = null, params MenuItemDto[] children) => new(key, title, "/" + key, icon, module, badge, children, []);
        var menu = new MenuDto(null!,
        [
            new MenuGroupDto(ModuleArea.Goods, "", [
                Item("stock", "Lager", "stock", "box", null, Item("stock.a", "Bestand", "stock", null, new MenuBadgeDto("99+", MenuBadgeTone.Plain, null)), Item("stock.b", "Inventuren", "stock", "calendar", new MenuBadgeDto("", MenuBadgeTone.Info, "Neues"))),
                Item("stock.a", "Noch einmal", "stock"), Item("today", "Falsch", "stock"), Item("", "Ohne Schlüssel", "stock"), Item("stock.c", " ", "stock"), Item("tax.x", "Aus", "nowhere"),
            ]),
            new MenuGroupDto((ModuleArea)42, "Neuland", [Item("reports.x", "Karten", "reports", null)]),
            new MenuGroupDto(ModuleArea.Finance, "Finanzen", null!),
        ], null!);
        var model = NavModel.Build(SampleCompany.Me(), menu);
        Assert.Equal(["Ware: Bestand, Inventuren", "Neuland: Karten"], GroupsOf(model)); // one level, each key once, a group without a title has the one of its area
        Assert.Equal(["box", "calendar"], model.Groups[0].Items.Select(entry => entry.Icon)); // a page below another one has its icon
        Assert.Equal(100, model.Find("stock.a")!.Badge!()); // more than 99 stays more than 99
        Assert.Null(model.Find("stock.b")!.Badge); // a dot has no number
        Assert.Equal(["Heute", "Suche"], model.Top.Select(entry => entry.Label));
    }

    [Fact]
    public void An_address_leads_to_the_entry_it_belongs_to()
    {
        var model = NavModel.Build(SampleCompany.Me(), Menu());
        Assert.Equal("invoicing.Menu.Invoices", model.EntryOf("/invoicing/Invoices")?.Key);
        Assert.Equal("invoicing.Menu.Invoices", model.EntryOf("/invoicing/invoices/?state=overdue")?.Key);
        Assert.Equal("contacts.Menu.Customers", model.EntryOf("/contacts?role=customer")?.Key);
        Assert.Equal("today", model.EntryOf("/")?.Key);
        Assert.Null(model.EntryOf("/invoicing/Invoices/View/1"));
        Assert.Null(model.EntryOf(null));
    }

    private static MenuDto Menu() => JsonSerializer.Deserialize(Answer, ShellJson.Default.MenuDto)!;

    private static IEnumerable<string> GroupsOf(NavModel model) => model.Groups.Select(group => $"{group.Title}: {string.Join(", ", group.Items.Select(entry => entry.Label))}");

    private static (int?, MenuBadgeTone, string?) CountOf(NavEntry entry) => (entry.Badge!(), entry.BadgeTone, entry.BadgeName);
}
