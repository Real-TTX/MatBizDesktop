using Avalonia.Controls;
using Avalonia.Media;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Invoicing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>The pages of the module "contacts" and the entry of the menu they belong to.</summary>
internal static class ContactPages
{
    /// <summary>The entry "Kunden".</summary>
    public const string Key = "contacts.Menu.Customers";

    public static void Register()
    {
        PageRegistry.Register(Key, () => new ContactsPage());
        PageRegistry.RegisterRecord(ContactService.Type, Key, id => new ContactForm(id));
    }

    /// <summary>The question before a contact is deleted, for the list and the form.</summary>
    public static (string Title, string Message) QuestionBeforeDeleting(ContactDto contact) => (F("„{0}“ löschen?", "Delete “{0}”?", contact.Name),
        T("Nennt ein Beleg den Kontakt, wird er gesperrt statt gelöscht.", "If a document names the contact, it is locked instead of deleted."));

    public static string LockedText => T("Der Kontakt ist gesperrt statt gelöscht, weil Belege ihn nennen.", "The contact is locked instead of deleted because documents name it.");
}

/// <summary>The customers, suppliers and people of the company.</summary>
internal sealed class ContactsPage : RecordListPage<ContactDto>
{
    private readonly ComboBox _kind;
    private readonly ComboBox _role;
    private readonly ComboBox _order;

    public ContactsPage()
        : base(Terms.Of(ContactPages.Key), new MatEntryList<ContactDto>(T("Kontakte suchen", "Search contacts"), T("Kontakte", "Contacts"), () => ContactService.List(), ContactService.Matches, contact => contact.Id),
            T("Neuer Kontakt", "New contact"), ContactService.WriteRight, ContactService.DeleteRight)
    {
        _kind = List.Toolbar.AddChoice(T("Art", "Type"), [T("Alle Arten", "All types"), T("Firmen", "Companies"), T("Personen", "People")], 130);
        _role = List.Toolbar.AddChoice(T("Rolle", "Role"), [T("Alle Rollen", "All roles"), Terms.Of(ContactPages.Key), T("Lieferanten", "Suppliers")], 140);
        _order = List.Toolbar.AddChoice(T("Sortierung", "Sort"), ["Name", T("Nummer", "Number"), T("Ort", "City")], 120);
        _role.SelectedIndex = 1; // the entry of the menu says "Kunden"
        _role.SelectionChanged += (_, _) => ShowTitle();
        List.Arrange = contacts => ContactService.Arrange(contacts, Filter);
        List.Table
            .AddColumn(T("Kontakt", "Contact"), "1.7*", contact => MatTable.TwoLineCell(contact.Name, ContactService.LineBelow(contact) ?? ""))
            .AddColumn(T("Nummer", "Number"), "88", contact => MatTable.TextCell(contact.Number, "Mat.TextMuted"))
            .AddColumn(T("Ort", "City"), "100", contact => MatTable.TextCell(contact.City ?? ""))
            .AddColumn(T("E-Mail", "E-mail"), "1.3*", contact => MatTable.TextCell(contact.Email ?? "", "Mat.TextMuted"))
            .AddColumn(T("Rolle", "Role"), "184", contact => BizCells.InCell(BizCells.Pill(contact)));
    }

    /// <summary>What the list shows now.</summary>
    internal ContactFilter Filter => new(List.Toolbar.SearchText,
        _kind.SelectedIndex switch { 1 => ContactKind.Company, 2 => ContactKind.Person, _ => null },
        _role.SelectedIndex switch { 1 => ContactRole.Customer, 2 => ContactRole.Supplier, _ => null },
        (ContactOrder)Math.Max(0, _order.SelectedIndex));

    internal ComboBox RoleChoice => _role;

    internal ComboBox KindChoice => _kind;

    internal ComboBox OrderChoice => _order;

    protected override string EmptyText => T("Noch keine Kontakte", "No contacts yet");

    protected override PageSubject SubjectOf(ContactDto record) => new(ContactService.Type, record.Id);

    protected override void Open(ContactDto? record) => Ui.MainOf(this)?.Show(ContactPages.Key, new ContactForm(record?.Id, _kind.SelectedIndex == 2 ? ContactKind.Person : ContactKind.Company, Filter.Role)
    {
        Saved = Choose,
    });

    protected override (string Title, string Message) QuestionBeforeDeleting(ContactDto record) => ContactPages.QuestionBeforeDeleting(record);

    protected override async Task<string> DeleteAsync(ContactDto record, WriteAttempt attempt) =>
        await ContactService.DeleteAsync(record.Id, record.Revision, attempt) is null ? F("„{0}“ ist gelöscht.", "“{0}” is deleted.", record.Name) : ContactPages.LockedText;

    private void ShowTitle() => Page.Title = _role.SelectedIndex switch
    {
        1 => Terms.Of(ContactPages.Key),
        2 => T("Lieferanten", "Suppliers"),
        _ => T("Kontakte", "Contacts"),
    };
}

/// <summary>A contact: who it is, its addresses, its people, its notes and the fields of the company's own.</summary>
internal sealed class ContactForm : RecordForm<ContactDto>
{
    private readonly ContactKind _firstKind;
    private readonly ContactRole? _firstRole;
    private readonly ComboBox _kind;
    private readonly TextBox _number = new() { IsReadOnly = true };
    private readonly MatFormField _numberField;
    private readonly TextBox _name;
    private readonly TextBox _addition;
    private readonly ComboBox _salutation;
    private readonly TextBox _title;
    private readonly TextBox _firstName;
    private readonly TextBox _lastName;
    private readonly CheckBox _isCustomer;
    private readonly CheckBox _isSupplier;
    private readonly ComboBox _status;
    private readonly ComboBox _group;
    private readonly TextBox _email;
    private readonly TextBox _phone;
    private readonly TextBox _mobile;
    private readonly ToggleSwitch _isBusiness;
    private readonly TextBox _vatId;
    private readonly TextBox _buyerReference;
    private readonly TextBox _invoiceEmail;
    private readonly TextBox _street;
    private readonly TextBox _postalCode;
    private readonly TextBox _city;
    private readonly ComboBox _country;
    private readonly StackPanel _company;
    private readonly StackPanel _person;
    private readonly StackPanel _business;
    private readonly StackPanel _furtherAddresses;
    private readonly TabItem _generalTab = new() { Header = T("Allgemein", "General") };
    private readonly TabItem _addressTab = new() { Header = T("Anschriften", "Addresses") };
    private readonly TabItem _personTab = new() { Header = T("Personen", "People") };
    private readonly TabItem _documentTab = new() { Header = T("Belege", "Documents") };
    private readonly TabItem _noteTab = new() { Header = T("Notizen", "Notes") };
    private readonly List<(DocumentTypeInfo Type, Button Button)> _documentButtons = [];
    private readonly TabItem _fieldTab = new() { Header = T("Eigene Felder", "Custom fields") };
    private readonly CustomFieldsPanel _customFields;
    private bool _isFollowing; // the switch is set by the form, not by the person
    private bool _isBusinessChosen;

    /// <param name="id">The contact; null: a new one.</param>
    /// <param name="kind">What a new one starts as.</param>
    /// <param name="role">The role a new one starts with; null: a customer.</param>
    public ContactForm(Guid? id, ContactKind kind = ContactKind.Company, ContactRole? role = null)
        : base(ContactService.WriteRight, ContactService.DeleteRight)
    {
        (_firstKind, _firstRole) = (kind, role);
        _kind = Input(ChoiceBox.New());
        _name = Input(new TextBox());
        _addition = Input(new TextBox());
        _salutation = Input(ChoiceBox.New());
        _title = Input(new TextBox());
        _firstName = Input(new TextBox());
        _lastName = Input(new TextBox());
        _isCustomer = Input(new CheckBox { Content = T("Kunde", "Customer") });
        _isSupplier = Input(new CheckBox { Content = T("Lieferant", "Supplier") });
        _status = Input(ChoiceBox.New());
        _group = Input(ChoiceBox.New());
        _email = Input(new TextBox());
        _phone = Input(new TextBox());
        _mobile = Input(new TextBox());
        _isBusiness = Input(new ToggleSwitch());
        _vatId = Input(new TextBox());
        _buyerReference = Input(new TextBox());
        _invoiceEmail = Input(new TextBox());
        _street = Input(new TextBox());
        _postalCode = Input(new TextBox());
        _city = Input(new TextBox());
        _country = Input(ChoiceBox.New());
        _customFields = Input(new CustomFieldsPanel(ContactService.Type, Fields, _fieldTab));

        _numberField = Fields.Add("number", T("Nummer", "Number"), _number, tab: _generalTab);
        _company = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                MatFormFields.Pair(Fields.Add("name", "Name *", _name, tab: _generalTab), Fields.Add("addition", T("Zusatz", "Addition"), _addition, tab: _generalTab)),
            },
        };
        _person = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                MatFormFields.Pair(Fields.Add("salutation", T("Anrede", "Salutation"), _salutation, tab: _generalTab), Fields.Add("title", T("Titel", "Title"), _title, tab: _generalTab)),
                MatFormFields.Pair(Fields.Add("firstName", T("Vorname", "First name"), _firstName, tab: _generalTab), Fields.Add("lastName", T("Nachname *", "Last name *"), _lastName, tab: _generalTab)),
            },
        };
        _business = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                MatFormFields.Pair(Fields.Add("vatId", T("USt-IdNr.", "VAT ID"), _vatId, tab: _generalTab), Fields.Add("buyerReference", T("Leitweg-ID", "Buyer reference"), _buyerReference, tab: _generalTab)),
            },
        };
        _kind.SelectionChanged += (_, _) =>
        {
            FollowKind();
            ShowParts();
        };
        _isBusiness.IsCheckedChanged += (_, _) =>
        {
            _isBusinessChosen |= !_isFollowing;
            ShowParts();
        };
        _generalTab.Content = Rows(
            MatFormFields.Pair(Fields.Add("kind", T("Art", "Type"), _kind, tab: _generalTab), _numberField),
            _company,
            _person,
            MatFormFields.Pair(Fields.Add("isCustomer", T("Rolle", "Role"), new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = MatTokens.Size.Space4, Children = { _isCustomer, _isSupplier } }, tab: _generalTab),
                Fields.Add("status", T("Zustand", "Status"), _status, tab: _generalTab)),
            MatFormFields.Pair(Fields.Add("email", T("E-Mail", "E-mail"), _email, tab: _generalTab), Fields.Add("group", T("Gruppe", "Group"), _group, tab: _generalTab)),
            MatFormFields.Pair(Fields.Add("phone", T("Telefon", "Phone"), _phone, tab: _generalTab), Fields.Add("mobile", T("Mobil", "Mobile"), _mobile, tab: _generalTab)),
            MatFormFields.Section(T("Rechnung", "Billing")),
            Fields.Add("invoiceEmail", T("E-Mail für Rechnungen", "E-mail for invoices"), _invoiceEmail, tab: _generalTab),
            MatFormFields.SwitchRow(T("Geschäftskunde", "Business customer"), null, _isBusiness, isLast: true),
            _business);

        Addresses = new PartList<AddressDto>(T("Weitere Anschriften", "Further addresses"), AtHome(ct => ContactService.AddressesAsync(Record!.Id, ct)), address => address.Id, () => CanChange)
            .Texts(T("Keine weiteren Anschriften", "No further addresses"), T("Weitere Anschriften zeigt nur der Server.", "Only the server shows further addresses."))
            .WithNew(T("Neue Anschrift", "New address"), () => Open(new AddressForm(Record!, null)))
            .WithEdit(address => Open(new AddressForm(Record!, address)))
            .WithRemove(Page, T("Löschen", "Delete"), address => (T("Anschrift löschen?", "Delete the address?"), LineOf(address)), (address, attempt) => ContactService.RemoveAddressAsync(Record!.Id, address.Id, attempt));
        Addresses.Table
            .AddColumn(T("Art", "Type"), "160", address => MatTable.TextCell(BizCells.NameOf(address.Kind)))
            .AddColumn(T("Anschrift", "Address"), "*", address => MatTable.TwoLineCell(address.Name ?? address.Street ?? address.City, address.Name is null ? CityOf(address) : LineOf(address)))
            .AddColumn("Standard", "90", address => BizCells.Check(address.IsDefault, "Standard"));
        _furtherAddresses = new StackPanel { Children = { MatFormFields.Section(T("Weitere Anschriften", "Further addresses")), Addresses } };
        _addressTab.Content = Rows(
            Fields.Add("street", T("Straße und Hausnummer", "Street and number"), _street, tab: _addressTab),
            MatFormFields.Pair(Fields.Add("postalCode", T("PLZ", "Postal code"), _postalCode, tab: _addressTab), Fields.Add("city", T("Ort", "City"), _city, tab: _addressTab)),
            Fields.Add("country", T("Land", "Country"), _country, tab: _addressTab),
            _furtherAddresses);

        Persons = new PartList<ContactLinkDto>(T("Personen", "People"), AtHome(ct => ContactService.PersonsAsync(Record!.Id, ct)), person => person.PersonId, () => CanChange)
            .Texts(T("Noch keine Personen", "No people yet"), T("Personen zeigt nur der Server.", "Only the server shows people."))
            .WithNew(T("Person hinzufügen", "Add person"), () => Open(new PersonForm(Record!, null, [.. Persons!.Items.Select(link => link.PersonId)])), needsList: true)
            .WithEdit(person => Open(new PersonForm(Record!, person, [])))
            .WithRemove(Page, T("Zuordnung lösen", "End link"), person => (F("Zuordnung von „{0}“ lösen?", "End the link to “{0}”?", person.PersonName), T("Die Person bleibt erhalten.", "The person stays.")),
                (person, attempt) => ContactService.RemovePersonAsync(Record!.Id, person.PersonId, attempt));
        Persons.Table
            .AddColumn("Name", "2*", person => MatTable.TwoLineCell(person.PersonName, person.Position ?? person.Department ?? ""))
            .AddColumn(T("E-Mail", "E-mail"), "2*", person => MatTable.TextCell(person.Email ?? "", "Mat.TextMuted"))
            .AddColumn(T("Telefon", "Phone"), "150", person => MatTable.TextCell(person.Phone ?? "", "Mat.TextMuted"))
            .AddColumn(T("Haupt", "Main"), "70", person => BizCells.Check(person.IsPrimary, T("Hauptansprechpartner", "Main contact person")));
        _personTab.Content = Rows(Persons);

        Notes = new PartList<NoteDto>(T("Notizen", "Notes"), AtHome(ct => ContactService.NotesAsync(Record!.Id, ct)), note => note.Id, () => IsAtHome && !IsHeldElsewhere && WriteAccess.Has(ContactService.WriteRight))
            .Texts(T("Noch keine Notizen", "No notes yet"), T("Notizen zeigt nur der Server.", "Only the server shows notes."))
            .WithNew(T("Neue Notiz", "New note"), () => Open(new NoteForm(Record!)))
            .WithRemove(Page, T("Löschen", "Delete"), note => (T("Notiz löschen?", "Delete the note?"), note.Text.Length > 120 ? note.Text[..120] + " …" : note.Text), (note, attempt) => ContactService.RemoveNoteAsync(Record!.Id, note.Id, attempt));
        Notes.Table
            .AddColumn(T("Wann", "When"), "160", note => MatTable.TwoLineCell(Formats.When(new DateTimeOffset(DateTime.SpecifyKind(note.OccurredAt, DateTimeKind.Utc))), note.Author ?? ""))
            .AddColumn(T("Art", "Type"), "80", note => MatTable.TextCell(BizCells.NameOf(note.Kind)))
            .AddColumn("Text", "*", note => BizCells.Long(note.Text));
        _noteTab.Content = Rows(Notes);
        _fieldTab.Content = Rows(_customFields);
        Documents = DocumentTable();
        _documentTab.Content = Documents; // it can be long and scrolls itself
        foreach (var type in new[] { DocumentKinds.Quote, DocumentKinds.Invoice }.Select(DocumentKinds.Find).OfType<DocumentTypeInfo>())
        {
            var button = Ui.Button(type.Icon, type.NewText!());
            button.Click += (_, _) => DocumentPages.OpenNew(this, type.Type, Record?.Id);
            _documentButtons.Add((type, button));
        }

        SetFurtherButtons([], [.. _documentButtons.Select(entry => entry.Button)], []);
        Tabs = new TabControl { Items = { _generalTab, _addressTab, _personTab, _documentTab, _noteTab, _fieldTab } };
        Load(id, Tabs);
    }

    internal override bool IsLoading => base.IsLoading || Addresses.IsLoading || Persons.IsLoading || Notes.IsLoading;

    internal TabControl Tabs { get; }

    internal PartList<AddressDto> Addresses { get; }

    /// <summary>The quotes, orders and invoices of the contact, out of the cache.</summary>
    internal MatTable<InvoiceListItem> Documents { get; }

    /// <summary>"Neues Angebot", "Neue Rechnung".</summary>
    internal IReadOnlyList<Button> DocumentButtons => [.. _documentButtons.Select(entry => entry.Button)];

    internal PartList<ContactLinkDto> Persons { get; }

    internal PartList<NoteDto> Notes { get; }

    internal CustomFieldsPanel CustomFields => _customFields;

    internal ComboBox KindChoice => _kind;

    internal ComboBox CountryChoice => _country;

    internal ToggleSwitch BusinessSwitch => _isBusiness;

    internal TextBox NameBox => _name;

    internal TextBox NumberBox => _number;

    internal TextBox EmailBox => _email;

    internal TextBox CityBox => _city;

    protected override string RecordType => ContactService.Type;

    protected override string MissingText => T("Dieser Kontakt ist nicht hier", "This contact is not here");

    protected override string? WebUrl => Record is { } contact ? ContactService.WebUrlOf(contact.Id) : null;

    /// <summary>The server takes notes about a locked contact, nothing else. Who can change nothing here anyway reads why in the note itself.</summary>
    protected override string? ReasonNotToSave => Record?.Status == ContactStatus.Locked && WriteAccess.Has(ContactService.WriteRight)
        ? T("Der Kontakt ist gesperrt, du kannst nur Notizen schreiben.", "The contact is locked, you can only write notes.") : null;

    protected override (Guid Id, long Revision) StateOf(ContactDto record) => (record.Id, record.Revision);

    protected override ContactDto? Find(Guid id) => ContactService.Find(id);

    protected override void Fill(ContactDto? record)
    {
        (_isFollowing, _isBusinessChosen) = (true, false);
        var input = record is null ? ContactService.New(_firstKind) : ContactService.InputOf(record);
        if (record is null && _firstRole == ContactRole.Supplier)
        {
            input = input with { IsCustomer = false, IsSupplier = true };
        }

        Page.Title = record?.Name ?? T("Neuer Kontakt", "New contact");
        Page.Subtitle = record is null ? null : string.Join(" · ", new[] { record.Number, record.Kind == ContactKind.Person ? ContactService.LineBelow(record) : null, record.City }.Where(part => !string.IsNullOrWhiteSpace(part)));
        ChoiceBox.Set(_kind, ChoiceBox.Of(kind => kind == ContactKind.Person ? T("Person", "Person") : T("Firma", "Company"), ContactKind.Company, ContactKind.Person), input.Kind.ToString());
        _number.Text = record?.Number ?? "";
        _number.IsEnabled = record is not null;
        _numberField.Hint = record is null ? T("wird beim Speichern vergeben", "is given when you save") : null;
        _name.Text = input.Name;
        _addition.Text = input.Addition;
        ChoiceBox.Set(_salutation, Entries(ContactService.SalutationList), input.Salutation, "–", Lookups.LabelOf(ContactService.SalutationList, input.Salutation));
        _title.Text = input.Title;
        _firstName.Text = input.FirstName;
        _lastName.Text = input.LastName;
        _isCustomer.IsChecked = input.IsCustomer;
        _isSupplier.IsChecked = input.IsSupplier;
        ChoiceBox.Set(_status, ChoiceBox.Of<ContactStatus>(BizCells.StateOf, ContactStatus.Active, ContactStatus.Lead, ContactStatus.Inactive), input.Status.ToString(), labelOfUnknown: BizCells.StateOf(input.Status));
        ChoiceBox.Set(_group, Entries(ContactService.GroupList), input.Group, T("Keine Gruppe", "No group"), Lookups.LabelOf(ContactService.GroupList, input.Group));
        _email.Text = input.Email;
        _phone.Text = input.Phone;
        _mobile.Text = input.Mobile;
        _isBusiness.IsChecked = input.IsBusiness == true;
        _vatId.Text = input.VatId;
        _buyerReference.Text = input.BuyerReference;
        _invoiceEmail.Text = input.InvoiceEmail;
        _street.Text = input.Street;
        _postalCode.Text = input.PostalCode;
        _city.Text = input.City;
        ChoiceBox.Set(_country, Countries.All, input.Country, record is null ? CompanyDefault : "–");
        _customFields.Show(input.CustomFields);
        _isFollowing = false;
        ShowParts();
    }

    protected override Task<ContactDto> SendAsync(Guid? id, long revision)
    {
        var kind = ChoiceBox.ValueOf(_kind, ContactKind.Company);
        var isPerson = kind == ContactKind.Person;
        var before = Record is { } record ? ContactService.InputOf(record) : ContactService.New(kind);
        var input = before with
        {
            Number = Record?.Number,
            Kind = kind,
            Status = ChoiceBox.ValueOf(_status, ContactStatus.Active),
            IsCustomer = _isCustomer.IsChecked == true,
            IsSupplier = _isSupplier.IsChecked == true,
            Name = isPerson ? before.Name : TextIn(_name),
            Addition = isPerson ? before.Addition : TextIn(_addition),
            Salutation = isPerson ? ChoiceBox.KeyOf(_salutation) : before.Salutation,
            Title = isPerson ? TextIn(_title) : before.Title,
            FirstName = isPerson ? TextIn(_firstName) : before.FirstName,
            LastName = isPerson ? TextIn(_lastName) : before.LastName,
            Group = ChoiceBox.KeyOf(_group),
            Email = TextIn(_email),
            Phone = TextIn(_phone),
            Mobile = TextIn(_mobile),
            IsBusiness = _isBusiness.IsChecked == true,
            VatId = TextIn(_vatId),
            BuyerReference = TextIn(_buyerReference),
            InvoiceEmail = TextIn(_invoiceEmail),
            Street = TextIn(_street),
            PostalCode = TextIn(_postalCode),
            City = TextIn(_city),
            Country = ChoiceBox.KeyOf(_country),
            CustomFields = _customFields.Read(),
        };
        return ContactService.SaveAsync(id, input, revision, Attempt);
    }

    protected override (string Title, string Message) QuestionBeforeDeleting(ContactDto record) => ContactPages.QuestionBeforeDeleting(record);

    protected override Task<ContactDto?> DeleteAsync(ContactDto record, WriteAttempt attempt, Action<string> said)
    {
        said(ContactPages.LockedText);
        return ContactService.DeleteAsync(record.Id, record.Revision, attempt);
    }

    protected override void Refresh()
    {
        base.Refresh();
        Addresses?.Refresh(); // the frame asks once before the lists are made
        Persons?.Refresh();
        Notes?.Refresh();
        if (Documents is not null)
        {
            ShowDocuments();
        }
    }

    private MatTable<InvoiceListItem> DocumentTable()
    {
        var table = new MatTable<InvoiceListItem>(T("Belege", "Documents")) { MinHeight = 110, EmptyText = T("Noch keine Belege", "No documents yet") }
            .AddColumn(T("Nummer", "Number"), "2*", row => MatTable.TwoLineCell(DocumentService.NumberOf(row), string.Join(" · ", new[] { DocumentService.NameOf(row.TypeId, row.Kind), row.Subject }.Where(word => !string.IsNullOrWhiteSpace(word)))))
            .AddColumn(T("Datum", "Date"), "90", row => BizCells.Date(row.DocumentDate))
            .AddColumn(T("Brutto", "Gross"), "110", row => MatTable.NumberCell(DocumentKinds.Find(row.TypeId)?.HasPrices == false ? "–" : Formats.Money(row.GrossTotal, row.Currency), isStrong: true), alignRight: true)
            .AddColumn(T("Status", "Status"), "150", row => BizCells.InCell(DocumentParts.Pill(DocumentService.LookOf(row))));
        table.ItemActivated += (_, row) => DocumentPages.Open(this, row);
        return table;
    }

    /// <summary>The documents of the cache, and a new one for a customer the server knows.</summary>
    private void ShowDocuments()
    {
        var isCustomer = Record is { IsCustomer: true, Status: not ContactStatus.Locked } && IsAtHome;
        _documentTab.IsVisible = Record is not null && DocumentKinds.All.Any(type => type.IsReadable);
        if (Record is { } contact && IsAtHome)
        {
            Documents.SetItems(DocumentService.OfContact(contact.Id), row => row.Id);
        }

        foreach (var (type, button) in _documentButtons)
        {
            button.IsVisible = isCustomer && type.IsReadable && Session.Can(type.WriteRight);
            button.IsEnabled = SyncService.CanSaveDraft(type.Type);
        }
    }

    private static IEnumerable<ChoiceEntry> Entries(string list) => Lookups.List(list).Select(value => new ChoiceEntry(value.Key, value.Label));

    private static string CityOf(AddressDto address) => $"{address.PostalCode} {address.City}".Trim();

    private static string LineOf(AddressDto address) => string.Join(", ", new[] { address.Street, CityOf(address) }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>A new company is a business customer and a new person is none, until somebody says otherwise.</summary>
    private void FollowKind()
    {
        if (Record is null && !_isFollowing && !_isBusinessChosen)
        {
            _isFollowing = true;
            _isBusiness.IsChecked = ChoiceBox.ValueOf(_kind, ContactKind.Company) == ContactKind.Company;
            _isFollowing = false;
        }
    }

    /// <summary>The parts that belong to a company or a person, and those that only a saved contact has.</summary>
    private void ShowParts()
    {
        var isPerson = ChoiceBox.ValueOf(_kind, ContactKind.Company) == ContactKind.Person;
        _company.IsVisible = !isPerson;
        _person.IsVisible = isPerson;
        _business.IsVisible = _isBusiness.IsChecked == true;
        _personTab.IsVisible = Record is { Kind: ContactKind.Company } && !isPerson;
        _noteTab.IsVisible = _furtherAddresses.IsVisible = Record is not null;
        if (Tabs?.SelectedItem is TabItem { IsVisible: false })
        {
            Tabs.SelectedItem = _generalTab;
        }
    }

    private void Open(Control form) => Ui.MainOf(this)?.Show(ContactPages.Key, form);
}

/// <summary>
/// A part of a contact, which only the server knows (an address, a person). One that exists is asked for each time the page is seen: another window may have saved it while this one waited behind
/// "Zurück". Until that answer is here nothing can be saved, else an old state would take back what was changed there.
/// </summary>
internal abstract class ContactPartForm<TPart> : FormPage
    where TPart : class
{
    private readonly Func<Task<ServerAnswer<List<TPart>>>> _load;
    private readonly Func<TPart, Guid> _idOf;
    private readonly FreshAnswer? _answer; // null: a new one
    private bool _isRead; // what stands here is what the server has, but for what is typed
    private bool _isTold; // the bar says why nothing can be saved
    private bool _replaces; // the person wants the state of now in place of the input

    protected ContactPartForm(ContactDto contact, TPart? part, Func<Task<ServerAnswer<List<TPart>>>> load, Func<TPart, Guid> idOf)
        : base(ContactService.WriteRight)
    {
        (Contact, Part, _load, _idOf) = (contact, part, load, idOf);
        if (part is not null)
        {
            Ui.WhileShown(this, () => (_isRead, _replaces) = (false, false), () => { }, Refresh); // before the question: its answer may be there at once
            _answer = new FreshAnswer(this, LoadAsync);
        }
    }

    /// <summary>The part as the server had it; null: a new one.</summary>
    protected TPart? Part { get; private set; }

    protected ContactDto Contact { get; }

    public override PageSubject? Subject => new(ContactService.Type, Contact.Id);

    internal override bool IsLoading => base.IsLoading || _answer?.IsAsking == true;

    protected override bool IsThere => false; // it has no page of its own in the browser, and the list deletes it

    /// <summary>What the page says when the contact does not have it any more.</summary>
    protected abstract string GoneText { get; }

    /// <summary>Puts it into the fields.</summary>
    protected abstract void Fill(TPart? part);

    protected override void OnSaved(bool isUntouched) => Ui.MainOf(this)?.GoBack();

    protected override void Refresh()
    {
        base.Refresh();
        SaveButton.IsEnabled &= Part is null || _isRead;
    }

    /// <summary>The other window let the contact go.</summary>
    protected override void OnHoldChanged()
    {
        if (_answer is not null && !IsHeldElsewhere)
        {
            _isRead = false;
            _answer.Ask(isOther: true);
        }
    }

    protected override async Task ReloadAsync(ConflictException conflict)
    {
        if (_answer is null)
        {
            await base.ReloadAsync(conflict); // the first try of a new one did arrive
            return;
        }

        await ReplaceAsync();
    }

    /// <summary>The state of now takes the place of the input.</summary>
    private Task ReplaceAsync()
    {
        _replaces = true;
        return AskAgainAsync();
    }

    private Task AskAgainAsync()
    {
        _answer!.Ask(isOther: true);
        return Task.CompletedTask;
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var answer = await _load();
        ct.ThrowIfCancellationRequested();
        var replaces = _replaces;
        _replaces = false; // it was about this answer: what is typed after it stays
        if (IsBusy || !IsAtHome || answer.State == AnswerState.Outdated)
        {
            return;
        }

        if (answer.Value is not { } all)
        {
            if (!_isRead || replaces)
            {
                Tell(T("Der Server antwortet nicht, so lange lässt sich hier nichts speichern.", "The server does not answer, nothing can be saved here until it does."), AskAgainAsync);
            }
        }
        else if (all.Find(part => _idOf(part) == _idOf(Part!)) is not { } now)
        {
            _isRead = false;
            Untell();
            if (HasUnsavedInput)
            {
                Page.Message.Show(GoneText, MatInfoSeverity.Error);
            }
            else
            {
                BackFromGone();
            }
        }
        else if (!replaces && HasUnsavedInput && !now.Equals(Part))
        {
            Tell(T("Das wurde inzwischen geändert.", "This has been changed meanwhile."), ReplaceAsync);
        }
        else
        {
            if (replaces || !now.Equals(Part))
            {
                Fields.Clear();
                Part = now;
                Fill(now);
            }

            _isRead = true;
            Untell();
        }

        Refresh();
    }

    /// <summary>Why nothing can be saved, with "Neu laden".</summary>
    private void Tell(string text, Func<Task> reload)
    {
        (_isRead, _isTold) = (false, true);
        Conflict.Show(text, reload);
    }

    private void Untell()
    {
        if (_isTold)
        {
            _isTold = false;
            Conflict.Hide();
        }
    }
}

/// <summary>A further address of a contact.</summary>
internal sealed class AddressForm : ContactPartForm<AddressDto>
{
    private readonly ComboBox _kind;
    private readonly TextBox _name;
    private readonly TextBox _addition;
    private readonly TextBox _street;
    private readonly TextBox _postalCode;
    private readonly TextBox _city;
    private readonly ComboBox _country;
    private readonly ToggleSwitch _isDefault;

    public AddressForm(ContactDto contact, AddressDto? address)
        : base(contact, address, () => ContactService.AddressesAsync(contact.Id), known => known.Id)
    {
        _kind = Input(ChoiceBox.New());
        _name = Input(new TextBox());
        _addition = Input(new TextBox());
        _street = Input(new TextBox());
        _postalCode = Input(new TextBox());
        _city = Input(new TextBox());
        _country = Input(ChoiceBox.New());
        _isDefault = Input(new ToggleSwitch());
        Page.Title = address is null ? T("Neue Anschrift", "New address") : T("Anschrift", "Address");
        Page.Subtitle = contact.Name;
        Show(Rows(
            Fields.Add("kind", T("Art", "Type"), _kind),
            MatFormFields.Pair(Fields.Add("name", "Name", _name), Fields.Add("addition", T("Zusatz", "Addition"), _addition)),
            Fields.Add("street", T("Straße und Hausnummer", "Street and number"), _street),
            MatFormFields.Pair(Fields.Add("postalCode", T("PLZ", "Postal code"), _postalCode), Fields.Add("city", T("Ort *", "City *"), _city)),
            Fields.Add("country", T("Land", "Country"), _country),
            MatFormFields.SwitchRow(T("Standard für diese Art", "Default for this type"), null, _isDefault, isLast: true)));
        Fill(address);
    }

    internal TextBox CityBox => _city;

    internal TextBox StreetBox => _street;

    protected override string GoneText => T("Diese Anschrift gibt es nicht mehr.", "This address no longer exists.");

    protected override Task SaveAsync() => ContactService.SaveAddressAsync(Contact.Id, Part?.Id, new AddressInput
    {
        Kind = ChoiceBox.ValueOf(_kind, AddressKind.Billing), Name = TextIn(_name), Addition = TextIn(_addition), Street = TextIn(_street), PostalCode = TextIn(_postalCode), City = TextIn(_city),
        Country = ChoiceBox.KeyOf(_country), IsDefault = _isDefault.IsChecked == true,
    }, Part?.Revision, Attempt);

    protected override void Fill(AddressDto? address)
    {
        ChoiceBox.Set(_kind, ChoiceBox.Of<AddressKind>(BizCells.NameOf, AddressKind.Billing, AddressKind.Shipping, AddressKind.Other), (address?.Kind ?? AddressKind.Shipping).ToString());
        _name.Text = address?.Name;
        _addition.Text = address?.Addition;
        _street.Text = address?.Street;
        _postalCode.Text = address?.PostalCode;
        _city.Text = address?.City;
        ChoiceBox.Set(_country, Countries.All, address?.Country ?? Contact.Country ?? Lookups.NewContact?.Country, address is null ? CompanyDefault : "–");
        _isDefault.IsChecked = address?.IsDefault == true;
        MarkClean();
    }
}

/// <summary>What a person does in a company; the person is a contact of its own.</summary>
internal sealed class PersonForm : ContactPartForm<ContactLinkDto>
{
    private readonly ComboBox _person;
    private readonly TextBox _position;
    private readonly TextBox _department;
    private readonly TextBox _email;
    private readonly TextBox _phone;
    private readonly ToggleSwitch _isPrimary;

    /// <param name="company">The company.</param>
    /// <param name="link">What is to be changed; null: another person.</param>
    /// <param name="others">The people who are there already.</param>
    public PersonForm(ContactDto company, ContactLinkDto? link, IReadOnlyCollection<Guid> others)
        : base(company, link, () => ContactService.PersonsAsync(company.Id), known => known.PersonId)
    {
        _person = Input(ChoiceBox.New());
        _position = Input(new TextBox());
        _department = Input(new TextBox());
        _email = Input(new TextBox());
        _phone = Input(new TextBox());
        _isPrimary = Input(new ToggleSwitch());
        var people = ContactService.List(new ContactFilter(Kind: ContactKind.Person)).Where(person => person.Status != ContactStatus.Locked && !others.Contains(person.Id));
        ChoiceBox.Set(_person, people.Select(person => new ChoiceEntry(person.Id.ToString("D"), person.City is { Length: > 0 } city ? $"{person.Name}, {city}" : person.Name)), link?.PersonId.ToString("D"),
            labelOfUnknown: link?.PersonName);
        _person.IsEnabled = link is null;
        Page.Title = link?.PersonName ?? T("Person hinzufügen", "Add person");
        Page.Subtitle = company.Name;
        Show(Rows(
            Fields.Add("personId", T("Person *", "Person *"), _person, link is null ? T("Eine neue Person legst du zuerst als Kontakt an.", "Add a new person as a contact first.") : null),
            MatFormFields.Pair(Fields.Add("position", T("Funktion", "Position"), _position), Fields.Add("department", T("Abteilung", "Department"), _department)),
            MatFormFields.Pair(Fields.Add("email", T("E-Mail", "E-mail"), _email), Fields.Add("phone", T("Telefon", "Phone"), _phone)),
            MatFormFields.SwitchRow(T("Hauptansprechpartner", "Main contact person"), null, _isPrimary, isLast: true)));
        Fill(link);
    }

    internal ComboBox PersonChoice => _person;

    internal TextBox PositionBox => _position;

    internal TextBox EmailBox => _email;

    protected override string GoneText => T("Diese Person gehört nicht mehr dazu.", "This person is no longer part of it.");

    protected override Task SaveAsync() => ContactService.SavePersonAsync(Contact.Id, new LinkInput
    {
        PersonId = Guid.TryParse(ChoiceBox.KeyOf(_person), out var person) ? person : Guid.Empty, Position = TextIn(_position), Department = TextIn(_department), Email = TextIn(_email), Phone = TextIn(_phone),
        IsPrimary = _isPrimary.IsChecked == true,
    }, Attempt);

    protected override void Fill(ContactLinkDto? link)
    {
        (_position.Text, _department.Text, _email.Text, _phone.Text, _isPrimary.IsChecked) = (link?.Position, link?.Department, link?.Email, link?.Phone, link?.IsPrimary == true);
        MarkClean();
    }
}

/// <summary>A new note about a contact: what was said, and how.</summary>
internal sealed class NoteForm : FormPage
{
    private readonly ContactDto _contact;
    private readonly ComboBox _kind;
    private readonly TextBox _text;

    public NoteForm(ContactDto contact)
        : base(ContactService.WriteRight)
    {
        _contact = contact;
        _kind = Input(ChoiceBox.New());
        _text = Input(new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 160 });
        ChoiceBox.Set(_kind, ChoiceBox.Of<NoteKind>(BizCells.NameOf, NoteKind.Note, NoteKind.Call, NoteKind.Meeting, NoteKind.Mail), nameof(NoteKind.Note));
        Page.Title = T("Neue Notiz", "New note");
        Page.Subtitle = contact.Name;
        Show(Rows(Fields.Add("kind", T("Art", "Type"), _kind), Fields.Add("text", "Text *", _text)));
        MarkClean();
    }

    internal TextBox TextBox => _text;

    public override PageSubject? Subject => new(ContactService.Type, _contact.Id);

    protected override bool IsThere => false;

    protected override Task SaveAsync() => ContactService.AddNoteAsync(_contact.Id, new NoteInput { Kind = ChoiceBox.ValueOf(_kind, NoteKind.Note), Text = TextIn(_text) }, Attempt);

    protected override void OnSaved(bool isUntouched) => Ui.MainOf(this)?.GoBack();
}
