using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Items;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatBiz.Tests;
using MatDesktop;

namespace MatBiz.UiTests;

/// <summary>
/// The lists and forms of the contacts and items as a person uses them, and with them what holds for every page after them: an error at its field, a conflict, no server, a change of somebody else,
/// input that nobody saved. The server is in memory (<see cref="FakeMatBiz"/>).
/// </summary>
public sealed class RecordPageTests : IDisposable
{
    private const string Server = "https://biz.example.com";
    private static readonly Guid Hotel = SampleCompany.IdOf(SampleCompany.Hafenblick);
    private static readonly Guid Turntable = SampleCompany.IdOf(SampleCompany.Turntable);

    private readonly TestData _data = new();
    private readonly FakeMatBiz _biz = new() { MoreModules = [] };

    public RecordPageTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        ModulePages.RegisterKinds();
        ModulePages.Register();
        _biz.Records().AddSample();
    }

    public void Dispose()
    {
        _data.Dispose();
        _biz.Dispose();
    }

    // ---------------------------------------------------------------------------------------------------------------- what the package names

    [AvaloniaFact]
    public async Task A_contact_is_made_in_its_form_and_gets_its_number_from_the_server()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        Assert.Equal(("Kunden", 1), (list.Page.Title, list.RoleChoice.SelectedIndex)); // the entry of the menu says so
        Assert.Equal(["Café Elbblick", "Hotel Hafenblick KG", "Klangraum Altona", "Nordwind Akustik GmbH", "Praxis Dr. Albers", "Studio Nordlicht", "Thomas Brandt"], list.List.Matching.Select(contact => contact.Name));

        WindowTests.Click(list.NewButton);
        await TestData.SettleAsync();
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        Assert.Equal(("Neuer Kontakt", "", false), (form.Page.Title, form.NumberBox.Text, form.NumberBox.IsEnabled));
        Assert.Equal("wird beim Speichern vergeben", form.Fields.Find("number")?.Hint);
        Assert.False(form.BrowserButton.IsVisible);
        Assert.False(form.DeleteButton.IsVisible);
        Assert.Equal(["Allgemein", "Anschriften", "Eigene Felder"], VisibleTabs(form.Tabs)); // people and notes need a contact

        // without a name it does not leave this computer
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Fields.Find("name")?.Error is not null);
        Assert.Empty(_biz.CallsOf("POST contacts"));

        form.NameBox.Text = "Tonstudio Kaiser";
        form.CityBox.Text = "Kiel";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Message.Text == "Gespeichert.");
        var made = _biz.Records().Contacts.Single(contact => contact.Name == "Tonstudio Kaiser");
        Assert.Equal((made.Number, "Tonstudio Kaiser", "Kiel"), (form.NumberBox.Text, form.Page.Title, made.City));
        Assert.True(form.BrowserButton.IsVisible && form.DeleteButton.IsEnabled && !form.HasUnsavedInput);
        Assert.Contains("Personen", VisibleTabs(form.Tabs));
        TestData.Keep(window, "contact-saved");

        // once more, the same form changes it
        form.NameBox.Text = "Tonstudio Kaiser & Söhne";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Title == "Tonstudio Kaiser & Söhne");
        WindowTests.Click(form.BrowserButton);
        Assert.Equal([$"{Server}/Company/Open/{SampleCompany.Id:D}?returnUrl=%2FOpen%2Fcontacts.contact%2F{made.Id:D}"], _data.Opened);

        // the list has chosen it
        WindowTests.Click(form.BackButton);
        await TestData.SettleAsync();
        Assert.Same(list, window.CurrentPage);
        Assert.Equal(made.Id, list.List.Table.SelectedItem?.Id);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_error_of_the_server_shows_at_its_field_and_brings_its_tab_forward()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.EmailBox.Text = "anna@klangwerk"; // only the server knows that this is none
        form.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Fields.Find("email")?.Error is not null);
        Assert.Equal(0, form.Tabs.SelectedIndex);
        Assert.False(form.Page.Message.HasMessage);
        Assert.Equal("anna@klangwerk", form.EmailBox.Text);
        TestData.Keep(window, "contact-error");

        // a field of the company's own has its place too
        form.EmailBox.Text = "anna@klangwerk.example";
        ((TextBox)form.CustomFields.InputOf("kundenkarte")!).Text = "HH!";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Fields.Find("cf.kundenkarte")?.Error is not null);
        Assert.Equal("Eigene Felder", (form.Tabs.SelectedItem as TabItem)?.Header);
        Assert.Null(form.Fields.Find("email")?.Error);
        ((TextBox)form.CustomFields.InputOf("kundenkarte")!).Text = "HH-2205";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Message.Text == "Gespeichert.");
        var saved = _biz.Records().Contacts.Single(contact => contact.Id == Hotel);
        Assert.Equal("anna@klangwerk.example", saved.Email);
        Assert.Equal("""{"kundenkarte":"HH-2205","newsletter":true,"kunde_seit":"2021-05-17","liefertag":"di"}""", saved.CustomFields!.Value.GetRawText());
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Offline_the_lists_read_and_nothing_that_changes_can_be_pressed()
    {
        var window = await OpenAsync();
        _biz.GoOffline();
        await SyncService.SyncNowAsync();
        const string why = "Offline lesbar – Schreiben braucht den Server";

        var contacts = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        Assert.Equal(7, contacts.List.Matching.Count);
        AssertReadOnly(contacts.NewButton, contacts.DeleteButton);
        Assert.True(contacts.EditButton.IsEnabled); // it opens the form to read it
        Assert.Equal(why, contacts.Note.Text);
        contacts.List.Table.SelectedItem = ContactService.Find(Hotel);
        WindowTests.Click(contacts.EditButton);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        AssertReadOnly(form.SaveButton, form.DeleteButton);
        Assert.Equal(why, form.Note);
        Assert.Equal("Hotel Hafenblick KG", form.NameBox.Text);
        form.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        Assert.Equal("Weitere Anschriften zeigt nur der Server.", form.Addresses.Note);
        AssertReadOnly(form.Addresses.NewButton!, form.Addresses.EditButton!, form.Addresses.RemoveButton!);
        form.Tabs.SelectedIndex = 2;
        await SettledAsync(window);
        Assert.Equal(["Miriam Petersen"], form.Persons.Items.Select(person => person.PersonName)); // what this computer has itself
        AssertReadOnly(form.Persons.NewButton!, form.Persons.EditButton!, form.Persons.RemoveButton!);
        TestData.Keep(window, "contact-offline");

        var items = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        Assert.Equal(6, items.List.Matching.Count);
        AssertReadOnly(items.NewButton, items.DeleteButton);
        Assert.Equal(why, items.Note.Text);
        items.List.Table.SelectedItem = ItemService.Find(Turntable);
        WindowTests.Click(items.EditButton);
        await SettledAsync(window);
        var item = Assert.IsType<ItemForm>(window.CurrentPage);
        AssertReadOnly(item.SaveButton, item.DeleteButton);
        item.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        AssertReadOnly(item.Prices.NewButton!, item.Prices.RemoveButton!);

        // the server is back: everything can be pressed again, the prices come by themselves
        _biz.GoOnline();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => item.SaveButton.IsEnabled && item.Prices.Items.Count == 3);
        Assert.Null(item.Note);
        Assert.Null(item.Prices.Note);

        // with the server but without the right
        _biz.Rights = [ContactService.ReadRight, ItemService.ReadRight];
        await Session.RefreshAsync();
        contacts = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        await TestData.UntilAsync(() => contacts.Note.Text == "Du kannst hier nur lesen, zum Ändern fehlt dir das Recht.");
        AssertReadOnly(contacts.NewButton, contacts.DeleteButton);
        WindowTests.Close(window);

        static void AssertReadOnly(params Button[] buttons) => Assert.All(buttons, button => Assert.False(button.IsEnabled, AutomationProperties.GetName(button) ?? (button.Content as MatIconLabel)?.Text));
    }

    [AvaloniaFact]
    public async Task A_change_on_the_server_appears_in_the_open_list_and_keeps_the_selection()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        list.List.Table.SelectedItem = ContactService.Find(Hotel);
        await TestData.SettleAsync();

        _biz.Records().Store(new ContactDto { Id = Guid.NewGuid(), Name = "Ahrend Hörgeräte", IsCustomer = true, Status = ContactStatus.Active, City = "Kiel" }); // before the chosen one
        _biz.Records().Store(ContactService.Find(Hotel)! with { City = "Laboe" });
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => list.List.Matching[0].Name == "Ahrend Hörgeräte");
        Assert.Equal((Hotel, "Laboe"), (list.List.Table.SelectedItem!.Id, list.List.Table.SelectedItem.City));

        // the chosen one gets another role: the list of the customers does not have it any more, the one of all does
        _biz.Records().Store(ContactService.Find(Hotel)! with { IsCustomer = false, IsSupplier = true });
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => list.List.Matching.All(contact => contact.Id != Hotel));
        list.RoleChoice.SelectedIndex = 0;
        await TestData.SettleAsync();
        Assert.Equal("Kontakte", list.Page.Title);
        Assert.Contains(list.List.Matching, contact => contact.Id == Hotel);
        list.OrderChoice.SelectedIndex = 1;
        list.KindChoice.SelectedIndex = 2;
        await TestData.SettleAsync();
        Assert.Equal(["Thomas Brandt", "Miriam Petersen"], list.List.Matching.Select(contact => contact.Name));
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- what holds for every form

    [AvaloniaFact]
    public async Task A_conflict_keeps_the_input_until_the_person_asks_for_the_newer_state()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);

        // nothing typed: the form follows the server by itself
        _biz.Records().Store(ContactService.Find(Hotel)! with { Name = "Hotel Hafenblick GmbH" });
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => form.NameBox.Text == "Hotel Hafenblick GmbH");

        // something typed: it stays, and the older save overwrites nothing
        form.CityBox.Text = "Laboe";
        _biz.Records().Store(ContactService.Find(Hotel)! with { Name = "Hafenblick Hotels" });
        await SyncService.SyncNowAsync();
        await TestData.SettleAsync();
        Assert.Equal(("Hotel Hafenblick GmbH", "Laboe"), (form.NameBox.Text, form.CityBox.Text));
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Conflict.Text is not null);
        Assert.Equal("Dieser Datensatz wurde inzwischen geändert.", form.Conflict.Text);
        Assert.Equal("Laboe", form.CityBox.Text);
        Assert.Equal(("Hafenblick Hotels", "Kiel"), _biz.Records().Contacts.Where(contact => contact.Id == Hotel).Select(contact => (contact.Name, contact.City!)).Single());
        TestData.Keep(window, "contact-conflict");

        WindowTests.Click(form.Conflict.ReloadButton);
        await TestData.UntilAsync(() => form.NameBox.Text == "Hafenblick Hotels");
        Assert.Equal(("Kiel", null, false), (form.CityBox.Text, form.Conflict.Text, form.HasUnsavedInput));
        form.CityBox.Text = "Laboe";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Message.Text == "Gespeichert.");
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_nobody_saved_goes_only_when_the_person_says_so()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        list.List.Table.SelectedItem = ContactService.Find(Hotel);
        WindowTests.Click(list.EditButton);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.CityBox.Text = "Laboe";

        // "Zurück" and the menu ask; "Abbrechen" stays, and the menu too
        WindowTests.Click(form.BackButton);
        await AnswerAsync(false);
        Assert.Same(form, window.CurrentPage);
        WindowTests.Click(window.Menu.Find(ItemPages.Key)!);
        await AnswerAsync(false);
        Assert.Equal((form, ContactPages.Key), (window.CurrentPage, window.Menu.Current?.Key));

        // a page below it does not close it
        form.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        WindowTests.Click(form.Addresses.NewButton!);
        await TestData.SettleAsync();
        var address = Assert.IsType<AddressForm>(window.CurrentPage);
        address.CityBox.Text = "Plön";
        WindowTests.Click(address.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage == form && form.Addresses.Items.Count == 3);
        Assert.Equal("Laboe", form.CityBox.Text);

        // another company: the form stays and says where it belongs, and saves nothing there
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await TestData.UntilAsync(() => !window.IsLoading && form.Note is not null);
        Assert.Same(form, window.CurrentPage);
        Assert.Equal(("Das gehört zu Klangwerk HiFi GmbH, wechsle zum Speichern dorthin.", "Laboe", false), (form.Note, form.CityBox.Text, form.SaveButton.IsEnabled));
        await SettledAsync(window);
        Assert.Equal((3, null), (form.Addresses.Items.Count, form.Addresses.Note)); // the other company is not asked for them
        Assert.DoesNotContain(_biz.CallsOf($"GET contacts/{Hotel:D}/addresses"), call => call.Company == SampleCompany.OtherId.ToString("D"));
        TestData.Keep(window, "contact-other-company");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => form.SaveButton.IsEnabled);
        Assert.Equal((form, "Laboe"), (window.CurrentPage, form.CityBox.Text));

        // the connection is gone: it stays as well
        _biz.GoOffline();
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => !form.SaveButton.IsEnabled);
        Assert.Equal((form, "Laboe"), (window.CurrentPage, form.CityBox.Text));

        // the person lets it go: it is no place to come back to
        window.ShowToday();
        await AnswerAsync(true);
        Assert.IsType<TodayPage>(window.CurrentPage);
        window.GoBack();
        await TestData.SettleAsync();
        Assert.IsNotType<ContactForm>(window.CurrentPage);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_contact_that_documents_name_is_locked_instead_of_deleted()
    {
        _biz.Records().Named.Add(Hotel);
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        list.List.Table.SelectedItem = ContactService.Find(Hotel);
        WindowTests.Click(list.DeleteButton);
        await AnswerAsync(false);
        Assert.DoesNotContain(_biz.Calls, call => call.Name.StartsWith("DELETE", StringComparison.Ordinal));
        WindowTests.Click(list.DeleteButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => list.Page.Message.HasMessage);
        Assert.Equal("Der Kontakt ist gesperrt statt gelöscht, weil Belege ihn nennen.", list.Page.Message.Text);
        await TestData.UntilAsync(() => list.List.Table.SelectedItem is { Status: ContactStatus.Locked });
        Assert.Equal("Gesperrt", BizCells.Pill(list.List.Table.SelectedItem!).Text);

        // it can be read, not changed
        WindowTests.Click(list.EditButton);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        Assert.Equal(("Der Kontakt ist gesperrt, du kannst ihn nur lesen.", false), (form.Note, form.SaveButton.IsEnabled));

        // another one goes, and its form with it
        window.OpenRecord(ContactService.Type, SampleCompany.IdOf(12));
        await SettledAsync(window);
        form = Assert.IsType<ContactForm>(window.CurrentPage);
        WindowTests.Click(form.DeleteButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => window.CurrentPage != form);
        Assert.Null(ContactService.Find(SampleCompany.IdOf(12)));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task People_and_notes_have_forms_of_their_own()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.Tabs.SelectedIndex = 2;
        await SettledAsync(window);
        WindowTests.Click(form.Persons.NewButton!);
        await TestData.SettleAsync();
        var person = Assert.IsType<PersonForm>(window.CurrentPage);
        Assert.Equal(["Thomas Brandt, Lübeck"], person.PersonChoice.Items.Select(entry => entry!.ToString())); // the other one is there already
        WindowTests.Click(person.SaveButton);
        await TestData.UntilAsync(() => person.Fields.Find("personId")?.Error is not null);
        person.PersonChoice.SelectedIndex = 0;
        WindowTests.Click(person.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage == form && form.Persons.Items.Count == 2);

        form.Tabs.SelectedIndex = 3;
        await SettledAsync(window);
        WindowTests.Click(form.Notes.NewButton!);
        await TestData.SettleAsync();
        var note = Assert.IsType<NoteForm>(window.CurrentPage);
        note.TextBox.Text = "Ruft morgen zurück";
        WindowTests.Click(note.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage == form && form.Notes.Items.Count == 3);
        Assert.False(form.HasUnsavedInput);
        form.Notes.Table.SelectedItem = form.Notes.Items.Single(entry => entry.Text == "Ruft morgen zurück");
        await TestData.SettleAsync();
        WindowTests.Click(form.Notes.RemoveButton!);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => form.Notes.Items.Count == 2);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- items

    [AvaloniaFact]
    public async Task An_item_shows_what_it_costs_for_a_quantity_and_a_group()
    {
        _biz.Records().Pictures[Turntable] = Picture();
        _biz.Records().Store(_biz.Records().Items.Single(item => item.Id == Turntable) with { MainImageFileId = SampleCompany.IdOf(2) });
        var window = await OpenAsync();
        var list = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        await TestData.UntilAsync(() => list.CategoryChoice.ItemCount == 5);
        ChoiceBox.Choose(list.CategoryChoice, SampleCompany.IdOf(900).ToString("D"));
        await TestData.SettleAsync();
        Assert.Equal(3, list.List.Matching.Count);
        list.List.Table.SelectedItem = ItemService.Find(Turntable);
        WindowTests.Click(list.EditButton);
        await SettledAsync(window);
        var form = Assert.IsType<ItemForm>(window.CurrentPage);
        await TestData.UntilAsync(() => form.ShowsPicture);
        TestData.Keep(window, "item-picture");
        form.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        await TestData.UntilAsync(() => form.PreviewText == "ab 10 Stück 689,00 € netto");
        form.QuantityBox.Text = "1";
        ChoiceBox.Choose(form.PriceGroupChoice, "haendler");
        await TestData.SettleAsync();
        Assert.Equal("ab 1 Stück 699,00 € netto", form.PreviewText);
        Assert.Equal((true, "36,9 %"), (form.ShowsPurchasePrice, form.MarginText));
        Assert.False(form.HasUnsavedInput); // the question what it costs is no change

        // a new tier has a form of its own; what it is wrong about stands at its field
        WindowTests.Click(form.Prices.NewButton!);
        await TestData.SettleAsync();
        var price = Assert.IsType<PriceForm>(window.CurrentPage);
        price.QuantityBox.Text = "25";
        price.PriceBox.Text = "viel";
        WindowTests.Click(price.SaveButton);
        await TestData.UntilAsync(() => price.Fields.Find("price")?.Error is not null);
        price.PriceBox.Text = "649,50";
        WindowTests.Click(price.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage == form && form.Prices.Items.Count == 4);
        Assert.Equal(649.50m, _biz.Records().PricesOf(Turntable).Single(known => known.MinQuantity == 25).Price);

        // without the right there is no purchase price to be seen
        _biz.Rights = [ItemService.ReadRight, ItemService.WriteRight];
        await Session.RefreshAsync();
        await TestData.UntilAsync(() => !form.ShowsPurchasePrice);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_item_is_made_in_its_form()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        list.KindChoice.SelectedIndex = 2; // the services
        await TestData.SettleAsync();
        WindowTests.Click(list.NewButton);
        await SettledAsync(window);
        var form = Assert.IsType<ItemForm>(window.CurrentPage);
        Assert.Equal(["Allgemein", "Preise", "Eigene Felder"], VisibleTabs(form.Tabs));
        form.NameBox.Text = "Beratung";
        ((TextBox)form.CustomFields.InputOf("garantie")!).Text = "zwölf";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Fields.Find("cf.garantie")?.Error is not null);
        ((TextBox)form.CustomFields.InputOf("garantie")!).Text = "12";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Message.Text == "Gespeichert.");
        var made = _biz.Records().Items.Single(item => item.Name == "Beratung");
        Assert.Equal((ItemKind.Service, "stunde", """{"garantie":12}"""), (made.Kind, made.Unit, made.CustomFields!.Value.GetRawText()));
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the small parts

    [Theory]
    [InlineData("14,50", "14.50")]
    [InlineData("1.234,5", "1234.5")]
    [InlineData("1234.5", "1234.5")]
    [InlineData("1.200", "1200")] // in German a dot parts the thousands
    [InlineData("1.200.000", "1200000")]
    [InlineData("0.5", "0.5")]
    [InlineData(" 12 ", "12")]
    [InlineData("−3", "-3")]
    [InlineData("1,5,5", null)]
    [InlineData("viel", null)]
    [InlineData("", null)]
    public void A_number_is_read_the_way_people_write_it(string typed, string? expected) =>
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Formats.ReadNumber(typed));

    [Fact]
    public void Amounts_keep_their_places()
    {
        Assert.Equal("1.249,00 €", Formats.Money(1249).Replace('\u00a0', ' '));
        Assert.Equal("0,0815 €", Formats.Money(0.0815m).Replace('\u00a0', ' '));
        Assert.Equal(("14,50", "2,5", ""), (Formats.Number(14.5m, 2), Formats.Number(2.5m), Formats.Number(null)));
        Assert.Equal(("10", "1.200", "2,5"), (Formats.Quantity(10.000m), Formats.Quantity(1200), Formats.Quantity(2.50m)));
    }

    /// <summary>A field of a type this client does not know is shown and goes back as it came.</summary>
    [AvaloniaFact]
    public void A_field_of_an_unknown_type_is_only_shown()
    {
        Session.OpenSample();
        var fields = new MatFormFields();
        var panel = new CustomFieldsPanel(ContactService.Type, fields);
        var stored = System.Text.Json.JsonElement.Parse("""{"kundenkarte":"A","liefertag":"so","gone":{"id":"1","label":"Alt"}}""");
        panel.Show(stored);
        Assert.Equal(stored.GetRawText(), panel.Read()!.Value.GetRawText()); // a value nobody can choose any more and a field nobody defines stay
        ((TextBox)panel.InputOf("kundenkarte")!).Text = "";
        Assert.Equal("""{"kundenkarte":null,"liefertag":"so","gone":{"id":"1","label":"Alt"}}""", panel.Read()!.Value.GetRawText());
        Assert.NotNull(fields.Find("cf.newsletter"));
    }

    // ---------------------------------------------------------------------------------------------------------------- helpers

    private async Task<MainWindow> OpenAsync()
    {
        Assert.NotNull(await ConnectionService.ConnectAsync(Server, _ => { }, new Approval(_biz)));
        SyncService.Start();
        Lookups.Start();
        Assert.True(await SyncService.SyncNowAsync());
        var window = await TestData.WindowAsync();
        await TestData.UntilAsync(() => !window.IsLoading && window.Model.Find(ContactPages.Key) is not null && Lookups.Units().Count > 0);
        return window;
    }

    private static async Task<T> ShowAsync<T>(MainWindow window, string key)
    {
        window.Show(key);
        await SettledAsync(window);
        return Assert.IsType<T>(window.CurrentPage);
    }

    private static async Task SettledAsync(MainWindow window)
    {
        await TestData.SettleAsync(3);
        await TestData.UntilAsync(() => !window.IsLoading);
    }

    private static async Task AnswerAsync(bool confirmed)
    {
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        ConfirmDialog.Current!.Answer(confirmed);
        await TestData.SettleAsync(4);
    }

    private static List<string> VisibleTabs(TabControl tabs) => [.. tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).Select(tab => (string)tab.Header!)];

    private static byte[] Picture()
    {
        var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(60, 40));
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }

    /// <summary>The person allows this computer as soon as the code is shown.</summary>
    private sealed class Approval(FakeMatBiz biz) : IProgress<MatDeviceStart>
    {
        public void Report(MatDeviceStart value) => biz.Approve();
    }
}
