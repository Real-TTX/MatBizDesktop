using System.Text.Json;
using MatBiz.Contracts.Items;
using MatBiz.Contracts.Lists;
using MatBiz.Contracts.Stock;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Items;

namespace MatBiz.Core.Business;

/// <summary>Which rows of the stock a list shows.</summary>
public enum StockShow
{
    All = 0,

    /// <summary>Below the reorder level.</summary>
    Low = 1,

    /// <summary>An order holds some of it.</summary>
    Reserved = 2,

    /// <summary>A purchase order still brings some of it.</summary>
    Ordered = 3,
}

/// <summary>How a list of the stock is ordered.</summary>
public enum StockOrder
{
    Name = 0,
    Number = 1,
    OnHand = 2,
    Available = 3,
}

/// <summary>Which rows a list of the stock shows; without a location all of them.</summary>
public sealed record StockFilter(string Search = "", Guid? Location = null, StockShow Show = StockShow.All, StockOrder Order = StockOrder.Name);

/// <summary>An item at a location, or an item that never had any stock (no location).</summary>
public sealed record StockRow(Guid ItemId, string Number, string Name, string? Category, string Unit, Guid? LocationId, string? LocationName, decimal OnHand, decimal Reserved, decimal Available, decimal? ReorderLevel, bool IsLow)
{
    /// <summary>What placed purchase orders still bring, on the first row of the item only: nobody knows yet where the goods will lie.</summary>
    public decimal Ordered { get; init; }

    /// <summary>The purchase order that brings it first.</summary>
    public string? OrderNumber { get; init; }

    public Guid? OrderId { get; init; }

    /// <summary>What tells the rows of a list apart.</summary>
    public string Key => $"{ItemId:N}/{LocationId:N}";
}

/// <summary>What placed purchase orders still bring of an item.</summary>
public sealed record StockOnOrder(Guid ItemId, decimal Quantity, string? OrderNumber, Guid? OrderId);

/// <summary>The figures above the stock and what is on order, as the server said them last. No stream brings them, so they are kept with their time: without the server the page shows those.</summary>
public sealed record StockOverview(Guid Id, long Revision, DateTimeOffset At, StockSummaryDto Summary, IReadOnlyList<StockOnOrder> OnOrder);

/// <summary>Which movements a page of the journal shows.</summary>
public sealed record MovementFilter(string Search = "", StockMovementKind? Kind = null, Guid? Location = null, Guid? Item = null, DocumentPeriod Period = DocumentPeriod.All, int Page = 1, int PageSize = 50);

/// <summary>A page of the journal. <paramref name="IsCut"/>: the period has more movements than this program looks through, the older ones are missing.</summary>
public sealed record MovementPage(PageResult<MovementDto> Rows, bool IsCut = false);

/// <summary>
/// The stock of the open company. The levels, the locations and the stocktakes come with the stream and are read from the cache; the journal, the reservations and the figures are asked for when a page
/// shows them. Every booking happens at the server alone, which decides whether the goods are there: nothing is kept for later.
/// </summary>
public static class StockService
{
    public const string Module = "stock";

    /// <summary>The stock of an item over every location, under the id of the item.</summary>
    public const string LevelType = "stock.level";

    public const string LocationType = "stock.location";
    public const string MenuKey = "stock.Menu.Stock";
    public const string ReadRight = "stock.read";
    public const string BookRight = "stock.book";
    public const string ManageRight = "stock.manage";

    /// <summary>The journal can be read back this far for a period: the server has no filter for one.</summary>
    internal const int MostMovements = 1000;

    internal const string OverviewType = "stock.overview";
    private const int MovementPageSize = 200;

    private static readonly Guid OverviewId = new("0198c1a0-0000-7000-8000-0000005700c4");

    /// <summary>The figures are written anew at least this often while a page asks for them, so their time says something.</summary>
    private static readonly TimeSpan OverviewIsWritten = TimeSpan.FromMinutes(5);

    /// <summary>The kinds of the module, before <see cref="SyncService.Start"/>.</summary>
    public static void RegisterKinds()
    {
        CacheKinds.Register(Module, LevelType, new RecordPaths("stock/levels"), StockJson.Default.StockLevelDto, level => level.ItemName, _ => "", isSearchable: false);
        CacheKinds.Register(Module, LocationType, new RecordPaths("stock/locations"), StockJson.Default.LocationDto, location => location.Name, _ => "", isSearchable: false);
        CacheKinds.Register(Module, StocktakeService.Type, new RecordPaths("stock/stocktakes", Actions: ""), StockJson.Default.StocktakeDto, stocktake => stocktake.LocationName, _ => "", isSearchable: false);
        CacheKinds.Register(Module, OverviewType, new RecordPaths("stock/summary"), StockJson.Default.StockOverview, _ => "", _ => "", isSearchable: false);
    }

    /// <summary>The module is on, and the person may see the stock.</summary>
    public static bool IsReadable => Session.HasModule(Module) && Session.Can(ReadRight);

    // ---------------------------------------------------------------------------------------------------------------- reading

    /// <summary>The rows of the stock: each item at each location where it has some, and once without a location where it never had any.</summary>
    public static IReadOnlyList<StockRow> Levels(StockFilter? filter = null)
    {
        var wanted = filter ?? new StockFilter();
        return IsReadable ? [.. Arrange(Rows().Where(row => Matches(row, wanted.Search)), wanted)] : [];
    }

    /// <summary>The choices and the order of a list, without its search.</summary>
    public static IEnumerable<StockRow> Arrange(IEnumerable<StockRow> rows, StockFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var names = StringComparer.CurrentCultureIgnoreCase;
        var chosen = rows.Where(row => (filter.Location is null || row.LocationId == filter.Location) && filter.Show switch
        {
            StockShow.Low => row.IsLow,
            StockShow.Reserved => row.Reserved != 0,
            StockShow.Ordered => row.Ordered != 0,
            _ => true,
        });
        return filter.Order switch
        {
            StockOrder.Number => chosen.OrderBy(row => row.Number, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.LocationName, names),
            StockOrder.OnHand => chosen.OrderBy(row => row.OnHand).ThenBy(row => row.Name, names),
            StockOrder.Available => chosen.OrderBy(row => row.Available).ThenBy(row => row.Name, names),
            _ => chosen.OrderBy(row => row.Name, names).ThenBy(row => row.Number, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.LocationName, names),
        };
    }

    /// <summary>Every word of a search stands in the row, without regard to case and accents.</summary>
    public static bool Matches(StockRow row, string search)
    {
        ArgumentNullException.ThrowIfNull(row);
        return SearchWords.Match(search, row.Name, row.Number, row.Category, row.LocationName);
    }

    /// <summary>The stock of an item over every location; null: it never had any, or this computer does not know it.</summary>
    public static StockLevelDto? LevelOf(Guid item) => Cache.Find<StockLevelDto>(item);

    /// <summary>The figures as the server said them last, with their time; null: it has not said them yet.</summary>
    public static StockOverview? Summary() => Cache.Find<StockOverview>(OverviewId);

    /// <summary>The locations in use, the default one first.</summary>
    public static IReadOnlyList<LocationDto> Locations() =>
        [.. Cache.All<LocationDto>().Where(location => location.IsActive).OrderByDescending(location => location.IsDefault).ThenBy(location => location.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The items the stock keeps count of, for a choice.</summary>
    public static IEnumerable<ItemDto> Items() => ItemService.List().Where(IsTracked);

    /// <summary>The stock keeps count of this item: goods, unless somebody switched it off for one.</summary>
    public static bool IsTracked(ItemDto? item) => item is { Kind: ItemKind.Goods, TracksStock: true };

    /// <summary>The items below their reorder level: the count at the menu entry.</summary>
    public static int CountLow()
    {
        var knowsItems = KnowsItems;
        return IsReadable ? Cache.All<StockLevelDto>().Count(level => level.IsLow && IsCounted(level, knowsItems ? Cache.Find<ItemDto>(level.ItemId) : null, knowsItems)) : 0;
    }

    /// <summary>The name of a location as it is now: the server does not send a stock or a stocktake again because its location was renamed.</summary>
    /// <param name="id">The location.</param>
    /// <param name="known">The name that came with the record: for a location this computer does not have.</param>
    public static string NameOfLocation(Guid id, string known) => Cache.Find<LocationDto>(id)?.Name ?? known;

    private static bool KnowsItems => Session.Can(ItemService.ReadRight) && CacheKinds.Of<ItemDto>(null).Any();

    /// <summary>The stock still keeps count of the item: when it is deleted or its count is switched off, the server says so of the item only, and its last level stays here.</summary>
    private static bool IsCounted(StockLevelDto level, ItemDto? item, bool knowsItems) => knowsItems ? IsTracked(item) : level.TracksStock;

    /// <summary>The address of the server's page of the stock.</summary>
    public static string? WebUrl => ShellService.WebUrlOf("/stock");

    /// <summary>The figures as they are kept, with the time they are from.</summary>
    internal static StockOverview OverviewOf(StockSummaryDto figures, IReadOnlyList<StockOnOrder> onOrder) => new(OverviewId, AppClock.UtcNow.UtcTicks, AppClock.UtcNow, figures, onOrder);

    internal static IReadOnlyList<StockOnOrder> OnOrder(IEnumerable<StockRowDto> rows) => [.. rows.Where(row => row.Ordered is > 0).Select(row => new StockOnOrder(row.ItemId, row.Ordered!.Value, row.OrderNumber, row.OrderId))];

    /// <summary>Asks the server for the figures and for what is on order; <see cref="Summary"/> has them afterwards. Nothing changes when they are the same as a moment ago.</summary>
    public static async Task<AnswerState> RefreshSummaryAsync(CancellationToken ct = default)
    {
        var run = SyncService.Open;
        var summary = await ShellService.AskAsync("stock/summary", StockJson.Default.StockSummaryDto, ct).ConfigureAwait(false);
        if (summary.Value is not { } figures)
        {
            return summary.State;
        }

        IReadOnlyList<StockOnOrder> onOrder = [];
        if (PurchasingService.IsReadable)
        {
            var rows = new List<StockRowDto>();
            for (var (number, isOver) = (1, false); !isOver; number++)
            {
                var ordered = await ShellService.AskAsync($"stock/levels?show=ordered&page={number}&pageSize=200", StockJson.Default.PageResultStockRowDto, ct).ConfigureAwait(false);
                if (ordered.State is AnswerState.NotReached or AnswerState.Outdated)
                {
                    return ordered.State;
                }

                rows.AddRange(ordered.Value?.Items ?? []);
                isOver = ordered.Value is not { Items.Count: > 0 } page || number * page.PageSize >= page.Matching; // the server says how long a page is
            }

            onOrder = OnOrder(rows);
        }

        var now = OverviewOf(figures, onOrder);
        if (Summary() is not { } before || !Cache.IsSame(before with { Revision = 0, At = default }, now with { Revision = 0, At = default }) || (now.At - before.At).Duration() >= OverviewIsWritten)
        {
            run?.Take(CacheKinds.One<StockOverview>(null), OverviewId, JsonSerializer.SerializeToElement(now, StockJson.Default.StockOverview));
        }

        return AnswerState.Here;
    }

    /// <summary>
    /// A page of the journal, the newest movements first. The server has no choice of a period: since it sorts by the day, a period is read from today back to its first day and cut into pages here.
    /// </summary>
    public static async Task<ServerAnswer<MovementPage>> MovementsAsync(MovementFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Period == DocumentPeriod.All)
        {
            var (state, page) = await PageAsync(filter.Page, filter.PageSize).ConfigureAwait(false);
            return new ServerAnswer<MovementPage>(state, page is null ? null : new MovementPage(page));
        }

        var (from, to) = DocumentService.DaysOf(filter.Period);
        var found = new List<MovementDto>();
        var (isOver, looked) = (false, 0);
        for (var number = 1; !isOver && looked < MostMovements; number++)
        {
            var (state, page) = await PageAsync(number, MovementPageSize).ConfigureAwait(false);
            if (page is null)
            {
                return new ServerAnswer<MovementPage>(state);
            }

            looked += page.Items.Count;
            found.AddRange(page.Items.Where(movement => !(movement.MovementDate < from) && !(movement.MovementDate > to)));
            isOver = page.Items.Count == 0 || page.Items[^1].MovementDate < from || (long)number * Math.Max(1, page.PageSize) >= page.Matching;
        }

        return new ServerAnswer<MovementPage>(AnswerState.Here,
            new MovementPage(new PageResult<MovementDto>([.. found.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize)], found.Count, found.Count, filter.Page, filter.PageSize), IsCut: !isOver));

        async Task<(AnswerState State, PageResult<MovementDto>? Page)> PageAsync(int number, int size)
        {
            var query = new List<string> { $"page={number}", $"pageSize={size}" };
            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                query.Add("q=" + Uri.EscapeDataString(filter.Search.Trim()));
            }

            if (filter.Kind is { } kind)
            {
                query.Add("kind=" + kind);
            }

            if (filter.Location is { } location && Cache.Find<LocationDto>(location) is { } place)
            {
                query.Add("location=" + Uri.EscapeDataString(place.Code));
            }

            if (filter.Item is { } item)
            {
                query.Add($"item={item:D}");
            }

            var answer = await ShellService.AskAsync("stock/movements?" + string.Join('&', query), StockJson.Default.PageResultMovementDto, ct).ConfigureAwait(false);
            return (answer.State, answer.Value);
        }
    }

    /// <summary>The orders that hold some of an item, the oldest first.</summary>
    public static async Task<ServerAnswer<List<ReservationDto>>> ReservationsAsync(Guid item, CancellationToken ct = default)
    {
        var answer = await ShellService.AskAsync($"stock/reservations?item={item:D}&pageSize=200", StockJson.Default.PageResultReservationDto, ct).ConfigureAwait(false);
        return new ServerAnswer<List<ReservationDto>>(answer.State, answer.Value is null ? null : [.. answer.Value.Items]);
    }

    // ---------------------------------------------------------------------------------------------------------------- booking

    /// <summary>Books goods in (a quantity above zero) or out (below zero).</summary>
    public static async Task<MovementDto> BookAsync(BookingInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(BookRight, attempt);
        DemandItem(input.ItemId);
        if (input.LocationId is null && Locations().Count > 0) // without any the first booking makes the main one
        {
            throw NoLocation("locationId");
        }

        DemandQuantity(input.Quantity);
        if (input.UnitCost < 0)
        {
            throw new BusinessException(T("Der Preis darf nicht negativ sein.", "The price must not be negative."), "unitCost");
        }

        return await Records.PostAsync("stock/bookings", RecordInput.Of(input, StockJson.Default.BookingInput), StockJson.Default.MovementDto, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Moves goods from one location to another.</summary>
    public static async Task<MovementDto> TransferAsync(TransferInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(BookRight, attempt);
        DemandItem(input.ItemId);
        if (input.FromLocationId is null || input.ToLocationId is null)
        {
            throw NoLocation(input.FromLocationId is null ? "fromLocationId" : "toLocationId");
        }

        if (input.FromLocationId == input.ToLocationId)
        {
            throw new BusinessException(T("Wähle einen anderen Lagerort als den, von dem es kommt.", "Choose another location than the one it comes from."), "toLocationId");
        }

        DemandQuantity(input.Quantity);
        if (input.Quantity < 0)
        {
            throw new BusinessException(T("Die Menge muss größer als 0 sein.", "The quantity must be more than 0."), "quantity");
        }

        return await Records.PostAsync("stock/transfers", RecordInput.Of(input, StockJson.Default.TransferInput), StockJson.Default.MovementDto, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Sets the stock of an item at a location to what somebody counted; the difference is booked as a correction.</summary>
    public static async Task<MovementDto> CountAsync(CountInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(BookRight, attempt);
        DemandItem(input.ItemId);
        if (input.LocationId is null)
        {
            throw NoLocation("locationId");
        }

        DemandCounted(input.Counted ?? throw new BusinessException(T("Gib ein, wie viele du gezählt hast.", "Enter how many you counted."), "counted"));
        return await Records.PostAsync("stock/counts", RecordInput.Of(input, StockJson.Default.CountInput), StockJson.Default.MovementDto, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Sets when an item is to be ordered again and up to how many; null takes a value away.</summary>
    public static async Task<StockLevelDto> SetReorderLevelAsync(Guid item, ReorderInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(ManageRight, attempt);
        foreach (var (field, value) in new[] { ("reorderLevel", input.ReorderLevel), ("targetLevel", input.TargetLevel) })
        {
            if (value < 0)
            {
                throw new BusinessException(T("Der Bestand darf nicht negativ sein.", "The stock must not be negative."), field);
            }
        }

        if (input.TargetLevel < input.ReorderLevel)
        {
            throw new BusinessException(T("„Auffüllen bis“ liegt unter dem Meldebestand.", "“Fill up to” is below the reorder level."), "targetLevel");
        }

        var run = SyncService.Open;
        try
        {
            var level = await Records.PutAsync($"stock/levels/{item:D}/reorder", RecordInput.Of(input, StockJson.Default.ReorderInput), StockJson.Default.StockLevelDto, attempt, ct).ConfigureAwait(false);
            run?.TakeLevel(level);
            return level;
        }
        catch (ConflictException conflict) when (conflict.Current is StockLevelDto now)
        {
            run?.TakeLevel(now);
            throw;
        }
    }

    internal static void DemandCounted(decimal counted)
    {
        if (counted < 0)
        {
            throw new BusinessException(T("Weniger als 0 kann nicht da sein.", "There can’t be less than 0."), "counted");
        }
    }

    private static void DemandItem(Guid? item)
    {
        if (item is null)
        {
            throw new BusinessException(T("Wähle einen Artikel.", "Choose an item."), "itemId");
        }
    }

    private static void DemandQuantity(decimal? quantity)
    {
        if (quantity is null or 0)
        {
            throw new BusinessException(T("Gib eine Menge ein.", "Enter a quantity."), "quantity");
        }
    }

    private static BusinessException NoLocation(string field) => new(T("Wähle einen Lagerort.", "Choose a location."), field);

    private static IEnumerable<StockRow> Rows()
    {
        var knowsItems = KnowsItems;
        var items = knowsItems ? Cache.All<ItemDto>().ToDictionary(item => item.Id) : [];
        var onOrder = (PurchasingService.IsReadable ? Summary()?.OnOrder ?? [] : []).GroupBy(order => order.ItemId).ToDictionary(orders => orders.Key, orders => orders.First());
        var seen = new HashSet<Guid>();
        foreach (var level in Cache.All<StockLevelDto>())
        {
            var item = items.GetValueOrDefault(level.ItemId);
            seen.Add(level.ItemId);
            if (!IsCounted(level, item, knowsItems))
            {
                continue; // deleted, or nobody counts it any more
            }

            var row = new StockRow(level.ItemId, item?.Number ?? level.ItemNumber, item?.Name ?? level.ItemName, item?.Category, level.Unit, null, null, 0, 0, 0, level.ReorderLevel, level.IsLow);
            var isFirst = true;
            foreach (var at in level.Locations)
            {
                yield return WithOrder(row with { LocationId = at.LocationId, LocationName = NameOfLocation(at.LocationId, at.Name), OnHand = at.OnHand, Reserved = at.Reserved, Available = at.Available }, isFirst);
                isFirst = false;
            }

            if (isFirst)
            {
                yield return WithOrder(row with { OnHand = level.OnHand, Reserved = level.Reserved, Available = level.Available }, isFirst);
            }
        }

        foreach (var item in items.Values.Where(item => IsTracked(item) && item.Status == ItemStatus.Active && !seen.Contains(item.Id)))
        {
            yield return WithOrder(new StockRow(item.Id, item.Number, item.Name, item.Category, item.UnitLabel, null, null, 0, 0, 0, null, false), isFirst: true);
        }

        StockRow WithOrder(StockRow row, bool isFirst) =>
            isFirst && onOrder.GetValueOrDefault(row.ItemId) is { } order ? row with { Ordered = order.Quantity, OrderNumber = order.OrderNumber, OrderId = order.OrderId } : row;
    }
}
