using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Web;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Lists;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Items;
using MatBiz.Domain.Tax;

namespace MatBiz.Tests;

/// <summary>
/// The quotes, orders, invoices and credit notes of one company of <see cref="FakeMatBiz"/>, by the rules of the server as far as the program meets them: drafts, numbers, actions, chains, the PDF. It
/// calculates with MatBiz.Domain, as the server does. In the stream every one of them is a <c>kernel.document</c> with an id and a revision and nothing else.
/// </summary>
internal sealed class FakeDocuments(Lock gate, FakeNotes stream, FakeModules modules)
{
    private const string Stream = "kernel.document";

    private readonly Dictionary<Guid, SampleDocument> _documents = [];
    private readonly HashSet<Guid> _deleted = [];
    private readonly Dictionary<string, int> _numbers = new() { [DocumentKinds.Quote] = 194, [DocumentKinds.Order] = 298, [DocumentKinds.Invoice] = 432, [DocumentKinds.CreditNote] = 13, [DocumentKinds.PurchaseOrder] = 74 };

    /// <summary>The payment terms of the company.</summary>
    public List<PaymentTermDto> Terms { get; set; } = SampleCompany.PaymentTerms();

    /// <summary>What the person may do with documents; an action needs its right to be offered.</summary>
    public Func<string, bool> Has { get; set; } = _ => true;

    public IReadOnlyList<DocumentDto> All
    {
        get
        {
            lock (gate)
            {
                return [.. _documents.Values.Select(known => known.Document)];
            }
        }
    }

    public static bool IsPath(string path) => path == "payment-terms" || TypeOf(path) is not null;

    public DocumentDto Find(Guid id)
    {
        lock (gate)
        {
            return _documents[id].Document;
        }
    }

    public void AddSample()
    {
        lock (gate)
        {
            foreach (var known in SampleCompany.Documents())
            {
                Store(known);
            }
        }
    }

    /// <summary>Somebody else writes a document.</summary>
    public DocumentDto Add(string type, DocumentInput input, string? state = null)
    {
        lock (gate)
        {
            return Store(new SampleDocument(Make(type, Guid.NewGuid(), input, state ?? FirstOf(type), null))).Document;
        }
    }

    /// <summary>Somebody else changes a document, or its mail went out: the revision goes on.</summary>
    public DocumentDto Change(Guid id, Func<DocumentDto, DocumentDto> change)
    {
        lock (gate)
        {
            var known = _documents[id];
            return Store(known with { Document = change(known.Document) with { Revision = known.Document.Revision + 1 } }).Document;
        }
    }

    /// <summary>The customer paid.</summary>
    public void Pay(Guid id, decimal amount)
    {
        lock (gate)
        {
            var known = _documents[id];
            var paid = known.Paid + amount;
            var state = paid >= known.Document.Totals.Payable ? InvoiceStates.Paid : InvoiceStates.PartiallyPaid;
            Store(known with { Document = InState(known.Document, state), Paid = paid });
        }
    }

    public void Delete(Guid id)
    {
        lock (gate)
        {
            Remove(id);
        }
    }

    internal bool IsThere(Guid id) => _documents.ContainsKey(id);

    /// <summary>A document as it is, with the id it has.</summary>
    internal void Put(SampleDocument known) => Store(known);

    /// <summary>What came in or was delivered moves an order on.</summary>
    internal void SetState(Guid id, string state)
    {
        if (_documents[id].Document.State != state)
        {
            Store(_documents[id] with { Document = InState(_documents[id].Document, state) });
        }
    }

    /// <summary>The PDF or a picture; null for any other path.</summary>
    internal HttpResponseMessage? File(string path, string query) => SampleAnswers.File(path, query, id => Guid.TryParse(id, out var wanted) ? _documents.GetValueOrDefault(wanted)?.Document : null);

    internal FakeAnswer Answer(string method, string path, string query, JsonObject? body)
    {
        if (path == "payment-terms")
        {
            return Ok(Terms, DocumentJson.Default.ListPaymentTermDto);
        }

        var type = TypeOf(path)!;
        var parts = path.Split('/')[2..];
        switch (method, parts)
        {
            case ("GET", []):
                return List(path, HttpUtility.ParseQueryString(query));
            case ("POST", []):
                return Create(type, body!.Deserialize(DocumentJson.Default.DocumentInput)!);
            case ("POST", ["prepare"]):
                return Prepare(type, body!.Deserialize(DocumentJson.Default.PrepareInput)!);
            case ("POST", ["price-mode"]):
                return Ok(Switch(body!.Deserialize(DocumentJson.Default.PriceModeInput)!), DocumentJson.Default.PriceModeResult);
            case ("POST", ["from"]):
                var wanted = body!.Deserialize(DocumentJson.Default.SuccessorInput)!;
                return Successor(type, wanted.Sources[0], wanted.Lines, wanted.Id);
            case ("POST", ["line"]) when type == DocumentKinds.PurchaseOrder:
                return LineOf(body!.Deserialize(DocumentJson.Default.LineRequest)!);
        }

        if (!Guid.TryParse(parts[0], out var id) || !_documents.TryGetValue(id, out var known) || known.Document.TypeId != type)
        {
            return FakeAnswer.NotFound;
        }

        return (method, parts[1..]) switch
        {
            ("GET", []) => Ok(Seen(known.Document)),
            ("PUT", []) => Change(known, body!),
            ("DELETE", []) => Without(type, "write") ?? Changed(known, body) ?? (known.Document.Phase != DocumentPhase.Draft ? FakeAnswer.Refused("document_issued") : Remove(id)),
            ("GET", ["chain"]) => Ok(SampleCompany.ChainOf(id, _documents.Values), DocumentJson.Default.DocumentChainDto),
            ("GET", ["balance"]) => Ok(SampleCompany.BalanceOf(known.Document, known.Paid), DocumentJson.Default.InvoiceBalanceDto),
            ("GET", ["open-quantities"]) => HttpUtility.ParseQueryString(query)["target"] is DocumentKinds.Quote or DocumentKinds.Order or DocumentKinds.Invoice or DocumentKinds.CreditNote
                ? Ok(OpenOf(known.Document, HttpUtility.ParseQueryString(query)["target"]!), DocumentJson.Default.ListDocumentOpenQuantity) : new FakeAnswer(HttpStatusCode.NotFound, null, ApiCodes.NotFound, "target"),
            ("POST", ["order"]) => Order(known, body!.Deserialize(DocumentJson.Default.QuoteToOrderInput)!),
            ("POST", ["counter"]) => type is DocumentKinds.Quote or DocumentKinds.Order ? FakeAnswer.Refused("counter_not_supported") : Counter(known.Document, body!.Deserialize(DocumentJson.Default.CounterInput)!, isDraft: true),
            ("POST", ["actions", var action]) => Act(known, action, body!),
            _ => FakeAnswer.NotFound,
        };
    }

    internal static string? TypeOf(string path) => path.Split('/') switch
    {
        ["sales", "quotes", ..] => DocumentKinds.Quote,
        ["sales", "orders", ..] => DocumentKinds.Order,
        ["invoicing", "invoices", ..] => DocumentKinds.Invoice,
        ["invoicing", "credit-notes", ..] => DocumentKinds.CreditNote,
        ["purchasing", "orders", ..] => DocumentKinds.PurchaseOrder,
        _ => null,
    };

    private static string FirstOf(string type) => type == DocumentKinds.Order ? OrderStates.Open : QuoteStates.Draft;

    /// <summary>A quote and an order have their number from the beginning, an invoice gets it when it is issued.</summary>
    private DocumentDto Make(string type, Guid id, DocumentInput input, string state, DocumentDto? before, DocumentKind? kind = null, Guid? counterOf = null)
    {
        var number = before?.Number ?? (type is DocumentKinds.Quote or DocumentKinds.Order || SampleCompany.PhaseOf(type, state) != DocumentPhase.Draft
            ? string.Create(CultureInfo.InvariantCulture, $"{type switch { DocumentKinds.Quote => "AN", DocumentKinds.Order => "AU", DocumentKinds.Invoice => "RE", DocumentKinds.PurchaseOrder => "B", _ => "GS" }}-2026-{_numbers[type]++:0000}")
            : null);
        var known = string.IsNullOrWhiteSpace(input.BuyerReference) ? input with { BuyerReference = input.Contact?.BuyerReference } : input;
        known = known with
        {
            // a text line has words and nothing else, and amounts have two places
            DiscountPercent = known.DiscountPercent is { } percent and not 0 ? Rounding.Commercial(percent, 2) : null, DiscountAmount = known.DiscountAmount is { } amount and not 0 ? Rounding.Commercial(amount, 2) : null,
            CashDiscountPercent = Rounding.Commercial(known.CashDiscountPercent, 2),
            Lines = [.. (known.Lines ?? []).Select(line => line.Kind != DocumentLineKind.Text ? line
                : line with { ItemId = null, ItemNumber = null, Quantity = 0, Unit = null, UnitPrice = 0, DiscountPercent = 0, RateClass = null })],
        };
        return SampleCompany.DocumentOf(type, id, known, number, state, (before?.Revision ?? 0) + 1, before?.LastSentDate, before, kind ?? before?.Kind, counterOf);
    }

    internal static string RightOf(string type, string what) => $"{type switch { DocumentKinds.Quote => "sales.quotes", DocumentKinds.Order => "sales.orders", DocumentKinds.Delivery => "sales.deliveries", DocumentKinds.PurchaseOrder => "purchasing", _ => "invoicing" }}.{(type == DocumentKinds.PurchaseOrder && what == "issue" ? "write" : what)}";

    /// <summary>What fixes a document or takes one back needs the right to issue, any other step the one to write.</summary>
    private static string RightFor(string type, DocumentActionDto action) => RightOf(type, action.Effect is DocumentEffect.Issue or DocumentEffect.Counter ? "issue" : "write");

    /// <summary>The refusal of somebody who lacks a right; null: they have it.</summary>
    private FakeAnswer? Without(string type, string what) => Has(RightOf(type, what)) ? null : new FakeAnswer(HttpStatusCode.Forbidden, null, ApiCodes.Forbidden);

    private DocumentDto InState(DocumentDto document, string state, string? reason = null) =>
        Make(document.TypeId, document.Id, DocumentService.InputOf(document) with { DocumentDate = document.DocumentDate }, state, document) with { StateReason = reason ?? document.StateReason };

    private DocumentDto Seen(DocumentDto document) => document with
    {
        Actions = [.. document.Actions.Where(action => Has(RightFor(document.TypeId, action)))],
    };

    private SampleDocument Store(SampleDocument known)
    {
        _documents[known.Document.Id] = known;
        stream.Log(Stream, known.Document.Id, known.Document.Revision, isDeleted: false);
        return known;
    }

    private FakeAnswer Remove(Guid id)
    {
        stream.Log(Stream, id, _documents[id].Document.Revision + 1, isDeleted: true);
        _documents.Remove(id);
        _deleted.Add(id);
        return FakeAnswer.Done;
    }

    private FakeAnswer List(string path, System.Collections.Specialized.NameValueCollection query)
    {
        var type = TypeOf(path)!;
        var size = int.Parse(query["pageSize"] ?? "25", CultureInfo.InvariantCulture);
        var page = int.Parse(query["page"] ?? "1", CultureInfo.InvariantCulture);
        var all = _documents.Values.Where(known => known.Document.TypeId == type || (type == DocumentKinds.Invoice && known.Document.TypeId == DocumentKinds.CreditNote))
            .OrderByDescending(known => known.Document.DocumentDate).ThenByDescending(known => known.Document.Number is null).ThenByDescending(known => known.Document.Number, StringComparer.Ordinal).ToList();
        return Ok(new PageResult<InvoiceListItem>([.. all.Skip((page - 1) * size).Take(size).Select(known => SampleCompany.RowOf(known.Document, known.Paid))], all.Count, all.Count, page, size), DocumentJson.Default.PageResultInvoiceListItem);
    }

    /// <summary>
    /// What a new one starts with. The server leaves out what it fills in when the document is saved (currency, language, the buyer reference of the customer) and gives no line an id: the days and
    /// the ids of the one that was copied belong to that one.
    /// </summary>
    private FakeAnswer Prepare(string type, PrepareInput wanted)
    {
        if (Without(type, "write") is { } refused)
        {
            return refused;
        }

        if (wanted.CopyOf is { } copyOf)
        {
            if (!_documents.TryGetValue(copyOf, out var known) || known.Document.TypeId != type)
            {
                return FakeAnswer.NotFound;
            }

            var input = DocumentService.InputOf(known.Document);
            return Ok(input with
            {
                Id = null, Revision = null, DocumentDate = AppClock.Today, DueDate = null, SupplyDate = null, SupplyDateTo = null, Stated = null,
                BuyerReference = input.BuyerReference == input.Contact?.BuyerReference ? null : input.BuyerReference,
                ValidUntil = input.ValidUntil is { } until ? AppClock.Today.AddDays(Math.Max(0, until.DayNumber - known.Document.DocumentDate.DayNumber)) : null,
                Fields = input.Fields?.Where(field => field.Key != SalesDocuments.DeliveryDate).ToDictionary(),
                Lines = [.. input.Lines.Select(line => line with { Id = null, SourceLineId = null, StatedAmount = null })],
            }, DocumentJson.Default.DocumentInput);
        }

        var empty = new DocumentInput
        {
            DocumentDate = AppClock.Today, PaymentTermDays = SampleCompany.PaymentTerms().Single(term => term.IsDefault).NetDays,
            ValidUntil = type == DocumentKinds.Quote ? AppClock.Today.AddDays(30) : null, IntroText = "vielen Dank für dein Vertrauen.",
        };
        if (wanted.ContactId is not { } contact)
        {
            return Ok(empty, DocumentJson.Default.DocumentInput);
        }

        if (modules.Contacts.FirstOrDefault(known => known.Id == contact) is not { } customer)
        {
            return new FakeAnswer(HttpStatusCode.NotFound, null, ApiCodes.NotFound, "ContactId");
        }

        var its = SampleCompany.InputFor(customer, modules.AddressesOf(contact));
        return Ok(its with
        {
            Currency = null, BuyerReference = null, ValidUntil = empty.ValidUntil, IntroText = empty.IntroText, ShippingAddress = its.ShippingAddress == its.BillingAddress ? null : its.ShippingAddress,
            TaxCase = type == DocumentKinds.PurchaseOrder ? TaxCaseKeys.Input : its.TaxCase ?? TaxEngine.Suggest(TaxProfiles.Find("DE")!, new TaxSituation(TaxDirection.Output, false, "DE123456788", false, customer.Country ?? "DE", customer.IsBusiness, customer.VatId, SupplyKind.Goods)),
            EInvoiceFormat = type == DocumentKinds.Invoice ? FormatFor(its.Contact, null) : null,
        }, DocumentJson.Default.DocumentInput);
    }

    /// <summary>A line of an order to a supplier: the price is the one its terms name, never the one of a sale.</summary>
    private FakeAnswer LineOf(LineRequest wanted)
    {
        if (modules.Items.FirstOrDefault(known => known.Id == wanted.ItemId) is not { } item)
        {
            return new FakeAnswer(HttpStatusCode.NotFound, null, ApiCodes.NotFound, "ItemId");
        }

        var condition = modules.Stock.Data.Conditions.Find(known => known.ItemId == item.Id && known.SupplierId == wanted.Input.ContactId);
        return Ok(new DocumentLineInput
        {
            Name = item.Name, Description = item.ShortDescription, ItemId = item.Id, ItemNumber = item.Number, Unit = item.UnitLabel, Quantity = wanted.Quantity, RateClass = item.RateClass,
            UnitPrice = wanted.UnitPrice ?? condition?.Price ?? item.PurchasePrice ?? 0,
            Fields = condition?.SupplierSku is { } number ? new Dictionary<string, JsonElement> { [Contracts.Purchasing.PurchasingDocuments.SupplierSku] = JsonSerializer.SerializeToElement(number) } : null,
        }, DocumentJson.Default.DocumentLineInput);
    }

    /// <summary>An authority has a buyer reference and wants an XRechnung, a company gets ZUGFeRD, anybody else none.</summary>
    private static EInvoiceFormat FormatFor(DocumentPartyDto? party, string? reference) =>
        !string.IsNullOrWhiteSpace(reference ?? party?.BuyerReference) ? EInvoiceFormat.XRechnung : party?.IsBusiness == true ? EInvoiceFormat.Zugferd : EInvoiceFormat.None;

    /// <summary>
    /// The prices the other way: an agreed one, also of a line without an item, is converted at the rate of its line, one that is the price of its item becomes the price the item has the other way, and any other keeps its number:
    /// the answer names those lines.
    /// </summary>
    private PriceModeResult Switch(PriceModeInput wanted)
    {
        var (asked, kept) = (wanted.Input, new List<Guid>());
        if (asked.PriceMode == wanted.PriceMode)
        {
            return new PriceModeResult(asked, []);
        }

        return new PriceModeResult(asked with { PriceMode = wanted.PriceMode, Lines = [.. asked.Lines.Select(line => Turned(line with { Id = line.Id ?? Guid.NewGuid() }))] }, kept);

        DocumentLineInput Turned(DocumentLineInput line)
        {
            if (line.Kind == DocumentLineKind.Text)
            {
                return line;
            }

            if (asked.Id is not null && line.SourceLineId is { } source && _documents.Values.SelectMany(known => known.Document.Lines).Any(agreed => agreed.Id == source && agreed.ItemId == line.ItemId)
                && DocumentService.PercentOf(asked, line) is { } percent)
            {
                return line with { UnitPrice = ItemMath.Convert(line.UnitPrice, asked.PriceMode, wanted.PriceMode, percent) };
            }

            var quantity = line.Quantity == 0 ? 1 : Math.Abs(line.Quantity);
            if (modules.Items.FirstOrDefault(item => item.Id == line.ItemId) is { } known && modules.PricesOf(known.Id) is var tiers && DocumentService.PriceFor(asked, known, tiers, quantity) == line.UnitPrice
                && DocumentService.PriceFor(asked with { PriceMode = wanted.PriceMode }, known, tiers, quantity) is { } price)
            {
                return line with { UnitPrice = price };
            }

            kept.Add(line.Id!.Value);
            return line;
        }
    }

    private FakeAnswer Create(string type, DocumentInput input)
    {
        var id = input.Id ?? Guid.NewGuid();
        return Without(type, "write") is { } refused ? refused
            : _documents.TryGetValue(id, out var there) ? Ok(Seen(there.Document)) // the same create once more
            : _deleted.Contains(id) ? new FakeAnswer(HttpStatusCode.Conflict, null, "id_taken")
            : Wrong(input) ?? Ok(Seen(Store(new SampleDocument(Make(type, id, input, FirstOf(type), null))).Document), isNew: true);
    }

    private FakeAnswer Change(SampleDocument known, JsonObject body)
    {
        if ((Without(known.Document.TypeId, "write") ?? Changed(known, body)) is { } refused)
        {
            return refused;
        }

        var input = body.Deserialize(DocumentJson.Default.DocumentInput)!;
        if (known.Document.CounterOfId is not null)
        {
            // it takes back what the original says: only how many and the words can be others
            var own = DocumentService.InputOf(known.Document);
            input = input with
            {
                ContactId = own.ContactId, Contact = own.Contact, BillingAddress = own.BillingAddress, ShippingAddress = own.ShippingAddress, Currency = own.Currency, PriceMode = own.PriceMode,
                TaxCase = own.TaxCase, DiscountPercent = own.DiscountPercent, DiscountAmount = own.DiscountAmount,
                Lines = [.. input.Lines.Select(line => own.Lines.FirstOrDefault(there => there.Id == line.Id) is { SourceLineId: not null } there
                    ? there with { Quantity = line.Quantity, Name = line.Name, Description = line.Description } : line)],
            };
        }

        return known.Document.Phase != DocumentPhase.Draft ? FakeAnswer.Refused("document_issued")
            : Wrong(input) ?? Ok(Seen(Store(known with { Document = Make(known.Document.TypeId, known.Document.Id, input, known.Document.State, known.Document) }).Document));
    }

    private FakeAnswer? Changed(SampleDocument known, JsonObject? body) =>
        body?["revision"]?.GetValue<long>() is { } seen && seen != known.Document.Revision ? new FakeAnswer(HttpStatusCode.Conflict, Json(Seen(known.Document)), ApiCodes.Conflict) : null;

    /// <summary>The server names a field with a capital letter.</summary>
    private static FakeAnswer? Wrong(DocumentInput input) =>
        input.Lines.Any(line => line.DiscountPercent is < 0 or > 100) ? FakeAnswer.Refused(ApiCodes.Invalid, "Lines.DiscountPercent")
        : input.Lines.Any(line => Math.Abs(line.UnitPrice) > 100_000_000) ? FakeAnswer.Refused(ApiCodes.Invalid, "Lines.UnitPrice")
        : input.Reference is { Length: > 200 } ? FakeAnswer.Refused("too_long", "Reference")
        : null;

    private FakeAnswer Act(SampleDocument known, string action, JsonObject body)
    {
        if (Changed(known, body) is { } conflict)
        {
            return conflict;
        }

        var document = known.Document;
        if (document.Actions.FirstOrDefault(offered => offered.Action == action) is not { } offered)
        {
            return FakeAnswer.Refused("action_not_allowed", "action");
        }

        if (!Has(RightFor(document.TypeId, offered)))
        {
            return new FakeAnswer(HttpStatusCode.Forbidden, null, ApiCodes.Forbidden);
        }

        // a reason nobody asked for is not kept
        var reason = offered.RequiresReason || offered.OffersReason ? body["reason"]?.GetValue<string>().Trim() : null;
        if (offered.RequiresReason && string.IsNullOrEmpty(reason))
        {
            return FakeAnswer.Refused("required", "reason");
        }

        if (reason is { Length: > 1000 })
        {
            return FakeAnswer.Refused("too_long", "reason");
        }

        if (offered.Effect == DocumentEffect.Issue && document.Problems.FirstOrDefault(problem => problem.Blocking) is { } problem)
        {
            return FakeAnswer.Refused("document_problems", problem.Field);
        }

        if (offered.Effect == DocumentEffect.Issue && known.From is { } source && _documents.TryGetValue(source, out var before) && before.Document.Phase == DocumentPhase.Cancelled)
        {
            return FakeAnswer.Refused("document_problems", "Lines"); // what it was made from is cancelled
        }

        if (offered.Effect == DocumentEffect.Cancel && HasSuccessors(document.Id))
        {
            return FakeAnswer.Refused("has_successors");
        }

        if (offered.Effect == DocumentEffect.Counter)
        {
            if (_documents.Values.Any(other => other.Document.CounterOfId == document.Id && other.Document.Phase == DocumentPhase.Draft))
            {
                return FakeAnswer.Refused("counter_drafts");
            }

            if (Counter(document, new CounterInput(), isDraft: false) is { Code: not null } refused)
            {
                return refused;
            }
        }

        var state = action switch
        {
            Contracts.Purchasing.PurchaseOrderActions.Place => Contracts.Purchasing.PurchaseOrderStates.Ordered,
            QuoteActions.Send => QuoteStates.Sent,
            QuoteActions.Accept => QuoteStates.Accepted,
            QuoteActions.Reject => QuoteStates.Rejected,
            OrderActions.Confirm => OrderStates.Confirmed,
            OrderActions.Complete => OrderStates.Completed,
            InvoiceActions.Cancel => InvoiceStates.Cancelled,
            _ => InvoiceStates.Issued,
        };
        var done = Store(known with { Document = InState(document, state, reason) }).Document;
        if (done is { CounterOfId: { } original, Phase: DocumentPhase.Issued } && _documents.TryGetValue(original, out var whole) && whole.Document.Phase == DocumentPhase.Issued
            && whole.Document.Lines.Where(line => line.Kind == DocumentLineKind.Item).All(line => StillThere(line, withDrafts: false) == 0))
        {
            Store(whole with { Document = InState(whole.Document, InvoiceStates.Cancelled) }); // nothing is left of it
        }

        return Ok(Seen(done));
    }

    /// <summary>Something issued was made from it, also through another document. A draft is none, and a cancelled one leads no further.</summary>
    private bool HasSuccessors(Guid id) => _documents.Values.Any(next => next.From == id && next.Document.Phase != DocumentPhase.Cancelled && (next.Document.Phase == DocumentPhase.Issued || HasSuccessors(next.Document.Id)));

    private FakeAnswer Order(SampleDocument quote, QuoteToOrderInput wanted)
    {
        if ((Without(DocumentKinds.Order, "write") ?? Without(DocumentKinds.Order, "read")) is { } refused)
        {
            return refused;
        }

        if (wanted.Id is { } chosen && _documents.TryGetValue(chosen, out var there))
        {
            return Ok(Seen(there.Document));
        }

        if (quote.Document.State is not (QuoteStates.Sent or QuoteStates.Accepted))
        {
            return FakeAnswer.Refused("quote_not_sent");
        }

        var open = OpenOf(quote.Document, DocumentKinds.Order);
        if (open.All(line => line.Open == 0))
        {
            return FakeAnswer.Refused("nothing_open");
        }

        if (Taken(wanted.Lines?.Select(line => (line.LineId, line.Quantity)), open).Refused is { } wrong)
        {
            return wrong;
        }

        if (quote.Document.State == QuoteStates.Sent)
        {
            if (Without(DocumentKinds.Quote, "write") is { } silent)
            {
                return silent; // an order accepts the quote nobody answered
            }

            Store(quote with { Document = InState(quote.Document, QuoteStates.Accepted) });
        }

        return Successor(DocumentKinds.Order, quote.Document.Id, wanted.Lines, wanted.Id);
    }

    private FakeAnswer Successor(string type, Guid source, IReadOnlyList<SuccessorLineInput>? wanted, Guid? id)
    {
        if (Without(type, "write") is { } refused)
        {
            return refused;
        }

        if (id is { } chosen && _documents.TryGetValue(chosen, out var there))
        {
            return Ok(Seen(there.Document));
        }

        if (!_documents.TryGetValue(source, out var from))
        {
            return FakeAnswer.NotFound;
        }

        if ((type, from.Document.TypeId) is not ((DocumentKinds.Order, DocumentKinds.Quote) or (DocumentKinds.Invoice, DocumentKinds.Order)))
        {
            return FakeAnswer.Refused("predecessor_not_allowed", "Sources");
        }

        if (from.Document is not { Phase: DocumentPhase.Issued, Kind: DocumentKind.Regular })
        {
            return FakeAnswer.Refused("source_not_issued", "Sources");
        }

        var (taken, wrong) = Taken(wanted?.Select(line => (line.LineId, line.Quantity)), OpenOf(from.Document, type));
        if (wrong is not null)
        {
            return wrong;
        }

        // the texts between the lines come along with every part; a day of supply only from a source that has one
        var input = DocumentService.InputOf(from.Document) with
        {
            DocumentDate = AppClock.Today, DueDate = null, ValidUntil = null, EInvoiceFormat = type == DocumentKinds.Invoice ? FormatFor(from.Document.Contact, from.Document.BuyerReference) : null,
            Fields = from.Document.Fields.Where(field => field.Key != SalesDocuments.DeliveryDate).ToDictionary(), Lines = LinesOf(from.Document, taken, hasTexts: true, sign: 1),
        };
        return Ok(Seen(Store(new SampleDocument(Make(type, id ?? Guid.NewGuid(), input, FirstOf(type), null), From: source)).Document), isNew: true);
    }

    /// <summary>
    /// How much of which line, each once and with the sign of its line: of a deduction 1 and −1 are the same one piece. Without lines all that is open. A line nobody has, one named twice and a
    /// quantity of nothing are mistakes of the caller.
    /// </summary>
    private static (Dictionary<Guid, decimal> Taken, FakeAnswer? Refused) Taken(IEnumerable<(Guid Line, decimal Quantity)>? wanted, IReadOnlyList<DocumentOpenQuantity> open)
    {
        var taken = new Dictionary<Guid, decimal>();
        if (wanted?.ToList() is not { Count: > 0 } named)
        {
            taken = open.Where(line => line.Open != 0).ToDictionary(line => line.LineId, line => line.Open);
            return (taken, taken.Count == 0 ? FakeAnswer.Refused("quantity_exceeds_open", "Lines") : null);
        }

        foreach (var (id, quantity) in named)
        {
            if (open.FirstOrDefault(known => known.LineId == id) is not { } line || taken.ContainsKey(id) || quantity == 0 || (quantity < 0 && line.Quantity >= 0))
            {
                return (taken, FakeAnswer.Refused(ApiCodes.Invalid, "Lines"));
            }

            if (Math.Abs(quantity) > Math.Abs(line.Open))
            {
                return (taken, FakeAnswer.Refused("quantity_exceeds_open", "Lines"));
            }

            taken[id] = line.Quantity < 0 ? -Math.Abs(quantity) : quantity;
        }

        return (taken, null);
    }

    private static List<DocumentLineInput> LinesOf(DocumentDto from, Dictionary<Guid, decimal> taken, bool hasTexts, int sign) =>
    [
        .. from.Lines.Where(line => line.Kind == DocumentLineKind.Text ? hasTexts : taken.ContainsKey(line.Id)).Select(line => DocumentService.LineInputOf(line) with
        {
            Id = Guid.NewGuid(), SourceLineId = line.Kind == DocumentLineKind.Text ? null : line.Id, Quantity = line.Kind == DocumentLineKind.Text ? 0 : sign * taken[line.Id],
        }),
    ];

    /// <summary>What the credit notes left of a line of an invoice.</summary>
    private decimal StillThere(DocumentLineDto line, bool withDrafts) => line.Quantity + _documents.Values.Select(known => known.Document)
        .Where(counter => counter.CounterOfId is not null && (counter.Phase == DocumentPhase.Issued || (withDrafts && counter.Phase == DocumentPhase.Draft)))
        .SelectMany(counter => counter.Lines).Where(taken => taken.SourceLineId == line.Id).Sum(taken => taken.Quantity);

    private List<DocumentOpenQuantity> OpenOf(DocumentDto document, string target)
    {
        if (target == DocumentKinds.CreditNote)
        {
            return [.. document.Lines.Where(line => line.Kind == DocumentLineKind.Item).Select(line => (Line: line, Issued: StillThere(line, withDrafts: false), Open: StillThere(line, withDrafts: true)))
                .Select(left => new DocumentOpenQuantity(left.Line.Id, left.Line.Name, left.Line.Quantity, left.Line.Quantity - left.Issued, left.Issued - left.Open, left.Open))];
        }

        var after = _documents.Values.Where(known => known.From == document.Id && known.Document.TypeId == target && known.Document.Phase != DocumentPhase.Cancelled).Select(known => known.Document).ToList();
        decimal Of(DocumentLineDto line, bool isDraft) => after.Where(next => next.Phase == DocumentPhase.Draft == isDraft).SelectMany(next => next.Lines).Where(next => next.SourceLineId == line.Id).Sum(next => next.Quantity);
        return [.. document.Lines.Where(line => line.Kind == DocumentLineKind.Item).Select(line =>
            new DocumentOpenQuantity(line.Id, line.Name, line.Quantity, Of(line, isDraft: false), Of(line, isDraft: true), line.Quantity - Of(line, isDraft: false) - Of(line, isDraft: true)))];
    }

    private FakeAnswer Counter(DocumentDto document, CounterInput wanted, bool isDraft)
    {
        // the person needs both rights; the one who cancels an invoice only the one to issue
        if (isDraft && (Without(document.TypeId, "issue") ?? Without(DocumentKinds.CreditNote, "write")) is { } refused)
        {
            return refused;
        }

        if (wanted.Id is { } chosen && _documents.TryGetValue(chosen, out var there))
        {
            return Ok(Seen(there.Document));
        }

        if (document is not { TypeId: DocumentKinds.Invoice, Phase: DocumentPhase.Issued, Kind: DocumentKind.Regular })
        {
            return FakeAnswer.Refused("counter_not_allowed");
        }

        var (taken, wrong) = Taken(wanted.Lines?.Select(line => (line.LineId, line.Quantity)), OpenOf(document, DocumentKinds.CreditNote));
        if (wrong is not null)
        {
            return wrong;
        }

        var isPart = wanted.Lines is { Count: > 0 };
        var input = DocumentService.InputOf(document) with
        {
            DocumentDate = AppClock.Today, DueDate = null, SupplyDate = document.SupplyDate ?? document.DocumentDate, Reference = document.Number, DiscountAmount = null,
            Lines = LinesOf(document, taken, hasTexts: !isPart, sign: -1),
        };
        var made = Make(DocumentKinds.CreditNote, wanted.Id ?? Guid.NewGuid(), input, isDraft ? InvoiceStates.Draft : InvoiceStates.Issued, null, isPart ? DocumentKind.Correction : DocumentKind.Cancellation, document.Id);
        return Ok(Seen(Store(new SampleDocument(made, From: document.Id)).Document), isNew: true);
    }

    private static JsonNode Json(DocumentDto document) => JsonSerializer.SerializeToNode(document, DocumentJson.Default.DocumentDto)!;

    private static FakeAnswer Ok(DocumentDto document, bool isNew = false) => new(isNew ? HttpStatusCode.Created : HttpStatusCode.OK, Json(document));

    private static FakeAnswer Ok<T>(T value, JsonTypeInfo<T> json) => new(HttpStatusCode.OK, JsonSerializer.SerializeToNode(value, json));
}
