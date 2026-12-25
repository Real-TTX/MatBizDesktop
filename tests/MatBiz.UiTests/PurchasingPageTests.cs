using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Pages;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>Orders to suppliers, the goods that come in and the delivery notes that go out, as a person uses them.</summary>
public sealed class PurchasingPageTests : RecordWorld
{
    private static readonly Guid DraftOrder = SampleCompany.IdOf(2074);

    public PurchasingPageTests()
    {
        SamplePaper.Use();
        Biz.Records().Documents.AddSample();
        Biz.Records().AddStock();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    private SampleStock Stock => Biz.Records().Stock.Data;

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    private static async Task<T> ClickToAsync<T>(MainWindow window, Button button)
    {
        button.Focus(); // as a mouse does
        WindowTests.Click(button);
        await SettledAsync(window);
        return Assert.IsType<T>(window.CurrentPage);
    }

    private static async Task<T> OpenRecordAsync<T>(MainWindow window, string type, Guid id)
    {
        window.OpenRecord(type, id);
        await SettledAsync(window);
        await TestData.UntilAsync(() => !window.IsLoading);
        return Assert.IsType<T>(window.CurrentPage);
    }

    private static async Task GiveReasonAsync(string reason)
    {
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        AskTextDialog.Current!.Answer(reason);
        await TestData.SettleAsync(4);
    }

    [AvaloniaFact]
    public async Task A_purchase_order_is_placed_and_received_in_two_parts()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (1320, 900);
        Assert.Equal(2, window.Menu.Find(DocumentKinds.PurchasesKey)!.Badge);
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.PurchasesKey);
        Assert.Equal(5, list.List.Matching.Count);
        Assert.True(list.ReceiveButton.IsVisible && list.ProposalButton.IsVisible);

        // a draft gets a further line: the price is the one of the supplier, not the one it is sold for
        var form = await OpenRecordAsync<DocumentForm>(window, DocumentKinds.PurchaseOrder, DraftOrder);
        Assert.DoesNotContain("Wareneingang", VisibleTabs(form.Tabs));
        Assert.Null(form.ActionButton("receive"));
        WindowTests.Click(form.Lines.NewButton);
        await SettledAsync(window);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);
        line.ItemPicker!.Pick(new PickEntry(SampleStock.Belt, "Plattenspieler-Riemen Typ B", ""));
        await TestData.UntilAsync(() => line.PriceBox.Text == "3,90");
        Assert.Equal(("NW-RB", "Plattenspieler-Riemen Typ B"), (line.SupplierSkuBox.Text, line.NameBox.Text));
        line.QuantityBox.Text = "10";
        await SettledAsync(window);
        Assert.Equal("3,90", line.PriceBox.Text);
        TestData.Keep(window, "purchase-line");
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is DocumentForm);
        var saved = Documents.Find(DraftOrder).Lines[^1];
        Assert.Equal((3.90m, 10m, "NW-RB"), (saved.UnitPrice, saved.Quantity, saved.Fields[PurchasingDocuments.SupplierSku].GetString()));

        // placing it asks, and it gets its number
        form = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.Equal("Bestellen", ((IconLabel)form.ActionButton(PurchaseOrderActions.Place)!.Content!).Text);
        WindowTests.Click(form.ActionButton(PurchaseOrderActions.Place)!);
        await AnswerAsync(confirmed: true);
        await TestData.UntilAsync(() => Documents.Find(DraftOrder).State == PurchaseOrderStates.Ordered && form.ActionButton("receive") is not null);
        Assert.Equal("Bestellt als B-2026-0074.", form.Page.Message.Text);
        await TestData.UntilAsync(() => window.Menu.Find(DocumentKinds.PurchasesKey)!.Badge == 3);

        // the first part: all of one line, a part of the other
        await SettledAsync(window);
        var receipt = await ClickToAsync<ReceiptForm>(window, form.ActionButton("receive")!);
        await TestData.UntilAsync(() => !receipt.IsLoading);
        Assert.Equal([2m, 10m], receipt.Lines.Select(open => receipt.QuantityOf(open.OrderLineId)));
        Assert.False(receipt.HasUnsavedInput);
        receipt.DeliveryNoteBox.Text = "NW-6001";
        var quantity = await ClickToAsync<ReceiptLineForm>(window, receipt.QuantityButton);
        Assert.True(quantity.QuantityBox.IsKeyboardFocusWithin);
        WindowTests.Click(quantity.NextButton);
        await SettledAsync(window);
        quantity.QuantityBox.Text = "11";
        WindowTests.Click(quantity.NextButton);
        await SettledAsync(window);
        Assert.Equal("offen: 10 von 10 Stück, 1 mehr als offen", quantity.Fields.Find("quantity")!.Hint); // whether that may be says the server
        Assert.Same(receipt, window.CurrentPage);
        WindowTests.Click(receipt.SaveButton);
        await TestData.UntilAsync(() => receipt.Page.Message.IsVisible && !receipt.IsLoading);
        await SettledAsync(window);
        Assert.Equal(11, receipt.QuantityOf(receipt.Lines[1].OrderLineId)); // what somebody typed stays, and its line is the chosen one
        Assert.Equal(receipt.Lines[1].OrderLineId, receipt.Table.SelectedItem!.OrderLineId);
        quantity = await ClickToAsync<ReceiptLineForm>(window, receipt.QuantityButton);
        quantity.QuantityBox.Text = "4";
        WindowTests.Click(quantity.NextButton);
        await SettledAsync(window);
        Assert.Same(receipt, window.CurrentPage); // it was the last one
        Assert.Equal(("NW-6001", 4m), (receipt.DeliveryNoteBox.Text, receipt.QuantityOf(receipt.Lines[1].OrderLineId)));
        Assert.True(receipt.HasUnsavedInput);
        TestData.Keep(window, "receipt-in-parts");
        WindowTests.Click(receipt.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is DocumentForm);
        Assert.Contains("ist gebucht", form.Page.Message.Text, StringComparison.Ordinal);
        await TestData.UntilAsync(() => form.Document!.State == PurchaseOrderStates.PartiallyReceived);

        // the rest
        await SettledAsync(window);
        receipt = await ClickToAsync<ReceiptForm>(window, form.ActionButton("receive")!);
        await TestData.UntilAsync(() => !receipt.IsLoading);
        Assert.Equal([6m], receipt.Lines.Select(open => open.Open));
        WindowTests.Click(receipt.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is DocumentForm && form.Document!.State == PurchaseOrderStates.Received);
        await SettledAsync(window);
        Assert.Null(form.ActionButton("receive"));
        Assert.Contains("Wareneingang", VisibleTabs(form.Tabs));
        form.Tabs.SelectedIndex = 3;
        await TestData.UntilAsync(() => !form.IsLoading && form.Receipts!.Items.Count == 2);

        // one of them was wrong
        var page = await OpenRecordAsync<ReceiptPage>(window, PurchasingDocuments.Receipt, form.Receipts!.Items[0].Id);
        WindowTests.Click(page.ReverseButton);
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        Assert.DoesNotContain("Lager", AskTextDialog.Current!.Message, StringComparison.Ordinal); // whether goods are booked is a setting of the company
        await GiveReasonAsync("Falsche Riemen");
        await TestData.UntilAsync(() => Documents.Find(DraftOrder).State == PurchaseOrderStates.PartiallyReceived);
        await SettledAsync(window);
        Assert.False(page.ReverseButton.IsVisible);
        TestData.Keep(window, "receipt-reversed");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_new_order_is_for_a_supplier()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.PurchasesKey);
        var form = await ClickToAsync<DocumentForm>(window, list.NewButton);
        var supplier = Biz.Records().Contacts.First(contact => contact.Id == SampleCompany.IdOf(18));
        form.ContactPicker.Pick(new PickEntry(supplier.Id, supplier.Name, ""));
        await SettledAsync(window);
        form.Tabs.SelectedIndex = 2;
        form.SupplierReferenceBox.Text = "AB-77";
        form.DeliveryDateBox.SelectedDate = new DateTime(2026, 12, 21);
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Document is not null);
        var made = Documents.Find(form.Document!.Id);
        Assert.Equal(("AB-77", "2026-12-21", supplier.Id), (made.Fields[PurchasingDocuments.SupplierReference].GetString(), made.Fields[PurchasingDocuments.ExpectedDate].GetString(), made.ContactId!.Value));
        Assert.Null(made.Number);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_proposal_makes_drafts_of_what_is_ticked()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.PurchasesKey);
        var before = list.List.Matching.Count;
        var proposal = await ClickToAsync<ReorderPage>(window, list.ProposalButton);
        await TestData.UntilAsync(() => !proposal.IsLoading);
        var lines = proposal.Table.List.Items.Count;
        Assert.Equal(lines, proposal.Chosen.Count);
        Assert.NotEmpty(proposal.SumText);
        WindowTests.Click(proposal.AllButton);
        await SettledAsync(window);
        Assert.Empty(proposal.Chosen);
        Assert.False(proposal.CreateButton.IsEnabled);
        proposal.Toggle(Stock.Proposal().Lines[0]);
        await SettledAsync(window);
        WindowTests.Click(proposal.CreateButton);
        await TestData.UntilAsync(() => window.CurrentPage is DocumentListPage);
        await TestData.UntilAsync(() => DocumentService.List(DocumentKinds.PurchasesKey).Count == before + 1);
        Assert.Equal("Eine Bestellung ist als Entwurf angelegt.", list.Page.Message.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task More_than_ordered_comes_in_and_goes_out_when_the_server_allows_it()
    {
        var window = await OpenAsync();
        var order = SampleCompany.IdOf(SampleCompany.ConfirmedOrder);
        var sales = await OpenRecordAsync<DocumentForm>(window, DocumentKinds.Order, order);
        var parts = await ClickToAsync<DocumentPartsForm>(window, sales.ActionButton(DocumentKinds.Delivery)!);
        await TestData.UntilAsync(() => !parts.IsLoading);
        var line = Documents.Find(order).Lines.First(known => known.Kind == DocumentLineKind.Item);
        var field = parts.Fields.Find(line.Id.ToString("N"))!;
        parts.Quantities[0].Text = Formats.Number(line.Quantity + 2);
        await TestData.UntilAsync(() => field.Hint?.EndsWith(", 2 mehr als offen", StringComparison.Ordinal) == true);
        WindowTests.Click(parts.SaveButton);
        await TestData.UntilAsync(() => field.Error is not null); // the server does not allow it: it says so, at the line
        Biz.Records().ChangeStock(stock => stock.AllowsMoreThanOpen = true);
        WindowTests.Click(parts.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is DeliveryForm { Delivery: not null });
        Assert.Equal(line.Quantity + 2, ((DeliveryForm)window.CurrentPage!).Delivery!.Lines.Single(known => known.OrderLineId == line.Id).Quantity);

        var form = await OpenRecordAsync<DocumentForm>(window, DocumentKinds.PurchaseOrder, SampleStock.PlacedOrder);
        var receipt = await ClickToAsync<ReceiptForm>(window, form.ActionButton("receive")!);
        await TestData.UntilAsync(() => !receipt.IsLoading);
        var quantity = await ClickToAsync<ReceiptLineForm>(window, receipt.QuantityButton);
        quantity.QuantityBox.Text = "14";
        WindowTests.Click(quantity.SaveButton);
        await SettledAsync(window);
        WindowTests.Click(receipt.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is DocumentForm);
        Assert.Equal(14, Stock.Receipts[^1].Lines[0].Quantity);
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Goods_on_a_draft_have_not_arrived(bool isAll)
    {
        var order = Documents.Find(SampleStock.PlacedOrder);
        var draft = Guid.NewGuid();
        Stock.Receipts.Add(new ReceiptDto
        {
            Id = draft, State = ReceiptStates.Draft, StateLabel = "Entwurf", Phase = DocumentPhase.Draft, ReceiptDate = AppClock.Today, OrderId = order.Id, OrderNumber = order.Number, SupplierId = order.ContactId, Revision = 1, Actions = [],
            Lines = [.. order.Lines.Select((line, at) => new ReceiptLineDto { Id = Guid.NewGuid(), Position = at + 1, OrderLineId = line.Id, ItemId = line.ItemId, Name = line.Name, Quantity = isAll ? line.Quantity : 1 })],
        });
        var window = await OpenAsync();
        (window.Width, window.Height) = (1320, 900);
        var form = await OpenRecordAsync<DocumentForm>(window, DocumentKinds.PurchaseOrder, order.Id);
        var receipt = await ClickToAsync<ReceiptForm>(window, form.ActionButton("receive")!);
        await TestData.UntilAsync(() => !receipt.IsLoading);
        await SettledAsync(window);
        Assert.Equal(isAll ? [] : order.Lines.Select(line => line.Quantity - 1), receipt.Lines.Select(line => receipt.QuantityOf(line.OrderLineId)));
        Assert.Equal(!isAll, receipt.SaveButton.IsEnabled);
        Assert.Contains("in einem Entwurf, der noch nicht gebucht ist.", isAll ? receipt.Note! : receipt.DraftNote!, StringComparison.Ordinal);
        Assert.DoesNotContain("angekommen", receipt.Table.EmptyText, StringComparison.Ordinal);
        TestData.Keep(window, isAll ? "receipt-on-a-draft" : "receipt-partly-on-a-draft");
        Assert.True(receipt.DraftButton.IsVisible);
        WindowTests.Click(receipt.DraftButton);
        await TestData.UntilAsync(() => Data.Opened.Count == 1);
        Assert.Contains($"{draft:D}", Data.Opened[0], StringComparison.Ordinal);
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(OrderStates.Confirmed, 18, false)] // it holds its 10 itself
    [InlineData(OrderStates.Confirmed, 8, true)]
    [InlineData(OrderStates.PartlyDelivered, 10, false)]
    [InlineData(OrderStates.PartlyDelivered, 9, true)]
    [InlineData(OrderStates.Delivered, 0, null)]
    [InlineData(OrderStates.Completed, 0, null)]
    public async Task Goods_are_short_when_the_order_cannot_have_them(string state, int onHand, bool? isShort)
    {
        var order = SampleCompany.IdOf(SampleCompany.ConfirmedOrder);
        Documents.SetState(order, state);
        var at = Stock.Places.FindIndex(place => place.Item == SampleStock.Cable && place.Location == SampleStock.MainStore);
        Stock.Places[at] = Stock.Places[at] with { OnHand = onHand };
        var window = await OpenAsync();
        var form = await OpenRecordAsync<DocumentForm>(window, DocumentKinds.Order, order);
        Assert.Equal(isShort, form.Side.StockCard?.Single(item => item.Name.StartsWith("Lautsprecherkabel", StringComparison.Ordinal)).IsShort);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_words_on_the_buttons_are_in_the_language_of_the_program()
    {
        Documents.Change(DraftOrder, document => document with { Actions = [.. document.Actions.Select(action => action with { Label = "Place order" })] });
        Documents.Change(SampleStock.PlacedOrder, document => document with { Actions = [.. document.Actions.Select(action => action with { Label = "Cancel order" })] });
        Documents.Change(SampleStock.PartlyReceivedOrder, document => document with { Actions = [.. document.Actions.Select(action => action with { Label = "Cancel the rest" })] });
        var window = await OpenAsync();
        foreach (var (order, action, word) in new[]
        {
            (DraftOrder, PurchaseOrderActions.Place, "Bestellen"), (SampleStock.PlacedOrder, PurchaseOrderActions.Cancel, "Bestellung stornieren"), (SampleStock.PartlyReceivedOrder, PurchaseOrderActions.Cancel, "Rest stornieren"),
        })
        {
            var form = await OpenRecordAsync<DocumentForm>(window, DocumentKinds.PurchaseOrder, order);
            Assert.Equal(word, ((IconLabel)form.ActionButton(action)!.Content!).Text);
        }

        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_order_becomes_a_delivery_note_that_is_issued_and_cancelled()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (1320, 900);
        var order = await OpenRecordAsync<DocumentForm>(window, DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.ConfirmedOrder));
        var card = order.Side.StockCard!;
        Assert.Contains(card, item => item is { IsShort: true });
        TestData.Keep(window, "order-stock-card");
        var parts = await ClickToAsync<DocumentPartsForm>(window, order.ActionButton(DocumentKinds.Delivery)!);
        await TestData.UntilAsync(() => !parts.IsLoading);
        parts.Quantities[0].Text = "1";
        WindowTests.Click(parts.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is DeliveryForm { Delivery: not null });
        var form = (DeliveryForm)window.CurrentPage!;
        form.Tabs.SelectedIndex = 1;
        form.MethodBox.Text = "DHL";
        form.PackagesBox.Text = "1";
        WindowTests.Click(form.IssueButton); // saves what is typed first
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.DoesNotContain("Lager", ConfirmDialog.Current!.Message, StringComparison.Ordinal);
        await AnswerAsync(confirmed: true);
        await TestData.UntilAsync(() => form.Delivery!.Phase == DocumentPhase.Issued);
        Assert.Equal(("DHL", 1m), (form.Delivery!.ShippingMethod, form.Delivery.Packages));
        Assert.False(form.SaveButton.IsVisible || form.DeleteButton.IsVisible || form.IssueButton.IsVisible);
        await SettledAsync(window);
        TestData.Keep(window, "delivery-issued");
        WindowTests.Click(form.CancelButton);
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        Assert.DoesNotContain("Lager", AskTextDialog.Current!.Message, StringComparison.Ordinal);
        await GiveReasonAsync("Falsch gepackt");
        await TestData.UntilAsync(() => form.Delivery!.State == DeliveryStates.Cancelled);

        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.DeliveriesKey);
        Assert.Equal(3, list.List.Matching.Count);
        Assert.False(list.NewButton.IsVisible || list.PrintButton.IsVisible || list.ReceiveButton.IsVisible);
        WindowTests.Click(list.PdfButton);
        await TestData.UntilAsync(() => Data.Opened.Count == 1);
        WindowTests.Close(window);
    }
}
