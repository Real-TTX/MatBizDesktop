using Avalonia.Controls;
using Avalonia.Input;
using MatBiz.Contracts.Items;
using MatBiz.Contracts.Stock;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// What the pages that book something have in common: the item, the location, how many, what is there now and what will be there afterwards, and "Buchen und nächste" for a whole pile of goods without
/// the mouse. Booked is booked: such a page has nothing to come back to, the next one begins empty.
/// </summary>
internal abstract class StockBookPage : FormPage
{
    private readonly Action<string>? _said;
    private bool _goesOn;

    /// <param name="title">The title.</param>
    /// <param name="word">The word on the button.</param>
    /// <param name="item">The item to begin with; null: the person picks one.</param>
    /// <param name="said">Takes the sentence that says what was booked, for the page before.</param>
    protected StockBookPage(string title, string word, Guid? item, Action<string>? said)
        : base(StockService.BookRight)
    {
        _said = said;
        Page.Title = title;
        SaveButton.Content = new MatIconLabel { Icon = "check", Text = word };
        Item = Input(new RecordPicker(StockPages.FindItems, T("Name oder Nummer", "Name or number")));
        Item.Set(item, item is { } known ? ItemService.Find(known)?.Name : null);
        ItemField = Fields.Add("itemId", T("Artikel *", "Item *"), Item);
        Quantity = Input(new TextBox());
        NoteBox = Input(new TextBox { MaxLength = 500 });
        NextButton = Ui.Button("arrow-right", F("{0} und nächste", "{0} and next", word));
        ToolTip.SetTip(NextButton, $"{Ui.CommandKey.Name}+{T("Eingabe", "Enter")}");
        NextButton.Click += async (_, _) => await SaveAndGoOnAsync();
        SetFurtherButtons([NextButton], [], []);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == Ui.CommandKey.Modifier)
            {
                e.Handled = true;
                _ = SaveAndGoOnAsync();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Item.ChosenChanged += (_, _) => Calculate();
        Quantity.TextChanged += (_, _) => Calculate();
    }

    internal Button NextButton { get; }

    internal RecordPicker Item { get; }

    internal TextBox Quantity { get; }

    internal TextBox NoteBox { get; }

    internal MatFormField ItemField { get; }

    protected override bool IsThere => false;

    protected override bool HoldsInput => true;

    /// <summary>The keyboard goes on at the first field that is still empty.</summary>
    public override void TakeFocus(NavigationMethod method)
    {
        if (Item.ChosenId is null)
        {
            Item.Focus(method);
        }
        else
        {
            Quantity.Focus(method);
        }
    }

    protected override Task<bool> SettleInputAsync()
    {
        Item.Settle();
        return Task.FromResult(true);
    }

    protected sealed override async Task SaveAsync() => Booked = SayingOf(await BookAsync());

    /// <summary>Books what stands in the fields.</summary>
    protected abstract Task<MovementDto> BookAsync();

    /// <summary>„+12 Rolle Lautsprecherkabel gebucht, da sind jetzt 14.“</summary>
    protected virtual string SayingOf(MovementDto movement) => F("{0} {1} „{2}“ gebucht, da sind jetzt {3}.", "{0} {1} “{2}” booked, now there are {3}.", StockPages.Signed(movement.Quantity), movement.Unit, movement.ItemName, Formats.Quantity(movement.Balance));

    /// <summary>Everything a page has besides the item, the quantity and the note begins anew too.</summary>
    protected virtual void Clear()
    {
    }

    /// <summary>What is there and what will be, below the fields.</summary>
    protected abstract void Calculate();

    protected override void OnSaved(bool isUntouched)
    {
        if (!_goesOn)
        {
            _said?.Invoke(Booked);
            Ui.MainOf(this)?.GoBack();
            return;
        }

        Item.Set(null, null);
        (Quantity.Text, NoteBox.Text) = ("", "");
        Clear();
        MarkClean();
        Calculate();
        Page.Message.Show(Booked, MatInfoSeverity.Success);
        Ui.Post(() => TakeFocus(NavigationMethod.Tab));
    }

    protected override void OnRecordsChanged() => Calculate();

    protected override void Refresh()
    {
        base.Refresh();
        if (NextButton is not null) // the frame asks once before the page is made
        {
            NextButton.IsEnabled = SaveButton.IsEnabled;
        }
    }

    /// <summary>What the page says once it is booked.</summary>
    private string Booked { get; set; } = "";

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

    /// <summary>The words that name no item are an error, not a booking without one.</summary>
    protected Guid? ChosenItem() => Item.ChosenId is null && !string.IsNullOrWhiteSpace(Item.Text) ? throw new BusinessException(T("Wähle den Artikel aus der Liste.", "Choose the item from the list."), "itemId") : Item.ChosenId;

    /// <summary>What is there of the chosen item at a location, in words.</summary>
    protected string? OnHandText(Guid? location, decimal change = 0)
    {
        if (Item.ChosenId is not { } item)
        {
            return null;
        }

        var level = StockService.LevelOf(item);
        var unit = level?.Unit ?? ItemService.Find(item)?.UnitLabel ?? "";
        var there = location is null ? level?.OnHand ?? 0 : level?.Locations.FirstOrDefault(at => at.LocationId == location)?.OnHand ?? 0;
        return change == 0 ? F("da sind {0} {1}", "there are {0} {1}", Formats.Quantity(there), unit).TrimEnd()
            : F("da sind {0} {1}, danach {2}", "there are {0} {1}, {2} afterwards", Formats.Quantity(there), unit, Formats.Quantity(there + change));
    }
}

/// <summary>Goods that come in or go out without a document.</summary>
internal sealed class StockBookingForm : StockBookPage
{
    private readonly bool _isReceipt;
    private readonly ComboBox _location;
    private readonly TextBox _cost;
    private readonly CalendarDatePicker _day;
    private readonly MatFormField _place;
    private readonly MatFormField _quantityField;

    /// <param name="isReceipt">They come in.</param>
    /// <param name="item">The item to begin with.</param>
    /// <param name="location">The location to begin with; null: the default one.</param>
    /// <param name="said">Takes the sentence that says what was booked.</param>
    public StockBookingForm(bool isReceipt, Guid? item = null, Guid? location = null, Action<string>? said = null)
        : base(isReceipt ? T("Zugang", "Receipt") : T("Abgang", "Issue"), T("Buchen", "Book"), item, said)
    {
        _isReceipt = isReceipt;
        _location = Input(ChoiceBox.New());
        _cost = Input(new TextBox());
        _day = Input(DateInput.New());
        StockPages.SetLocations(_location, location);
        _location.SelectionChanged += (_, _) => Calculate();
        _place = Fields.Add("locationId", T("Lagerort", "Location"), _location);
        _place.IsVisible = StockService.Locations().Count > 0;
        _quantityField = Fields.Add("quantity", T("Menge *", "Quantity *"), Quantity);
        var cost = Fields.Add("unitCost", T("Einstand je Einheit", "Cost per unit"), _cost, T("Leer lassen, wenn sich der Durchschnitt nicht ändern soll.", "Leave it empty if the average should not change."));
        cost.IsVisible = isReceipt && ItemService.SeesPurchasePrices;
        Page.Subtitle = _place.IsVisible ? null : T("Der erste Zugang legt das Hauptlager an.", "The first receipt creates the main location.");
        Show(Rows(ItemField, MatFormFields.Pair(_quantityField, _place), MatFormFields.Pair(Fields.Add("movementDate", T("Datum", "Date"), _day, T("leer: heute", "empty: today")), cost), Fields.Add("note", T("Bemerkung", "Note"), NoteBox)));
        MarkClean();
        Calculate();
    }

    internal ComboBox LocationChoice => _location;

    internal TextBox CostBox => _cost;

    /// <summary>The line below the quantity (tests).</summary>
    internal string? OnHandLine => _quantityField.Hint;

    protected override void OnRecordsChanged()
    {
        FollowLocations();
        base.OnRecordsChanged();
    }

    protected override Task<MovementDto> BookAsync()
    {
        FollowLocations();
        var item = ChosenItem();
        var quantity = NumberIn(Quantity, "quantity");
        if (quantity < 0)
        {
            throw new BusinessException(T("Die Menge muss größer als 0 sein.", "The quantity must be more than 0."), "quantity");
        }

        return StockService.BookAsync(new BookingInput
        {
            ItemId = item, LocationId = StockPages.LocationIn(_location), Quantity = _isReceipt ? quantity : -quantity, UnitCost = _isReceipt && ItemService.SeesPurchasePrices ? NumberIn(_cost, "unitCost") : null,
            MovementDate = DateInput.Read(_day, "movementDate"), Note = TextIn(NoteBox),
        }, Attempt);
    }

    protected override void Clear() => _cost.Text = "";

    /// <summary>The first receipt of a company made its main location: from then on a booking names one, so the field is there too.</summary>
    private void FollowLocations()
    {
        if (_place.IsVisible || StockService.Locations().Count == 0)
        {
            return;
        }

        var wasUntouched = !HasUnsavedInput;
        StockPages.SetLocations(_location, null);
        (_place.IsVisible, Page.Subtitle) = (true, null);
        if (wasUntouched)
        {
            MarkClean();
        }
    }

    protected override void Calculate()
    {
        if (_quantityField is not null)
        {
            var typed = Formats.ReadNumber(Quantity.Text) ?? 0;
            _quantityField.Hint = OnHandText(StockPages.LocationIn(_location), _isReceipt ? typed : -typed);
        }
    }
}

/// <summary>Goods that go from one location to another.</summary>
internal sealed class StockTransferForm : StockBookPage
{
    private readonly ComboBox _from;
    private readonly ComboBox _to;
    private readonly MatFormField _quantityField;
    private readonly MatFormField _toField;

    public StockTransferForm(Guid? item = null, Guid? from = null, Action<string>? said = null)
        : base(T("Umbuchen", "Transfer"), T("Umbuchen", "Transfer"), item, said)
    {
        (_from, _to) = (Input(ChoiceBox.New()), Input(ChoiceBox.New()));
        StockPages.SetLocations(_from, from);
        var others = StockService.Locations().Where(location => location.Id != StockPages.LocationIn(_from)).ToList();
        ChoiceBox.Set(_to, StockService.Locations().Select(location => new ChoiceEntry(location.Id.ToString("D"), location.Name)), others.Count == 1 ? others[0].Id.ToString("D") : null, others.Count == 1 ? null : T("Bitte wählen", "Please choose"));
        _quantityField = Fields.Add("quantity", T("Menge *", "Quantity *"), Quantity);
        _toField = Fields.Add("toLocationId", T("Nach *", "To *"), _to);
        foreach (var choice in new[] { _from, _to })
        {
            choice.SelectionChanged += (_, _) => Calculate();
        }

        Show(Rows(ItemField, MatFormFields.Pair(Fields.Add("fromLocationId", T("Von *", "From *"), _from), _toField), _quantityField, Fields.Add("note", T("Bemerkung", "Note"), NoteBox)));
        MarkClean();
        Calculate();
    }

    internal ComboBox FromChoice => _from;

    internal ComboBox ToChoice => _to;

    internal string? OnHandLine => _quantityField.Hint;

    protected override string? ReasonNotToSave => StockService.Locations().Count < 2 ? T("Es gibt nur einen Lagerort.", "There is only one location.") : null;

    protected override Task<MovementDto> BookAsync() => StockService.TransferAsync(new TransferInput
    {
        ItemId = ChosenItem(), FromLocationId = StockPages.LocationIn(_from), ToLocationId = StockPages.LocationIn(_to), Quantity = NumberIn(Quantity, "quantity"), Note = TextIn(NoteBox),
    }, Attempt);

    /// <summary>The answer is the half that went out.</summary>
    protected override string SayingOf(MovementDto movement) => F("{0} {1} „{2}“ von {3} nach {4} umgebucht.", "{0} {1} “{2}” moved from {3} to {4}.", Formats.Quantity(Math.Abs(movement.Quantity)), movement.Unit, movement.ItemName,
        movement.LocationName, (_to.SelectedItem as ChoiceEntry)?.Label ?? "");

    protected override void Calculate()
    {
        if (_quantityField is not null)
        {
            var typed = Formats.ReadNumber(Quantity.Text) ?? 0;
            _quantityField.Hint = OnHandText(StockPages.LocationIn(_from), -typed);
            _toField.Hint = StockPages.LocationIn(_to) is { } to ? OnHandText(to, typed) : null;
        }
    }
}

/// <summary>Somebody counted one item at one location: the difference to the books is booked.</summary>
internal sealed class StockCountForm : StockBookPage
{
    private readonly ComboBox _location;
    private readonly MatFormField _quantityField;

    public StockCountForm(Guid? item = null, Guid? location = null, Action<string>? said = null)
        : base(T("Bestand zählen", "Count the stock"), T("Buchen", "Book"), item, said)
    {
        _location = Input(ChoiceBox.New());
        StockPages.SetLocations(_location, location);
        _location.SelectionChanged += (_, _) => Calculate();
        _quantityField = Fields.Add("counted", T("Gezählt *", "Counted *"), Quantity);
        Show(Rows(ItemField, MatFormFields.Pair(Fields.Add("locationId", T("Lagerort", "Location"), _location), _quantityField), Fields.Add("note", T("Bemerkung", "Note"), NoteBox)));
        MarkClean();
        Calculate();
    }

    internal string? DifferenceLine => _quantityField.Hint;

    protected override Task<MovementDto> BookAsync() =>
        StockService.CountAsync(new CountInput { ItemId = ChosenItem(), LocationId = StockPages.LocationIn(_location), Counted = NumberIn(Quantity, "counted"), Note = TextIn(NoteBox) }, Attempt);

    protected override void Calculate()
    {
        if (_quantityField is null)
        {
            return;
        }

        var there = Item.ChosenId is { } item ? StockService.LevelOf(item)?.Locations.FirstOrDefault(at => at.LocationId == StockPages.LocationIn(_location))?.OnHand ?? 0 : 0;
        _quantityField.Hint = Item.ChosenId is null ? null : F("erwartet {0}", "expected {0}", Formats.Quantity(there))
            + (Formats.ReadNumber(Quantity.Text) is { } counted ? F(", Abweichung {0}", ", difference {0}", StockPages.Signed(counted - there)) : "");
    }
}

/// <summary>When an item is to be ordered again, and up to how many.</summary>
internal sealed class ReorderLevelForm : FormPage
{
    private readonly Guid _item;
    private readonly TextBox _level;
    private readonly TextBox _target;
    private StockLevelDto? _shown;

    public ReorderLevelForm(Guid item)
        : base(StockService.ManageRight)
    {
        _item = item;
        (_level, _target) = (Input(new TextBox()), Input(new TextBox()));
        Page.Title = T("Meldebestand", "Reorder level");
        Show(Rows(
            Fields.Add("reorderLevel", T("Meldebestand", "Reorder level"), _level, T("Unter diesem Bestand meldet sich das Lager.", "Below this stock you get a notice.")),
            Fields.Add("targetLevel", T("Auffüllen bis", "Fill up to"), _target, T("So viel soll nach dem Nachbestellen da sein.", "So many should be there after reordering."))));
        Fill();
    }

    internal TextBox LevelBox => _level;

    internal TextBox TargetBox => _target;

    protected override bool IsThere => false; // it is a value of the item, nothing of its own to delete

    protected override Task SaveAsync() =>
        StockService.SetReorderLevelAsync(_item, new ReorderInput { ReorderLevel = NumberIn(_level, "reorderLevel"), TargetLevel = NumberIn(_target, "targetLevel"), Revision = _shown?.Revision }, Attempt);

    protected override void OnSaved(bool isUntouched) => Ui.MainOf(this)?.GoBack();

    protected override Task ReloadAsync(ConflictException conflict)
    {
        Fields.Clear();
        Attempt.StartAnew();
        Fill();
        return Task.CompletedTask;
    }

    protected override void OnRecordsChanged()
    {
        var now = StockService.LevelOf(_item);
        if (!HasUnsavedInput && now is not null && (_shown is null || !Cache.IsSame(now, _shown)))
        {
            Fill();
        }
    }

    private void Fill()
    {
        _shown = StockService.LevelOf(_item);
        var item = ItemService.Find(_item);
        var unit = _shown?.Unit ?? item?.UnitLabel ?? "";
        Page.Subtitle = $"{item?.Name ?? _shown?.ItemName} · {F("da sind {0} {1}", "there are {0} {1}", Formats.Quantity(_shown?.OnHand ?? 0), unit)}".TrimEnd();
        (_level.Text, _target.Text) = (Formats.Number(_shown?.ReorderLevel), Formats.Number(_shown?.TargetLevel));
        MarkClean();
    }
}
