using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>
/// Several windows (X-07): a record or a list beside the main window, one window for each, their places, who may change a record that two windows show, and that nothing somebody typed in one of them
/// is lost when the company changes or MatBiz ends.
/// </summary>
public sealed class SideWindowTests : RecordWorld
{
    private const string TurntableCode = "4006381333931";

    private static readonly Guid Quote = SampleCompany.IdOf(193);
    private static readonly Guid Order = SampleCompany.IdOf(SampleCompany.OpenOrder);
    private static readonly RawInputModifiers Command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    public SideWindowTests()
    {
        SamplePaper.Use();
        Documents.AddSample();
        EndingHint.WaitsForTests = true;
    }

    private FakeDocuments Documents => Biz.Records().Documents;

    public override void Dispose()
    {
        EndingHint.Cancel();
        EndingHint.WaitsForTests = false;
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------------------- opening

    [AvaloniaFact]
    public async Task A_document_opens_in_a_second_window_and_a_second_call_opens_no_third()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<DocumentListPage>(window, DocumentKinds.OrdersKey);
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        Assert.Equal(Order, Assert.IsType<DocumentForm>(side.CurrentPage).Document?.Id);
        Assert.Same(list, window.CurrentPage); // the main window stays where it was
        Assert.Contains("AU-2026-", side.Title, StringComparison.Ordinal);
        Assert.Equal("Schließen", Assert.IsType<Controls.IconLabel>(((FormPage)side.CurrentPage!).BackButton.Content).Text);

        window.Sides.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        Assert.Same(side, Assert.Single(window.Sides.Open));

        // the page of a line belongs to the document: it is the same window still
        WindowTests.Click(((DocumentForm)side.CurrentPage!).Lines.NewButton);
        await SettledAsync(side);
        Assert.IsType<DocumentLineForm>(side.CurrentPage);
        window.Sides.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        Assert.Same(side, Assert.Single(window.Sides.Open));
        side.GoBack();
        await SettledAsync(side);

        // the last "Zurück" closes it
        WindowTests.Click(((FormPage)side.CurrentPage!).BackButton);
        Assert.Empty(window.Sides.Open);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Contacts_items_and_lists_have_windows_and_what_only_the_browser_has_stays_there()
    {
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        var window = await OpenAsync();
        Assert.IsType<ContactForm>((await OpenAsync(window, ContactService.Type, Hotel)).CurrentPage);
        Assert.IsType<ItemForm>((await OpenAsync(window, ItemService.Type, Turntable)).CurrentPage);
        window.Sides.OpenList(ItemPages.Key);
        window.Sides.OpenList(ItemPages.Key);
        await SettledAsync(window);
        Assert.Equal(3, window.Sides.Open.Count);
        var items = window.Sides.Open[2];
        Assert.IsType<ItemsPage>(items.CurrentPage);
        Assert.Equal(3, window.Sides.Open.Select(side => side.Kind).Distinct().Count());

        // a record opened out of that list opens in its window, "Zurück" leads to the list
        items.OpenRecord(ItemService.Type, SampleCompany.IdOf(214));
        await SettledAsync(items);
        Assert.Equal("Zurück", Assert.IsType<Controls.IconLabel>(((FormPage)items.CurrentPage!).BackButton.Content).Text);
        items.GoBack();
        Assert.IsType<ItemsPage>(items.CurrentPage);

        window.Sides.OpenRecord("todos.todo", Hotel);
        await SettledAsync(window);
        Assert.Equal((3, 1), (window.Sides.Open.Count, opened.Count));

        // what belongs to the whole program opens in the main window
        items.ShowOutbox();
        await SettledAsync(window);
        Assert.IsType<OutboxPage>(window.CurrentPage);
        Assert.IsType<ItemsPage>(items.CurrentPage);
        WindowTests.Close(window);
        Assert.Empty(window.Sides.Open); // they end with it
    }

    [AvaloniaFact]
    public async Task The_key_the_click_and_the_menu_open_a_window()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        list.List.Table.SelectedItem = ContactService.Find(Hotel);
        list.List.Table.FocusChosen();
        await TestData.SettleAsync(2);
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await SettledAsync(window);
        var opened = Assert.IsType<ContactForm>(Assert.Single(window.Sides.Open).CurrentPage);
        Assert.True(TopLevel.GetTopLevel(opened)!.FocusManager!.GetFocusedElement() is Visual focused && opened.IsVisualAncestorOf(focused)); // the keyboard is in it

        // with the keyboard outside the rows it is the list
        window.Activate();
        list.List.Toolbar.SearchBox.Focus();
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await SettledAsync(window);
        Assert.Equal([null, ContactPages.Key], window.Sides.Open.Select(side => side.RootKey));
        window.Sides.CloseAll();

        // a click with Ctrl opens the row in a window and not in here
        var row = list.List.Table.List.ContainerFromIndex(1)!;
        var at = row.TranslatePoint(new Point(40, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left, Command);
        window.MouseUp(at, MouseButton.Left, Command);
        await SettledAsync(window);
        Assert.IsType<ContactForm>(Assert.Single(window.Sides.Open).CurrentPage);
        Assert.Same(list, window.CurrentPage);
        window.Sides.CloseAll();

        // the right button has a menu with it
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        await TestData.SettleAsync(3);
        Assert.True(NewWindow.Last!.IsOpen);
        var item = Assert.IsType<MenuItem>(Assert.Single(NewWindow.Last.Items));
        Assert.Equal("In neuem Fenster öffnen", item.Header);
        TestData.Keep(window, "window-context-menu");
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        NewWindow.Last.Close();
        await SettledAsync(window);
        Assert.Single(window.Sides.Open);
        window.Sides.CloseAll();

        // an entry of the menu
        var entry = window.Menu.Find(ItemPages.Key)!;
        at = entry.TranslatePoint(new Point(20, entry.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left, Command);
        window.MouseUp(at, MouseButton.Left, Command);
        await SettledAsync(window);
        var side = Assert.Single(window.Sides.Open);
        Assert.IsType<ItemsPage>(side.CurrentPage);
        Assert.Same(list, window.CurrentPage);

        InFront(side);
        side.KeyPressQwerty(PhysicalKey.W, Command);
        window.KeyReleaseQwerty(PhysicalKey.W, Command);
        await TestData.SettleAsync(2);
        Assert.Empty(window.Sides.Open);
        WindowTests.Close(window);
    }

    [Theory]
    [InlineData(false, KeyModifiers.Control)]
    [InlineData(true, KeyModifiers.Meta)]
    public void The_keys_for_windows_are_the_ones_of_the_system(bool isMac, KeyModifiers modifier)
    {
        Assert.Equal(ShellCommand.NewWindow, Shortcuts.Of(Key.O, PhysicalKey.O, modifier | KeyModifiers.Shift, isMac));
        Assert.Equal(ShellCommand.CloseWindow, Shortcuts.Of(Key.W, PhysicalKey.W, modifier, isMac));
        var other = isMac ? KeyModifiers.Control : KeyModifiers.Meta;
        Assert.Equal(ShellCommand.None, Shortcuts.Of(Key.O, PhysicalKey.O, other | KeyModifiers.Shift, isMac));
        Assert.Equal(ShellCommand.None, Shortcuts.Of(Key.W, PhysicalKey.W, other, isMac));
    }

    [AvaloniaFact]
    public async Task A_form_moves_into_its_window_with_what_is_typed_in_it()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.CityBox.Text = "Laboe";
        form.NameBox.Focus();
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await SettledAsync(window);
        var side = Assert.Single(window.Sides.Open);
        Assert.Same(form, side.CurrentPage);
        Assert.Same(list, window.CurrentPage);
        Assert.Null(ConfirmDialog.Current); // nothing is lost, so nobody is asked
        Assert.Equal(("Laboe", false, true), (form.CityBox.Text, form.CityBox.IsReadOnly, form.SaveButton.IsEffectivelyEnabled));
        Assert.True(form.NameBox.IsFocused); // the person goes on where they were
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => !form.HasUnsavedInput);
        Assert.Equal("Laboe", ContactService.Find(Hotel)!.City);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the place

    [AvaloniaFact]
    public async Task The_place_of_a_window_survives_a_restart()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        side.Position = new PixelPoint(140, 90);
        (side.Width, side.Height) = (900, 640);
        await TestData.SettleAsync(3);
        side.CapturePlacement();
        WindowTests.Close(window);

        SettingsStore.Reset(); // as after a restart: read from the file
        window = await TestData.WindowAsync();
        await SettledAsync(window);
        side = await OpenAsync(window, DocumentKinds.Quote, Quote); // the same kind
        Assert.Equal((new PixelPoint(140, 90), 900d, 640d), (side.Position, side.Width, side.Height));

        // a second one of the kind does not lie on the first
        var second = await OpenAsync(window, DocumentKinds.Order, Order);
        Assert.NotEqual(side.Position, second.Position);

        // another kind has a place of its own
        var contact = await OpenAsync(window, ContactService.Type, Hotel);
        Assert.NotEqual(900d, contact.Width);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_place_on_a_screen_that_is_gone_comes_back_visible()
    {
        SettingsService.Remember(settings => settings with { WindowPlaces = new Dictionary<string, WindowPlace> { [SideWindow.DocumentKind] = new(9000, 7000, 900, 640, "Normal") } });
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        Assert.True(MatWindowPlacement.IsVisible(side.Position.X, side.Position.Y, side.Width, side.Height, side.ScreenAreas()));
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- who may change a record

    [AvaloniaFact]
    public async Task A_draft_that_is_open_in_one_window_can_only_be_read_in_the_other()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        var there = Assert.IsType<DocumentForm>(side.CurrentPage);
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var here = Assert.IsType<DocumentForm>(window.CurrentPage);
        AssertHeld(here, true);
        AssertHeld(there, false);
        Assert.Equal("Das ist schon in einem anderen Fenster offen, hier kannst du es nur lesen.", here.Note);
        Assert.False(here.IsReadyToScan);
        TestData.Keep(window, "window-held");
        TestData.Keep(side, "window-document");

        // what is saved there is seen here
        there.SubjectBox.Text = "Aus dem anderen Fenster";
        WindowTests.Click(there.SaveButton);
        await TestData.UntilAsync(() => here.SubjectBox.Text == "Aus dem anderen Fenster");
        AssertHeld(here, true);

        // the button goes there, and the lock ends with that window
        WindowTests.Click(here.HeldButton);
        await TestData.SettleAsync(2);
        side.Close();
        await SettledAsync(window);
        Assert.Empty(window.Sides.Open);
        AssertHeld(here, false);
        here.SubjectBox.Text = "Und jetzt von hier";
        WindowTests.Click(here.SaveButton);
        await TestData.UntilAsync(() => !here.HasUnsavedInput);
        Assert.Equal("Und jetzt von hier", Documents.Find(Order).Subject); // onto the state of the other window: no conflict
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_page_of_a_line_holds_its_document_and_one_behind_zurueck_holds_nothing()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var here = Assert.IsType<DocumentForm>(window.CurrentPage);
        WindowTests.Click(here.Lines.NewButton);
        await SettledAsync(window);
        Assert.IsType<DocumentLineForm>(window.CurrentPage);
        window.Sides.OpenList(DocumentKinds.OrdersKey);
        await SettledAsync(window);
        var side = Assert.Single(window.Sides.Open);
        side.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(side);
        var there = Assert.IsType<DocumentForm>(side.CurrentPage);
        AssertHeld(there, true);

        // a line can still be looked at there, and changes nothing
        there.Lines.Table.List.SelectedIndex = 0;
        WindowTests.Click(there.Lines.OpenButton);
        await SettledAsync(side);
        var line = Assert.IsType<DocumentLineForm>(side.CurrentPage);
        Assert.Equal((true, false, false), (line.QuantityBox.IsReadOnly, line.SaveButton.IsEffectivelyEnabled, line.DeleteButton.IsEffectivelyEnabled));
        side.GoBack();
        await SettledAsync(side);

        // the main window goes on somewhere else: its form behind "Zurück" has no input and keeps nobody away
        window.ShowToday();
        await SettledAsync(side);
        AssertHeld(there, false);
        there.SubjectBox.Text = "Von drüben";
        window.GoBack();
        window.GoBack();
        await SettledAsync(window);
        AssertHeld(Assert.IsType<DocumentForm>(window.CurrentPage), true);
        there.SubjectBox.Text = there.Document!.Subject;
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Input_behind_zurueck_keeps_the_record_and_a_call_for_a_window_leads_to_it()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.CityBox.Text = "Laboe";
        window.Show(ContactPages.Key, new ContactForm(null));
        await SettledAsync(window);
        window.Sides.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        Assert.Empty(window.Sides.Open);
        Assert.Equal((form, "Laboe"), (window.CurrentPage, form.CityBox.Text));
        form.CityBox.Text = ContactService.Find(Hotel)!.City;
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_lock_stays_while_a_draft_waits_is_sent_and_is_deleted()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        var there = Assert.IsType<DocumentForm>(side.CurrentPage);
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var here = Assert.IsType<DocumentForm>(window.CurrentPage);

        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        there.SubjectBox.Text = "Ohne Netz";
        WindowTests.Click(there.SaveButton);
        await TestData.UntilAsync(() => Outbox.Entries().Count == 1);
        await TestData.UntilAsync(() => here.SubjectBox.Text == "Ohne Netz");
        AssertHeld(here, true);
        AssertHeld(there, false);

        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => Outbox.Entries().Count == 0);
        await SettledAsync(side);
        Assert.Equal("Ohne Netz", Documents.Find(Order).Subject);
        AssertHeld(here, true);
        AssertHeld(there, false);

        // somebody deletes it: both say so, and neither saves anything
        Documents.Delete(Order);
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => here.Document is null && there.Document is null);
        Assert.False(here.SaveButton.IsEffectivelyVisible || there.SaveButton.IsEffectivelyVisible);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_draft_deleted_in_its_window_closes_that_and_is_gone_in_the_other()
    {
        var window = await OpenAsync();
        var draft = SampleCompany.IdOf(SampleCompany.DraftInvoice);
        var side = await OpenAsync(window, DocumentKinds.Invoice, draft);
        window.OpenRecord(DocumentKinds.Invoice, draft);
        await SettledAsync(window);
        var here = Assert.IsType<DocumentForm>(window.CurrentPage);
        Assert.False(here.DeleteButton.IsEffectivelyEnabled);
        WindowTests.Click(((FormPage)side.CurrentPage!).DeleteButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => window.Sides.Open.Count == 0 && here.Document is null);
        WindowTests.Close(window);
    }

    /// <summary>A form that goes into its window still has its record, also when a third window waits for it.</summary>
    [AvaloniaFact]
    public async Task A_form_that_moves_keeps_its_record_from_a_third_window()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        form.SubjectBox.Text = "Zieht um";
        window.Sides.OpenList(DocumentKinds.OrdersKey);
        await SettledAsync(window);
        var third = Assert.Single(window.Sides.Open);
        third.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(third);
        var waiting = Assert.IsType<DocumentForm>(third.CurrentPage);
        AssertHeld(waiting, true);

        InFront(window);
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await SettledAsync(window);
        Assert.Equal(2, window.Sides.Open.Count);
        Assert.Same(form, window.Sides.Open[1].CurrentPage);
        AssertHeld(form, false);
        AssertHeld(waiting, true);
        form.SubjectBox.Text = form.Document!.Subject;
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_key_leads_to_the_window_that_has_the_record_already()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var here = Assert.IsType<DocumentForm>(window.CurrentPage);
        AssertHeld(here, true);
        InFront(window);
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await SettledAsync(window);
        Assert.Same(side, Assert.Single(window.Sides.Open));
        Assert.Same(here, window.CurrentPage);
        Assert.True(side.IsActive);
        WindowTests.Close(window);
    }

    /// <summary>What another window has open is not deleted under it.</summary>
    [AvaloniaFact]
    public async Task A_list_does_not_delete_what_another_window_has_open()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        list.List.Table.SelectedItem = ContactService.Find(Hotel);
        await SettledAsync(window);
        Assert.True(list.DeleteButton.IsEnabled);
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        Assert.False(list.DeleteButton.IsEnabled);
        Assert.Equal("Das ist gerade in einem anderen Fenster offen.", ToolTip.GetTip(list.DeleteButton));
        side.Close();
        await SettledAsync(window);
        Assert.True(list.DeleteButton.IsEnabled);

        // opened there while the question stood
        WindowTests.Click(list.DeleteButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        await OpenAsync(window, ContactService.Type, Hotel);
        await AnswerAsync(true);
        await SettledAsync(window);
        Assert.NotNull(ContactService.Find(Hotel));
        Assert.True(list.Page.Message.HasMessage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_waiting_draft_with_input_in_another_window_is_not_discarded()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        var there = Assert.IsType<DocumentForm>(side.CurrentPage);
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        there.SubjectBox.Text = "Ohne Netz";
        WindowTests.Click(there.SaveButton);
        await TestData.UntilAsync(() => Outbox.Count == 1 && !there.HasUnsavedInput);
        there.SubjectBox.Text = "Ohne Netz, zweite Fassung";
        window.ShowOutbox();
        await SettledAsync(window);
        var page = Assert.IsType<OutboxPage>(window.CurrentPage);
        page.Table.SelectedItem = Outbox.Entries()[0];
        await SettledAsync(window);
        WindowTests.Click(page.DiscardButton);
        await SettledAsync(window);
        Assert.Null(ConfirmDialog.Current);
        Assert.Contains("Daran ist in einem anderen Fenster etwas noch nicht gespeichert.", window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text));
        Assert.Equal((1, "Ohne Netz, zweite Fassung"), (Outbox.Count, there.SubjectBox.Text));

        // nothing typed there: it goes, and that window follows
        there.SubjectBox.Text = "Ohne Netz";
        Assert.False(there.HasUnsavedInput);
        WindowTests.Click(page.DiscardButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => Outbox.Count == 0 && there.SubjectBox.Text == Documents.Find(Order).Subject);
        WindowTests.Close(window);
    }

    /// <summary>A line that was only read goes on from the state the other window saved, so the person has no conflict with themselves.</summary>
    [AvaloniaFact]
    public async Task A_line_goes_on_from_the_document_the_other_window_saved()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var here = Assert.IsType<DocumentForm>(window.CurrentPage);
        window.Sides.OpenList(DocumentKinds.OrdersKey);
        await SettledAsync(window);
        var side = Assert.Single(window.Sides.Open);
        side.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(side);
        var there = Assert.IsType<DocumentForm>(side.CurrentPage);
        there.Lines.Table.List.SelectedIndex = 0;
        WindowTests.Click(there.Lines.OpenButton);
        await SettledAsync(side);
        var line = Assert.IsType<DocumentLineForm>(side.CurrentPage);

        here.SubjectBox.Text = "Zuerst von hier";
        WindowTests.Click(here.SaveButton);
        await TestData.UntilAsync(() => !here.HasUnsavedInput);
        await SettledAsync(window);
        window.ShowToday();
        await SettledAsync(side);
        Assert.True(line.SaveButton.IsEffectivelyEnabled);
        line.DescriptionBox.Text = "Dann von dort";
        WindowTests.Click(line.SaveButton);
        await TestData.UntilAsync(() => side.CurrentPage != line);
        Assert.Equal(("Zuerst von hier", "Dann von dort"), (Documents.Find(Order).Subject, Documents.Find(Order).Lines[0].Description));
        WindowTests.Close(window);
    }

    /// <summary>A link has no revision: an old page of it would take back without a word what the other window saved.</summary>
    [AvaloniaFact]
    public async Task An_address_and_a_person_are_read_again_when_the_other_window_lets_the_contact_go()
    {
        var window = await OpenAsync();
        var contact = ContactService.Find(Hotel)!;
        var address = (await ContactService.AddressesAsync(Hotel)).Value![0];
        var person = (await ContactService.PersonsAsync(Hotel)).Value![0];
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        window.Sides.OpenList(ContactPages.Key);
        await SettledAsync(window);
        var side = Assert.Single(window.Sides.Open);
        foreach (var isPerson in new[] { false, true })
        {
            window.Show(ContactPages.Key, isPerson ? new PersonForm(contact, person, []) : new AddressForm(contact, address));
            await SettledAsync(window);
            side.Show(ContactPages.Key, isPerson ? new PersonForm(contact, person, []) : new AddressForm(contact, address));
            await SettledAsync(side);
            var (here, there) = ((FormPage)window.CurrentPage!, (FormPage)side.CurrentPage!);
            Assert.True(there.IsHeldElsewhere);
            BoxOf(here).Text = "Neu von hier";
            WindowTests.Click(here.SaveButton);
            await TestData.UntilAsync(() => window.CurrentPage != here);
            window.ShowToday();
            await SettledAsync(side);
            await TestData.UntilAsync(() => BoxOf(there).Text == "Neu von hier");
            Assert.False(there.HasUnsavedInput);
            side.GoBack(); // it holds the contact now
            await SettledAsync(side);
        }

        WindowTests.Close(window);
    }

    /// <summary>The lock came and went while the page waited behind "Zurück": it asks the server each time it is seen, and saves nothing before the answer.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_part_that_waited_behind_zurueck_takes_back_nothing_another_window_saved(bool isPerson)
    {
        var window = await OpenAsync();
        var form = await PartThatWaitedAsync(window, isPerson);
        var held = Biz.HoldCall($"GET contacts/{Hotel:D}/{(isPerson ? "persons" : "addresses")}");
        window.GoBack();
        await TestData.UntilAsync(() => form.IsLoading);
        Assert.Same(form, window.CurrentPage);
        Assert.False(form.SaveButton.IsEnabled);
        held.SetResult();
        await TestData.UntilAsync(() => form.SaveButton.IsEnabled);
        Assert.Equal(("Neu von dort", false), (BoxOf(form).Text, form.HasUnsavedInput));
        OtherBoxOf(form).Text = "Neu von hier";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage != form);
        Assert.Contains(("Neu von dort", "Neu von hier"), SavedOf(isPerson));
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_typed_before_the_answer_stays_and_does_not_go_onto_an_old_state(bool isPerson)
    {
        var window = await OpenAsync();
        var form = await PartThatWaitedAsync(window, isPerson);
        (Biz.Trouble, Biz.TroubleOnly) = (System.Net.HttpStatusCode.InternalServerError, $"GET contacts/{Hotel:D}/");
        window.GoBack();
        OtherBoxOf(form).Text = "Neu von hier";
        await SettledAsync(window);
        Assert.StartsWith("Der Server antwortet nicht", form.Conflict.Text, StringComparison.Ordinal);
        Assert.False(form.SaveButton.IsEnabled);
        TestData.Keep(window, "part-without-answer");

        Biz.Trouble = null;
        WindowTests.Click(form.Conflict.ReloadButton);
        await TestData.UntilAsync(() => form.Conflict.Text?.StartsWith("Das wurde inzwischen geändert", StringComparison.Ordinal) == true);
        Assert.Equal(("Neu von hier", false), (OtherBoxOf(form).Text, form.SaveButton.IsEnabled)); // nothing typed goes by itself
        WindowTests.Click(form.Conflict.ReloadButton);
        await TestData.UntilAsync(() => form.SaveButton.IsEnabled);
        Assert.Equal(("Neu von dort", false, null), (BoxOf(form).Text, form.HasUnsavedInput, form.Conflict.Text));
        WindowTests.Close(window);
    }

    /// <summary>The page of a part waits behind "Heute" in the main window; another one opened, changed it and closed.</summary>
    private async Task<FormPage> PartThatWaitedAsync(MainWindow window, bool isPerson)
    {
        var contact = ContactService.Find(Hotel)!;
        var address = (await ContactService.AddressesAsync(Hotel)).Value![0];
        var person = (await ContactService.PersonsAsync(Hotel)).Value![0];
        FormPage Part() => isPerson ? new PersonForm(contact, person, []) : new AddressForm(contact, address);
        var form = Part();
        window.Show(ContactPages.Key, form);
        await SettledAsync(window);
        window.ShowToday();
        await SettledAsync(window);
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var there = Part();
        side.Show(ContactPages.Key, there);
        await SettledAsync(side);
        BoxOf(there).Text = "Neu von dort";
        WindowTests.Click(there.SaveButton);
        await TestData.UntilAsync(() => side.CurrentPage != there);
        side.Close();
        await SettledAsync(window);
        Assert.Empty(window.Sides.Open);
        return form;
    }

    private static TextBox BoxOf(FormPage form) => form is AddressForm address ? address.CityBox : ((PersonForm)form).PositionBox;

    private static TextBox OtherBoxOf(FormPage form) => form is AddressForm address ? address.StreetBox : ((PersonForm)form).EmailBox;

    private IEnumerable<(string?, string?)> SavedOf(bool isPerson) => isPerson ? Biz.Records().PersonsOf(Hotel).Select(person => (person.Position, person.Email))
        : Biz.Records().AddressesOf(Hotel).Select(address => ((string?)address.City, address.Street));

    /// <summary>The same contact stands twice in the main window: with input behind "Zurück", and clean. The clean one gets a window, and the record stays where something is typed.</summary>
    [AvaloniaFact]
    public async Task A_clean_page_that_moves_takes_no_record_from_what_is_typed()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var typed = Assert.IsType<ContactForm>(window.CurrentPage);
        typed.CityBox.Text = "Laboe";
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var clean = Assert.IsType<ContactForm>(window.CurrentPage);
        Assert.NotSame(typed, clean);
        InFront(window);
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await SettledAsync(window);
        Assert.Same(clean, Assert.Single(window.Sides.Open).CurrentPage);
        window.GoBack();
        await SettledAsync(window);
        Assert.Same(typed, window.CurrentPage);
        Assert.Equal((true, false, "Laboe"), (clean.IsHeldElsewhere, typed.IsHeldElsewhere, typed.CityBox.Text));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_list_below_a_page_that_moved_knows_at_once_that_its_record_is_open()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        list.List.Table.SelectedItem = ContactService.Find(Hotel);
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        InFront(window);
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await TestData.SettleAsync(3);
        Assert.Single(window.Sides.Open);
        Assert.Same(list, window.CurrentPage);
        Assert.Equal((false, "Das ist gerade in einem anderen Fenster offen."), (list.DeleteButton.IsEnabled, ToolTip.GetTip(list.DeleteButton)));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task No_new_note_on_a_contact_another_window_has()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.Tabs.SelectedIndex = 4;
        await SettledAsync(window);
        Assert.True(form.Notes.NewButton!.IsEffectivelyEnabled && form.Notes.NewButton.IsVisible);
        window.ShowToday();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        window.GoBack();
        await SettledAsync(window);
        Assert.True(form.IsHeldElsewhere);
        Assert.False(form.Notes.NewButton.IsEffectivelyEnabled && form.Notes.NewButton.IsVisible);
        side.Close();
        await SettledAsync(window);
        Assert.True(form.Notes.NewButton.IsEffectivelyEnabled && form.Notes.NewButton.IsVisible);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the company

    [AvaloniaFact]
    public async Task Another_company_closes_the_windows()
    {
        var window = await OpenAsync();
        await OpenAsync(window, DocumentKinds.Order, Order);
        await OpenAsync(window, ContactService.Type, Hotel);
        Assert.Equal(2, window.Sides.Open.Count);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.Sides.Open.Count == 0);
        Assert.Null(ConfirmDialog.Current);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_was_typed_in_a_window_goes_on_in_the_main_one_when_the_company_changes()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        form.CityBox.Text = "Laboe";
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => window.Sides.Open.Count == 0);
        await SettledAsync(window);
        Assert.Equal((form, "Laboe", true), (window.CurrentPage, form.CityBox.Text, window.HasUnsavedInput));
        Assert.Contains("wechsle zum Speichern dorthin", form.Note, StringComparison.Ordinal);

        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await TestData.UntilAsync(() => form.SaveButton.IsEffectivelyEnabled);
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => !form.HasUnsavedInput);
        Assert.Equal("Laboe", ContactService.Find(Hotel)!.City);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Disconnecting_closes_the_windows_and_keeps_what_was_typed()
    {
        var window = await OpenAsync();
        await OpenAsync(window, ItemService.Type, Turntable);
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        form.CityBox.Text = "Laboe";
        await ConnectionService.DisconnectAsync(ConnectionService.Current!.Id);
        await TestData.UntilAsync(() => window.Sides.Open.Count == 0);
        await SettledAsync(window);
        Assert.Same(form, window.CurrentPage);
        Assert.False(form.SaveButton.IsEffectivelyEnabled);
        form.CityBox.Text = "";
        window.Quit();
        await AnswerAsync(true);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_lost_sign_in_closes_the_windows_and_keeps_what_was_typed()
    {
        var window = await OpenAsync();
        await OpenAsync(window, DocumentKinds.Order, Order);
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        form.CityBox.Text = "Laboe";
        Biz.RemoveDevice();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => ConnectionService.Current?.State == ConnectionState.Lost && window.Sides.Open.Count == 0);
        await SettledAsync(window);
        Assert.Equal((form, "Laboe", true), (window.CurrentPage, form.CityBox.Text, window.HasUnsavedInput));
        Assert.Null(ConfirmDialog.Current);
        window.Quit();
        await AnswerAsync(true);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_lost_sign_in_brings_the_hidden_main_window_with_what_was_typed()
    {
        SettingsService.Update(settings => settings with { MinimizeToTray = true });
        var window = await OpenAsync();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        window.Close();
        await TestData.SettleAsync(2);
        Assert.False(window.IsVisible);
        form.CityBox.Text = "Laboe";
        Biz.RemoveDevice();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => ConnectionService.Current?.State == ConnectionState.Lost && window.Sides.Open.Count == 0);
        await SettledAsync(window);
        Assert.Equal((true, form, "Laboe"), (window.IsVisible, window.CurrentPage, form.CityBox.Text));
        window.Quit();
        await AnswerAsync(true);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_sign_in_that_runs_goes_on_when_a_window_closes_with_its_input()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var typed = Assert.IsType<ContactForm>(side.CurrentPage);
        typed.CityBox.Text = "Laboe";
        window.ShowConnection(null);
        await SettledAsync(window);
        var form = Assert.IsType<ConnectionForm>(window.CurrentPage);
        form.AddressBox.Text = "https://zwei.example.com";
        var signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        Biz.RemoveDevice();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => window.Sides.Open.Count == 0);
        await SettledAsync(window);
        Assert.Equal((form, true), (window.CurrentPage, window.IsSigningIn));
        WindowTests.Click(form.CancelButton);
        await signIn;
        window.GoBack();
        await SettledAsync(window);
        Assert.Equal((typed, "Laboe"), (window.CurrentPage, typed.CityBox.Text));
        window.Quit();
        await AnswerAsync(true);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- closing and the end

    /// <summary>The dialog of the printer stands over the main window only: another one can still be typed in.</summary>
    [AvaloniaFact]
    public async Task What_is_typed_while_the_printer_works_is_asked_for_before_the_end()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        var hold = new TaskCompletionSource();
        PrintQueue.Enqueue(new PrintTask("Rechnung", null, _ => hold.Task));
        window.Quit();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        var printing = ConfirmDialog.Current;
        form.CityBox.Text = "Laboe";
        hold.SetResult();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null && ConfirmDialog.Current != printing);
        Assert.Equal(0, exits);
        await AnswerAsync(false);
        Assert.Equal((0, "Laboe", side), (exits, form.CityBox.Text, Assert.Single(window.Sides.Open)));

        // printed is printed: only the input is asked for, once
        window.Quit();
        await AnswerAsync(true);
        Assert.Null(ConfirmDialog.Current);
        Assert.Equal(1, exits);
        WindowTests.Close(window);
    }

    /// <summary>That nothing went up when MatBiz asked first is no yes to what is dropped while another question stands.</summary>
    [AvaloniaFact]
    public async Task Files_dropped_while_a_question_stands_are_asked_for_too()
    {
        Biz.Records().AddStock();
        var window = await OpenAsync();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        var hold = new TaskCompletionSource();
        PrintQueue.Enqueue(new PrintTask("Rechnung", null, _ => hold.Task));
        window.Quit();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        var printing = ConfirmDialog.Current;
        form.CityBox.Text = "Laboe";
        hold.SetResult();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null && ConfirmDialog.Current != printing);
        var file = Path.Combine(Data.Folder, "Rechnung.pdf");
        File.WriteAllText(file, "%PDF %%EOF");
        var held = Biz.HoldCall("POST " + FakeImports.Path);
        var sending = InboxFolderService.SendAsync([file]);
        Assert.True(InboxFolderService.IsSending);
        await AnswerAsync(true); // the input may go
        await TestData.UntilAsync(() => ConfirmDialog.Current?.Title == "Es werden noch Dateien hochgeladen");
        await AnswerAsync(false);
        Assert.Equal(0, exits);
        held.SetResult();
        Assert.Single((await sending).Taken);
        window.Quit();
        await TestData.UntilAsync(() => exits == 1);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_reason_typed_in_a_question_is_asked_for_before_the_end()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice));
        await SettledAsync(window);
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        WindowTests.Click(Assert.IsType<DocumentForm>(window.CurrentPage).ActionButton(InvoiceActions.Cancel)!);
        await TestData.UntilAsync(() => AskTextDialog.Current is not null);
        var question = AskTextDialog.Current!;
        question.TextField.Text = "Falscher Kunde";
        Assert.True(window.IsInUse); // an update in the background waits
        window.Quit();
        await AnswerAsync(false);
        Assert.Equal((0, question, "Falscher Kunde"), (exits, AskTextDialog.Current, question.TextField.Text));
        window.Quit();
        await AnswerAsync(true);
        await TestData.UntilAsync(() => exits == 1);
        Assert.Null(AskTextDialog.Current);
        Assert.Null(ConfirmDialog.Current);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_key_closes_the_main_window_like_its_button()
    {
        var window = await OpenAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.CityBox.Text = "Laboe";
        InFront(window);
        window.KeyPressQwerty(PhysicalKey.W, Command);
        window.KeyPressQwerty(PhysicalKey.W, Command); // held down
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        ConfirmDialog.Current!.KeyReleaseQwerty(PhysicalKey.W, Command); // the dialog gets it
        await AnswerAsync(false);
        Assert.Null(ConfirmDialog.Current);
        Assert.Equal((0, true), (exits, window.IsVisible));

        form.CityBox.Text = ContactService.Find(Hotel)!.City;
        SettingsService.Update(settings => settings with { MinimizeToTray = true });
        window.KeyPressQwerty(PhysicalKey.W, Command);
        window.KeyReleaseQwerty(PhysicalKey.W, Command);
        await TestData.SettleAsync(2);
        Assert.Equal((0, false), (exits, window.IsVisible)); // into the tray
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_held_key_closes_one_window_and_not_all()
    {
        var window = await OpenAsync();
        var first = await OpenAsync(window, ItemService.Type, Turntable);
        var second = await OpenAsync(window, ContactService.Type, Hotel);
        InFront(second);
        second.KeyPressQwerty(PhysicalKey.W, Command);
        await TestData.SettleAsync(2);
        InFront(first);
        first.KeyPressQwerty(PhysicalKey.W, Command); // it repeats in the next one
        await TestData.SettleAsync(2);
        Assert.Same(first, Assert.Single(window.Sides.Open));
        first.KeyReleaseQwerty(PhysicalKey.W, Command);
        first.KeyPressQwerty(PhysicalKey.W, Command);
        await TestData.SettleAsync(2);
        Assert.Empty(window.Sides.Open);
        window.KeyReleaseQwerty(PhysicalKey.W, Command);
        WindowTests.Close(window);
    }

    /// <summary>The Dock of macOS: a window that closes by itself takes nobody out of another program.</summary>
    [Theory]
    [InlineData(true, true, false, false, false)] // stays in the Dock
    [InlineData(true, true, true, false, true)] // stays, and the person asked for the window
    [InlineData(false, true, false, true, true)] // it comes into the Dock
    [InlineData(true, false, false, true, false)]
    [InlineData(false, false, false, false, false)]
    public void The_dock_changes_only_when_it_has_to(bool isInDock, bool inDock, bool comesForward, bool changes, bool activates) =>
        Assert.Equal((changes, activates), TrayBehavior.DockStep(isInDock, inDock, comesForward));

    [Fact]
    public void A_further_window_finds_a_free_place_also_without_room_for_the_step()
    {
        MatScreenArea[] screens = [new(0, 0, 1000, 700, 1, true)];
        var size = new Avalonia.Size(900, 640);
        var last = new PixelPoint(100, 60); // in the corner: no step further
        Assert.Equal(last, SideWindows.FreePlace(last, size, screens, []));
        Assert.Equal(new PixelPoint(0, 0), SideWindows.FreePlace(last, size, screens, [last]));
        Assert.Equal(new PixelPoint(32, 32), SideWindows.FreePlace(new PixelPoint(0, 0), size, screens, [new PixelPoint(0, 0)]));
        var snapped = new PixelPoint(-7, 0); // the invisible frame of Windows: a remembered window comes back there
        Assert.Equal(new PixelPoint(25, 32), SideWindows.FreePlace(snapped, size, screens, [snapped]));
        var bottom = new PixelPoint(107, 67);
        Assert.Equal(new PixelPoint(0, 0), SideWindows.FreePlace(bottom, size, screens, [bottom]));
        var full = new PixelPoint(0, 0);
        Assert.Equal(full, SideWindows.FreePlace(full, new Avalonia.Size(1000, 700), screens, [full])); // no room anywhere
    }


    [AvaloniaFact]
    public async Task Closing_a_window_asks_for_what_is_typed_in_it()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        form.CityBox.Text = "Laboe";
        side.Close();
        await AnswerAsync(false);
        Assert.Equal((side, "Laboe"), (Assert.Single(window.Sides.Open), form.CityBox.Text));
        side.Close();
        side.Close(); // the question stands already
        await AnswerAsync(true);
        Assert.Null(ConfirmDialog.Current);
        Assert.Empty(window.Sides.Open);
        Assert.False(window.HasUnsavedInput);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Closing_the_main_window_asks_for_the_input_of_every_window_once()
    {
        var window = await OpenAsync();
        window.OpenRecord(ItemService.Type, Turntable);
        await SettledAsync(window);
        var item = Assert.IsType<ItemForm>(window.CurrentPage);
        item.NameBox.Text = "Anders";
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        form.CityBox.Text = "Laboe";
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;

        window.Close();
        await AnswerAsync(true); // the item
        window.Quit(); // again, while a question stands: no second one
        await AnswerAsync(false); // the contact stays
        Assert.Null(ConfirmDialog.Current);
        Assert.Equal((0, "Laboe", side), (exits, form.CityBox.Text, Assert.Single(window.Sides.Open)));

        window.Quit();
        await AnswerAsync(true);
        Assert.Null(ConfirmDialog.Current);
        Assert.Equal((1, false), (exits, window.HasUnsavedInput));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task While_drafts_wait_every_window_goes_and_comes_back()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        Biz.GoOffline();
        Assert.False(await SyncService.SyncNowAsync());
        ((DocumentForm)side.CurrentPage!).SubjectBox.Text = "Ohne Netz";
        WindowTests.Click(((DocumentForm)side.CurrentPage!).SaveButton);
        await TestData.UntilAsync(() => Outbox.Entries().Count == 1);
        await SettledAsync(side);
        EndingHint.End(window, () => { });
        Assert.Equal((true, false, false), (EndingHint.IsRunning, window.IsVisible, side.IsVisible));
        EndingHint.Cancel();
        window.ShowFromTray();
        await TestData.SettleAsync(2);
        Assert.True(window.IsVisible && side.IsVisible);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_update_waits_for_the_input_of_every_window_and_holds_them_all()
    {
        var window = await OpenAsync();
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        var form = Assert.IsType<ContactForm>(side.CurrentPage);
        Assert.False(window.IsInUse);
        form.CityBox.Text = "Laboe";
        Assert.True(window.IsInUse);
        using (window.HoldForUpdate())
        {
            Assert.False(form.Page.IsEffectivelyEnabled);
        }

        Assert.True(form.Page.IsEffectivelyEnabled);
        form.CityBox.Text = ContactService.Find(Hotel)!.City;
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task In_the_tray_the_other_windows_stay_and_a_notice_leads_to_the_one_with_its_record()
    {
        SettingsService.Update(settings => settings with { MinimizeToTray = true });
        var window = await OpenAsync();
        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        window.Close();
        await TestData.SettleAsync(2);
        Assert.Equal((false, true), (window.IsVisible, side.IsVisible));

        window.ShowFromTray();
        window.Sides.Show(DocumentKinds.Order, Order);
        await SettledAsync(window);
        Assert.IsType<TodayPage>(window.CurrentPage);
        window.Sides.Show(ContactService.Type, Hotel);
        await SettledAsync(window);
        Assert.IsType<ContactForm>(window.CurrentPage);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- scans, the menu of macOS

    [AvaloniaFact]
    public async Task A_scan_goes_to_the_window_in_front_and_answers_no_question()
    {
        Biz.Records().AddStock();
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        ((ContactForm)window.CurrentPage!).CityBox.Text = "Laboe";
        window.GoBack();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        var question = ConfirmDialog.Current;

        var side = await OpenAsync(window, DocumentKinds.Order, Order);
        var before = Documents.Find(Order).Lines.Count;
        InFront(side);
        Scanner.Scan(side, TurntableCode);
        await SettledAsync(side);
        await TestData.UntilAsync(() => Documents.Find(Order).Lines.Sum(line => line.Quantity) > 0 && ((FormPage)side.CurrentPage!).Page.Message.HasMessage);
        Assert.Contains(Documents.Find(Order).Lines, line => line.ItemId == Turntable);
        Assert.InRange(Documents.Find(Order).Lines.Count, before, before + 1);
        Assert.Same(question, ConfirmDialog.Current); // it stands where it stood

        // a scan into the question itself presses nothing
        question!.Activate();
        question.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible).Focus();
        Scanner.Scan(question, TurntableCode);
        await TestData.SettleAsync(3);
        Assert.Same(question, ConfirmDialog.Current);
        await AnswerAsync(true);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_scan_adds_nothing_to_a_document_another_window_has()
    {
        Biz.Records().AddStock();
        var window = await OpenAsync();
        await OpenAsync(window, DocumentKinds.Order, Order);
        window.OpenRecord(DocumentKinds.Order, Order);
        await SettledAsync(window);
        var lines = Documents.Find(Order).Lines;
        InFront(window);
        Scanner.Scan(window, TurntableCode);
        await SettledAsync(window);
        Assert.Equivalent(lines, Documents.Find(Order).Lines);
        Assert.True(((FormPage)window.CurrentPage!).Page.Message.HasMessage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_menu_of_macos_lists_the_windows()
    {
        var window = await OpenAsync();
        WindowMenu.Install(window);
        var side = await OpenAsync(window, ContactService.Type, Hotel);
        foreach (var one in new PageWindow[] { window, side })
        {
            var top = Assert.IsType<NativeMenuItem>(Assert.Single(NativeMenu.GetMenu(one)!.Items));
            var entries = top.Menu!.Items.OfType<NativeMenuItem>().Where(item => item is not NativeMenuItemSeparator).ToList();
            Assert.Equal(("Fenster", 4), (top.Header, entries.Count));
            Assert.Equal([one == window, one == side], entries[2..].Select(entry => entry.IsChecked));
            Assert.StartsWith("Hotel Hafenblick KG", entries[3].Header, StringComparison.Ordinal);
            Assert.Equal(new KeyGesture(Key.W, KeyModifiers.Meta), Assert.Single(entries, entry => entry.Gesture is not null).Gesture);
            Assert.Equal("Schließen", entries[1].Header);
            Assert.NotNull(entries[1].Gesture);
        }

        side.Close();
        await TestData.SettleAsync(2);
        Assert.Equal(4, NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().Single().Menu!.Items.Count); // two actions, the line and the main window
        WindowTests.Close(window);
    }

    /// <summary>For a person to look at: a window beside the main one, light and dark, and as small as it gets.</summary>
    [AvaloniaFact]
    public async Task Pictures_of_a_window()
    {
        var window = await OpenAsync();
        foreach (var dark in new[] { false, true })
        {
            MatTheme.SetAppearance(dark ? MatAppearance.Dark : MatAppearance.Light);
            var mode = dark ? "dark" : "light";
            foreach (var (name, type, id) in new[] { ("order", DocumentKinds.Order, Order), ("contact", ContactService.Type, Hotel), ("item", ItemService.Type, Turntable) })
            {
                var side = await OpenAsync(window, type, id);
                await SettledAsync(side);
                TestData.Keep(side, $"side-{name}-{mode}");
                (side.Width, side.Height) = (side.MinWidth, side.MinHeight);
                await SettledAsync(side);
                TestData.Keep(side, $"side-{name}-small-{mode}");
                side.Close();
            }

            window.Sides.OpenList(DocumentKinds.OrdersKey);
            await SettledAsync(window);
            await SettledAsync(window.Sides.Open[0]);
            TestData.Keep(window.Sides.Open[0], $"side-list-{mode}");
            window.Sides.CloseAll();
        }

        MatTheme.SetAppearance(MatAppearance.Light);
        WindowTests.Close(window);
    }

    private static async Task<SideWindow> OpenAsync(MainWindow window, string type, Guid id)
    {
        window.Sides.OpenRecord(type, id);
        await SettledAsync(window);
        var side = window.Sides.Open.Single(open => open.Holds(new PageSubject(type, id)));
        await SettledAsync(side);
        return side;
    }

    /// <summary>What the system does with the window a person clicks: it is active, and the keyboard is in it.</summary>
    private static void InFront(PageWindow window)
    {
        window.Activate();
        ((window.CurrentPage as FormPage)?.BackButton as Control ?? window.GetVisualDescendants().OfType<ListBoxItem>().First(row => row.IsEffectivelyVisible)).Focus();
    }

    private static void AssertHeld(DocumentForm form, bool isHeld)
    {
        Assert.Equal((isHeld, isHeld, !isHeld, isHeld), (form.IsHeldElsewhere, form.SubjectBox.IsReadOnly, form.SaveButton.IsEffectivelyEnabled, form.HeldButton.IsEffectivelyVisible));
        Assert.Equal(!isHeld, form.Lines.NewButton.IsEffectivelyVisible);
        Assert.Equal(!isHeld, form.ContactPicker.IsEffectivelyEnabled);
    }
}
