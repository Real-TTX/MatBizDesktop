using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain.Documents;

namespace MatBiz.Core.Business;

/// <summary>A state of a document as a pill: its word, its tone and its icon.</summary>
public sealed record DocumentStateLook(string Key, string Name, DocumentTone Tone, string Icon);

/// <summary>Something a list of documents can be narrowed to ("Offen", "Überfällig").</summary>
public sealed record DocumentChoice(string Key, string Name, Func<InvoiceListItem, bool> Has);

/// <summary>What a document can be turned into.</summary>
/// <param name="Type">The type of the new document.</param>
/// <param name="From">The states in which it can be.</param>
/// <param name="Action">The path of its own the server has for it, below the document it comes from (<c>order</c>); null: <c>POST …/from</c> of the new type.</param>
public sealed record DocumentSuccessor(string Type, IReadOnlyList<string> From, string? Action = null)
{
    /// <summary>A page asks how much of each line goes into it; otherwise it takes everything in one step.</summary>
    public bool AsksQuantities { get; init; } = Action is null;
}

/// <summary>
/// A type of document as a description: where it lives at the server, its words, its states, what its pages show. The list, the form and the service exist once and read it here, so a new type (a
/// purchase order, a delivery note) is one <see cref="DocumentKinds.Register"/> and no page. The server says in every document what may be done with it now (<see cref="DocumentDto.Actions"/>);
/// here stands only what it does not send.
/// </summary>
public sealed record DocumentTypeInfo
{
    /// <summary>The type, as the server calls it (<c>sales.quote</c>); also the kind of its rows in the cache.</summary>
    public required string Type { get; init; }

    /// <summary>The path of its documents (<c>sales/quotes</c>).</summary>
    public required string Path { get; init; }

    /// <summary>The path of the list it stands in, where that is another one: the server lists credit notes among the invoices.</summary>
    public string? ListPath { get; init; }

    /// <summary>The menu entry of its list.</summary>
    public required string MenuKey { get; init; }

    public required string Icon { get; init; }

    /// <summary>"Angebot".</summary>
    public required Func<string> Name { get; init; }

    /// <summary>"Angebote".</summary>
    public required Func<string> Plural { get; init; }

    /// <summary>"Neues Angebot"; null: this program does not begin one from nothing (a credit note comes from its invoice).</summary>
    public Func<string>? NewText { get; init; }

    /// <summary>"Angebote suchen".</summary>
    public required Func<string> SearchPrompt { get; init; }

    /// <summary>The rights without their last word (<c>sales.quotes</c>).</summary>
    public required string Rights { get; init; }

    public required Func<IReadOnlyList<DocumentStateLook>> States { get; init; }

    /// <summary>What the list can be narrowed to; without it the states.</summary>
    public Func<IReadOnlyList<DocumentChoice>>? Choices { get; init; }

    /// <summary>What it can be turned into.</summary>
    public IReadOnlyList<DocumentSuccessor> Successors { get; init; } = [];

    /// <summary>The action that fixes the document (<c>issue</c>, <c>confirm</c>, <c>send</c>).</summary>
    public string? IssueAction { get; init; }

    /// <summary>The server lets a part of an issued one be taken back by a document of its own (a credit note).</summary>
    public string? CounterType { get; init; }

    public bool HasDueDate { get; init; }

    public bool HasValidUntil { get; init; }

    public bool HasSupplyDate { get; init; }

    /// <summary>The key of the delivery date among <see cref="DocumentDto.Fields"/>; null: it has none. With one the form has the tab "Lieferung".</summary>
    public string? DeliveryDateField { get; init; }

    public bool HasEInvoice { get; init; }

    /// <summary>An issued one can be sent by mail (the page stands in the browser).</summary>
    public bool CanBeSent { get; init; }

    /// <summary>
    /// A draft of it can be written without the server and waits in the <see cref="Outbox"/>. Only drafts wait, never what has a number or moves goods or money: that is the server's alone.
    /// </summary>
    public bool AllowsOfflineDraft { get; init; }

    /// <summary>Something the company buys: its partner is a supplier, and its prices are the ones of the supplier.</summary>
    public bool IsPurchase { get; init; }

    /// <summary>
    /// False: a paper about goods alone (a delivery note). The server has it as a record of its own, without prices, without a chain and without pictures of its pages; it has a form of its own here.
    /// </summary>
    public bool HasPrices { get; init; } = true;

    /// <summary>The right to issue one, where it is not the one the others are named after.</summary>
    public string? OwnIssueRight { get; init; }

    /// <summary>The right to delete a draft, where it is not the one to write.</summary>
    public string? OwnDeleteRight { get; init; }

    /// <summary>"Kunde", or "Lieferant".</summary>
    public string PartnerName => IsPurchase ? T("Lieferant", "Supplier") : T("Kunde", "Customer");

    public string Module => Type.Split('.')[0];

    public string ReadRight => Rights + ".read";

    public string WriteRight => Rights + ".write";

    public string IssueRight => OwnIssueRight ?? Rights + ".issue";

    public string DeleteRight => OwnDeleteRight ?? WriteRight;

    /// <summary>The kind of whole documents in the cache; <see cref="Type"/> is the one of their rows.</summary>
    public string FullType => Type + DocumentKinds.Full;

    /// <summary>The person may see them in the open company.</summary>
    public bool IsReadable => Session.HasModule(Module) && Session.Can(ReadRight);

    /// <summary>The state, or one with its own key as its word when the server has one this client does not know.</summary>
    public DocumentStateLook StateOf(string state, string? label = null) =>
        States().FirstOrDefault(known => known.Key == state) ?? new DocumentStateLook(state, string.IsNullOrEmpty(label) ? state : label, DocumentTone.Neutral, "file");
}

/// <summary>
/// The types of documents this client has pages for. Each is two kinds in the <see cref="Cache"/>: its rows (<c>sales.quote</c>: what a list, a search and a count need) and the whole documents
/// somebody opened (<c>sales.quote/full</c>). The stream of the server only says that some document changed, not which type it has: <see cref="SyncRun"/> asks the lists for the rows.
/// </summary>
public static class DocumentKinds
{
    public const string Quote = SalesDocuments.Quote;
    public const string Order = SalesDocuments.Order;
    public const string Invoice = InvoicingDocuments.Invoice;
    public const string CreditNote = InvoicingDocuments.CreditNote;

    public const string Delivery = SalesDocuments.Delivery;
    public const string PurchaseOrder = PurchasingDocuments.Order;

    public const string QuotesKey = "sales.Menu.Quotes";
    public const string OrdersKey = "sales.Menu.Orders";
    public const string DeliveriesKey = "sales.Menu.Deliveries";
    public const string PurchasesKey = "purchasing.Menu.Orders";
    public const string InvoicesKey = "invoicing.Menu.Invoices";

    /// <summary>What the kind of the whole documents ends with.</summary>
    internal const string Full = "/full";

    private static readonly Lock Gate = new();
    private static volatile IReadOnlyList<DocumentTypeInfo> _all = [];

    /// <summary>Every type, in the order of its registration.</summary>
    public static IReadOnlyList<DocumentTypeInfo> All => _all;

    public static DocumentTypeInfo? Find(string type) => _all.FirstOrDefault(known => known.Type == type);

    public static DocumentTypeInfo Of(string type) => Find(type) ?? throw new InvalidOperationException($"No type of documents {type} is registered.");

    /// <summary>The types that share a list: the credit notes stand among the invoices.</summary>
    public static IReadOnlyList<DocumentTypeInfo> ListedAt(string menuKey) => [.. _all.Where(known => known.MenuKey == menuKey)];

    /// <summary>Registers a type with its two kinds, before <see cref="SyncService.Start"/>.</summary>
    public static void Register(DocumentTypeInfo info) => Register(info, DocumentJson.Default.DocumentDto, document => document.Number ?? "", DocumentService.RowOf);

    /// <summary>The same for a type whose whole documents are something else than a <see cref="DocumentDto"/>; <paramref name="rowOf"/> makes the row of one, null while the row that is there says the same or more.</summary>
    internal static void Register<T>(DocumentTypeInfo info, JsonTypeInfo<T> json, Func<T, string> titleOf, Func<T, InvoiceListItem?, (InvoiceListItem Row, long Revision)?> rowOf)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(info);
        var rows = CacheKinds.Register(info.Module, info.Type, new RecordPaths(info.Path), DocumentJson.Default.InvoiceListItem, DocumentService.TitleOf,
            row => string.Join('\n', row.Subject, row.ContactName, row.PartnerNumber));
        CacheKinds.Register(info.Module, info.FullType, new RecordPaths(info.Path), json, titleOf, _ => "", isSearchable: false).Row = new CacheRow<T, InvoiceListItem>(rows, rowOf);
        lock (Gate)
        {
            _all = [.. _all.Where(known => known.Type != info.Type), info];
        }
    }

    /// <summary>The types of the sales and the invoicing.</summary>
    public static void RegisterKinds()
    {
        Register(new DocumentTypeInfo
        {
            Type = Quote, Path = "sales/quotes", MenuKey = QuotesKey, Icon = "file-text", Rights = "sales.quotes",
            Name = () => T("Angebot", "Quote"), Plural = () => T("Angebote", "Quotes"), NewText = () => T("Neues Angebot", "New quote"), SearchPrompt = () => T("Angebote suchen", "Search quotes"),
            States = () =>
            [
                new(QuoteStates.Draft, T("Entwurf", "Draft"), DocumentTone.Neutral, "edit"),
                new(QuoteStates.Sent, T("Versendet", "Sent"), DocumentTone.Info, "mail"),
                new(QuoteStates.Accepted, T("Angenommen", "Accepted"), DocumentTone.Success, "check-circle"),
                new(QuoteStates.Rejected, T("Abgelehnt", "Rejected"), DocumentTone.Danger, "x-circle"),
            ],
            IssueAction = QuoteActions.Send, HasValidUntil = true, CanBeSent = true, AllowsOfflineDraft = true,
            Successors = [new DocumentSuccessor(Order, [QuoteStates.Sent, QuoteStates.Accepted], "order")],
        });
        Register(new DocumentTypeInfo
        {
            Type = Order, Path = "sales/orders", MenuKey = OrdersKey, Icon = "clipboard", Rights = "sales.orders",
            Name = () => T("Auftrag", "Order"), Plural = () => T("Aufträge", "Orders"), NewText = () => T("Neuer Auftrag", "New order"), SearchPrompt = () => T("Aufträge suchen", "Search orders"),
            States = () =>
            [
                new(OrderStates.Open, T("Offen", "Open"), DocumentTone.Info, "clock"),
                new(OrderStates.Confirmed, T("Bestätigt", "Confirmed"), DocumentTone.Info, "check"),
                new(OrderStates.PartlyDelivered, T("Teilweise geliefert", "Partly delivered"), DocumentTone.Warning, "route"),
                new(OrderStates.Delivered, T("Geliefert", "Delivered"), DocumentTone.Success, "route"),
                new(OrderStates.Completed, T("Abgeschlossen", "Completed"), DocumentTone.Success, "check-circle"),
                new(OrderStates.Cancelled, T("Storniert", "Cancelled"), DocumentTone.Danger, "x-circle"),
            ],
            IssueAction = OrderActions.Confirm, DeliveryDateField = SalesDocuments.DeliveryDate, CanBeSent = true, AllowsOfflineDraft = true,
            Successors =
            [
                new DocumentSuccessor(Delivery, [OrderStates.Confirmed, OrderStates.PartlyDelivered], "deliveries") { AsksQuantities = true },
                new DocumentSuccessor(Invoice, [OrderStates.Confirmed, OrderStates.PartlyDelivered, OrderStates.Delivered, OrderStates.Completed]),
            ],
        });
        Register(new DocumentTypeInfo
        {
            Type = Invoice, Path = "invoicing/invoices", MenuKey = InvoicesKey, Icon = "currency", Rights = "invoicing",
            Name = () => T("Rechnung", "Invoice"), Plural = () => T("Rechnungen", "Invoices"), NewText = () => T("Neue Rechnung", "New invoice"), SearchPrompt = () => T("Rechnungen suchen", "Search invoices"),
            States = () =>
            [
                new(InvoiceStates.Draft, T("Entwurf", "Draft"), DocumentTone.Neutral, "edit"),
                new(InvoiceStates.Issued, T("Ausgestellt", "Issued"), DocumentTone.Neutral, "lock"),
                new(InvoiceStates.PartiallyPaid, T("Teilweise bezahlt", "Partially paid"), DocumentTone.Warning, "clock"),
                new(InvoiceStates.Paid, T("Bezahlt", "Paid"), DocumentTone.Success, "check-circle"),
                new(InvoiceStates.Cancelled, T("Storniert", "Cancelled"), DocumentTone.Danger, "x-circle"),
            ],
            Choices = InvoiceChoices,
            IssueAction = InvoiceActions.Issue, CounterType = CreditNote, HasDueDate = true, HasSupplyDate = true, HasEInvoice = true, CanBeSent = true, AllowsOfflineDraft = true,
        });
        Register(new DocumentTypeInfo
        {
            Type = CreditNote, Path = "invoicing/credit-notes", ListPath = "invoicing/invoices", MenuKey = InvoicesKey, Icon = "undo", Rights = "invoicing",
            Name = () => T("Gutschrift", "Credit note"), Plural = () => T("Gutschriften", "Credit notes"), SearchPrompt = () => T("Rechnungen suchen", "Search invoices"),
            States = () =>
            [
                new(InvoiceStates.Draft, T("Entwurf", "Draft"), DocumentTone.Neutral, "edit"),
                new(InvoiceStates.Issued, T("Ausgestellt", "Issued"), DocumentTone.Neutral, "lock"),
                new(InvoiceStates.Cancelled, T("Storniert", "Cancelled"), DocumentTone.Danger, "x-circle"),
            ],
            Choices = InvoiceChoices,
            IssueAction = InvoiceActions.Issue, HasSupplyDate = true, HasEInvoice = true, CanBeSent = true,
        });
    }

    /// <summary>Between two tests.</summary>
    internal static void Reset() => _all = [];

    /// <summary>As in the list of the server: open and overdue are no states, and an issued credit note is none of them.</summary>
    private static IReadOnlyList<DocumentChoice> InvoiceChoices() =>
    [
        new("open", T("Offen", "Open"), DocumentService.IsOpen),
        new("overdue", T("Überfällig", "Overdue"), DocumentService.IsOverdue),
        new("draft", T("Entwurf", "Draft"), row => row.Phase == DocumentPhase.Draft),
        new("paid", T("Bezahlt", "Paid"), row => row.State == InvoiceStates.Paid),
        new("cancelled", T("Storniert", "Cancelled"), row => row.Phase == DocumentPhase.Cancelled),
        new("creditNote", T("Gutschriften", "Credit notes"), row => row.TypeId == CreditNote),
    ];
}
