using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Sales;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Dialogs;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>An answer of the server arrives while a person goes on typing, chooses something else or saves: what they typed is still there afterwards. And what the pages say when the server refuses.</summary>
public sealed class DocumentAnswerPageTests : RecordWorld
{
    private const string PrepareInvoice = "POST invoicing/invoices/prepare";
    private static readonly Guid Studio = SampleCompany.IdOf(SampleCompany.Nordlicht);

    public DocumentAnswerPageTests()
    {
        SamplePaper.Use();
        Documents.AddSample();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    private static PickEntry HotelEntry => new(Hotel, "Hotel Hafenblick KG", "");

    private static PickEntry StudioEntry => new(Studio, "Studio Nordlicht", "");

    public override void Dispose()
    {
        (SampleAnswers.Paper, SampleAnswers.PaperPages) = (null, null);
        base.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------------------- the customer

    [AvaloniaFact]
    public async Task What_is_typed_while_the_customer_is_looked_up_stays()
    {
        var (window, form) = await NewInvoiceAsync();
        form.BillingAddress.NameBox.Focus();
        var answer = Biz.HoldCall(PrepareInvoice);
        form.ContactPicker.Pick(HotelEntry);
        await TestData.SettleAsync(4);
        Assert.True(form.IsLoading);
        form.SubjectBox.Text = "Kabel ";
        form.IntroBox.Text = "Moin";
        form.BuyerReferenceBox.Text = "getippt";
        form.BillingAddress.Street.Text = "Getippt 9 ";
        form.BillingAddress.Street.Focus();
        form.BillingAddress.Street.CaretIndex = 3;
        await TestData.SettleAsync(4);
        answer.SetResult();
        await SettledAsync(window);

        Assert.Equal(("Kabel ", "Moin", "getippt", "Getippt 9 "), (form.SubjectBox.Text, form.IntroBox.Text, form.BuyerReferenceBox.Text, form.BillingAddress.Street.Text));
        Assert.True(form.BillingAddress.Street.IsKeyboardFocusWithin);
        Assert.Equal(3, form.BillingAddress.Street.CaretIndex);
        Assert.Equal((Hotel, "Hotel Hafenblick KG"), (form.ContactPicker.ChosenId, form.BillingAddress.NameBox.Text)); // and what nobody touched is the customer's
        Assert.False(string.IsNullOrEmpty(form.BillingAddress.City.Text));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Of_two_customers_the_last_one_counts_also_when_the_first_answer_comes_later()
    {
        var (window, form) = await NewInvoiceAsync();
        var slow = Biz.HoldCall(PrepareInvoice);
        form.ContactPicker.Pick(HotelEntry);
        await TestData.SettleAsync(4);
        form.ContactPicker.Pick(StudioEntry);
        await TestData.UntilAsync(() => form.BillingAddress.NameBox.Text == "Studio Nordlicht");
        slow.SetResult();
        await SettledAsync(window);
        Assert.Equal((Studio, "Studio Nordlicht"), (form.ContactPicker.ChosenId, form.BillingAddress.NameBox.Text));

        // back at the customer from before while another one is looked up: nothing changes
        form.SubjectBox.Text = "Kabel";
        slow = Biz.HoldCall(PrepareInvoice);
        form.ContactPicker.Pick(HotelEntry);
        await TestData.SettleAsync(4);
        form.ContactPicker.Pick(StudioEntry);
        slow.SetResult();
        await SettledAsync(window);
        Assert.Equal((Studio, "Studio Nordlicht"), (form.ContactPicker.ChosenId, form.BillingAddress.NameBox.Text));
        WindowTests.Click(form.SaveButton);
        await SettledAsync(window);
        Assert.Equal((Studio, "Studio Nordlicht"), (form.Document!.ContactId, form.Document.BillingAddress!.Name));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Saving_waits_for_the_customer_that_is_on_its_way()
    {
        var (window, form) = await NewInvoiceAsync();
        var count = Documents.All.Count;
        var answer = Biz.HoldCall(PrepareInvoice);
        form.ContactPicker.Pick(HotelEntry);
        await TestData.SettleAsync(4);
        WindowTests.Click(form.SaveButton);
        await TestData.SettleAsync(4);
        Assert.Equal(count, Documents.All.Count);
        WindowTests.Click(form.SaveButton); // it runs already: a second click does nothing
        form.SubjectBox.Text = "Vor der Antwort";
        answer.SetResult();
        await SettledAsync(window);
        Assert.Equal(count + 1, Documents.All.Count);
        Assert.Equal((Hotel, "Vor der Antwort", "Hotel Hafenblick KG"), (form.Document!.ContactId, form.Document.Subject, form.Document.BillingAddress!.Name));
        Assert.False(form.HasUnsavedInput);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_customer_the_server_did_not_answer_for_is_asked_for_again_when_saving()
    {
        var (window, form) = await NewInvoiceAsync();
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, PrepareInvoice);
        form.ContactPicker.Pick(HotelEntry);
        await SettledAsync(window);
        Assert.NotNull(form.Fields.Find("contactId")!.Error);
        form.BillingAddress.Street.Text = "Getippt 9";
        WindowTests.Click(form.SaveButton); // still no answer: nothing is saved, and the field says why
        await SettledAsync(window);
        Assert.Null(form.Document);
        Assert.NotNull(form.Fields.Find("contactId")!.Error);

        Biz.Trouble = null;
        WindowTests.Click(form.SaveButton);
        await SettledAsync(window);
        Assert.Equal((Hotel, "Hotel Hafenblick KG", "Getippt 9"), (form.Document?.ContactId, form.Document?.BillingAddress?.Name, form.Document?.BillingAddress?.Street));
        Assert.Null(form.Fields.Find("contactId")!.Error);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- net or gross

    [AvaloniaFact]
    public async Task What_is_typed_while_the_prices_are_turned_stays_and_saving_waits_for_them()
    {
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Order, SampleCompany.OpenOrder);
        var lines = form.Document!.Lines;
        var answer = Biz.HoldCall("POST sales/orders/price-mode");
        ChoiceBox.Choose(form.PriceModeChoice, nameof(PriceMode.Net));
        await TestData.SettleAsync(4);
        form.SubjectBox.Text = "Getippt ";
        form.Lines.Table.SelectedItem = form.Lines.Table.List.Items.OfType<LineRow>().First();
        WindowTests.Click(form.Lines.DownButton);
        await TestData.SettleAsync(4);
        WindowTests.Click(form.SaveButton);
        await TestData.SettleAsync(4);
        Assert.Equal(PriceMode.Gross, Documents.Find(form.Document.Id).PriceMode);
        answer.SetResult();
        await SettledAsync(window);

        var saved = Documents.Find(form.Document.Id);
        Assert.Equal((PriceMode.Net, "Getippt"), (saved.PriceMode, saved.Subject));
        Assert.Equal([lines[1].Id, lines[0].Id, lines[2].Id, lines[3].Id], saved.Lines.Select(line => line.Id));
        Assert.Equal(lines[0].UnitPrice, saved.Lines[1].UnitPrice); // it is not the price of the item, so the number stays, and the page says so
        Assert.Contains("Sie behalten ihren Preis.", form.Page.Message.Text, StringComparison.Ordinal);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_price_mode_that_is_chosen_back_or_refused_leaves_the_prices()
    {
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Order, SampleCompany.OpenOrder);
        var prices = Prices();
        var slow = Biz.HoldCall("POST sales/orders/price-mode");
        ChoiceBox.Choose(form.PriceModeChoice, nameof(PriceMode.Net));
        await TestData.SettleAsync(4);
        ChoiceBox.Choose(form.PriceModeChoice, nameof(PriceMode.Gross));
        slow.SetResult();
        await SettledAsync(window);
        Assert.Equal((nameof(PriceMode.Gross), false), (ChoiceBox.KeyOf(form.PriceModeChoice), form.HasUnsavedInput));
        Assert.Equal(prices, Prices());

        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, "POST sales/orders/price-mode");
        ChoiceBox.Choose(form.PriceModeChoice, nameof(PriceMode.Net));
        await SettledAsync(window);
        Assert.Equal((nameof(PriceMode.Gross), true, false), (ChoiceBox.KeyOf(form.PriceModeChoice), form.Page.Message.HasMessage, form.HasUnsavedInput));
        Assert.Equal(prices, Prices());
        WindowTests.Close(window);

        List<decimal> Prices() => [.. form.Lines.Table.List.Items.OfType<LineRow>().Select(row => row.Line.UnitPrice)];
    }

    // ---------------------------------------------------------------------------------------------------------------- the item of a line

    [AvaloniaFact]
    public async Task What_is_typed_while_the_prices_of_an_item_are_on_their_way_stays()
    {
        var window = await OpenAsync();
        var line = await LineAsync(window, Documents.Find(SampleCompany.IdOf(193)), null);
        var answer = Biz.HoldCall($"GET items/{Turntable:D}/prices");
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await TestData.SettleAsync(4);
        Assert.Equal("749,00", line.PriceBox.Text); // the price of the item is here at once
        line.NameBox.Text = "Vorführgerät";
        line.DescriptionBox.Text = "";
        line.PriceBox.Text = "700";
        line.QuantityBox.Text = "5";
        await TestData.SettleAsync(4);
        answer.SetResult();
        await SettledAsync(window);
        Assert.Equal(("Vorführgerät", "", "700", "5"), (line.NameBox.Text, line.DescriptionBox.Text ?? "", line.PriceBox.Text, line.QuantityBox.Text));

        // the price of another quantity takes the place of the one of the list, but not of an empty field somebody is about to type in
        line.PriceBox.Text = "719";
        line.QuantityBox.Text = "1";
        await TestData.SettleAsync(4);
        Assert.Equal("749,00", line.PriceBox.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Of_two_items_the_last_one_counts_and_saving_waits_for_its_price()
    {
        var window = await OpenAsync();
        var quote = Documents.Find(SampleCompany.IdOf(193));
        var line = await LineAsync(window, quote, null);
        var cable = SampleCompany.IdOf(214);
        var first = Biz.HoldCall($"GET items/{Turntable:D}/prices");
        line.QuantityBox.Text = "5";
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await TestData.SettleAsync(4);
        line.ItemPicker.Pick(new PickEntry(cable, "Lautsprecherkabel", ""));
        await TestData.SettleAsync(4);
        var price = line.PriceBox.Text;
        first.SetResult();
        await SettledAsync(window);
        Assert.Equal((cable, price), (line.ItemPicker.ChosenId, line.PriceBox.Text));

        var last = Biz.HoldCall($"GET items/{Turntable:D}/prices");
        line.ItemPicker.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await TestData.SettleAsync(4);
        WindowTests.Click(line.SaveButton);
        await TestData.SettleAsync(4);
        Assert.Single(Documents.Find(quote.Id).Lines);
        last.SetResult();
        await SettledAsync(window);
        await TestData.UntilAsync(() => Documents.Find(quote.Id).Lines.Count == 2);
        Assert.Equal((Turntable, 719m), (Documents.Find(quote.Id).Lines[1].ItemId!.Value, Documents.Find(quote.Id).Lines[1].UnitPrice)); // the one for five
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(1, 749, 5, 719)]
    [InlineData(5, 719, 1, 749)]
    [InlineData(1, 700, 5, 700)] // a price of one's own
    public async Task A_quantity_typed_before_the_prices_of_a_stored_line_are_here_gets_its_price(int before, int stored, int quantity, int expected)
    {
        var window = await OpenAsync();
        var draft = Draft(new DocumentLineInput { ItemId = Turntable, Name = "Plattenspieler PS-200", Quantity = before, UnitPrice = stored });
        var answer = Biz.HoldCall($"GET items/{Turntable:D}/prices");
        var line = new DocumentLineForm(draft, draft.Lines[0].Id, DocumentLineKind.Item);
        window.Show(DocumentKinds.QuotesKey, line);
        await TestData.SettleAsync(4);
        line.QuantityBox.Text = $"{quantity}";
        await TestData.SettleAsync(4);
        WindowTests.Click(line.SaveButton);
        await TestData.SettleAsync(4);
        Assert.Equal(before, Documents.Find(draft.Id).Lines[0].Quantity);
        answer.SetResult();
        await SettledAsync(window);
        await TestData.UntilAsync(() => Documents.Find(draft.Id).Lines[0].Quantity == quantity);
        Assert.Equal(expected, Documents.Find(draft.Id).Lines[0].UnitPrice);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Prices_the_server_did_not_say_are_asked_for_again_when_saving()
    {
        var window = await OpenAsync();
        var draft = Draft(new DocumentLineInput { ItemId = Turntable, Name = "Plattenspieler PS-200", Quantity = 1, UnitPrice = 749 });
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, $"GET items/{Turntable:D}/prices");
        var line = await LineAsync(window, draft, null);
        line.QuantityBox.Text = "5";
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await SettledAsync(window);
        Assert.Equal("749,00", line.PriceBox.Text);
        WindowTests.Click(line.SaveButton); // still no answer: nothing is saved, and the field says why
        await SettledAsync(window);
        Assert.Equal("Der Server hat den Preis nicht genannt. Gib ihn ein oder speichere noch einmal.", line.Fields.Find("unitPrice")!.Error);
        Assert.Single(Documents.Find(draft.Id).Lines);
        Biz.Trouble = null;
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Documents.Find(draft.Id).Lines.Count == 2);
        Assert.Equal(719, Documents.Find(draft.Id).Lines[1].UnitPrice);
        await SettledAsync(window);

        // a price somebody typed needs no answer, also when it is the same number
        Biz.Trouble = HttpStatusCode.ServiceUnavailable;
        line = await LineAsync(window, Documents.Find(draft.Id), null);
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await SettledAsync(window);
        line.PriceBox.Text = "749";
        await TestData.SettleAsync(4);
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Documents.Find(draft.Id).Lines.Count == 3);
        Assert.Equal(749, Documents.Find(draft.Id).Lines[2].UnitPrice);
        await SettledAsync(window);

        // a stored line keeps its price as long as its quantity is the same
        line = await LineAsync(window, Documents.Find(draft.Id), draft.Lines[0].Id);
        line.DescriptionBox.Text = "mit Haube";
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Documents.Find(draft.Id).Lines[0].Description == "mit Haube");
        await SettledAsync(window);
        line = await LineAsync(window, Documents.Find(draft.Id), draft.Lines[0].Id);
        line.QuantityBox.Text = "5";
        await TestData.SettleAsync(4);
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.NotNull(line.Fields.Find("unitPrice")!.Error);
        Biz.Trouble = null;
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Documents.Find(draft.Id).Lines[0].Quantity == 5);
        Assert.Equal(719, Documents.Find(draft.Id).Lines[0].UnitPrice);
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_entry_of_the_list_that_is_clicked_wins_over_the_words_in_the_field(bool isNew)
    {
        var window = await OpenAsync();
        var draft = Draft(new DocumentLineInput { ItemId = SampleCompany.IdOf(214), Name = "Lautsprecherkabel", Quantity = 1, UnitPrice = 3 });
        var line = await LineAsync(window, draft, isNew ? null : draft.Lines[0].Id);
        var picker = line.ItemPicker!;
        await TypeOverAsync(window, picker, "Plattenspieler");
        Assert.True(picker.IsDropDownOpen);
        var entry = picker.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single().Child!.GetVisualDescendants().OfType<ListBoxItem>()
            .Single(item => item.DataContext is PickEntry { Id: var id } && id == Turntable);
        var top = TopLevel.GetTopLevel(entry)!;
        var place = Avalonia.VisualExtensions.TranslatePoint(entry, new Avalonia.Point(20, entry.Bounds.Height / 2), top)!.Value;
        top.MouseMove(place);
        top.MouseDown(place, Avalonia.Input.MouseButton.Left);
        await TestData.SettleAsync(4); // a finger is slower than the program
        top.MouseUp(place, Avalonia.Input.MouseButton.Left);
        await SettledAsync(window);
        Assert.Equal((Turntable, "Plattenspieler PS-200", "749,00", false), (picker.ChosenId, line.NameBox.Text, line.PriceBox.Text, picker.IsDropDownOpen));

        // and words that are left standing are still the name, with the list open or not
        foreach (var words in new[] { "Riemen", "Aufbau vor Ort" })
        {
            line.QuantityBox.Focus();
            await TypeOverAsync(window, picker, words);
            Assert.Equal(words == "Riemen", picker.IsDropDownOpen);
            line.QuantityBox.Focus();
            await SettledAsync(window);
            Assert.Equal((null, words), (picker.ChosenId, line.NameBox.Text));
            line.NameBox.Text = "";
        }

        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Words_in_place_of_an_item_become_the_name_or_are_refused_but_never_lost()
    {
        var window = await OpenAsync();
        var quote = Documents.Find(SampleCompany.IdOf(SampleCompany.SentQuote));
        var draft = Documents.Add(DocumentKinds.Quote, DocumentService.InputOf(quote) with { Id = null });
        var line = await LineAsync(window, draft, draft.Lines[0].Id);
        await TypeOverAsync(window, line.ItemPicker!, "Aufbau vor Ort");
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.Equal((null, "Aufbau vor Ort"), (Documents.Find(draft.Id).Lines[0].ItemId, Documents.Find(draft.Id).Lines[0].Name)); // the name was the one of the item

        line = await LineAsync(window, Documents.Find(draft.Id), draft.Lines[1].Id);
        line.NameBox.Text = "Mein Name";
        await TypeOverAsync(window, line.ItemPicker!, "Noch ein Wort");
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.Same(line, window.CurrentPage);
        Assert.Equal("Wähle den Artikel aus der Liste.", line.Fields.Find("itemId")!.Error);
        Assert.Equal(draft.Lines[1].Name, Documents.Find(draft.Id).Lines[1].Name);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Whoever_saves_while_the_list_is_open_does_not_get_the_one_from_before()
    {
        var window = await OpenAsync();
        var draft = Documents.Add(DocumentKinds.Quote, DocumentService.InputOf(Documents.Find(SampleCompany.IdOf(SampleCompany.SentQuote))) with { Id = null, ContactId = Hotel });
        var line = await LineAsync(window, draft, draft.Lines[0].Id);
        await TypeOverAsync(window, line.ItemPicker!, "Riemen");
        Assert.True(line.ItemPicker!.IsDropDownOpen);
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.Equal((null, "Riemen"), (Documents.Find(draft.Id).Lines[0].ItemId, Documents.Find(draft.Id).Lines[0].Name));

        await ShowAsync<DocumentListPage>(window, DocumentKinds.QuotesKey);
        window.OpenRecord(DocumentKinds.Quote, draft.Id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        form.Tabs.SelectedItem = form.ContactPicker.GetLogicalAncestors().OfType<TabItem>().First();
        await TypeOverAsync(window, form.ContactPicker, "Studio");
        Assert.True(form.ContactPicker.IsDropDownOpen);
        WindowTests.Click(form.SaveButton);
        await SettledAsync(window);
        Assert.Equal("Wähle den Kunden aus der Liste.", form.Fields.Find("contactId")!.Error);
        Assert.Equal("Studio", form.ContactPicker.Text);
        Assert.Equal(Hotel, Documents.Find(draft.Id).ContactId);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_agreed_price_stays_whatever_the_quantity()
    {
        var window = await OpenAsync();
        var order = Documents.Add(DocumentKinds.Order, new DocumentInput
        {
            Contact = new DocumentPartyDto { Name = "Studio Nordlicht" }, Lines = [new DocumentLineInput { ItemId = Turntable, Name = "Plattenspieler PS-200", Quantity = 10, UnitPrice = 749 }],
        }, OrderStates.Confirmed);
        var bill = await DocumentService.ConvertAsync(DocumentKinds.Order, order.Id, DocumentKinds.Invoice, null, new WriteAttempt());
        var line = await LineAsync(window, bill, bill.Lines[0].Id);
        line.QuantityBox.Text = "5"; // the list has 719 for five
        await TestData.SettleAsync(4);
        Assert.Equal("749,00", line.PriceBox.Text);

        // another item has a price of its own, and back at this one it is the agreed one
        line.ItemPicker!.Pick(new PickEntry(SampleCompany.IdOf(214), "Lautsprecherkabel", ""));
        await SettledAsync(window);
        Assert.NotEqual("749,00", line.PriceBox.Text);
        line.ItemPicker.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await SettledAsync(window);
        Assert.Equal("749,00", line.PriceBox.Text);
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_price_of_an_item_that_took_the_place_of_the_ordered_one_was_never_agreed(bool isOrderHere)
    {
        var window = await OpenAsync();
        var order = Documents.Add(DocumentKinds.Order, new DocumentInput
        {
            PriceMode = Documents.Find(SampleCompany.IdOf(193)).PriceMode, Contact = new DocumentPartyDto { Name = "Studio Nordlicht" },
            Lines = [new DocumentLineInput { ItemId = SampleCompany.IdOf(214), Name = "Lautsprecherkabel", Quantity = 1, UnitPrice = 3 }],
        }, OrderStates.Confirmed);
        if (isOrderHere)
        {
            Assert.NotNull((await DocumentService.FreshAsync(order.Id, DocumentKinds.Order)).Value);
        }

        var bill = await DocumentService.ConvertAsync(DocumentKinds.Order, order.Id, DocumentKinds.Invoice, null, new WriteAttempt());
        var line = await LineAsync(window, bill, bill.Lines[0].Id);
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await SettledAsync(window);
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Documents.Find(bill.Id).Lines[0].ItemId == Turntable);
        await SettledAsync(window);

        var calls = Biz.Calls.Count;
        line = await LineAsync(window, Documents.Find(bill.Id), bill.Lines[0].Id);
        Assert.Equal(("749,00", ""), (line.PriceBox.Text, line.PriceNote));
        line.QuantityBox.Text = "5";
        await TestData.SettleAsync(4);
        Assert.Equal(isOrderHere ? "719,00" : "749,00", line.PriceBox.Text); // not here: nobody can say it, so the price stays and the note has the one of the list
        Assert.Equal(isOrderHere ? "" : $"eigener Preis, laut Liste {Formats.Money(719, bill.Currency)}", line.PriceNote);
        Assert.DoesNotContain(Biz.Calls.Skip(calls), call => call.Name.StartsWith("GET sales", StringComparison.Ordinal));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_new_line_whose_answer_was_lost_is_there_after_loading_again()
    {
        SettingsService.Update(settings => settings with { AllowOfflineDrafts = false }); // else it waits (OutboxPageTests)
        var window = await OpenAsync();
        var draft = Documents.Find(SampleCompany.IdOf(193));
        var line = await LineAsync(window, draft, null);
        line.NameBox.Text = "Aufbau";
        line.PriceBox.Text = "85";
        Biz.LostAnswers = 2; // the one of the program's own second try too
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => line.Page.Message.HasMessage);
        Assert.Equal(2, Documents.Find(draft.Id).Lines.Count);
        line.QuantityBox.Text = "3";
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => line.Conflict.Text is not null);
        WindowTests.Click(line.Conflict.ReloadButton);
        await SettledAsync(window);
        Assert.Equal(("Position 2", "Aufbau"), (line.Page.Title, line.NameBox.Text));
        line.QuantityBox.Text = "3";
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Documents.Find(draft.Id).Lines[1].Quantity == 3);
        Assert.Equal(2, Documents.Find(draft.Id).Lines.Count);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the lines on the page

    [AvaloniaFact]
    public async Task The_lines_of_a_copy_can_be_told_apart()
    {
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Quote, SampleCompany.SentQuote);
        WindowTests.Click(form.ActionButton("copy")!);
        await SettledAsync(window);
        var copy = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.NotSame(form, copy);
        var rows = copy.Lines.Table.List.Items.OfType<LineRow>().ToList();
        copy.Lines.Table.SelectedItem = rows[1];
        WindowTests.Click(copy.Lines.UpButton);
        await SettledAsync(window);
        Assert.Equal((rows[1].Id, 1), (copy.Lines.Table.SelectedItem!.Id, copy.Lines.Table.SelectedItem.Position));
        copy.Lines.Table.SelectedItem = copy.Lines.Table.List.Items.OfType<LineRow>().Last();
        WindowTests.Click(copy.Lines.OpenButton);
        await SettledAsync(window);
        Assert.Equal((rows[0].Line.Name, "Position 2"), (Assert.IsType<DocumentLineForm>(window.CurrentPage) is var line ? line.NameBox.Text : null, line.Page.Title));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_sync_without_a_change_neither_draws_the_lines_again_nor_scrolls()
    {
        var window = await OpenAsync();
        var draft = Documents.Add(DocumentKinds.Order, new DocumentInput
        {
            Contact = new DocumentPartyDto { Name = "Studio Nordlicht" }, Lines = [.. Enumerable.Range(1, 40).Select(number => new DocumentLineInput { Name = $"Teil {number}", Quantity = 1, UnitPrice = number })],
        });
        Assert.True(await SyncService.SyncNowAsync());
        window.OpenRecord(DocumentKinds.Order, draft.Id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        var table = form.Lines.Table;
        var scroll = form.Lines.FindAncestorOfType<ScrollViewer>()!;
        table.FocusChosen();
        scroll.Offset = new Avalonia.Vector(0, 900);
        await TestData.SettleAsync(3);
        var (rows, place) = (Containers(), scroll.Offset);
        Assert.True(place.Y > 600, $"The page is scrolled to {place}");
        for (var round = 0; round < 2; round++)
        {
            Assert.True(await SyncService.SyncNowAsync());
            await SettledAsync(window);
        }

        Assert.Same(table, form.Lines.Table);
        Assert.Equal(place, scroll.Offset);
        Assert.True(rows.SequenceEqual(Containers(), ReferenceEqualityComparer.Instance));
        Assert.True(rows[0].IsKeyboardFocusWithin);

        // somebody else changes a line: the page has it, and stays where the person reads
        Documents.Change(draft.Id, document => document with { Lines = [.. document.Lines.Select(line => line.Name == "Teil 30" ? line with { Name = "Teil 30 neu" } : line)] });
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => table.List.Items.OfType<LineRow>().Any(row => row.Line.Name == "Teil 30 neu"));
        await SettledAsync(window);
        Assert.Equal(place, scroll.Offset);
        WindowTests.Close(window);

        List<Control> Containers() => [.. table.List.GetRealizedContainers()];
    }

    [AvaloniaFact]
    public async Task Amounts_in_a_currency_without_a_sign_are_not_cut_off()
    {
        var window = await OpenAsync();
        var draft = Documents.Add(DocumentKinds.Order, new DocumentInput
        {
            Currency = "CHF", Contact = new DocumentPartyDto { Name = "Studio Nordlicht" }, Lines = [new DocumentLineInput { Name = "Anlage", Quantity = 10, UnitPrice = 12_345.67m }],
        });
        Assert.True(await SyncService.SyncNowAsync());
        window.OpenRecord(DocumentKinds.Order, draft.Id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        foreach (var width in new[] { 1320, 1000 })
        {
            window.Width = width;
            await SettledAsync(window);
            var row = form.Lines.Table.List.ContainerFromIndex(0)!;
            var amounts = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Text?.Contains("CHF", StringComparison.Ordinal) == true).ToList();
            Assert.Equal(2, amounts.Count);
            Assert.All(amounts, text => Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed || line.HasOverflowed));
            TestData.Keep(window, $"order-chf-{width}");
        }

        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the next document, and what the server refuses

    [AvaloniaFact]
    public async Task A_deduction_is_asked_for_by_its_size()
    {
        var window = await OpenAsync();
        var order = Documents.Add(DocumentKinds.Order, new DocumentInput
        {
            Contact = new DocumentPartyDto { Name = "Studio Nordlicht" },
            Lines = [new DocumentLineInput { Name = "Boxen", Quantity = 4, UnitPrice = 100, Unit = "Stück" }, new DocumentLineInput { Name = "Rücknahme alter Boxen", Quantity = -2, UnitPrice = 30, Unit = "Stück" }],
        }, OrderStates.Confirmed);
        Assert.True(await SyncService.SyncNowAsync());
        var parts = new DocumentPartsForm(Documents.Find(order.Id), DocumentKinds.Invoice);
        window.Show(DocumentKinds.OrdersKey, parts);
        await SettledAsync(window);
        Assert.Equal(["4", "2"], parts.Quantities.Select(box => box.Text));
        Assert.Equal("Abzug, offen: 2 Stück", parts.Fields.Find(order.Lines[1].Id.ToString("N"))!.Hint);
        TestData.Keep(window, "order-parts-deduction");
        parts.Quantities[1].Text = "3";
        WindowTests.Click(parts.SaveButton);
        await SettledAsync(window);
        Assert.Equal("Offen sind noch 2.", parts.Fields.Find(order.Lines[1].Id.ToString("N"))!.Error);
        parts.Quantities[1].Text = "-1";
        WindowTests.Click(parts.SaveButton);
        await SettledAsync(window);
        var bill = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.Equal([4m, -1m], bill.Document!.Lines.Select(line => line.Quantity));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_credit_note_whose_reason_was_not_written_opens_and_says_so()
    {
        var window = await OpenAsync();
        var id = SampleCompany.IdOf(SampleCompany.LatestInvoice);
        var parts = new DocumentPartsForm(Documents.Find(id), null);
        window.Show(DocumentKinds.InvoicesKey, parts);
        await SettledAsync(window);
        parts.ReasonBox.Text = "Ein Lautsprecher war defekt";
        (Biz.Trouble, Biz.TroubleCode, Biz.TroubleOnly) = (HttpStatusCode.UnprocessableEntity, "invalid", "PUT invoicing/credit-notes");
        WindowTests.Click(parts.SaveButton);
        await SettledAsync(window);
        var credit = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.Equal(id, credit.Document!.CounterOfId);
        Assert.Contains("Ein Lautsprecher war defekt", credit.Page.Message.Text, StringComparison.Ordinal);
        Assert.Single(Documents.All, document => document.CounterOfId == id);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_reason_the_server_does_not_take_is_asked_for_again_with_what_was_typed()
    {
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Invoice, SampleCompany.LatestInvoice);
        WindowTests.Click(form.ActionButton(InvoiceActions.Cancel)!);
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        var long_ = new string('x', 1001);
        var first = AskTextDialog.Current!;
        Assert.Null(first.Field.Error);
        first.Answer(long_);
        await TestData.UntilAsync(() => AskTextDialog.Current is { } next && next != first);
        var second = AskTextDialog.Current!;
        Assert.Equal((long_, true), (second.TextField.Text, second.ConfirmButton.IsEnabled));
        Assert.False(string.IsNullOrEmpty(second.Field.Error));
        TestData.Keep(second, "reason-again");
        second.TextField.Text = "Falscher Kunde";
        await TestData.SettleAsync(2);
        Assert.Null(second.Field.Error);
        second.Answer("Falscher Kunde");
        await SettledAsync(window);
        Assert.Equal((InvoiceStates.Cancelled, "Falscher Kunde"), (form.Document!.State, form.Document.StateReason));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_action_the_document_does_not_have_any_more_is_said_on_the_page()
    {
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Order, SampleCompany.ConfirmedOrder);
        (Biz.Trouble, Biz.TroubleCode, Biz.TroubleField, Biz.TroubleOnly) = (HttpStatusCode.UnprocessableEntity, "action_not_allowed", "action", "POST sales/orders/");
        WindowTests.Click(form.ActionButton(OrderActions.Complete)!);
        await SettledAsync(window);
        Assert.True(form.Page.Message.HasMessage);
        Assert.False(string.IsNullOrWhiteSpace(form.Page.Message.Text));
        Assert.Null(AskTextDialog.Current);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_draft_with_a_number_can_be_deleted_and_the_question_names_the_number()
    {
        var window = await OpenAsync();
        await ShowAsync<DocumentListPage>(window, DocumentKinds.QuotesKey);
        var form = await FormAsync(window, DocumentKinds.Quote, 193);
        Assert.True(form.DeleteButton.IsVisible);
        WindowTests.Click(form.DeleteButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Contains("Die Nummer AN-2026-0193 wird nicht wieder vergeben.", ConfirmDialog.Current!.Message, StringComparison.Ordinal);
        await AnswerAsync(true);
        await SettledAsync(window);
        Assert.DoesNotContain(Documents.All, document => document.Number == "AN-2026-0193");
        form = await FormAsync(window, DocumentKinds.Quote, SampleCompany.SentQuote);
        Assert.False(form.DeleteButton.IsVisible);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_buttons_follow_the_rights_of_the_person()
    {
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Invoice, SampleCompany.LatestInvoice);
        Assert.NotNull(form.ActionButton("credit"));
        Biz.Rights = [.. SampleCompany.Me().Rights.Where(right => right != "invoicing.write")];
        Documents.Has = Biz.Rights.Contains;
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => form.ActionButton("credit") is null);
        await SettledAsync(window);
        Assert.Null(form.ActionButton("copy"));

        var parts = new DocumentPartsForm(form.Document!, null);
        window.Show(DocumentKinds.InvoicesKey, parts);
        await SettledAsync(window);
        Assert.False(parts.SaveButton.IsEnabled);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the preview

    [AvaloniaFact]
    public async Task The_preview_comes_when_the_server_is_there_again()
    {
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Invoice, SampleCompany.DraftInvoice);
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        form.Tabs.SelectedIndex = 3;
        await SettledAsync(window);
        Assert.Equal((0, "Die Vorschau braucht den Server."), (form.Paper.PageCount, form.Paper.Message));
        Assert.Equal("Entwurf, noch ohne Nummer", form.PreviewNote);
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => form.Paper.PageCount == 1);
        Assert.Null(form.Paper.Message);
        Assert.Null(form.Paper.More);

        // a quote has its number from the beginning and is a draft all the same
        form = await FormAsync(window, DocumentKinds.Quote, 193);
        form.Tabs.SelectedIndex = 3;
        await SettledAsync(window);
        Assert.Equal("Noch nicht festgeschrieben", form.PreviewNote);
        TestData.Keep(window, "order-preview");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_document_with_more_pages_than_are_drawn_says_so()
    {
        SampleAnswers.Paper = null; // small pictures will do
        SampleAnswers.PaperPages = _ => 101;
        var window = await OpenAsync();
        var form = await FormAsync(window, DocumentKinds.Invoice, SampleCompany.LatestInvoice);
        form.Tabs.SelectedIndex = 3;
        await SettledAsync(window);
        Assert.Equal((100, "Weitere Seiten stehen in der PDF-Datei."), (form.Paper.PageCount, form.Paper.More));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public void An_XRechnung_is_a_file_of_its_own() =>
        Assert.Equal(("XRechnung als eigene Datei", "ZUGFeRD eingebettet"), (DocumentParts.PlaceOf(EInvoiceFormat.XRechnung), DocumentParts.PlaceOf(EInvoiceFormat.Zugferd)));

    // ---------------------------------------------------------------------------------------------------------------- helpers

    private async Task<(MainWindow Window, DocumentForm Form)> NewInvoiceAsync()
    {
        var window = await OpenAsync();
        await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        DocumentPages.OpenNew((Control)window.CurrentPage!, DocumentKinds.Invoice);
        await SettledAsync(window);
        return (window, Assert.IsType<DocumentForm>(window.CurrentPage));
    }

    private static async Task<DocumentForm> FormAsync(MainWindow window, string type, int id)
    {
        window.OpenRecord(type, SampleCompany.IdOf(id));
        await SettledAsync(window);
        return Assert.IsType<DocumentForm>(window.CurrentPage);
    }

    private static async Task<DocumentLineForm> LineAsync(MainWindow window, DocumentDto document, Guid? line)
    {
        window.Show(DocumentKinds.Of(document.TypeId).MenuKey, new DocumentLineForm(document, line, DocumentLineKind.Item));
        await SettledAsync(window);
        return Assert.IsType<DocumentLineForm>(window.CurrentPage);
    }

    /// <summary>A quote that is still a draft, with these lines.</summary>
    private DocumentDto Draft(params DocumentLineInput[] lines) =>
        Documents.Add(DocumentKinds.Quote, DocumentService.InputOf(Documents.Find(SampleCompany.IdOf(193))) with { Id = null, Lines = lines });

    /// <summary>What a person does: into the field, all of it marked, and typed over.</summary>
    private static async Task TypeOverAsync(MainWindow window, RecordPicker picker, string text)
    {
        await TestData.SettleAsync(2);
        picker.Focus();
        await TestData.SettleAsync(2);
        Assert.True(picker.IsKeyboardFocusWithin);
        picker.GetVisualDescendants().OfType<TextBox>().Single().SelectAll();
        window.KeyTextInput(text);
        await TestData.SettleAsync(4);
        Assert.Equal(text, picker.Text);
    }
}
