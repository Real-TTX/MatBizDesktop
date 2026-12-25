using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Items;
using MatBiz.Contracts.Lists;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Contracts.Stock;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;

namespace MatBiz.Core.Business;

/// <summary>
/// The stock, the purchases and the delivery notes of the sample company, with what the server answers when somebody asks about them. The pictures and the self test only read; the server of the tests
/// keeps one of these for each company and changes what is in it.
/// </summary>
internal sealed class SampleStock
{
    public static readonly Guid MainStore = SampleCompany.IdOf(701);
    public static readonly Guid Workshop = SampleCompany.IdOf(702);
    public static readonly Guid Outside = SampleCompany.IdOf(703);
    public static readonly Guid OpenStocktake = SampleCompany.IdOf(7501);
    public static readonly Guid PostedStocktake = SampleCompany.IdOf(7502);
    public static readonly Guid PlacedOrder = SampleCompany.IdOf(2073);
    public static readonly Guid PartlyReceivedOrder = SampleCompany.IdOf(2072);
    public static readonly Guid DraftDelivery = SampleCompany.IdOf(3205);
    public static readonly Guid IssuedDelivery = SampleCompany.IdOf(3204);
    public static readonly Guid Cable = SampleCompany.IdOf(214);
    public static readonly Guid Belt = SampleCompany.IdOf(301);

    private static readonly Guid Supplier = SampleCompany.IdOf(18);

    private readonly DateOnly _today;

    /// <param name="isEmpty">Nothing yet: a test adds what it needs.</param>
    public SampleStock(bool isEmpty = false)
    {
        _today = new DateOnly(2026, 12, 14);
        if (!isEmpty)
        {
            Fill();
        }
    }

    /// <summary>What there is of an item at a location, the unit it is counted in and what it cost.</summary>
    internal sealed record Place(Guid Item, Guid Location, decimal OnHand, decimal Reserved = 0);

    /// <summary>When an item is ordered again; its revision goes on with every change.</summary>
    internal sealed record Reorder(decimal? Level, decimal? Target, long Revision);

    public List<LocationDto> Locations { get; } = [];

    public List<Place> Places { get; } = [];

    public Dictionary<Guid, Reorder> ReorderLevels { get; } = [];

    /// <summary>The latest at the end.</summary>
    public List<MovementDto> Movements { get; } = [];

    public List<ReservationDto> Reservations { get; } = [];

    public Dictionary<Guid, StocktakeDto> Stocktakes { get; } = [];

    public List<SupplierConditionDto> Conditions { get; } = [];

    public List<ReceiptDto> Receipts { get; } = [];

    public Dictionary<Guid, DeliveryDto> Deliveries { get; } = [];

    /// <summary>The items; the server of the tests has its own.</summary>
    public Func<IReadOnlyList<ItemDto>> Items { get; set; } = SampleCompany.Items;

    /// <summary>The orders, also the ones to suppliers; the server of the tests has its own.</summary>
    public Func<IEnumerable<DocumentDto>> Documents { get; set; } = () => [.. SampleCompany.Documents().Concat(PurchaseOrders()).Select(known => known.Document)];

    /// <summary>The module purchasing is on.</summary>
    public bool HasPurchasing { get; set; } = true;

    /// <summary>The most rows one answer has, whatever was asked for.</summary>
    public int LargestPage { get; set; } = 200;

    // ---------------------------------------------------------------------------------------------------------------- what follows from it

    public StockLevelDto LevelOf(Guid item)
    {
        var known = Items().FirstOrDefault(known => known.Id == item);
        var places = Places.Where(place => place.Item == item && (place.OnHand != 0 || place.Reserved != 0)).OrderByDescending(place => LocationOf(place.Location).IsDefault).ToList();
        var (onHand, reserved, reorder) = (places.Sum(place => place.OnHand), places.Sum(place => place.Reserved), ReorderLevels.GetValueOrDefault(item));
        return new StockLevelDto
        {
            ItemId = item, ItemNumber = known?.Number ?? "", ItemName = known?.Name ?? "", Unit = known?.UnitLabel ?? "", TracksStock = known?.TracksStock ?? false, OnHand = onHand, Reserved = reserved, Available = onHand - reserved,
            ReorderLevel = reorder?.Level, TargetLevel = reorder?.Target, IsLow = onHand < reorder?.Level, AverageCost = known?.PurchasePrice, Value = known?.PurchasePrice * onHand, Revision = reorder?.Revision ?? 0,
            Locations = [.. places.Select(place => new StockAtLocationDto { LocationId = place.Location, Code = LocationOf(place.Location).Code, Name = LocationOf(place.Location).Name, OnHand = place.OnHand, Reserved = place.Reserved, Available = place.OnHand - place.Reserved })],
        };
    }

    /// <summary>What placed orders still bring of an item, with the first of them.</summary>
    public (decimal Quantity, DocumentDto? Order) OnOrder(Guid item)
    {
        var open = Expected().SelectMany(order => order.Lines.Where(line => line.ItemId == item && line.Ordered > line.Received).Select(line => (order.OrderId, Open: line.Ordered - line.Received))).ToList(); // what stands on a draft has not come either
        return (open.Sum(line => line.Open), open.Count == 0 ? null : Documents().First(document => document.Id == open[0].OrderId));
    }

    /// <summary>The orders whose goods have not all come, with every line of them.</summary>
    public List<ExpectedOrderDto> Expected() =>
    [
        .. Documents().Where(document => document.TypeId == PurchasingDocuments.Order && document.State is PurchaseOrderStates.Ordered or PurchaseOrderStates.PartiallyReceived).Select(document => new ExpectedOrderDto
        {
            OrderId = document.Id, Number = document.Number, SupplierId = document.ContactId, SupplierName = document.Contact?.Name, OrderDate = document.DocumentDate, State = document.State, StateLabel = document.StateLabel,
            ExpectedDate = document.Fields.TryGetValue(PurchasingDocuments.ExpectedDate, out var day) && DateOnly.TryParseExact(day.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expected) ? expected : null,
            Lines = OpenOf(document),
        }).Select(order => order with { IsLate = order.ExpectedDate < AppClock.Today }),
    ];

    /// <summary>What of an order came in and what is still to come.</summary>
    public List<OpenLineDto> OpenOf(DocumentDto order) =>
    [
        .. order.Lines.Where(line => line.Kind == DocumentLineKind.Item).Select(line =>
        {
            decimal Of(string state) => Receipts.Where(receipt => receipt.State == state && receipt.OrderId == order.Id).SelectMany(receipt => receipt.Lines).Where(come => come.OrderLineId == line.Id).Sum(come => come.Quantity);
            var (received, drafted) = (Of(ReceiptStates.Booked), Of(ReceiptStates.Draft));
            return new OpenLineDto
            {
                OrderLineId = line.Id, Position = line.Position, ItemId = line.ItemId, ItemNumber = line.ItemNumber, Name = line.Name, Unit = line.Unit, Ordered = line.Quantity, Received = received, Drafted = drafted,
                Open = Math.Max(0, line.Quantity - received - drafted),
                SupplierSku = line.Fields.TryGetValue(PurchasingDocuments.SupplierSku, out var number) ? number.GetString() : null,
            };
        }),
    ];

    /// <summary>What of an order was delivered and what is still to be, in the words the server has for every type of document.</summary>
    public List<DocumentOpenQuantity> ToDeliver(DocumentDto order) =>
    [
        .. order.Lines.Where(line => line.Kind == DocumentLineKind.Item).Select(line =>
        {
            decimal Of(DocumentPhase phase) => Deliveries.Values.Where(delivery => delivery.OrderId == order.Id && delivery.Phase == phase).SelectMany(delivery => delivery.Lines).Where(gone => gone.OrderLineId == line.Id).Sum(gone => gone.Quantity);
            var (delivered, drafted) = (Of(DocumentPhase.Issued), Of(DocumentPhase.Draft));
            return new DocumentOpenQuantity(line.Id, line.Name, line.Quantity, delivered, drafted, Math.Max(0, line.Quantity - delivered - drafted));
        }),
    ];

    /// <summary>What lies below its reorder level and is not on its way.</summary>
    public ReorderProposalDto Proposal()
    {
        var lines = new List<ReorderLineDto>();
        var covered = 0;
        foreach (var (item, reorder) in ReorderLevels.Where(known => LevelOf(known.Key).IsLow))
        {
            var level = LevelOf(item);
            var condition = Conditions.Where(known => known.ItemId == item).OrderByDescending(known => known.IsPreferred).FirstOrDefault();
            var ordered = OnOrder(item).Quantity;
            var drafted = Documents().Where(document => document is { TypeId: PurchasingDocuments.Order, State: PurchaseOrderStates.Draft }).SelectMany(document => document.Lines).Where(line => line.ItemId == item).Sum(line => line.Quantity);
            var missing = (reorder.Target ?? reorder.Level ?? 0) - level.Available - ordered - drafted;
            if (missing <= 0)
            {
                covered++;
                continue;
            }

            var quantity = Math.Max(missing, condition?.MinQuantity ?? 0);
            lines.Add(new ReorderLineDto
            {
                ItemId = item, ItemNumber = level.ItemNumber, ItemName = level.ItemName, Unit = level.Unit, Available = level.Available, ReorderLevel = reorder.Level, Target = reorder.Target ?? reorder.Level ?? 0, Ordered = ordered,
                Drafted = drafted, Quantity = quantity, SupplierId = condition?.SupplierId, SupplierName = condition?.SupplierName, Price = condition?.Price, Currency = condition?.Currency, Amount = condition?.Price * quantity, LeadTimeDays = condition?.LeadTimeDays,
            });
        }

        return new ReorderProposalDto
        {
            Lines = [.. lines.OrderBy(line => line.SupplierName is null).ThenBy(line => line.SupplierName, StringComparer.Ordinal).ThenBy(line => line.ItemNumber, StringComparer.Ordinal)], Covered = covered,
            Totals = [.. lines.Where(line => line.Currency is not null).GroupBy(line => line.Currency!).Select(group => new ReorderTotalDto(group.Key, group.Sum(line => line.Amount ?? 0)))],
            Suppliers = lines.Select(line => line.SupplierId).OfType<Guid>().Distinct().Count(),
        };
    }

    /// <summary>The figures and what is on order, as the client keeps them.</summary>
    public StockOverview Overview() => StockService.OverviewOf(Summary(), StockService.OnOrder(Rows("ordered")));

    public StockSummaryDto Summary()
    {
        var levels = Items().Where(item => item is { Kind: ItemKind.Goods, TracksStock: true }).Select(item => LevelOf(item.Id)).ToList();
        decimal ValueOf(IEnumerable<Place> places) => places.Sum(place => place.OnHand * (Items().FirstOrDefault(item => item.Id == place.Item)?.PurchasePrice ?? 0));
        return new StockSummaryDto
        {
            Currency = "EUR", Value = ValueOf(Places), TrackedItems = levels.Count, ItemsOnHand = levels.Count(level => level.OnHand > 0), BelowReorderLevel = levels.Count(level => level.IsLow),
            BelowAndOrdered = HasPurchasing ? levels.Count(level => level.IsLow && OnOrder(level.ItemId).Quantity > 0) : null, Shortages = levels.Count(level => level.Available < 0), ReservedLines = Reservations.Count,
            ReservedOrders = Reservations.Select(reservation => reservation.OrderId).Distinct().Count(), ReservedValue = Reservations.Sum(reservation => reservation.Quantity * (Items().FirstOrDefault(item => item.Id == reservation.ItemId)?.PurchasePrice ?? 0)),
            Locations = [.. Locations.Select(location => new StockLocationSummaryDto { LocationId = location.Id, Code = location.Code, Name = location.Name, Items = Places.Count(place => place.Location == location.Id && place.OnHand > 0), Value = ValueOf(Places.Where(place => place.Location == location.Id)) })],
        };
    }

    public LocationDto LocationOf(Guid id) => Locations.First(location => location.Id == id);

    /// <summary>The answer to a question as JSON; null: there is no such thing here.</summary>
    /// <param name="path">The path below the API.</param>
    /// <param name="valueOf">A value of the query.</param>
    public string? Answer(string path, Func<string, string?> valueOf) => path.Split('/') switch
    {
        ["stock", "summary"] => Text(Summary(), StockJson.Default.StockSummaryDto),
        ["stock", "levels"] => Text(Page(Rows(valueOf("show")), valueOf), StockJson.Default.PageResultStockRowDto),
        ["stock", "levels", var id] when Guid.TryParse(id, out var item) => Text(LevelOf(item), StockJson.Default.StockLevelDto),
        ["stock", "movements"] => Text(Page(Movements.AsEnumerable().Reverse().OrderByDescending(movement => movement.MovementDate).Where(movement =>
            (valueOf("item") is not { } item || movement.ItemId.ToString("D") == item) && (valueOf("kind") is not { } kind || movement.Kind.ToString() == kind) && (valueOf("location") is not { } code || movement.LocationCode == code)
            && SearchWords.Match(valueOf("q"), movement.ItemName, movement.ItemNumber, movement.ReferenceLabel)), valueOf), StockJson.Default.PageResultMovementDto),
        ["stock", "reservations"] => Text(Page(Reservations.Where(reservation => (valueOf("item") is not { } item || reservation.ItemId.ToString("D") == item) && SearchWords.Match(valueOf("q"), reservation.ItemName, reservation.OrderNumber)), valueOf),
            StockJson.Default.PageResultReservationDto),
        ["stock", "locations"] => Text(Locations, StockJson.Default.ListLocationDto),
        ["stock", "stocktakes", var id] when Guid.TryParse(id, out var wanted) && Stocktakes.TryGetValue(wanted, out var stocktake) => Text(stocktake, StockJson.Default.StocktakeDto),
        ["purchasing", "receipts", "expected"] => Text(Expected(), PurchasingJson.Default.ListExpectedOrderDto),
        ["purchasing", "receipts", var id] when Receipts.Find(receipt => receipt.Id.ToString("D") == id) is { } receipt => Text(receipt, PurchasingJson.Default.ReceiptDto),
        ["purchasing", "orders", var id, "receipts"] => Text([.. Receipts.Where(receipt => receipt.OrderId?.ToString("D") == id)], PurchasingJson.Default.ListReceiptDto),
        ["purchasing", "conditions", var id] when Conditions.Find(condition => condition.Id.ToString("D") == id) is { } condition => Text(condition, PurchasingJson.Default.SupplierConditionDto),
        ["purchasing", "reorder-proposal"] => Text(Proposal(), PurchasingJson.Default.ReorderProposalDto),
        ["sales", "deliveries"] => Text(Page(Deliveries.Values.OrderByDescending(delivery => delivery.DocumentDate).Select(RowOf), valueOf), DocumentJson.Default.PageResultInvoiceListItem),
        ["sales", "deliveries", var id] when Guid.TryParse(id, out var wanted) && Deliveries.TryGetValue(wanted, out var delivery) => Text(delivery, DocumentJson.Default.DeliveryDto),
        ["sales", "orders", var id, "open-quantities"] when valueOf("target") is null or DocumentKinds.Delivery && Documents().FirstOrDefault(document => document.Id.ToString("D") == id) is { } order => Text(ToDeliver(order), DocumentJson.Default.ListDocumentOpenQuantity),
        _ => null,
    };

    /// <summary>The row of a delivery note in the list of the server.</summary>
    public static InvoiceListItem RowOf(DeliveryDto delivery) => new()
    {
        Id = delivery.Id, TypeId = DocumentKinds.Delivery, Phase = delivery.Phase, State = delivery.State, Number = delivery.Number, DocumentDate = delivery.DocumentDate, ContactId = delivery.ContactId, ContactName = delivery.ContactName,
        Subject = delivery.Subject, Currency = "EUR", Revision = delivery.Revision, Updated = delivery.Updated,
    };

    /// <summary>A new delivery note of an order, of these quantities by the line of the order.</summary>
    public DeliveryDto Deliver(Guid id, DocumentDto order, IReadOnlyDictionary<Guid, decimal> quantities) => new()
    {
        Id = id, State = DeliveryStates.Draft, StateLabel = T("Entwurf", "Draft"), Phase = DocumentPhase.Draft, DocumentDate = AppClock.Today, OrderId = order.Id, OrderNumber = order.Number, ContactId = order.ContactId,
        ContactNumber = order.Contact?.Number, ContactName = order.Contact?.Name, ShippingAddress = order.ShippingAddress ?? order.BillingAddress, Subject = order.Subject, Reference = order.Reference, Language = order.Language, Revision = 1,
        Lines = [.. order.Lines.Where(line => quantities.ContainsKey(line.Id)).Select((line, at) => new DeliveryLineDto
        {
            Id = Guid.NewGuid(), Position = at + 1, OrderLineId = line.Id, ItemId = line.ItemId, ItemNumber = line.ItemNumber, Name = line.Name, Description = line.Description, Quantity = quantities[line.Id], Unit = line.Unit,
        })],
        Actions = DeliveryActionsOf(DeliveryStates.Draft), Created = AppClock.UtcNow.UtcDateTime, Updated = AppClock.UtcNow.UtcDateTime,
    };

    public static IReadOnlyList<DocumentActionDto> DeliveryActionsOf(string state) => state switch
    {
        DeliveryStates.Draft => [new(DeliveryActions.Issue, T("Lieferschein ausstellen", "Issue delivery note"), DocumentEffect.Issue, false)],
        DeliveryStates.Issued => [new(DeliveryActions.Cancel, T("Lieferschein stornieren", "Cancel delivery note"), DocumentEffect.Cancel, true)],
        _ => [],
    };

    // ---------------------------------------------------------------------------------------------------------------- the sample

    /// <summary>The orders to the suppliers.</summary>
    public static IReadOnlyList<SampleDocument> PurchaseOrders()
    {
        var day = new DateOnly(2026, 12, 14);
        var (piece, roll) = (T("Stück", "piece"), T("Rolle", "roll"));
        static DocumentLineInput Line(string name, decimal quantity, string unit, decimal price, int item, string number, string sku) => new()
        {
            Name = name, Quantity = quantity, Unit = unit, UnitPrice = price, ItemId = SampleCompany.IdOf(item), ItemNumber = number, RateClass = TaxRateClasses.Standard, Fields = Field(PurchasingDocuments.SupplierSku, sku),
        };
        SampleDocument Order(int id, string? number, string state, int daysAgo, int supplier, string name, string subject, DateOnly? expected, params DocumentLineInput[] lines) => new(SampleCompany.DocumentOf(DocumentKinds.PurchaseOrder,
            SampleCompany.IdOf(id), SampleCompany.For(supplier, name) with
            {
                DocumentDate = day.AddDays(-daysAgo), Subject = subject, TaxCase = TaxCaseKeys.Input, Lines = lines, PaymentTermDays = 0,
                Fields = expected is { } known ? Field(PurchasingDocuments.ExpectedDate, known.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : null,
            }, number, state));

        var (south, nordwind) = (T("Audiovertrieb Süd", "Audio Sales South"), T("Nordwind Akustik GmbH", "Nordwind Acoustics Ltd"));
        var (cable, preamplifier, belt) = (T("Lautsprecherkabel 2×2,5 mm² (50 m)", "Speaker cable 2×2.5 mm² (50 m)"), T("Phono-Vorverstärker PV-20", "Phono preamplifier PV-20"), T("Plattenspieler-Riemen Typ B", "Turntable belt type B"));
        return
        [
            Order(2074, null, PurchaseOrderStates.Draft, 0, 14, nordwind, T("Plattenspieler Nordic One", "Turntable Nordic One"), null, Line(T("Plattenspieler Nordic One", "Turntable Nordic One"), 2, piece, 588, 52, "A-00052", "NO-1")),
            Order(2073, "B-2026-0073", PurchaseOrderStates.Ordered, 4, 18, south, T("Kabel und Vorverstärker", "Cables and preamplifiers"), day,
                Line(cable, 12, roll, 48.20m, 214, "A-00214", "AVS-2250"), Line(preamplifier, 6, piece, 79, 87, "A-00087", "AVS-PV20")),
            Order(2072, "B-2026-0072", PurchaseOrderStates.PartiallyReceived, 9, 14, nordwind, T("Riemen", "Belts"), day.AddDays(-2), Line(belt, 20, piece, 3.90m, 301, "A-00301", "NW-RB")),
            Order(2071, "B-2026-0071", PurchaseOrderStates.Received, 16, 18, south, T("Plattenspieler PS-200", "Turntable PS-200"), day.AddDays(-7), Line(T("Plattenspieler PS-200", "Turntable PS-200"), 5, piece, 472.50m, SampleCompany.Turntable, "A-00044", "AVS-PS200")),
            Order(2068, "B-2026-0068", PurchaseOrderStates.Cancelled, 41, 14, nordwind, T("Absorber", "Absorbers"), null, Line(belt, 4, piece, 3.90m, 301, "A-00301", "NW-RB")),
        ];
    }

    private static Dictionary<string, JsonElement> Field(string key, string value) => new() { [key] = JsonElement.Parse($"\"{JsonEncodedText.Encode(value)}\"") };

    private void Fill()
    {
        LocationDto Location(Guid id, string code, string name, bool isDefault = false) => new() { Id = id, Code = code, Name = name, IsDefault = isDefault, IsActive = true, HasMovements = true, Revision = 1 };
        Locations.AddRange([Location(MainStore, "HL", T("Hauptlager", "Main store"), isDefault: true), Location(Workshop, "WS", T("Werkstatt", "Workshop")), Location(Outside, "AL", T("Außenlager", "Outside store"))]);
        var (turntable, nordic, preamplifier) = (SampleCompany.IdOf(SampleCompany.Turntable), SampleCompany.IdOf(52), SampleCompany.IdOf(SampleCompany.Preamplifier));
        Places.AddRange(
        [
            new(turntable, MainStore, 3, 1), new(turntable, Outside, 4), new(nordic, MainStore, 1, 2), new(preamplifier, MainStore, 2), new(Cable, MainStore, 8, 10), new(Belt, Workshop, 10), new(Belt, MainStore, 4),
        ]);
        foreach (var (item, level, target) in new[] { (turntable, 3m, 8m), (nordic, 2, 4), (preamplifier, 5, 8), (Cable, 10, 20), (Belt, 20, 40) })
        {
            ReorderLevels[item] = new Reorder(level, target, 1);
        }

        void Reserve(int number, Guid item, int order, string label, decimal quantity) => Reservations.Add(new ReservationDto
        {
            Id = SampleCompany.IdOf(number), OrderId = SampleCompany.IdOf(order), OrderNumber = label, ItemId = item, ItemNumber = NumberOf(item), ItemName = NameOf(item), Unit = UnitOf(item), LocationId = MainStore,
            LocationName = LocationOf(MainStore).Name, Quantity = quantity, Reserved = Moment(4),
        });
        Reserve(7401, Cable, SampleCompany.ConfirmedOrder, "AU-2026-0294", 10);
        Reserve(7402, nordic, 293, "AU-2026-0293", 2);
        Reserve(7403, turntable, 293, "AU-2026-0293", 1);

        var number = 7600;
        void Move(int daysAgo, Guid item, Guid location, StockMovementKind kind, decimal quantity, decimal balance, string? type, Guid? id, string? label, string? note = null) => Movements.Add(new MovementDto
        {
            Id = SampleCompany.IdOf(++number), ItemId = item, ItemNumber = NumberOf(item), ItemName = NameOf(item), Unit = UnitOf(item), LocationId = location, LocationCode = LocationOf(location).Code, LocationName = LocationOf(location).Name,
            Kind = kind, Quantity = quantity, Balance = balance, UnitCost = kind == StockMovementKind.Receipt ? Items().First(known => known.Id == item).PurchasePrice : null, MovementDate = _today.AddDays(-daysAgo), Booked = Moment(daysAgo),
            ReferenceType = type, ReferenceId = id, ReferenceLabel = label, Note = note,
        });
        Move(40, turntable, MainStore, StockMovementKind.Receipt, 4, 4, null, null, null, T("Anfangsbestand", "Opening stock"));
        Move(40, Cable, MainStore, StockMovementKind.Receipt, 10, 10, null, null, null, T("Anfangsbestand", "Opening stock"));
        Move(12, turntable, Outside, StockMovementKind.Receipt, 5, 5, PurchasingDocuments.Receipt, SampleCompany.IdOf(7702), "WE-2026-0058");
        Move(11, turntable, Outside, StockMovementKind.Transfer, -1, 4, StockService.LocationType, MainStore, LocationOf(MainStore).Name, T("Für die Ausstellung", "For the showroom"));
        Move(11, turntable, MainStore, StockMovementKind.Transfer, 1, 5, StockService.LocationType, Outside, LocationOf(Outside).Name, T("Für die Ausstellung", "For the showroom"));
        Move(5, Belt, Workshop, StockMovementKind.Receipt, 8, 11, PurchasingDocuments.Receipt, SampleCompany.IdOf(7701), "WE-2026-0061");
        Move(3, turntable, MainStore, StockMovementKind.Issue, -2, 3, null, null, null, T("Leihgeräte", "Loan devices"));
        Move(2, Belt, Workshop, StockMovementKind.Adjustment, -1, 10, StocktakeService.Type, PostedStocktake, T("Inventur Werkstatt", "Stocktake workshop"));
        Move(1, Cable, MainStore, StockMovementKind.Issue, -2, 8, SalesDocuments.Delivery, IssuedDelivery, "LS-2026-0204");

        StocktakeLineDto Count(int line, Guid item, decimal expected, decimal? counted) => new()
        {
            Id = SampleCompany.IdOf(line), ItemId = item, ItemNumber = NumberOf(item), ItemName = NameOf(item), Unit = UnitOf(item), Expected = expected, Counted = counted, Difference = counted - expected,
        };
        Stocktakes[OpenStocktake] = Counted(new StocktakeDto
        {
            Id = OpenStocktake, LocationId = MainStore, LocationName = LocationOf(MainStore).Name, CountDate = _today, Status = StocktakeStatus.Open, Revision = 2,
            Items = [Count(7511, turntable, 3, 3), Count(7512, nordic, 1, null), Count(7513, preamplifier, 2, 1), Count(7514, Cable, 8, null), Count(7515, Belt, 4, null)],
        });
        Stocktakes[PostedStocktake] = Counted(new StocktakeDto
        {
            Id = PostedStocktake, LocationId = Workshop, LocationName = LocationOf(Workshop).Name, CountDate = _today.AddDays(-2), Status = StocktakeStatus.Posted, Posted = Moment(2), Revision = 3, Items = [Count(7521, Belt, 11, 10)],
        });

        void Condition(int line, Guid item, Guid supplier, string supplierNumber, string supplierName, string sku, decimal price, decimal minimum, int days, bool isPreferred) => Conditions.Add(new SupplierConditionDto
        {
            Id = SampleCompany.IdOf(line), SupplierId = supplier, SupplierNumber = supplierNumber, SupplierName = supplierName, ItemId = item, ItemNumber = NumberOf(item), ItemName = NameOf(item), Unit = UnitOf(item), SupplierSku = sku,
            Price = price, Currency = "EUR", MinQuantity = minimum, LeadTimeDays = days, IsPreferred = isPreferred, Revision = 1, Updated = Moment(30),
        });
        var (south, nordwind) = (T("Audiovertrieb Süd", "Audio Sales South"), T("Nordwind Akustik GmbH", "Nordwind Acoustics Ltd"));
        Condition(7301, Cable, Supplier, "K-00018", south, "AVS-2250", 48.20m, 6, 5, isPreferred: true);
        Condition(7302, Cable, SampleCompany.IdOf(14), "K-00014", nordwind, "NW-K25", 50.90m, 1, 2, isPreferred: false);
        Condition(7303, preamplifier, Supplier, "K-00018", south, "AVS-PV20", 79, 2, 5, isPreferred: true);
        Condition(7304, turntable, Supplier, "K-00018", south, "AVS-PS200", 472.50m, 1, 7, isPreferred: true);
        Condition(7305, nordic, SampleCompany.IdOf(14), "K-00014", nordwind, "NO-1", 588, 1, 10, isPreferred: true);
        Condition(7306, Belt, SampleCompany.IdOf(14), "K-00014", nordwind, "NW-RB", 3.90m, 10, 3, isPreferred: true);

        void Received(int id, string label, int daysAgo, DocumentDto order, Guid location, string note, decimal quantity) => Receipts.Add(new ReceiptDto
        {
            Id = SampleCompany.IdOf(id), Number = label, State = ReceiptStates.Booked, StateLabel = T("Eingebucht", "Booked"), Phase = DocumentPhase.Issued, ReceiptDate = _today.AddDays(-daysAgo), OrderId = order.Id, OrderNumber = order.Number,
            SupplierId = order.ContactId, SupplierName = order.Contact?.Name, DeliveryNote = note, LocationId = location, LocationName = LocationOf(location).Name, BookedAt = Moment(daysAgo), Revision = 1,
            Actions = [new DocumentActionDto(ReceiptActions.Reverse, T("Wareneingang stornieren", "Reverse goods receipt"), DocumentEffect.Cancel, true)],
            Lines = [new ReceiptLineDto { Id = SampleCompany.IdOf(id + 50), Position = 1, OrderLineId = order.Lines[0].Id, ItemId = order.Lines[0].ItemId, ItemNumber = order.Lines[0].ItemNumber, Name = order.Lines[0].Name, Quantity = quantity, Unit = order.Lines[0].Unit }],
        });
        var orders = PurchaseOrders().Select(known => known.Document).ToDictionary(document => document.Id);
        Received(7702, "WE-2026-0058", 12, orders[SampleCompany.IdOf(2071)], Outside, "LS 88412", 5);
        Received(7701, "WE-2026-0061", 5, orders[PartlyReceivedOrder], Workshop, "NW-5510", 8);

        var sold = SampleCompany.Documents().Select(known => known.Document).ToDictionary(document => document.Id);
        DeliveryDto Delivery(Guid id, int order, decimal quantity, int daysAgo) => Deliver(id, sold[SampleCompany.IdOf(order)], new Dictionary<Guid, decimal> { [sold[SampleCompany.IdOf(order)].Lines[0].Id] = quantity }) is var made
            ? made with { DocumentDate = _today.AddDays(-daysAgo), Created = Moment(daysAgo), Updated = Moment(daysAgo), Lines = [.. made.Lines.Select(line => line with { Id = SampleCompany.IdOf(3900 + daysAgo) })] } : made;
        Deliveries[DraftDelivery] = Delivery(DraftDelivery, 293, 150, 0) with { ShippingMethod = "DHL", Packages = 2, Weight = 14.5m, DeliveryDate = _today.AddDays(2) };
        Deliveries[IssuedDelivery] = Delivery(IssuedDelivery, 293, 250, 1) with
        {
            Number = "LS-2026-0204", State = DeliveryStates.Issued, StateLabel = T("Ausgestellt", "Issued"), Phase = DocumentPhase.Issued, IssuedAt = Moment(1), Actions = DeliveryActionsOf(DeliveryStates.Issued), Revision = 2,
            ShippingMethod = "DHL", TrackingNumber = "00340434161094021501",
        };
    }

    /// <summary>A stocktake with its numbers added up.</summary>
    public static StocktakeDto Counted(StocktakeDto stocktake) => stocktake with
    {
        Lines = stocktake.Items.Count, Counted = stocktake.Items.Count(line => line.Counted is not null), Differences = stocktake.Items.Count(line => line.Difference is not null and not 0),
    };

    private IEnumerable<StockRowDto> Rows(string? show)
    {
        foreach (var item in Items().Where(item => item is { Kind: ItemKind.Goods, TracksStock: true }).OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            var level = LevelOf(item.Id);
            var (ordered, order) = HasPurchasing ? OnOrder(item.Id) : (0, null);
            if (show switch { "low" => !level.IsLow, "ordered" => ordered == 0, _ => false })
            {
                continue;
            }

            var isFirst = true;
            foreach (var place in level.Locations.DefaultIfEmpty(null).Where(place => show != "reserved" || place is { Reserved: not 0 }))
            {
                yield return new StockRowDto
                {
                    ItemId = item.Id, ItemNumber = item.Number, ItemName = item.Name, Category = item.Category, Unit = item.UnitLabel, LocationId = place?.LocationId, LocationCode = place?.Code, LocationName = place?.Name, OnHand = place?.OnHand ?? 0,
                    Reserved = place?.Reserved ?? 0, Available = place?.Available ?? 0, TotalOnHand = level.OnHand, ReorderLevel = level.ReorderLevel, IsLow = level.IsLow, Ordered = isFirst && ordered != 0 ? ordered : null,
                    OrderNumber = isFirst ? order?.Number : null, OrderId = isFirst ? order?.Id : null,
                };
                isFirst = false;
            }
        }
    }

    private PageResult<T> Page<T>(IEnumerable<T> rows, Func<string, string?> valueOf)
    {
        var all = rows.ToList();
        var (page, size) = (int.Parse(valueOf("page") ?? "1", CultureInfo.InvariantCulture), Math.Min(LargestPage, int.Parse(valueOf("pageSize") ?? "25", CultureInfo.InvariantCulture)));
        return new PageResult<T>([.. all.Skip((page - 1) * size).Take(size)], all.Count, all.Count, page, size);
    }

    private ItemDto? ItemOf(Guid item) => Items().FirstOrDefault(known => known.Id == item);

    private string NumberOf(Guid item) => ItemOf(item)?.Number ?? "";

    private string NameOf(Guid item) => ItemOf(item)?.Name ?? "";

    private string UnitOf(Guid item) => ItemOf(item)?.UnitLabel ?? "";

    private DateTime Moment(int daysAgo) => _today.AddDays(-daysAgo).ToDateTime(new TimeOnly(8, 30), DateTimeKind.Utc);

    private static string Text<T>(T value, JsonTypeInfo<T> json) => JsonSerializer.Serialize(value, json);
}
