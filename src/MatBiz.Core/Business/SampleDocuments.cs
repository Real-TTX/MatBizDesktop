using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;

namespace MatBiz.Core.Business;

/// <summary>A document of the sample company with what is not in it: what was paid, and the document it was made from.</summary>
internal sealed record SampleDocument(DocumentDto Document, decimal Paid = 0, Guid? From = null);

/// <summary>The quotes, orders, invoices and credit notes of the sample company. They are worked out as the server does it, with <c>MatBiz.Domain</c>, from what a person would have typed.</summary>
internal static partial class SampleCompany
{
    /// <summary>The order that is still being written (the picture of the form).</summary>
    public const int OpenOrder = 297;

    /// <summary>The confirmed order nothing was billed of yet.</summary>
    public const int ConfirmedOrder = 294;

    public const int LatestInvoice = 431;
    public const int DraftInvoice = 1432;
    public const int SentQuote = 176;

    private static readonly DateOnly DocumentDay = new(2026, 12, 14);

    /// <summary>Every document.</summary>
    public static IReadOnlyList<SampleDocument> Documents()
    {
        var (piece, hour, flat, metre) = (T("Stück", "piece"), T("Stunde", "hour"), T("Pauschale", "flat rate"), T("Meter", "metre"));
        static DocumentLineInput Line(string name, decimal quantity, string unit, decimal price, int? item = null, string? number = null, decimal discount = 0, string? text = null, string? rate = null, string? taxCase = null) => new()
        {
            Name = name, Quantity = quantity, Unit = unit, UnitPrice = price, ItemId = item is { } known ? IdOf(known) : null, ItemNumber = number, DiscountPercent = discount, Description = text,
            RateClass = rate ?? TaxRateClasses.Standard, TaxCase = taxCase,
        };
        static SampleDocument Of(string type, int id, string? number, string state, int daysAgo, DocumentInput input, decimal paid = 0, int? from = null, int? sentAgo = null) =>
            new(DocumentOf(type, IdOf(id), input with { DocumentDate = DocumentDay.AddDays(-daysAgo) }, number, state, sent: sentAgo is { } ago ? DocumentDay.AddDays(-ago) : null, kind: type == DocumentKinds.CreditNote ? DocumentKind.Cancellation : null), paid, from is { } source ? IdOf(source) : null);

        SampleDocument Invoice(int number, int daysAgo, int? contact, string name, string subject, string state, DocumentLineInput[] lines, decimal paid = 0, int? from = null, bool isSent = true, int term = 14, Func<DocumentInput, DocumentInput>? more = null)
        {
            var input = For(contact, name) with { Subject = subject, PaymentTermDays = term, SupplyDate = DocumentDay.AddDays(-daysAgo), Lines = lines };
            return Of(DocumentKinds.Invoice, number, $"RE-2026-{number:0000}", state, daysAgo, more?.Invoke(input) ?? input, paid, from, isSent ? daysAgo : null);
        }

        SampleDocument Quote(int number, int daysAgo, int? contact, string name, string subject, string state, DocumentLineInput[] lines, int validDays = 14) =>
            Of(DocumentKinds.Quote, number, $"AN-2026-{number:0000}", state, daysAgo, For(contact, name) with { Subject = subject, ValidUntil = DocumentDay.AddDays(validDays - daysAgo), Lines = lines },
                sentAgo: state == QuoteStates.Draft ? null : daysAgo);

        SampleDocument Order(int number, int daysAgo, int? contact, string name, string subject, string state, DocumentLineInput[] lines, int? from = null, Func<DocumentInput, DocumentInput>? more = null)
        {
            var input = For(contact, name) with { Subject = subject, Lines = lines };
            return Of(DocumentKinds.Order, number, $"AU-2026-{number:0000}", state, daysAgo, more?.Invoke(input) ?? input, from: from);
        }

        var hotel = T("Beschallung Frühstücksraum", "Sound for the breakfast room");
        DocumentLineInput[] breakfast =
        [
            Line(T("Deckenlautsprecher DL-6", "Ceiling speaker DL-6"), 8, piece, 245, number: "A-00061", text: T("Weiß, mit Montagering", "White, with mounting ring")),
            Line(T("Zonenverstärker ZV-120", "Zone amplifier ZV-120"), 1, piece, 690, number: "A-00093"),
            Line(T("Montage und Verkabelung", "Installation and wiring"), 1, flat, 260, number: "L-00021"),
            Line(T("Einmessung vor Ort", "Calibration on site"), 4, hour, 85, 12_001, "L-00012"),
        ];
        var (nordwind, reminder) = (T("Nordwind Akustik GmbH", "Nordwind Acoustics Ltd"), T("Bitte gib bei der Zahlung die Rechnungsnummer an.", "Please quote the invoice number with your payment."));
        return
        [
            Invoice(LatestInvoice, 0, Hafenblick, "Hotel Hafenblick KG", hotel, InvoiceStates.Issued, breakfast, from: 290, more: input => input with { ClosingText = reminder, Reference = "AU-2026-0290" }),
            Invoice(430, 3, Nordlicht, "Studio Nordlicht", T("Studiomonitore, Stative", "Studio monitors, stands"), InvoiceStates.Paid,
                [Line(T("Studiomonitor SM-5", "Studio monitor SM-5"), 2, piece, 320, number: "A-00071"), Line(T("Monitorstativ", "Monitor stand"), 2, piece, 55, number: "A-00302")], 892.50m),
            Invoice(429, 4, null, "Jana Okafor", T("Kopfhörer KH-7, Etui", "Headphones KH-7, case"), InvoiceStates.Issued,
                [Line(T("Kopfhörer KH-7", "Headphones KH-7"), 1, piece, 220.15m, number: "A-00035"), Line(T("Etui", "Case"), 1, piece, 29.75m, number: "A-00305")], isSent: false, more: input => input with { PriceMode = PriceMode.Gross }),
            Invoice(428, 5, null, T("Tonstudio Welle 7", "Recording studio Welle 7"), T("Mikrofonkabel, Stecker", "Microphone cables, plugs"), InvoiceStates.Issued,
                [Line(T("Mikrofonkabel XLR, 10 m", "Microphone cable XLR, 10 m"), 35, piece, 16.50m, number: "A-00218"), Line(T("Stecker XLR, Satz", "XLR plugs, set"), 1, piece, 90.23m, number: "A-00219")]),
            Invoice(427, 6, Nordlicht, "Studio Nordlicht", T("Vollverstärker VA-60", "Integrated amplifier VA-60"), InvoiceStates.Issued, [Line(T("Vollverstärker VA-60", "Integrated amplifier VA-60"), 1, piece, 1500, number: "A-00091")]),
            Invoice(426, 6, 15, "Praxis Dr. Albers", T("Deckenlautsprecher", "Ceiling speakers"), InvoiceStates.Issued, [Line(T("Deckenlautsprecher DL-4", "Ceiling speaker DL-4"), 4, piece, 100, number: "A-00060")]),
            Invoice(425, 7, 12, "Café Elbblick", T("Wartung Musikanlage", "Maintenance of the sound system"), InvoiceStates.Paid, [Line(T("Wartung", "Maintenance"), 10, hour, 90, number: "L-00014")], 1071),
            Invoice(424, 10, null, "Galerie am Fleet", T("Aktivlautsprecher, Montage", "Active speakers, installation"), InvoiceStates.Issued,
                [Line(T("Aktivlautsprecher AL-8", "Active speaker AL-8"), 2, piece, 480, number: "A-00074"), Line(T("Montage", "Installation"), 4, hour, 85, number: "L-00020")]),
            Invoice(423, 11, Hafenblick, "Hotel Hafenblick KG", T("Zimmerradios, 12 Stück", "Room radios, 12 pieces"), InvoiceStates.Paid, [Line(T("Zimmerradio ZR-2", "Room radio ZR-2"), 12, piece, 150, number: "A-00055")], 2142),
            Invoice(420, 20, 12, "Café Elbblick", T("Zapfhahn-Mikrofon, Notenhefte", "Bar microphone, sheet music"), InvoiceStates.Paid,
                [Line(T("Mikrofon MK-3", "Microphone MK-3"), 1, piece, 189, number: "A-00040", discount: 10), Line(T("Notenheft „Hafenlieder“", "Sheet music „Harbour songs“"), 4, piece, 18.50m, number: "A-00410", rate: TaxRateClasses.Reduced)],
                267.51m, more: input => input with { DiscountPercent = 5, DiscountLabel = T("Treuerabatt", "Loyalty discount") }),
            Invoice(417, 24, 14, nordwind, T("Mischpulte für die Weitergabe", "Mixers for resale"), InvoiceStates.Issued, [Line(T("Digitalmischpult DM-16", "Digital mixer DM-16"), 2, piece, 1100, number: "A-00080")],
                term: 30, more: input => input with { TaxCase = TaxCaseKeys.ReverseCharge, CashDiscountPercent = 2, CashDiscountDays = 10 }),
            Invoice(412, 23, Nordlicht, "Studio Nordlicht", T("Akustikpaneele", "Acoustic panels"), InvoiceStates.Issued, [Line(T("Akustikpaneel 120 × 60", "Acoustic panel 120 × 60"), 20, piece, 80, number: "A-00330")]),
            Invoice(405, 34, 12, "Café Elbblick", T("Ersatzlautsprecher", "Spare speaker"), InvoiceStates.Issued, [Line(T("Lautsprecher LS-2", "Speaker LS-2"), 2, piece, 170, number: "A-00063")]),
            Invoice(398, 45, 15, "Praxis Dr. Albers", T("Wartezimmer: Anlage", "Waiting room: sound system"), InvoiceStates.PartiallyPaid, [Line(T("Kompaktanlage KA-1", "Compact system KA-1"), 1, piece, 1000, number: "A-00031")], 500),
            Invoice(395, 48, 15, "Praxis Dr. Albers", T("Wandhalter", "Wall brackets"), InvoiceStates.Cancelled, [Line(T("Wandhalter", "Wall bracket"), 4, piece, 50, number: "A-00309")]),
            Of(DocumentKinds.Invoice, DraftInvoice, null, InvoiceStates.Draft, 0, For(Hafenblick, "Hotel Hafenblick KG") with
            {
                Subject = T("Kopfhörer für die Rezeption", "Headphones for the front desk"), PaymentTermDays = 30, SupplyDate = DocumentDay, IntroText = T("vielen Dank für deinen Auftrag.", "thank you for your order."),
                Lines =
                [
                    Line(T("Kopfhörer KH-7", "Headphones KH-7"), 2, piece, 185, number: "A-00035"),
                    Line(T("Lautsprecherkabel 2×2,5 mm² (50 m)", "Speaker cable 2×2.5 mm² (50 m)"), 1, T("Rolle", "roll"), 96.50m, 214, "A-00214", discount: 5),
                    new DocumentLineInput { Kind = DocumentLineKind.Text, Name = T("Lieferung mit der nächsten Tour.", "Delivery with the next tour.") },
                ],
            }),
            Of(DocumentKinds.CreditNote, 12, "GS-2026-0012", InvoiceStates.Issued, 47, For(15, "Praxis Dr. Albers") with
            {
                Subject = T("Wandhalter", "Wall brackets"), Reference = "RE-2026-0395", Lines = [Line(T("Wandhalter", "Wall bracket"), -4, piece, 50, number: "A-00309")],
            }, from: 395, sentAgo: 47),

            Of(DocumentKinds.Quote, 193, "AN-2026-0193", QuoteStates.Draft, 0, For(12, "Café Elbblick") with
            {
                Subject = T("Beschallung Terrasse", "Sound for the terrace"), ValidUntil = DocumentDay.AddDays(14), Lines = [Line(T("Außenlautsprecher AL-IP", "Outdoor speaker AL-IP"), 8, piece, 680.6725m, number: "A-00066")],
            }),
            Quote(192, 1, Nordlicht, "Studio Nordlicht", T("Regieraum, zweiter Abschnitt", "Control room, second part"), QuoteStates.Sent, [Line(T("Regietisch", "Control desk"), 1, piece, 4200, number: "A-00340")]),
            Quote(191, 3, 14, nordwind, T("Messmikrofone", "Measurement microphones"), QuoteStates.Sent, [Line(T("Messmikrofon MM-1", "Measurement microphone MM-1"), 3, piece, 647.06m, number: "A-00044")]),
            Quote(190, 5, 15, "Praxis Dr. Albers", T("Gegensprechanlage", "Intercom"), QuoteStates.Sent, [Line(T("Gegensprechanlage GS-4", "Intercom GS-4"), 1, piece, 1250, number: "A-00085")]),
            Quote(188, 13, 12, "Café Elbblick", T("Beschallung Terrasse, erster Entwurf", "Sound for the terrace, first draft"), QuoteStates.Sent, [Line(T("Außenlautsprecher AL-IP", "Outdoor speaker AL-IP"), 8, piece, 680.6725m, number: "A-00066")]),
            Quote(186, 14, Hafenblick, "Hotel Hafenblick KG", T("Lautsprecher für 12 Zimmer", "Speakers for 12 rooms"), QuoteStates.Sent, [Line(T("Zimmerlautsprecher ZL-1", "Room speaker ZL-1"), 24, piece, 215, number: "A-00057")], 45),
            Quote(184, 17, null, "Galerie am Fleet", T("Klanginstallation", "Sound installation"), QuoteStates.Sent, [Line(T("Planung", "Planning"), 16, hour, 95, number: "L-00016")], 30),
            Quote(181, 20, Hafenblick, "Hotel Hafenblick KG", hotel, QuoteStates.Accepted, breakfast),
            Quote(SentQuote, 28, 16, "Thomas Brandt", T("Plattenspieler mit Vorverstärker", "Turntable with preamplifier"), QuoteStates.Sent,
                [Line(T("Plattenspieler PS-200", "Turntable PS-200"), 1, piece, 749, Turntable, "A-00044"), Line(T("Phono-Vorverstärker PV-20", "Phono preamplifier PV-20"), 1, piece, 149, Preamplifier, "A-00087", discount: 10)], 30),
            Quote(172, 40, 14, nordwind, T("Mietanlage Sommerfest", "Rental system for the summer party"), QuoteStates.Rejected, [Line(T("Mietanlage", "Rental system"), 1, flat, 890, number: "L-00030")]),

            Order(OpenOrder, 0, 16, "Thomas Brandt", T("Plattenspieler mit Zubehör", "Turntable with accessories"), OrderStates.Open,
                [
                    Line(T("Plattenspieler PS-200", "Turntable PS-200"), 1, piece, 669, Turntable, "A-00044"),
                    Line(T("Phono-Vorverstärker PV-20", "Phono preamplifier PV-20"), 1, piece, 499, Preamplifier, "A-00087", discount: 10),
                    Line(T("Lautsprecherkabel 2×2,5 mm²", "Speaker cable 2×2.5 mm²"), 1, T("Rolle", "roll"), 99, 214, "A-00214"),
                    Line(T("Plattenspieler-Riemen Typ B", "Turntable belt type B"), 2, piece, 15.95m, 301, "A-00301"),
                ],
                more: input => input with
                {
                    PriceMode = PriceMode.Gross, Fields = new Dictionary<string, System.Text.Json.JsonElement> { [SalesDocuments.DeliveryDate] = System.Text.Json.JsonElement.Parse("\"2026-12-18\"") },
                    ClosingText = T("Lieferung nach telefonischer Absprache. Herr Brandt ist werktags ab 16 Uhr erreichbar.", "Delivery by arrangement on the phone. Mr Brandt can be reached on weekdays from 4 pm."),
                }),
            Order(296, 2, Nordlicht, "Studio Nordlicht", T("Absorber für die Kabine", "Absorbers for the booth"), OrderStates.Open, [Line(T("Absorber AB-10", "Absorber AB-10"), 12, piece, 64, number: "A-00331")]),
            Order(ConfirmedOrder, 4, Nordlicht, "Studio Nordlicht", T("Kabel und Einmessung", "Cables and calibration"), OrderStates.Confirmed,
                [Line(T("Lautsprecherkabel 2×2,5 mm² (50 m)", "Speaker cable 2×2.5 mm² (50 m)"), 10, T("Rolle", "roll"), 96.50m, 214, "A-00214"), Line(T("Einmessung vor Ort", "Calibration on site"), 6, hour, 85, 12_001, "L-00012")]),
            Order(293, 8, 14, nordwind, T("Installationskabel", "Installation cable"), OrderStates.PartlyDelivered, [Line(T("Installationskabel", "Installation cable"), 400, metre, 1.35m, number: "A-00216")]),
            Order(290, 12, Hafenblick, "Hotel Hafenblick KG", hotel, OrderStates.Completed, breakfast, from: 181),
            Order(281, 30, 15, "Praxis Dr. Albers", T("Funkstrecke", "Wireless system"), OrderStates.Cancelled, [Line(T("Funkstrecke FS-1", "Wireless system FS-1"), 1, piece, 420, number: "A-00047")]),
        ];
    }

    /// <summary>A document as the server has it after somebody saved this input.</summary>
    internal static DocumentDto DocumentOf(string type, Guid id, DocumentInput input, string? number, string state, long revision = 1, DateOnly? sent = null, DocumentDto? before = null, DocumentKind? kind = null, Guid? counterOf = null)
    {
        var profile = TaxProfiles.Find("DE")!;
        var day = input.DocumentDate ?? AppClock.Today;
        var taxCase = input.TaxCase ?? TaxCaseKeys.Taxable;
        TaxDecision? Decide(DocumentLineInput line) => line.Kind == DocumentLineKind.Text ? null
            : TaxEngine.Decide(profile, line.TaxCase ?? taxCase, line.RateClass ?? TaxRateClasses.Standard, DocumentService.SupplyDayOf(input), input.Contact?.Country).Value;
        List<DocumentLineDto> lines = [];
        foreach (var line in input.Lines ?? [])
        {
            var decision = Decide(line);
            lines.Add(new DocumentLineDto
            {
                Id = line.Id ?? LineIdOf(id, lines.Count + 1), Position = lines.Count + 1, Kind = line.Kind, ItemId = line.ItemId, ItemNumber = line.ItemNumber, Name = line.Name ?? "", Description = line.Description,
                Quantity = line.Quantity, Unit = line.Unit, UnitPrice = line.UnitPrice, DiscountPercent = line.DiscountPercent, TaxCase = decision?.CaseKey, OwnTaxCase = line.TaxCase,
                RateClass = line.Kind == DocumentLineKind.Text ? null : line.RateClass ?? TaxRateClasses.Standard, TaxPercent = decision?.Percent ?? 0, TaxCategory = decision?.Category, SourceLineId = line.SourceLineId,
                Amount = line.Kind == DocumentLineKind.Text ? 0 : DocumentMath.LineAmount(line.Quantity, line.UnitPrice, line.DiscountPercent),
                Fields = line.Fields ?? new Dictionary<string, System.Text.Json.JsonElement>(), Extensions = line.Extensions ?? new Dictionary<string, System.Text.Json.JsonElement>(),
            });
        }

        var decided = (input.Lines ?? []).Select(Decide).Zip(lines).Where(line => line.First is not null).ToList();
        var totals = DocumentMath.Totals(decided.Select(line => new DocumentAmount(line.First!, line.Second.Amount)), input.PriceMode, new DocumentDiscount(input.DiscountPercent, input.DiscountAmount), profile);
        var language = input.Language ?? (CoreLanguage.IsGerman ? "de" : "en");
        var info = DocumentKinds.Find(type);
        var early = type == DocumentKinds.Invoice && input.CashDiscountPercent > 0 ? CashDiscount.Of(totals.Payable, input.CashDiscountPercent, input.CashDiscountDays, day) : null;
        var phase = PhaseOf(type, state);
        return new DocumentDto
        {
            Id = id, TypeId = type, Kind = kind ?? (type == DocumentKinds.CreditNote ? DocumentKind.Correction : DocumentKind.Regular), Phase = phase, State = state, StateLabel = info?.StateOf(state).Name, Number = number, DocumentDate = day,
            SupplyDate = input.SupplyDate, SupplyDateTo = input.SupplyDateTo, DueDate = input.DueDate ?? DocumentMath.DueDate(day, input.PaymentTermDays), ValidUntil = input.ValidUntil,
            ContactId = input.ContactId, Contact = input.Contact, BillingAddress = input.BillingAddress, ShippingAddress = input.ShippingAddress, Currency = input.Currency ?? "EUR", PriceMode = input.PriceMode,
            TaxCase = taxCase, ExemptionReason = input.ExemptionReason, EInvoiceFormat = input.EInvoiceFormat ?? (info?.HasEInvoice == true ? EInvoiceFormat.Zugferd : EInvoiceFormat.None),
            BuyerReference = input.BuyerReference, DiscountPercent = input.DiscountPercent, DiscountAmount = input.DiscountAmount, DiscountLabel = input.DiscountLabel, PaymentTermDays = input.PaymentTermDays,
            CashDiscountPercent = input.CashDiscountPercent, CashDiscountDays = input.CashDiscountDays, Reference = input.Reference, Subject = input.Subject, IntroText = input.IntroText, ClosingText = input.ClosingText,
            Language = language, Fields = input.Fields ?? new Dictionary<string, System.Text.Json.JsonElement>(), Lines = lines,
            Totals = new DocumentTotalsDto(totals.LinesTotal, totals.Discount, totals.Net, totals.Tax, totals.Gross,
                [.. totals.TaxLines.Select(line => new DocumentTaxLineDto(line.CaseKey, line.Percent, line.Category, line.Net, line.Tax, line.Gross, line.SelfAssessedTax, ""))],
                early is null ? null : new DocumentCashDiscountDto(input.CashDiscountPercent, input.CashDiscountDays, early.Amount, early.Payable, early.Until)) { Payable = totals.Payable },
            Notes = [.. decided.Select(line => line.First!.NoteKey).OfType<string>().Distinct().Select(key => new DocumentNoteDto(key, TaxTexts.Get(key, language)))],
            Problems = phase == DocumentPhase.Draft ? [.. ProblemsOf(input, lines)] : [],
            Actions = [.. ActionsOf(type, state)],
            CounterOfId = counterOf ?? before?.CounterOfId, IssuedAt = phase == DocumentPhase.Draft ? null : before?.IssuedAt ?? day.ToDateTime(new TimeOnly(8, 30), DateTimeKind.Utc), LastSentDate = sent, FirstSentDate = sent,
            Revision = revision, Created = before?.Created ?? day.ToDateTime(new TimeOnly(8, 0), DateTimeKind.Utc), Updated = day.ToDateTime(new TimeOnly(8, 30), DateTimeKind.Utc),
        };
    }

    /// <summary>What a person fills into a new document when the server prepares it for a contact.</summary>
    internal static DocumentInput For(int? contact, string name) =>
        contact is { } number && Contacts().FirstOrDefault(known => known.Id == IdOf(number)) is { } known ? InputFor(known, Addresses(known.Id)) : new DocumentInput
        {
            DocumentDate = DocumentDay, Currency = "EUR", PaymentTermDays = 14, Language = CoreLanguage.IsGerman ? "de" : "en", Contact = new DocumentPartyDto { Name = name, Country = "DE" },
            BillingAddress = new DocumentAddressDto { Name = name, Street = "Deichstraße 9", PostalCode = "20459", City = "Hamburg", Country = "DE" },
        };

    internal static DocumentInput InputFor(ContactDto contact, IReadOnlyList<AddressDto> addresses)
    {
        DocumentAddressDto? Address(AddressKind kind) => addresses.FirstOrDefault(address => address.Kind == kind) is { } own
            ? new DocumentAddressDto { Name = own.Name, NameLine2 = own.Addition, Street = own.Street, PostalCode = own.PostalCode, City = own.City, Country = own.Country }
            : null;
        return new DocumentInput
        {
            DocumentDate = AppClock.Today, Currency = "EUR", ContactId = contact.Id, PaymentTermDays = contact.PaymentTermDays ?? 14, Language = CoreLanguage.IsGerman ? "de" : "en", TaxCase = contact.TaxCase,
            Contact = new DocumentPartyDto
            {
                Number = contact.Number, Name = contact.Name, Email = contact.Email, Country = contact.Country, IsBusiness = contact.IsBusiness, VatId = contact.VatId, BuyerReference = contact.BuyerReference,
                InvoiceEmail = contact.InvoiceEmail, ContactPerson = contact.Kind == ContactKind.Company ? contact.MainContactName : null,
            },
            BuyerReference = contact.BuyerReference,
            BillingAddress = Address(AddressKind.Billing) ?? new DocumentAddressDto { Name = contact.Name, Street = contact.Street, PostalCode = contact.PostalCode, City = contact.City, Country = contact.Country },
            ShippingAddress = Address(AddressKind.Shipping),
        };
    }

    /// <summary>The row of a document in the list of the server.</summary>
    internal static InvoiceListItem RowOf(DocumentDto document, decimal paid)
    {
        var open = document is { TypeId: DocumentKinds.Invoice, Phase: DocumentPhase.Issued } ? document.Totals.Payable - paid : 0;
        return new InvoiceListItem
        {
            Id = document.Id, TypeId = document.TypeId, Kind = document.Kind, Phase = document.Phase, State = document.State, Number = document.Number, DocumentDate = document.DocumentDate, DueDate = document.DueDate,
            ValidUntil = document.ValidUntil, ContactId = document.ContactId, ContactName = document.Contact?.Name, Subject = document.Subject, NetTotal = document.Totals.Net, GrossTotal = document.Totals.Gross,
            Currency = document.Currency, LastSentDate = document.LastSentDate, Revision = document.Revision, Updated = document.Updated, Open = open, Paid = paid, Overdue = open > 0 && document.DueDate < AppClock.Today,
        };
    }

    internal static InvoiceBalanceDto BalanceOf(DocumentDto document, decimal paid) => new(document.Id, document.Currency, document.DueDate, document.Totals.Payable, 0, paid, 0, RowOf(document, paid).Open, null, 0, 1);

    /// <summary>The documents before and after one, and those that took it back.</summary>
    internal static DocumentChainDto ChainOf(Guid id, IReadOnlyCollection<SampleDocument> all)
    {
        static DocumentChainItem Item(DocumentDto document) => new(document.Id, document.TypeId, document.Kind, document.Number, document.State, document.Phase, document.DocumentDate, document.Totals.Gross);
        List<DocumentChainItem> before = [];
        for (var at = all.FirstOrDefault(known => known.Document.Id == id); at?.From is { } from && all.FirstOrDefault(known => known.Document.Id == from) is { } source; at = source)
        {
            before.Insert(0, Item(source.Document));
        }

        List<DocumentChainItem> after = [];
        List<Guid> level = [id];
        while (level.Count > 0)
        {
            var next = all.Where(known => known.From is { } from && level.Contains(from) && known.Document.TypeId != DocumentKinds.CreditNote).ToList();
            after.AddRange(next.Select(known => Item(known.Document)));
            level = [.. next.Select(known => known.Document.Id)];
        }

        return new DocumentChainDto(before, after, [.. all.Where(known => known.From == id && known.Document.TypeId == DocumentKinds.CreditNote).Select(known => Item(known.Document))]);
    }

    internal static List<PaymentTermDto> PaymentTerms() =>
    [
        new(IdOf(601), T("14 Tage netto", "14 days net"), 14, 0, 0, IsDefault: true, 10, 1),
        new(IdOf(602), T("30 Tage netto", "30 days net"), 30, 0, 0, IsDefault: false, 20, 1),
        new(IdOf(603), T("30 Tage, 2 % Skonto in 10 Tagen", "30 days, 2 % discount within 10 days"), 30, 2, 10, IsDefault: false, 30, 1),
    ];

    /// <summary>What a person with every right may do with a document in a state (the flows of the server's modules).</summary>
    internal static IEnumerable<DocumentActionDto> ActionsOf(string type, string state) => (type, state) switch
    {
        (DocumentKinds.Quote, QuoteStates.Draft) => [new(QuoteActions.Send, T("Als versendet markieren", "Mark as sent"), DocumentEffect.Issue, false)],
        (DocumentKinds.Quote, QuoteStates.Sent) =>
        [
            new(QuoteActions.Accept, T("Angebot angenommen", "Quote accepted"), DocumentEffect.None, false), new(QuoteActions.Reject, T("Angebot abgelehnt", "Quote rejected"), DocumentEffect.None, false, OffersReason: true),
        ],
        (DocumentKinds.Order, OrderStates.Open) =>
        [
            new(OrderActions.Confirm, T("Auftrag bestätigen", "Confirm order"), DocumentEffect.Issue, false), new(OrderActions.Cancel, T("Auftrag stornieren", "Cancel order"), DocumentEffect.Cancel, true),
        ],
        (DocumentKinds.Order, OrderStates.Confirmed) =>
        [
            new(OrderActions.Complete, T("Auftrag abschließen", "Complete order"), DocumentEffect.None, false), new(OrderActions.Cancel, T("Auftrag stornieren", "Cancel order"), DocumentEffect.Cancel, true),
        ],
        (DocumentKinds.Order, OrderStates.PartlyDelivered or OrderStates.Delivered) => [new(OrderActions.Complete, T("Auftrag abschließen", "Complete order"), DocumentEffect.None, false)],
        (DocumentKinds.Invoice, InvoiceStates.Draft) => [new(InvoiceActions.Issue, T("Rechnung ausstellen", "Issue invoice"), DocumentEffect.Issue, false)],
        (DocumentKinds.Invoice, InvoiceStates.Issued or InvoiceStates.PartiallyPaid or InvoiceStates.Paid) => [new(InvoiceActions.Cancel, T("Rechnung stornieren", "Cancel invoice"), DocumentEffect.Counter, true)],
        (DocumentKinds.PurchaseOrder, PurchaseOrderStates.Draft) => [new(PurchaseOrderActions.Place, T("Bestellen", "Place order"), DocumentEffect.Issue, false)],
        (DocumentKinds.PurchaseOrder, PurchaseOrderStates.Ordered) => [new(PurchaseOrderActions.Cancel, T("Bestellung stornieren", "Cancel order"), DocumentEffect.Cancel, true)],
        (DocumentKinds.PurchaseOrder, PurchaseOrderStates.PartiallyReceived) => [new(PurchaseOrderActions.Cancel, T("Rest stornieren", "Cancel the rest"), DocumentEffect.Cancel, true)],
        (DocumentKinds.CreditNote, InvoiceStates.Draft) => [new(InvoiceActions.Issue, T("Gutschrift ausstellen", "Issue credit note"), DocumentEffect.Issue, false)],
        _ => [],
    };

    internal static DocumentPhase PhaseOf(string type, string state) => state switch
    {
        QuoteStates.Draft => DocumentPhase.Draft, // the same word for every type
        OrderStates.Open when type == DocumentKinds.Order => DocumentPhase.Draft,
        InvoiceStates.Cancelled => DocumentPhase.Cancelled,
        _ => DocumentPhase.Issued,
    };

    /// <summary>A PDF file with an empty page.</summary>
    internal static byte[] Pdf(string number) => System.Text.Encoding.ASCII.GetBytes(
        $"%PDF-1.4\n% {number}\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");

    private static Guid LineIdOf(Guid document, int position) => new($"0198c1a0-0000-7000-{8000 + position:0000}-{document.ToString("D")[24..]}");

    private static IEnumerable<DocumentProblemDto> ProblemsOf(DocumentInput input, List<DocumentLineDto> lines)
    {
        if (lines.All(line => line.Kind == DocumentLineKind.Text))
        {
            yield return new DocumentProblemDto("lines_missing", "Lines", null, true, T("Der Beleg hat noch keine Artikelposition.", "The document has no item line yet."));
        }

        if (string.IsNullOrWhiteSpace(input.Contact?.Name))
        {
            yield return new DocumentProblemDto("contact_missing", "Contact", null, true, T("Wähle einen Kontakt aus.", "Choose a contact."));
        }
    }
}
