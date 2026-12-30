using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Contracts.Documents;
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
        Assert.IsType<ContactForm>(Assert.Single(window.Sides.Open).CurrentPage);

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
        window.KeyPressQwerty(PhysicalKey.O, Command | RawInputModifiers.Shift);
        await SettledAsync(window);
        var side = Assert.Single(window.Sides.Open);
        Assert.Same(form, side.CurrentPage);
        Assert.Same(list, window.CurrentPage);
        Assert.Null(ConfirmDialog.Current); // nothing is lost, so nobody is asked
        Assert.Equal(("Laboe", false, true), (form.CityBox.Text, form.CityBox.IsReadOnly, form.SaveButton.IsEffectivelyEnabled));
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

    // ---------------------------------------------------------------------------------------------------------------- closing and the end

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
            Assert.All(entries, entry => Assert.Null(entry.Gesture)); // the window answers the keys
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
