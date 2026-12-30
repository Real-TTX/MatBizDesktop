using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MatBiz.Contracts.Items;
using MatBiz.Contracts.Stock;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>The stocktakes, the ones being counted first.</summary>
internal sealed class StocktakesPage : RecordListPage<StocktakeDto>
{
    public StocktakesPage()
        : base(T("Inventuren", "Stocktakes"), new MatEntryList<StocktakeDto>(T("Lagerort suchen", "Search location"), T("Inventuren", "Stocktakes"), StocktakeService.List,
            (stocktake, search) => SearchWords.Match(search, StockService.NameOfLocation(stocktake.LocationId, stocktake.LocationName)), stocktake => stocktake.Id), T("Neue Inventur", "New stocktake"), StockService.BookRight, StockService.BookRight)
    {
        EditButton.Content = new MatIconLabel { Icon = "eye", Text = T("Öffnen", "Open") };
        DeleteButton.Content = new MatIconLabel { Icon = "trash", Text = T("Verwerfen", "Discard") };
        List.Table.SelectionChanged += (_, _) => FollowState();
        List.Table
            .AddColumn(T("Lagerort", "Location"), "*", stocktake => MatTable.TextCell(StockService.NameOfLocation(stocktake.LocationId, stocktake.LocationName), isStrong: true))
            .AddColumn(T("Datum", "Date"), "100", stocktake => BizCells.Date(stocktake.CountDate))
            .AddColumn(T("Gezählt", "Counted"), "140", stocktake => MatTable.TextCell(F("{0} von {1}", "{0} of {1}", stocktake.Counted, stocktake.Lines)))
            .AddColumn(T("Abweichungen", "Differences"), "120", stocktake => BizCells.Quantity(stocktake.Differences), alignRight: true)
            .AddColumn(T("Status", "Status"), "150", stocktake => BizCells.InCell(StocktakeForm.Pill(stocktake)));
        var back = Ui.Button("back", T("Zurück", "Back"));
        back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        Page.AddHeaderButton(back);
        FollowState();
    }

    protected override string EmptyText => T("Noch keine Inventur", "No stocktake yet");

    protected override void Refresh()
    {
        base.Refresh();
        FollowState();
    }

    protected override PageSubject SubjectOf(StocktakeDto record) => new(StocktakeService.Type, record.Id);

    protected override void Open(StocktakeDto? record) => Ui.MainOf(this)?.Show(StockService.MenuKey, record is null ? new StocktakeStartForm() : new StocktakeForm(record.Id));

    protected override (string Title, string Message) QuestionBeforeDeleting(StocktakeDto record) => StocktakeForm.QuestionBeforeDiscarding(record);

    protected override async Task<string> DeleteAsync(StocktakeDto record, WriteAttempt attempt)
    {
        await StocktakeService.DiscardAsync(record.Id, record.Revision, attempt);
        return T("Die Inventur ist verworfen.", "The stocktake is discarded.");
    }

    private void FollowState() => DeleteButton.IsVisible = List.Table.SelectedItem is not { Status: StocktakeStatus.Posted };
}

/// <summary>Where the next stocktake is: that is all it needs to begin.</summary>
internal sealed class StocktakeStartForm : FormPage
{
    private readonly ComboBox _location;
    private Guid? _made;

    public StocktakeStartForm()
        : base(StockService.BookRight)
    {
        _location = Input(ChoiceBox.New());
        StockPages.SetLocations(_location, null);
        Page.Title = T("Neue Inventur", "New stocktake");
        SaveButton.Content = new MatIconLabel { Icon = "check", Text = T("Inventur beginnen", "Begin the stocktake") };
        Show(Rows(Fields.Add("locationId", T("Lagerort", "Location"), _location, T("Auf die Liste kommt alles, was dort sein sollte.", "Everything that should be there comes onto the list."))));
        MarkClean();
    }

    internal ComboBox LocationChoice => _location;

    protected override bool IsThere => false;

    protected override string? ReasonNotToSave => StockService.Locations().Count == 0 ? T("Der erste Zugang legt das Hauptlager an.", "The first receipt creates the main location.") : null;

    protected override async Task SaveAsync() => _made = (await StocktakeService.StartAsync(StockPages.LocationIn(_location), Attempt)).Id;

    protected override void OnSaved(bool isUntouched) => Open(_made!.Value);

    protected override async Task ReloadAsync(ConflictException conflict)
    {
        if (conflict.Current is StocktakeDto made) // the first try did arrive
        {
            MarkClean();
            Open(made.Id);
            return;
        }

        await base.ReloadAsync(conflict);
    }

    private void Open(Guid id)
    {
        if (Ui.MainOf(this) is { } window)
        {
            window.GoBack();
            window.Show(StockService.MenuKey, new StocktakeForm(id));
        }
    }
}

/// <summary>
/// A stocktake: what should be there, what was counted and the difference, to read. Each item is counted on a page of its own (<see cref="StocktakeCountForm"/>); "Abschließen" books the differences,
/// and from then on nothing changes here any more.
/// </summary>
internal sealed class StocktakeForm : FormPage, IScanTarget
{
    private readonly Guid _id;
    private readonly ComboBox _show;
    private readonly ContentControl _pill = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly MatEntryList<StocktakeLineDto> _list;
    private readonly Dictionary<string, WriteAttempt> _attempts = [];
    private readonly ScanQueue _scans;
    private StocktakeDto? _stocktake;

    public StocktakeForm(Guid id)
        : base(StockService.BookRight)
    {
        _id = id;
        _scans = new ScanQueue(CountScannedAsync, Page);
        _list = new MatEntryList<StocktakeLineDto>(T("Artikel suchen", "Search items"), T("Artikel der Inventur", "Items of the stocktake"), () => _stocktake?.Items ?? [],
            (line, search) => SearchWords.Match(search, line.ItemName, line.ItemNumber), line => line.ItemId);
        _show = _list.Toolbar.AddChoice(T("Auswahl", "Choice"), [T("Alle", "All"), T("Noch nicht gezählt", "Not counted yet"), T("Mit Abweichung", "With a difference")], 170);
        _list.Arrange = lines => lines.Where(line => _show.SelectedIndex switch { 1 => line.Counted is null, 2 => line.Difference is not (null or 0), _ => true });
        _list.Table
            .AddColumn(T("Artikel", "Item"), "*", line => MatTable.TwoLineCell(line.ItemName, line.ItemNumber))
            .AddColumn(T("Einheit", "Unit"), "90", line => MatTable.TextCell(line.Unit, "Mat.TextMuted"))
            .AddColumn(T("Erwartet", "Expected"), "100", line => BizCells.Quantity(line.Expected), alignRight: true)
            .AddColumn(T("Gezählt", "Counted"), "100", line => MatTable.NumberCell(line.Counted is { } counted ? Formats.Quantity(counted) : "–", isStrong: true), alignRight: true)
            .AddColumn(T("Abweichung", "Difference"), "110", DifferenceCell, alignRight: true);
        _list.Table.ItemActivated += (_, _) => CountChosen();
        _list.Table.SelectionChanged += (_, _) => Refresh();
        SaveButton.IsVisible = false; // each number is saved where it is typed
        CountButton.Click += (_, _) => CountNext();
        OneButton.Click += (_, _) => CountChosen();
        AddButton.Click += (_, _) => Count(null);
        PostButton.Click += async (_, _) => await PostAsync();
        DiscardButton.Click += async (_, _) => await DiscardAsync();
        SetFurtherButtons([CountButton, OneButton, PostButton], [], [DiscardButton]);
        Page.AddHeaderButton(AddButton);
        Page.AddHeaderButton(_pill);
        Page.SetToolbar(_list.Toolbar);
        Show(_list.Table);
        ((DockPanel)Page.Body!).Children.Insert(0, Ui.Docked(_list.Pager, Dock.Bottom));
        Fill();
    }

    internal MatTable<StocktakeLineDto> Table => _list.Table;

    internal ComboBox ShowChoice => _show;

    internal Button CountButton { get; } = Ui.Button("list-checks", T("Weiterzählen", "Go on counting"), "MatButton.Primary");

    internal Button OneButton { get; } = Ui.Button("edit", T("Zählen", "Count"));

    internal Button AddButton { get; } = Ui.Button("plus", T("Artikel ergänzen", "Add an item"));

    internal Button PostButton { get; } = Ui.Button("lock", T("Abschließen", "Close"));

    internal Button DiscardButton { get; } = Ui.Button("trash", T("Verwerfen", "Discard"), "MatButton.Danger");

    public override PageSubject? Subject => new(StocktakeService.Type, _id);

    public override bool IsWholeRecord => true;

    protected override bool IsThere => _stocktake is not null;

    protected override string? ReasonNotToSave => _stocktake is { Status: StocktakeStatus.Posted } ? T("Diese Inventur ist abgeschlossen und ändert sich nicht mehr.", "This stocktake is closed and doesn’t change any more.") : null;

    protected override string? WebUrl => ShellService.WebUrlOf(StocktakeService.Type, _id);

    public static MatStatePill Pill(StocktakeDto stocktake) => stocktake.Status == StocktakeStatus.Posted ? new MatStatePill(T("Abgeschlossen", "Closed"), "lock", MatTone.Success)
        : new MatStatePill(T("Wird gezählt", "Being counted"), "edit", MatTone.Info);

    public static (string Title, string Message) QuestionBeforeDiscarding(StocktakeDto stocktake) =>
        (T("Diese Inventur verwerfen?", "Discard this stocktake?"), F("Es wird nichts gebucht, {0} gezählte Artikel sind danach weg.", "Nothing is booked, {0} counted items are gone after that.", stocktake.Counted));

    public override void TakeFocus(NavigationMethod method) => _list.Table.FocusChosen(method);

    protected override Task SaveAsync() => Task.CompletedTask;

    protected override void OnSaved(bool isUntouched)
    {
    }

    protected override Task ReloadAsync(ConflictException conflict)
    {
        _attempts.Clear();
        Fill();
        return Task.CompletedTask;
    }

    protected override void OnRecordsChanged() => Fill();

    protected override void Refresh()
    {
        base.Refresh();
        if (_list is null) // the frame asks once before the page is made
        {
            return;
        }

        SaveButton.IsVisible = DeleteButton.IsVisible = false;
        var (canChange, isOpen) = (CanChange && !IsBusy && _stocktake is not null, _stocktake is { Status: StocktakeStatus.Open });
        foreach (var button in new[] { CountButton, OneButton, AddButton, PostButton, DiscardButton })
        {
            button.IsVisible = isOpen;
            button.IsEnabled = canChange;
        }

        CountButton.IsEnabled = canChange && StocktakeService.NextOf(_stocktake!) is not null;
        OneButton.IsEnabled = canChange && _list.Table.SelectedItem is not null;
        PostButton.IsEnabled = canChange && _stocktake!.Counted > 0;
    }

    private static TextBlock DifferenceCell(StocktakeLineDto line)
    {
        var cell = MatTable.NumberCell(line.Difference is { } difference ? StockPages.Signed(difference) : "–");
        return line.Difference is not (null or 0) ? cell.Use(TextBlock.ForegroundProperty, "Mat.DangerText") : cell;
    }

    private void Fill()
    {
        _stocktake = StocktakeService.Find(_id);
        Page.Title = _stocktake is null ? T("Diese Inventur ist nicht hier", "This stocktake is not here") : F("Inventur {0}", "Stocktake {0}", StockService.NameOfLocation(_stocktake.LocationId, _stocktake.LocationName));
        Page.Subtitle = _stocktake is null ? null : F("vom {0} · {1} von {2} gezählt", "of {0} · {1} of {2} counted", Formats.Date(_stocktake.CountDate), _stocktake.Counted, _stocktake.Lines)
            + (_stocktake.Differences == 1 ? T(" · 1 Abweichung", " · 1 difference") : _stocktake.Differences > 1 ? F(" · {0} Abweichungen", " · {0} differences", _stocktake.Differences) : "");
        _pill.Content = _stocktake is null ? null : Pill(_stocktake);
        _list.Table.EmptyText = _stocktake is null ? T("Verworfen, oder noch nicht auf diesem Computer.", "Discarded, or not on this computer yet.") : T("Nichts gefunden", "Nothing found");
        _list.Refresh();
        MarkClean();
        Refresh();
    }

    /// <summary>An item was scanned: one more of it is counted, and its row is the chosen one.</summary>
    public void TakeScan(string code)
    {
        if (!IsAtHome || !CanChange || _stocktake is null)
        {
            Page.Message.Show(ReasonNotToSave ?? Note ?? Scans.NothingHere, MatInfoSeverity.Warning);
            return;
        }

        _scans.Add(code);
    }

    internal override bool IsLoading => base.IsLoading || _scans?.IsRunning == true;

    private async Task<bool> CountScannedAsync(ItemDto item, WriteAttempt attempt)
    {
        await IdleAsync();
        if (!IsAtHome)
        {
            return false;
        }

        decimal counted = 0;
        if (!await RunAsync(null, async () => counted = await StocktakeService.CountOneAsync(_id, item.Id, attempt)))
        {
            return false;
        }

        _list.ChosenKey = item.Id;
        Fill();
        Page.Message.Show(F("„{0}“: {1} gezählt", "“{0}”: {1} counted", item.Name, Formats.Quantity(counted)), MatInfoSeverity.Success);
        return true;
    }

    private void CountNext()
    {
        if (_stocktake is { } stocktake && StocktakeService.NextOf(stocktake) is { } next)
        {
            Count(next.ItemId);
        }
    }

    private void CountChosen()
    {
        if (OneButton.IsEnabled && OneButton.IsVisible && _list.Table.SelectedItem is { } line)
        {
            Count(line.ItemId);
        }
    }

    private void Count(Guid? item)
    {
        _list.ChosenKey = item ?? _list.ChosenKey;
        Ui.MainOf(this)?.Show(StockService.MenuKey, new StocktakeCountForm(_id, item) { Said = (text, chosen) =>
        {
            _list.ChosenKey = chosen;
            Page.Message.Show(text, MatInfoSeverity.Success);
        } });
    }

    private WriteAttempt AttemptFor(string what) => _attempts.TryGetValue(what, out var attempt) ? attempt : _attempts[what] = new WriteAttempt();

    private async Task PostAsync()
    {
        if (_stocktake is not { } stocktake)
        {
            return;
        }

        var left = stocktake.Lines - stocktake.Counted;
        var message = left switch
        {
            0 => T("Danach ändert sich die Inventur nicht mehr.", "The stocktake doesn’t change any more after that."),
            1 => T("1 Artikel ist nicht gezählt und bleibt, wie er ist.", "1 item is not counted and stays as it is."),
            _ => F("{0} Artikel sind nicht gezählt und bleiben, wie sie sind.", "{0} items are not counted and stay as they are.", left),
        };
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Abweichungen buchen und abschließen?", "Book the differences and close?"), message, T("Abschließen", "Close"), icon: "lock"))
        {
            await RunAsync(PostButton, () => StocktakeService.PostAsync(_id, stocktake.Revision, AttemptFor("post")), T("Abgeschlossen, die Abweichungen sind gebucht.", "Closed, the differences are booked."));
        }
    }

    private async Task DiscardAsync()
    {
        if (_stocktake is not { } stocktake)
        {
            return;
        }

        var (title, message) = QuestionBeforeDiscarding(stocktake);
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), title, message, T("Verwerfen", "Discard"), isDestructive: true)
            && await RunAsync(DiscardButton, () => StocktakeService.DiscardAsync(_id, stocktake.Revision, AttemptFor("discard"))))
        {
            Ui.MainOf(this)?.GoBack();
        }
    }
}

/// <summary>
/// One item of a stocktake: what the books say and how many somebody counted. "Speichern und nächste" goes on with the next one nobody counted, so a whole shelf is typed without the mouse. It names no
/// revision: several people can count at once.
/// </summary>
internal sealed class StocktakeCountForm : FormPage
{
    private readonly Guid _stocktake;
    private readonly RecordPicker? _picker;
    private readonly TextBox _counted;
    private readonly MatFormField _countedField;
    private Guid? _item;
    private StocktakeDto? _saved;
    private decimal? _shown; // the number the field began with
    private bool _goesOn;

    /// <param name="stocktake">The stocktake.</param>
    /// <param name="item">The item; null: one that is on the shelf and not on the list.</param>
    public StocktakeCountForm(Guid stocktake, Guid? item)
        : base(StockService.BookRight)
    {
        (_stocktake, _item) = (stocktake, item);
        _counted = Input(new TextBox());
        _countedField = Fields.Add("counted", T("Gezählt", "Counted"), _counted);
        if (item is null)
        {
            _picker = Input(new RecordPicker(StockPages.FindItems, T("Name oder Nummer", "Name or number")));
            _picker.ChosenChanged += (_, _) => Calculate();
            Show(Rows(Fields.Add("itemId", T("Artikel *", "Item *"), _picker), _countedField));
        }
        else
        {
            Show(Rows(_countedField));
        }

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
        _counted.TextChanged += (_, _) => Calculate();
        Fill();
    }

    /// <summary>What the list says when the person comes back, and the item it chooses.</summary>
    public Action<string, Guid>? Said { get; init; }

    internal TextBox CountedBox => _counted;

    internal RecordPicker? ItemPicker => _picker;

    internal Button NextButton { get; } = Ui.Button("arrow-right", T("Speichern und nächste", "Save and next"));

    internal string? DifferenceLine => _countedField.Hint;

    public override PageSubject? Subject => new(StocktakeService.Type, _stocktake);

    protected override bool IsThere => false;

    protected override bool HoldsInput => true;

    protected override string? ReasonNotToSave => StocktakeService.Find(_stocktake) is null or { Status: StocktakeStatus.Posted } ? T("Diese Inventur ist abgeschlossen und ändert sich nicht mehr.", "This stocktake is closed and doesn’t change any more.") : null;

    private StocktakeLineDto? Line => StocktakeService.Find(_stocktake)?.Items.FirstOrDefault(line => line.ItemId == (_item ?? _picker?.ChosenId));

    public override void TakeFocus(NavigationMethod method)
    {
        if (_picker is { ChosenId: null })
        {
            _picker.Focus(method);
        }
        else
        {
            _counted.Focus(method);
            _counted.SelectAll();
        }
    }

    protected override Task<bool> SettleInputAsync()
    {
        _picker?.Settle();
        return Task.FromResult(true);
    }

    protected override async Task SaveAsync()
    {
        var item = _item ?? _picker?.ChosenId ?? throw new BusinessException(T("Wähle den Artikel aus der Liste.", "Choose the item from the list."), "itemId");
        var counted = NumberIn(_counted, "counted");
        if (counted is null && (_goesOn || _picker is not null || _shown is null)) // an empty field takes a number back: only the one that stood there
        {
            throw new BusinessException(T("Gib ein, wie viele du gezählt hast.", "Enter how many you counted."), "counted");
        }

        _saved = await StocktakeService.SaveCountsAsync(_stocktake, [new StocktakeCountInput(item, counted)], null, Attempt);
        _last = item;
    }

    private Guid _last;

    protected override void OnSaved(bool isUntouched)
    {
        var next = StocktakeService.NextOf(_saved!, _last);
        if (_goesOn && next is not null && _picker is null)
        {
            _item = next.ItemId;
            Fill();
            Ui.Post(() => TakeFocus(NavigationMethod.Tab));
            return;
        }

        if (_goesOn && _picker is not null)
        {
            _picker.Set(null, null);
            _counted.Text = "";
            MarkClean();
            Page.Message.Show(T("Gespeichert.", "Saved."), MatInfoSeverity.Success);
            Ui.Post(() => TakeFocus(NavigationMethod.Tab));
            return;
        }

        Said?.Invoke(_saved!.Counted == _saved.Lines ? T("Alles gezählt. Du kannst die Inventur abschließen.", "Everything is counted. You can close the stocktake.") : T("Gespeichert.", "Saved."), _last);
        Ui.MainOf(this)?.GoBack();
    }

    protected override void OnRecordsChanged()
    {
        // several people count at once: the number of another one never comes into a field somebody is typing in, the hint names it
        if (!HasUnsavedInput && _picker is null && !_counted.IsKeyboardFocusWithin)
        {
            Fill();
        }
        else
        {
            ShowHead();
            Calculate();
        }
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (_countedField is not null) // the frame asks once before the page is made
        {
            NextButton.IsEnabled = SaveButton.IsEnabled;
        }
    }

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

    private void Fill()
    {
        ShowHead();
        _shown = Line?.Counted;
        _counted.Text = Formats.Number(_shown);
        MarkClean();
        Calculate();
    }

    private void ShowHead()
    {
        var stocktake = StocktakeService.Find(_stocktake);
        var line = Line;
        Page.Title = _picker is not null ? T("Artikel ergänzen", "Add an item") : line?.ItemName ?? "";
        Page.Subtitle = string.Join(" · ", new[] { line?.ItemNumber, stocktake is null ? null : F("Inventur {0}", "Stocktake {0}", StockService.NameOfLocation(stocktake.LocationId, stocktake.LocationName)),
            stocktake is null ? null : F("{0} von {1} gezählt", "{0} of {1} counted", stocktake.Counted, stocktake.Lines) }.Where(word => !string.IsNullOrWhiteSpace(word)));
    }

    private void Calculate()
    {
        var line = Line;
        var typed = Formats.ReadNumber(_counted.Text);
        _countedField.Hint = line is null ? null : F("erwartet {0} {1}", "expected {0} {1}", Formats.Quantity(line.Expected), line.Unit).TrimEnd()
            + (typed is { } counted ? F(", Abweichung {0}", ", difference {0}", StockPages.Signed(counted - line.Expected)) : "")
            + (line.Counted is { } there && there != typed ? F(", schon gezählt: {0}", ", already counted: {0}", Formats.Quantity(there)) : "");
    }
}
