using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Items;
using MatBiz.Contracts.Purchasing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// A document of any type (<see cref="DocumentTypeInfo"/> says what differs): its lines to read, its head to type, its paper as the customer gets it, and what happened to it. A line has a page of its own
/// (<see cref="DocumentLineForm"/>); the head is saved before one is opened, so nothing typed is lost. A document that is final is shown and never changed. What can be done with it says the server
/// (DocumentForm.Actions.cs).
/// </summary>
internal sealed partial class DocumentForm : RecordForm<DocumentDto>, IScanTarget
{
    /// <summary>From this width of the page on the card of the customer stands beside the document.</summary>
    internal const double WidthForSide = 860;

    private const string CustomTerm = "custom";

    private readonly DocumentTypeInfo _type;
    private readonly Guid? _firstContact;
    private readonly Guid? _copyOf;
    private readonly RecordPicker _contact;
    private readonly AddressBox _billing;
    private readonly AddressBox _shipping;
    private readonly CalendarDatePicker _documentDate;
    private readonly CalendarDatePicker _supplyDate;
    private readonly CalendarDatePicker _supplyDateTo;
    private readonly CalendarDatePicker _validUntil;
    private readonly CalendarDatePicker _dueDate;
    private readonly CalendarDatePicker _deliveryDate;
    private readonly ComboBox _taxCase;
    private readonly TextBox _exemption;
    private readonly MatFormField _exemptionField;
    private readonly ComboBox _term = ChoiceBox.New();
    private readonly TextBox _termDays;
    private readonly TextBox _cashPercent;
    private readonly TextBox _cashDays;
    private readonly StackPanel _ownTerm;
    private readonly TextBox _discountPercent;
    private readonly TextBox _discountAmount;
    private readonly TextBox _discountLabel;
    private readonly TextBox _reference;
    private readonly TextBox _supplierReference = new();
    private readonly TextBox _customerAccount = new();
    private readonly TextBox _deliveryAddress = new();
    private readonly TextBox _subject;
    private readonly TextBox _intro;
    private readonly TextBox _closing;
    private readonly ComboBox _format;
    private readonly TextBox _buyerReference;
    private readonly MatFormField _buyerReferenceField;
    private readonly ComboBox _priceMode;
    private readonly TextBlock _lineCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
    private readonly StackPanel _scanHint = new()
    {
        Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
        Children = { new BarcodeIcon(), Ui.Text(T("Scanner bereit", "Scanner ready"), "MatText.Muted") },
    };
    private readonly ScanQueue _scans;
    private readonly ContentControl _pill = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TabItem _lineTab = new() { Header = T("Positionen", "Lines") };
    private readonly TabItem _headTab = new() { Header = T("Kopf", "Head") };
    private readonly TabItem _deliveryTab = new() { Header = T("Lieferung", "Delivery") };
    private readonly TabItem _previewTab = new() { Header = T("Vorschau", "Preview") };
    private readonly TabItem _receiptTab = new() { Header = T("Wareneingang", "Goods receipt") };
    private readonly TabItem _historyTab = new() { Header = T("Verlauf", "History") };
    private readonly TextBlock _previewNote = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
    private readonly StackPanel _history = new() { Spacing = 10 };
    private readonly DocumentSide _side;
    private readonly FreshAnswer _answer;
    private readonly WaitingDraftBar _waiting = new();
    private DocumentInput _base = new();
    private Guid? _missingFor; // the waiting version the empty page speaks of; decided since, the page says something else
    private OutboxEntry? _askedAbout; // what waited when the question before deleting came
    private DocumentInput? _start;
    private IReadOnlyList<PaymentTermDto>? _terms;
    private DocumentChainDto? _chain;
    private Task _taking = Task.CompletedTask; // what the chosen customer brings
    private Task<bool> _pricing = Task.FromResult(true); // the prices the other way; false: they stayed as they were
    private long _asked; // counts the questions about the customer: only the answer to the last one counts
    private long _pricesAsked;
    private (Guid Contact, DocumentInput Before)? _open; // the customer whose answer is missing, and the document when it was chosen
    private string? _refusal;
    private string? _keptPrices; // to be said once the document is saved
    private bool _isFilling = true;
    private bool _isAnswered;
    private bool _wantsFocus;
    private int _papers; // so many answers for the preview are on their way
    private bool _isPaperAway; // nobody answered: it is asked for again as soon as the server is there
    private Guid? _savedLine; // the page of a line saved it: it is chosen as soon as the document that has it is shown
    private long _shownPaper = -1;

    /// <param name="type">The type of the document.</param>
    /// <param name="id">The document; null: a new one.</param>
    /// <param name="contact">Whom a new one is for.</param>
    /// <param name="copyOf">The document whose words and lines a new one starts with.</param>
    /// <param name="isPreview">It opens at the preview.</param>
    public DocumentForm(string type, Guid? id, Guid? contact = null, Guid? copyOf = null, bool isPreview = false)
        : base(DocumentKinds.Of(type).WriteRight, DocumentKinds.Of(type).DeleteRight)
    {
        (_type, _firstContact, _copyOf) = (DocumentKinds.Of(type), contact, copyOf);
        _contact = Input(new RecordPicker(FindContacts, T("Name oder Nummer", "Name or number")));
        (_billing, _shipping) = (new AddressBox(Fields, "billingAddress", _headTab), new AddressBox(Fields, "shippingAddress", _type.DeliveryDateField is null ? _headTab : _deliveryTab));
        foreach (var input in _billing.Inputs.Concat(_shipping.Inputs))
        {
            Input(input);
        }

        (_documentDate, _supplyDate, _supplyDateTo) = (Input(DateInput.New()), Input(DateInput.New()), Input(DateInput.New()));
        (_validUntil, _dueDate, _deliveryDate) = (Input(DateInput.New()), Input(DateInput.New()), Input(DateInput.New()));
        (_taxCase, _format, _priceMode) = (Input(ChoiceBox.New()), Input(ChoiceBox.New()), Input(new ComboBox { MinWidth = 110 }));
        (_termDays, _cashPercent, _cashDays) = (Input(new TextBox()), Input(new TextBox()), Input(new TextBox()));
        (_discountPercent, _discountAmount, _discountLabel) = (Input(new TextBox()), Input(new TextBox()), Input(new TextBox()));
        (_reference, _subject, _exemption, _buyerReference) = (Input(new TextBox()), Input(new TextBox()), Input(new TextBox()), Input(new TextBox()));
        (_intro, _closing) = (Input(LongText()), Input(LongText()));
        foreach (var input in _type.IsPurchase ? new[] { _supplierReference, _customerAccount, _deliveryAddress } : [])
        {
            Input(input);
        }

        Lines = new DocumentLines
        {
            New = kind => _ = OpenLineAsync(null, kind),
            Open = row => _ = OpenLineAsync(row.Id, row.Line.Kind),
            Move = MoveLine,
            Remove = RemoveLine,
        };
        Input(Lines, () => string.Join('|', (_base.Lines ?? []).Select(line => $"{line.Id:N}{line.UnitPrice}")));

        _scans = new ScanQueue(AddScannedAsync, Page);
        _lineTab.Content = LineTab();
        _exemptionField = Fields.Add("exemptionReason", T("Grund der Befreiung *", "Reason for the exemption *"), _exemption, tab: _headTab);
        _buyerReferenceField = Fields.Add("buyerReference", T("Leitweg-ID", "Buyer reference"), _buyerReference, tab: _headTab);
        _ownTerm = new StackPanel
        {
            Children =
            {
                Fields.Add("paymentTermDays", T("Zahlungsziel in Tagen", "Payment term in days"), _termDays, tab: _headTab),
                MatFormFields.Pair(Fields.Add("cashDiscountPercent", T("Skonto in %", "Cash discount in %"), _cashPercent, tab: _headTab),
                    Fields.Add("cashDiscountDays", T("Skonto bei Zahlung in Tagen", "Cash discount if paid within days"), _cashDays, tab: _headTab)),
            },
        };
        _headTab.Content = HeadTab();
        _deliveryTab.IsVisible = _type.DeliveryDateField is not null;
        if (_type.IsPurchase)
        {
            _deliveryTab.Content = Rows(MatFormFields.Pair(Fields.Add("expectedDate", T("Erwartet am", "Expected on"), _deliveryDate, tab: _deliveryTab),
                    Fields.Add("supplierReference", T("Nummer beim Lieferanten", "The supplier’s number"), _supplierReference, T("seine Auftragsnummer", "of its order confirmation"), _deliveryTab)),
                Fields.Add("deliveryAddress", T("Lieferadresse", "Delivery address"), _deliveryAddress, T("leer: an die Firma", "empty: to the company"), _deliveryTab),
                Fields.Add("customerAccount", T("Unsere Kundennummer", "Our customer number"), _customerAccount, tab: _deliveryTab));
            Receipts = ReceiptParts.List(ct => AtHome(token => PurchasingService.ReceiptsAsync(Record!.Id, token))(ct));
            _receiptTab.Content = Rows(Receipts);
        }
        else if (_deliveryTab.IsVisible) // else the address stands in the head
        {
            _deliveryTab.Content = Rows(Fields.Add("deliveryDate", T("Lieferung bis", "Delivery by"), _deliveryDate, tab: _deliveryTab),
                MatFormFields.Section(T("Lieferanschrift", "Delivery address")), _shipping);
        }

        _previewTab.Content = PreviewTab();
        _historyTab.Content = Rows(_history);
        Tabs = new TabControl { Items = { _lineTab, _headTab, _deliveryTab, _previewTab, _historyTab } };
        if (_type.IsPurchase)
        {
            Tabs.Items.Insert(3, _receiptTab);
        }

        Tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == Tabs)
            {
                ShowPaper();
            }
        };
        Tabs.SelectedItem = isPreview ? _previewTab : id is null && contact is null && copyOf is null ? _headTab : _lineTab;

        _side = new DocumentSide(OpenContact, step => Ui.MainOf(this)?.OpenRecord(step.Type, step.Id));
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        content.Children.Add(Ui.Cell(Tabs, 0, 0));
        content.Children.Add(Ui.Cell(_side, 0, 1));
        content.SizeChanged += (_, e) => _side.IsVisible = e.NewSize.Width >= WidthForSide;
        Page.AddHeaderButton(_pill);

        _contact.ChosenChanged += (_, _) => _taking = TakeContactAsync();
        _priceMode.SelectionChanged += (_, _) => FollowPriceMode();
        _term.SelectionChanged += (_, _) => FollowTerm();
        foreach (var choice in new[] { _taxCase, _format })
        {
            choice.SelectionChanged += (_, _) => Calculate();
        }

        foreach (var box in new[] { _discountPercent, _discountAmount, _cashPercent, _cashDays })
        {
            box.TextChanged += (_, _) => Calculate();
        }

        foreach (var date in new[] { _documentDate, _supplyDate })
        {
            date.SelectedDateChanged += (_, _) => Calculate();
        }

        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Load(id, new DockPanel { Children = { Ui.Docked(_waiting, Dock.Top), content } });
        _answer = new FreshAnswer(this, LoadAsync);
    }

    internal override bool IsLoading => base.IsLoading || _scans.IsRunning || _answer.IsAsking || !_taking.IsCompleted || !_pricing.IsCompleted || _papers > 0 || Receipts?.IsLoading == true;

    internal TabControl Tabs { get; }

    internal DocumentLines Lines { get; }

    /// <summary>What came in for an order to a supplier; null: it is none.</summary>
    internal PartList<Contracts.Purchasing.ReceiptDto>? Receipts { get; }

    internal CalendarDatePicker DeliveryDateBox => _deliveryDate;

    internal TextBox SupplierReferenceBox => _supplierReference;

    internal TotalsBox Totals { get; } = new() { MinWidth = 300 };

    internal PaperView Paper { get; } = new();

    internal DocumentSide Side => _side;

    internal RecordPicker ContactPicker => _contact;

    internal TextBox SubjectBox => _subject;

    internal TextBox ClosingBox => _closing;

    internal TextBox DiscountBox => _discountPercent;

    internal TextBox IntroBox => _intro;

    internal TextBox BuyerReferenceBox => _buyerReference;

    internal TextBox TermDaysBox => _termDays;

    internal CalendarDatePicker DueBox => _dueDate;

    /// <summary>What stands beside the buttons of the preview (tests).</summary>
    internal string PreviewNote => _previewNote.Text ?? "";

    internal ComboBox PriceModeChoice => _priceMode;

    internal ComboBox TaxChoice => _taxCase;

    internal ComboBox TermChoice => _term;

    internal AddressBox BillingAddress => _billing;

    internal CalendarDatePicker DateBox => _documentDate;

    /// <summary>"Scanner bereit" stands above the lines (tests).</summary>
    internal bool IsReadyToScan => _scanHint.IsVisible;

    internal DocumentDto? Document => Record;

    /// <summary>What it says about a draft that waits here.</summary>
    internal WaitingDraftBar WaitingBar => _waiting;

    /// <summary>The words of the person when the server has the document no more; null: it has it, or nothing of theirs waits.</summary>
    private OutboxEntry? Deleted => IsAtHome && RecordId is { } id && Outbox.EntryOf(id) is { IsGone: true } entry ? entry : null;

    protected override string RecordType => _type.Type;

    protected override string MissingText => _isAnswered || Deleted is not null ? T("Dieser Beleg ist nicht hier", "This document is not here") : T("Wird geladen …", "Loading …");

    protected override string MissingReason => Deleted is not null ? T("Er ist am Server gelöscht, deine Fassung wartet unter „Nicht übertragen“.", "It was deleted at the server, your version is waiting under “Not transferred”.")
        : !_isAnswered ? "" : SyncService.Status.CanWrite ? T("Er ist gelöscht.", "It is deleted.")
        : T("Zum ersten Öffnen braucht dieser Computer den Server.", "This computer needs the server to open it for the first time.");

    protected override Button? MissingAction
    {
        get
        {
            if (Deleted is not { } entry)
            {
                return null;
            }

            var button = Ui.Button("columns", T("Vergleichen", "Compare"));
            button.Click += (_, _) => Ui.MainOf(this)?.ShowOutbox(entry.Id);
            return button;
        }
    }

    protected override string? WebUrl => Record is { } document && Waiting is not { Operation: OutboxOperation.Create } ? DocumentService.WebUrlOf(document.TypeId, document.Id) : null;

    /// <summary>The draft waits here for the server, or the server did not take it; null: it is a document like any other.</summary>
    private OutboxEntry? Waiting => IsAtHome && Record is { } record ? Outbox.ShownOf(record.Id) : null;

    protected override bool CanWait => SyncService.CanSaveDraft(_type.Type) && IsDraft && (Record is not { } record || Outbox.EntryOf(record.Id) is not { State: OutboxState.Conflict });

    protected override string WaitingText => Waiting is null ? base.WaitingText : ""; // the bar of the draft says more

    protected override bool CanDelete => Waiting is { } entry ? entry.Operation == OutboxOperation.Create && !Outbox.IsOnTheWay(entry) : base.CanDelete;

    protected override string? ReasonNotToSave => Waiting is { State: OutboxState.Sent } ? Outbox.IsSent
        : Record is null or { Phase: DocumentPhase.Draft } ? null
        : Record.TypeId == DocumentKinds.Invoice && Record.Phase == DocumentPhase.Issued
            ? T("Der Beleg ist festgeschrieben, korrigiert wird mit einer Gutschrift.", "The document is final, corrections are made with a credit note.")
            : T("Der Beleg ist festgeschrieben.", "The document is final.");

    private bool IsDraft => Record is null or { Phase: DocumentPhase.Draft };

    /// <summary>It takes another document back: its customer, its prices and its taxes are those of the original, and the server keeps them.</summary>
    private bool IsCounter => Record is { Kind: not DocumentKind.Regular };

    private string? Currency => _base.Currency ?? Record?.Currency ?? Session.Company?.Currency;

    /// <summary>In the lines the keyboard goes on at the chosen one, elsewhere at the first field.</summary>
    public override void TakeFocus(NavigationMethod method)
    {
        if (IsNew && _start is null)
        {
            _wantsFocus = true; // the fields wait for what the server fills in
        }
        else if (Tabs.SelectedItem == _lineTab)
        {
            Lines.TakeFocus(method);
        }
        else if (Tabs.SelectedItem == _headTab && _contact is { IsEffectivelyEnabled: true })
        {
            _contact.Focus(method);
        }
        else
        {
            base.TakeFocus(method);
        }
    }

    protected override (Guid Id, long Revision) StateOf(DocumentDto record) => (record.Id, record.Revision);

    protected override DocumentDto? Find(Guid id) => DocumentService.Find(id, _type.Type);

    protected override void Fill(DocumentDto? record)
    {
        var isFirstTime = record is not null && _base.Id is null && _start is not null;
        _base = record is null ? _start ?? new DocumentInput { DocumentDate = AppClock.Today } : DocumentService.InputOf(record);
        ShowHead(record);
        Put(_base);
        Tabs.IsEnabled = record is not null || _start is not null;
        ShowTabs();
        _receiptTab.IsVisible = _type.IsPurchase && PurchasingService.CanReceive && record is { Phase: not DocumentPhase.Draft };
        SetReadOnly(!IsDraft, Lines); // the lines can always be read and opened, they know themselves what can be changed
        if (IsDraft)
        {
            foreach (var control in new Control[] { _contact, _taxCase, _priceMode, _term, _format, _supplyDate, _supplyDateTo }.Concat(_billing.Inputs).Concat(_shipping.Inputs).Where(control => control is not TextBox))
            {
                control.IsEnabled = !IsCounter;
            }

            foreach (var box in new[] { _exemption, _termDays, _cashPercent, _cashDays, _discountPercent, _discountAmount, _discountLabel, _buyerReference }.Concat(_billing.Inputs.Concat(_shipping.Inputs).OfType<TextBox>()))
            {
                box.IsReadOnly = IsCounter;
            }
        }

        _term.IsEnabled = IsDraft && !IsCounter;
        ShowSide();
        ShowActions();
        if (isFirstTime && _base.Lines.Count == 0)
        {
            Tabs.SelectedItem = _lineTab; // the head is there, now its lines
            Ui.Post(() => // the field that had the keyboard is gone with its tab
            {
                if (IsEffectivelyVisible && Ui.MainOf(this)?.CurrentPage == this)
                {
                    TakeFocus(NavigationMethod.Unspecified);
                }
            });
        }

        ShowPaper();
    }

    /// <summary>Title and state: they follow the record also while somebody types.</summary>
    private void ShowHead(DocumentDto? record)
    {
        Page.Title = record is null ? (RecordId is null ? _type.NewText?.Invoke() : null) ?? _type.Name() : $"{DocumentService.NameOf(record.TypeId, record.Kind)} {record.Number ?? (Waiting is { Operation: OutboxOperation.Create } waiting ? $"({DocumentService.NameOf(waiting)})" : T("(Entwurf)", "(draft)"))}";
        Page.Subtitle = record is null ? null : string.Join(" · ", new[]
        {
            record.Contact?.Name is { Length: > 0 } name ? F("an {0}", "to {0}", name) : null,
            F("vom {0}", "of {0}", Formats.Date(record.DocumentDate)),
            DocumentService.DeliveryDateOf(_type.Type, record.Fields) is not { } delivery ? null : _type.IsPurchase ? F("erwartet am {0}", "expected on {0}", Formats.Date(delivery)) : F("Lieferung bis {0}", "delivery by {0}", Formats.Date(delivery)),
            record.DueDate is { } due && _type.HasDueDate ? F("fällig am {0}", "due {0}", Formats.Date(due)) : null,
            record.ValidUntil is { } until && _type.HasValidUntil ? F("gültig bis {0}", "valid until {0}", Formats.Date(until)) : null,
        }.OfType<string>());
        _pill.Content = record is null ? null : DocumentParts.Pill(DocumentService.RowOf(record.Id) is { } row ? DocumentService.LookOf(row)
            : DocumentService.LookOf(record.TypeId, record.State, record.StateLabel, record.LastSentDate is not null), isLarge: true);
    }

    /// <summary>The server draws the preview, so a draft it does not have yet has none.</summary>
    private void ShowTabs()
    {
        _historyTab.IsVisible = Record is not null;
        _previewTab.IsVisible = Record is not null && Waiting is null;
        if (Tabs.SelectedItem == _previewTab && !_previewTab.IsVisible && Record is not null)
        {
            Tabs.SelectedItem = _lineTab;
        }
    }

    /// <summary>The draft arrived while somebody typed on: it is an ordinary one now, and what is typed goes onto it. When somebody else changed it there since, saving says so.</summary>
    protected override void FollowBehindInput(DocumentDto? now)
    {
        if (now is not null && Record is { } shown && Outbox.HasBecome(shown, now))
        {
            Renew(now);
            ShowHead(now);
            ShowSide();
        }
    }

    protected override async Task<bool> SettleInputAsync()
    {
        var wasConverting = !_pricing.IsCompleted;
        _contact.Settle();
        await AnsweredAsync();
        if (_refusal is not null)
        {
            _taking = TakeContactAsync(); // the server did not answer then, now it may
            await AnsweredAsync();
        }

        return !wasConverting || await _pricing;

        async Task AnsweredAsync()
        {
            while (!_taking.IsCompleted || !_pricing.IsCompleted) // another customer may be chosen meanwhile
            {
                await Task.WhenAll(_taking, _pricing);
            }
        }
    }

    protected override void SaySaved()
    {
        if (_keptPrices is { } kept)
        {
            _keptPrices = null;
            Page.Message.Show(kept, MatInfoSeverity.Warning);
            return;
        }

        if (Waiting is not null)
        {
            Page.Message.Show(T("Auf diesem Computer gespeichert.", "Saved on this computer."), MatInfoSeverity.Success);
            return;
        }

        base.SaySaved();
    }

    protected override async Task<DocumentDto> SendAsync(Guid? id, long revision)
    {
        if (_refusal is { } refusal)
        {
            throw new BusinessException(refusal, "contactId");
        }

        if (id is null && _start is null)
        {
            throw new BusinessException(ApiErrors.Offline);
        }

        if (_contact.ChosenId is null && !string.IsNullOrWhiteSpace(_contact.Text) && _contact.Text != _base.Contact?.Name)
        {
            throw new BusinessException(_type.IsPurchase ? T("Wähle den Lieferanten aus der Liste.", "Choose the supplier from the list.") : T("Wähle den Kunden aus der Liste.", "Choose the customer from the list."), "contactId");
        }

        return await DocumentService.SaveDraftAsync(_type.Type, id, Read(isExact: true), revision, Attempt, Record);
    }

    protected override (string Title, string Message) QuestionBeforeDeleting(DocumentDto record)
    {
        _askedAbout = Waiting; // the draft may arrive while the question stands there
        return (T("Entwurf löschen?", "Delete the draft?"), Waiting is { } entry ? entry.State == OutboxState.Sent ? T("Vielleicht ist er schon am Server angekommen, dann bleibt er dort.", "It may have arrived at the server already, then it stays there.")
                : T("Er steht nur auf diesem Computer und ist danach weg.", "It is only on this computer and is gone after that.")
            : record.Number is { } number ? F("Die Nummer {0} wird nicht wieder vergeben.", "The number {0} is not given out again.", number)
            : T("Der Entwurf hat noch keine Nummer und fehlt danach nirgends.", "The draft has no number yet and leaves no gap."));
    }

    protected override async Task<DocumentDto?> DeleteAsync(DocumentDto record, WriteAttempt attempt, Action<string> said)
    {
        if (_askedAbout is not { Operation: OutboxOperation.Create } entry)
        {
            return await DocumentService.DeleteDraftAsync(_type.Type, record.Id, record.Revision, attempt);
        }

        await Outbox.DiscardAsync(entry);
        return null;
    }

    protected override void Refresh()
    {
        base.Refresh();
        SaveButton.IsVisible = SaveButton.IsVisible && IsDraft;
        DeleteButton.IsVisible = DeleteButton.IsVisible && IsDraft;
        if (_side is not null) // the frame asks once before the parts are made
        {
            if (Record is null && RecordId is not null && Deleted?.Id != _missingFor)
            {
                _missingFor = Deleted?.Id; // first of all: what comes now refreshes the page again
                ShowAgain();
                return;
            }

            _waiting.Show(IsAtHome && Record is { } record ? Outbox.EntryOf(record.Id) : null);
            ShowTabs();
            Calculate();
            ShowActions(); // the person may have other rights by now
            RefreshActions();
            AskPaperAgain();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- the tabs

    private static TextBox LongText() => new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 200 };

    private static string NumberOf(decimal value) => value == 0 ? "" : Formats.Number(value);

    private IEnumerable<PickEntry> FindContacts(string search) => ContactService.List()
        .Where(contact => (_type.IsPurchase ? contact.IsSupplier : contact.IsCustomer) && contact.Status != Contracts.Contacts.ContactStatus.Locked && ContactService.Matches(contact, search))
        .Select(contact => new PickEntry(contact.Id, contact.Name, string.Join(" · ", new[] { contact.Number, contact.City }.Where(word => !string.IsNullOrWhiteSpace(word)))));

    private ScrollViewer LineTab()
    {
        Avalonia.Automation.AutomationProperties.SetName(_priceMode, T("Preise", "Prices"));
        ToolTip.SetTip(_priceMode, T("Preise netto oder brutto", "Prices net or gross"));
        var above = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        ToolTip.SetTip(_scanHint, T("Ein gescannter Artikel kommt in die Positionen.", "A scanned item goes into the lines."));
        above.Children.Add(Ui.Cell(_lineCount, 0, 0));
        above.Children.Add(Ui.Cell(_scanHint, 0, 1));
        above.Children.Add(Ui.Cell(_priceMode, 0, 2));
        var below = new Grid { ColumnDefinitions = new ColumnDefinitions("*,24,Auto"), Margin = new Thickness(0, 18, 0, 0) };
        var closing = Fields.Add("closingText", T("Bemerkung auf dem Beleg", "Note on the document"), _closing, tab: _lineTab);
        closing.VerticalAlignment = VerticalAlignment.Top;
        Totals.VerticalAlignment = VerticalAlignment.Top;
        below.Children.Add(Ui.Cell(closing, 0, 0));
        below.Children.Add(Ui.Cell(Totals, 0, 2));
        return new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = new StackPanel { Margin = new Thickness(0, 0, 16, 0), Children = { above, Lines, below } } };
    }

    private ScrollViewer HeadTab()
    {
        var rows = new List<Control>
        {
            Fields.Add("contactId", _type.PartnerName, _contact, tab: _headTab),
            Fields.Add("subject", T("Betreff", "Subject"), _subject, tab: _headTab),
        };
        var dates = new List<Control> { Fields.Add("documentDate", T("Belegdatum", "Document date"), _documentDate, tab: _headTab) };
        void Date(bool isThere, string field, string label, CalendarDatePicker date, string? hint = null)
        {
            if (isThere)
            {
                dates.Add(Fields.Add(field, label, date, hint, _headTab));
            }
        }

        Date(_type.HasDueDate, "dueDate", T("Fällig am", "Due on"), _dueDate, T("leer: aus der Zahlungsbedingung", "empty: from the payment term"));
        Date(_type.HasValidUntil, "validUntil", T("Gültig bis", "Valid until"), _validUntil);
        Date(_type.HasSupplyDate, "supplyDate", T("Leistung am oder ab", "Supplied on or from"), _supplyDate, T("leer: am Belegdatum", "empty: on the document date"));
        Date(_type.HasSupplyDate, "supplyDateTo", T("Leistung bis", "Supplied until"), _supplyDateTo);
        dates.Add(Fields.Add("reference", _type.IsPurchase ? T("Referenz", "Reference") : T("Bestellnummer des Kunden", "The customer’s order number"), _reference, tab: _headTab));
        for (var index = 0; index < dates.Count; index += 2)
        {
            rows.Add(index + 1 < dates.Count ? MatFormFields.Pair(dates[index], dates[index + 1]) : dates[index]);
        }

        rows.Add(MatFormFields.Section(_type.IsPurchase ? T("Anschrift des Lieferanten", "Address of the supplier") : T("Rechnungsanschrift", "Billing address")));
        rows.Add(_billing);
        if (_type.DeliveryDateField is null)
        {
            rows.Add(MatFormFields.Section(T("Lieferanschrift, wenn sie anders ist", "Delivery address, if it differs")));
            rows.Add(_shipping);
        }

        rows.Add(MatFormFields.Section(T("Steuer und Zahlung", "Tax and payment")));
        rows.Add(MatFormFields.Pair(Fields.Add("taxCase", T("Steuerfall", "Tax case"), _taxCase, tab: _headTab), Fields.Add("paymentTerm", T("Zahlungsbedingung", "Payment term"), _term, tab: _headTab)));
        rows.Add(_exemptionField);
        rows.Add(_ownTerm);
        rows.Add(MatFormFields.Pair(Fields.Add("discountPercent", T("Rabatt in %", "Discount in %"), _discountPercent, tab: _headTab), Fields.Add("discountAmount", T("oder als Betrag", "or as an amount"), _discountAmount, tab: _headTab)));
        rows.Add(Fields.Add("discountLabel", T("Bezeichnung des Rabatts", "Name of the discount"), _discountLabel, tab: _headTab));
        if (_type.HasEInvoice)
        {
            rows.Add(MatFormFields.Pair(Fields.Add("eInvoiceFormat", T("E-Rechnung", "E-invoice"), _format, tab: _headTab), _buyerReferenceField));
        }

        rows.Add(MatFormFields.Section(T("Text über den Positionen", "Text above the lines")));
        rows.Add(Fields.Add("introText", T("Einleitung", "Introduction"), _intro, tab: _headTab));
        return Rows([.. rows]);
    }

    // ---------------------------------------------------------------------------------------------------------------- the input

    /// <summary>Everything the document holds into the fields.</summary>
    private void Put(DocumentInput input)
    {
        _isFilling = true;
        _base = input;
        (_refusal, _open) = (null, null);
        _asked++; // an answer that is still on its way was for the document from before
        _pricesAsked++;
        _contact.Set(input.ContactId, input.Contact?.Name);
        _billing.Show(input.BillingAddress);
        _shipping.Show(input.ShippingAddress);
        foreach (var (picker, day) in new[] { (_documentDate, input.DocumentDate), (_supplyDate, input.SupplyDate), (_supplyDateTo, input.SupplyDateTo), (_validUntil, input.ValidUntil), (_dueDate, input.DueDate),
            (_deliveryDate, DocumentService.DeliveryDateOf(_type.Type, input.Fields)) })
        {
            picker.SelectedDate = day?.ToDateTime(TimeOnly.MinValue);
        }

        ShowTaxCase(input);
        _exemption.Text = input.ExemptionReason;
        (_termDays.Text, _cashPercent.Text, _cashDays.Text) = (Formats.Number(input.PaymentTermDays), NumberOf(input.CashDiscountPercent), NumberOf(input.CashDiscountDays));
        (_discountPercent.Text, _discountAmount.Text, _discountLabel.Text) = (NumberOf(input.DiscountPercent ?? 0), input.DiscountAmount is { } amount and not 0 ? Formats.Number(amount, 2) : "", input.DiscountLabel);
        (_reference.Text, _subject.Text, _intro.Text, _closing.Text, _buyerReference.Text) = (input.Reference, input.Subject, input.IntroText, input.ClosingText, input.BuyerReference);
        (_supplierReference.Text, _customerAccount.Text, _deliveryAddress.Text) = (DocumentService.TextOf(input.Fields, PurchasingDocuments.SupplierReference), DocumentService.TextOf(input.Fields, PurchasingDocuments.CustomerAccount),
            DocumentService.TextOf(input.Fields, PurchasingDocuments.DeliveryAddress));
        ShowFormat(input);
        ChoiceBox.Set(_priceMode, ChoiceBox.Of(mode => mode == PriceMode.Gross ? T("Brutto", "Gross") : T("Netto", "Net"), PriceMode.Net, PriceMode.Gross), input.PriceMode.ToString());
        ShowTerms();
        _isFilling = false;
        Calculate();
    }

    private void ShowTaxCase(DocumentInput input) => ChoiceBox.Set(_taxCase, DocumentService.TaxCases(input.TaxCase, isPurchase: _type.IsPurchase).Select(taxCase => new ChoiceEntry(taxCase.Key, taxCase.Name)), input.TaxCase,
        input.TaxCase is null ? _type.IsPurchase ? T("Wie beim Lieferanten üblich", "As usual for the supplier") : T("Wie beim Kunden üblich", "As usual for the customer") : null);

    private void ShowFormat(DocumentInput input) => ChoiceBox.Set(_format, ChoiceBox.Of(format => format == EInvoiceFormat.None ? T("Keine", "None") : DocumentParts.NameOf(format), EInvoiceFormat.None, EInvoiceFormat.Zugferd, EInvoiceFormat.XRechnung),
        input.EInvoiceFormat?.ToString(), input.EInvoiceFormat is null ? CompanyDefault : null);

    /// <summary>
    /// What a customer brings into the fields it is about, and only where something else stands now: a field somebody types in is not written, so nothing is trimmed and the caret stays.
    /// </summary>
    private void PutContact(DocumentInput input, DocumentInput shown)
    {
        _isFilling = true;
        _base = input;
        _billing.Take(input.BillingAddress);
        _shipping.Take(input.ShippingAddress);
        if (input.DueDate != shown.DueDate)
        {
            _dueDate.SelectedDate = input.DueDate?.ToDateTime(TimeOnly.MinValue);
        }

        if (input.TaxCase != shown.TaxCase)
        {
            ShowTaxCase(input);
        }

        if (input.EInvoiceFormat != shown.EInvoiceFormat)
        {
            ShowFormat(input);
        }

        if (input.ExemptionReason != shown.ExemptionReason)
        {
            _exemption.Text = input.ExemptionReason;
        }

        if (input.BuyerReference != shown.BuyerReference)
        {
            _buyerReference.Text = input.BuyerReference;
        }

        if (DocumentTerms.Of(input) != DocumentTerms.Of(shown))
        {
            (_termDays.Text, _cashPercent.Text, _cashDays.Text) = (Formats.Number(input.PaymentTermDays), NumberOf(input.CashDiscountPercent), NumberOf(input.CashDiscountDays));
            ShowTerms();
        }

        _isFilling = false;
        Calculate();
    }

    /// <summary>The document as it stands in the fields. <paramref name="isExact"/>: for saving, what is no number or no day is an error; else what can be read counts, for the sums while somebody types.</summary>
    private DocumentInput Read(bool isExact)
    {
        decimal? Number(TextBox box, string field) => isExact ? NumberIn(box, field) : Formats.ReadNumber(box.Text);
        DateOnly? Day(CalendarDatePicker picker, string field) => isExact ? DateInput.Read(picker, field) : DateInput.Peek(picker);
        int Days(TextBox box, string field) => Number(box, field) switch
        {
            null => 0,
            { } days when days == decimal.Truncate(days) && Math.Abs(days) < 100_000 => (int)days,
            _ => isExact ? throw new BusinessException(T("Gib eine Zahl von Tagen ein.", "Enter a number of days."), field) : 0,
        };
        var read = _base with
        {
            DocumentDate = Day(_documentDate, "documentDate") ?? _base.DocumentDate,
            SupplyDate = _type.HasSupplyDate ? Day(_supplyDate, "supplyDate") : _base.SupplyDate,
            SupplyDateTo = _type.HasSupplyDate ? Day(_supplyDateTo, "supplyDateTo") : _base.SupplyDateTo,
            ValidUntil = _type.HasValidUntil ? Day(_validUntil, "validUntil") : _base.ValidUntil,
            DueDate = _type.HasDueDate ? Day(_dueDate, "dueDate") : _base.DueDate,
            BillingAddress = _billing.Read(), ShippingAddress = _type.IsPurchase ? _base.ShippingAddress : _shipping.Read(),
            TaxCase = ChoiceBox.KeyOf(_taxCase), ExemptionReason = TextIn(_exemption),
            PaymentTermDays = Days(_termDays, "paymentTermDays"), CashDiscountPercent = Number(_cashPercent, "cashDiscountPercent") ?? 0, CashDiscountDays = Days(_cashDays, "cashDiscountDays"),
            DiscountPercent = Number(_discountPercent, "discountPercent"), DiscountAmount = Number(_discountAmount, "discountAmount"), DiscountLabel = TextIn(_discountLabel),
            Reference = TextIn(_reference), Subject = TextIn(_subject), IntroText = TextIn(_intro), ClosingText = TextIn(_closing),
            EInvoiceFormat = !_type.HasEInvoice ? _base.EInvoiceFormat : ChoiceBox.KeyOf(_format) is null ? null : ChoiceBox.ValueOf(_format, EInvoiceFormat.None),
            BuyerReference = _type.HasEInvoice ? TextIn(_buyerReference) : _base.BuyerReference, // the price mode is the one of the prices in _base, also while the server converts them
        };
        if (_type.IsPurchase)
        {
            read = read with
            {
                Fields = DocumentService.With(read.Fields, (PurchasingDocuments.SupplierReference, TextIn(_supplierReference)), (PurchasingDocuments.CustomerAccount, TextIn(_customerAccount)), (PurchasingDocuments.DeliveryAddress, TextIn(_deliveryAddress))),
            };
        }

        return DocumentService.WithDeliveryDate(_type.Type, read, _type.DeliveryDateField is null ? null : Day(_deliveryDate, _type.IsPurchase ? "expectedDate" : "deliveryDate"));
    }

    /// <summary>The sums of what stands there: the server's own while nothing is typed, else worked out here by the same rules.</summary>
    private void Calculate()
    {
        if (_isFilling)
        {
            return;
        }

        var input = Read(isExact: false);
        var sums = Record is { } record && !HasUnsavedInput ? DocumentService.SumsOf(record) : DocumentService.TotalsOf(input, _type.Type);
        Totals.Show(sums, Currency);
        _exemptionField.IsVisible = DocumentService.NeedsReason(input.TaxCase) || !string.IsNullOrWhiteSpace(_exemption.Text);
        _buyerReferenceField.IsVisible = input.EInvoiceFormat == EInvoiceFormat.XRechnung || !string.IsNullOrWhiteSpace(_buyerReference.Text);
        ShowLines(sums.ShowsTax, input);
    }

    private void ShowLines(bool? showsTax = null, DocumentInput? now = null, Guid? chosen = null)
    {
        var input = now ?? Read(isExact: false);
        var rows = (_base.Lines ?? []).Select((line, index) => new LineRow(line, index + 1, line.Kind == DocumentLineKind.Text ? null : DocumentService.PercentOf(input, line, _type.IsPurchase), DocumentService.AmountOf(line))).ToList();
        if (chosen is null && rows.Any(row => row.Id == _savedLine))
        {
            (chosen, _savedLine) = (_savedLine, null);
        }

        var canChange = CanChange && IsDraft && Tabs.IsEnabled;
        Lines.Currency = Currency;
        Lines.Show(rows, showsTax ?? Lines.ShowsTax, canChange, canChange && !IsCounter, chosen);
        _scanHint.IsVisible = canChange && !IsCounter && SyncService.CanWrite; // the prices of a scanned item come from the server
        _lineCount.Text = (rows.Count == 1 ? T("1 Position", "1 line") : F("{0} Positionen", "{0} lines", rows.Count))
            + " · " + (input.PriceMode == PriceMode.Gross ? T("Preise brutto", "gross prices") : T("Preise netto", "net prices"));
    }

    /// <summary>
    /// Another customer: the server says what comes with it, and that goes onto what stands in the fields when the answer is there (<see cref="DocumentAnswers.WithContact"/>). An answer about a
    /// customer who is not the chosen one any more is dropped, its error too. Without an answer the customer from before stays, and saving asks once more.
    /// </summary>
    private async Task TakeContactAsync()
    {
        var (ticket, chosen) = (++_asked, _contact.ChosenId);
        _refusal = null;
        Fields.Find("contactId")!.Error = null;
        if (chosen == _base.ContactId)
        {
            _open = null; // back at the one whose fields these are
            return;
        }

        var before = Read(isExact: false);
        if (chosen is not { } contact)
        {
            _open = null;
            PutContact(DocumentAnswers.WithoutContact(before, UsualTerms), before);
            return;
        }

        // asked once more, what was typed since the first time counts as typed too
        _open = _open is { } known && known.Contact == contact ? known : (contact, before);
        var asked = _open.Value.Before;
        try
        {
            var its = await DocumentService.NewAsync(_type.Type, contact);
            if (ticket == _asked)
            {
                var now = Read(isExact: false);
                _open = null;
                PutContact(DocumentAnswers.WithContact(asked, now, its, UsualTerms), now);
                SayFromCache();
            }
        }
        catch (BusinessException exception) when (ticket == _asked)
        {
            _refusal = exception.Message;
            Fields.ShowError("contactId", exception.Message, takeFocus: false);
        }
        catch (BusinessException)
        {
            // nobody wants this customer any more
        }
    }

    /// <summary>What a customer brings came from the cache: it does not know every address, nor the tax case the server works out.</summary>
    private void SayFromCache()
    {
        if (!SyncService.CanWrite)
        {
            Page.Message.Show(T("Prüf Lieferanschrift und Steuerfall, ohne Netz sind sie nicht sicher.", "Check the delivery address and the tax case, they are not certain offline."), MatInfoSeverity.Warning);
        }
    }

    /// <summary>The terms of a document without a customer: a new one of nobody starts with them.</summary>
    private DocumentTerms? UsualTerms => DocumentTerms.UsualOf(_terms) ?? (_start is { } start && _firstContact is null && _copyOf is null ? DocumentTerms.Of(start) : null);

    private void FollowPriceMode()
    {
        if (!_isFilling)
        {
            _pricing = TakePriceModeAsync(ChoiceBox.ValueOf(_priceMode, _base.PriceMode));
        }
    }

    /// <summary>
    /// Net or gross: the server converts the prices of the lines, at the rates it knows. Its answer changes them and nothing else (<see cref="DocumentAnswers.WithPriceMode"/>), and it is dropped when
    /// the other mode was chosen again meanwhile. False: the prices stayed as they were, and the page says why.
    /// </summary>
    private async Task<bool> TakePriceModeAsync(PriceMode mode)
    {
        var ticket = ++_pricesAsked;
        if (mode == _base.PriceMode || _base.Lines.Count == 0)
        {
            _base = _base with { PriceMode = mode };
            Calculate();
            return true;
        }

        try
        {
            Page.Message.Hide();
            var answer = await DocumentService.WithPriceModeAsync(_type.Type, Read(isExact: false), mode);
            if (ticket != _pricesAsked)
            {
                return true;
            }

            _base = DocumentAnswers.WithPriceMode(_base, answer.Input);
            Calculate();
            if (answer.Kept.Count > 0)
            {
                SayKept(answer.Kept);
            }

            return true;
        }
        catch (BusinessException exception)
        {
            if (ticket != _pricesAsked)
            {
                return true;
            }

            _isFilling = true;
            ChoiceBox.Choose(_priceMode, _base.PriceMode.ToString());
            _isFilling = false;
            Page.Message.Show(exception.Message, MatInfoSeverity.Error);
            return false;
        }
    }

    /// <summary>Somebody typed these prices, or no item says what they are the other way: their number is the same and means something else now.</summary>
    private void SayKept(IReadOnlyList<Guid> kept)
    {
        var text = kept.Count == 1 ? T("Prüf 1 Position: Sie behält ihren Preis.", "Check 1 line: it keeps its price.")
            : F("Prüf {0} Positionen: Sie behalten ihren Preis.", "Check {0} lines: they keep their price.", kept.Count);
        ShowLines(chosen: _base.Lines.FirstOrDefault(line => line.Id is { } id && kept.Contains(id))?.Id);
        if (IsBusy)
        {
            _keptPrices = text; // the save that waits for this has its own word
        }
        else
        {
            Page.Message.Show(text, MatInfoSeverity.Warning);
        }
    }

    private void ShowTerms()
    {
        var known = _terms?.FirstOrDefault(term => ((decimal)term.NetDays, term.CashDiscountPercent, (decimal)term.CashDiscountDays) == (Formats.ReadNumber(_termDays.Text) ?? 0, Formats.ReadNumber(_cashPercent.Text) ?? 0, Formats.ReadNumber(_cashDays.Text) ?? 0)); // a number of days may have any length while somebody types it
        ChoiceBox.Set(_term, [.. (_terms ?? []).Select(term => new ChoiceEntry(term.Id.ToString("D"), term.Name)), new ChoiceEntry(CustomTerm, T("Eigene Bedingung", "Own term"))], known?.Id.ToString("D") ?? CustomTerm);
        _ownTerm.IsVisible = known is null;
    }

    private void FollowTerm()
    {
        if (_isFilling)
        {
            return;
        }

        if (_terms?.FirstOrDefault(term => term.Id.ToString("D") == ChoiceBox.KeyOf(_term)) is { } chosen)
        {
            (_termDays.Text, _cashPercent.Text, _cashDays.Text) = (Formats.Number(chosen.NetDays), NumberOf(chosen.CashDiscountPercent), NumberOf(chosen.CashDiscountDays));
            _ownTerm.IsVisible = false;
        }
        else
        {
            _ownTerm.IsVisible = true;
        }

        Calculate();
    }

    // ---------------------------------------------------------------------------------------------------------------- the lines

    /// <summary>Opens the page of a line. The head is saved before: there is one state of the document, and the line belongs to it.</summary>
    private async Task OpenLineAsync(Guid? line, DocumentLineKind kind)
    {
        if (IsBusy || (line is null && !(CanChange && IsDraft)) || ((IsNew || HasUnsavedInput) && !await SaveNowAsync()))
        {
            return;
        }

        if (Record is { } document)
        {
            Ui.MainOf(this)?.Show(_type.MenuKey, new DocumentLineForm(document, line, kind) { Saved = id => _savedLine = id });
        }
    }

    /// <summary>
    /// An item was scanned: one more in its line, or a line of its own. As before the page of a line opens, what is typed in the head is saved first, and the line goes the same way as one from there
    /// (<see cref="DocumentScans"/>). It belongs to this document, also when another page is open by then.
    /// </summary>
    public void TakeScan(string code)
    {
        if (!IsAtHome || !CanChange || !IsDraft || IsCounter)
        {
            Page.Message.Show(ReasonNotToSave ?? Note ?? Scans.NothingHere, MatInfoSeverity.Warning);
            return;
        }

        if (!SyncService.CanWrite)
        {
            Page.Message.Show(T("Ohne Server fehlt der Preis zum Scan, leg die Position von Hand an.", "Without the server the price for the scan is missing, add the line by hand."), MatInfoSeverity.Warning);
            return;
        }

        if (Scans.IsKnown(code))
        {
            Tabs.SelectedItem = _lineTab; // now, and not when it is saved: whoever goes on in the head meanwhile stays there
        }

        _scans.Add(code);
    }

    private async Task<bool> AddScannedAsync(ItemDto item, WriteAttempt attempt)
    {
        await IdleAsync();
        DocumentDto? document;
        DocumentScan? done = null;
        var hadPriceMode = _priceMode.IsEnabled;
        try
        {
            _priceMode.IsEnabled = false; // the price of the new line is one of this mode; everything else can be typed meanwhile
            if (!IsAtHome || ((IsNew || HasUnsavedInput) && !await SaveNowAsync()) || (document = Record) is null)
            {
                return false; // the page says what is missing in the head
            }

            _priceMode.IsEnabled = false; // the saved document filled the form anew
            if (!await RunAsync(null, async () => done = await DocumentScans.AddAsync(document, item, attempt)) || done is null)
            {
                return false;
            }
        }
        finally
        {
            _priceMode.IsEnabled = hadPriceMode;
        }

        TakeScanned(document, done);
        ShowLines(chosen: done.Line);
        if (done.HasPrice)
        {
            Page.Message.Show(F("„{0}“: {1} {2}", "“{0}”: {1} {2}", item.Name, Formats.Quantity(done.Quantity), ItemService.UnitWordOf(item)).TrimEnd(), MatInfoSeverity.Success);
        }
        else
        {
            Page.Message.Show(F("„{0}“ hat keinen Preis, trag ihn in der Position ein.", "“{0}” has no price, enter it in the line.", item.Name), MatInfoSeverity.Warning);
        }

        return true;
    }

    /// <summary>The scan is saved. What somebody typed in the head since, or moved and took out in the lines, stays and is saved onto the document as it is now.</summary>
    private void TakeScanned(DocumentDto before, DocumentScan done)
    {
        if (!HasUnsavedInput || !IsAtHome || Record?.Id != before.Id || Record.Revision >= done.Document.Revision)
        {
            return; // the form shows it already
        }

        var (isMoved, line) = (IsUnsaved(Lines), DocumentService.InputOf(done.Document).Lines.First(known => known.Id == done.Line));
        var lines = isMoved ? DocumentAnswers.WithScanned(_base.Lines, line, isNew: before.Lines.All(known => known.Id != done.Line)) : DocumentService.InputOf(done.Document).Lines;
        _base = _base with { Lines = lines };
        if (!isMoved)
        {
            MarkClean(Lines);
        }

        Renew(done.Document);
        ShowPaper();
    }

    /// <summary>A line goes up or down; the document is saved with the rest of what is typed.</summary>
    private void MoveLine(LineRow row, int by)
    {
        var lines = _base.Lines.ToList();
        var (from, to) = (row.Position - 1, row.Position - 1 + by);
        (lines[from], lines[to]) = (lines[to], lines[from]);
        _base = _base with { Lines = lines };
        ShowLines(chosen: row.Id); // it stays in sight
        Calculate();
    }

    private void RemoveLine(LineRow row)
    {
        var next = _base.Lines.ElementAtOrDefault(row.Position) ?? _base.Lines.ElementAtOrDefault(row.Position - 2);
        _base = _base with { Lines = [.. _base.Lines.Where((_, index) => index != row.Position - 1)] };
        ShowLines(chosen: next?.Id);
        Calculate();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != Ui.CommandKey.Modifier || IsBusy)
        {
            return;
        }

        if (e.Key == Key.Enter && Tabs.SelectedItem == _lineTab && Lines.NewButton is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
        {
            e.Handled = true;
            _ = OpenLineAsync(null, DocumentLineKind.Item);
        }
        else if (e.Key == Key.P && PrintButton.IsEnabled)
        {
            e.Handled = true;
            _ = PrintAsync();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- what the server knows

    /// <summary>The document as it is now, what is before and after it, and what a new one starts with.</summary>
    private async Task LoadAsync(CancellationToken ct)
    {
        if (_terms is null && await DocumentService.PaymentTermsAsync(ct) is { Value: { } terms })
        {
            ct.ThrowIfCancellationRequested();
            _terms = terms;
            _isFilling = true;
            ShowTerms();
            _isFilling = false;
        }

        if (!IsAtHome)
        {
            return; // the document belongs to another company
        }

        if (IsNew)
        {
            await PrepareAsync(ct);
            return;
        }

        if (RecordId is not { } id)
        {
            return;
        }

        var fresh = await DocumentService.FreshAsync(id, _type.Type, ct);
        ct.ThrowIfCancellationRequested();
        if (fresh.State != AnswerState.Outdated && !_isAnswered)
        {
            _isAnswered = true;
            if (Record is null && !HasUnsavedInput)
            {
                ShowAgain();
            }
        }

        var chain = await DocumentService.ChainAsync(id, _type.Type, ct);
        ct.ThrowIfCancellationRequested();
        if (chain.Value is { } here)
        {
            _chain = here;
            ShowSide();
        }

        AskPaperAgain();
    }

    private async Task PrepareAsync(CancellationToken ct)
    {
        if (_start is not null)
        {
            return;
        }

        try
        {
            var start = await DocumentService.NewAsync(_type.Type, _firstContact, _copyOf, ct: ct);
            ct.ThrowIfCancellationRequested();
            _start = start;
            Page.Message.Hide();
            ShowAgain();
            if (_firstContact is not null)
            {
                SayFromCache();
            }
            if (_wantsFocus)
            {
                _wantsFocus = false;
                Ui.Post(() => TakeFocus(NavigationMethod.Unspecified));
            }
        }
        catch (BusinessException exception)
        {
            Page.Message.Show(exception.Message, MatInfoSeverity.Error);
        }
    }

    private void ShowSide()
    {
        if (_side is null)
        {
            return;
        }

        _side.Show(_type, Record, _base, _chain);
        _history.Children.Clear();
        if (Record is { } document)
        {
            _history.Children.Add(DocumentParts.History(document));
            if (DocumentService.RowOf(document.Id) is { } row && _chain is { } chain && DocumentParts.StepsOf(row, chain) is { Count: > 1 } steps)
            {
                _history.Children.Add(MatFormFields.Section(T("Belegkette", "Chain")));
                _history.Children.Add(DocumentParts.Chain(steps, step => Ui.MainOf(this)?.OpenRecord(step.Type, step.Id)));
            }
        }
    }

    private void OpenContact(Guid contact) => Ui.MainOf(this)?.OpenRecord(ContactService.Type, contact);

    /// <summary>The paper of the state the server has; it is drawn only while somebody looks at it.</summary>
    private async void ShowPaper()
    {
        if (Tabs is null || Tabs.SelectedItem != _previewTab || Record is not { } document)
        {
            return;
        }

        _previewNote.Text = HasUnsavedInput ? T("Speichere, damit die Vorschau deine Änderungen zeigt.", "Save to see your changes in the preview.")
            : !IsDraft ? ""
            : document.Number is null ? T("Entwurf, noch ohne Nummer", "Draft, no number yet") : T("Noch nicht festgeschrieben", "Not final yet");
        if (_shownPaper == document.Revision)
        {
            return;
        }

        (_shownPaper, _isPaperAway) = (document.Revision, false);
        _papers++;
        try
        {
            if (await Paper.ShowAsync(() => DocumentService.PagesAsync(document.Id)) is { } state) // else a newer question goes on
            {
                _isPaperAway = state == AnswerState.NotReached;
                _shownPaper = Paper.Message is null ? _shownPaper : -1; // the next time it may be there
            }
        }
        finally
        {
            _papers--;
        }
    }

    /// <summary>Nobody answered when the preview was wanted: it comes by itself once the server is there. That the server has none is an answer, and nobody asks again for that.</summary>
    private void AskPaperAgain()
    {
        if (_isPaperAway && _papers == 0 && SyncService.Status.CanWrite)
        {
            ShowPaper();
        }
    }
}
