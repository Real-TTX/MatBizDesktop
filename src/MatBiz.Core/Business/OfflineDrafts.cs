using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;

namespace MatBiz.Core.Business;

/// <summary>
/// What a draft looks like while it waits in the <see cref="Outbox"/>, and what a new one starts with when the server cannot say it. The sums come from <c>MatBiz.Domain</c>. Nothing is invented: what
/// neither the cache nor the last answer of the server knows stays empty, and the page says so.
/// </summary>
internal static class OfflineDrafts
{
    /// <summary>Which entry a document on a page was made from: the page may be older than the entry of now.</summary>
    private static readonly ConditionalWeakTable<DocumentDto, Origin> Origins = [];

    /// <summary>The document of an entry is asked for with every drawing of a list.</summary>
    private static readonly ConditionalWeakTable<OutboxEntry, Drawn> Known = [];

    /// <summary>The words of an entry; null: they cannot be read (another version wrote them).</summary>
    public static DocumentInput? InputOf(OutboxEntry entry)
    {
        try
        {
            return JsonSerializer.Deserialize(entry.Json, DocumentJson.Default.DocumentInput);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The document the server had at a conflict; null: it had none, or it cannot be read.</summary>
    public static DocumentDto? ServerOf(OutboxEntry entry)
    {
        try
        {
            return entry.ServerJson is { } json ? JsonSerializer.Deserialize(json, DocumentJson.Default.DocumentDto) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The entry the document was made from; null: it is one of the server.</summary>
    public static Guid? EntryOf(DocumentDto document) => Origins.TryGetValue(document, out var origin) ? origin.Entry : null;

    /// <summary>
    /// What a page changes and sends back of a document. A draft that waits is shown with what the server will most likely put where its words say nothing (the currency, the tax case, the language,
    /// the e-invoice); that is a guess and never becomes something the person chose, so it is left out here again and the server decides.
    /// </summary>
    public static DocumentInput AsWritten(DocumentDto document, DocumentInput filled)
    {
        if (!Origins.TryGetValue(document, out var origin))
        {
            return filled;
        }

        var words = origin.Words;
        return filled with
        {
            DocumentDate = words.DocumentDate, Currency = OrNothing(words.Currency, filled.Currency), TaxCase = OrNothing(words.TaxCase, filled.TaxCase), Language = OrNothing(words.Language, filled.Language),
            EInvoiceFormat = words.EInvoiceFormat,
        };

        static string? OrNothing(string? said, string? shown) => string.IsNullOrWhiteSpace(said) ? null : shown;
    }

    /// <summary>
    /// The draft of an entry as a page shows it: the words of the person over what the server said about the document (its number, when it was made). It has no actions, for nothing can be done with
    /// it before it arrived.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="before">The document of the cache; null: this computer never had the whole of it, or it is new.</param>
    /// <returns>Null: the words cannot be read.</returns>
    public static DocumentDto? DocumentOf(OutboxEntry entry, DocumentDto? before)
    {
        if (Known.TryGetValue(entry, out var drawn) && ReferenceEquals(drawn.Before, before))
        {
            return drawn.Document;
        }

        var input = InputOf(entry);
        var document = input is not null && DocumentKinds.Find(entry.Kind) is { } type ? Draw(entry, type, input, before) : null;
        Known.AddOrUpdate(entry, new Drawn(before, document));
        if (document is not null)
        {
            Origins.AddOrUpdate(document, new Origin(entry.Id, input!));
        }

        return document;
    }

    /// <summary>
    /// The server has these words already: an earlier try arrived, and its answer got lost for longer than the server remembers a key. Both are compared as the server stores them, for it rounds and
    /// leaves out what is empty.
    /// </summary>
    public static bool SaysTheSame(OutboxEntry entry, JsonElement current)
    {
        try
        {
            if (current.Deserialize(DocumentJson.Default.DocumentDto) is not { } there || InputOf(entry) is not { } input || DocumentKinds.Find(entry.Kind) is not { } type)
            {
                return false;
            }

            return SaysTheSame(type, entry, input, there);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The input as the server stores it: a text line has words and nothing else, and amounts have as many places as the server keeps. What the page shows and what is compared is then the same as there.
    /// </summary>
    private static DocumentInput AsStored(DocumentInput input) => input with
    {
        DiscountPercent = input.DiscountPercent is { } percent ? Rounding.Commercial(percent, 2) : null, DiscountAmount = input.DiscountAmount is { } amount ? Rounding.Commercial(amount, 2) : null,
        CashDiscountPercent = Rounding.Commercial(input.CashDiscountPercent, 2),
        Lines = [.. (input.Lines ?? []).Select(line => line.Kind == DocumentLineKind.Text
            ? line with { ItemId = null, ItemNumber = null, Quantity = 0, Unit = null, UnitPrice = 0, DiscountPercent = 0, TaxCase = null, RateClass = null }
            : line with { Quantity = Rounding.Commercial(line.Quantity, 3), UnitPrice = Rounding.Commercial(line.UnitPrice, 4), DiscountPercent = Rounding.Commercial(line.DiscountPercent, 2) })],
    };

    /// <summary>The words of the entry are those of the document of the server, but for what they leave to it.</summary>
    public static bool SaysTheSame(OutboxEntry entry, DocumentDto there) =>
        InputOf(entry) is { } input && DocumentKinds.Find(entry.Kind) is { } type && SaysTheSame(type, entry, input, there);

    private static bool SaysTheSame(DocumentTypeInfo type, OutboxEntry entry, DocumentInput input, DocumentDto there)
    {
        // a reference nobody gave is the one of the customer, and with the case of the document the server proposes those of the lines
        var isCaseOpen = string.IsNullOrWhiteSpace(input.TaxCase);
        var said = input with
        {
            BuyerReference = string.IsNullOrWhiteSpace(input.BuyerReference) ? input.Contact?.BuyerReference : input.BuyerReference,
            Lines = [.. (input.Lines ?? []).Select(line => isCaseOpen && string.IsNullOrWhiteSpace(line.TaxCase) ? line with { TaxCase = there.Lines.FirstOrDefault(known => known.Id == line.Id)?.OwnTaxCase } : line)],
        };
        return JsonNode.DeepEquals(Plain(DocumentService.InputOf(there)), Plain(DocumentService.InputOf(Draw(entry, type, said, there))));
    }

    /// <summary>
    /// What a new document starts with while the server is away: the last thing it said for a new one of this type, with the days moved to today, and the contact as the cache knows it.
    /// </summary>
    /// <exception cref="BusinessException">The server never said it on this computer.</exception>
    public static DocumentInput Start(string type, Guid? contact)
    {
        if (Lookups.NewDocument(type) is not { } known)
        {
            throw new BusinessException(T("Der erste Entwurf braucht einmal den Server, danach geht es auch ohne Netz.", "The first draft needs the server once, after that it works offline too."));
        }

        var moved = known.DocumentDate is { } day ? AppClock.Today.DayNumber - day.DayNumber : 0;
        DateOnly? Moved(DateOnly? date) => date is { } at && at.DayNumber + moved > 0 ? at.AddDays(moved) : date;
        var blank = known with
        {
            Id = null, Revision = null, DocumentDate = AppClock.Today, ValidUntil = Moved(known.ValidUntil), DueDate = Moved(known.DueDate), SupplyDate = Moved(known.SupplyDate), SupplyDateTo = Moved(known.SupplyDateTo),
            Lines = [.. (known.Lines ?? []).Select(line => line with { Id = Guid.CreateVersion7() })],
        };
        if (contact is not { } chosen)
        {
            return blank;
        }

        return ContactService.Find(chosen) is { } its ? ForContact(blank, its)
            : throw new BusinessException(T("Diesen Kontakt kennt dieser Computer noch nicht, dafür braucht es den Server.", "This computer doesn’t know the contact yet, that takes the server."));
    }

    /// <summary>As the server does it, with what a contact in the cache tells. A billing or shipping address of its own and a tax case that follows from the country are not among it.</summary>
    private static DocumentInput ForContact(DocumentInput blank, ContactDto contact)
    {
        var person = contact.Kind == ContactKind.Company ? contact.MainContactName : null;
        var terms = Lookups.PaymentTerms;
        var term = contact.PaymentTermDays is { } days ? terms?.Where(known => known.NetDays == days).OrderByDescending(known => known.IsDefault).ThenBy(known => known.SortOrder).FirstOrDefault() : null;
        return blank with
        {
            ContactId = contact.Id,
            Contact = new DocumentPartyDto
            {
                Number = contact.Number, Name = contact.Name, NameLine2 = contact.Addition, ContactPerson = person, Email = contact.Email, Country = contact.Country, IsBusiness = contact.IsBusiness,
                VatId = contact.VatId, TaxNumber = contact.TaxNumber, BuyerReference = contact.BuyerReference, InvoiceEmail = contact.InvoiceEmail, Language = contact.Language,
            },
            BillingAddress = new DocumentAddressDto
            {
                Name = contact.Name, NameLine2 = contact.Addition, ContactPerson = person, Street = contact.Street, PostalCode = contact.PostalCode, City = contact.City, Country = contact.Country,
            },
            TaxCase = DocumentService.IsSalesCase(contact.TaxCase) ? contact.TaxCase : blank.TaxCase, Language = contact.Language ?? blank.Language,
            PaymentTermDays = contact.PaymentTermDays ?? blank.PaymentTermDays, CashDiscountPercent = contact.PaymentTermDays is null ? blank.CashDiscountPercent : term?.CashDiscountPercent ?? 0,
            CashDiscountDays = contact.PaymentTermDays is null ? blank.CashDiscountDays : term?.CashDiscountDays ?? 0,
        };
    }

    private static DocumentDto Draw(OutboxEntry entry, DocumentTypeInfo type, DocumentInput written, DocumentDto? before)
    {
        var input = AsStored(written);
        // what the words leave open the server takes from the customer: what it said for the one before is no word about another one
        var its = before is not null && input.ContactId == before.ContactId ? before : null;
        var taxCase = string.IsNullOrWhiteSpace(input.TaxCase) ? its?.TaxCase : input.TaxCase;
        var counted = input with { TaxCase = taxCase };
        var lines = new List<DocumentLineDto>();
        foreach (var line in input.Lines ?? [])
        {
            var isText = line.Kind == DocumentLineKind.Text;
            var decision = isText ? null : DocumentService.DecisionOf(counted, line, type.IsPurchase);
            lines.Add(new DocumentLineDto
            {
                Id = line.Id ?? Guid.Empty, Position = lines.Count + 1, Kind = line.Kind, ItemId = line.ItemId, ItemNumber = line.ItemNumber, Name = line.Name ?? "", Description = line.Description,
                Quantity = line.Quantity, Unit = line.Unit, UnitPrice = line.UnitPrice, DiscountPercent = line.DiscountPercent,
                TaxCase = decision?.CaseKey, OwnTaxCase = line.TaxCase, RateClass = isText ? null : string.IsNullOrWhiteSpace(line.RateClass) ? TaxRateClasses.Standard : line.RateClass,
                TaxPercent = decision?.Percent ?? 0, TaxCategory = decision?.Category, Amount = DocumentService.AmountOf(line), StatedAmount = line.StatedAmount, SourceLineId = line.SourceLineId,
                Fields = line.Fields ?? new Dictionary<string, JsonElement>(), Extensions = line.Extensions ?? new Dictionary<string, JsonElement>(),
            });
        }

        var sums = DocumentService.TotalsOf(counted, type.Type);
        var totals = sums.Totals;
        var day = input.DocumentDate ?? before?.DocumentDate ?? DateOnly.FromDateTime(entry.CreatedAt.LocalDateTime);
        var state = before?.State ?? type.States()[0].Key;
        return new DocumentDto
        {
            Id = entry.RecordId, TypeId = type.Type, Kind = before?.Kind ?? DocumentKind.Regular, Phase = DocumentPhase.Draft, State = state, StateLabel = before?.StateLabel, StateChangedAt = before?.StateChangedAt,
            Number = before?.Number, NumberRange = before?.NumberRange, DocumentDate = day, SupplyDate = input.SupplyDate, SupplyDateTo = input.SupplyDateTo,
            DueDate = input.DueDate ?? DocumentMath.DueDate(day, input.PaymentTermDays), ValidUntil = input.ValidUntil, ContactId = input.ContactId, Contact = input.Contact,
            BillingAddress = input.BillingAddress, ShippingAddress = input.ShippingAddress, Seller = before?.Seller, Currency = input.Currency ?? before?.Currency ?? Lookups.NewDocument(type.Type)?.Currency ?? Session.Company?.Currency ?? "EUR",
            PriceMode = input.PriceMode, TaxCase = taxCase, ExemptionReason = input.ExemptionReason, EInvoiceFormat = input.EInvoiceFormat ?? its?.EInvoiceFormat ?? EInvoiceFormat.None,
            BuyerReference = input.BuyerReference, DiscountPercent = input.DiscountPercent, DiscountAmount = input.DiscountAmount, DiscountLabel = input.DiscountLabel, PaymentTermDays = input.PaymentTermDays,
            CashDiscountPercent = input.CashDiscountPercent, CashDiscountDays = input.CashDiscountDays, Reference = input.Reference, Subject = input.Subject, IntroText = input.IntroText,
            ClosingText = input.ClosingText, Language = input.Language ?? its?.Language, Fields = input.Fields ?? new Dictionary<string, JsonElement>(), Stated = input.Stated, Lines = lines,
            Totals = new DocumentTotalsDto(totals.LinesTotal, totals.Discount, totals.Net, totals.Tax, totals.Gross,
                [.. totals.TaxLines.Select(line => new DocumentTaxLineDto(line.CaseKey, line.Percent, line.Category, line.Net, line.Tax, line.Gross, line.SelfAssessedTax, ""))],
                sums.CashDiscount is { } early ? new DocumentCashDiscountDto(input.CashDiscountPercent, input.CashDiscountDays, early.Amount, early.Payable, early.Until) : null) { Payable = totals.Payable },
            Notes = [.. sums.Notes.Select(note => new DocumentNoteDto("", note))],
            CreatedBy = before?.CreatedBy, Revision = entry.BaseRevision, Created = before?.Created ?? entry.CreatedAt.UtcDateTime, Updated = entry.ChangedAt.UtcDateTime,
        };
    }

    /// <summary>Without what is empty, and every number written one way.</summary>
    private static JsonNode? Plain(DocumentInput input)
    {
        return Of(JsonSerializer.SerializeToNode(input with { Id = null, Revision = null }, DocumentJson.Default.DocumentInput));

        static JsonNode? Of(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject fields:
                    var kept = new JsonObject();
                    foreach (var (key, value) in fields.OrderBy(field => field.Key, StringComparer.Ordinal))
                    {
                        if (Of(value) is { } full)
                        {
                            kept[key] = full;
                        }
                    }

                    return kept.Count > 0 ? kept : null;
                case JsonArray entries:
                    var list = new JsonArray();
                    foreach (var entry in entries)
                    {
                        list.Add(Of(entry));
                    }

                    return list.Count > 0 ? list : null;
                case JsonValue value when value.GetValueKind() == JsonValueKind.Number:
                    var text = value.ToJsonString();
                    return decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
                        ? number == 0 ? null : JsonValue.Create(number.ToString("0.############################", System.Globalization.CultureInfo.InvariantCulture)) : JsonValue.Create(text);
                case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                    return value.GetValue<string>().Trim() is { Length: > 0 } words ? JsonValue.Create(words) : null;
                default:
                    return node?.DeepClone();
            }
        }
    }

    /// <summary>The entry a document was made from, and its words.</summary>
    private sealed record Origin(Guid Entry, DocumentInput Words);

    private sealed record Drawn(DocumentDto? Before, DocumentDto? Document);
}
