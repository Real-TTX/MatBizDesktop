using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Shell;
using MatBiz.Contracts.Stock;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>The pages of the module "stock" and the words they share.</summary>
internal static class StockPages
{
    public static void Register()
    {
        PageRegistry.Register(StockService.MenuKey, () => new StockPage(), () => StockService.CountLow(), MenuBadgeTone.Error, count => F("{0} unter Meldebestand", "{0} below the reorder level", count));
        PageRegistry.RegisterRecord(StocktakeService.Type, StockService.MenuKey, id => new StocktakeForm(id));
    }

    /// <summary>The items the stock keeps count of, for a <see cref="RecordPicker"/>; what is there stands below the name.</summary>
    public static IEnumerable<PickEntry> FindItems(string search) => StockService.Items().Where(item => ItemService.Matches(item, search))
        .Select(item => new PickEntry(item.Id, item.Name, $"{item.Number} · {F("da sind {0} {1}", "there are {0} {1}", Formats.Quantity(StockService.LevelOf(item.Id)?.OnHand ?? 0), item.UnitLabel)}"));

    /// <summary>The locations of a choice; <paramref name="chosen"/> null: the default one.</summary>
    public static void SetLocations(ComboBox box, Guid? chosen)
    {
        var all = StockService.Locations();
        ChoiceBox.Set(box, all.Select(location => new ChoiceEntry(location.Id.ToString("D"), location.Name)), (all.FirstOrDefault(location => location.Id == chosen) ?? all.FirstOrDefault())?.Id.ToString("D"));
    }

    public static Guid? LocationIn(ComboBox box) => Guid.TryParse(ChoiceBox.KeyOf(box), out var id) ? id : null;

    /// <summary>A change with its sign: "+12", "−3".</summary>
    public static string Signed(decimal quantity) => (quantity > 0 ? "+" : "") + Formats.Quantity(quantity);

    public static string NameOf(StockMovementKind kind) => kind switch
    {
        StockMovementKind.Receipt => T("Zugang", "Receipt"),
        StockMovementKind.Issue => T("Abgang", "Issue"),
        StockMovementKind.Transfer => T("Umbuchung", "Transfer"),
        _ => T("Korrektur", "Adjustment"),
    };

    /// <summary>What a movement belongs to, in one line: its document, or what somebody wrote.</summary>
    public static string ReferenceOf(MovementDto movement) => string.Join(" · ", new[] { movement.ReferenceLabel, movement.Note }.Where(word => !string.IsNullOrWhiteSpace(word)));

    /// <summary>What is available; less than nothing is told by its colour and by the minus.</summary>
    public static TextBlock Available(decimal quantity)
    {
        var cell = MatTable.NumberCell(Formats.Quantity(quantity), isStrong: true);
        return quantity < 0 ? cell.Use(TextBlock.ForegroundProperty, "Mat.DangerText") : cell;
    }
}

/// <summary>The entry "Lager": what is where, the figures above it and the latest movements below. Everything that books has a page of its own.</summary>
internal sealed class StockPage : UserControl, ITakesFocus
{
    /// <summary>With less room than this the latest movements stay on their own page.</summary>
    internal const double HeightForMovements = 610;

    private const int LatestCount = 4;

    private readonly ComboBox _location = new() { MinWidth = 150 };
    private readonly ComboBox _show;
    private readonly ComboBox _order;
    private readonly MatStatTile _value = new("currency", T("Lagerwert", "Stock value"));
    private readonly MatStatTile _items = new("box", T("Artikel am Lager", "Items in stock"));
    private readonly MatStatTile _reserved = new("lock", T("Reserviert", "Reserved"));
    private readonly MatStatTile _low = new("alert", T("Unter Meldebestand", "Below reorder level"), MatTone.Danger);
    private readonly TextBlock _age = new TextBlock { Margin = new Thickness(2, 6, 0, 0), IsVisible = false }.Themed("MatText.Muted");
    private readonly StackPanel _latestRows = new();
    private readonly Border _latest;
    private readonly FreshAnswer _answer;
    private Guid? _chosenLocation;
    private bool _isFilling;
    private bool _isQueued;
    private bool _hasRoom = true;
    private bool _hasLatest;

    public StockPage()
    {
        List = new MatEntryList<StockRow>(T("Artikel suchen", "Search items"), T("Bestand", "Stock"), () => StockService.Levels(), StockService.Matches, row => row.Key);
        AutomationProperties.SetName(_location, T("Lagerort", "Location"));
        ToolTip.SetTip(_location, T("Lagerort", "Location"));
        _location.SelectionChanged += (_, _) =>
        {
            if (!_isFilling)
            {
                _chosenLocation = StockPages.LocationIn(_location);
                Refresh();
            }
        };
        List.Toolbar.AddItem(_location);
        _show = List.Toolbar.AddChoice(T("Auswahl", "Choice"), PurchasingService.IsReadable ? [T("Alle", "All"), T("Unter Meldebestand", "Below reorder level"), T("Reserviert", "Reserved"), T("Unterwegs", "On order")]
            : [T("Alle", "All"), T("Unter Meldebestand", "Below reorder level"), T("Reserviert", "Reserved")], 160);
        _order = List.Toolbar.AddChoice(T("Sortierung", "Sort"), ["Name", T("Nummer", "Number"), T("Bestand", "On hand"), T("Verfügbar", "Available")], 120);
        List.Arrange = rows => StockService.Arrange(rows, Filter);
        List.Table
            .AddColumn(T("Artikel", "Item"), "2*", row => MatTable.TwoLineCell(row.Name, row.IsLow ? $"{row.Number} · {T("unter Meldebestand", "below reorder level")}" : row.Number))
            .AddColumn(T("Lagerort", "Location"), "*", row => MatTable.TextCell(row.LocationName ?? "–", "Mat.TextMuted"))
            .AddColumn(T("Bestand", "On hand"), "86", row => MatTable.NumberCell(Formats.Quantity(row.OnHand)), alignRight: true)
            .AddColumn(T("Reserviert", "Reserved"), "92", row => MatTable.NumberCell(row.Reserved == 0 ? "–" : Formats.Quantity(row.Reserved)), alignRight: true)
            .AddColumn(T("Verfügbar", "Available"), "88", row => StockPages.Available(row.Available), alignRight: true)
            .AddColumn(T("Meldebestand", "Reorder level"), "112", row => LevelCell(row), alignRight: true);
        if (PurchasingService.IsReadable)
        {
            HasOrdered = true;
            List.Table.AddColumn(T("Bestellt", "Ordered"), "118", row => row.Ordered == 0 ? MatTable.NumberCell("–") : Right(MatTable.TwoLineCell(Formats.Quantity(row.Ordered), row.OrderNumber)), alignRight: true);
        }

        List.Table.SelectionChanged += (_, _) => UpdateActions();
        List.Table.ItemActivated += (_, row) => Open(row);

        Page = new MatPage(Terms.Of(StockService.MenuKey));
        ReceiptButton.Click += (_, _) => Show(new StockBookingForm(isReceipt: true, Chosen?.ItemId, Chosen?.LocationId ?? _chosenLocation, Say));
        IssueButton.Click += (_, _) => Show(new StockBookingForm(isReceipt: false, Chosen?.ItemId, Chosen?.LocationId ?? _chosenLocation, Say));
        TransferButton.Click += (_, _) => Show(new StockTransferForm(Chosen?.ItemId, Chosen?.LocationId ?? _chosenLocation, Say));
        CountButton.Click += (_, _) => Show(new StockCountForm(Chosen?.ItemId, Chosen?.LocationId ?? _chosenLocation, Say));
        LevelButton.Click += (_, _) =>
        {
            if (Chosen is { } row)
            {
                Show(new ReorderLevelForm(row.ItemId));
            }
        };
        StocktakeButton.Click += (_, _) => Show(new StocktakesPage());
        JournalButton.Click += (_, _) => Show(new MovementsPage());
        BrowserButton.Click += (_, _) =>
        {
            if (StockService.WebUrl is { } address)
            {
                Ui.OpenExternal(address);
            }
        };
        ToolTip.SetTip(BrowserButton, T("Lagerorte im Browser verwalten", "Manage locations in the browser"));
        AutomationProperties.SetName(BrowserButton, T("Lagerorte im Browser verwalten", "Manage locations in the browser"));
        foreach (var button in new[] { StocktakeButton, JournalButton, BrowserButton })
        {
            Page.AddHeaderButton(button);
        }

        Note = new OfflineNote(StockService.BookRight);
        Page.SetToolbar(List.Toolbar);
        Tiles = new TileGrid(190, 4) { Children = { _value, _items, _reserved, _low } };
        _latest = HomeTiles.Card(T("Letzte Bewegungen", "Latest movements"), null, T("Lagerjournal", "Stock journal"), () => Show(new MovementsPage()), _latestRows);
        (_latest.Margin, _latest.IsVisible) = (new Thickness(0, 14, 0, 0), false);
        var above = new StackPanel { Margin = new Thickness(0, 0, 0, 14), Children = { Tiles, _age } };
        var body = new DockPanel { Children = { Ui.Docked(Note, Dock.Top), Ui.Docked(above, Dock.Top), Ui.Docked(_latest, Dock.Bottom), List.Table } };
        body.SizeChanged += (_, e) =>
        {
            _hasRoom = e.NewSize.Height >= HeightForMovements;
            Ui.Post(ShowLatestCard); // the page is just being laid out
        };
        Page.Body = body;
        Page.SetFooter(new MatActionBar { Children = { ReceiptButton, IssueButton, TransferButton, CountButton, LevelButton } }, List.Pager);
        Content = Page;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
        _answer = new FreshAnswer(this, LoadAsync);
    }

    internal MatPage Page { get; }

    internal MatEntryList<StockRow> List { get; }

    internal OfflineNote Note { get; }

    internal TileGrid Tiles { get; }

    internal Button ReceiptButton { get; } = Ui.Button("plus", T("Zugang", "Receipt"), "MatButton.Primary");

    internal Button IssueButton { get; } = Ui.Button("minus", T("Abgang", "Issue"));

    internal Button TransferButton { get; } = Ui.Button("route", T("Umbuchen", "Transfer"));

    internal Button CountButton { get; } = Ui.Button("list-checks", T("Zählen", "Count"));

    internal Button LevelButton { get; } = Ui.Button("alert", T("Meldebestand", "Reorder level"));

    internal Button StocktakeButton { get; } = Ui.Button("clipboard", T("Inventur", "Stocktake"));

    internal Button JournalButton { get; } = Ui.Button("clock", T("Lagerjournal", "Stock journal"));

    internal Button BrowserButton { get; } = Ui.Button("external", T("Lagerorte", "Locations"));

    internal ComboBox LocationChoice => _location;

    internal ComboBox ShowChoice => _show;

    internal bool IsLoading => _answer.IsAsking;

    /// <summary>What stands on the four tiles (tests).</summary>
    internal IReadOnlyList<string> TileValues => [.. Tiles.Children.OfType<MatStatTile>().Where(tile => tile.IsVisible).Select(tile => tile.Value)];

    internal bool ShowsLatest => _latest.IsVisible;

    /// <summary>The list says what is ordered (tests).</summary>
    internal bool HasOrdered { get; }

    internal StockFilter Filter => new(List.Toolbar.SearchText, _chosenLocation, (StockShow)Math.Max(0, _show.SelectedIndex), (StockOrder)Math.Max(0, _order.SelectedIndex));

    private StockRow? Chosen => List.Table.SelectedItem;

    public void TakeFocus(NavigationMethod method) => List.Table.FocusChosen(method);

    /// <summary>What a page that booked something has to say; it is gone by then.</summary>
    internal void Say(string what) => Page.Message.Show(what, MatInfoSeverity.Success);

    private static StackPanel Right(StackPanel cell)
    {
        foreach (var line in cell.Children)
        {
            line.HorizontalAlignment = HorizontalAlignment.Right;
        }

        return cell;
    }

    private static TextBlock LevelCell(StockRow row)
    {
        var cell = MatTable.NumberCell(row.ReorderLevel is { } level ? Formats.Quantity(level) : "–");
        return row.IsLow ? cell.Use(TextBlock.ForegroundProperty, "Mat.DangerText") : cell;
    }

    private void Show(Control page)
    {
        Page.Message.Hide();
        Ui.MainOf(this)?.Show(StockService.MenuKey, page);
    }

    /// <summary>The item with its stock at every location and the orders that hold some of it.</summary>
    private void Open(StockRow row)
    {
        if (Ui.MainOf(this) is { } window && Session.HasModule("items") && ItemService.Find(row.ItemId) is not null)
        {
            window.Show(StockService.MenuKey, new ItemForm(row.ItemId, isStock: true));
        }
    }

    private void Refresh()
    {
        _isFilling = true;
        var locations = StockService.Locations();
        if (_chosenLocation is { } chosen && locations.All(location => location.Id != chosen))
        {
            _chosenLocation = null;
        }

        ChoiceBox.Set(_location, locations.Select(location => new ChoiceEntry(location.Id.ToString("D"), location.Name)), _chosenLocation?.ToString("D"), T("Alle Lagerorte", "All locations"));
        _isFilling = false;
        List.Refresh();
        ShowFigures();
        UpdateActions();
    }

    private void ShowFigures()
    {
        var overview = StockService.Summary();
        var place = StockService.Locations().FirstOrDefault(location => location.Id == _chosenLocation)?.Name;
        Page.Subtitle = (place is null ? T("Bestand über alle Lagerorte", "Stock at every location") : F("Bestand in „{0}“", "Stock at “{0}”", place))
            + (SyncService.Status.LastSync is { } last ? F(" · Stand {0}", " · as of {0}", Formats.When(last)) : "");
        if (overview?.Summary is not { } now)
        {
            foreach (var tile in Tiles.Children.OfType<MatStatTile>())
            {
                tile.Show("–");
            }

            _value.IsVisible = ItemService.SeesPurchasePrices;
            _age.IsVisible = false;
            return;
        }

        _value.IsVisible = now.Value is not null;
        _value.Show(Formats.Money(now.Value ?? 0, now.Currency), string.Join(" · ", now.Locations.Where(location => location.Value is > 0).Take(3).Select(location => $"{location.Name} {Share(location.Value!.Value, now.Value!.Value)}")));
        _items.Show(Formats.Quantity(now.ItemsOnHand), F("von {0} mit Bestandsführung", "of {0} the stock keeps count of", Formats.Quantity(now.TrackedItems)));
        _reserved.Show(now.ReservedLines == 1 ? T("1 Position", "1 line") : F("{0} Positionen", "{0} lines", Formats.Quantity(now.ReservedLines)),
            now.ReservedOrders == 1 ? T("in 1 offenen Auftrag", "in 1 open order") : F("in {0} offenen Aufträgen", "in {0} open orders", Formats.Quantity(now.ReservedOrders)));
        var shortages = now.Shortages switch
        {
            0 => T("Keine Fehlmenge", "No shortage"),
            1 => T("1 Fehlmenge", "1 shortage"),
            _ => F("{0} Fehlmengen", "{0} shortages", now.Shortages),
        };
        _low.Show(Formats.Quantity(now.BelowReorderLevel), now.BelowAndOrdered is > 0 and var ordered ? $"{shortages} · {F("{0} bereits bestellt", "{0} already ordered", ordered)}" : shortages);
        _age.IsVisible = !SyncService.Status.CanWrite;
        _age.Text = F("Kennzahlen von {0}", "Figures from {0}", Formats.When(overview.At));
    }

    private static string Share(decimal part, decimal all) => all == 0 ? "" : Formats.Quantity(Math.Round(part / all * 100)) + " %";

    private async Task LoadAsync(CancellationToken ct)
    {
        await StockService.RefreshSummaryAsync(ct); // it goes into the cache, and the page draws itself again
        var answer = await StockService.MovementsAsync(new MovementFilter(PageSize: LatestCount), ct);
        ct.ThrowIfCancellationRequested();
        if (answer.State == AnswerState.Outdated)
        {
            return;
        }

        _latestRows.Children.Clear();
        foreach (var movement in answer.Value?.Rows.Items.Take(LatestCount) ?? [])
        {
            _latestRows.Children.Add(HomeTiles.Row(LatestRow(movement)));
        }

        _hasLatest = _latestRows.Children.Count > 0; // without the server the journal's own page says why
        ShowLatestCard();
    }

    private static Grid LatestRow(MovementDto movement)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("76,*,Auto"), ColumnSpacing = 12 };
        var quantity = Ui.Colored(StockPages.Signed(movement.Quantity), movement.Quantity < 0 ? "Mat.DangerText" : "Mat.SuccessText", weight: FontWeight.SemiBold);
        quantity.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(Ui.Cell(quantity, 0, 0));
        line.Children.Add(Ui.Cell(HomeTiles.TwoLines(movement.ItemName, string.Join(" · ", new[] { StockPages.NameOf(movement.Kind), movement.LocationName, StockPages.ReferenceOf(movement) }.Where(word => word.Length > 0))), 0, 1));
        var day = Ui.Text(Formats.Date(movement.MovementDate), "MatText.Muted");
        day.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(Ui.Cell(day, 0, 2));
        return line;
    }

    private void ShowLatestCard() => _latest.IsVisible = _hasRoom && _hasLatest;

    private void UpdateActions()
    {
        List.Table.EmptyText = StockService.Levels().Count > 0 ? T("Nichts gefunden", "Nothing found")
            : SyncService.Status is { IsFilling: true } or { State: SyncState.Syncing, LastSync: null } ? T("Wird geladen …", "Loading …") : T("Noch keine Artikel mit Bestand", "No items with stock yet");
        var canBook = WriteAccess.Has(StockService.BookRight);
        ReceiptButton.IsEnabled = canBook;
        IssueButton.IsEnabled = CountButton.IsEnabled = canBook && StockService.Locations().Count > 0;
        TransferButton.IsEnabled = canBook && StockService.Locations().Count > 1;
        ToolTip.SetShowOnDisabled(TransferButton, true);
        ToolTip.SetTip(TransferButton, StockService.Locations().Count > 1 ? null : T("Es gibt nur einen Lagerort.", "There is only one location."));
        LevelButton.IsEnabled = Chosen is not null && WriteAccess.Has(StockService.ManageRight);
    }

    private void Subscribe()
    {
        Cache.Changed += OnCacheChanged;
        Session.Changed += OnStateChanged;
        SyncService.StatusChanged += OnStateChanged;
    }

    private void Unsubscribe()
    {
        Cache.Changed -= OnCacheChanged;
        Session.Changed -= OnStateChanged;
        SyncService.StatusChanged -= OnStateChanged;
    }

    private void OnCacheChanged(object? sender, CacheChangedEventArgs e)
    {
        if (!_isQueued)
        {
            _isQueued = true;
            Ui.Post(() =>
            {
                _isQueued = false;
                Refresh();
            });
        }
    }

    private void OnStateChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        ShowFigures();
        UpdateActions();
    });
}
