using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;

namespace MatBiz.Tests;

/// <summary>What the company orders and what comes in, and what it sends to its customers.</summary>
public sealed class PurchasingTests : SyncWorld
{
    private static readonly Guid SalesOrder = SampleCompany.IdOf(293);

    public PurchasingTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        ContactService.RegisterKinds();
        ItemService.RegisterKinds();
        DocumentService.RegisterKinds();
        DeliveryService.RegisterKinds();
        StockService.RegisterKinds();
        PurchasingService.RegisterKinds();
        Biz.Records().AddSample();
        Biz.Records().Documents.AddSample();
        Biz.Records().AddStock();
    }

    private FakeStock Stock => Biz.Records().Stock;

    private static string StateOf(Guid order) => DocumentService.RowOf(order)!.State;

    private static async Task<BusinessException> Refused(Func<Task> action) => await Assert.ThrowsAnyAsync<BusinessException>(action);

    [Fact]
    public async Task The_orders_and_the_terms_of_the_suppliers_are_here()
    {
        await Open();
        Assert.Equal(["B-2026-0068", "B-2026-0071", "B-2026-0072", "B-2026-0073"], DocumentService.List(DocumentKinds.PurchasesKey).Select(row => row.Number).OfType<string>().Order());
        Assert.Equal(2, DocumentService.CountAt(DocumentKinds.PurchasesKey));
        Assert.Equal(["AVS-2250", "NW-K25"], PurchasingService.ConditionsOf(SampleStock.Cable).Select(condition => condition.SupplierSku));
        Assert.Equal(2, DocumentService.List(DocumentKinds.DeliveriesKey).Count);
        Assert.Equal("LS-2026-0204", DocumentService.RowOf(SampleStock.IssuedDelivery)!.Number);
    }

    [Fact]
    public async Task A_line_of_an_order_has_the_price_of_the_supplier()
    {
        await Open();
        var input = DocumentService.InputOf((await DocumentService.FreshAsync(SampleStock.PlacedOrder, DocumentKinds.PurchaseOrder)).Value!) with { Lines = [] };
        var line = await DocumentService.LineAsync(DocumentKinds.PurchaseOrder, input, SampleStock.Cable, 6);
        Assert.Equal((48.20m, 6m), (line.UnitPrice, line.Quantity));
        Assert.Equal("AVS-2250", line.Fields![PurchasingDocuments.SupplierSku].GetString());
        Assert.NotEqual(ItemService.Find(SampleStock.Cable)!.SalesPrice, line.UnitPrice);
    }

    [Fact]
    public async Task A_draft_gets_its_number_when_it_is_placed()
    {
        await Open();
        var draft = (await DocumentService.FreshAsync(SampleCompany.IdOf(2074), DocumentKinds.PurchaseOrder)).Value!;
        Assert.Null(draft.Number);
        Assert.Equal([PurchaseOrderActions.Place], draft.Actions.Where(action => action.Effect == DocumentEffect.Issue).Select(action => action.Action));
        var placed = await DocumentService.IssueAsync(DocumentKinds.PurchaseOrder, draft.Id, draft.Revision, new WriteAttempt());
        Assert.Equal((PurchaseOrderStates.Ordered, "B-2026-0074"), (placed.State, placed.Number));
        Assert.Equal(PurchaseOrderStates.Ordered, StateOf(draft.Id));
        Assert.Equal(3, DocumentService.CountAt(DocumentKinds.PurchasesKey));
    }

    [Fact]
    public async Task A_receipt_in_parts_leaves_the_rest_open_and_reversing_names_a_reason()
    {
        await Open();
        var open = (await PurchasingService.OpenLinesAsync(SampleStock.PlacedOrder)).Value!;
        Assert.Equal([12m, 6m], open.Lines.Select(line => line.Open));
        var input = new ReceiptInput { DeliveryNote = "88501", LocationId = SampleStock.MainStore, Lines = [new ReceiptLineInput(open.Lines[0].OrderLineId, 5), new ReceiptLineInput(open.Lines[1].OrderLineId, 0)] };
        var attempt = new WriteAttempt();
        Biz.LostAnswers = 1;
        var receipt = await PurchasingService.ReceiveAsync(SampleStock.PlacedOrder, input, attempt);
        Assert.Single(receipt.Lines);
        Assert.Equal(3, Stock.Data.Receipts.Count); // the one whose answer got lost is the same one

        open = (await PurchasingService.OpenLinesAsync(SampleStock.PlacedOrder)).Value!;
        Assert.Equal([7m, 6m], open.Lines.Select(line => line.Open));
        await Until(() => StateOf(SampleStock.PlacedOrder) == PurchaseOrderStates.PartiallyReceived);
        await Until(() => StockService.LevelOf(SampleStock.Cable)!.OnHand == 13);
        Assert.Equal([receipt.Number], (await PurchasingService.ReceiptsAsync(SampleStock.PlacedOrder)).Value!.Select(known => known.Number));

        // more than is open, nothing at all and a day that is still to come
        await Refused(() => PurchasingService.ReceiveAsync(SampleStock.PlacedOrder, input with { Lines = [new ReceiptLineInput(open.Lines[0].OrderLineId, 8)] }, new WriteAttempt()));
        var calls = Biz.CallsOf($"POST purchasing/orders/{SampleStock.PlacedOrder:D}/receipts").Count;
        await Refused(() => PurchasingService.ReceiveAsync(SampleStock.PlacedOrder, input with { Lines = [new ReceiptLineInput(open.Lines[0].OrderLineId, 0)] }, new WriteAttempt()));
        Assert.Equal("receiptDate", (await Refused(() => PurchasingService.ReceiveAsync(SampleStock.PlacedOrder, input with { ReceiptDate = new DateOnly(2026, 12, 15) }, new WriteAttempt()))).Field);
        Assert.Equal(calls, Biz.CallsOf($"POST purchasing/orders/{SampleStock.PlacedOrder:D}/receipts").Count);

        // the second part completes it
        await PurchasingService.ReceiveAsync(SampleStock.PlacedOrder, input with { Lines = [.. open.Lines.Select(line => new ReceiptLineInput(line.OrderLineId, line.Open))] }, new WriteAttempt());
        await Until(() => StateOf(SampleStock.PlacedOrder) == PurchaseOrderStates.Received);
        Assert.Equal(AnswerState.Missing, (await PurchasingService.OpenLinesAsync(SampleStock.PlacedOrder)).State);

        // a receipt that was wrong
        Assert.Equal("reason", (await Refused(() => PurchasingService.ReverseAsync(receipt.Id, " ", receipt.Revision, new WriteAttempt()))).Field);
        var reversed = await PurchasingService.ReverseAsync(receipt.Id, "Falsche Rollen", receipt.Revision, new WriteAttempt());
        Assert.Equal((ReceiptStates.Reversed, "Falsche Rollen"), (reversed.State, reversed.StateReason));
        await Until(() => StateOf(SampleStock.PlacedOrder) == PurchaseOrderStates.PartiallyReceived);
        Assert.Equal(5, (await PurchasingService.OpenLinesAsync(SampleStock.PlacedOrder)).Value!.Lines[0].Open);
    }

    [Fact]
    public async Task The_proposal_becomes_draft_orders_per_supplier()
    {
        await Open();
        var proposal = (await PurchasingService.ProposalAsync()).Value!;
        var wanted = proposal.Lines.Where(line => line.SupplierId is not null).ToList();
        Assert.NotEmpty(wanted);
        var before = DocumentService.List(DocumentKinds.PurchasesKey).Count;
        await Refused(() => PurchasingService.CreateOrdersAsync([], new WriteAttempt())); // an empty list would mean all of them
        var made = await PurchasingService.CreateOrdersAsync([.. wanted.Select(line => line.ItemId)], new WriteAttempt());
        Assert.Equal(wanted.Select(line => line.SupplierId).Distinct().Count(), made.Orders.Count);
        Assert.Equal(wanted.Count, made.Orders.Sum(order => order.Lines));
        await Until(() => DocumentService.List(DocumentKinds.PurchasesKey).Count == before + made.Orders.Count);
        Assert.All(made.Orders, order => Assert.Equal((PurchaseOrderStates.Draft, order.SupplierName), (StateOf(order.OrderId), DocumentService.RowOf(order.OrderId)!.ContactName)));
    }

    [Fact]
    public async Task A_delivery_note_takes_what_is_open_and_the_goods_leave_the_stock()
    {
        await Open();
        var order = SampleCompany.IdOf(SampleCompany.ConfirmedOrder);
        var open = (await DocumentService.OpenQuantitiesAsync(order, DocumentKinds.Order, DocumentKinds.Delivery)).Value!;
        var cable = open.Single(line => line.Open > 0 && line.LineId == Biz.Records().Documents.Find(order).Lines.First(known => known.ItemId == SampleStock.Cable).Id);
        Assert.Equal((0m, 0m, cable.Quantity), (cable.Taken, cable.Drafted, cable.Open));
        var raw = Stock.Answer("GET", $"sales/orders/{order:D}/open-quantities", "?target=sales.delivery", null).Answer!.AsArray()[0]!.AsObject();
        Assert.Equal(["drafted", "lineId", "name", "open", "quantity", "taken"], raw.Select(field => field.Key).Order(StringComparer.Ordinal)); // the words of the server's openapi, the same for every target
        var draft = await DeliveryService.CreateAsync(order, [new SuccessorLineInput(cable.LineId, 3)], new WriteAttempt());
        cable = (await DocumentService.OpenQuantitiesAsync(order, DocumentKinds.Order, DocumentKinds.Delivery)).Value!.Single(line => line.LineId == cable.LineId);
        Assert.Equal((0m, 3m, cable.Quantity - 3), (cable.Taken, cable.Drafted, cable.Open)); // a draft holds its quantity already
        Assert.Equal((DeliveryStates.Draft, 3m, order), (draft.State, draft.Lines.Single().Quantity, draft.OrderId!.Value));
        Assert.Equal(DeliveryStates.Draft, StateOf(draft.Id));

        draft = await DeliveryService.SaveAsync(draft.Id, DeliveryService.InputOf(draft) with { ShippingMethod = "DHL", Packages = 1 }, draft.Revision, new WriteAttempt());
        Assert.Equal(("DHL", 1), (draft.ShippingMethod, draft.Packages));
        Assert.Equal("packages", (await Refused(() => DeliveryService.SaveAsync(draft.Id, DeliveryService.InputOf(draft) with { Packages = -1 }, draft.Revision, new WriteAttempt()))).Field);

        var issued = await DeliveryService.RunAsync(draft.Id, DeliveryActions.Issue, null, draft.Revision, new WriteAttempt());
        Assert.Equal(DocumentPhase.Issued, issued.Phase);
        Assert.NotNull(DocumentService.RowOf(draft.Id)!.Number);
        await Until(() => StockService.LevelOf(SampleStock.Cable)!.OnHand == 5);
        await Until(() => StateOf(order) == OrderStates.PartlyDelivered);
        await Refused(() => DeliveryService.SaveAsync(draft.Id, DeliveryService.InputOf(issued), issued.Revision, new WriteAttempt()));

        Assert.Equal("reason", (await Refused(() => DeliveryService.RunAsync(draft.Id, DeliveryActions.Cancel, "", issued.Revision, new WriteAttempt()))).Field);
        var cancelled = await DeliveryService.RunAsync(draft.Id, DeliveryActions.Cancel, "Storno des Kunden", issued.Revision, new WriteAttempt());
        Assert.Equal((DeliveryStates.Cancelled, "Storno des Kunden"), (cancelled.State, cancelled.StateReason));
        await Until(() => StockService.LevelOf(SampleStock.Cable)!.OnHand == 8);
    }

    [Fact]
    public async Task A_delivery_note_opened_here_reads_offline_and_a_draft_can_go()
    {
        await Open();
        Assert.Null(DeliveryService.Find(SampleStock.DraftDelivery)); // the stream names it only
        var draft = (await DeliveryService.FreshAsync(SampleStock.DraftDelivery)).Value!;
        Assert.Equal(SalesOrder, draft.OrderId);
        Biz.GoOffline();
        Assert.Equal("DHL", DeliveryService.Find(SampleStock.DraftDelivery)!.ShippingMethod);
        Assert.Equal(AnswerState.NotReached, (await DeliveryService.FreshAsync(SampleStock.DraftDelivery)).State);
        Biz.GoOnline();
        Assert.Null(await DeliveryService.DeleteAsync(draft.Id, draft.Revision, new WriteAttempt()));
        Assert.Null(DocumentService.RowOf(draft.Id));
        Assert.Null(DeliveryService.Find(draft.Id));
    }

    [Fact]
    public async Task With_purchasing_off_nothing_of_it_is_here()
    {
        Biz.Modules = ["contacts", "items", "sales", "invoicing", "stock"];
        await Open();
        Assert.False(PurchasingService.IsReadable);
        Assert.Empty(DocumentService.List(DocumentKinds.PurchasesKey));
        Assert.Empty(PurchasingService.ConditionsOf(SampleStock.Cable));
        await StockService.RefreshSummaryAsync();
        Assert.All(StockService.Levels(), row => Assert.Equal(0, row.Ordered));
    }
}
