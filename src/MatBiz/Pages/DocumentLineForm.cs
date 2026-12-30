using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Items;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// A line of a document on its own page: an item from the list or words of one's own, how many, at what price. "Speichern und nächste" goes on with the line after it, or with a new one, so a whole order
/// is typed without the mouse. The document is saved as a whole each time; what the page does not show of the line goes back as it came.
/// </summary>
internal sealed class DocumentLineForm : FormPage, IScanTarget
{
    private readonly DocumentTypeInfo _type;
    private readonly RecordPicker? _item;
    private readonly TextBox _name;
    private readonly TextBox _description;
    private readonly TextBox _quantity;
    private readonly ComboBox _unit;
    private readonly TextBox _price;
    private readonly TextBox _discount;
    private readonly TextBox _supplierSku = new();
    private readonly ComboBox _taxCase;
    private readonly ComboBox _rateClass;
    private readonly TextBlock _amount = new() { FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _priceNote = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
    private DocumentDto _document;
    private DocumentLineInput _line = new();
    private DocumentLineKind _kind;
    private DocumentLineDto? _source; // the line of the order or quote before it, when somebody opened that here
    private IReadOnlyList<ItemPriceDto> _tiers = [];
    private AnswerState? _tiersAnswer; // null: the prices for quantities and groups are still on their way
    private Task _taking = Task.CompletedTask;
    private (Guid Item, DocumentLineInput Line)? _offer; // what the supplier takes for the chosen item, in a document the company buys with
    private decimal? _listPrice; // what the item costs by its prices: while the field shows that, it follows the quantity
    private string? _itsName; // the name the item brought: words typed in its place take the place of that name too
    private bool _isFilling;
    private bool _isShowingPrice;
    private bool _isPriceTyped;
    private bool _goesOn;

    /// <param name="document">The document as it was saved last.</param>
    /// <param name="line">The line; null: a new one at the end.</param>
    /// <param name="kind">What a new one is.</param>
    public DocumentLineForm(DocumentDto document, Guid? line, DocumentLineKind kind)
        : base(DocumentKinds.Of(document.TypeId).WriteRight, DocumentKinds.Of(document.TypeId).WriteRight)
    {
        (_document, _type) = (document, DocumentKinds.Of(document.TypeId));
        _kind = document.Lines.FirstOrDefault(known => known.Id == line)?.Kind ?? kind;
        _name = new TextBox();
        _description = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 220 };
        (_quantity, _price, _discount) = (new TextBox(), new TextBox(), new TextBox());
        (_unit, _taxCase, _rateClass) = (ChoiceBox.New(), ChoiceBox.New(), ChoiceBox.New());
        if (_kind == DocumentLineKind.Text)
        {
            Input(_name);
            Input(_description);
            Show(Rows(Fields.Add("name", "Text *", _name), Fields.Add("description", T("Weiterer Text", "Further text"), _description)));
        }
        else
        {
            _item = Input(new RecordPicker(FindItems, T("Name, Nummer oder ein eigener Text", "Name, number, or words of your own")));
            foreach (var input in (Control[])[_name, _description, _quantity, _unit, _price, _discount, _taxCase, _rateClass, .. _type.IsPurchase ? [_supplierSku] : Array.Empty<Control>()])
            {
                Input(input);
            }

            var sum = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 14, 0, 0), Children = { Ui.Text(T("Gesamt", "Total"), "MatText.Muted"), _amount, _priceNote } };
            ((TextBlock)sum.Children[0]).VerticalAlignment = VerticalAlignment.Center;
            Show(Rows([
                Fields.Add("itemId", T("Artikel", "Item"), _item),
                Fields.Add("name", T("Bezeichnung *", "Name *"), _name),
                MatFormFields.Pair(Fields.Add("quantity", T("Menge", "Quantity"), _quantity), Fields.Add("unit", T("Einheit", "Unit"), _unit)),
                MatFormFields.Pair(Fields.Add("unitPrice", document.PriceMode == PriceMode.Gross ? T("Einzelpreis (brutto)", "Unit price (gross)") : T("Einzelpreis (netto)", "Unit price (net)"), _price), Fields.Add("discountPercent", T("Rabatt in %", "Discount in %"), _discount)),
                MatFormFields.Pair(Fields.Add("rateClass", T("Umsatzsteuer", "VAT"), _rateClass), Fields.Add("taxCase", T("Steuerfall", "Tax case"), _taxCase)),
                .. (_type.IsPurchase ? [Fields.Add("supplierSku", T("Nummer beim Lieferanten", "The supplier’s item number"), _supplierSku)] : Array.Empty<Control>()),
                Fields.Add("description", T("Beschreibung", "Description"), _description),
                sum]));
            _item.ChosenChanged += (_, _) => _taking = TakeItemAsync();
            _item.LostFocus += (_, _) =>
            {
                if (!_item.IsDropDownOpen) // still open, the focus only went into the list: an entry is being clicked
                {
                    TakeWords();
                }
            };
            _quantity.TextChanged += (_, _) => FollowQuantity();
            _price.TextChanging += (_, _) => _isPriceTyped = !_isShowingPrice && !_isFilling;
            _price.TextChanged += (_, _) => Calculate();
            _discount.TextChanged += (_, _) => Calculate();
        }

        NextButton = Ui.Button("arrow-right", T("Speichern und nächste", "Save and next"));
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
        Fill(line);
        Refresh();
    }

    /// <summary>A line was saved: the document chooses it when the person comes back.</summary>
    public Action<Guid>? Saved { get; init; }

    internal override bool IsLoading => base.IsLoading || !_taking.IsCompleted;

    internal Button NextButton { get; }

    internal RecordPicker? ItemPicker => _item;

    internal TextBox NameBox => _name;

    internal TextBox DescriptionBox => _description;

    internal TextBox QuantityBox => _quantity;

    internal TextBox PriceBox => _price;

    internal TextBox DiscountBox => _discount;

    internal TextBox SupplierSkuBox => _supplierSku;

    internal ComboBox UnitChoice => _unit;

    internal string AmountText => _amount.Text ?? "";

    internal string PriceNote => _priceNote.Text ?? "";

    public override PageSubject? Subject => new(_document.TypeId, _document.Id);

    protected override bool IsThere => _document.Lines.Any(line => line.Id == _line.Id);

    protected override bool CanWait => SyncService.CanSaveDraft(_type.Type) && _document.Phase == DocumentPhase.Draft && Outbox.EntryOf(_document.Id) is not { State: OutboxState.Conflict };

    /// <summary>A line goes with its document: the whole of that is saved, here or at the server.</summary>
    protected override bool CanDelete => CanChange;

    protected override string? ReasonNotToSave => IsAtHome && Outbox.ShownOf(_document.Id) is { State: OutboxState.Sent } ? Outbox.IsSent : _document.Phase == DocumentPhase.Draft ? null : T("Der Beleg ist festgeschrieben.", "The document is final.");

    /// <summary>The line takes a part of another document back: what it stands for is that of the original, only how many can be another number.</summary>
    private bool IsCounter => _document.Kind != DocumentKind.Regular && _line.SourceLineId is not null;

    /// <summary>The price in the field is only the one the item costs without quantity and group: the server did not say its other ones, and nobody typed a price.</summary>
    private bool IsPriceUnsure => _tiersAnswer == AnswerState.NotReached && _item?.ChosenId is { } id && !IsAgreed(id)
        && (string.IsNullOrWhiteSpace(_price.Text) || (!_isPriceTyped && (_listPrice is not null || Formats.ReadNumber(_quantity.Text) != _line.Quantity)));

    /// <summary>
    /// Without the server the draft may have the price of the item itself, the one the cache knows: the page says that those for quantities and customers are missing. An item without a price there has
    /// none, and somebody types it. So they do when another price stands in the field than that one: it was made for the quantity from before.
    /// </summary>
    private bool IsBasePrice => !SyncService.CanWrite && CanWait && _item?.ChosenId is { } id && ItemService.Find(id) is { } item && PriceOf(item) is { } price && Formats.ReadNumber(_price.Text) == price;

    /// <summary>The words in the field of the item, and its prices when they are still on their way or were not said.</summary>
    protected override async Task<bool> SettleInputAsync()
    {
        _item?.Settle();
        TakeWords();
        await AnsweredAsync();
        if (IsPriceUnsure && _item?.ChosenId is { } id && ItemService.Find(id) is { } item)
        {
            _taking = _listPrice is null && !string.IsNullOrWhiteSpace(_price.Text) ? KnowPricesAsync(item) : FollowPricesAsync(item); // the server did not answer then, now it may
            await AnsweredAsync();
        }

        return true;

        async Task AnsweredAsync()
        {
            while (!_taking.IsCompleted) // another item may be picked meanwhile
            {
                await _taking;
            }
        }
    }

    protected override async Task SaveAsync()
    {
        if (_item is { ChosenId: null } && !string.IsNullOrWhiteSpace(_item.Text))
        {
            throw new BusinessException(T("Wähle den Artikel aus der Liste.", "Choose the item from the list."), "itemId"); // the line has a name of its own, so these words would be lost
        }

        if (IsPriceUnsure && !IsBasePrice)
        {
            throw new BusinessException(!SyncService.CanWrite && CanWait ? NoPrice : T("Der Server hat den Preis nicht genannt. Gib ihn ein oder speichere noch einmal.", "The server did not say the price. Enter it or save again."), "unitPrice");
        }

        var line = Read();
        FieldProblem.Demand(DocumentService.ProblemsOf(line));
        var input = DocumentService.InputOf(_document);
        var isKnown = input.Lines.Any(known => known.Id == line.Id);
        _document = await DocumentService.SaveDraftAsync(_type.Type, _document.Id,
            input with { Lines = isKnown ? [.. input.Lines.Select(known => known.Id == line.Id ? line : known)] : [.. input.Lines, line] }, _document.Revision, Attempt, _document);
        _line = line;
    }

    protected override void OnSaved(bool isUntouched)
    {
        Saved?.Invoke(_line.Id!.Value);
        if (!_goesOn)
        {
            Ui.MainOf(this)?.GoBack();
            return;
        }

        if (!isUntouched)
        {
            return; // somebody typed on: it is still this line
        }

        var place = _document.Lines.ToList().FindIndex(line => line.Id == _line.Id);
        var next = _document.Lines.ElementAtOrDefault(place + 1);
        Page.Message.Show(F("Position {0} ist gespeichert.", "Line {0} is saved.", place + 1), MatInfoSeverity.Success);
        if (next is not null && next.Kind != _kind)
        {
            Ui.MainOf(this)?.GoBack(); // a text has other fields: the list shows where one is
            return;
        }

        Fill(next?.Id);
        Refresh();
        Ui.Post(() => TakeFocus(NavigationMethod.Tab));
    }

    /// <summary>The document is another one by now: the line as it is there, or back to the list when it is gone.</summary>
    protected override async Task ReloadAsync(ConflictException conflict)
    {
        if ((conflict.Current as DocumentDto ?? DocumentService.Find(_document.Id, _type.Type)) is not { } now)
        {
            await base.ReloadAsync(conflict);
            return;
        }

        var isKnown = IsThere;
        _document = now;
        Attempt.StartAnew();
        if (isKnown && !IsThere)
        {
            await base.ReloadAsync(conflict);
            return;
        }

        Fields.Clear();
        Fill(IsThere ? _line.Id : null); // a new line may be there too: its first try did arrive
        Refresh();
    }

    protected override void OnHoldChanged() => FollowDocument();

    protected override void OnRecordsChanged() => FollowDocument();

    /// <summary>The document was saved elsewhere, in another window or by somebody else: a line nobody typed in is the one it is there now, so it can be saved onto that state.</summary>
    private void FollowDocument()
    {
        if (HasUnsavedInput || !IsAtHome || DocumentService.Find(_document.Id, _type.Type) is not { } now || now.Revision < _document.Revision || (now.Revision == _document.Revision && Cache.IsSame(now, _document)))
        {
            return;
        }

        var isKnown = IsThere;
        _document = now;
        if (isKnown && !IsThere)
        {
            BackFromGone();
            return;
        }

        Fill(isKnown ? _line.Id : null);
        Refresh();
    }

    protected override async Task<bool> DeleteAsync()
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Position löschen?", "Delete the line?"), F("„{0}“ verschwindet aus dem Beleg.", "“{0}” goes from the document.", _line.Name ?? ""), T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        var input = DocumentService.InputOf(_document);
        return await PageActions.RunAsync(Page, () => DocumentService.SaveDraftAsync(_type.Type, _document.Id, input with { Lines = [.. input.Lines.Where(line => line.Id != _line.Id)] }, _document.Revision, new WriteAttempt(), _document),
            button: DeleteButton, conflict: Conflict, reload: ReloadAsync);
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (NextButton is not null) // the frame asks once before the page is made
        {
            NextButton.IsEnabled = SaveButton.IsEnabled;
            Calculate(); // whether the price is only the one of the item depends on the server
            SaveButton.IsVisible = NextButton.IsVisible = ReasonNotToSave is null;
            DeleteButton.IsVisible = DeleteButton.IsVisible && ReasonNotToSave is null;
        }
    }

    private IEnumerable<PickEntry> FindItems(string search) => _type.IsPurchase ? FindGoods(search) : ItemService.List().Where(item => item.Status != ItemStatus.Inactive && ItemService.Matches(item, search))
        .Select(item => new PickEntry(item.Id, item.Name, string.Join(" · ", new[] { item.Number, item.SalesPrice is { } price ? BizCells.MoneyText(price) : null }.Where(word => !string.IsNullOrWhiteSpace(word)))));

    /// <summary>What the company buys: the items this supplier has first, each with what the supplier takes. What it is sold for has no business here.</summary>
    private IEnumerable<PickEntry> FindGoods(string search) => ItemService.List().Where(item => item.Status != ItemStatus.Inactive && ItemService.Matches(item, search))
        .Select(item => (Item: item, Terms: PurchasingService.ConditionsOf(item.Id).FirstOrDefault(condition => condition.SupplierId == _document.ContactId))).OrderBy(entry => entry.Terms is null)
        .Select(entry => new PickEntry(entry.Item.Id, entry.Item.Name, string.Join(" · ", new[] { entry.Item.Number, entry.Terms?.SupplierSku, entry.Terms?.Price is { } price ? Formats.Money(price, entry.Terms.Currency) : null }.Where(word => !string.IsNullOrWhiteSpace(word)))));

    /// <summary>In a new line that is still empty the scanned item is the picked one; into another one nobody scans by mistake.</summary>
    public void TakeScan(string code)
    {
        try
        {
            if (_item is not { ChosenId: null, IsEffectivelyEnabled: true } || !string.IsNullOrWhiteSpace(_item.Text) || !string.IsNullOrWhiteSpace(_name.Text) || !CanChange || IsBusy)
            {
                Page.Message.Show(T("Speichere zuerst diese Position.", "Save this line first."), MatInfoSeverity.Info);
            }
            else if (ItemService.FindByCode(code) is not { } item)
            {
                Page.Message.Show(Scans.Unknown(code), MatInfoSeverity.Warning);
            }
            else
            {
                ItemService.DemandActive(item);
                Page.Message.Hide();
                _item.Pick(new PickEntry(item.Id, item.Name, item.Number));
            }
        }
        catch (BusinessException exception)
        {
            Page.Message.Show(exception.Message, MatInfoSeverity.Warning);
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

    private void Fill(Guid? id)
    {
        _isFilling = true;
        var known = _document.Lines.FirstOrDefault(line => line.Id == id);
        _line = known is not null ? DocumentService.LineInputOf(known) : new DocumentLineInput { Id = Guid.CreateVersion7(), Kind = _kind, Quantity = 1 };
        var place = known is null ? _document.Lines.Count + 1 : _document.Lines.ToList().IndexOf(known) + 1;
        Page.Title = known is null ? _kind == DocumentLineKind.Text ? T("Neuer Text", "New text") : T("Neue Position", "New line") : F("Position {0}", "Line {0}", place);
        Page.Subtitle = string.Join(" · ", new[] { $"{DocumentService.NameOf(_document.TypeId, _document.Kind)} {_document.Number ?? T("(Entwurf)", "(draft)")}", _document.Contact?.Name }.Where(word => !string.IsNullOrWhiteSpace(word)));
        (_tiers, _tiersAnswer, _offer) = ([], null, null);
        _supplierSku.Text = DocumentService.TextOf(_line.Fields, Contracts.Purchasing.PurchasingDocuments.SupplierSku);
        _source = _line.SourceLineId is { } source ? DocumentService.LineOf(source) : null;
        _itsName = _line.ItemId is null ? null : _line.Name;
        _name.Text = _line.Name;
        _description.Text = _line.Description;
        if (_item is not null)
        {
            var item = _line.ItemId is { } chosen ? ItemService.Find(chosen) : null;
            _item.Set(_line.ItemId, item?.Name ?? (_line.ItemId is null ? null : _line.ItemNumber ?? _line.Name));
            _quantity.Text = Formats.Number(_line.Quantity);
            ChoiceBox.Set(_unit, Lookups.Units().Select(unit => new ChoiceEntry(unit.Label, unit.Label)), _line.Unit, "–");
            _price.Text = known is null ? "" : Formats.Number(_line.UnitPrice, 2);
            _discount.Text = _line.DiscountPercent == 0 ? "" : Formats.Number(_line.DiscountPercent);
            ChoiceBox.Set(_taxCase, DocumentService.TaxCases(_line.TaxCase, isLine: true, _type.IsPurchase).Select(taxCase => new ChoiceEntry(taxCase.Key, taxCase.Name)), _line.TaxCase, T("Wie der Beleg", "As the document"));
            ChoiceBox.Set(_rateClass, ItemService.RateClasses(_line.RateClass).Select(rate => new ChoiceEntry(rate.Key, rate.Name)), _line.RateClass ?? Domain.Tax.TaxRateClasses.Standard);
            _listPrice = null;
            if (item is not null && known is not null)
            {
                _taking = KnowPricesAsync(item);
            }
        }

        SetReadOnly(ReasonNotToSave is not null);
        if (ReasonNotToSave is null && IsCounter)
        {
            SetReadOnly(true, _quantity, _description, _name);
        }

        (_isFilling, _isPriceTyped) = (false, false);
        MarkClean();
        Calculate();
    }

    /// <summary>What was typed instead of an item is the name of the line.</summary>
    private void TakeWords()
    {
        if (_item is { ChosenId: null } && !string.IsNullOrWhiteSpace(_item.Text) && DocumentAnswers.TakesWords(_name.Text, _itsName))
        {
            (_name.Text, _itsName) = (_item.Text.Trim(), null);
            _item.Set(null, null);
        }
    }

    /// <summary>
    /// Another item brings its words, its unit, its rate and its price at once; how many and the discount stay the person's. Its prices for quantities and groups come a moment later and only change
    /// the price, when nobody typed one meanwhile.
    /// </summary>
    private async Task TakeItemAsync()
    {
        if (_item?.ChosenId is not { } id || ItemService.Find(id) is not { } item)
        {
            _listPrice = null;
            Calculate();
            return;
        }

        (_name.Text, _description.Text, _itsName) = (item.Name, item.ShortDescription, item.Name);
        ChoiceBox.Set(_unit, Lookups.Units().Select(unit => new ChoiceEntry(unit.Label, unit.Label)), ItemService.UnitWordOf(item), "–");
        ChoiceBox.Set(_rateClass, ItemService.RateClasses(item.RateClass).Select(rate => new ChoiceEntry(rate.Key, rate.Name)), item.RateClass);
        (_tiers, _tiersAnswer, _offer, _isPriceTyped) = ([], null, null, false);
        if (IsAgreed(id))
        {
            _listPrice = null;
            ShowPrice(_line.UnitPrice); // back at the item it was agreed for
        }
        else
        {
            ShowListPrice(item);
        }

        await FollowPricesAsync(item);
    }

    private async Task FollowPricesAsync(ItemDto item)
    {
        await KnowPricesAsync(item);
        if (_item?.ChosenId != item.Id || IsAgreed(item.Id))
        {
            return;
        }

        if (DocumentAnswers.FollowsList(string.IsNullOrWhiteSpace(_price.Text), Formats.ReadNumber(_price.Text), _listPrice))
        {
            ShowListPrice(item);
        }
        else
        {
            _listPrice = PriceOf(item); // the price somebody typed stays, and the note names this one
            Calculate();
        }
    }

    private void ShowListPrice(ItemDto item)
    {
        _listPrice = PriceOf(item);
        ShowPrice(_listPrice);
    }

    private void ShowPrice(decimal? price)
    {
        if (price is null || Formats.ReadNumber(_price.Text) != price) // the same in other digits may be what somebody is just typing
        {
            _isShowingPrice = true;
            _price.Text = price is { } known ? Formats.Number(known, 2) : "";
            _isShowingPrice = false;
        }

        Calculate();
    }

    /// <summary>The prices for quantities and groups come from the server; without them the base price counts until the line is saved. A price that is the one of the list goes on
    /// following it: the stored one was made for the stored quantity, and somebody may have typed another one meanwhile.</summary>
    private async Task KnowPricesAsync(ItemDto item)
    {
        if (_type.IsPurchase)
        {
            await KnowOfferAsync(item);
            return;
        }

        if (CanWait && !SyncService.CanWrite)
        {
            (_tiers, _tiersAnswer) = ([], AnswerState.NotReached); // the server is known to be away: nobody waits for that with every line
            return;
        }

        var before = _listPrice;
        var answer = await ItemService.PricesAsync(item.Id);
        if (_item?.ChosenId != item.Id)
        {
            return; // another one was picked meanwhile
        }

        (_tiers, _tiersAnswer) = (answer.Value ?? [], answer.State);
        if (answer.State == AnswerState.NotReached)
        {
            return; // whether the stored price is the one of the list nobody can say
        }

        var isKept = item.Id == _line.ItemId && Formats.ReadNumber(_price.Text) == _line.UnitPrice; // nobody changed the stored price
        if (before is null && isKept && !IsAgreed(item.Id) && PriceOf(item, _line.Quantity) == _line.UnitPrice)
        {
            ShowListPrice(item);
        }
        else if (before is null && PriceOf(item) is { } price && price == Formats.ReadNumber(_price.Text))
        {
            _listPrice = price;
        }

        Calculate();
    }

    private decimal? PriceOf(ItemDto item) => PriceOf(item, Formats.ReadNumber(_quantity.Text) ?? 1);

    /// <summary>
    /// What the supplier takes, how many at least, and its own number for the item: the server knows the terms. A number of theirs and a quantity come into the fields only while those say what they said
    /// when the question was asked.
    /// </summary>
    private async Task KnowOfferAsync(ItemDto item)
    {
        var (asked, sku, isOther) = (_quantity.Text, _supplierSku.Text, item.Id != _line.ItemId);
        DocumentLineInput offer;
        try
        {
            offer = await DocumentService.LineAsync(_type.Type, DocumentService.InputOf(_document), item.Id, Formats.ReadNumber(asked) is { } wanted and > 0 ? wanted : 1);
        }
        catch (BusinessException)
        {
            if (_item?.ChosenId == item.Id)
            {
                _tiersAnswer = AnswerState.NotReached;
            }

            return;
        }

        if (_item?.ChosenId != item.Id)
        {
            return; // another one was picked meanwhile
        }

        (_offer, _tiersAnswer) = ((item.Id, offer), AnswerState.Here);
        if (isOther && _supplierSku.Text == sku)
        {
            _supplierSku.Text = DocumentService.TextOf(offer.Fields, Contracts.Purchasing.PurchasingDocuments.SupplierSku);
        }

        if (isOther && _quantity.Text == asked && offer.Quantity > (Formats.ReadNumber(asked) ?? 0))
        {
            _quantity.Text = Formats.Number(offer.Quantity); // the supplier sends no less
        }

        if (!isOther && _listPrice is null && PriceOf(item) == Formats.ReadNumber(_price.Text))
        {
            _listPrice = PriceOf(item);
        }

        Calculate();
    }

    private decimal? PriceOf(ItemDto item, decimal quantity) => _type.IsPurchase ? _offer is { } offer && offer.Item == item.Id && offer.Line.UnitPrice != 0 ? offer.Line.UnitPrice : null : DocumentService.PriceFor(DocumentService.InputOf(_document), item, _tiers, quantity == 0 ? 1 : Math.Abs(quantity));

    private bool IsAgreed(Guid item) => DocumentAnswers.IsAgreed(_line, item, _source);

    /// <summary>The price beside the one in the field. For a line whose order is not here nobody can say whether its price was agreed: it stays, and the person sees what the list has.</summary>
    private decimal? PriceBeside()
    {
        if (_item?.ChosenId is not { } id)
        {
            return null;
        }

        if (_source is not null || !IsAgreed(id) || IsCounter || ReasonNotToSave is not null)
        {
            return _listPrice;
        }

        var areTiersKnown = _tiersAnswer is AnswerState.Here or AnswerState.Missing;
        return areTiersKnown && ItemService.Find(id) is { } item ? PriceOf(item) : null;
    }

    private void FollowQuantity()
    {
        if (!_isFilling && _listPrice is { } before && Formats.ReadNumber(_price.Text) == before && _item?.ChosenId is { } id && ItemService.Find(id) is { } item && !IsAgreed(id))
        {
            ShowListPrice(item);
        }

        Calculate();
    }

    private DocumentLineInput Read()
    {
        if (_item is null)
        {
            return _line with { Name = TextIn(_name), Description = TextIn(_description) };
        }

        var item = _item.ChosenId is { } id ? ItemService.Find(id) : null;
        var fields = !_type.IsPurchase ? _line.Fields : DocumentService.With(_item.ChosenId != _line.ItemId && _offer is { } offer && offer.Item == _item.ChosenId ? offer.Line.Fields : _line.Fields,
            (Contracts.Purchasing.PurchasingDocuments.SupplierSku, TextIn(_supplierSku)));
        return _line with
        {
            Fields = fields,
            ItemId = _item.ChosenId, ItemNumber = _item.ChosenId == _line.ItemId ? _line.ItemNumber : item?.Number,
            Name = TextIn(_name), Description = TextIn(_description), Quantity = NumberIn(_quantity, "quantity") ?? 0, Unit = ChoiceBox.KeyOf(_unit),
            UnitPrice = NumberIn(_price, "unitPrice") ?? 0, DiscountPercent = NumberIn(_discount, "discountPercent") ?? 0, TaxCase = ChoiceBox.KeyOf(_taxCase), RateClass = ChoiceBox.KeyOf(_rateClass),
        };
    }

    /// <summary>Why the price has to be typed while the server is away.</summary>
    private string NoPrice => string.IsNullOrWhiteSpace(_price.Text) ? T("Ohne Netz ist kein Preis bekannt, trag ihn ein.", "No price is known offline, enter it.")
        : T("Den Preis für diese Menge kennt nur der Server, trag ihn ein.", "Only the server knows the price for this quantity, enter it.");

    private void Calculate()
    {
        if (_isFilling || _item is null)
        {
            return;
        }

        var line = new DocumentLineInput { Quantity = Formats.ReadNumber(_quantity.Text) ?? 0, UnitPrice = Formats.ReadNumber(_price.Text) ?? 0, DiscountPercent = Formats.ReadNumber(_discount.Text) ?? 0 };
        _amount.Text = Formats.Money(DocumentService.AmountOf(line), _document.Currency);
        _priceNote.Text = IsPriceUnsure && !SyncService.CanWrite && CanWait
            ? !IsBasePrice ? NoPrice : T("Grundpreis: Preise für Mengen und Kunden kennt nur der Server.", "Base price: only the server knows prices for quantities and customers.")
            : PriceBeside() is { } price && Formats.ReadNumber(_price.Text) is { } typed && typed != price ? _type.IsPurchase ? F("eigener Preis, laut Lieferant {0}", "own price, {0} by the supplier", Formats.Money(price, _document.Currency)) : F("eigener Preis, laut Liste {0}", "own price, {0} by the list", Formats.Money(price, _document.Currency)) : "";
    }
}
