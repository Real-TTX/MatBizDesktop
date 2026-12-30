using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatBiz.Contracts.Items;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Items;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>The pages of the module "items" and the entry of the menu they belong to.</summary>
internal static class ItemPages
{
    /// <summary>The entry "Artikel".</summary>
    public const string Key = "items.Menu.Items";

    public static void Register()
    {
        PageRegistry.Register(Key, () => new ItemsPage());
        PageRegistry.RegisterRecord(ItemService.Type, Key, id => new ItemForm(id));
    }

    /// <summary>The question before an item is deleted, for the list and the form.</summary>
    public static (string Title, string Message) QuestionBeforeDeleting(ItemDto item) => (F("„{0}“ löschen?", "Delete “{0}”?", item.Name),
        T("Belege, die ihn nennen, bleiben, wie sie sind.", "Documents that name it stay as they are."));

    /// <summary>What a list says when the server kept the item.</summary>
    public static string KeptText => T("Der Server hat den Artikel behalten.", "The server kept the item.");

    /// <summary>The categories in the order of their tree, each one with those above it (<c>Hi-Fi › Plattenspieler</c>).</summary>
    public static IReadOnlyList<ChoiceEntry> Categories()
    {
        var all = Lookups.Categories();
        return [.. Below(null, "")];

        IEnumerable<ChoiceEntry> Below(Guid? parent, string above) => all
            .Where(category => category.ParentId == parent || (parent is null && all.All(other => other.Id != category.ParentId)))
            .OrderBy(category => category.SortOrder).ThenBy(category => category.Name, StringComparer.CurrentCulture)
            .SelectMany(category => Below(category.Id, above + category.Name + " › ").Prepend(new ChoiceEntry(category.Id.ToString("D"), above + category.Name)));
    }

    /// <summary>The groups a price can be for; none without the module of the contacts, whose groups they are.</summary>
    public static IReadOnlyList<ChoiceEntry> PriceGroups() =>
        Session.HasModule("contacts") ? [.. Lookups.List(ItemService.PriceGroupList).Select(value => new ChoiceEntry(value.Key, value.Label))] : [];
}

/// <summary>The goods and services of the company.</summary>
internal sealed class ItemsPage : RecordListPage<ItemDto>
{
    private readonly ComboBox _kind;
    private readonly ComboBox _category;
    private readonly ComboBox _order;
    private Guid? _chosenCategory;
    private bool _isFilling;

    public ItemsPage()
        : base(Terms.Of(ItemPages.Key), new MatEntryList<ItemDto>(T("Artikel suchen", "Search items"), T("Artikel", "Items"), () => ItemService.List(), ItemService.Matches, item => item.Id),
            T("Neuer Artikel", "New item"), ItemService.WriteRight, ItemService.DeleteRight)
    {
        _kind = List.Toolbar.AddChoice(T("Art", "Type"), [T("Alle Arten", "All types"), T("Waren", "Goods"), T("Leistungen", "Services")], 130);
        _category = new ComboBox { MinWidth = 180 };
        ToolTip.SetTip(_category, T("Kategorie", "Category"));
        Avalonia.Automation.AutomationProperties.SetName(_category, T("Kategorie", "Category"));
        _category.SelectionChanged += (_, _) =>
        {
            if (!_isFilling)
            {
                _chosenCategory = Guid.TryParse(ChoiceBox.KeyOf(_category), out var chosen) ? chosen : null;
                Refresh();
            }
        };
        List.Toolbar.AddItem(_category);
        LabelButton.Click += (_, _) => Ui.MainOf(this)?.Show(ItemPages.Key, new LabelPage(List.Table.SelectedItem));
        Page.AddHeaderButton(LabelButton);
        _order = List.Toolbar.AddChoice(T("Sortierung", "Sort"), ["Name", T("Nummer", "Number"), T("Preis", "Price")], 120);
        List.Arrange = items => ItemService.Arrange(items, Filter);
        List.Table
            .AddColumn(T("Artikel", "Item"), "3*", item => MatTable.TwoLineCell(item.Name, item.ShortDescription ?? ""))
            .AddColumn(T("Nummer", "Number"), "100", item => MatTable.TextCell(item.Number, "Mat.TextMuted"))
            .AddColumn(T("Einheit", "Unit"), "110", item => MatTable.TextCell(Lookups.LabelOf(Lookups.UnitList, item.Unit) is { } label && label != item.Unit ? label : item.UnitLabel, "Mat.TextMuted"))
            .AddColumn(T("USt", "VAT"), "80", item => MatTable.TextCell(ItemService.PercentOf(item.RateClass) is { } percent ? Formats.Quantity(percent) + " %" : "–", "Mat.TextMuted"), alignRight: true)
            .AddColumn(T("Preis netto", "Net price"), "140", item => BizCells.Money(ItemService.NetPriceOf(item), isStrong: true), alignRight: true);
    }

    /// <summary>"Etiketten", beginning with the chosen item.</summary>
    internal Button LabelButton { get; } = Ui.Button("tag", T("Etiketten", "Labels"));

    /// <summary>What the list shows now.</summary>
    internal ItemFilter Filter => new(List.Toolbar.SearchText, _kind.SelectedIndex switch { 1 => ItemKind.Goods, 2 => ItemKind.Service, _ => null }, _chosenCategory, (ItemOrder)Math.Max(0, _order.SelectedIndex));

    internal ComboBox CategoryChoice => _category;

    internal ComboBox KindChoice => _kind;

    internal ComboBox OrderChoice => _order;

    protected override string EmptyText => T("Noch keine Artikel", "No items yet");

    protected override void Refresh()
    {
        _isFilling = true;
        var categories = ItemPages.Categories();
        if (_chosenCategory is { } chosen && categories.All(entry => entry.Key != chosen.ToString("D")))
        {
            _chosenCategory = null;
        }

        ChoiceBox.Set(_category, categories, _chosenCategory?.ToString("D"), T("Alle Kategorien", "All categories"));
        _isFilling = false;
        base.Refresh();
    }

    protected override PageSubject SubjectOf(ItemDto record) => new(ItemService.Type, record.Id);

    protected override void Open(ItemDto? record) =>
        Ui.MainOf(this)?.Show(ItemPages.Key, new ItemForm(record?.Id, Filter.Kind ?? ItemKind.Goods, _chosenCategory) { Saved = Choose });

    protected override (string Title, string Message) QuestionBeforeDeleting(ItemDto record) => ItemPages.QuestionBeforeDeleting(record);

    protected override async Task<string> DeleteAsync(ItemDto record, WriteAttempt attempt) =>
        await ItemService.DeleteAsync(record.Id, record.Revision, attempt) is null ? F("„{0}“ ist gelöscht.", "“{0}” is deleted.", record.Name) : ItemPages.KeptText;
}

/// <summary>An item: what it is, what it costs and the fields of the company's own.</summary>
internal sealed class ItemForm : RecordForm<ItemDto>
{
    private readonly ItemKind _firstKind;
    private readonly Guid? _firstCategory;
    private readonly ComboBox _kind;
    private readonly TextBox _number = new() { IsReadOnly = true };
    private readonly MatFormField _numberField;
    private readonly TextBox _name;
    private readonly TextBox _shortDescription;
    private readonly ComboBox _unit;
    private readonly ComboBox _category;
    private readonly ComboBox _rateClass;
    private readonly TextBox _gtin;
    private readonly ComboBox _status;
    private readonly TextBox _description;
    private readonly TextBox _salesPrice;
    private readonly ComboBox _priceMode;
    private readonly TextBox _purchasePrice;
    private readonly TextBlock _margin = new() { VerticalAlignment = VerticalAlignment.Center, MinHeight = MatTokens.Size.ControlH, Padding = new Avalonia.Thickness(0, 8, 0, 0) };
    private readonly Grid _purchase;
    private readonly StackPanel _furtherPrices;
    private readonly TextBox _quantity = new() { Text = "10", Width = 90 };
    private readonly ComboBox _priceGroup = new() { MinWidth = 180 };
    private readonly TextBlock _preview = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
    private readonly Image _picture = new() { Height = 140, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _pictureFrame;
    private readonly TabItem _generalTab = new() { Header = T("Allgemein", "General") };
    private readonly TabItem _priceTab = new() { Header = T("Preise", "Prices") };
    private readonly TabItem _fieldTab = new() { Header = T("Eigene Felder", "Custom fields") };
    private readonly TabItem _stockTab = new() { Header = T("Bestand", "Stock") };
    private readonly TabItem _supplierTab = new() { Header = T("Einkauf", "Purchasing") };
    private readonly ItemStock _stock;
    private readonly CustomFieldsPanel _customFields;
    private Guid? _shownPicture;

    /// <param name="id">The item; null: a new one.</param>
    /// <param name="kind">What a new one starts as.</param>
    /// <param name="category">The category a new one starts in.</param>
    /// <param name="isStock">It opens at the stock.</param>
    public ItemForm(Guid? id, ItemKind kind = ItemKind.Goods, Guid? category = null, bool isStock = false)
        : base(ItemService.WriteRight, ItemService.DeleteRight)
    {
        (_firstKind, _firstCategory) = (kind, category);
        _kind = Input(ChoiceBox.New());
        _name = Input(new TextBox());
        _shortDescription = Input(new TextBox());
        _unit = Input(ChoiceBox.New());
        _category = Input(ChoiceBox.New());
        _rateClass = Input(ChoiceBox.New());
        _gtin = Input(new TextBox());
        _status = Input(ChoiceBox.New());
        _description = Input(new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96 });
        _salesPrice = Input(new TextBox());
        _priceMode = Input(ChoiceBox.New());
        _purchasePrice = Input(new TextBox());
        _customFields = Input(new CustomFieldsPanel(ItemService.Type, Fields, _fieldTab));

        _numberField = Fields.Add("number", T("Nummer", "Number"), _number, tab: _generalTab);
        _pictureFrame = new Border { Child = _picture, IsVisible = false, Padding = new Avalonia.Thickness(MatTokens.Size.Space3), Margin = new Avalonia.Thickness(0, 0, 0, MatTokens.Size.Space3), HorizontalAlignment = HorizontalAlignment.Left }.Themed("MatCard");
        Avalonia.Automation.AutomationProperties.SetName(_picture, T("Bild des Artikels", "Picture of the item"));
        _kind.SelectionChanged += (_, _) => FollowKind();
        _generalTab.Content = Rows(
            _pictureFrame,
            MatFormFields.Pair(Fields.Add("kind", T("Art", "Type"), _kind, tab: _generalTab), _numberField),
            Fields.Add("name", "Name *", _name, tab: _generalTab),
            Fields.Add("shortDescription", T("Kurztext", "Short text"), _shortDescription, tab: _generalTab),
            MatFormFields.Pair(Fields.Add("unit", T("Einheit", "Unit"), _unit, tab: _generalTab), Fields.Add("categoryId", T("Kategorie", "Category"), _category, tab: _generalTab)),
            MatFormFields.Pair(Fields.Add("rateClass", T("Umsatzsteuer", "VAT"), _rateClass, tab: _generalTab), Fields.Add("status", T("Zustand", "Status"), _status, tab: _generalTab)),
            Fields.Add("gtin", "GTIN / EAN", _gtin, tab: _generalTab),
            Fields.Add("description", T("Beschreibung", "Description"), _description, tab: _generalTab));

        Prices = new PartList<ItemPriceDto>(T("Staffel- und Gruppenpreise", "Tier and group prices"), AtHome(LoadPricesAsync), price => price.Id, () => CanChange)
            .Texts(T("Noch keine weiteren Preise", "No further prices yet"), T("Weitere Preise zeigt nur der Server.", "Only the server shows further prices."))
            .WithNew(T("Neuer Preis", "New price"), () => Ui.MainOf(this)?.Show(ItemPages.Key, new PriceForm(Record!)))
            .WithRemove(Page, T("Löschen", "Delete"), price => (T("Preis löschen?", "Delete the price?"), LineOf(price)), (price, attempt) => ItemService.RemovePriceAsync(Record!.Id, price.Id, attempt));
        Prices.Table
            .AddColumn(T("Ab Menge", "From quantity"), "110", price => BizCells.Quantity(price.MinQuantity), alignRight: true)
            .AddColumn(T("Preis", "Price"), "130", price => BizCells.Money(price.Price, isStrong: true), alignRight: true)
            .AddColumn(T("Preisgruppe", "Price group"), "*", price => MatTable.TextCell(price.PriceGroup is null ? T("Alle", "Everyone") : price.PriceGroupLabel ?? price.PriceGroup))
            .AddColumn(T("Gültig", "Valid"), "190", price => MatTable.TextCell(PeriodOf(price), "Mat.TextMuted"));
        _purchase = MatFormFields.Pair(Fields.Add("purchasePrice", T("Einkaufspreis (netto)", "Purchase price (net)"), _purchasePrice, tab: _priceTab), new MatFormField { Label = T("Marge", "Margin"), Content = _margin });
        foreach (var (control, name) in new (Control, string)[] { (_quantity, T("Menge", "Quantity")), (_priceGroup, T("Preisgruppe", "Price group")) })
        {
            Avalonia.Automation.AutomationProperties.SetName(control, name);
            ToolTip.SetTip(control, name);
        }

        _furtherPrices = new StackPanel
        {
            Children =
            {
                MatFormFields.Section(T("Staffel- und Gruppenpreise", "Tier and group prices")),
                Prices,
                MatFormFields.Section(T("Preis für eine Menge", "Price for a quantity")),
                new WrapPanel { ItemSpacing = MatTokens.Size.Space3, LineSpacing = MatTokens.Size.Space2, Children = { _quantity, _priceGroup, _preview } },
            },
        };
        _priceTab.Content = Rows(
            MatFormFields.Pair(Fields.Add("salesPrice", T("Grundpreis", "Base price"), _salesPrice, tab: _priceTab), Fields.Add("priceMode", T("Der Preis ist", "The price is"), _priceMode, tab: _priceTab)),
            _purchase,
            _furtherPrices);
        _fieldTab.Content = Rows(_customFields);
        foreach (var box in new[] { _salesPrice, _purchasePrice, _quantity })
        {
            box.TextChanged += (_, _) => Calculate();
        }

        foreach (var choice in new[] { _priceMode, _rateClass, _priceGroup })
        {
            choice.SelectionChanged += (_, _) => Calculate();
        }

        _stock = new ItemStock(ask => AtHome(ask)(default));
        _stockTab.Content = Rows(_stock);
        Conditions = ItemStock.ConditionTable();
        ConditionLink.Click += (_, _) =>
        {
            if (ItemStock.ConditionUrl is { } address)
            {
                Ui.OpenExternal(address);
            }
        };
        _supplierTab.Content = Rows(Conditions, new MatActionBar { Margin = new Avalonia.Thickness(0, MatTokens.Size.Space3, 0, 0), Children = { ConditionLink } });
        Tabs = new TabControl { Items = { _generalTab, _priceTab, _stockTab, _supplierTab, _fieldTab } };
        LabelButton.Click += (_, _) => Ui.MainOf(this)?.Show(ItemPages.Key, new LabelPage(Record));
        Page.AddHeaderButton(LabelButton);
        Load(id, Tabs);
        if (isStock && _stockTab.IsVisible)
        {
            Tabs.SelectedItem = _stockTab;
        }
    }

    internal override bool IsLoading => base.IsLoading || Prices.IsLoading || _stock.IsLoading;

    internal TabControl Tabs { get; }

    /// <summary>The label of this item.</summary>
    internal Button LabelButton { get; } = Ui.Button("tag", T("Etiketten", "Labels"));

    internal PartList<ItemPriceDto> Prices { get; }

    /// <summary>What the suppliers take for it, to read.</summary>
    internal MatTable<Contracts.Purchasing.SupplierConditionDto> Conditions { get; }

    internal Button ConditionLink { get; } = Ui.Button("external", T("Konditionen im Browser pflegen", "Maintain the terms in the browser"));

    internal ItemStock Stock => _stock;

    internal bool HasStockTab => _stockTab.IsVisible;

    internal bool HasSupplierTab => _supplierTab.IsVisible;

    internal CustomFieldsPanel CustomFields => _customFields;

    internal TextBox NameBox => _name;

    internal ComboBox KindChoice => _kind;

    internal ComboBox UnitChoice => _unit;

    internal ComboBox RateClassChoice => _rateClass;

    internal ComboBox PriceModeChoice => _priceMode;

    internal TextBox SalesPriceBox => _salesPrice;

    internal TextBox PurchasePriceBox => _purchasePrice;

    internal TextBox QuantityBox => _quantity;

    internal ComboBox PriceGroupChoice => _priceGroup;

    internal string PreviewText => _preview.Text ?? "";

    internal string MarginText => _margin.Text ?? "";

    internal bool ShowsPurchasePrice => _purchase.IsVisible;

    internal bool ShowsPicture => _pictureFrame.IsVisible;

    protected override string RecordType => ItemService.Type;

    protected override string MissingText => T("Dieser Artikel ist nicht hier", "This item is not here");

    protected override string? WebUrl => Record is { } item ? ItemService.WebUrlOf(item.Id) : null;

    protected override (Guid Id, long Revision) StateOf(ItemDto record) => (record.Id, record.Revision);

    protected override ItemDto? Find(Guid id) => ItemService.Find(id);

    protected override void Fill(ItemDto? record)
    {
        var input = record is null ? ItemService.New(_firstKind) with { CategoryId = _firstCategory } : ItemService.InputOf(record);
        Page.Title = record?.Name ?? T("Neuer Artikel", "New item");
        Page.Subtitle = record is null ? null : string.Join(" · ", new[] { record.Number, record.Category }.Where(part => !string.IsNullOrWhiteSpace(part)));
        ChoiceBox.Set(_kind, ChoiceBox.Of(kind => kind == ItemKind.Service ? T("Leistung", "Service") : T("Ware", "Goods"), ItemKind.Goods, ItemKind.Service), input.Kind.ToString());
        _number.Text = record?.Number ?? "";
        _number.IsEnabled = record is not null;
        _numberField.Hint = record is null ? T("wird beim Speichern vergeben", "is given when you save") : null;
        _name.Text = input.Name;
        _shortDescription.Text = input.ShortDescription;
        ChoiceBox.Set(_unit, Lookups.Units().Select(unit => new ChoiceEntry(unit.Key, unit.Label)), input.Unit, labelOfUnknown: Lookups.LabelOf(Lookups.UnitList, input.Unit) is { } label && label != input.Unit ? label : record?.UnitLabel);
        ChoiceBox.Set(_category, ItemPages.Categories(), input.CategoryId?.ToString("D"), T("Keine Kategorie", "No category"), record?.Category);
        ChoiceBox.Set(_rateClass, ItemService.RateClasses(input.RateClass).Select(rate => new ChoiceEntry(rate.Key, rate.Name)), input.RateClass, input.RateClass is null ? CompanyDefault : null);
        _gtin.Text = input.Gtin;
        ChoiceBox.Set(_status, ChoiceBox.Of<ItemStatus>(BizCells.StateOf, ItemStatus.Active, ItemStatus.Inactive, ItemStatus.Discontinued), input.Status.ToString());
        _description.Text = input.Description;
        _salesPrice.Text = Formats.Number(input.SalesPrice, 2);
        ChoiceBox.Set(_priceMode, ChoiceBox.Of(mode => mode == PriceMode.Gross ? T("brutto", "gross") : T("netto", "net"), PriceMode.Net, PriceMode.Gross), input.PriceMode?.ToString(), input.PriceMode is null ? CompanyDefault : null);
        _purchasePrice.Text = Formats.Number(input.PurchasePrice, 2);
        _customFields.Show(input.CustomFields);
        _furtherPrices.IsVisible = LabelButton.IsVisible = record is not null;
        var groups = ItemPages.PriceGroups();
        ChoiceBox.Set(_priceGroup, groups, ChoiceBox.KeyOf(_priceGroup), T("Ohne Preisgruppe", "No price group"));
        _priceGroup.IsVisible = groups.Count > 0;
        Calculate();
        _ = ShowPictureAsync(record);
    }

    protected override Task<ItemDto> SendAsync(Guid? id, long revision)
    {
        var kind = ChoiceBox.ValueOf(_kind, ItemKind.Goods);
        var before = Record is { } record ? ItemService.InputOf(record) : ItemService.New(kind);
        var input = before with
        {
            Number = Record?.Number,
            Kind = kind,
            Status = ChoiceBox.ValueOf(_status, ItemStatus.Active),
            Name = TextIn(_name),
            ShortDescription = TextIn(_shortDescription),
            Unit = ChoiceBox.KeyOf(_unit),
            CategoryId = Guid.TryParse(ChoiceBox.KeyOf(_category), out var category) ? category : null,
            RateClass = ChoiceBox.KeyOf(_rateClass),
            Gtin = TextIn(_gtin),
            Description = TextIn(_description),
            SalesPrice = NumberIn(_salesPrice, "salesPrice"),
            PriceMode = ChoiceBox.KeyOf(_priceMode) is null ? null : ChoiceBox.ValueOf(_priceMode, PriceMode.Net),
            PurchasePrice = ItemService.SeesPurchasePrices ? NumberIn(_purchasePrice, "purchasePrice") : before.PurchasePrice,
            TracksStock = kind == before.Kind ? before.TracksStock : null, // null: what is usual for the kind
            CustomFields = _customFields.Read(),
        };
        var isPriceUnseen = Record is { PurchasePrice: null } && input.PurchasePrice is null;
        return ItemService.SaveAsync(id, input, revision, Attempt, keepsPurchasePrice: isPriceUnseen);
    }

    protected override (string Title, string Message) QuestionBeforeDeleting(ItemDto record) => ItemPages.QuestionBeforeDeleting(record);

    protected override Task<ItemDto?> DeleteAsync(ItemDto record, WriteAttempt attempt, Action<string> said)
    {
        said(ItemPages.KeptText);
        return ItemService.DeleteAsync(record.Id, record.Revision, attempt);
    }

    protected override void Refresh()
    {
        base.Refresh();
        Prices?.Refresh(); // the frame asks once before the list is made
        ShowStock();
        if (_purchase is not null)
        {
            _purchase.IsVisible = ItemService.SeesPurchasePrices;
        }
    }

    /// <summary>The stock and the suppliers of goods, for whoever has the modules and may see them; a service has neither.</summary>
    private void ShowStock()
    {
        if (Tabs is null)
        {
            return;
        }

        var goods = Record is { Kind: ItemKind.Goods } item ? item : null;
        _stockTab.IsVisible = goods is not null && StockService.IsReadable && StockService.IsTracked(goods);
        _supplierTab.IsVisible = goods is not null && PurchasingService.IsReadable;
        if (Tabs.SelectedItem is TabItem { IsVisible: false })
        {
            Tabs.SelectedItem = _generalTab;
        }

        _stock.Show(_stockTab.IsVisible ? goods!.Id : null);
        Conditions.SetItems(goods is null ? [] : PurchasingService.ConditionsOf(goods.Id), condition => condition.Id, selectFirst: false);
        ConditionLink.IsVisible = ItemStock.ConditionUrl is not null;
    }

    private static string PeriodOf(ItemPriceDto price) => (price.ValidFrom, price.ValidTo) switch
    {
        (null, null) => T("Immer", "Always"),
        ({ } from, null) => F("ab {0}", "from {0}", Formats.Date(from)),
        (null, { } to) => F("bis {0}", "until {0}", Formats.Date(to)),
        ({ } from, { } to) => $"{Formats.Date(from)} – {Formats.Date(to)}",
    };

    private string LineOf(ItemPriceDto price) => F("ab {0} {1}: {2}", "from {0} {1}: {2}", Formats.Quantity(price.MinQuantity), UnitText, BizCells.MoneyText(price.Price));

    private string UnitText => _unit.SelectedItem is ChoiceEntry unit ? unit.Label : "";

    private async Task<ServerAnswer<List<ItemPriceDto>>> LoadPricesAsync(CancellationToken ct)
    {
        var answer = await ItemService.PricesAsync(Record!.Id, ct);
        Ui.Post(Calculate); // once they are shown
        return answer;
    }

    /// <summary>A new item has the unit most of its kind have, until the person chooses one.</summary>
    private void FollowKind()
    {
        var kind = ChoiceBox.ValueOf(_kind, ItemKind.Goods);
        var other = kind == ItemKind.Goods ? ItemKind.Service : ItemKind.Goods;
        if (Record is null && ChoiceBox.KeyOf(_unit) == ItemService.New(other).Unit)
        {
            ChoiceBox.Choose(_unit, ItemService.New(kind).Unit);
        }
    }

    /// <summary>The margin and the price for a quantity from what stands in the fields, with the rules of the server.</summary>
    private void Calculate()
    {
        var price = Formats.ReadNumber(_salesPrice.Text);
        var mode = ChoiceBox.ValueOf(_priceMode, PriceMode.Net);
        _margin.Text = ItemMath.Margin(ItemService.NetPriceOf(price, mode, ChoiceBox.KeyOf(_rateClass) ?? ""), Formats.ReadNumber(_purchasePrice.Text)) is { } margin ? Formats.Quantity(margin) + " %" : "–";
        _preview.Text = Formats.ReadNumber(_quantity.Text) is { } quantity and > 0
            ? ItemService.PriceFor(price, Prices.Items, quantity, ChoiceBox.KeyOf(_priceGroup), AppClock.Today) is { } found
                ? F("ab {0} {1} {2}", "from {0} {1} {2}", Formats.Quantity(quantity), UnitText, BizCells.MoneyText(found)) + (mode == PriceMode.Gross ? T(" brutto", " gross") : T(" netto", " net"))
                : T("Kein Preis", "No price")
            : "";
    }

    private async Task ShowPictureAsync(ItemDto? item)
    {
        if (item?.MainImageFileId == _shownPicture)
        {
            return;
        }

        _shownPicture = item?.MainImageFileId;
        var bytes = item is null ? null : await ItemService.PictureAsync(item);
        if (_shownPicture != item?.MainImageFileId)
        {
            return; // another one is wanted by now
        }

        (_picture.Source as Bitmap)?.Dispose();
        _picture.Source = bytes is null ? null : Decode(bytes);
        _pictureFrame.IsVisible = _picture.Source is not null;
        _shownPicture = _picture.Source is null ? null : _shownPicture; // the next time the item is shown it may be there
    }

    private static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            return Bitmap.DecodeToHeight(new MemoryStream(bytes), 280);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Log.Info($"A picture of an item could not be read: {exception.GetType().Name}");
            return null;
        }
    }
}

/// <summary>A further price of an item: from a quantity on, for a group, for a time.</summary>
internal sealed class PriceForm : FormPage
{
    private readonly ItemDto _item;
    private readonly TextBox _quantity;
    private readonly TextBox _price;
    private readonly ComboBox _group;
    private readonly CalendarDatePicker _from;
    private readonly CalendarDatePicker _to;

    public PriceForm(ItemDto item)
        : base(ItemService.WriteRight)
    {
        _item = item;
        _quantity = Input(new TextBox { Text = "1" });
        _price = Input(new TextBox());
        _group = Input(ChoiceBox.New());
        _from = Input(DateInput.New());
        _to = Input(DateInput.New());
        var groups = ItemPages.PriceGroups();
        ChoiceBox.Set(_group, groups, null, T("Alle", "Everyone"));
        var group = Fields.Add("priceGroup", T("Preisgruppe", "Price group"), _group);
        group.IsVisible = groups.Count > 0;
        Page.Title = T("Neuer Preis", "New price");
        Page.Subtitle = item.Name;
        Show(Rows(
            MatFormFields.Pair(Fields.Add("minQuantity", T("Ab Menge", "From quantity"), _quantity),
                Fields.Add("price", item.PriceMode == PriceMode.Gross ? T("Preis (brutto) *", "Price (gross) *") : T("Preis (netto) *", "Price (net) *"), _price)),
            group,
            MatFormFields.Pair(Fields.Add("validFrom", T("Gültig ab", "Valid from"), _from), Fields.Add("validTo", T("Gültig bis", "Valid until"), _to))));
        MarkClean();
    }

    internal TextBox QuantityBox => _quantity;

    internal TextBox PriceBox => _price;

    internal CalendarDatePicker FromPicker => _from;

    public override PageSubject? Subject => new(ItemService.Type, _item.Id);

    protected override bool IsThere => false; // the list removes it

    protected override Task SaveAsync() => ItemService.AddPriceAsync(_item.Id, new ItemPriceInput(NumberIn(_quantity, "minQuantity"), NumberIn(_price, "price"), ChoiceBox.KeyOf(_group),
        DateInput.Read(_from, "validFrom"), DateInput.Read(_to, "validTo")), Attempt);

    protected override void OnSaved(bool isUntouched) => Ui.MainOf(this)?.GoBack();
}
