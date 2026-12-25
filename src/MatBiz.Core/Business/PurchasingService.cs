using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Purchasing;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;

namespace MatBiz.Core.Business;

/// <summary>
/// What the company buys. The orders are documents (<see cref="DocumentKinds.PurchaseOrder"/>, <see cref="DocumentService"/>); here is what lies around them: the terms of the suppliers from the cache,
/// and what only the server knows of this moment: which goods are expected, what came in, what should be ordered.
/// </summary>
public static class PurchasingService
{
    public const string Module = "purchasing";

    /// <summary>What a supplier takes for an item.</summary>
    public const string ConditionType = "purchasing.condition";

    public const string ReadRight = PurchasingRights.Read;
    public const string WriteRight = "purchasing.write";
    public const string ReceiveRight = PurchasingRights.Receive;

    private const string Receipts = "purchasing/receipts";

    /// <summary>The kinds of the module, before <see cref="SyncService.Start"/>.</summary>
    public static void RegisterKinds()
    {
        CacheKinds.Register(Module, ConditionType, new RecordPaths("purchasing/conditions"), PurchasingJson.Default.SupplierConditionDto, condition => condition.SupplierName ?? "", _ => "", isSearchable: false);
        DocumentKinds.Register(new DocumentTypeInfo
        {
            Type = DocumentKinds.PurchaseOrder, Path = "purchasing/orders", MenuKey = DocumentKinds.PurchasesKey, Icon = "export", Rights = Module, IsPurchase = true,
            OwnIssueRight = WriteRight, OwnDeleteRight = "purchasing.delete",
            Name = () => T("Bestellung", "Purchase order"), Plural = () => T("Bestellungen", "Purchase orders"), NewText = () => T("Neue Bestellung", "New purchase order"),
            SearchPrompt = () => T("Bestellungen suchen", "Search purchase orders"),
            States = () =>
            [
                new(PurchaseOrderStates.Draft, T("Entwurf", "Draft"), DocumentTone.Neutral, "edit"),
                new(PurchaseOrderStates.Ordered, T("Bestellt", "Ordered"), DocumentTone.Info, "export"),
                new(PurchaseOrderStates.PartiallyReceived, T("Teilweise da", "Partly received"), DocumentTone.Warning, "download"),
                new(PurchaseOrderStates.Received, T("Erhalten", "Received"), DocumentTone.Success, "check-circle"),
                new(PurchaseOrderStates.Cancelled, T("Storniert", "Cancelled"), DocumentTone.Danger, "x-circle"),
            ],
            IssueAction = PurchaseOrderActions.Place, DeliveryDateField = PurchasingDocuments.ExpectedDate, CanBeSent = true,
        });
    }

    /// <summary>The module is on, and the person may see the orders and the terms.</summary>
    public static bool IsReadable => Session.HasModule(Module) && Session.Can(ReadRight);

    /// <summary>The person may say that goods came in.</summary>
    public static bool CanReceive => Session.HasModule(Module) && Session.Can(ReceiveRight);

    /// <summary>An order whose goods have not all come yet.</summary>
    public static bool IsExpected(InvoiceListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.TypeId == DocumentKinds.PurchaseOrder && IsExpected(row.State);
    }

    public static bool IsExpected(string state) => state is PurchaseOrderStates.Ordered or PurchaseOrderStates.PartiallyReceived;

    /// <summary>What the suppliers take for an item, the preferred one first.</summary>
    public static IReadOnlyList<SupplierConditionDto> ConditionsOf(Guid item) => !IsReadable ? [] :
        [.. Cache.All<SupplierConditionDto>().Where(condition => condition.ItemId == item).OrderByDescending(condition => condition.IsPreferred).ThenBy(condition => condition.SupplierName, StringComparer.CurrentCultureIgnoreCase)];

    // ---------------------------------------------------------------------------------------------------------------- goods that come in

    /// <summary>What of an order is still to come, line by line. <see cref="AnswerState.Missing"/>: nothing is.</summary>
    public static async Task<ServerAnswer<ExpectedOrderDto>> OpenLinesAsync(Guid order, CancellationToken ct = default)
    {
        var answer = await ShellService.AskAsync(Receipts + "/expected", PurchasingJson.Default.ListExpectedOrderDto, ct).ConfigureAwait(false);
        return answer.Value is null ? new ServerAnswer<ExpectedOrderDto>(answer.State)
            : answer.Value.Find(expected => expected.OrderId == order) is { } own ? new ServerAnswer<ExpectedOrderDto>(AnswerState.Here, own)
            : new ServerAnswer<ExpectedOrderDto>(AnswerState.Missing);
    }

    /// <summary>What came in for an order, in parts, the latest first.</summary>
    public static async Task<ServerAnswer<List<ReceiptDto>>> ReceiptsAsync(Guid order, CancellationToken ct = default)
    {
        var answer = await ShellService.AskAsync($"purchasing/orders/{order:D}/receipts", PurchasingJson.Default.ListReceiptDto, ct).ConfigureAwait(false);
        return answer.Value is { } receipts ? answer with { Value = [.. receipts.OrderByDescending(receipt => receipt.ReceiptDate).ThenByDescending(receipt => receipt.Number, StringComparer.OrdinalIgnoreCase)] } : answer;
    }

    /// <summary>One receipt with its lines.</summary>
    public static Task<ServerAnswer<ReceiptDto>> ReceiptAsync(Guid id, CancellationToken ct = default) => ShellService.AskAsync($"{Receipts}/{id:D}", PurchasingJson.Default.ReceiptDto, ct);

    /// <summary>Books what came in: the stock has it at once, and the order knows how much is still to come. A <see cref="ConflictException"/> says that an earlier try arrived with other words.</summary>
    public static async Task<ReceiptDto> ReceiveAsync(Guid order, ReceiptInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(ReceiveRight, attempt);
        if (input.Lines is not { Count: > 0 } lines || lines.All(line => line.Quantity == 0))
        {
            throw new BusinessException(T("Gib bei einer Position ein, wie viel angekommen ist.", "Enter how much of one line arrived."));
        }

        if (lines.Any(line => line.Quantity < 0))
        {
            throw new BusinessException(T("Die Menge muss größer als 0 sein.", "The quantity must be more than 0."), "quantity");
        }

        if (input.ReceiptDate > AppClock.Today)
        {
            throw new BusinessException(T("Der Tag liegt in der Zukunft.", "The day is in the future."), "receiptDate");
        }

        return await Records.PostAsync($"purchasing/orders/{order:D}/receipts", RecordInput.Of(input with { Lines = [.. lines.Where(line => line.Quantity != 0)] }, PurchasingJson.Default.ReceiptInput),
            PurchasingJson.Default.ReceiptDto, attempt, madeAt: Receipts, ct).ConfigureAwait(false);
    }

    /// <summary>Takes a receipt back: the goods leave the stock, and the order waits for them again.</summary>
    public static async Task<ReceiptDto> ReverseAsync(Guid receipt, string reason, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(ReceiveRight, attempt);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessException(T("Schreib dazu, warum.", "Say why."), "reason");
        }

        return await Records.PostAsync($"{Receipts}/{receipt:D}/reverse", RecordInput.Of(new ReceiptReverseInput(reason.Trim(), revision), PurchasingJson.Default.ReceiptReverseInput),
            PurchasingJson.Default.ReceiptDto, attempt, ct: ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------------------------------------------------- what should be ordered

    /// <summary>What lies below its reorder level and is not on its way yet.</summary>
    public static Task<ServerAnswer<ReorderProposalDto>> ProposalAsync(CancellationToken ct = default) =>
        ShellService.AskAsync("purchasing/reorder-proposal", PurchasingJson.Default.ReorderProposalDto, ct);

    /// <summary>Makes the orders of these items, one draft for each supplier. Nothing is ordered with it: somebody looks at the drafts and places them.</summary>
    public static async Task<ReorderResultDto> CreateOrdersAsync(IReadOnlyList<Guid> items, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        WriteAccess.Demand(WriteRight, attempt);
        if (items.Count == 0)
        {
            throw new BusinessException(T("Wähle, was du bestellen willst.", "Choose what you want to order.")); // an empty list would order everything
        }

        return await Records.PostAsync("purchasing/reorder-proposal/orders", RecordInput.Of(new ReorderOrdersInput(items), PurchasingJson.Default.ReorderOrdersInput), PurchasingJson.Default.ReorderResultDto, attempt, ct: ct).ConfigureAwait(false);
    }
}
