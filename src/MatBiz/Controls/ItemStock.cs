using Avalonia;
using Avalonia.Controls;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Stock;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Pages;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// The stock of one item in its form: how much lies where (from the cache), the orders that hold some of it (from the server) and when it is ordered again. It only shows: whatever books has a page of
/// its own.
/// </summary>
internal sealed class ItemStock : UserControl
{
    private readonly TextBlock _sum = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly PartList<ReservationDto> _reservations;
    private Guid? _item;

    /// <param name="ask">Asks only in the company the form belongs to.</param>
    public ItemStock(Func<Func<CancellationToken, Task<ServerAnswer<List<ReservationDto>>>>, Task<ServerAnswer<List<ReservationDto>>>> ask)
    {
        Places = new MatTable<StockAtLocationDto>(T("Bestand je Lagerort", "Stock at each location")) { MinHeight = 90, EmptyText = T("Noch kein Bestand", "No stock yet") };
        Places.AddColumn(T("Lagerort", "Location"), "*", place => MatTable.TextCell(place.Name, isStrong: true))
            .AddColumn(T("Bestand", "On hand"), "100", place => BizCells.Quantity(place.OnHand), alignRight: true)
            .AddColumn(T("Reserviert", "Reserved"), "100", place => MatTable.NumberCell(place.Reserved == 0 ? "–" : Formats.Quantity(place.Reserved)), alignRight: true)
            .AddColumn(T("Verfügbar", "Available"), "100", place => StockPages.Available(place.Available), alignRight: true);
        _reservations = new PartList<ReservationDto>(T("Reserviert für", "Reserved for"), ct => _item is { } item ? ask(token => StockService.ReservationsAsync(item, ct)) : Task.FromResult(new ServerAnswer<List<ReservationDto>>(AnswerState.Here, [])),
                reservation => reservation.Id, () => false)
            .Texts(T("Kein Auftrag hält etwas davon", "No order holds any of it"), T("Welche Aufträge es sind, zeigt nur der Server.", "Only the server shows which orders they are."));
        _reservations.Table
            .AddColumn(T("Auftrag", "Order"), "*", reservation => MatTable.TextCell(reservation.OrderNumber ?? "–", isStrong: true))
            .AddColumn(T("Lagerort", "Location"), "*", reservation => MatTable.TextCell(reservation.LocationName, "Mat.TextMuted"))
            .AddColumn(T("Menge", "Quantity"), "100", reservation => BizCells.Quantity(reservation.Quantity), alignRight: true);
        _reservations.Table.ItemActivated += (_, reservation) =>
        {
            if (reservation.OrderId is { } order)
            {
                Ui.MainOf(this)?.OpenRecord(DocumentKinds.Order, order);
            }
        };
        void Open(Button button, Func<Guid, Control> page) => button.Click += (_, _) =>
        {
            if (_item is { } item)
            {
                Ui.MainOf(this)?.Show(StockService.MenuKey, page(item));
            }
        };
        Open(ReceiptButton, item => new StockBookingForm(isReceipt: true, item));
        Open(IssueButton, item => new StockBookingForm(isReceipt: false, item));
        Open(LevelButton, item => new ReorderLevelForm(item));
        Open(JournalButton, item => new MovementsPage(item));
        Content = new StackPanel
        {
            Children =
            {
                _sum, Places, new MatActionBar { Margin = new Thickness(0, MatTokens.Size.Space3, 0, 0), Children = { ReceiptButton, IssueButton, LevelButton, JournalButton } },
                MatFormFields.Section(T("Reserviert für", "Reserved for")), _reservations,
            },
        };
    }

    internal MatTable<StockAtLocationDto> Places { get; }

    internal PartList<ReservationDto> Reservations => _reservations;

    internal Button ReceiptButton { get; } = Ui.Button("plus", T("Zugang", "Receipt"));

    internal Button IssueButton { get; } = Ui.Button("minus", T("Abgang", "Issue"));

    internal Button LevelButton { get; } = Ui.Button("alert", T("Meldebestand", "Reorder level"));

    internal Button JournalButton { get; } = Ui.Button("clock", T("Lagerjournal", "Stock journal"));

    internal string SumText => _sum.Text ?? "";

    internal bool IsLoading => _reservations.IsLoading;

    /// <summary>The server's page of the terms of the suppliers.</summary>
    public static string? ConditionUrl => ShellService.WebUrlOf("/purchasing/Conditions");

    /// <summary>What the suppliers take for an item.</summary>
    public static MatTable<SupplierConditionDto> ConditionTable()
    {
        var table = new MatTable<SupplierConditionDto>(T("Konditionen der Lieferanten", "Terms of the suppliers")) { MinHeight = 110, EmptyText = T("Noch kein Lieferant", "No supplier yet") };
        return table.AddColumn(T("Lieferant", "Supplier"), "2*", condition => MatTable.TwoLineCell(condition.SupplierName ?? "–", condition.SupplierSku))
            .AddColumn(T("Preis", "Price"), "110", condition => MatTable.NumberCell(condition.Price is { } price ? Formats.Money(price, condition.Currency) : "–", isStrong: true), alignRight: true)
            .AddColumn(T("Mindestmenge", "Minimum"), "110", condition => MatTable.NumberCell(condition.MinQuantity is { } least ? Formats.Quantity(least) : "–"), alignRight: true)
            .AddColumn(T("Lieferzeit", "Lead time"), "100", condition => MatTable.TextCell(condition.LeadTimeDays is { } days ? days == 1 ? T("1 Tag", "1 day") : F("{0} Tage", "{0} days", days) : "–", "Mat.TextMuted"))
            .AddColumn(T("Bevorzugt", "Preferred"), "90", condition => BizCells.Check(condition.IsPreferred, T("Bevorzugt", "Preferred")));
    }

    /// <summary>Shows an item; null: none.</summary>
    public void Show(Guid? item)
    {
        var isOther = item != _item;
        _item = item;
        var level = item is { } id ? StockService.LevelOf(id) : null;
        Places.SetItems([.. (level?.Locations ?? []).Select(place => place with { Name = StockService.NameOfLocation(place.LocationId, place.Name) })], place => place.LocationId, selectFirst: false);
        var unit = level?.Unit ?? "";
        _sum.Text = level is null ? "" : string.Join(" · ", new[]
        {
            F("Da sind {0} {1}", "There are {0} {1}", Formats.Quantity(level.OnHand), unit).TrimEnd(), F("verfügbar {0}", "{0} available", Formats.Quantity(level.Available)),
            level.ReorderLevel is { } least ? F("Meldebestand {0}", "reorder level {0}", Formats.Quantity(least)) : null,
            level.TargetLevel is { } target ? F("auffüllen bis {0}", "fill up to {0}", Formats.Quantity(target)) : null,
            StockService.Summary()?.OnOrder.FirstOrDefault(order => order.ItemId == level.ItemId) is { } ordered ? F("bestellt {0}", "{0} ordered", Formats.Quantity(ordered.Quantity)) : null,
        }.OfType<string>());
        ReceiptButton.IsEnabled = WriteAccess.Has(StockService.BookRight);
        IssueButton.IsEnabled = ReceiptButton.IsEnabled && level?.OnHand > 0;
        LevelButton.IsEnabled = WriteAccess.Has(StockService.ManageRight);
        if (isOther)
        {
            _reservations.Reload();
        }
    }
}
