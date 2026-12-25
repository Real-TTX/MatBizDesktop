using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Sales;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Dialogs;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Pages;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>The lists, the form and the lines of quotes, orders and invoices as a person uses them, against a server in memory.</summary>
public sealed class DocumentPageTests : RecordWorld
{
    public DocumentPageTests()
    {
        SamplePaper.Use();
        Documents.AddSample();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------------------- the list

    [AvaloniaFact]
    public async Task The_detail_pane_follows_the_selection_and_hides_on_a_narrow_window()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (1320, 860);
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        Assert.True(list.Split is { IsDetailAvailable: true, IsDetailOpen: true });
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.LatestInvoice));
        await SettledAsync(window);
        Assert.Equal(("Rechnung", "RE-2026-0431"), (list.Detail.Pane.Kind, list.Detail.Pane.Title));
        Assert.Equal(1, list.Detail.Page?.Pages);
        Assert.Equal(["Angebot AN-2026-0181", "Auftrag AU-2026-0290", "Rechnung RE-2026-0431"], list.Detail.Steps.Select(step => $"{step.Name} {step.Title}"));
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(427));
        await SettledAsync(window);
        Assert.Equal("RE-2026-0427", list.Detail.Pane.Title);

        // closed it stays closed until somebody wants it back
        WindowTests.Click(list.Detail.Pane.CloseButton);
        await SettledAsync(window);
        Assert.False(list.Split.IsDetailOpen);
        Assert.True(list.DetailButton.IsVisible);
        WindowTests.Click(list.DetailButton);
        await SettledAsync(window);
        Assert.True(list.Split.IsDetailOpen && !list.DetailButton.IsVisible);

        // a narrow window has the list alone, and nothing is asked for that nobody sees
        window.Width = 1100;
        await SettledAsync(window);
        Assert.False(list.Split.IsDetailAvailable);
        Assert.False(list.DetailButton.IsVisible);
        var calls = Biz.Calls.Count;
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(428));
        await SettledAsync(window);
        Assert.Equal(calls, Biz.Calls.Count);
        TestData.Keep(window, "invoices-narrow");
        window.Width = 1320;
        await SettledAsync(window);
        Assert.Equal("RE-2026-0428", list.Detail.Pane.Title);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_state_is_looked_for_in_all_periods_and_the_line_below_the_title_says_what_is_open()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        Assert.Equal((int)DocumentPeriod.Last30Days, list.PeriodChoice.SelectedIndex);
        Assert.EndsWith("3 davon überfällig.", list.Page.Subtitle, StringComparison.Ordinal);
        list.StateChoice.SelectedIndex = 2;
        await SettledAsync(window);
        Assert.Equal((int)DocumentPeriod.All, list.PeriodChoice.SelectedIndex);
        Assert.Equal(["RE-2026-0412", "RE-2026-0405", "RE-2026-0398"], list.List.Matching.Select(row => row.Number));

        // a draft cannot be sent yet, an issued one is sent in the browser
        list.StateChoice.SelectedIndex = 0;
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.DraftInvoice));
        await SettledAsync(window);
        Assert.False(list.SendButton.IsEnabled);
        list.List.Table.SelectedItem = DocumentService.RowOf(SampleCompany.IdOf(SampleCompany.LatestInvoice));
        await SettledAsync(window);
        WindowTests.Click(list.SendButton);
        Assert.Contains("doc%2FSend", Uri.EscapeDataString(Uri.UnescapeDataString(Assert.Single(Data.Opened))), StringComparison.Ordinal);

        // the PDF goes to the program of the system
        WindowTests.Click(list.PdfButton);
        await TestData.UntilAsync(() => Data.Opened.Count == 2);
        Assert.EndsWith("RE-2026-0431.pdf", Data.Opened[1], StringComparison.Ordinal);
        Assert.True(File.Exists(Data.Opened[1]));
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the form

    [AvaloniaFact]
    public async Task An_order_with_four_lines_is_typed_without_the_mouse()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.OrdersKey);
        list.NewButton.Focus();
        await PressAsync(window, PhysicalKey.Enter);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.True(form.ContactPicker.IsKeyboardFocusWithin);
        await TypeAsync(window, "Hafen");
        await PressAsync(window, PhysicalKey.ArrowDown);
        await PressAsync(window, PhysicalKey.Enter);
        Assert.Equal(Hotel, form.ContactPicker.ChosenId);
        Assert.Equal("Kaistraße 3", form.BillingAddress.Read()?.Street);
        await PressAsync(window, PhysicalKey.Tab);
        Assert.True(form.SubjectBox.IsKeyboardFocusWithin);
        await TypeAsync(window, "Zimmer 12");

        // the head is saved on the way to the first line
        await PressAsync(window, PhysicalKey.S, Ui.CommandKey.Modifier);
        var order = Documents.All.Single(document => document.Subject == "Zimmer 12");
        Assert.Same(form, window.CurrentPage);
        await PressAsync(window, PhysicalKey.Enter, Ui.CommandKey.Modifier);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);

        Assert.True(line.ItemPicker!.IsKeyboardFocusWithin);
        await TypeAsync(window, "PS-200");
        await PressAsync(window, PhysicalKey.ArrowDown);
        await PressAsync(window, PhysicalKey.Enter);
        Assert.Equal(("Plattenspieler PS-200", "749,00"), (line.NameBox.Text, line.PriceBox.Text));
        await PressAsync(window, PhysicalKey.Tab);
        await PressAsync(window, PhysicalKey.Tab);
        Assert.True(line.QuantityBox.IsKeyboardFocusWithin);
        await TypeAsync(window, "2");
        await PressAsync(window, PhysicalKey.Enter, Ui.CommandKey.Modifier);

        foreach (var (words, quantity, price) in new[] { ("Lieferung frei Haus", "1", "45"), ("Aufbau", "3", "85,50") })
        {
            Assert.Same(line, window.CurrentPage);
            Assert.Equal(("Neue Position", ""), (line.Page.Title, line.NameBox.Text ?? ""));
            Assert.True(line.ItemPicker!.IsKeyboardFocusWithin, $"The keyboard is at {window.FocusManager?.GetFocusedElement()}");
            await TypeAsync(window, words);
            await PressAsync(window, PhysicalKey.Tab);
            Assert.Equal(words, line.NameBox.Text);
            await PressAsync(window, PhysicalKey.Tab);
            await TypeAsync(window, quantity);
            await PressAsync(window, PhysicalKey.Tab);
            await PressAsync(window, PhysicalKey.Tab);
            Assert.True(line.PriceBox.IsKeyboardFocusWithin);
            await TypeAsync(window, price);
            await PressAsync(window, PhysicalKey.Enter, Ui.CommandKey.Modifier);
        }

        await TypeAsync(window, "Typ B");
        await PressAsync(window, PhysicalKey.ArrowDown);
        await PressAsync(window, PhysicalKey.Enter);
        await PressAsync(window, PhysicalKey.S, Ui.CommandKey.Modifier); // the last one: saved, and back in the order
        Assert.Same(form, window.CurrentPage);
        Assert.Equal(["Plattenspieler PS-200", "Lieferung frei Haus", "Aufbau", "Plattenspieler-Riemen Typ B"], Documents.Find(order.Id).Lines.Select(known => known.Name));

        // the last line goes up by one, and the order is saved as it stands there
        Assert.IsType<ListBoxItem>(window.FocusManager?.GetFocusedElement());
        await PressAsync(window, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Assert.True(form.HasUnsavedInput);
        await PressAsync(window, PhysicalKey.S, Ui.CommandKey.Modifier);
        var saved = Documents.Find(order.Id);
        Assert.Equal(["Plattenspieler PS-200", "Lieferung frei Haus", "Plattenspieler-Riemen Typ B", "Aufbau"], saved.Lines.Select(known => known.Name));
        Assert.Equal((2 * 749) + 45 + 14.90m + (3 * 85.50m), saved.Totals.Net);
        Assert.Contains(form.Totals.Lines, sum => sum.Value == Formats.Money(saved.Totals.Payable, "EUR"));
        Assert.False(form.HasUnsavedInput);
        TestData.Keep(window, "order-typed");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_invoice_is_written_in_its_form_previewed_and_issued()
    {
        var window = await OpenAsync();
        await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        DocumentPages.OpenNew((Control)window.CurrentPage!, DocumentKinds.Invoice);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        form.ContactPicker.Pick(new PickEntry(Hotel, "Hotel Hafenblick KG", ""));
        await SettledAsync(window);
        form.SubjectBox.Text = "Kabel für den Saal";
        WindowTests.Click(form.SaveButton);
        await SettledAsync(window);
        var id = Assert.IsType<DocumentDto>(form.Document).Id;
        Assert.Null(form.Document!.Number);

        // without a line the server would refuse it: that is said before anybody is asked
        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await SettledAsync(window);
        Assert.Null(ConfirmDialog.Current);
        Assert.Equal(DocumentPhase.Draft, Documents.Find(id).Phase);

        WindowTests.Click(form.Lines.NewButton);
        await SettledAsync(window);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);
        line.ItemPicker!.Pick(new PickEntry(SampleCompany.IdOf(214), "Lautsprecherkabel", ""));
        await SettledAsync(window);
        line.QuantityBox.Text = "3";
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.Same(form, window.CurrentPage);

        form.Tabs.SelectedIndex = 3;
        await SettledAsync(window);
        await TestData.UntilAsync(() => form.Paper.PageCount == 1);
        TestData.Keep(window, "invoice-preview");

        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Contains("Danach lässt sich der Beleg nicht mehr ändern.", ConfirmDialog.Current!.Message, StringComparison.Ordinal);
        await AnswerAsync(true);
        await SettledAsync(window);
        var issued = Documents.Find(id);
        Assert.Equal((DocumentPhase.Issued, 289.50m), (issued.Phase, issued.Totals.Net));
        Assert.Contains(issued.Number!, form.Page.Title, StringComparison.Ordinal);

        // final: nothing can be typed or saved any more, and it goes on paper
        Assert.True(form.SubjectBox.IsReadOnly && !form.SaveButton.IsVisible && !form.Lines.NewButton.IsVisible);
        WindowTests.Click(form.PrintButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Contains("Brother HL-L2350DW", ConfirmDialog.Current!.Message, StringComparison.Ordinal);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => Data.Printer.Jobs.Count == 1);
        Assert.Contains(issued.Number!, Data.Printer.Jobs[0].Title, StringComparison.Ordinal);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Cancelling_asks_for_a_reason_and_the_list_shows_the_counter_document()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        var id = SampleCompany.IdOf(SampleCompany.LatestInvoice);
        window.OpenRecord(DocumentKinds.Invoice, id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        WindowTests.Click(form.ActionButton(InvoiceActions.Cancel)!);
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        var dialog = AskTextDialog.Current!;
        Assert.False(dialog.ConfirmButton.IsEnabled); // the reason is not optional
        dialog.Answer(null);
        await SettledAsync(window);
        Assert.Equal(DocumentPhase.Issued, Documents.Find(id).Phase);

        // the answer is lost twice: pressed again as long as the button is there, it is never a second cancellation
        Biz.LostAnswers = 2;
        for (var round = 0; round < 2 && form.ActionButton(InvoiceActions.Cancel) is { } button; round++)
        {
            WindowTests.Click(button);
            await TestData.UntilAsync(() => AskTextDialog.Current is not null);
            AskTextDialog.Current!.Answer("Falscher Kunde");
            await SettledAsync(window);
            await TestData.SettleAsync();
        }

        Assert.Null(form.ActionButton(InvoiceActions.Cancel));
        Assert.Equal(InvoiceStates.Cancelled, Documents.Find(id).State);
        var counter = Assert.Single(Documents.All, document => document.CounterOfId == id);
        Assert.Equal(-Documents.Find(id).Totals.Payable, counter.Totals.Payable);
        Assert.Contains(form.Side.Steps, step => step.Title == counter.Number);

        await SyncService.SyncNowAsync();
        window.GoBack();
        await SettledAsync(window);
        Assert.Same(list, window.CurrentPage);
        Assert.Contains(list.List.Matching, row => row.Number == counter.Number);
        Assert.Equal(InvoiceStates.Cancelled, list.List.Matching.Single(row => row.Id == id).State);
        TestData.Keep(window, "invoices-cancelled");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_order_becomes_an_invoice_in_parts_and_the_chain_shows_both()
    {
        var window = await OpenAsync();
        await ShowAsync<DocumentListPage>(window, DocumentKinds.OrdersKey);
        var id = SampleCompany.IdOf(SampleCompany.ConfirmedOrder);
        window.OpenRecord(DocumentKinds.Order, id);
        await SettledAsync(window);
        var order = Assert.IsType<DocumentForm>(window.CurrentPage);

        var parts = await PartsAsync();
        Assert.Equal(["10", "6"], parts.Quantities.Select(box => box.Text));
        parts.Quantities[0].Text = "11";
        WindowTests.Click(parts.SaveButton);
        await SettledAsync(window);
        Assert.Same(parts, window.CurrentPage); // more than is open
        (parts.Quantities[0].Text, parts.Quantities[1].Text) = ("4", "0");
        WindowTests.Click(parts.SaveButton);
        await SettledAsync(window);
        var first = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.Equal((DocumentKinds.Invoice, 4m), (first.Document!.TypeId, Assert.Single(first.Document.Lines).Quantity));

        window.OpenRecord(DocumentKinds.Order, id);
        await SettledAsync(window);
        order = Assert.IsType<DocumentForm>(window.CurrentPage);
        parts = await PartsAsync();
        Assert.Equal(["6", "6"], parts.Quantities.Select(box => box.Text));
        WindowTests.Click(parts.SaveButton);
        await SettledAsync(window);

        window.OpenRecord(DocumentKinds.Order, id);
        await SettledAsync(window);
        order = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.Equal(2, order.Side.Steps.Count(step => step.Type == DocumentKinds.Invoice));
        Assert.Equal([10m, 6m], Documents.All.Where(document => document.TypeId == DocumentKinds.Invoice).SelectMany(document => document.Lines).Where(line => line.SourceLineId is not null)
            .GroupBy(line => line.SourceLineId).Select(line => line.Sum(part => part.Quantity)).OrderDescending());
        TestData.Keep(window, "order-chain");
        WindowTests.Close(window);

        async Task<DocumentPartsForm> PartsAsync()
        {
            WindowTests.Click(order.ActionButton(DocumentKinds.Invoice)!);
            await SettledAsync(window);
            return Assert.IsType<DocumentPartsForm>(window.CurrentPage);
        }
    }

    [AvaloniaFact]
    public async Task The_price_follows_the_quantity_until_somebody_types_one()
    {
        var window = await OpenAsync();
        await ShowAsync<DocumentListPage>(window, DocumentKinds.QuotesKey);
        var quote = Documents.Find(SampleCompany.IdOf(193));
        window.Show(DocumentKinds.QuotesKey, new DocumentLineForm(quote, null, DocumentLineKind.Item));
        await SettledAsync(window);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);
        line.ItemPicker!.Pick(new PickEntry(Turntable, "Plattenspieler PS-200", ""));
        await SettledAsync(window);
        Assert.Equal("749,00", line.PriceBox.Text);
        line.QuantityBox.Text = "5";
        await TestData.SettleAsync(2); // a box tells of its text a moment later
        Assert.Equal("719,00", line.PriceBox.Text);
        Assert.Equal(Formats.Money(5 * 719, "EUR"), line.AmountText);
        line.PriceBox.Text = "700";
        await TestData.SettleAsync(2);
        line.QuantityBox.Text = "10";
        await TestData.SettleAsync(2);
        Assert.Equal("700", line.PriceBox.Text);
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => Documents.Find(quote.Id).Lines.Count == 2);
        Assert.Equal((10m, 700m, "Stück"), (Documents.Find(quote.Id).Lines[1].Quantity, Documents.Find(quote.Id).Lines[1].UnitPrice, Documents.Find(quote.Id).Lines[1].Unit));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_line_meets_the_change_of_somebody_else()
    {
        var window = await OpenAsync();
        await ShowAsync<DocumentListPage>(window, DocumentKinds.InvoicesKey);
        var id = SampleCompany.IdOf(SampleCompany.DraftInvoice);
        window.OpenRecord(DocumentKinds.Invoice, id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        var line = new DocumentLineForm(form.Document!, form.Document!.Lines[0].Id, DocumentLineKind.Item);
        window.Show(DocumentKinds.InvoicesKey, line);
        await SettledAsync(window);
        Documents.Change(id, document => document with { Subject = "Von Ben" });
        line.QuantityBox.Text = "7";
        WindowTests.Click(line.SaveButton);
        await SettledAsync(window);
        Assert.Same(line, window.CurrentPage);
        Assert.True(line.Conflict.IsVisible);
        Assert.Equal(("Von Ben", 2m), (Documents.Find(id).Subject, Documents.Find(id).Lines[0].Quantity));
        TestData.Keep(window, "line-conflict");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_contact_shows_its_documents_and_a_new_one_starts_with_it()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        Assert.Contains("Belege", VisibleTabs(form.Tabs));
        Assert.Contains(form.Documents.List.Items.OfType<InvoiceListItem>().ToList(), row => row.Number == "RE-2026-0431");
        Assert.All(form.Documents.List.Items.OfType<InvoiceListItem>().ToList(), row => Assert.Equal(Hotel, DocumentService.Find(row.Id, row.TypeId)?.ContactId ?? Hotel));
        WindowTests.Click(form.DocumentButtons[1]);
        await SettledAsync(window);
        var invoice = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.Equal(Hotel, invoice.ContactPicker.ChosenId);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- helpers

    private static async Task PressAsync(MainWindow window, PhysicalKey key, RawInputModifiers modifiers)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        await SettledAsync(window);
    }

    private static Task PressAsync(MainWindow window, PhysicalKey key, KeyModifiers modifiers = KeyModifiers.None) =>
        PressAsync(window, key, modifiers switch { KeyModifiers.Meta => RawInputModifiers.Meta, KeyModifiers.Control => RawInputModifiers.Control, _ => RawInputModifiers.None });

    private static async Task TypeAsync(MainWindow window, string text)
    {
        window.KeyTextInput(text);
        await SettledAsync(window);
    }
}
