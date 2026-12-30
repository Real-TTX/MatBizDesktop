using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;

namespace MatBiz.Core.Business;

/// <summary>How a list of documents is ordered.</summary>
public enum DocumentOrder
{
    Newest = 0,
    Number = 1,
    Due = 2,
    Gross = 3,
}

/// <summary>The days a list shows.</summary>
public enum DocumentPeriod
{
    All = 0,
    Last30Days = 1,
    ThisMonth = 2,
    LastMonth = 3,
    ThisYear = 4,
    LastYear = 5,
}

/// <summary>Which documents a list shows; null: all of them. <paramref name="Choice"/> is one of <see cref="DocumentService.ChoicesOf"/>.</summary>
public sealed record DocumentFilter(string Search = "", string? Choice = null, DocumentPeriod Period = DocumentPeriod.All, Guid? Contact = null, DocumentOrder Order = DocumentOrder.Newest);

/// <summary>The sums of a document as a page shows them.</summary>
/// <param name="Totals">Net, tax and gross with a line for each rate.</param>
/// <param name="CashDiscount">What is taken off for paying early; null: nothing.</param>
/// <param name="Notes">What has to stand on the document because of its tax case.</param>
public sealed record DocumentSums(DocumentTotals Totals, CashDiscount? CashDiscount, IReadOnlyList<string> Notes)
{
    /// <summary>A rate stands on the document: without one (small business, reverse charge) the column of the rates goes and the note says why.</summary>
    public bool ShowsTax => Totals.TaxLines.Count == 0 || Totals.TaxLines.Any(line => line.Percent != 0m);
}

/// <summary>A picture of a page of a document.</summary>
public sealed record DocumentSheet(byte[] Image, int Page, int Pages);

/// <summary>The pictures of the pages of a document. <paramref name="Pages"/> is how many it has: more than there are pictures when the server does not draw them all.</summary>
public sealed record DocumentSheets(IReadOnlyList<byte[]> Images, int Pages);

/// <summary>The PDF of a document. <paramref name="IsKept"/>: it is on this computer and can be read without the server.</summary>
public sealed record DocumentPdf(byte[] Content, string FileName, bool IsKept);

/// <summary>
/// The quotes, orders, invoices and credit notes of the open company; what tells them apart is in <see cref="DocumentKinds"/>. Lists, counts and searches read the rows of the cache, a form the whole
/// document, which the server is asked for when it opens. A draft is saved as a whole (the server has no path for a line), everything with a meaning in law (issue, cancel, turn into) happens at the
/// server alone: never without it, and never kept for later. The sums of what is being typed come from <c>MatBiz.Domain</c>, with the rules the server uses; once it is saved, its numbers count.
/// </summary>
public static class DocumentService
{
    /// <summary>A preview is sharp enough for the screen with this; a printer gets <see cref="PrintDpi"/>.</summary>
    internal const int ScreenDpi = 110;

    internal const int PrintDpi = 300;

    /// <summary>The server draws no more pages than these.</summary>
    internal const int MostPages = 100;

    /// <summary>The types of the program, before <see cref="SyncService.Start"/>.</summary>
    public static void RegisterKinds() => DocumentKinds.RegisterKinds();

    // ---------------------------------------------------------------------------------------------------------------- the lists

    /// <summary>The rows of the list at a menu entry, in its order.</summary>
    public static IReadOnlyList<InvoiceListItem> List(string menuKey, DocumentFilter? filter = null)
    {
        var wanted = filter ?? new DocumentFilter();
        return [.. Arrange(DocumentKinds.ListedAt(menuKey).SelectMany(RowsOf).Where(row => Matches(row, wanted.Search)), menuKey, wanted)];
    }

    /// <summary>The documents of a contact, the newest first, whatever their type.</summary>
    public static IReadOnlyList<InvoiceListItem> OfContact(Guid contact) =>
        [.. Newest(DocumentKinds.All.SelectMany(RowsOf).Where(row => row.ContactId == contact))];

    /// <summary>The choices and the order of a list, without its search.</summary>
    public static IEnumerable<InvoiceListItem> Arrange(IEnumerable<InvoiceListItem> rows, string menuKey, DocumentFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var choice = filter.Choice is null ? null : ChoicesOf(menuKey).FirstOrDefault(known => known.Key == filter.Choice);
        var (from, to) = DaysOf(filter.Period);
        var chosen = rows.Where(row => choice?.Has(row) != false && (filter.Contact is null || row.ContactId == filter.Contact) && !(row.DocumentDate < from) && !(row.DocumentDate > to));
        return filter.Order switch
        {
            DocumentOrder.Number => chosen.OrderByDescending(row => row.Number is null).ThenByDescending(row => row.Number, StringComparer.OrdinalIgnoreCase),
            DocumentOrder.Due => chosen.OrderBy(row => DueOf(row) is null).ThenBy(DueOf).ThenBy(row => row.Number, StringComparer.OrdinalIgnoreCase),
            DocumentOrder.Gross => chosen.OrderByDescending(row => row.GrossTotal).ThenByDescending(row => row.DocumentDate),
            _ => Newest(chosen),
        };
    }

    /// <summary>What the list at a menu entry can be narrowed to.</summary>
    public static IReadOnlyList<DocumentChoice> ChoicesOf(string menuKey) => DocumentKinds.ListedAt(menuKey) is [var type, ..]
        ? type.Choices?.Invoke() ?? [.. type.States().Select(state => new DocumentChoice(state.Key, state.Name, row => row.State == state.Key))]
        : [];

    /// <summary>Every word of a search stands in the row, without regard to case and accents.</summary>
    public static bool Matches(InvoiceListItem row, string search)
    {
        ArgumentNullException.ThrowIfNull(row);
        return SearchWords.Match(search, row.Number, row.Subject, row.ContactName, row.PartnerNumber);
    }

    /// <summary>The first and the last day of a period; null: no end on this side.</summary>
    public static (DateOnly? From, DateOnly? To) DaysOf(DocumentPeriod period)
    {
        var today = AppClock.Today;
        var month = new DateOnly(today.Year, today.Month, 1);
        return period switch
        {
            DocumentPeriod.Last30Days => (today.AddDays(-30), null),
            DocumentPeriod.ThisMonth => (month, month.AddMonths(1).AddDays(-1)),
            DocumentPeriod.LastMonth => (month.AddMonths(-1), month.AddDays(-1)),
            DocumentPeriod.ThisYear => (new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31)),
            DocumentPeriod.LastYear => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
            _ => (null, null),
        };
    }

    /// <summary>The number, or what a draft without one is called ("Entwurf").</summary>
    public static string TitleOf(InvoiceListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Number is { Length: > 0 } number ? number : Outbox.ShownOf(row.Id) is { Operation: OutboxOperation.Create } ? NumberOf(row) : row.Subject is { Length: > 0 } subject ? F("Entwurf: {0}", "Draft: {0}", subject) : T("Entwurf", "Draft");
    }

    /// <summary>The number as a list shows it. A draft that is not at the server yet has the moment it was written instead, for there may be several.</summary>
    public static string NumberOf(InvoiceListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Number is { Length: > 0 } number ? number : Outbox.ShownOf(row.Id) is { Operation: OutboxOperation.Create } entry ? NameOf(entry) : T("Entwurf", "Draft");
    }

    /// <summary>What a draft is called that was written without the server.</summary>
    public static string NameOf(OutboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var made = entry.CreatedAt.ToLocalTime();
        var year = made.Year == AppClock.Today.Year ? "" : "yyyy"; // the lists are narrow
        return F("Entwurf vom {0}", "Draft of {0}", made.ToString(CoreLanguage.IsGerman ? $"dd.MM.{year}, HH:mm" : $"d MMM {year}".TrimEnd() + ", HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The word for a document: an invoice that takes a whole other one back has one of its own.</summary>
    public static string NameOf(string type, DocumentKind kind) => type == DocumentKinds.CreditNote && kind == DocumentKind.Cancellation
        ? T("Stornorechnung", "Cancellation invoice")
        : DocumentKinds.Find(type)?.Name() ?? OtherNameOf(type);

    /// <summary>The state as the pill of a list: what waits here comes first, overdue and sent are none of the server's states, and what a person wants to know first.</summary>
    public static DocumentStateLook LookOf(InvoiceListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Outbox.ShownOf(row.Id) is { } entry ? LookOf(entry)
            : IsOverdue(row)
            ? new DocumentStateLook(row.State, T("Überfällig", "Overdue"), DocumentTone.Danger, "alert")
            : LookOf(row.TypeId, row.State, null, row.LastSentDate is not null);
    }

    /// <summary>How far a draft is that was written without the server.</summary>
    public static DocumentStateLook LookOf(OutboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry switch
        {
            { IsGone: true } => new DocumentStateLook("gone", T("Am Server gelöscht", "Deleted at the server"), DocumentTone.Danger, "x-circle"),
            { State: OutboxState.Conflict } => new DocumentStateLook("conflict", T("Inzwischen geändert", "Changed meanwhile"), DocumentTone.Danger, "alert"),
            { State: OutboxState.Refused } => new DocumentStateLook("refused", T("Nicht angenommen", "Not accepted"), DocumentTone.Danger, "x-circle"),
            _ => new DocumentStateLook("waiting", T("Wartet auf Abgleich", "Waiting for sync"), DocumentTone.Warning, "clock"),
        };
    }

    public static DocumentStateLook LookOf(string type, string state, string? label, bool isSent) => DocumentKinds.Find(type) is not { } known
        ? new DocumentStateLook(state, label ?? state, DocumentTone.Neutral, "file")
        : isSent && state == InvoiceStates.Issued && known.Module == "invoicing"
            ? new DocumentStateLook(state, T("Versendet", "Sent"), DocumentTone.Info, "mail")
            : known.StateOf(state, label);

    /// <summary>An invoice with something still to be paid.</summary>
    public static bool IsOpen(InvoiceListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.TypeId == DocumentKinds.Invoice && row.Phase == DocumentPhase.Issued && row.Open > 0;
    }

    /// <summary>The same, and its day has passed: also when the day came while the server was away.</summary>
    public static bool IsOverdue(InvoiceListItem row) => IsOpen(row) && (row.Overdue || row.DueDate < AppClock.Today);

    /// <summary>The count at a menu entry: quotes without an answer, orders nobody confirmed, invoices that are overdue, purchases whose goods have not all come.</summary>
    public static int CountAt(string menuKey) => menuKey switch
    {
        DocumentKinds.QuotesKey => RowsOf(DocumentKinds.Of(DocumentKinds.Quote)).Count(row => row.State == QuoteStates.Sent),
        DocumentKinds.OrdersKey => RowsOf(DocumentKinds.Of(DocumentKinds.Order)).Count(row => row.State == OrderStates.Open),
        DocumentKinds.InvoicesKey => RowsOf(DocumentKinds.Of(DocumentKinds.Invoice)).Count(IsOverdue),
        DocumentKinds.PurchasesKey => RowsOf(DocumentKinds.Of(DocumentKinds.PurchaseOrder)).Count(PurchasingService.IsExpected),
        _ => 0,
    };

    // ---------------------------------------------------------------------------------------------------------------- one document

    /// <summary>The row of a document; null: this computer does not know it.</summary>
    public static InvoiceListItem? RowOf(Guid id) => Outbox.ShownOf(id) is { } waiting && RowOf(waiting) is { } its ? its
        : DocumentKinds.All.Select(type => Cache.Find<InvoiceListItem>(id, type.Type)).FirstOrDefault(row => row is not null);

    /// <summary>
    /// The whole document, as it was when somebody opened it here last; null: nobody did (<see cref="FreshAsync"/>). What was changed without the server and waits (<see cref="Outbox"/>) comes first.
    /// </summary>
    public static DocumentDto? Find(Guid id, string type) => WaitingOf(id, type) ?? Cache.Find<DocumentDto>(id, DocumentKinds.Of(type).FullType);

    /// <summary>A line of a document somebody opened here; null: this computer does not know it.</summary>
    public static DocumentLineDto? LineOf(Guid line) =>
        DocumentKinds.All.SelectMany(type => Cache.All<DocumentDto>(type.FullType)).SelectMany(document => document.Lines).FirstOrDefault(known => known.Id == line);

    /// <summary>The document as the server has it now. It is a question, not a change: the state says when there is no answer.</summary>
    public static async Task<ServerAnswer<DocumentDto>> FreshAsync(Guid id, string type, CancellationToken ct = default)
    {
        if (WaitingOf(id, type) is { } waiting)
        {
            return new ServerAnswer<DocumentDto>(AnswerState.Here, waiting); // the server knows other words, or none
        }

        var known = DocumentKinds.Of(type);
        var run = SyncService.Open;
        var answer = await ShellService.AskAsync($"{known.Path}/{id:D}", DocumentJson.Default.DocumentDto, ct).ConfigureAwait(false);
        if (WaitingOf(id, type) is { } changed)
        {
            return new ServerAnswer<DocumentDto>(AnswerState.Here, changed); // changed here while the answer was on its way
        }

        // the same once more is no news: the pages ask again whenever something changed
        if (answer is { State: AnswerState.Here, Value: { } document } && !(Find(id, type) is { } here && here.Revision >= document.Revision && Cache.IsSame(here, document)))
        {
            run?.Take(CacheKinds.One<DocumentDto>(known.FullType), id, JsonSerializer.SerializeToElement(document, DocumentJson.Default.DocumentDto));
        }

        return answer;
    }

    /// <summary>The documents before and after it.</summary>
    public static Task<ServerAnswer<DocumentChainDto>> ChainAsync(Guid id, string type, CancellationToken ct = default) => Outbox.ShownOf(id) is { Operation: OutboxOperation.Create }
        ? Task.FromResult(new ServerAnswer<DocumentChainDto>(AnswerState.Here, new DocumentChainDto([], [], [])))
        : ShellService.AskAsync($"{DocumentKinds.Of(type).Path}/{id:D}/chain", DocumentJson.Default.DocumentChainDto, ct);

    /// <summary>What of each line has not become a document of another type yet.</summary>
    public static Task<ServerAnswer<List<DocumentOpenQuantity>>> OpenQuantitiesAsync(Guid id, string type, string target, CancellationToken ct = default) =>
        ShellService.AskAsync($"{DocumentKinds.Of(type).Path}/{id:D}/open-quantities?target={Uri.EscapeDataString(target)}", DocumentJson.Default.ListDocumentOpenQuantity, ct);

    /// <summary>The terms of payment the company offers; without the server the ones it offered last.</summary>
    public static async Task<ServerAnswer<List<PaymentTermDto>>> PaymentTermsAsync(CancellationToken ct = default)
    {
        if (!SyncService.CanWrite && Outbox.IsAllowed && Lookups.PaymentTerms is { } here)
        {
            return new ServerAnswer<List<PaymentTermDto>>(AnswerState.Here, [.. here]); // the server is known to be away: a new draft does not wait for that once more
        }

        var answer = await ShellService.AskAsync("payment-terms", DocumentJson.Default.ListPaymentTermDto, ct).ConfigureAwait(false);
        return answer.State == AnswerState.NotReached && Outbox.IsAllowed && Lookups.PaymentTerms is { } known ? new ServerAnswer<List<PaymentTermDto>>(AnswerState.Here, [.. known]) : answer;
    }

    /// <summary>The address of the server's page of a document.</summary>
    public static string? WebUrlOf(string type, Guid id) => ShellService.WebUrlOf(type, id);

    /// <summary>The address of the page that sends a document by mail; null when it cannot be sent.</summary>
    public static string? SendUrlOf(InvoiceListItem? row) =>
        row is { Phase: DocumentPhase.Issued } && DocumentKinds.Find(row.TypeId)?.CanBeSent == true ? ShellService.WebUrlOf($"/doc/Send?id={row.Id:D}") : null;

    // ---------------------------------------------------------------------------------------------------------------- a draft

    /// <summary>
    /// What a new document starts with, as the company set it: the server says it (texts, terms, the days a quote is good for, everything of the contact). <paramref name="copyOf"/>: the words and
    /// the lines of another one. Without the server a draft that may wait starts with what is known of it (<see cref="OfflineDrafts"/>); a copy needs the server.
    /// </summary>
    /// <exception cref="BusinessException">The server did not say it.</exception>
    public static async Task<DocumentInput> NewAsync(string type, Guid? contact = null, Guid? copyOf = null, WriteAttempt? attempt = null, CancellationToken ct = default)
    {
        var known = DocumentKinds.Of(type);
        if (!SyncService.CanWrite && copyOf is null && SyncService.CanSaveDraft(type))
        {
            return OfflineDrafts.Start(type, contact);
        }

        WriteAccess.Demand(known.WriteRight, attempt ?? new WriteAttempt());
        if (copyOf is { } original)
        {
            Outbox.DemandArrived(original);
        }

        DocumentInput start;
        try
        {
            start = await AskAsync($"{known.Path}/prepare", new PrepareInput(contact, CopyOf: copyOf), DocumentJson.Default.PrepareInput, DocumentJson.Default.DocumentInput, ct).ConfigureAwait(false);
        }
        catch (BusinessException exception) when (exception.IsNotReached && copyOf is null && Outbox.CanKeep(known))
        {
            return OfflineDrafts.Start(type, contact); // the way to the server broke just now
        }

        // the lines of a copy come without ids; the server keeps the ones given here, and the pages tell the lines apart by them
        return start with { Lines = [.. (start.Lines ?? []).Select(line => line.Id is null ? line with { Id = Guid.CreateVersion7() } : line)] };
    }

    /// <summary>What an empty new document starts with, for the day somebody begins one without the server; null: no answer.</summary>
    internal static async Task<DocumentInput?> BlankAsync(DocumentTypeInfo type, CancellationToken ct)
    {
        try
        {
            return await AskAsync($"{type.Path}/prepare", new PrepareInput(), DocumentJson.Default.PrepareInput, DocumentJson.Default.DocumentInput, ct).ConfigureAwait(false);
        }
        catch (BusinessException)
        {
            return null;
        }
    }

    /// <summary>A document as the server wants it back: with everything it holds, also what no page here shows (<see cref="DocumentInput.Fields"/>, the extensions of a line). What is left out would be cleared,
    /// but for what the words of a waiting draft leave to the server (<see cref="OfflineDrafts.AsWritten"/>).</summary>
    public static DocumentInput InputOf(DocumentDto document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return OfflineDrafts.AsWritten(document, new DocumentInput
        {
            Id = document.Id, Revision = document.Revision, DocumentDate = document.DocumentDate, SupplyDate = document.SupplyDate, SupplyDateTo = document.SupplyDateTo,
            // the day that follows from the terms is not one somebody chose: sent back, it would no longer follow them
            DueDate = document.DueDate == DocumentMath.DueDate(document.DocumentDate, document.PaymentTermDays) ? null : document.DueDate,
            ValidUntil = document.ValidUntil, ContactId = document.ContactId, Contact = document.Contact, BillingAddress = document.BillingAddress, ShippingAddress = document.ShippingAddress,
            Currency = document.Currency, PriceMode = document.PriceMode, TaxCase = document.TaxCase, ExemptionReason = document.ExemptionReason, EInvoiceFormat = document.EInvoiceFormat,
            BuyerReference = document.BuyerReference, DiscountPercent = document.DiscountPercent, DiscountAmount = document.DiscountAmount, DiscountLabel = document.DiscountLabel,
            PaymentTermDays = document.PaymentTermDays, CashDiscountPercent = document.CashDiscountPercent, CashDiscountDays = document.CashDiscountDays, Reference = document.Reference,
            Subject = document.Subject, IntroText = document.IntroText, ClosingText = document.ClosingText, Language = document.Language, Fields = document.Fields, Stated = document.Stated,
            Lines = [.. document.Lines.Select(LineInputOf)],
        });
    }

    public static DocumentLineInput LineInputOf(DocumentLineDto line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new DocumentLineInput
        {
            Id = line.Id, Kind = line.Kind, ItemId = line.ItemId, ItemNumber = line.ItemNumber, Name = line.Name, Description = line.Description, Quantity = line.Quantity, Unit = line.Unit,
            UnitPrice = line.UnitPrice, DiscountPercent = line.DiscountPercent, StatedAmount = line.StatedAmount, TaxCase = line.OwnTaxCase, RateClass = line.RateClass, SourceLineId = line.SourceLineId,
            Fields = line.Fields, Extensions = line.Extensions,
        };
    }

    /// <summary>The sums of what is being typed, calculated as the server does when it saves.</summary>
    public static DocumentSums TotalsOf(DocumentInput input, string type)
    {
        ArgumentNullException.ThrowIfNull(input);
        var decided = (input.Lines ?? []).Where(line => line.Kind == DocumentLineKind.Item)
            .Select(line => (Decision: DecisionOf(input, line, DocumentKinds.Of(type).IsPurchase), Amount: AmountOf(line))).Where(line => line.Decision is not null).ToList();
        var hasBothDiscounts = (input.DiscountPercent ?? 0) != 0 && (input.DiscountAmount ?? 0) != 0; // no document has both, and ProblemsOf says so
        var totals = DocumentMath.Totals(
            decided.Select(line => new DocumentAmount(line.Decision!, line.Amount)), input.PriceMode,
            new DocumentDiscount(input.DiscountPercent is { } percent ? Rounding.Commercial(percent, 2) : null, input.DiscountAmount is { } amount && !hasBothDiscounts ? Rounding.Commercial(amount, 2) : null), Profile);
        var early = DocumentKinds.Of(type).HasDueDate && input.CashDiscountPercent > 0
            ? CashDiscount.Of(totals.Payable, Rounding.Commercial(input.CashDiscountPercent, 2), input.CashDiscountDays, input.DocumentDate ?? AppClock.Today)
            : null;
        return new DocumentSums(totals, early, [.. decided.Select(line => line.Decision!.NoteKey).OfType<string>().Distinct(StringComparer.Ordinal).Select(key => TaxTexts.Get(key, input.Language ?? Language))]);
    }

    /// <summary>The sums of a saved document: the server's own numbers.</summary>
    public static DocumentSums SumsOf(DocumentDto document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sums = document.Totals;
        return new DocumentSums(
            new DocumentTotals(sums.LinesTotal, sums.Discount, sums.Net, sums.Tax, sums.Gross,
                [.. sums.TaxLines.Select(line => new TaxLine(line.TaxCase, line.Percent, line.Category, line.Net, line.Tax, line.Gross, line.SelfAssessedTax))])
            {
                Rounding = sums.Rounding, Prepaid = sums.Prepaid,
            },
            sums.CashDiscount is { } early ? new CashDiscount(early.Amount, early.Payable, early.Until) : null,
            [.. document.Notes.Select(note => note.Text)]);
    }

    /// <summary>The day the goods are to be delivered, where the type has one; it stands among the fields of the type.</summary>
    public static DateOnly? DeliveryDateOf(string type, IReadOnlyDictionary<string, JsonElement>? fields) =>
        DocumentKinds.Of(type).DeliveryDateField is { } key && fields?.GetValueOrDefault(key) is { ValueKind: JsonValueKind.String } value
        && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;

    /// <summary>A text among the fields of a document or a line; null: it has none.</summary>
    public static string? TextOf(IReadOnlyDictionary<string, JsonElement>? fields, string key) => fields?.TryGetValue(key, out var value) == true && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The fields with other texts; null takes one away. What did not change comes back as it was.</summary>
    public static IReadOnlyDictionary<string, JsonElement>? With(IReadOnlyDictionary<string, JsonElement>? fields, params ReadOnlySpan<(string Key, string? Text)> texts)
    {
        Dictionary<string, JsonElement>? changed = null;
        foreach (var (key, text) in texts)
        {
            if ((TextOf(fields, key) ?? "") == (text ?? ""))
            {
                continue;
            }

            changed ??= (fields ?? new Dictionary<string, JsonElement>()).ToDictionary(field => field.Key, field => field.Value);
            if (text is null)
            {
                changed.Remove(key);
            }
            else
            {
                changed[key] = JsonElement.Parse($"\"{JsonEncodedText.Encode(text)}\"");
            }
        }

        return changed ?? fields;
    }

    /// <summary>The input with another day of delivery; the other fields of the type stay as they are.</summary>
    public static DocumentInput WithDeliveryDate(string type, DocumentInput input, DateOnly? day)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (DocumentKinds.Of(type).DeliveryDateField is not { } key || DeliveryDateOf(type, input.Fields) == day)
        {
            return input;
        }

        var fields = (input.Fields ?? new Dictionary<string, JsonElement>()).ToDictionary(field => field.Key, field => field.Value);
        if (day is { } chosen)
        {
            fields[key] = JsonElement.Parse($"\"{chosen:yyyy-MM-dd}\"");
        }
        else
        {
            fields.Remove(key);
        }

        return input with { Fields = fields };
    }

    /// <summary>What a customer still has to pay, over all invoices; null: there is nothing, or the company does not keep payments.</summary>
    public static (decimal Amount, int Count, string Currency)? OpenOf(Guid contact)
    {
        var open = Session.HasModule("payments") ? Cache.All<InvoiceListItem>(DocumentKinds.Invoice).Where(row => row.ContactId == contact && IsOpen(row)).ToList() : [];
        return open.Count > 0 && open.All(row => row.Currency == open[0].Currency) ? (open.Sum(row => row.Open), open.Count, open[0].Currency) : null;
    }

    /// <summary>What a line comes to, in the price mode of its document.</summary>
    public static decimal AmountOf(DocumentLineInput line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Kind == DocumentLineKind.Text ? 0 : line.StatedAmount
            ?? DocumentMath.LineAmount(Rounding.Commercial(line.Quantity, 3), Rounding.Commercial(line.UnitPrice, 4), Rounding.Commercial(line.DiscountPercent, 2));
    }

    /// <summary>The rate of a line; null: none is known for it.</summary>
    public static decimal? PercentOf(DocumentInput input, DocumentLineInput line, bool isPurchase = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(line);
        return DecisionOf(input, line, isPurchase)?.Percent;
    }

    /// <summary>
    /// What an item costs in a document: its price for the quantity, the group of the customer and the day of the document (<see cref="ItemService.PriceFor(Contracts.Items.ItemDto,
    /// IEnumerable{Contracts.Items.ItemPriceDto}, decimal, string?, DateOnly)"/>), net or gross as the document is written. As at the server the rate is the domestic one of the item on the
    /// (last) day of supply, whatever the tax case of the document: who sells for 119 gross at home sells for 100 net abroad. A small business has one price for both
    /// (<see cref="ItemService.RatesOf"/>). Null: it has none.
    /// </summary>
    public static decimal? PriceFor(DocumentInput input, Contracts.Items.ItemDto item, IEnumerable<Contracts.Items.ItemPriceDto> tiers, decimal quantity)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(item);
        var group = input.ContactId is { } contact && ContactService.Find(contact) is { } customer ? customer.PriceGroup ?? customer.Group : null;
        var day = input.DocumentDate ?? AppClock.Today;
        if (ItemService.PriceFor(item, tiers, quantity, group, day) is not { } price)
        {
            return null;
        }

        return item.PriceMode == input.PriceMode ? price
            : ItemService.RatesOf(Profile, SupplyDayOf(input)).Convert(price, item.PriceMode, input.PriceMode, string.IsNullOrWhiteSpace(item.RateClass) ? TaxRateClasses.Standard : item.RateClass);
    }

    /// <summary>
    /// The tax cases a person can choose for what the company sells, or buys (<paramref name="isPurchase"/>); <paramref name="known"/> is the one of the document and offered whatever it is.
    /// <paramref name="isLine"/>: also those only a line may have.
    /// </summary>
    public static IReadOnlyList<(string Key, string Name)> TaxCases(string? known = null, bool isLine = false, bool isPurchase = false) =>
    [
        .. Profile.Cases.Where(taxCase => (taxCase.Direction == (isPurchase ? TaxDirection.Input : TaxDirection.Output) && (isLine || !taxCase.Requires.HasFlag(TaxRequirement.LineOnly))) || taxCase.Key == known)
            .OrderBy(taxCase => taxCase.Sort).Select(taxCase => (taxCase.Key, TaxTexts.Get(Profile.CaseNameKey(taxCase.Key), Language))),
    ];

    /// <summary>A tax case for what the company sells: a contact who is a supplier too may have one for what it buys.</summary>
    internal static bool IsSalesCase(string? taxCase) => !string.IsNullOrWhiteSpace(taxCase) && Profile.Case(taxCase)?.Direction == TaxDirection.Output;

    /// <summary>A tax case needs the reason why no tax is charged.</summary>
    public static bool NeedsReason(string? taxCase) => Profile.Case(taxCase)?.Requires.HasFlag(TaxRequirement.ExemptionReason) == true;

    /// <summary>What obviously stands in the way; everything else the server says, also what only stands in the way of the issue (<see cref="DocumentDto.Problems"/>).</summary>
    public static IReadOnlyList<FieldProblem> ProblemsOf(DocumentInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = new List<FieldProblem>();
        if (input.DiscountPercent is < 0 or > 100)
        {
            problems.Add(new FieldProblem("discountPercent", Percent));
        }
        else if ((input.DiscountPercent ?? 0) != 0 && (input.DiscountAmount ?? 0) != 0)
        {
            problems.Add(new FieldProblem("discountAmount", T("Gib den Rabatt entweder in Prozent oder als Betrag an.", "Enter the discount either in percent or as an amount.")));
        }

        if (input.CashDiscountPercent is < 0 or > 100)
        {
            problems.Add(new FieldProblem("cashDiscountPercent", Percent));
        }

        if (input.PaymentTermDays is < 0 or > 3650)
        {
            problems.Add(new FieldProblem("paymentTermDays", Days));
        }

        if (input.CashDiscountDays is < 0 or > 3650)
        {
            problems.Add(new FieldProblem("cashDiscountDays", Days));
        }

        if (input.SupplyDateTo < input.SupplyDate)
        {
            problems.Add(new FieldProblem("supplyDateTo", T("Das Ende liegt vor dem Anfang.", "The end is before the beginning.")));
        }

        return problems;
    }

    /// <summary>The same for a line; the fields have the names of the server without <c>lines.</c> before them.</summary>
    public static IReadOnlyList<FieldProblem> ProblemsOf(DocumentLineInput line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var problems = new List<FieldProblem>();
        if (string.IsNullOrWhiteSpace(line.Name))
        {
            problems.Add(new FieldProblem("name", line.Kind == DocumentLineKind.Text ? T("Gib einen Text ein.", "Enter a text.") : T("Gib einen Artikel oder eine Bezeichnung ein.", "Enter an item or a name.")));
        }

        if (line.DiscountPercent is < 0 or > 100)
        {
            problems.Add(new FieldProblem("discountPercent", Percent));
        }

        return problems;
    }

    /// <summary>Saves a draft as a whole; without an <paramref name="id"/> a new one. While the server is away it waits on this computer, where its type allows it (<see cref="Outbox.SaveDraftAsync"/>).</summary>
    /// <param name="type">Its type.</param>
    /// <param name="id">The document; null: a new one.</param>
    /// <param name="input">Everything of it (<see cref="InputOf"/>).</param>
    /// <param name="revision">The state the form was filled with; of no meaning for a new one.</param>
    /// <param name="attempt">The form's.</param>
    /// <param name="shown">The document the form shows.</param>
    /// <param name="ct">Ends the waiting.</param>
    public static Task<DocumentDto> SaveDraftAsync(string type, Guid? id, DocumentInput input, long revision, WriteAttempt attempt, DocumentDto? shown = null, CancellationToken ct = default) =>
        Outbox.SaveDraftAsync(type, id, input, revision, attempt, shown, ct);

    /// <summary>Deletes a draft. Null: it is gone. One that is not at the server yet is only here and goes without it.</summary>
    public static async Task<DocumentDto?> DeleteDraftAsync(string type, Guid id, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        var known = DocumentKinds.Of(type);
        if (Outbox.ShownOf(id) is { Operation: OutboxOperation.Create } waiting)
        {
            await Outbox.DiscardAsync(waiting).ConfigureAwait(false);
            return null;
        }

        WriteAccess.Demand(known.DeleteRight, attempt);
        Outbox.DemandArrived(id);
        DemandDraft(id, type);
        return await Records.DeleteAsync<DocumentDto>(id, revision, attempt, known.FullType, ct).ConfigureAwait(false);
    }

    /// <summary>A line with an item in a document the company buys with, as the server works it out: the price, the smallest quantity and the number of the supplier. Nothing is saved with it.</summary>
    /// <param name="type">The type of the document.</param>
    /// <param name="input">The document as it is being typed.</param>
    /// <param name="item">The item.</param>
    /// <param name="quantity">How many.</param>
    /// <param name="ct">Ends the waiting.</param>
    /// <exception cref="BusinessException">The server did not say it.</exception>
    public static Task<DocumentLineInput> LineAsync(string type, DocumentInput input, Guid item, decimal quantity, CancellationToken ct = default) =>
        AskAsync($"{DocumentKinds.Of(type).Path}/line", new LineRequest(input, item, quantity), DocumentJson.Default.LineRequest, DocumentJson.Default.DocumentLineInput, ct);

    /// <summary>The input with its prices the other way, net or gross; the server converts them and says which lines it could not.</summary>
    public static Task<PriceModeResult> WithPriceModeAsync(string type, DocumentInput input, PriceMode mode, CancellationToken ct = default) =>
        AskAsync($"{DocumentKinds.Of(type).Path}/price-mode", new PriceModeInput(input, mode), DocumentJson.Default.PriceModeInput, DocumentJson.Default.PriceModeResult, ct);

    // ---------------------------------------------------------------------------------------------------------------- what happens at the server alone

    /// <summary>Runs an action the server offers for a document (<see cref="DocumentDto.Actions"/>).</summary>
    /// <param name="type">The type of the document.</param>
    /// <param name="id">The document.</param>
    /// <param name="action">The action, as the server calls it.</param>
    /// <param name="revision">The state the person saw.</param>
    /// <param name="reason">Why, where the action asks for it.</param>
    /// <param name="attempt">One for each thing the person does.</param>
    /// <param name="ct">Ends the waiting; the server may have done it all the same.</param>
    public static Task<DocumentDto> RunAsync(string type, Guid id, string action, long revision, string? reason, WriteAttempt attempt, CancellationToken ct = default)
    {
        var known = DocumentKinds.Of(type);
        WriteAccess.Demand(known.ReadRight, attempt); // which right an action takes the server knows: it only offers those the person has
        Outbox.DemandArrived(id);
        return Records.ActionAsync<DocumentDto>(id, action, attempt, RecordInput.Of(new DocumentActionInput(revision, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()), DocumentJson.Default.DocumentActionInput), known.FullType, ct);
    }

    /// <summary>Fixes a draft: it gets its number and its PDF, and nobody changes it any more.</summary>
    public static Task<DocumentDto> IssueAsync(string type, Guid id, long revision, WriteAttempt attempt, CancellationToken ct = default) =>
        RunAsync(type, id, DocumentKinds.Of(type).IssueAction ?? throw new InvalidOperationException($"{type} is not issued."), revision, null, attempt, ct);

    /// <summary>Cancels a document. An issued invoice is taken back by a document of its own, which the server writes and issues in the same step.</summary>
    public static Task<DocumentDto> CancelAsync(string type, Guid id, string reason, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessException(T("Schreib dazu, warum.", "Say why."), "reason");
        }

        return RunAsync(type, id, InvoiceActions.Cancel, revision, reason, attempt, ct);
    }

    /// <summary>Makes a document of another type from this one, of everything that is still open or of <paramref name="lines"/>. It is a draft.</summary>
    public static Task<DocumentDto> ConvertAsync(string type, Guid id, string target, IReadOnlyList<SuccessorLineInput>? lines, WriteAttempt attempt, CancellationToken ct = default)
    {
        var (known, wanted) = (DocumentKinds.Of(type), DocumentKinds.Of(target));
        var way = known.Successors.FirstOrDefault(successor => successor.Type == target) ?? throw new InvalidOperationException($"{type} does not become {target}.");
        WriteAccess.Demand(wanted.WriteRight, attempt);
        Outbox.DemandArrived(id);
        var (path, words) = way.Action is { } action
            ? ($"{known.Path}/{id:D}/{action}", RecordInput.Of(new QuoteToOrderInput(lines), DocumentJson.Default.QuoteToOrderInput))
            : ($"{wanted.Path}/from", RecordInput.Of(new SuccessorInput(target, [id], lines), DocumentJson.Default.SuccessorInput));
        return Records.CreateAtAsync<DocumentDto>(path, words, attempt, wanted.FullType, ct);
    }

    /// <summary>Begins a credit note to an issued document, of all of it or of <paramref name="lines"/>. It is a draft: the server takes no reason here, that one is written into its text.</summary>
    public static Task<DocumentDto> CreditAsync(string type, Guid id, IReadOnlyList<CounterLineInput>? lines, WriteAttempt attempt, CancellationToken ct = default)
    {
        var known = DocumentKinds.Of(type);
        var counter = DocumentKinds.Of(known.CounterType ?? type);
        WriteAccess.Demand(known.IssueRight, attempt);
        WriteAccess.Demand(counter.WriteRight, attempt);
        return Records.CreateAtAsync<DocumentDto>($"{known.Path}/{id:D}/counter", RecordInput.Of(new CounterInput(lines), DocumentJson.Default.CounterInput), attempt, counter.FullType, ct);
    }

    /// <summary>The person may take back a part of an issued document of this type: it needs the right to issue one and to write the document that takes it back.</summary>
    public static bool CanCredit(string type) =>
        DocumentKinds.Of(type) is { CounterType: { } counter } known && Session.Can(known.IssueRight) && Session.Can(DocumentKinds.Of(counter).WriteRight);

    /// <summary>
    /// What a document can become now, by its state and by what the person may do. The new one opens afterwards, so it has to be readable; and an order from a quote nobody answered accepts the quote,
    /// which takes the right to write quotes.
    /// </summary>
    public static IReadOnlyList<DocumentSuccessor> SuccessorsOf(DocumentDto document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var known = DocumentKinds.Of(document.TypeId);
        return [.. known.Successors.Where(next => next.From.Contains(document.State) && DocumentKinds.Find(next.Type) is { IsReadable: true } target && Session.Can(target.WriteRight)
            && (next.Action is null || document.State != QuoteStates.Sent || Session.Can(known.WriteRight)))];
    }

    // ---------------------------------------------------------------------------------------------------------------- the paper

    /// <summary>
    /// The PDF of a document. An issued one is kept on this computer and is there without the server; of a draft there is only the one of this moment, from the server. Without an answer the state
    /// says so.
    /// </summary>
    public static async Task<ServerAnswer<DocumentPdf>> PdfAsync(Guid id, CancellationToken ct = default)
    {
        if (RowOf(id) is not { } row || DocumentKinds.Find(row.TypeId) is not { } type)
        {
            return new ServerAnswer<DocumentPdf>(AnswerState.Missing);
        }

        Outbox.DemandArrived(id); // the server would draw other words than the page shows

        var isKept = row.Phase != DocumentPhase.Draft;
        var folder = isKept ? SyncService.Open?.Files : null;
        var name = $"{TitleOf(row)}.pdf";
        if (await Task.Run(() => DocumentFiles.Pdf(folder, id, IsAway ? null : row.Revision), ct).ConfigureAwait(false) is { } here)
        {
            return new ServerAnswer<DocumentPdf>(AnswerState.Here, new DocumentPdf(here, name, IsKept: true));
        }

        var (state, file, fileName, _) = await FileAsync($"{type.Path}/{id:D}/pdf", ct).ConfigureAwait(false);
        if (file is null)
        {
            return state == AnswerState.NotReached && await Task.Run(() => DocumentFiles.Pdf(folder, id, null), ct).ConfigureAwait(false) is { } older
                ? new ServerAnswer<DocumentPdf>(AnswerState.Here, new DocumentPdf(older, name, IsKept: true))
                : new ServerAnswer<DocumentPdf>(state);
        }

        await Task.Run(() => DocumentFiles.KeepPdf(folder, id, row.Revision, file), ct).ConfigureAwait(false);
        return new ServerAnswer<DocumentPdf>(AnswerState.Here, new DocumentPdf(file, fileName ?? name, isKept));
    }

    /// <summary>The PDF as a file for the program of the system that shows such files; null: it is not here and the server did not give it.</summary>
    public static async Task<string?> PdfFileAsync(Guid id, CancellationToken ct = default)
    {
        if ((await PdfAsync(id, ct).ConfigureAwait(false)).Value is not { } pdf)
        {
            return null;
        }

        try
        {
            return await Task.Run(() => DocumentFiles.ForOpening(pdf.FileName, pdf.Content), ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"A PDF could not be written: {exception.GetType().Name}");
            throw new BusinessException(T("Die PDF-Datei ließ sich nicht ablegen, prüf den freien Speicher.", "The PDF file could not be written, check the free space."));
        }
    }

    /// <summary>The picture of a page, for the screen; of an issued document it is kept as its PDF is.</summary>
    public static async Task<ServerAnswer<DocumentSheet>> PreviewAsync(Guid id, int page = 1, CancellationToken ct = default)
    {
        if (RowOf(id) is not { } row || DocumentKinds.Find(row.TypeId) is not { } type)
        {
            return new ServerAnswer<DocumentSheet>(AnswerState.Missing);
        }

        if (Outbox.ShownOf(id) is not null)
        {
            return new ServerAnswer<DocumentSheet>(AnswerState.NotReached); // the server would draw other words than the page shows
        }

        var folder = row.Phase == DocumentPhase.Draft ? null : SyncService.Open?.Files;
        if (await Task.Run(() => DocumentFiles.Page(folder, id, IsAway ? null : row.Revision, page), ct).ConfigureAwait(false) is { } here)
        {
            return new ServerAnswer<DocumentSheet>(AnswerState.Here, new DocumentSheet(here.Image, page, here.Pages));
        }

        var (state, image, _, pages) = await FileAsync(PreviewPath(type, id, page, ScreenDpi), ct).ConfigureAwait(false);
        if (image is null)
        {
            return state == AnswerState.NotReached && await Task.Run(() => DocumentFiles.Page(folder, id, null, page), ct).ConfigureAwait(false) is { } older
                ? new ServerAnswer<DocumentSheet>(AnswerState.Here, new DocumentSheet(older.Image, page, older.Pages))
                : new ServerAnswer<DocumentSheet>(state);
        }

        await Task.Run(() => DocumentFiles.KeepPage(folder, id, row.Revision, page, pages ?? 1, image), ct).ConfigureAwait(false);
        return new ServerAnswer<DocumentSheet>(AnswerState.Here, new DocumentSheet(image, page, pages ?? 1));
    }

    /// <summary>The pictures of all pages, for the screen; of a very long document the first ones (<see cref="DocumentSheets.Pages"/> says how many there are).</summary>
    public static async Task<ServerAnswer<DocumentSheets>> PagesAsync(Guid id, CancellationToken ct = default) => await AllPagesAsync(page => PreviewAsync(id, page, ct)).ConfigureAwait(false);

    /// <summary>The pictures of all pages for a printer; they are not kept.</summary>
    /// <exception cref="BusinessException">It has more pages than the server draws: a part of a document must not come out as if it were all of it.</exception>
    internal static async Task<ServerAnswer<DocumentSheets>> PrintPagesAsync(Guid id, CancellationToken ct = default)
    {
        if (RowOf(id) is not { } row || DocumentKinds.Find(row.TypeId) is not { } type)
        {
            return new ServerAnswer<DocumentSheets>(AnswerState.Missing);
        }

        Outbox.DemandArrived(id);
        return await AllPagesAsync(async page =>
        {
            var (state, image, _, pages) = await FileAsync(PreviewPath(type, id, page, PrintDpi), ct).ConfigureAwait(false);
            return pages > MostPages ? throw new BusinessException(F("Der Beleg hat {0} Seiten, druck ihn aus der PDF-Datei.", "The document has {0} pages, print it from the PDF file.", pages))
                : image is null ? new ServerAnswer<DocumentSheet>(state)
                : new ServerAnswer<DocumentSheet>(AnswerState.Here, new DocumentSheet(image, page, pages ?? 1));
        }).ConfigureAwait(false);
    }

    private static async Task<ServerAnswer<DocumentSheets>> AllPagesAsync(Func<int, Task<ServerAnswer<DocumentSheet>>> ask)
    {
        var images = new List<byte[]>();
        var pages = 1;
        for (var page = 1; page <= Math.Min(pages, MostPages); page++)
        {
            var answer = await ask(page).ConfigureAwait(false);
            if (answer.Value is not { } picture)
            {
                return new ServerAnswer<DocumentSheets>(answer.State); // half a document looks like a whole one
            }

            images.Add(picture.Image);
            pages = picture.Pages;
        }

        return new ServerAnswer<DocumentSheets>(AnswerState.Here, new DocumentSheets(images, pages));
    }

    private static string PreviewPath(DocumentTypeInfo type, Guid id, int page, int dpi) => $"{type.Path}/{id:D}/preview?page={page}&dpi={dpi}";

    private static async Task<(AnswerState State, byte[]? Content, string? FileName, int? Pages)> FileAsync(string path, CancellationToken ct)
    {
        if (Session.Client is not { } client)
        {
            return (AnswerState.NotReached, null, null, null);
        }

        try
        {
            var count = ServerHttp.WatchPageCount();
            using var file = await client.GetFileAsync(path, ct).ConfigureAwait(false);
            using var content = new MemoryStream();
            await file.Content.CopyToAsync(content, ct).ConfigureAwait(false);
            return Session.IsCurrent(client) ? (AnswerState.Here, content.ToArray(), file.FileName, count.Pages) : (AnswerState.Outdated, null, null, null);
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            ct.ThrowIfCancellationRequested();
            Log.Info($"A document was not drawn: {ApiErrors.Kind(exception)}");
            return (!Session.IsCurrent(client) ? AnswerState.Outdated : exception is Contracts.Client.MatBizApiException { Status: 404 } ? AnswerState.Missing : AnswerState.NotReached, null, null, null);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- for the business layer

    /// <summary>
    /// The row of a whole document, as the list of the server would have it. What was paid on an invoice is not in the document: it is known when nothing can have been (just issued, cancelled);
    /// otherwise the revision for the file stays one behind, and the sync asks the server.
    /// </summary>
    internal static (InvoiceListItem Row, long Revision)? RowOf(DocumentDto document, InvoiceListItem? before)
    {
        if (before is not null && before.Revision >= document.Revision)
        {
            return null;
        }

        var isKnown = document.TypeId != DocumentKinds.Invoice || document.Phase != DocumentPhase.Issued
            || (document.State == InvoiceStates.Issued && before is null or { Phase: DocumentPhase.Draft });
        return (RowOf(document, before, null), isKnown ? document.Revision : document.Revision - 1);
    }

    internal static InvoiceListItem RowOf(DocumentDto document, InvoiceListItem? before, InvoiceBalanceDto? balance)
    {
        var isOpen = document.TypeId == DocumentKinds.Invoice && document.Phase == DocumentPhase.Issued;
        return new InvoiceListItem
        {
            Id = document.Id, TypeId = document.TypeId, Kind = document.Kind, Phase = document.Phase, State = document.State, Number = document.Number, DocumentDate = document.DocumentDate,
            DueDate = document.DueDate, ValidUntil = document.ValidUntil, ContactId = document.ContactId, ContactName = document.Contact?.Name, Subject = document.Subject,
            PartnerNumber = before?.PartnerNumber, NetTotal = document.Totals.Net, GrossTotal = document.Totals.Gross, Currency = document.Currency, LastSentDate = document.LastSentDate,
            Revision = document.Revision, Updated = document.Updated,
            Open = !isOpen ? 0 : balance?.Open ?? (before is { Phase: DocumentPhase.Issued } ? before.Open : document.Totals.Payable),
            Paid = !isOpen ? 0 : balance?.Paid ?? before?.Paid ?? 0,
            DunningLevel = !isOpen ? 0 : balance?.DunningLevel ?? before?.DunningLevel ?? 0, DunningName = isOpen ? before?.DunningName : null,
        };
    }

    /// <summary>The rows of a type: those of the cache, and over them the drafts that wait for the server.</summary>
    private static IEnumerable<InvoiceListItem> RowsOf(DocumentTypeInfo type)
    {
        var rows = Cache.All<InvoiceListItem>(type.Type);
        if (Outbox.Shown(type.Type) is not { Count: > 0 } waiting || !type.IsReadable)
        {
            return rows;
        }

        var drafts = waiting.Select(entry => RowOf(entry)).OfType<InvoiceListItem>().ToDictionary(row => row.Id);
        return rows.Where(row => !drafts.ContainsKey(row.Id)).Concat(drafts.Values);
    }

    private static InvoiceListItem? RowOf(OutboxEntry entry) => Outbox.DocumentOf(entry) is not { } document ? null
        : Cache.Find<InvoiceListItem>(entry.RecordId, entry.Kind) is var before && document.Number is null && before?.Number is { } number ? RowOf(document with { Number = number }, before, null)
        : RowOf(document, before, null);

    private static DocumentDto? WaitingOf(Guid id, string type) => Outbox.ShownOf(id) is { } entry && entry.Kind == type ? Outbox.DocumentOf(entry) : null;

    /// <summary>A question that takes a body: nothing is changed at the server, so it needs no attempt.</summary>
    private static async Task<TAnswer> AskAsync<TInput, TAnswer>(string path, TInput input, JsonTypeInfo<TInput> inputJson, JsonTypeInfo<TAnswer> json, CancellationToken ct)
    {
        if (Session.Client is not { } client)
        {
            throw new BusinessException(ApiErrors.Offline);
        }

        try
        {
            using var content = Contracts.Client.MatBizClient.Json(input, inputJson);
            var answer = await client.PostAsync(path, content, json, ct: ct).ConfigureAwait(false);
            return Session.IsCurrent(client) ? answer : throw new BusinessException(T("Du arbeitest inzwischen in einer anderen Firma.", "You are working in another company by now."));
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            ct.ThrowIfCancellationRequested();
            Log.Info($"{path.Split('/')[^1]} was not answered: {ApiErrors.Kind(exception)}");
            throw ApiErrors.ToBusiness(exception, isOpen: false);
        }
    }

    internal static void DemandDraft(Guid id, string type)
    {
        if ((Find(id, type)?.Phase ?? Cache.Find<InvoiceListItem>(id, type)?.Phase) is { } phase && phase != DocumentPhase.Draft)
        {
            throw new BusinessException(T("Dieser Beleg ist festgeschrieben und lässt sich nicht mehr ändern.", "This document is final and can’t be changed any more."));
        }
    }

    /// <summary>The tax of a line. A document that names no case yet has the usual one, and a small business charges no tax whatever it sells.</summary>
    internal static TaxDecision? DecisionOf(DocumentInput input, DocumentLineInput line, bool isPurchase = false) => TaxEngine.Decide(
        Profile,
        !string.IsNullOrWhiteSpace(line.TaxCase) ? line.TaxCase : !string.IsNullOrWhiteSpace(input.TaxCase) ? input.TaxCase
            : !isPurchase && Session.Company?.SmallBusiness == true ? TaxCaseKeys.SmallBusiness : TaxCaseKeys.Taxable,
        string.IsNullOrWhiteSpace(line.RateClass) ? TaxRateClasses.Standard : line.RateClass,
        SupplyDayOf(input), input.Contact?.Country).Value;

    /// <summary>The day whose rate counts: the last one of the supply (<see cref="SupplyDay"/>).</summary>
    internal static DateOnly SupplyDayOf(DocumentInput input) => SupplyDay.Of(input.DocumentDate ?? AppClock.Today, input.SupplyDate, input.SupplyDateTo);

    private static IOrderedEnumerable<InvoiceListItem> Newest(IEnumerable<InvoiceListItem> rows) =>
        rows.OrderByDescending(row => row.DocumentDate).ThenByDescending(row => row.Number is null).ThenByDescending(row => row.Number, StringComparer.OrdinalIgnoreCase).ThenByDescending(row => row.Updated);

    /// <summary>The day somebody has to do something: pay, or answer a quote.</summary>
    private static DateOnly? DueOf(InvoiceListItem row) => row.Phase == DocumentPhase.Cancelled || (row.TypeId == DocumentKinds.Invoice && !IsOpen(row)) ? null : row.DueDate ?? row.ValidUntil;

    /// <summary>The documents this client has no pages for yet, as a chain may name them.</summary>
    private static string OtherNameOf(string type) => type switch
    {
        SalesDocuments.Delivery => T("Lieferschein", "Delivery note"),
        PurchasingDocuments.Order => T("Bestellung", "Purchase order"),
        PurchasingDocuments.Receipt => T("Wareneingang", "Goods receipt"),
        PurchasingDocuments.Invoice => T("Eingangsrechnung", "Supplier invoice"),
        _ => T("Beleg", "Document"),
    };

    /// <summary>The server was away a moment ago: nobody waits for that once more when the file is here.</summary>
    private static bool IsAway => SyncService.Status.State == SyncState.Offline;

    private static string Language => CoreLanguage.IsGerman ? "de" : "en";

    /// <summary>A company in a country without rules of its own works with the German ones, as at the server.</summary>
    private static TaxProfile Profile => TaxProfiles.Find(Session.Company?.Country) ?? TaxProfiles.Germany;

    private static string Percent => T("Gib einen Wert von 0 bis 100 ein.", "Enter a value from 0 to 100.");

    private static string Days => T("Gib eine Zahl von Tagen ein.", "Enter a number of days.");
}
