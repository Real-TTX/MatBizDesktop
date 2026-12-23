using MatBiz.Contracts.Client;
using MatBiz.Contracts.Devices;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// The sample company of MatBiz, „Klangwerk HiFi GmbH“, as its server would answer: the pictures of docs/images, the self test and the tests show it. The packages of the modules add their
/// records here.
/// </summary>
internal static class SampleCompany
{
    public const string ServerUrl = "https://erp.klangwerk.example";

    public const string Name = "Klangwerk HiFi GmbH";

    /// <summary>The second company of the same person, in Austria, with fewer modules.</summary>
    public const string OtherName = "Alpenklang Handels GmbH";

    public static readonly Guid Id = new("0198c1a0-0000-7000-8000-000000000001");

    public static readonly Guid OtherId = new("0198c1a0-0000-7000-8000-000000000002");

    private static readonly Guid PersonId = new("0198c1a0-0000-7000-8000-0000000000a1");

    private static readonly Guid DeviceId = new("0198c1a0-0000-7000-8000-0000000000d1");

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
    public static MeDto Me(Guid? company = null)
    {
        var isOther = company == OtherId;
        MeModuleDto[] modules =
        [
            new("contacts", T("Kontakte", "Contacts"), "sales", "users", 10),
            new("items", T("Artikel & Leistungen", "Items & services"), "goods", "tag", 20),
            new("sales", T("Angebote & Aufträge", "Quotes & orders"), "sales", "clipboard", 30),
            .. isOther ? Array.Empty<MeModuleDto>() : [new("documents", T("Dokumente", "Documents"), "operations", "folder", 100)],
        ];
        return new MeDto(
            new MePersonDto(PersonId, "Anna Beispiel", "anna@klangwerk.example", CoreLanguage.IsGerman ? "de" : "en", "Europe/Berlin"),
            new MeDeviceDto(DeviceId, DeviceClients.Desktop, AppInfo.MachineName),
            new MeServerDto("MatBiz", "0.1.0", AppClock.UtcNow),
            [new MeCompanyChoiceDto(Id, Name), new MeCompanyChoiceDto(OtherId, OtherName)],
            isOther ? new MeCompanyDto(OtherId, OtherName, "AT", "EUR") : new MeCompanyDto(Id, Name, "DE", "EUR"),
            [.. modules.SelectMany(module => isOther ? new[] { module.Id + ".read" } : [module.Id + ".read", module.Id + ".write"])],
            modules,
            isOther ? [] : ["documents.filing"]);
    }
}
