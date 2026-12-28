using MatBiz.Contracts.Documents;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;

namespace MatBiz.Core.Business;

/// <summary>When a document has to be paid, and what is taken off for paying early.</summary>
public sealed record DocumentTerms(int NetDays, decimal CashDiscountPercent, int CashDiscountDays)
{
    /// <summary>The terms the company set as the usual ones; null: they are not known.</summary>
    public static DocumentTerms? UsualOf(IEnumerable<PaymentTermDto>? terms) =>
        terms?.FirstOrDefault(term => term.IsDefault) is { } usual ? new DocumentTerms(usual.NetDays, usual.CashDiscountPercent, usual.CashDiscountDays) : null;

    public static DocumentTerms Of(DocumentInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new DocumentTerms(input.PaymentTermDays, input.CashDiscountPercent, input.CashDiscountDays);
    }

    internal DocumentInput On(DocumentInput input) => input with { PaymentTermDays = NetDays, CashDiscountPercent = CashDiscountPercent, CashDiscountDays = CashDiscountDays };
}

/// <summary>
/// What an answer of the server changes in a document somebody is typing in. It comes a moment after the question, and the person goes on meanwhile. So each of these takes the state of <c>now</c>,
/// touches only the fields the question was about, and leaves alone what is another one there than it was when the server was asked: that was typed since. Whether an answer still counts (another
/// customer, item or price mode may have been chosen) the page knows.
/// </summary>
public static class DocumentAnswers
{
    /// <summary>
    /// The document with a customer, by the rule of the server: its names and addresses, its tax case, its language and its e-invoice. The first customer only fills what nobody touched: terms that
    /// are not the <paramref name="usual"/> ones, a due date and a buyer reference stay, and with that reference the document is an XRechnung. The next one brings its own.
    /// </summary>
    /// <param name="asked">The document when the server was asked.</param>
    /// <param name="now">The document now.</param>
    /// <param name="its">What a new document for this customer starts with.</param>
    /// <param name="usual">The terms of a document without a customer; null: not known, then the ones of the customer count.</param>
    public static DocumentInput WithContact(DocumentInput asked, DocumentInput now, DocumentInput its, DocumentTerms? usual)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(its);
        var isFirst = asked.ContactId is null;
        var terms = DocumentTerms.Of(now);
        var areTermsKept = terms != DocumentTerms.Of(asked) || (isFirst && usual is not null && terms != usual);
        var taxCase = now.TaxCase == asked.TaxCase ? its.TaxCase : now.TaxCase;
        var reference = its.BuyerReference ?? its.Contact?.BuyerReference;
        var format = isFirst && its.EInvoiceFormat is not null && !string.IsNullOrWhiteSpace(now.BuyerReference) ? EInvoiceFormat.XRechnung : its.EInvoiceFormat;
        return (areTermsKept ? terms : DocumentTerms.Of(its)).On(now) with
        {
            ContactId = its.ContactId, Contact = its.Contact, Language = its.Language,
            BillingAddress = Address(asked.BillingAddress, now.BillingAddress, its.BillingAddress), ShippingAddress = Address(asked.ShippingAddress, now.ShippingAddress, its.ShippingAddress),
            TaxCase = taxCase, ExemptionReason = DocumentService.NeedsReason(taxCase) || now.ExemptionReason != asked.ExemptionReason ? now.ExemptionReason : null,
            DueDate = isFirst || now.DueDate != asked.DueDate ? now.DueDate : null,
            BuyerReference = now.BuyerReference != asked.BuyerReference ? now.BuyerReference : isFirst ? now.BuyerReference ?? reference : reference,
            EInvoiceFormat = now.EInvoiceFormat == asked.EInvoiceFormat ? format : now.EInvoiceFormat,
        };
    }

    /// <summary>The document without its customer: everything that came with it goes, so the next one is a first one again. That a small business charges no tax has nothing to do with a customer.</summary>
    public static DocumentInput WithoutContact(DocumentInput now, DocumentTerms? usual)
    {
        ArgumentNullException.ThrowIfNull(now);
        return (usual ?? DocumentTerms.Of(now)).On(now) with
        {
            ContactId = null, Contact = null, BillingAddress = null, ShippingAddress = null, TaxCase = now.TaxCase == TaxCaseKeys.SmallBusiness ? now.TaxCase : null, ExemptionReason = null,
            DueDate = null, BuyerReference = null,
        };
    }

    /// <summary>The document with its prices the other way: only the mode and the prices of the lines, each found by its id. The lines may have another order by now, and some may be gone.</summary>
    public static DocumentInput WithPriceMode(DocumentInput now, DocumentInput converted)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(converted);
        var prices = converted.Lines.Where(line => line.Id is not null).ToDictionary(line => line.Id!.Value, line => line.UnitPrice);
        return now with
        {
            PriceMode = converted.PriceMode,
            Lines = [.. now.Lines.Select(line => line.Id is { } id && prices.TryGetValue(id, out var price) && price != line.UnitPrice ? line with { UnitPrice = price } : line)],
        };
    }

    /// <summary>The lines somebody moved or took out while a scan was saved, with what the scan did: its line as it is now, or a new one at the end. One that was taken out meanwhile stays out.</summary>
    public static IReadOnlyList<DocumentLineInput> WithScanned(IReadOnlyList<DocumentLineInput> now, DocumentLineInput scanned, bool isNew)
    {
        ArgumentNullException.ThrowIfNull(now);
        return isNew ? [.. now, scanned] : [.. now.Select(line => line.Id == scanned.Id ? scanned : line)];
    }

    /// <summary>
    /// The price of the line was agreed in the document before it (an order, a quote): it stays whatever the quantity, the day or the customer, as long as the line has the item it was agreed for.
    /// The server keeps to the same rule: it always knows the line before, this computer only when somebody opened that document here.
    /// </summary>
    /// <param name="source">The line of the document before; null: not known here, then the price counts as agreed.</param>
    public static bool IsAgreed(DocumentLineInput line, Guid? item, DocumentLineDto? source = null)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line is { Kind: DocumentLineKind.Item, SourceLineId: not null, ItemId: not null } && line.ItemId == item && (source is null || source.ItemId == item);
    }

    /// <summary>The price in the field is the one the list had until now, so another one of the list takes its place. Everything else somebody typed.</summary>
    /// <param name="isEmpty">Nothing stands in the field.</param>
    /// <param name="shown">The price in the field; null: none that can be read.</param>
    /// <param name="list">The price the list had until now; null: none.</param>
    public static bool FollowsList(bool isEmpty, decimal? shown, decimal? list) => list is null ? isEmpty : shown == list;

    /// <summary>Words typed in place of an item become the name of the line: when it has none, or still the one the item brought (<paramref name="itsName"/>). A name of one's own stays.</summary>
    public static bool TakesWords(string? name, string? itsName) => string.IsNullOrWhiteSpace(name) || (itsName is not null && name.Trim() == itsName.Trim());

    /// <summary>The address of the customer, but for the fields of it somebody typed since.</summary>
    private static DocumentAddressDto? Address(DocumentAddressDto? asked, DocumentAddressDto? now, DocumentAddressDto? its)
    {
        if (now == asked)
        {
            return its;
        }

        var (before, here, there) = (asked ?? new DocumentAddressDto(), now ?? new DocumentAddressDto(), its ?? new DocumentAddressDto());
        string? Of(Func<DocumentAddressDto, string?> field) => field(here) == field(before) ? field(there) : field(here);
        return there with
        {
            Name = Of(address => address.Name), NameLine2 = Of(address => address.NameLine2), Street = Of(address => address.Street), PostalCode = Of(address => address.PostalCode),
            City = Of(address => address.City), Country = Of(address => address.Country),
        };
    }
}
