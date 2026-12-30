using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Purchasing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>The goods that come in for an order to a supplier: the words and the table its pages share.</summary>
internal static class ReceiptParts
{
    /// <summary>The page of a receipt, for the journal of the stock and the order.</summary>
    public static void Register() => PageRegistry.RegisterRecord(PurchasingDocuments.Receipt, DocumentKinds.PurchasesKey, id => new ReceiptPage(id));

    /// <summary>What came in for an order. A row opens its receipt.</summary>
    /// <param name="load">Asks the server for them.</param>
    public static PartList<ReceiptDto> List(Func<CancellationToken, Task<ServerAnswer<List<ReceiptDto>>>> load)
    {
        var list = new PartList<ReceiptDto>(T("Wareneingänge", "Goods receipts"), load, receipt => receipt.Id, () => false)
            .Texts(T("Noch nichts angekommen", "Nothing arrived yet"), T("Wareneingänge zeigt nur der Server.", "Only the server shows goods receipts."));
        list.Table.AddColumn(T("Nummer", "Number"), "*", receipt => MatTable.TwoLineCell(receipt.Number ?? T("Entwurf", "Draft"), receipt.DeliveryNote is { Length: > 0 } note ? F("Lieferschein {0}", "Delivery note {0}", note) : null))
            .AddColumn(T("Datum", "Date"), "90", receipt => BizCells.Date(receipt.ReceiptDate))
            .AddColumn(T("Lagerort", "Location"), "*", receipt => MatTable.TextCell(receipt.LocationName ?? "–", "Mat.TextMuted"))
            .AddColumn(T("Status", "Status"), "150", receipt => BizCells.InCell(Pill(receipt)));
        list.Table.ItemActivated += (_, receipt) => Ui.MainOf(list)?.Show(DocumentKinds.PurchasesKey, new ReceiptPage(receipt.Id));
        return list;
    }

    public static MatStatePill Pill(ReceiptDto receipt) => receipt.State switch
    {
        ReceiptStates.Booked => new MatStatePill(T("Gebucht", "Booked"), "check-circle", MatTone.Success),
        ReceiptStates.Reversed => new MatStatePill(T("Storniert", "Reversed"), "x-circle", MatTone.Danger),
        ReceiptStates.Draft => new MatStatePill(T("Entwurf", "Draft"), "edit", MatTone.Muted),
        _ => new MatStatePill(receipt.StateLabel ?? receipt.State, "file", MatTone.Muted),
    };

    /// <summary>The words that a quantity is more than is open, for the end of a hint; empty: it is not. It is no error here: the server knows whether the company allows it.</summary>
    public static string MoreThan(decimal open, TextBox box) => Formats.ReadNumber(box.Text) is { } typed && typed > open ? F(", {0} mehr als offen", ", {0} more than open", Formats.Quantity(typed - open)) : "";

    /// <summary>Says on the page a person came back to what was done.</summary>
    public static void SayAt(PageWindow? window, string text) => (window?.CurrentPage switch
    {
        FormPage form => form.Page,
        DocumentListPage list => list.Page,
        ReorderPage reorder => reorder.Page,
        _ => null,
    })?.Message.Show(text, MatInfoSeverity.Success);
}

/// <summary>
/// The goods of an order are here: what was ordered, what came before and what is still open, line by line. The quantities begin with all that is open; another number has a page of its own
/// (<see cref="ReceiptLineForm"/>), nothing is typed into the table. "Buchen" sends all of it at once.
/// </summary>
internal sealed class ReceiptForm : FormPage
{
    private readonly Guid _order;
    private readonly CalendarDatePicker _date;
    private readonly TextBox _note;
    private readonly ComboBox _location;
    private readonly FreshAnswer _answer;
    private readonly Dictionary<Guid, decimal> _quantities = [];
    private ReceiptDto? _made;
    private readonly InfoBar _draftNote = new();
    private bool _isKnown;
    private bool _isNothingOpen;
    private bool _isDrafted;
    private Guid? _draft;

    /// <param name="order">The order.</param>
    public ReceiptForm(Guid order)
        : base(PurchasingService.ReceiveRight)
    {
        _order = order;
        (_date, _note, _location) = (Input(DateInput.New()), Input(new TextBox { MaxLength = 100 }), Input(ChoiceBox.New()));
        StockPages.SetLocations(_location, null);
        Table = new MatTable<OpenLineDto>(T("Was angekommen ist", "What arrived")) { MinHeight = 120, EmptyText = T("Wird geladen …", "Loading …") };
        Table.AddColumn(T("Artikel", "Item"), "*", line => MatTable.TwoLineCell(line.Name, string.Join(" · ", new[] { line.ItemNumber, line.SupplierSku }.Where(word => !string.IsNullOrWhiteSpace(word)))))
            .AddColumn(T("Einheit", "Unit"), "80", line => MatTable.TextCell(line.Unit ?? "", "Mat.TextMuted"))
            .AddColumn(T("Bestellt", "Ordered"), "84", line => BizCells.Quantity(line.Ordered), alignRight: true)
            .AddColumn(T("Bisher da", "So far"), "84", line => MatTable.NumberCell(line.Received == 0 ? "–" : Formats.Quantity(line.Received)), alignRight: true)
            .AddColumn(T("Offen", "Open"), "84", line => BizCells.Quantity(line.Open), alignRight: true)
            .AddColumn(T("Jetzt", "Now"), "96", line => MatTable.NumberCell(Formats.Quantity(QuantityOf(line.OrderLineId)), isStrong: true), alignRight: true);
        Table.ItemActivated += (_, line) => OpenLine(line.OrderLineId);
        Table.SelectionChanged += (_, _) => Refresh();
        Input(Table, () => string.Join('|', _quantities.OrderBy(entry => entry.Key).Select(entry => $"{entry.Key:N}{entry.Value}")));
        QuantityButton.Click += (_, _) => OpenLine(Table.SelectedItem?.OrderLineId ?? Lines.FirstOrDefault()?.OrderLineId);
        DraftButton.Click += (_, _) =>
        {
            if (_draft is { } draft && ShellService.WebUrlOf(PurchasingDocuments.Receipt, draft) is { } address)
            {
                Ui.OpenExternal(address);
            }
        };
        Page.Title = T("Wareneingang", "Goods receipt");
        SaveButton.Content = new MatIconLabel { Icon = "check", Text = T("Buchen", "Book") };
        var place = Fields.Add("locationId", T("Lagerort", "Location"), _location);
        place.IsVisible = _location.ItemCount > 0;
        Show(Rows(
            MatFormFields.Pair(Fields.Add("receiptDate", T("Eingangsdatum", "Date of receipt"), _date, T("leer: heute", "empty: today")), Fields.Add("deliveryNote", T("Lieferschein des Lieferanten", "The supplier’s delivery note"), _note)),
            place, MatFormFields.Section(T("Was angekommen ist", "What arrived")), _draftNote, Table, new MatActionBar { Margin = new Thickness(0, MatTokens.Size.Space3, 0, 0), Children = { QuantityButton, DraftButton } }));
        ShowHead();
        MarkClean();
        _answer = new FreshAnswer(this, LoadAsync);
        Refresh();
    }

    internal override bool IsLoading => base.IsLoading || _answer.IsAsking;

    internal MatTable<OpenLineDto> Table { get; }

    internal Button QuantityButton { get; } = Ui.Button("edit", T("Menge ändern", "Change quantity"));

    /// <summary>The receipt somebody began in the browser and did not book: it is finished there.</summary>
    internal Button DraftButton { get; } = Ui.Button("external", T("Entwurf öffnen", "Open draft"));

    /// <summary>What it says about a draft that holds a part of the goods; null: nothing (tests).</summary>
    internal string? DraftNote => _draftNote.IsVisible ? _draftNote.Text : null;

    internal TextBox DeliveryNoteBox => _note;

    internal ComboBox LocationChoice => _location;

    internal CalendarDatePicker DateBox => _date;

    /// <summary>What of the order is still open.</summary>
    internal IReadOnlyList<OpenLineDto> Lines { get; private set; } = [];

    public override PageSubject? Subject => new(DocumentKinds.PurchaseOrder, _order);

    protected override bool IsThere => false;

    protected override bool HoldsInput => true;

    protected override string? ReasonNotToSave => !_isNothingOpen ? null
        : _isDrafted ? T("Die Ware steht in einem Entwurf, der noch nicht gebucht ist.", "The goods are on a draft that is not booked yet.") : T("Hier ist nichts mehr offen.", "Nothing is left open here.");

    internal decimal QuantityOf(Guid line) => _quantities.GetValueOrDefault(line);

    /// <summary>The page of a line says how many came.</summary>
    internal void Take(Guid line, decimal quantity)
    {
        _quantities[line] = quantity;
        ShowLines(line);
    }

    public override void TakeFocus(NavigationMethod method)
    {
        if (Table.SelectedItem is null)
        {
            _note.Focus(method);
        }
        else
        {
            Table.FocusChosen(method);
        }
    }

    protected override async Task SaveAsync()
    {
        try
        {
            _made = await PurchasingService.ReceiveAsync(_order, new ReceiptInput
            {
                ReceiptDate = DateInput.Read(_date, "receiptDate"), DeliveryNote = TextIn(_note), LocationId = StockPages.LocationIn(_location),
                Lines = [.. Lines.Where(line => QuantityOf(line.OrderLineId) != 0).Select(line => new ReceiptLineInput(line.OrderLineId, QuantityOf(line.OrderLineId)))],
            }, Attempt);
        }
        catch (BusinessException exception) when (string.Equals(exception.Field, "lines", StringComparison.OrdinalIgnoreCase))
        {
            _isKnown = false; // somebody else booked some of it meanwhile: the page shows what is open now
            _answer.Ask();
            throw;
        }
    }

    protected override void OnSaved(bool isUntouched)
    {
        var window = Ui.MainOf(this);
        window?.GoBack();
        ReceiptParts.SayAt(window, F("Wareneingang {0} ist gebucht.", "Goods receipt {0} is booked.", _made?.Number ?? ""));
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (Table is not null) // the frame asks once before the page is made
        {
            QuantityButton.IsEnabled = CanChange && !IsBusy && Lines.Count > 0;
            SaveButton.IsEnabled &= _isKnown || _made is not null;
            DraftButton.IsVisible = _draft is not null;
            DraftButton.IsEnabled = IsAtHome;
        }
    }

    private void ShowHead()
    {
        var row = DocumentService.RowOf(_order);
        Page.Subtitle = row is null ? null : string.Join(" · ", new[] { $"{DocumentService.NameOf(row.TypeId, row.Kind)} {row.Number}", row.ContactName }.Where(word => !string.IsNullOrWhiteSpace(word)));
    }

    private void ShowLines(Guid? chosen = null) => Table.SetItems(Lines, line => line.OrderLineId, selectFirst: true, preferredKey: chosen);

    private void OpenLine(Guid? line)
    {
        if (line is { } id && CanChange && !IsBusy)
        {
            Ui.MainOf(this)?.Show(DocumentKinds.PurchasesKey, new ReceiptLineForm(this, id));
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if ((_isKnown && !_isNothingOpen) || !IsAtHome)
        {
            return; // what somebody typed stays; the server checks the quantities once more
        }

        var answer = await PurchasingService.OpenLinesAsync(_order, ct);
        ct.ThrowIfCancellationRequested();
        if (answer.State is AnswerState.NotReached or AnswerState.Outdated)
        {
            Table.EmptyText = T("Was noch offen ist, weiß nur der Server.", "Only the server knows what is still open.");
            return;
        }

        var all = answer.Value?.Lines ?? [];
        var isDrafted = all.Any(line => line.Drafted > 0);
        var draft = isDrafted ? (await PurchasingService.ReceiptsAsync(_order, ct)).Value?.Find(receipt => receipt.State == ReceiptStates.Draft)?.Id : null;
        ct.ThrowIfCancellationRequested();

        var wasUntouched = !HasUnsavedInput;
        var before = Lines.ToDictionary(line => line.OrderLineId, line => line.Open);
        Lines = [.. all.Where(line => line.Open > 0)];
        foreach (var line in Lines.Where(line => !before.TryGetValue(line.OrderLineId, out var open) || QuantityOf(line.OrderLineId) == open))
        {
            _quantities[line.OrderLineId] = line.Open; // a number somebody typed stays, also when it is more than is open now
        }

        (_isKnown, _isNothingOpen, _isDrafted, _draft) = (true, Lines.Count == 0, isDrafted, draft);
        Table.EmptyText = isDrafted ? T("Nichts mehr offen", "Nothing left open") : T("Alles angekommen", "Everything arrived");
        if (isDrafted && Lines.Count > 0)
        {
            _draftNote.Show(T("Ein Teil steht in einem Entwurf, der noch nicht gebucht ist.", "A part is on a draft that is not booked yet."), InfoSeverity.Info);
        }
        else
        {
            _draftNote.Hide(); // the page says it as the reason why nothing can be booked
        }

        ShowLines(Lines.FirstOrDefault(line => QuantityOf(line.OrderLineId) > line.Open)?.OrderLineId);
        if (wasUntouched)
        {
            MarkClean();
        }

        Refresh();
    }
}

/// <summary>How many of one line came. "Weiter" goes on with the next line. The numbers belong to the page of the receipt and are sent with it.</summary>
internal sealed class ReceiptLineForm : FormPage
{
    private readonly ReceiptForm _receipt;
    private readonly TextBox _quantity;
    private readonly MatFormField _field;
    private string? _open;
    private Guid _line;
    private bool _goesOn;

    /// <param name="receipt">The receipt being written.</param>
    /// <param name="line">The line of the order.</param>
    public ReceiptLineForm(ReceiptForm receipt, Guid line)
        : base(PurchasingService.ReceiveRight)
    {
        (_receipt, _line) = (receipt, line);
        _quantity = Input(new TextBox());
        _field = Fields.Add("quantity", T("Angekommen", "Arrived"), _quantity);
        SaveButton.Content = new MatIconLabel { Icon = "check", Text = T("Übernehmen", "Apply") };
        NextButton.Click += async (_, _) => await SaveAndGoOnAsync();
        ToolTip.SetTip(NextButton, $"{Ui.CommandKey.Name}+{T("Eingabe", "Enter")}");
        SetFurtherButtons([NextButton], [], []);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == Ui.CommandKey.Modifier)
            {
                e.Handled = true;
                _ = SaveAndGoOnAsync();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _quantity.TextChanged += (_, _) => ShowHint();
        Show(Rows(_field));
        Fill();
    }

    internal TextBox QuantityBox => _quantity;

    internal Button NextButton { get; } = Ui.Button("arrow-right", T("Übernehmen und nächste", "Apply and next"));

    public override PageSubject? Subject => _receipt.Subject;

    protected override bool IsThere => false;

    private OpenLineDto? Line => _receipt.Lines.FirstOrDefault(line => line.OrderLineId == _line);

    public override void TakeFocus(NavigationMethod method)
    {
        _quantity.Focus(method);
        _quantity.SelectAll();
    }

    /// <summary>Nothing goes to the server here.</summary>
    protected override Task SaveAsync()
    {
        var quantity = NumberIn(_quantity, "quantity") ?? 0;
        if (quantity < 0)
        {
            throw new BusinessException(T("Die Menge darf nicht negativ sein.", "The quantity must not be negative."), "quantity");
        }

        if (decimal.Round(quantity, 3) != quantity)
        {
            throw new BusinessException(T("Höchstens drei Stellen nach dem Komma.", "Three decimal places at most."), "quantity");
        }

        _receipt.Take(_line, quantity);
        return Task.CompletedTask;
    }

    protected override void OnSaved(bool isUntouched)
    {
        var at = _receipt.Lines.ToList().FindIndex(line => line.OrderLineId == _line);
        if (!_goesOn || _receipt.Lines.ElementAtOrDefault(at + 1) is not { } next)
        {
            Ui.MainOf(this)?.GoBack();
            return;
        }

        _line = next.OrderLineId;
        Fill();
        Ui.Post(() => TakeFocus(NavigationMethod.Tab));
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (NextButton is not null) // the frame asks once before the page is made
        {
            NextButton.IsEnabled = SaveButton.IsEnabled;
        }
    }

    private void Fill()
    {
        var line = Line;
        Page.Title = line?.Name ?? "";
        Page.Subtitle = string.Join(" · ", new[]
        {
            F("Position {0} von {1}", "Line {0} of {1}", _receipt.Lines.ToList().FindIndex(known => known.OrderLineId == _line) + 1, _receipt.Lines.Count), line?.ItemNumber, line?.SupplierSku,
        }.Where(word => !string.IsNullOrWhiteSpace(word)));
        _open = line is null ? null : F("offen: {0} von {1} {2}", "open: {0} of {1} {2}", Formats.Quantity(line.Open), Formats.Quantity(line.Ordered), line.Unit ?? "").TrimEnd();
        _quantity.Text = Formats.Number(_receipt.QuantityOf(_line));
        ShowHint();
        MarkClean();
        Refresh();
    }

    private void ShowHint() => _field.Hint = Line is { } line ? _open + ReceiptParts.MoreThan(line.Open, _quantity) : _open;

    private async Task SaveAndGoOnAsync()
    {
        if (!SaveButton.IsEnabled || IsBusy)
        {
            return;
        }

        _goesOn = true;
        try
        {
            await SaveNowAsync();
        }
        finally
        {
            _goesOn = false;
        }
    }
}

/// <summary>A goods receipt to read. It is never changed: one that was wrong is reversed, with a reason, and the goods leave the stock again.</summary>
internal sealed class ReceiptPage : FormPage
{
    private readonly Guid _id;
    private readonly TextBlock _reason = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 10) };
    private readonly ContentControl _pill = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly FreshAnswer _answer;
    private ReceiptDto? _receipt;
    private WriteAttempt _reversal = new();

    public ReceiptPage(Guid id)
        : base(PurchasingService.ReceiveRight)
    {
        _id = id;
        Table = new MatTable<ReceiptLineDto>(T("Was angekommen ist", "What arrived")) { MinHeight = 120, EmptyText = T("Wird geladen …", "Loading …") };
        Table.AddColumn(T("Artikel", "Item"), "*", line => MatTable.TwoLineCell(line.Name, line.ItemNumber))
            .AddColumn(T("Menge", "Quantity"), "100", line => MatTable.NumberCell(Formats.Quantity(line.Quantity), isStrong: true), alignRight: true)
            .AddColumn(T("Einheit", "Unit"), "100", line => MatTable.TextCell(line.Unit ?? "", "Mat.TextMuted"));
        OrderButton.Click += (_, _) =>
        {
            if (_receipt?.OrderId is { } order)
            {
                Ui.MainOf(this)?.OpenRecord(DocumentKinds.PurchaseOrder, order);
            }
        };
        ReverseButton.Click += async (_, _) => await ReverseAsync();
        SetFurtherButtons([OrderButton], [], [ReverseButton]);
        Page.AddHeaderButton(_pill);
        Show(new DockPanel { Children = { Ui.Docked(_reason, Dock.Top), Table } });
        Fill();
        _answer = new FreshAnswer(this, LoadAsync);
    }

    internal override bool IsLoading => base.IsLoading || _answer.IsAsking;

    internal MatTable<ReceiptLineDto> Table { get; }

    internal Button OrderButton { get; } = Ui.Button("export", T("Bestellung öffnen", "Open order"));

    internal Button ReverseButton { get; } = Ui.Button("x-circle", T("Zurücknehmen", "Reverse"), "MatButton.Danger");

    public override PageSubject? Subject => new(PurchasingDocuments.Receipt, _id);

    public override bool IsWholeRecord => true;

    protected override bool IsThere => false;

    protected override string? WebUrl => ShellService.WebUrlOf(PurchasingDocuments.Receipt, _id);

    public override void TakeFocus(NavigationMethod method) => Table.FocusChosen(method);

    protected override Task SaveAsync() => Task.CompletedTask;

    protected override void OnSaved(bool isUntouched)
    {
    }

    protected override Task ReloadAsync(ConflictException conflict)
    {
        _reversal = new WriteAttempt();
        _receipt = conflict.Current as ReceiptDto ?? _receipt;
        Fill();
        return Task.CompletedTask;
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (Table is null) // the frame asks once before the page is made
        {
            return;
        }

        SaveButton.IsVisible = false;
        OrderButton.IsVisible = _receipt?.OrderId is not null;
        ReverseButton.IsVisible = _receipt?.Actions.Any(action => action.Action == ReceiptActions.Reverse) == true;
        ReverseButton.IsEnabled = CanChange && !IsBusy;
    }

    private void Fill()
    {
        Page.Title = F("Wareneingang {0}", "Goods receipt {0}", _receipt?.Number ?? "").TrimEnd();
        Page.Subtitle = _receipt is null ? null : string.Join(" · ", new[]
        {
            _receipt.SupplierName, F("vom {0}", "of {0}", Formats.Date(_receipt.ReceiptDate)), _receipt.LocationName is { } place ? F("in {0}", "in {0}", place) : null,
            _receipt.OrderNumber is { } order ? F("Bestellung {0}", "order {0}", order) : null, _receipt.DeliveryNote is { Length: > 0 } note ? F("Lieferschein {0}", "delivery note {0}", note) : null,
        }.Where(word => !string.IsNullOrWhiteSpace(word)));
        _pill.Content = _receipt is null ? null : ReceiptParts.Pill(_receipt);
        (_reason.Text, _reason.IsVisible) = (F("Grund: {0}", "Reason: {0}", _receipt?.StateReason ?? ""), !string.IsNullOrWhiteSpace(_receipt?.StateReason));
        Table.SetItems(_receipt?.Lines ?? [], line => line.Id, selectFirst: false);
        MarkClean();
        Refresh();
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (!IsAtHome)
        {
            return;
        }

        var answer = await PurchasingService.ReceiptAsync(_id, ct);
        ct.ThrowIfCancellationRequested();
        if (answer.Value is { } receipt)
        {
            _receipt = receipt;
        }
        else if (_receipt is null)
        {
            Table.EmptyText = answer.State == AnswerState.Missing ? T("Diesen Wareneingang gibt es nicht.", "There is no such goods receipt.") : T("Wareneingänge zeigt nur der Server.", "Only the server shows goods receipts.");
        }

        Fill();
    }

    private async Task ReverseAsync()
    {
        string? reason = null, wrong = null;
        do
        {
            if (_receipt is not { } receipt || IsBusy)
            {
                return;
            }

            reason = await AskTextDialog.AskAsync(Ui.WindowOf(this), F("Wareneingang {0} zurücknehmen?", "Reverse goods receipt {0}?", receipt.Number ?? ""), receipt.OrderId is null
                ? T("Der Beleg bleibt erhalten und gilt nicht mehr.", "The document stays and no longer counts.") : T("Die Bestellung wartet danach wieder auf die Ware.", "The order waits for the goods again after that."),
                T("Grund *", "Reason *"), T("Zurücknehmen", "Reverse"), true, true, reason, wrong);
            if (reason is null)
            {
                return;
            }

            wrong = null;
            var isDone = await RunAsync(ReverseButton, async () =>
            {
                try
                {
                    _receipt = await PurchasingService.ReverseAsync(receipt.Id, reason, receipt.Revision, _reversal);
                }
                catch (BusinessException exception) when (exception is not ConflictException && string.Equals(exception.Field, "reason", StringComparison.OrdinalIgnoreCase))
                {
                    wrong = exception.Message; // it belongs to the question, so that is asked once more
                }
            });
            if (!isDone)
            {
                return;
            }
        }
        while (wrong is not null);

        _reversal = new WriteAttempt();
        Fill();
        Page.Message.Show(_receipt?.OrderId is null ? T("Zurückgenommen.", "Reversed.") : T("Zurückgenommen, die Bestellung wartet wieder auf die Ware.", "Reversed, the order waits for the goods again."), MatInfoSeverity.Success);
    }
}
