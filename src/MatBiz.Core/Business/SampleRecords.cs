using System.Text.Json;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Fields;
using MatBiz.Contracts.Items;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>The contacts and items of the sample company with what lies below them, and what its forms offer: value lists, categories, fields of its own.</summary>
internal static partial class SampleCompany
{
    public const int Nordlicht = 11;
    public const int Hafenblick = 13;
    public const int Petersen = 17;
    public const int Turntable = 44;
    public const int Preamplifier = 87;

    private static readonly DateTime Made = new(2026, 3, 2, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>The id of a record by its number.</summary>
    public static Guid IdOf(int number) => new($"0198c1a0-0000-7000-8000-{number:000000000000}");

    private static int NumberOf(Guid id) => int.Parse(id.ToString("D")[24..], System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Every record a client can keep, by its kind.</summary>
    public static IEnumerable<(string Type, Guid Id, object Record)> Records() =>
        Contacts().Select(contact => (ContactService.Type, contact.Id, (object)contact)).Concat(Items().Select(item => (ItemService.Type, item.Id, (object)item)))
            .Concat(Documents().SelectMany(known => new (string, Guid, object)[]
            {
                (known.Document.TypeId, known.Document.Id, RowOf(known.Document, known.Paid)), (known.Document.TypeId + DocumentKinds.Full, known.Document.Id, known.Document),
            })).Concat(Goods());

    /// <summary>The stock, the purchases and the delivery notes.</summary>
    private static IEnumerable<(string Type, Guid Id, object Record)> Goods()
    {
        var stock = new SampleStock();
        return stock.Locations.Select(location => (StockService.LocationType, location.Id, (object)location))
            .Concat(stock.ReorderLevels.Keys.Select(item => (StockService.LevelType, item, (object)stock.LevelOf(item))))
            .Append((StockService.OverviewType, stock.Overview().Id, stock.Overview()))
            .Concat(stock.Stocktakes.Values.Select(stocktake => (StocktakeService.Type, stocktake.Id, (object)stocktake)))
            .Concat(stock.Conditions.Select(condition => (PurchasingService.ConditionType, condition.Id, (object)condition)))
            .Concat(SampleStock.PurchaseOrders().SelectMany(known => new (string, Guid, object)[]
            {
                (DocumentKinds.PurchaseOrder, known.Document.Id, RowOf(known.Document, 0)), (DocumentKinds.PurchaseOrder + DocumentKinds.Full, known.Document.Id, known.Document),
            }))
            .Concat(stock.Deliveries.Values.SelectMany(delivery => new (string, Guid, object)[]
            {
                (DocumentKinds.Delivery, delivery.Id, SampleStock.RowOf(delivery)), (DocumentKinds.Delivery + DocumentKinds.Full, delivery.Id, delivery),
            }));
    }

    public static IReadOnlyList<ContactDto> Contacts()
    {
        static ContactDto Company(int number, string name, string street, string postalCode, string city, string email, string phone, string? group = null) => new()
        {
            Id = IdOf(number), Number = $"K-{number:00000}", Kind = ContactKind.Company, Status = ContactStatus.Active, IsCustomer = true, Name = name, Street = street, PostalCode = postalCode, City = city,
            Country = "DE", Email = email, Phone = phone, IsBusiness = true, Group = group, Revision = 1, Created = Made, Updated = Made,
        };

        static ContactDto Person(int number, string salutation, string first, string last, string? city, string email, string phone) => new()
        {
            Id = IdOf(number), Number = $"K-{number:00000}", Kind = ContactKind.Person, Status = ContactStatus.Active, Name = $"{first} {last}", Salutation = salutation, FirstName = first, LastName = last,
            City = city, Country = "DE", Email = email, Phone = phone, Revision = 1, Created = Made, Updated = Made,
        };

        return
        [
            Company(Nordlicht, "Studio Nordlicht", "Speicherstraße 14", "20457", "Hamburg", "post@studio-nordlicht.example", "040 5550110", "b") with { VatId = "DE123456789", PaymentTermDays = 14 },
            Company(12, "Café Elbblick", "Elbchaussee 88", "22763", "Hamburg", "hallo@cafe-elbblick.example", "040 5550120", "gastronomie") with { Status = ContactStatus.Lead },
            Company(Hafenblick, "Hotel Hafenblick KG", "Kaistraße 3", "24103", "Kiel", "einkauf@hotel-hafenblick.example", "0431 555130", "gastronomie") with
            {
                MainContactId = IdOf(Petersen), MainContactName = "Miriam Petersen", VatId = "DE999999999", BuyerReference = "04011000-12345-67", InvoiceEmail = "rechnung@hotel-hafenblick.example", PaymentTermDays = 30, Revision = 4,
                CustomFields = JsonElement.Parse("""{"kundenkarte":"HH-2204","newsletter":true,"kunde_seit":"2021-05-17","liefertag":"di"}"""),
            },
            Company(14, T("Nordwind Akustik GmbH", "Nordwind Acoustics Ltd"), "Am Fördeufer 7", "24937", "Flensburg", "info@nordwind-akustik.example", "0461 555140", "haendler") with { IsSupplier = true },
            Company(15, "Praxis Dr. Albers", "Lindenallee 21", "22869", "Schenefeld", "praxis@dr-albers.example", "040 5550150", "endkunde"),
            Person(16, "herr", "Thomas", "Brandt", "Lübeck", "thomas.brandt@example.com", "0451 555160") with { IsCustomer = true, Street = "Mühlenweg 5", PostalCode = "23552", Group = "endkunde" },
            Person(Petersen, "frau", "Miriam", "Petersen", null, "m.petersen@hotel-hafenblick.example", "0431 555131") with { MainContactId = IdOf(Hafenblick), MainContactName = "Hotel Hafenblick KG" },
            Company(18, T("Audiovertrieb Süd", "Audio Sales South"), "Industriestraße 40", "70565", "Stuttgart", "vertrieb@audio-sued.example", "0711 555180") with { IsCustomer = false, IsSupplier = true },
            Company(19, "Klangraum Altona", "Große Bergstraße 160", "22767", "Hamburg", "info@klangraum-altona.example", "040 5550190", "endkunde") with { Status = ContactStatus.Locked },
        ];
    }

    public static List<AddressDto> Addresses(Guid contact) => contact != IdOf(Hafenblick) ? [] :
    [
        new(IdOf(1301), contact, AddressKind.Billing, "Hotel Hafenblick KG", T("Buchhaltung", "Accounting"), "Kaistraße 3", "24103", "Kiel", "DE", IsDefault: true, 1),
        new(IdOf(1302), contact, AddressKind.Shipping, T("Hafenblick Strandhaus", "Hafenblick beach house"), null, "Strandweg 12", "24159", "Kiel", "DE", IsDefault: true, 1),
    ];

    public static List<ContactLinkDto> Persons(Guid contact) => contact != IdOf(Hafenblick) ? [] :
    [
        new(IdOf(1311), IdOf(Petersen), "Miriam Petersen", contact, "Hotel Hafenblick KG", T("Einkauf", "Purchasing"), null, "m.petersen@hotel-hafenblick.example", "0431 555131", IsPrimary: true, 1),
    ];

    public static List<NoteDto> Notes(Guid contact)
    {
        var today = AppClock.Today.ToDateTime(new TimeOnly(9, 30), DateTimeKind.Utc);
        return contact != IdOf(Hafenblick) ? [] :
        [
            new(IdOf(1321), contact, NoteKind.Call, today.AddDays(-3), T("Möchte für 12 Zimmer Lautsprecher, Angebot bis Mitte Januar.", "Wants speakers for 12 rooms, quote by mid January."), "Anna Beispiel"),
            new(IdOf(1322), contact, NoteKind.Meeting, today.AddDays(-24), T("Vor Ort gemessen, Kabelwege im Keller sind frei.", "Measured on site, the cable runs in the basement are free."), "Anna Beispiel"),
        ];
    }

    public static IReadOnlyList<ItemDto> Items()
    {
        static ItemDto Item(int number, ItemKind kind, string name, string text, string unit, string unitLabel, decimal price, decimal? purchase, Guid? category) => new()
        {
            Id = IdOf(number), Number = $"{(kind == ItemKind.Service ? 'L' : 'A')}-{number:00000}", Kind = kind, Status = ItemStatus.Active, Name = name, ShortDescription = text, Unit = unit, UnitLabel = unitLabel,
            SalesPrice = price, PriceMode = Domain.PriceMode.Net, PurchasePrice = purchase, RateClass = Domain.Tax.TaxRateClasses.Standard, TracksStock = kind == ItemKind.Goods, CategoryId = category,
            Category = Categories().FirstOrDefault(known => known.Id == category)?.Name, Revision = 1, Created = Made, Updated = Made,
        };

        var (piece, hour) = (T("Stück", "piece"), T("Stunde", "hour"));
        return
        [
            Item(Turntable, ItemKind.Goods, T("Plattenspieler PS-200", "Turntable PS-200"), T("Riemenantrieb, Carbon-Tonarm", "Belt drive, carbon tonearm"), "stueck", piece, 749, 472.50m, IdOf(901)) with
            {
                Gtin = "4006381333931", Revision = 3, Margin = Domain.Items.ItemMath.Margin(749, 472.50m),
                Description = T("Plattenspieler mit Riemenantrieb, zwei Geschwindigkeiten und abnehmbarer Haube.", "Belt-driven turntable with two speeds and a removable cover."),
                CustomFields = JsonElement.Parse("""{"garantie":36,"farbe":"schwarz"}"""),
            },
            Item(52, ItemKind.Goods, T("Plattenspieler Nordic One", "Turntable Nordic One"), T("Direktantrieb, Esche hell", "Direct drive, light ash"), "stueck", piece, 899, 588, IdOf(901)),
            Item(Preamplifier, ItemKind.Goods, T("Phono-Vorverstärker PV-20", "Phono preamplifier PV-20"), T("MM und MC, rauscharm", "MM and MC, low noise"), "stueck", piece, 149, 84.20m, IdOf(902)),
            Item(214, ItemKind.Goods, T("Lautsprecherkabel 2×2,5 mm² (50 m)", "Speaker cable 2×2.5 mm² (50 m)"), T("Sauerstofffreies Kupfer, Rolle", "Oxygen-free copper, reel"), "rolle", T("Rolle", "roll"), 96.50m, 51, IdOf(903)),
            Item(301, ItemKind.Goods, T("Plattenspieler-Riemen Typ B", "Turntable belt type B"), T("Passt zu PS-100 und PS-200", "Fits PS-100 and PS-200"), "stueck", piece, 14.90m, 4.10m, IdOf(903)),
            Item(12_001, ItemKind.Service, T("Einmessung vor Ort", "Calibration on site"), T("Raum und Lautsprecher", "Room and speakers"), "stunde", hour, 85, null, null) with { Number = "L-00012" },
        ];
    }

    public static List<ItemPriceDto> Prices(Guid item) => item != IdOf(Turntable) ? [] :
    [
        new(IdOf(4401), 5, 719, null, null, null, null),
        new(IdOf(4402), 10, 689, null, null, null, null),
        new(IdOf(4403), 1, 699, "haendler", T("Händler", "Dealers"), new DateOnly(2026, 1, 1), null),
    ];

    public static List<CategoryDto> Categories() =>
    [
        new(IdOf(900), T("Geräte", "Devices"), null, null, 10, 0, 0, 1),
        new(IdOf(901), T("Plattenspieler", "Turntables"), null, IdOf(900), 10, 1, 2, 1),
        new(IdOf(902), T("Verstärker", "Amplifiers"), null, IdOf(900), 20, 1, 1, 1),
        new(IdOf(903), T("Zubehör", "Accessories"), null, null, 20, 0, 2, 1),
    ];

    /// <summary>The answers of <c>GET lookups</c>, <c>GET items/categories</c>, <c>GET fields/{recordType}</c>, <c>GET items/defaults</c> and <c>GET contacts/defaults</c> in one.</summary>
    public static LookupData Lookups()
    {
        static LookupListDto List(string key, string label, string? module, params (string Key, string Label)[] values) =>
            new(key, label, module, module is null, [.. values.Select((value, at) => new LookupValueDto(value.Key, value.Label, Active: true, null, (at + 1) * 10))]);
        static CustomFieldDto Field(int number, string type, string key, string label, CustomFieldType fieldType, string? lookup = null, string? hint = null) =>
            new(IdOf(number), type, key, label, fieldType, null, number, Required: false, lookup, null, hint, Active: true, 1);

        return new LookupData(
            [
                List("contacts.salutation", T("Anreden", "Salutations"), "contacts", ("herr", T("Herr", "Mr")), ("frau", T("Frau", "Ms")), ("divers", T("Divers", "Mx"))),
                List("contacts.group", T("Kontaktgruppen", "Contact groups"), "contacts", ("a", T("A-Kunde", "A customer")), ("b", T("B-Kunde", "B customer")), ("c", T("C-Kunde", "C customer")),
                    ("haendler", T("Händler", "Dealers")), ("endkunde", T("Endkunde", "Consumers")), ("gastronomie", T("Gastronomie", "Hospitality"))),
                List("items.unit", T("Einheiten", "Units"), "items", ("stueck", T("Stück", "piece")), ("stunde", T("Stunde", "hour")), ("m", T("Meter", "metre")), ("rolle", T("Rolle", "roll")), ("pauschale", T("Pauschale", "flat rate"))),
                List("farben", T("Farben", "Colours"), null, ("schwarz", T("Schwarz", "Black")), ("weiss", T("Weiß", "White")), ("esche", T("Esche", "Ash"))),
                List("wochentage", T("Wochentage", "Weekdays"), null, ("mo", T("Montag", "Monday")), ("di", T("Dienstag", "Tuesday")), ("do", T("Donnerstag", "Thursday"))),
            ],
            Categories(),
            new Dictionary<string, IReadOnlyList<CustomFieldDto>>
            {
                [ContactService.Type] =
                [
                    Field(801, ContactService.Type, "kundenkarte", T("Kundenkarte", "Customer card"), CustomFieldType.Text, hint: T("Steht auf der Rückseite.", "It is on the back.")),
                    Field(802, ContactService.Type, "kunde_seit", T("Dabei seit", "With us since"), CustomFieldType.Date),
                    Field(803, ContactService.Type, "liefertag", T("Liefertag", "Delivery day"), CustomFieldType.Select, "wochentage"),
                    Field(804, ContactService.Type, "newsletter", T("Newsletter", "Newsletter"), CustomFieldType.Bool),
                ],
                [ItemService.Type] =
                [
                    Field(811, ItemService.Type, "garantie", T("Garantie in Monaten", "Warranty in months"), CustomFieldType.Number),
                    Field(812, ItemService.Type, "farbe", T("Farbe", "Colour"), CustomFieldType.Select, "farben"),
                ],
            })
        {
            NewItem = new ItemDefaultsDto(Domain.Tax.TaxRateClasses.Standard, Domain.PriceMode.Net, "stueck", "stunde", UsesPurchasePrices: true),
            NewContact = new ContactDefaultsDto("DE"),
        };
    }
}
