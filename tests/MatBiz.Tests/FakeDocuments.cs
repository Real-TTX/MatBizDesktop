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
    private readonly Dictionary<string, int> _numbers = new() { [DocumentKinds.Quote] = 194, [DocumentKinds.Order] = 298, [DocumentKinds.Invoice] = 432, [DocumentKinds.CreditNote] = 13 };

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

    /// <summary>The PDF or a picture; null for any other path.</summary>
    internal HttpResponseMessage? File(string path, string query) => SampleAnswers.File(path, query, id => Guid.TryParse(id, out var wanted) ? _documents.GetValueOrDefault(wanted)?.Document : null);

    internal FakeAnswer Answer(string method, string path, string query, JsonObject? body)
    {
        if (path == "payment-terms")
        {
            return Ok(SampleCompany.PaymentTerms(), DocumentJson.Default.ListPaymentTermDto);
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
        }

        if (!Guid.TryParse(parts[0], out var id) || !_documents.TryGetValue(id, out var known) || known.Document.TypeId != type)
        {
            return FakeAnswer.NotFound;
        }

        return (method, parts[1..]) switch
        {
            ("GET", []) => Ok(Seen(known.Document)),
            ("PUT", []) => Change(known, body!),
            ("DELETE", []) => Changed(known, body) ?? (known.Document.Phase != DocumentPhase.Draft ? FakeAnswer.Refused("document_issued") : Remove(id)),
            ("GET", ["chain"]) => Ok(SampleCompany.ChainOf(id, _documents.Values), DocumentJson.Default.DocumentChainDto),
            ("GET", ["balance"]) => Ok(SampleCompany.BalanceOf(known.Document, known.Paid), DocumentJson.Default.InvoiceBalanceDto),
            ("GET", ["open-quantities"]) => Ok(OpenOf(known.Document, HttpUtility.ParseQueryString(query)["target"]!), DocumentJson.Default.ListDocumentOpenQuantity),
            ("POST", ["order"]) => Order(known, body!.Deserialize(DocumentJson.Default.QuoteToOrderInput)!),
            ("POST", ["counter"]) => Counter(known.Document, body!.Deserialize(DocumentJson.Default.CounterInput)!, isDraft: true),
            ("POST", ["actions", var action]) => Act(known, action, body!),
            _ => FakeAnswer.NotFound,
        };
    }

    private static string? TypeOf(string path) => path.Split('/') switch
    {
        ["sales", "quotes", ..] => DocumentKinds.Quote,
        ["sales", "orders", ..] => DocumentKinds.Order,
        ["invoicing", "invoices", ..] => DocumentKinds.Invoice,
        ["invoicing", "credit-notes", ..] => DocumentKinds.CreditNote,
        _ => null,
    };

    private static string FirstOf(string type) => type == DocumentKinds.Order ? OrderStates.Open : QuoteStates.Draft;

    /// <summary>A quote and an order have their number from the beginning, an invoice gets it when it is issued.</summary>
    private DocumentDto Make(string type, Guid id, DocumentInput input, string state, DocumentDto? before, DocumentKind? kind = null, Guid? counterOf = null)
    {
        var number = before?.Number ?? (type is DocumentKinds.Quote or DocumentKinds.Order || SampleCompany.PhaseOf(type, state) != DocumentPhase.Draft
            ? string.Create(CultureInfo.InvariantCulture, $"{type switch { DocumentKinds.Quote => "AN", DocumentKinds.Order => "AU", DocumentKinds.Invoice => "RE", _ => "GS" }}-2026-{_numbers[type]++:0000}")
            : null);
        return SampleCompany.DocumentOf(type, id, input, number, state, (before?.Revision ?? 0) + 1, before?.LastSentDate, before, kind ?? before?.Kind, counterOf);
    }

    private DocumentDto InState(DocumentDto document, string state, string? reason = null) =>
        Make(document.TypeId, document.Id, DocumentService.InputOf(document) with { DocumentDate = document.DocumentDate }, state, document) with { StateReason = reason ?? document.StateReason };

    private DocumentDto Seen(DocumentDto document) => document with
    {
        Actions = [.. document.Actions.Where(_ => Has(document.TypeId switch { DocumentKinds.Quote => "sales.quotes.issue", DocumentKinds.Order => "sales.orders.issue", _ => "invoicing.issue" }))],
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

    private FakeAnswer Prepare(string type, PrepareInput wanted)
    {
        if (wanted.CopyOf is { } copyOf)
        {
            return !_documents.TryGetValue(copyOf, out var known) ? FakeAnswer.NotFound : Ok(DocumentService.InputOf(known.Document) with
            {
                Id = null, Revision = null, DocumentDate = AppClock.Today, DueDate = null, SupplyDate = null,
                Lines = [.. known.Document.Lines.Select(line => DocumentService.LineInputOf(line) with { Id = Guid.NewGuid(), SourceLineId = null })],
            }, DocumentJson.Default.DocumentInput);
        }

        var empty = new DocumentInput
        {
            DocumentDate = AppClock.Today, Currency = "EUR", PaymentTermDays = 14, Language = "de", SupplyDate = type == DocumentKinds.Invoice ? AppClock.Today : null,
            ValidUntil = type == DocumentKinds.Quote ? AppClock.Today.AddDays(30) : null, IntroText = "vielen Dank für dein Vertrauen.",
        };
        return wanted.ContactId is not { } contact ? Ok(empty, DocumentJson.Default.DocumentInput)
            : modules.Contacts.FirstOrDefault(known => known.Id == contact) is not { } customer ? new FakeAnswer(HttpStatusCode.NotFound, null, ApiCodes.NotFound, "ContactId")
            : Ok(SampleCompany.InputFor(customer, modules.AddressesOf(contact)) with { SupplyDate = empty.SupplyDate, ValidUntil = empty.ValidUntil, IntroText = empty.IntroText }, DocumentJson.Default.DocumentInput);
    }

    private static PriceModeResult Switch(PriceModeInput wanted) => new(wanted.Input with
    {
        PriceMode = wanted.PriceMode,
        Lines = [.. wanted.Input.Lines.Select(line => line.Kind == DocumentLineKind.Text ? line : line with
        {
            UnitPrice = ItemMath.Convert(line.UnitPrice, wanted.Input.PriceMode, wanted.PriceMode, DocumentService.PercentOf(wanted.Input, line) ?? 0),
        })],
    }, []);

    private FakeAnswer Create(string type, DocumentInput input)
    {
        var id = input.Id ?? Guid.NewGuid();
        return _documents.TryGetValue(id, out var there) ? Ok(Seen(there.Document)) // the same create once more
            : _deleted.Contains(id) ? new FakeAnswer(HttpStatusCode.Conflict, null, "id_taken")
            : Wrong(input) ?? Ok(Seen(Store(new SampleDocument(Make(type, id, input, FirstOf(type), null))).Document), isNew: true);
    }

    private FakeAnswer Change(SampleDocument known, JsonObject body)
    {
        if (Changed(known, body) is { } conflict)
        {
            return conflict;
        }

        var input = body.Deserialize(DocumentJson.Default.DocumentInput)!;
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
        if (Seen(document).Actions.FirstOrDefault(offered => offered.Action == action) is not { } offered)
        {
            return FakeAnswer.Refused("action_not_allowed");
        }

        var reason = body["reason"]?.GetValue<string>();
        if (offered.RequiresReason && string.IsNullOrWhiteSpace(reason))
        {
            return FakeAnswer.Refused("required", "Reason");
        }

        if (offered.Effect == DocumentEffect.Issue && document.Problems.Any(problem => problem.Blocking))
        {
            return FakeAnswer.Refused("document_problems");
        }

        if (offered.Effect == DocumentEffect.Counter)
        {
            _ = Counter(document, new CounterInput(), isDraft: false);
        }

        var state = action switch
        {
            QuoteActions.Send => QuoteStates.Sent,
            QuoteActions.Accept => QuoteStates.Accepted,
            QuoteActions.Reject => QuoteStates.Rejected,
            OrderActions.Confirm => OrderStates.Confirmed,
            OrderActions.Complete => OrderStates.Completed,
            InvoiceActions.Cancel => InvoiceStates.Cancelled,
            _ => InvoiceStates.Issued,
        };
        return Ok(Store(known with { Document = InState(document, state, reason) }).Document);
    }

    private FakeAnswer Order(SampleDocument quote, QuoteToOrderInput wanted)
    {
        if (quote.Document.State is not (QuoteStates.Sent or QuoteStates.Accepted))
        {
            return FakeAnswer.Refused("quote_not_sent");
        }

        if (quote.Document.State == QuoteStates.Sent)
        {
            Store(quote with { Document = InState(quote.Document, QuoteStates.Accepted) });
        }

        return Successor(DocumentKinds.Order, quote.Document.Id, wanted.Lines, wanted.Id);
    }

    private FakeAnswer Successor(string type, Guid source, IReadOnlyList<SuccessorLineInput>? wanted, Guid? id)
    {
        if (id is { } chosen && _documents.TryGetValue(chosen, out var there))
        {
            return Ok(there.Document);
        }

        if (!_documents.TryGetValue(source, out var from))
        {
            return FakeAnswer.NotFound;
        }

        if (from.Document.Phase == DocumentPhase.Draft)
        {
            return FakeAnswer.Refused("source_not_issued");
        }

        var open = OpenOf(from.Document, type).ToDictionary(line => line.LineId, line => line.Open);
        var taken = wanted?.ToDictionary(line => line.LineId, line => line.Quantity) ?? open;
        if (taken.Values.All(quantity => quantity <= 0) || taken.Any(line => line.Value > open.GetValueOrDefault(line.Key)))
        {
            return FakeAnswer.Refused("quantity_exceeds_open", "Lines");
        }

        var input = DocumentService.InputOf(from.Document) with
        {
            DocumentDate = AppClock.Today, SupplyDate = type == DocumentKinds.Invoice ? AppClock.Today : null, ValidUntil = null, Reference = from.Document.Number,
            Lines = [.. from.Document.Lines.Where(line => taken.GetValueOrDefault(line.Id) > 0).Select(line => DocumentService.LineInputOf(line) with { Id = Guid.NewGuid(), SourceLineId = line.Id, Quantity = taken[line.Id] })],
        };
        return Ok(Store(new SampleDocument(Make(type, id ?? Guid.NewGuid(), input, FirstOf(type), null), From: source)).Document, isNew: true);
    }

    private List<DocumentOpenQuantity> OpenOf(DocumentDto document, string target)
    {
        var after = _documents.Values.Where(known => known.From == document.Id && known.Document.TypeId == target && known.Document.Phase != DocumentPhase.Cancelled).Select(known => known.Document).ToList();
        decimal Of(DocumentLineDto line, bool isDraft) => after.Where(next => next.Phase == DocumentPhase.Draft == isDraft).SelectMany(next => next.Lines).Where(next => next.SourceLineId == line.Id).Sum(next => next.Quantity);
        return [.. document.Lines.Where(line => line.Kind == DocumentLineKind.Item).Select(line =>
            new DocumentOpenQuantity(line.Id, line.Name, line.Quantity, Of(line, isDraft: false), Of(line, isDraft: true), line.Quantity - Of(line, isDraft: false) - Of(line, isDraft: true)))];
    }

    private FakeAnswer Counter(DocumentDto document, CounterInput wanted, bool isDraft)
    {
        if (wanted.Id is { } chosen && _documents.TryGetValue(chosen, out var there))
        {
            return Ok(there.Document);
        }

        if (document.TypeId != DocumentKinds.Invoice || document.Phase != DocumentPhase.Issued)
        {
            return FakeAnswer.Refused("counter_not_allowed");
        }

        var taken = wanted.Lines?.ToDictionary(line => line.LineId, line => line.Quantity) ?? document.Lines.ToDictionary(line => line.Id, line => line.Quantity);
        if (taken.Any(line => line.Value > document.Lines.First(known => known.Id == line.Key).Quantity))
        {
            return FakeAnswer.Refused("quantity_exceeds_open", "Lines");
        }

        var input = DocumentService.InputOf(document) with
        {
            DocumentDate = AppClock.Today, Reference = document.Number,
            Lines = [.. document.Lines.Where(line => taken.GetValueOrDefault(line.Id) > 0).Select(line => DocumentService.LineInputOf(line) with { Id = Guid.NewGuid(), SourceLineId = line.Id, Quantity = -taken[line.Id] })],
        };
        var made = Make(DocumentKinds.CreditNote, wanted.Id ?? Guid.NewGuid(), input, isDraft ? InvoiceStates.Draft : InvoiceStates.Issued, null, wanted.Lines is null ? DocumentKind.Cancellation : DocumentKind.Correction, document.Id);
        return Ok(Store(new SampleDocument(made, From: document.Id)).Document, isNew: true);
    }

    private static JsonNode Json(DocumentDto document) => JsonSerializer.SerializeToNode(document, DocumentJson.Default.DocumentDto)!;

    private static FakeAnswer Ok(DocumentDto document, bool isNew = false) => new(isNew ? HttpStatusCode.Created : HttpStatusCode.OK, Json(document));

    private static FakeAnswer Ok<T>(T value, JsonTypeInfo<T> json) => new(HttpStatusCode.OK, JsonSerializer.SerializeToNode(value, json));
}
