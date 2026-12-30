using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Items;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Dialogs;
using MatBiz.Domain;
using MatBiz.Pages;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>What a form must never do with the records of a company: write over what the person did not see, save a thing twice, or drop what they typed.</summary>
public sealed class RecordFormTests : RecordWorld
{
    // ---------------------------------------------------------------------------------------------------------------- the purchase price

    [AvaloniaFact]
    public async Task A_purchase_price_that_was_not_here_stays_when_only_the_name_changes()
    {
        Biz.Records().SeesPurchasePrices = false; // so the cache gets the items without it
        var (window, form) = await OpenItemAsync();
        Assert.Equal((true, ""), (form.ShowsPurchasePrice, form.PurchasePriceBox.Text ?? ""));
        Biz.Records().SeesPurchasePrices = true; // no new revision, no line in the stream
        form.NameBox.Text = "Plattenspieler PS-201";
        await SaveAsync(form);
        var saved = Stored(Turntable);
        Assert.Equal(("Plattenspieler PS-201", 472.50m), (saved.Name, saved.PurchasePrice));
        Assert.Equal("472,50", form.PurchasePriceBox.Text);

        // seen and taken away, it is gone
        form.PurchasePriceBox.Text = "";
        await SaveAsync(form);
        Assert.Null(Stored(Turntable).PurchasePrice);
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_company_that_keeps_purchase_prices_again_shows_them_in_an_open_form(bool isTyped)
    {
        Biz.Records().NewItem = Biz.Records().NewItem with { UsesPurchasePrices = false };
        var (window, form) = await OpenItemAsync();
        Assert.False(form.ShowsPurchasePrice); // whatever the right says
        form.NameBox.Text = isTyped ? "Plattenspieler PS-201" : form.NameBox.Text;

        Biz.Records().NewItem = Biz.Records().NewItem with { UsesPurchasePrices = true };
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => form.ShowsPurchasePrice && ItemService.Find(Turntable)?.PurchasePrice is not null);
        await TestData.SettleAsync();
        if (isTyped)
        {
            Assert.Equal("Plattenspieler PS-201", form.NameBox.Text);
            await SaveAsync(form);
        }

        Assert.Equal("472,50", form.PurchasePriceBox.Text); // the revision was the same all the time
        Assert.Equal((isTyped ? "Plattenspieler PS-201" : "Plattenspieler PS-200", 472.50m), (Stored(Turntable).Name, Stored(Turntable).PurchasePrice));
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- a new record

    [AvaloniaFact]
    public async Task A_new_item_starts_with_what_the_company_set()
    {
        Biz.Records().NewItem = new ItemDefaultsDto("reduced", PriceMode.Gross, "rolle", "pauschale", UsesPurchasePrices: true);
        var form = await NewItemAsync(await OpenAsync());
        Assert.Equal(("Gross", "reduced", "rolle"), (ChoiceBox.KeyOf(form.PriceModeChoice), ChoiceBox.KeyOf(form.RateClassChoice), ChoiceBox.KeyOf(form.UnitChoice)));
        ChoiceBox.Choose(form.KindChoice, nameof(ItemKind.Service));
        Assert.Equal("pauschale", ChoiceBox.KeyOf(form.UnitChoice));
        form.NameBox.Text = "Beratung";
        form.SalesPriceBox.Text = "119";
        await SaveAsync(form);
        var made = Biz.Records().Items.Single(item => item.Name == "Beratung");
        Assert.Equal((119m, PriceMode.Gross, "reduced", "pauschale"), (made.SalesPrice, made.PriceMode, made.RateClass, made.Unit));
        WindowTests.Close(Ui.MainOf(form)!.Main);
    }

    [AvaloniaFact]
    public async Task What_an_older_server_does_not_say_is_left_to_it()
    {
        Biz.Records().NewItem = new ItemDefaultsDto("reduced", PriceMode.Gross, "stueck", "stunde", UsesPurchasePrices: true);
        Biz.Records().NewContact = new ContactDefaultsDto("AT");
        Biz.Shell.Missing.UnionWith(["items/defaults", "contacts/defaults"]);
        var window = await OpenAsync();
        var form = await NewItemAsync(window);
        Assert.Equal(("Vorgabe der Firma", "Vorgabe der Firma", "Stück"), (form.PriceModeChoice.SelectedItem?.ToString(), form.RateClassChoice.SelectedItem?.ToString(), form.UnitChoice.SelectedItem?.ToString()));
        form.NameBox.Text = "Kabel";
        form.SalesPriceBox.Text = "119";
        await SaveAsync(form);
        var made = Biz.Records().Items.Single(item => item.Name == "Kabel");
        Assert.Equal((PriceMode.Gross, "reduced"), (made.PriceMode, made.RateClass));
        Assert.Equal(("Gross", "reduced"), (ChoiceBox.KeyOf(form.PriceModeChoice), ChoiceBox.KeyOf(form.RateClassChoice))); // what it filled in is shown

        var contact = await NewContactAsync(window);
        Assert.Equal("Vorgabe der Firma", contact.CountryChoice.SelectedItem?.ToString());
        contact.NameBox.Text = "Tonstudio Kaiser";
        await SaveAsync(contact);
        Assert.Equal("AT", Biz.Records().Contacts.Single(known => known.Name == "Tonstudio Kaiser").Country);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_new_contact_has_the_country_of_the_company_and_a_person_is_no_business_customer()
    {
        Biz.Records().NewContact = new ContactDefaultsDto("CH");
        var window = await OpenAsync();
        var form = await NewContactAsync(window);
        Assert.Equal(("CH", true), (ChoiceBox.KeyOf(form.CountryChoice), form.BusinessSwitch.IsChecked == true));
        ChoiceBox.Choose(form.KindChoice, nameof(ContactKind.Person));
        Assert.False(form.BusinessSwitch.IsChecked);
        ChoiceBox.Choose(form.KindChoice, nameof(ContactKind.Company));
        Assert.True(form.BusinessSwitch.IsChecked);

        // what the person chose stays
        form.BusinessSwitch.IsChecked = false;
        form.BusinessSwitch.IsChecked = true;
        ChoiceBox.Choose(form.KindChoice, nameof(ContactKind.Person));
        Assert.True(form.BusinessSwitch.IsChecked);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task After_a_lost_answer_the_form_goes_on_with_the_record_that_was_made()
    {
        var window = await OpenAsync();
        var form = await NewContactAsync(window);
        form.NameBox.Text = "Tonstudio Kaiser";
        Biz.LostAnswers = 2; // the server did it, nobody heard of it
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Message.HasMessage);
        form.CityBox.Text = "Kiel";
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Conflict.Text is not null);
        WindowTests.Click(form.Conflict.ReloadButton);
        await TestData.UntilAsync(() => form.Page.Title == "Tonstudio Kaiser");

        form.CityBox.Text = "Kiel";
        await SaveAsync(form);
        var made = Biz.Records().Contacts.Single(contact => contact.Name == "Tonstudio Kaiser");
        Assert.Equal("Kiel", made.City);
        Assert.Single(Biz.CallsOf($"PUT contacts/{made.Id:D}"));
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the parts of a record

    [AvaloniaFact]
    public async Task A_part_whose_first_try_arrived_leads_back_to_the_list()
    {
        var (window, form) = await OpenItemAsync();
        var before = Biz.Records().PricesOf(Turntable).Count;
        var price = await NewPriceAsync(window, form);
        price.QuantityBox.Text = "25";
        price.PriceBox.Text = "649";
        Biz.LostAnswers = 2;
        WindowTests.Click(price.SaveButton);
        await TestData.UntilAsync(() => price.Page.Message.HasMessage);
        price.PriceBox.Text = "639";
        WindowTests.Click(price.SaveButton);
        await TestData.UntilAsync(() => price.Conflict.Text is not null);
        Assert.Equal("Dein erster Versuch ist schon gespeichert.", price.Conflict.Text);
        TestData.Keep(window, "price-saved-before");
        WindowTests.Click(price.Conflict.ReloadButton);
        await TestData.UntilAsync(() => window.CurrentPage == form && form.Prices.Items.Count == before + 1);
        Assert.Equal(649, Biz.Records().PricesOf(Turntable).Single(known => known.MinQuantity == 25).Price);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task People_who_were_not_loaded_cannot_be_changed()
    {
        Biz.Trouble = System.Net.HttpStatusCode.InternalServerError;
        Biz.TroubleOnly = $"GET contacts/{Hotel:D}/persons";
        var window = await OpenAsync();
        var form = await OpenContactAsync(window, Hotel, tab: 2);
        Assert.True(form.SaveButton.IsEnabled); // everything else works
        Assert.Equal((0, "Personen zeigt nur der Server."), (form.Persons.Items.Count, form.Persons.Note));
        Assert.False(form.Persons.NewButton!.IsEnabled || form.Persons.EditButton!.IsEnabled || form.Persons.RemoveButton!.IsEnabled);

        Biz.Trouble = null;
        form.Persons.Reload();
        await TestData.UntilAsync(() => form.Persons.Items.Count == 1);
        form.Persons.Table.SelectedItem = form.Persons.Items[0];
        await TestData.SettleAsync();
        Assert.True(form.Persons.NewButton!.IsEnabled && form.Persons.EditButton!.IsEnabled);

        // what was an answer stays one
        Biz.Trouble = System.Net.HttpStatusCode.InternalServerError;
        form.Persons.Reload();
        await TestData.UntilAsync(() => form.Persons.Note is not null);
        Assert.True(form.Persons.EditButton!.IsEnabled);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_locked_contact_takes_notes()
    {
        var locked = SampleCompany.IdOf(19);
        var window = await OpenAsync();
        var form = await OpenContactAsync(window, locked, tab: 1);
        Assert.Equal(("Der Kontakt ist gesperrt, du kannst nur Notizen schreiben.", false, false), (form.Note, form.SaveButton.IsEnabled, form.Addresses.NewButton!.IsEnabled));
        form.Tabs.SelectedIndex = 4;
        await SettledAsync(window);
        Assert.True(form.Notes.NewButton!.IsEnabled);
        TestData.Keep(window, "contact-locked-notes");
        WindowTests.Click(form.Notes.NewButton!);
        await TestData.SettleAsync();
        var note = Assert.IsType<NoteForm>(window.CurrentPage);
        Assert.True(note.SaveButton.IsEnabled);
        note.TextBox.Text = "Hat noch einmal angerufen";
        WindowTests.Click(note.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage == form && form.Notes.Items.Count == 1);
        Assert.Equal("Hat noch einmal angerufen", Assert.Single(Biz.Records().NotesOf(locked)).Text);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_history_names_who_wrote_and_has_no_empty_column()
    {
        var window = await OpenAsync();
        var form = await OpenContactAsync(window, Hotel, tab: 4);
        var texts = form.Notes.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
        Assert.Contains("Anna Beispiel", texts);
        Assert.DoesNotContain("Von", texts); // a server that does not know the author would leave it empty
        TestData.Keep(window, "contact-notes");
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- what stands in a field

    [AvaloniaFact]
    public async Task A_day_that_is_none_is_said_and_not_dropped()
    {
        var (window, form) = await OpenItemAsync();
        var price = await NewPriceAsync(window, form);
        price.PriceBox.Text = "649";
        await TypeAsync("32.13.2026");
        Assert.True(price.HasUnsavedInput);
        WindowTests.Click(price.SaveButton);
        await TestData.UntilAsync(() => price.Fields.Find("validFrom")?.Error is not null);
        Assert.Equal("„32.13.2026“ ist kein Datum.", price.Fields.Find("validFrom")!.Error);
        Assert.Empty(Biz.CallsOf($"POST items/{Turntable:D}/prices"));
        TestData.Keep(window, "price-no-date");
        Assert.Equal("32.13.2026", BoxOf(price.FromPicker).Text); // it still stands there, so it still counts
        WindowTests.Click(price.SaveButton);
        await SettledAsync(window);
        Assert.Same(price, window.CurrentPage);

        await TypeAsync("31.12.2026");
        WindowTests.Click(price.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage == form && form.Prices.Items.Count == 4);
        Assert.Equal(new DateOnly(2026, 12, 31), Biz.Records().PricesOf(Turntable)[^1].ValidFrom);
        WindowTests.Close(window);

        async Task TypeAsync(string text)
        {
            var box = BoxOf(price.FromPicker);
            box.Focus();
            box.SelectAll();
            window.KeyTextInput(text);
            await TestData.SettleAsync(2);
            price.SaveButton.Focus(); // the picker reads what was typed when the focus leaves it, and takes back what it cannot read
            await TestData.SettleAsync(2);
        }
    }

    [AvaloniaFact]
    public async Task A_day_the_picker_took_back_is_told_once_and_then_the_old_one_counts()
    {
        var (window, form, picker) = await OpenDateAsync(Hotel);
        form.CityBox.Text = "Laboe";
        Type(window, picker, "17.13.2021");
        form.SaveButton.Focus();
        await TestData.SettleAsync(3);
        Assert.Equal("17.05.2021", BoxOf(picker).Text); // the picker put it back
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Fields.Find("cf.kunde_seit")?.Error is not null);
        Assert.Equal("„17.13.2021“ ist kein Datum.", form.Fields.Find("cf.kunde_seit")!.Error);

        await SaveAsync(form);
        var saved = Biz.Records().Contacts.Single(contact => contact.Id == Hotel);
        Assert.Equal(("Laboe", "2021-05-17"), (saved.City, saved.CustomFields!.Value.GetProperty("kunde_seit").GetString()));
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_day_that_is_still_being_typed_is_input(bool hasOne)
    {
        var id = hasOne ? Hotel : SampleCompany.IdOf(16);
        var (window, form, picker) = await OpenDateAsync(id);
        Assert.Equal((hasOne ? "17.05.2021" : "", false), (BoxOf(picker).Text ?? "", form.HasUnsavedInput));
        Type(window, picker, "03.06.2022"); // and the keyboard stays in the field
        await TestData.SettleAsync(3);
        Assert.True(BoxOf(picker).IsFocused);
        Assert.True(form.HasUnsavedInput);

        // a newer state of the server does not write over it
        Biz.Records().Store(Biz.Records().Contacts.Single(contact => contact.Id == id) with { City = "Plön" });
        await SyncService.SyncNowAsync();
        await SettledAsync(window);
        Assert.Equal("03.06.2022", BoxOf(picker).Text);
        Assert.NotEqual("Plön", form.CityBox.Text);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        await AnswerAsync(false);
        Assert.Same(form, window.CurrentPage);

        if (hasOne)
        {
            Type(window, picker, "17.5.2021"); // the day it was, in other words
            Assert.False(form.HasUnsavedInput);
        }

        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- the list

    [AvaloniaFact]
    public async Task An_empty_list_says_that_it_is_loading_only_while_it_is()
    {
        var window = await OpenAsync();
        await ShowAsync<ContactsPage>(window, ContactPages.Key);
        var held = Biz.HoldCall("GET changes");
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId); // it has no contacts
        await TestData.UntilAsync(() => !window.IsLoading && window.CurrentPage is ContactsPage { List.Matching.Count: 0 });
        var list = (ContactsPage)window.CurrentPage!;
        Assert.Equal("Wird geladen …", list.List.Table.EmptyText);
        held.SetResult();
        await TestData.UntilAsync(() => SyncService.Status.LastSync is not null);
        Assert.Equal("Noch keine Kontakte", list.List.Table.EmptyText);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_keyboard_goes_into_the_form_and_back_to_its_row()
    {
        var window = await OpenAsync();
        var list = await ShowAsync<ContactsPage>(window, ContactPages.Key);
        list.List.Table.SelectedItem = ContactService.Find(Hotel);
        list.List.Table.FocusChosen(NavigationMethod.Directional);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        Assert.True(form.KindChoice.IsKeyboardFocusWithin);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await SettledAsync(window);
        Assert.Same(list, window.CurrentPage);
        Assert.Equal(Hotel, ((window.FocusManager?.GetFocusedElement() as ListBoxItem)?.Content as ContactDto)?.Id);

        // also after the question whether the input may go
        list.List.Table.FocusChosen(NavigationMethod.Directional);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await SettledAsync(window);
        ((ContactForm)window.CurrentPage!).CityBox.Text = "Laboe";
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await AnswerAsync(true);
        await SettledAsync(window);
        Assert.IsType<ListBoxItem>(window.FocusManager?.GetFocusedElement());

        // who went on by the menu keeps the keyboard there
        window.Menu.Find(ItemPages.Key)!.Focus();
        WindowTests.Click(window.Menu.Find(ItemPages.Key)!);
        await SettledAsync(window);
        Assert.False(((ItemsPage)window.CurrentPage!).IsKeyboardFocusWithin);
        WindowTests.Close(window);
    }

    // ---------------------------------------------------------------------------------------------------------------- helpers

    /// <summary>A contact with the company's own date field in front.</summary>
    private async Task<(MainWindow Window, ContactForm Form, CalendarDatePicker Picker)> OpenDateAsync(Guid id)
    {
        var window = await OpenAsync();
        var form = await OpenContactAsync(window, id, tab: 5);
        return (window, form, Assert.IsType<CalendarDatePicker>(form.CustomFields.InputOf("kunde_seit")));
    }

    private static TextBox BoxOf(CalendarDatePicker picker) => picker.GetVisualDescendants().OfType<TextBox>().First();

    private static void Type(MainWindow window, CalendarDatePicker picker, string text)
    {
        BoxOf(picker).Focus();
        BoxOf(picker).SelectAll();
        window.KeyTextInput(text);
    }

    private ItemDto Stored(Guid id) => Biz.Records().Items.Single(item => item.Id == id);

    private async Task<(MainWindow Window, ItemForm Form)> OpenItemAsync()
    {
        var window = await OpenAsync();
        window.OpenRecord(ItemService.Type, Turntable);
        await SettledAsync(window);
        return (window, Assert.IsType<ItemForm>(window.CurrentPage));
    }

    private static async Task<ContactForm> OpenContactAsync(MainWindow window, Guid id, int tab)
    {
        window.OpenRecord(ContactService.Type, id);
        await SettledAsync(window);
        var form = Assert.IsType<ContactForm>(window.CurrentPage);
        form.Tabs.SelectedIndex = tab;
        await SettledAsync(window);
        return form;
    }

    private static async Task<ItemForm> NewItemAsync(MainWindow window)
    {
        WindowTests.Click((await ShowAsync<ItemsPage>(window, ItemPages.Key)).NewButton);
        await SettledAsync(window);
        return Assert.IsType<ItemForm>(window.CurrentPage);
    }

    private static async Task<ContactForm> NewContactAsync(MainWindow window)
    {
        WindowTests.Click((await ShowAsync<ContactsPage>(window, ContactPages.Key)).NewButton);
        await SettledAsync(window);
        return Assert.IsType<ContactForm>(window.CurrentPage);
    }

    private static async Task<PriceForm> NewPriceAsync(MainWindow window, ItemForm form)
    {
        form.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        WindowTests.Click(form.Prices.NewButton!);
        await TestData.SettleAsync();
        return Assert.IsType<PriceForm>(window.CurrentPage);
    }

    private static async Task SaveAsync(FormPage form)
    {
        form.Page.Message.Hide();
        WindowTests.Click(form.SaveButton);
        await TestData.UntilAsync(() => form.Page.Message.Text == "Gespeichert." && !form.HasUnsavedInput);
    }
}
