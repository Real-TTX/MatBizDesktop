using MatBiz.Contracts.Client;
using MatBiz.Contracts.Devices;
using MatBiz.Contracts.Items;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// The sample company of MatBiz, „Klangwerk HiFi GmbH“, as its server would answer: the pictures of docs/images, the self test and the tests show it. The packages of the modules add their
/// records here.
/// </summary>
internal static partial class SampleCompany
{
    public const string ServerUrl = "https://erp.klangwerk.example";

    public const string Name = "Klangwerk HiFi GmbH";

    /// <summary>The second company of the same person, in Austria, with fewer modules.</summary>
    public const string OtherName = "Alpenklang Handels GmbH";

    public static readonly Guid Id = new("0198c1a0-0000-7000-8000-000000000001");

    public static readonly Guid OtherId = new("0198c1a0-0000-7000-8000-000000000002");

    private static readonly Guid PersonId = new("0198c1a0-0000-7000-8000-0000000000a1");

    private static readonly Guid DeviceId = new("0198c1a0-0000-7000-8000-0000000000d1");

    /// <summary>The person at MatCloud, without a key.</summary>
    public static CloudAccount Cloud => new() { ServerUrl = CloudService.DefaultServer, UserName = "anna@klangwerk.example", DisplayName = "Anna Beispiel", CheckedAt = AppClock.UtcNow, KeyId = Guid.Empty };

    /// <summary>The servers of the person's other computers.</summary>
    public static IReadOnlyList<OfferedServer> OfferedServers =>
    [
        new(new Guid("0198c1a0-0000-7000-8000-0000000000e1"), "https://biz.alpenklang.example", "MatBiz", OtherId, OtherName),
        new(new Guid("0198c1a0-0000-7000-8000-0000000000e2"), "https://verein.example.org", "MatBiz", null, "Musikverein Seeblick e. V."),
    ];

    /// <summary>The connection of the sample: open, answered, without a key.</summary>
    public static Connection Connection => new()
    {
        Id = new Guid("0198c1a0-0000-7000-8000-0000000000c1"),
        ServerUrl = ServerUrl,
        ServerName = "MatBiz",
        AccountName = "anna@klangwerk.example",
        AccountId = PersonId,
        CompanyId = Id,
        CompanyName = Name,
        IsOpen = true,
        KeyId = Guid.Empty,
    };

    /// <summary>The answer of <c>GET me</c> in a company; without one the server takes the last one, here Klangwerk.</summary>
    /// <param name="company">The company.</param>
    /// <param name="only">The modules that are on; null: the ones of the company.</param>
    public static MeDto Me(Guid? company = null, IReadOnlyCollection<string>? only = null)
    {
        var isOther = company == OtherId;
        MeModuleDto[] modules =
        [
            .. new MeModuleDto[]
            {
                new("contacts", T("Kontakte", "Contacts"), "sales", "users", 10),
                new("sales", T("Angebote & Aufträge", "Quotes & orders"), "sales", "clipboard", 20),
                new("invoicing", T("Rechnungen", "Invoices"), "sales", "currency", 30),
                new("items", T("Artikel & Leistungen", "Items & services"), "goods", "tag", 20),
                new("stock", T("Lager", "Stock"), "goods", "box", 30),
                new("purchasing", T("Einkauf", "Purchasing"), "goods", "export", 35),
                new("channels", T("Vertriebskanäle", "Sales channels"), "goods", "store", 40),
                new("payments", T("Zahlungen & Mahnwesen", "Payments & dunning"), "finance", "dollar", 10),
                new("tax", T("Steuer", "Tax"), "finance", "percent", 20),
                new("reports", T("Auswertungen", "Reports"), "finance", "bar-chart", 30),
            }.Where(module => only?.Contains(module.Id) ?? (!isOther || module.Id is "contacts" or "sales" or "items")),
        ];
        return new MeDto(
            new MePersonDto(PersonId, "Anna Beispiel", "anna@klangwerk.example", CoreLanguage.IsGerman ? "de" : "en", "Europe/Berlin"),
            new MeDeviceDto(DeviceId, DeviceClients.Desktop, AppInfo.MachineName),
            new MeServerDto("MatBiz", "0.1.0", AppClock.UtcNow),
            [new MeCompanyChoiceDto(Id, Name), new MeCompanyChoiceDto(OtherId, OtherName)],
            isOther ? new MeCompanyDto(OtherId, OtherName, "AT", "EUR") : new MeCompanyDto(Id, Name, "DE", "EUR"),
            [
                .. modules.SelectMany(module => module.Id == "sales" ? new[] { "sales.quotes", "sales.orders", "sales.deliveries" } : [module.Id]).SelectMany(area => isOther ? new[] { area + ".read" } : [area + ".read", area + ".write"]),
                .. modules.Where(module => !isOther && module.Id is ("contacts" or "items")).Select(module => module.Id + ".delete"),
                .. modules.Where(module => !isOther && module.Id == "items").Select(_ => ItemRights.PurchasePrices),
                .. modules.Where(module => !isOther).SelectMany(module => module.Id switch { "stock" => new[] { "stock.book", "stock.manage" }, "purchasing" => ["purchasing.delete", "purchasing.receive", "purchasing.conditions", "purchasing.invoices.read", "purchasing.invoices.write"], _ => [] }),
                .. modules.Where(module => !isOther && module.Id is "sales" or "invoicing").SelectMany(module => module.Id == "sales" ? new[] { "sales.quotes.issue", "sales.orders.issue", "sales.deliveries.issue" } : ["invoicing.issue"]),
            ],
            modules,
            modules.Any(module => module.Id == "purchasing") ? ["purchasing.orders"] : []);
    }
}
