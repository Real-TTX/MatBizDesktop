using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Items;
using MatBiz.Core.Business;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Pages;
using MatBiz.Platform;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>A scan where something else has the keyboard: a question, another window, a field somebody types in over a slow line, an open list.</summary>
public sealed class ScanDialogTests : RecordWorld
{
    private const string TurntableCode = "4006381333931";

    private static readonly Guid Order = SampleCompany.IdOf(SampleCompany.OpenOrder);
    private static readonly Guid Draft = SampleCompany.IdOf(SampleCompany.DraftInvoice);

    public ScanDialogTests()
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
    public async Task A_scan_answers_no_question()
    {
        Documents.Change(Draft, draft => draft with { Problems = [] });
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Invoice, Draft);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        await TestData.UntilAsync(() => form.ActionButton(InvoiceActions.Issue) is not null);
        var changes = Changes();
        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        var question = ConfirmDialog.Current!;
        Scanner.Scan(question, TurntableCode);
        Scanner.Scan(question, "A-00301");
        await TestData.SettleAsync();
        Assert.Same(question, ConfirmDialog.Current); // it still stands there
        Assert.Equal((DocumentPhase.Draft, changes), (Documents.Find(Draft).Phase, Changes()));

        // a person who presses Enter means the button
        question.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await TestData.UntilAsync(() => Documents.Find(Draft).Phase == DocumentPhase.Issued);
        await SettledAsync(window);
        WindowTests.Close(window);
    }

    /// <summary>The question opened in the middle of a scan: its rest is as little an answer as a whole one.</summary>
    [AvaloniaFact]
    public async Task The_rest_of_a_scan_answers_no_question_that_opened_meanwhile()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        Scanner.Begin(window, TurntableCode[..^2]);
        var asked = ConfirmDialog.AskAsync(window, "Frage", "Nur eine Frage.", "Ja");
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Scanner.End(ConfirmDialog.Current!, TurntableCode[^2..]);
        await TestData.SettleAsync();
        Assert.False(asked.IsCompleted);
        ConfirmDialog.Current!.Answer(false);
        await asked;
        WindowTests.Close(window);
    }

    /// <summary>A code too short to be told from typing, and one a radio link tore apart: no scan is seen in them, and their Enter still means no button.</summary>
    [AvaloniaTheory]
    [InlineData("1001", "")]
    [InlineData("4006381", "333931")]
    public async Task A_short_or_stuttering_scan_answers_nothing_either(string first, string rest)
    {
        var window = await OpenAsync();
        var asked = ConfirmDialog.AskAsync(window, "Frage", "Nur eine Frage.", "Ja");
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Send(ConfirmDialog.Current!);
        await TestData.SettleAsync();
        Assert.False(asked.IsCompleted);
        ConfirmDialog.Current!.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); // a person
        Assert.True(await asked);

        var reason = AskTextDialog.AskAsync(window, "Rechnung stornieren?", "Der Beleg bleibt erhalten.", "Grund *", "Stornieren", isRequired: true, isDestructive: true);
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        Send(AskTextDialog.Current!);
        await TestData.SettleAsync();
        Assert.False(reason.IsCompleted);
        AskTextDialog.Current!.TextField.Text = "";
        Scanner.Type(AskTextDialog.Current, "77");
        Assert.Equal("77", await reason);
        WindowTests.Close(window);

        void Send(TopLevel dialog)
        {
            if (rest.Length == 0)
            {
                Scanner.Scan(dialog, first);
            }
            else
            {
                Scanner.Stutter(dialog, first, rest);
            }
        }
    }

    [AvaloniaFact]
    public async Task A_scan_is_no_reason_and_typing_is()
    {
        var window = await OpenAsync();
        var asked = AskTextDialog.AskAsync(window, "Rechnung stornieren?", "Der Beleg bleibt erhalten.", "Grund *", "Stornieren", isRequired: true, isDestructive: true, typed: "Falsche Menge");
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        var dialog = AskTextDialog.Current!;
        Assert.True(dialog.TextField.IsFocused);
        Scanner.Scan(dialog, TurntableCode);
        Scanner.Scan(dialog, "ABCDEFG"); // also one that nobody knows and that could be a word
        await TestData.SettleAsync();
        Assert.Same(dialog, AskTextDialog.Current);
        Assert.Equal("Falsche Menge", dialog.TextField.Text);
        Scanner.Type(dialog, "77");
        Assert.Equal("Falsche Menge77", await asked);
        WindowTests.Close(window);
    }

    /// <summary>Every window of the program: also those that come with MatDesktop, which knows nothing of scanners.</summary>
    [AvaloniaFact]
    public async Task A_scan_does_nothing_in_any_other_window()
    {
        var (pressed, box) = (0, new TextBox());
        var button = new Button { Content = "OK", IsDefault = true };
        button.Click += (_, _) => pressed++;
        foreach (var window in new Window[] { new MatWindow(), new() })
        {
            window.Content = new StackPanel { Children = { box, button } };
            window.Show();
            box.Focus();
            Scanner.Scan(window, TurntableCode);
            await TestData.SettleAsync();
            Assert.True((pressed, box.Text ?? "") is (0, ""), $"{window.GetType().Name}: {pressed}, {box.Text}");
            Scanner.Type(window, "abc");
            await TestData.SettleAsync();
            Assert.Equal((1, "abc"), (pressed, box.Text));
            window.Content = null;
            window.Close();
            (pressed, box) = (0, new TextBox());
            button = new Button { Content = "OK", IsDefault = true };
            button.Click += (_, _) => pressed++;
        }
    }

    /// <summary>A remote connection that stalled brings a word and its Enter as fast as a scanner does.</summary>
    [AvaloniaFact]
    public async Task What_may_be_a_word_goes_into_its_field_and_a_code_does_not()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        var search = list.List.Toolbar.SearchBox;
        search.Focus();
        Scanner.Scan(window, "Mueller");
        await SettledAsync(window);
        Assert.Equal("Mueller", search.Text, ignoreCase: true);
        Assert.Same(list, window.CurrentPage);
        Assert.False(list.Page.Message.HasMessage);
        search.Text = "";
        Scanner.Scan(window, "A-00301"); // letters, and an item has it
        await SettledAsync(window);
        Assert.IsType<ItemForm>(window.CurrentPage);

        // no field: nobody typed, so it is a code nobody knows
        list = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        list.List.Table.FocusChosen(NavigationMethod.Unspecified);
        Assert.False(list.List.Toolbar.SearchBox.IsFocused);
        Scanner.Scan(window, "Mueller");
        await SettledAsync(window);
        Assert.Contains("Kein Artikel mit dem Code", list.Page.Message.Text, StringComparison.OrdinalIgnoreCase);
        WindowTests.Close(window);
    }

    /// <summary>On a Mac an open list is a window of its own; the headless system has none, so one is made here.</summary>
    [AvaloniaFact]
    public async Task A_letter_typed_in_an_open_list_reaches_the_list()
    {
        var window = new Window();
        var entry = new ListBoxItem { Content = "Netto", Focusable = true };
        var typed = "";
        entry.AddHandler(InputElement.TextInputEvent, (_, e) => typed += e.Text);
        window.Show();
        using var list = PopupWindow.Over(window, entry);
        Assert.True(entry.IsEffectivelyVisible && TopLevel.GetTopLevel(entry) is PopupRoot);
        entry.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = entry, Text = "b" });
        Assert.Equal("", typed); // held back: a scan may begin like this
        entry.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = entry, Key = Key.End, PhysicalKey = PhysicalKey.End });
        Assert.Equal("b", typed);
        window.Close();
        TestApp.AssertNoLateErrors();
        await TestData.SettleAsync();
    }

    [AvaloniaFact]
    public async Task What_is_typed_while_a_scan_is_saved_goes_onto_the_new_document()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        var (quantity, lines) = (QuantityOf(Turntable), Documents.Find(Order).Lines.Count);
        var held = Biz.HoldCall($"PUT sales/orders/{Order:D}");
        Scanner.Scan(window, TurntableCode);
        await TestData.UntilAsync(() => Biz.CallsOf($"PUT sales/orders/{Order:D}").Count == 1);
        Assert.False(form.PriceModeChoice.IsEnabled); // the price of the scan is one of this mode
        form.SubjectBox.Text = "Lieferung an die Hintertür";
        held.SetResult();
        await SettledAsync(window);
        Assert.Equal("Lieferung an die Hintertür", form.SubjectBox.Text);
        Assert.True(form.HasUnsavedInput && form.PriceModeChoice.IsEnabled);
        Assert.Equal(quantity + 1, form.Lines.Table.SelectedItem!.Line.Quantity);

        // the next scan saves it with the head, and nobody hears of a conflict
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.False(form.Conflict.IsVisible, form.Page.Message.Text);
        Assert.Equal((quantity + 2, lines, "Lieferung an die Hintertür"), (QuantityOf(Turntable), Documents.Find(Order).Lines.Count, Documents.Find(Order).Subject));
        Assert.False(form.HasUnsavedInput);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_queue_says_everything_that_went_wrong()
    {
        Biz.Records().Store(SampleCompany.Items().Single(item => item.Id == SampleStock.Belt) with { Status = ItemStatus.Inactive });
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        var held = Biz.HoldCall($"PUT sales/orders/{Order:D}");
        Scanner.Scan(window, TurntableCode);
        Scanner.Scan(window, "4012345678901");
        Scanner.Scan(window, "A-00301");
        held.SetResult();
        await SettledAsync(window);
        Assert.Equal("„Plattenspieler-Riemen Typ B“ ist nicht aktiv. Kein Artikel mit dem Code 4012345678901.", form.Page.Message.Text);
        WindowTests.Close(window);
    }

    /// <summary>No list offers it, so no scan brings it. In a stocktake it is counted when it stands on the list: it lies on the shelf.</summary>
    [AvaloniaFact]
    public async Task An_item_that_is_not_active_is_refused_with_the_same_sentence()
    {
        const string Sentence = "„Plattenspieler-Riemen Typ B“ ist nicht aktiv.";
        Biz.Records().Store(SampleCompany.Items().Single(item => item.Id == SampleStock.Belt) with { Status = ItemStatus.Inactive });
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        Scanner.Scan(window, "A-00301");
        await SettledAsync(window);
        Assert.Equal(Sentence, form.Page.Message.Text);
        WindowTests.Click(form.Lines.NewButton);
        await SettledAsync(window);
        var line = Assert.IsType<DocumentLineForm>(window.CurrentPage);
        Scanner.Scan(window, "A-00301");
        await SettledAsync(window);
        Assert.Equal((Sentence, null), (line.Page.Message.Text, line.ItemPicker!.ChosenId));

        var labels = new LabelPage(null);
        window.Show(ItemPages.Key, labels);
        await SettledAsync(window);
        Scanner.Scan(window, "A-00301");
        await SettledAsync(window);
        Assert.Equal(Sentence, labels.Page.Message.Text);
        Assert.Empty(labels.Orders);
        WindowTests.Close(window);
    }

    private int Changes() => Biz.Calls.Count(call => call.IdempotencyKey is not null);

    private decimal QuantityOf(Guid item) => Documents.Find(Order).Lines.Where(line => line.ItemId == item).Sum(line => line.Quantity);
}
