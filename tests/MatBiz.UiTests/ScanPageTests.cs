using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Items;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain.Documents;
using MatBiz.Pages;
using MatBiz.Platform;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>What a scan does on the pages: into the lines of a document, the count of a stocktake, the labels, and to the item from everywhere else.</summary>
public sealed class ScanPageTests : RecordWorld
{
    private const string TurntableCode = "4006381333931";
    private const string BeltCode = "A-00301";
    private const string Unknown = "4012345678901";

    private static readonly Guid Order = SampleCompany.IdOf(SampleCompany.OpenOrder);

    public ScanPageTests()
    {
        SamplePaper.Use();
        Documents.AddSample();
        Biz.Records().AddStock();
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    [AvaloniaFact]
    public async Task A_scan_adds_a_line_and_the_same_code_again_raises_its_quantity()
    {
        Documents.Change(Order, order => order with { Lines = [.. order.Lines.Where(line => line.ItemId != SampleStock.Belt)] });
        var window = await OpenAsync();
        var form = await OpenOrderAsync(window);
        Assert.True(form.IsReadyToScan);
        var before = Documents.Find(Order).Lines;
        Scanner.Scan(window, BeltCode);
        await SettledAsync(window);
        var lines = Documents.Find(Order).Lines;
        Assert.Equal(before.Count + 1, lines.Count);
        var line = lines[^1];
        Assert.Equal((SampleStock.Belt, 1m, "Plattenspieler-Riemen Typ B"), (line.ItemId!.Value, line.Quantity, line.Name));
        Assert.NotEqual(0, line.UnitPrice);
        Assert.Equal(DocumentLineKind.Item, line.Kind);
        TestData.Keep(window, "order-scanned");

        Scanner.Scan(window, BeltCode);
        Scanner.Scan(window, BeltCode); // faster than the server answers
        await SettledAsync(window);
        lines = Documents.Find(Order).Lines;
        Assert.Equal(before.Count + 1, lines.Count);
        Assert.Equal((line.Id, 3m), (lines[^1].Id, lines[^1].Quantity));
        Assert.Contains("3", form.Page.Message.Text, StringComparison.Ordinal);

        // a code nobody has changes nothing and asks the server nothing
        var changes = Changes();
        Scanner.Scan(window, Unknown);
        await SettledAsync(window);
        Assert.Equal($"Kein Artikel mit dem Code {Unknown}.", form.Page.Message.Text);
        Assert.Equal(changes, Changes());
        Assert.Equivalent(lines, Documents.Find(Order).Lines);
        Assert.False(form.HasUnsavedInput);
        WindowTests.Close(window);
    }

    /// <summary>The keyboard is in a field: a scan types nothing there, and typing goes on as if there were no scanner.</summary>
    [AvaloniaFact]
    public async Task A_scan_never_types_into_the_field_with_the_keyboard_and_typing_is_never_a_scan()
    {
        var window = await OpenAsync();
        var form = await OpenOrderAsync(window);
        form.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        form.SubjectBox.Focus();
        form.SubjectBox.Text = "Kabel";
        form.SubjectBox.CaretIndex = 5;
        var quantity = QuantityOf(SampleCompany.IdOf(SampleCompany.Turntable));
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.Equal("Kabel", form.SubjectBox.Text);
        Assert.True(quantity + 1 == QuantityOf(Turntable), string.Join("\n", Biz.Calls.Where(call => call.IdempotencyKey is not null).Select(call => $"{call.Name} {call.IdempotencyKey} {call.Body}")));
        Assert.Equal("Kabel", Documents.Find(Order).Subject); // what is typed in the head is saved with it, as before the page of a line

        form.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        form.SubjectBox.Focus();
        form.SubjectBox.CaretIndex = 5;
        Scanner.Type(window, " " + TurntableCode[..6], enter: false);
        Scanner.Type(window, TurntableCode[6..]);
        await SettledAsync(window);
        Assert.Equal("Kabel " + TurntableCode, form.SubjectBox.Text);
        Assert.Equal(quantity + 1, QuantityOf(Turntable)); // the Enter behind it saves the form, as ever
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_scan_of_one_page_never_lands_on_another()
    {
        var window = await OpenAsync();
        var form = await OpenOrderAsync(window);
        var changes = Changes();
        Scanner.Begin(window, TurntableCode[..8]);
        window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.DraftInvoice));
        await TestData.UntilAsync(() => window.CurrentPage is DocumentForm other && other != form);
        var opened = Assert.IsType<DocumentForm>(window.CurrentPage);
        opened.Tabs.SelectedIndex = 1;
        await TestData.SettleAsync();
        opened.SubjectBox.Focus();
        var subject = opened.SubjectBox.Text;
        Scanner.End(window, TurntableCode[8..]); // neither the digits nor the Enter come here
        await SettledAsync(window);
        Assert.Equal((subject, changes), (opened.SubjectBox.Text, Changes()));
        Scanner.Type(window, "x", enter: false); // who types after it types
        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        await SettledAsync(window);
        Assert.Contains("x", opened.SubjectBox.Text, StringComparison.Ordinal);
        opened.SubjectBox.Text = subject;

        // the same into a page where nothing can be scanned
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        Scanner.Begin(window, TurntableCode[..8]);
        window.ShowSearch();
        await TestData.UntilAsync(() => window.CurrentPage is SearchPage);
        var search = ((SearchPage)window.CurrentPage!).Field;
        search.Focus();
        Scanner.End(window, TurntableCode[8..]);
        await SettledAsync(window);
        Assert.True(string.IsNullOrEmpty(search.Text));
        Assert.Equal(changes, Changes());

        // one that is on its way stays with its document, also when another page is open by then
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var quantity = QuantityOf(Turntable);
        var invoice = Documents.Find(SampleCompany.IdOf(SampleCompany.DraftInvoice)).Revision;
        var held = Biz.HoldCall($"PUT sales/orders/{Order:D}");
        Scanner.Scan(window, TurntableCode);
        await TestData.UntilAsync(() => Changes() > changes);
        window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.DraftInvoice));
        held.SetResult();
        await SettledAsync(window);
        Assert.Equal(quantity + 1, QuantityOf(Turntable));
        Assert.Equal(invoice, Documents.Find(SampleCompany.IdOf(SampleCompany.DraftInvoice)).Revision);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_lost_answer_adds_one_and_not_two()
    {
        var window = await OpenAsync();
        await OpenOrderAsync(window);
        var quantity = QuantityOf(Turntable);
        Biz.LostAnswers = 1;
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.Equal(quantity + 1, QuantityOf(Turntable));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_final_document_takes_no_scan()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice));
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.False(form.IsReadyToScan);
        var changes = Changes();
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.Equal(changes, Changes());
        Assert.Same(form, window.CurrentPage);
        Assert.True(form.Page.Message.HasMessage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task In_a_stocktake_a_scan_counts_one_more()
    {
        var window = await OpenAsync();
        window.OpenRecord(StocktakeService.Type, SampleStock.OpenStocktake);
        await SettledAsync(window);
        var form = Assert.IsType<StocktakeForm>(window.CurrentPage);
        Scanner.Scan(window, BeltCode);
        Scanner.Scan(window, BeltCode);
        Scanner.Scan(window, TurntableCode); // three are counted already
        await SettledAsync(window);
        Assert.Equal((2m, 4m), (Counted(SampleStock.Belt), Counted(Turntable)));
        Scanner.Scan(window, Unknown);
        await SettledAsync(window);
        Assert.Contains(Unknown, form.Page.Message.Text, StringComparison.Ordinal);
        TestData.Keep(window, "stocktake-scanned");
        WindowTests.Close(window);

        static decimal? Counted(Guid item) => StocktakeService.Find(SampleStock.OpenStocktake)!.Items.Single(line => line.ItemId == item).Counted;
    }

    [AvaloniaFact]
    public async Task Everywhere_else_a_scan_opens_the_item_and_another_form_stays_as_it_is()
    {
        var window = await OpenAsync();
        window.ShowToday();
        await SettledAsync(window);
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.Equal("Plattenspieler PS-200", Assert.IsType<ItemForm>(window.CurrentPage).Page.Title);

        await ShowAsync<ContactsPage>(window, ContactPages.Key);
        Scanner.Scan(window, BeltCode);
        await SettledAsync(window);
        Assert.IsType<ItemForm>(window.CurrentPage);

        var items = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        Scanner.Scan(window, Unknown);
        await SettledAsync(window);
        Assert.Same(items, window.CurrentPage);

        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var contact = Assert.IsType<ContactForm>(window.CurrentPage);
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.Same(contact, window.CurrentPage);
        Assert.False(contact.HasUnsavedInput);
        Assert.Equal("Hier gibt es nichts zu scannen.", contact.Page.Message.Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task On_the_page_of_a_new_line_the_scanned_item_is_the_picked_one()
    {
        var window = await OpenAsync();
        var form = await OpenOrderAsync(window);
        WindowTests.Click(form.Lines.NewButton);
        await SettledAsync(window);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);
        line.ItemPicker!.Focus();
        Assert.True(line.ItemPicker.IsKeyboardFocusWithin);
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.Equal((Turntable, "Plattenspieler PS-200"), (line.ItemPicker.ChosenId!.Value, line.NameBox.Text));
        var changes = Changes();
        Scanner.Scan(window, BeltCode); // the first one is not saved yet
        await SettledAsync(window);
        Assert.Equal(Turntable, line.ItemPicker.ChosenId);
        Assert.Equal("Speichere zuerst diese Position.", line.Page.Message.Text);
        Assert.Equal(changes, Changes());
        WindowTests.Close(window);
    }

    /// <summary>
    /// A serial number instead of the item, while a field has the keyboard: the page says that nobody has this code, and the field stays as it is. Only over a remote desktop it may be a word that arrived
    /// at once, so the field gets it too.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_code_with_letters_nobody_has_is_told_where_goods_are_scanned(bool isRemote)
    {
        const string Serial = "SN-A1234567";
        const string Sentence = "Kein Artikel mit dem Code SN-A1234567.";
        RemoteSession.ForTests = isRemote;
        var window = await OpenAsync();
        var form = await OpenOrderAsync(window);
        form.ClosingBox.Text = "";
        form.ClosingBox.Focus();
        Assert.True(form.ClosingBox.IsFocused);
        var changes = Changes();
        Scanner.Scan(window, Serial);
        await SettledAsync(window);
        Assert.Equal((Sentence, isRemote ? Serial : "", changes), (form.Page.Message.Text, form.ClosingBox.Text ?? "", Changes()));
        form.ClosingBox.Text = "";
        form.ClosingBox.Focus();
        Scanner.Scan(window, BeltCode); // an item has this one
        await SettledAsync(window);
        Assert.Equal("", form.ClosingBox.Text ?? "");
        Assert.Contains("Riemen", form.Lines.Table.SelectedItem!.Line.Name, StringComparison.Ordinal);

        WindowTests.Click(form.Lines.NewButton);
        await SettledAsync(window);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);
        Assert.True(line.ItemPicker!.IsKeyboardFocusWithin); // since the page opened
        Assert.IsType<TextBox>(TopLevel.GetTopLevel(line)!.FocusManager!.GetFocusedElement(), exactMatch: false);
        Scanner.Scan(window, Serial);
        await SettledAsync(window);
        Assert.Equal((Sentence, isRemote ? Serial : ""), (line.Page.Message.Text, line.ItemPicker.Text ?? ""));
        line.ItemPicker.Text = "";
        Scanner.Scan(window, BeltCode);
        await SettledAsync(window);
        Assert.Equal(SampleStock.Belt, line.ItemPicker.ChosenId);
        WindowTests.Close(window);
    }

    /// <summary>The head is saved before the line is made: also meanwhile nobody chooses another price mode, since the price of the new line is one of this one.</summary>
    [AvaloniaFact]
    public async Task The_price_mode_waits_from_the_first_moment_of_a_scan_to_its_end()
    {
        var window = await OpenAsync();
        var form = await OpenOrderAsync(window);
        form.SubjectBox.Text = "Kabel";
        Assert.True(form.PriceModeChoice.IsEnabled);
        var (head, line) = (Biz.HoldCall($"PUT sales/orders/{Order:D}"), Biz.HoldCall($"PUT sales/orders/{Order:D}"));
        var (changes, quantity) = (Changes(), QuantityOf(Turntable));
        Scanner.Scan(window, TurntableCode);
        await TestData.UntilAsync(() => Changes() == changes + 1);
        Assert.False(form.PriceModeChoice.IsEnabled);
        head.SetResult();
        await TestData.UntilAsync(() => Changes() == changes + 2);
        Assert.False(form.PriceModeChoice.IsEnabled);
        line.SetResult();
        await SettledAsync(window);
        Assert.True(form.PriceModeChoice.IsEnabled);
        Assert.Equal(quantity + 1, QuantityOf(Turntable));

        // also when the head is not saved
        form.SubjectBox.Text = "Kabel und Stecker";
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (System.Net.HttpStatusCode.Forbidden, $"PUT sales/orders/{Order:D}", "trouble");
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Biz.Trouble = null;
        Assert.True(form.PriceModeChoice.IsEnabled);
        Assert.Equal(quantity + 1, QuantityOf(Turntable));
        WindowTests.Close(window);
    }

    /// <summary>The lines come up when the code is scanned, not when the server has it: whoever went on in the head by then stays there.</summary>
    [AvaloniaFact]
    public async Task A_scan_that_is_saved_takes_nobody_away_from_the_head()
    {
        var window = await OpenAsync();
        var form = await OpenOrderAsync(window);
        form.Tabs.SelectedIndex = 1;
        var (changes, quantity, held) = (Changes(), QuantityOf(Turntable), Biz.HoldCall($"PUT sales/orders/{Order:D}"));
        Scanner.Scan(window, TurntableCode);
        await TestData.UntilAsync(() => Changes() == changes + 1);
        Assert.Equal(0, form.Tabs.SelectedIndex);
        form.Tabs.SelectedIndex = 1;
        held.SetResult();
        await SettledAsync(window);
        Assert.Equal((1, quantity + 1), (form.Tabs.SelectedIndex, QuantityOf(Turntable)));
        WindowTests.Close(window);
    }

    /// <summary>A key somebody holds down comes as fast as a scanner, and is none.</summary>
    [AvaloniaFact]
    public async Task A_key_that_is_held_down_is_typed()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        var search = list.List.Toolbar.SearchBox;
        search.Focus();
        var now = TimeSpan.FromHours(5);
        Platform.KeyClock.ForTests = () => now += TimeSpan.FromMilliseconds(5);
        for (var time = 0; time < 10; time++)
        {
            Avalonia.Headless.HeadlessWindowExtensions.KeyPress(window, Key.D7, RawInputModifiers.None, PhysicalKey.Digit7, "7");
            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "7");
        }

        await SettledAsync(window);
        Assert.Equal("7777777777", search.Text);
        Assert.Same(list, window.CurrentPage);
        WindowTests.Close(window);
    }

    private static async Task<DocumentForm> OpenOrderAsync(MainWindow window)
    {
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        return Assert.IsType<DocumentForm>(window.CurrentPage);
    }

    private int Changes() => Biz.Calls.Count(call => call.IdempotencyKey is not null);

    private decimal QuantityOf(Guid item) => Documents.Find(Order).Lines.Where(line => line.ItemId == item).Sum(line => line.Quantity);
}
