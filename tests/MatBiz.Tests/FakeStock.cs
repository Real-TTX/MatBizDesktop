using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Web;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Contracts.Stock;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain.Documents;

namespace MatBiz.Tests;

/// <summary>
/// The stock, the receipts and the delivery notes of one company of <see cref="FakeMatBiz"/>, by the rules of the server as far as the program meets them: nothing goes below zero by hand, a stocktake
/// is posted once, a receipt never takes more than is open. The orders to suppliers are documents (<see cref="FakeDocuments"/>). In the stream the levels come per item and location, each with the
/// stock of the whole item; what a delivery note holds the stream does not say.
/// </summary>
internal sealed class FakeStock(FakeNotes stream, FakeModules modules)
{
    private const string Setting = "stock.setting";
    private const string Movement = "stock.movement";

    /// <summary>What a line of the stream is about: the record the server sends with it.</summary>
    private readonly Dictionary<Guid, Guid> _items = [];

    public SampleStock Data { get; private set; } = new(isEmpty: true) { Items = () => modules.Items, Documents = () => modules.Documents.All };

    /// <summary>The company allows that more comes in or goes out than was ordered (<c>purchasing.allowOverDelivery</c>, <c>sales.delivery.allowOver</c>).</summary>
    public bool AllowsMoreThanOpen { get; set; }

    /// <summary>The PDF of a delivery note; null for any other path.</summary>
    internal HttpResponseMessage? File(string path) => path.Split('/') is ["sales", "deliveries", var id, "pdf"] && Guid.TryParse(id, out var wanted) && Data.Deliveries.TryGetValue(wanted, out var delivery)
        ? new HttpResponseMessage { Content = new ByteArrayContent(SampleCompany.Pdf(delivery.Number ?? "")) { Headers = { ContentType = new("application/pdf") } } } : null;

    /// <summary>The paths that are answered here and not by the documents.</summary>
    public static bool IsPath(string path) => path.Split('/') is ["stock", _, ..] or ["purchasing", "receipts" or "reorder-proposal" or "conditions", ..] or ["purchasing", "orders", _, "receipts"] or ["sales", "deliveries", ..] or ["sales", "orders", _, "deliveries"];

    public void AddSample()
    {
        Data = new SampleStock { Items = () => modules.Items, Documents = () => modules.Documents.All };
        foreach (var known in SampleStock.PurchaseOrders())
        {
            modules.Documents.Put(known);
        }

        foreach (var location in Data.Locations)
        {
            stream.Log(StockService.LocationType, location.Id, location.Revision, isDeleted: false);
        }

        foreach (var place in Data.Places)
        {
            TellLevel(place.Item, place.Location);
        }

        foreach (var item in Data.ReorderLevels.Keys)
        {
            TellSetting(item);
        }

        foreach (var stocktake in Data.Stocktakes.Values)
        {
            stream.Log(StocktakeService.Type, stocktake.Id, stocktake.Revision, isDeleted: false);
        }

        foreach (var condition in Data.Conditions)
        {
            stream.Log(PurchasingService.ConditionType, condition.Id, condition.Revision, isDeleted: false);
        }

        foreach (var delivery in Data.Deliveries.Values)
        {
            stream.Log("kernel.document", delivery.Id, delivery.Revision, isDeleted: false);
        }
    }

    /// <summary>Somebody renames a location: the stream names the location and none of the stocks there.</summary>
    public void Rename(Guid location, string name)
    {
        var at = Data.Locations.FindIndex(known => known.Id == location);
        Data.Locations[at] = Data.Locations[at] with { Name = name, Revision = Data.Locations[at].Revision + 1 };
        stream.Log(StockService.LocationType, location, Data.Locations[at].Revision, isDeleted: false);
    }

    /// <summary>Somebody else counts an item of a stocktake.</summary>
    public void CountedBySomebody(Guid stocktake, Guid item, decimal counted)
    {
        var known = Data.Stocktakes[stocktake];
        Store(known with { Items = [.. known.Items.Select(line => line.ItemId == item ? line with { Counted = counted, Difference = counted - line.Expected } : line)], Revision = known.Revision + 1 });
    }

    /// <summary>A record for the stream; null: it is none of these.</summary>
    internal JsonNode? Record(string type, Guid id) => type switch
    {
        StockService.LevelType or Setting when _items.TryGetValue(id, out var item) => Node(Data.LevelOf(item), StockJson.Default.StockLevelDto),
        StockService.LocationType when Data.Locations.Find(location => location.Id == id) is { } location => Node(location, StockJson.Default.LocationDto),
        StocktakeService.Type when Data.Stocktakes.TryGetValue(id, out var stocktake) => Node(stocktake, StockJson.Default.StocktakeDto),
        PurchasingService.ConditionType when Data.Conditions.Find(condition => condition.Id == id) is { } condition => Node(condition, PurchasingJson.Default.SupplierConditionDto),
        Movement when Data.Movements.Find(movement => movement.Id == id) is { } movement => Node(movement, StockJson.Default.MovementDto),
        _ => null,
    };

    internal FakeAnswer Answer(string method, string path, string query, JsonObject? body)
    {
        var values = HttpUtility.ParseQueryString(query);
        if (method == "GET")
        {
            return Data.Answer(path, name => values[name]) is { } text ? new FakeAnswer(HttpStatusCode.OK, JsonNode.Parse(text)) : FakeAnswer.NotFound;
        }

        return (method, path.Split('/')) switch
        {
            ("POST", ["stock", "bookings"]) => Book(body!.Deserialize(StockJson.Default.BookingInput)!),
            ("POST", ["stock", "transfers"]) => Transfer(body!.Deserialize(StockJson.Default.TransferInput)!),
            ("POST", ["stock", "counts"]) => Count(body!.Deserialize(StockJson.Default.CountInput)!),
            ("PUT", ["stock", "levels", var id, "reorder"]) => Reorder(Guid.Parse(id), body!.Deserialize(StockJson.Default.ReorderInput)!),
            ("POST", ["stock", "stocktakes"]) => Start(body!.Deserialize(StockJson.Default.StocktakeStartInput)!),
            (_, ["stock", "stocktakes", var id, ..]) => Data.Stocktakes.TryGetValue(Guid.Parse(id), out var stocktake) ? Change(method, path, stocktake, body) : FakeAnswer.NotFound,
            ("POST", ["purchasing", "orders", var id, "receipts"]) => Receive(Guid.Parse(id), body!.Deserialize(PurchasingJson.Default.ReceiptInput)!),
            ("POST", ["purchasing", "receipts", var id, "reverse"]) => Reverse(Guid.Parse(id), body!.Deserialize(PurchasingJson.Default.ReceiptReverseInput)!),
            ("POST", ["purchasing", "reorder-proposal", "orders"]) => OrderProposal(body!.Deserialize(PurchasingJson.Default.ReorderOrdersInput)!),
            ("POST", ["sales", "orders", var id, "deliveries"]) => Deliver(Guid.Parse(id), body!.Deserialize(DocumentJson.Default.OrderToDeliveryInput)!),
            (_, ["sales", "deliveries", var id, ..]) => Data.Deliveries.TryGetValue(Guid.Parse(id), out var delivery) ? Change(method, path, delivery, body) : FakeAnswer.NotFound,
            _ => FakeAnswer.NotFound,
        };
    }

    // ---------------------------------------------------------------------------------------------------------------- the stock

    private FakeAnswer Book(BookingInput input)
    {
        if (Wrong(input.ItemId) is { } problem)
        {
            return problem;
        }

        var (item, quantity) = (input.ItemId!.Value, input.Quantity ?? 0);
        if (input.LocationId is null && Data.Locations.Count == 0)
        {
            var main = new LocationDto { Id = Guid.NewGuid(), Code = "HL", Name = "Hauptlager", IsDefault = true, IsActive = true, HasMovements = true, Revision = 1 };
            Data.Locations.Add(main);
            stream.Log(StockService.LocationType, main.Id, 1, isDeleted: false);
        }

        var location = input.LocationId ?? Data.Locations.First(known => known.IsDefault).Id;
        return Math.Round(quantity, 3) != quantity || quantity == 0 ? FakeAnswer.Refused("quantity", "Quantity")
            : OnHand(item, location) + quantity < 0 ? FakeAnswer.Refused("below_zero", "Quantity")
            : Ok(Move(item, location, quantity > 0 ? StockMovementKind.Receipt : StockMovementKind.Issue, quantity, input.Note), StockJson.Default.MovementDto, isNew: true);
    }

    private FakeAnswer Transfer(TransferInput input)
    {
        if (Wrong(input.ItemId) is { } problem)
        {
            return problem;
        }

        var (item, from, to, quantity) = (input.ItemId!.Value, input.FromLocationId!.Value, input.ToLocationId!.Value, input.Quantity ?? 0);
        if (from == to)
        {
            return FakeAnswer.Refused("same_location", "ToLocationId");
        }

        if (OnHand(item, from) < quantity)
        {
            return FakeAnswer.Refused("below_zero", "Quantity");
        }

        var outgoing = Move(item, from, StockMovementKind.Transfer, -quantity, input.Note, StockService.LocationType, to, Data.LocationOf(to).Name); // each names the other location
        Move(item, to, StockMovementKind.Transfer, quantity, input.Note, StockService.LocationType, from, Data.LocationOf(from).Name);
        return Ok(outgoing, StockJson.Default.MovementDto, isNew: true);
    }

    private FakeAnswer Count(CountInput input)
    {
        if (Wrong(input.ItemId) is { } problem)
        {
            return problem;
        }

        var (item, location) = (input.ItemId!.Value, input.LocationId ?? Data.Locations.First(known => known.IsDefault).Id);
        return input.Counted == OnHand(item, location) ? FakeAnswer.Refused("nothing_to_book", "Counted")
            : Ok(Move(item, location, StockMovementKind.Adjustment, input.Counted!.Value - OnHand(item, location), input.Note), StockJson.Default.MovementDto, isNew: true);
    }

    private FakeAnswer Reorder(Guid item, ReorderInput input)
    {
        var before = Data.LevelOf(item);
        if (input.Revision is { } seen && seen != before.Revision)
        {
            return new FakeAnswer(HttpStatusCode.Conflict, Node(before, StockJson.Default.StockLevelDto), ApiCodes.Conflict);
        }

        if (input.TargetLevel < input.ReorderLevel)
        {
            return FakeAnswer.Refused("target_below", "TargetLevel");
        }

        Data.ReorderLevels[item] = new SampleStock.Reorder(input.ReorderLevel, input.TargetLevel, before.Revision + 1);
        TellSetting(item);
        return Ok(Data.LevelOf(item), StockJson.Default.StockLevelDto);
    }

    private FakeAnswer Start(StocktakeStartInput input)
    {
        var id = input.Id ?? Guid.NewGuid();
        if (Data.Stocktakes.TryGetValue(id, out var there))
        {
            return Ok(there, StockJson.Default.StocktakeDto);
        }

        var location = Data.LocationOf(input.LocationId ?? Data.Locations.First(known => known.IsDefault).Id);
        if (Data.Stocktakes.Values.Any(known => known.LocationId == location.Id && known.Status == StocktakeStatus.Open))
        {
            return FakeAnswer.Refused("stocktake_open", "LocationId");
        }

        return Ok(Store(new StocktakeDto
        {
            Id = id, LocationId = location.Id, LocationName = location.Name, CountDate = AppClock.Today, Status = StocktakeStatus.Open, Revision = 1,
            Items = [.. Data.Places.Where(place => place.Location == location.Id && place.OnHand != 0).Select(place => LineOf(place.Item, place.OnHand))],
        }), StockJson.Default.StocktakeDto, isNew: true);
    }

    private FakeAnswer Change(string method, string path, StocktakeDto stocktake, JsonObject? body)
    {
        if (body?["revision"]?.GetValue<long>() is { } seen && seen != stocktake.Revision)
        {
            return new FakeAnswer(HttpStatusCode.Conflict, Node(stocktake, StockJson.Default.StocktakeDto), ApiCodes.Conflict);
        }

        if (stocktake.Status == StocktakeStatus.Posted)
        {
            return FakeAnswer.Refused("stocktake_posted");
        }

        switch (method)
        {
            case "PUT":
                var lines = stocktake.Items.ToList();
                foreach (var count in body!.Deserialize(StockJson.Default.StocktakeCountsInput)!.Counts)
                {
                    if (lines.TrueForAll(line => line.ItemId != count.ItemId))
                    {
                        lines.Add(LineOf(count.ItemId, OnHand(count.ItemId, stocktake.LocationId)));
                    }

                    var at = lines.FindIndex(line => line.ItemId == count.ItemId);
                    lines[at] = lines[at] with { Counted = count.Counted, Difference = count.Counted - lines[at].Expected };
                }

                return Ok(Store(stocktake with { Items = lines, Revision = stocktake.Revision + 1 }), StockJson.Default.StocktakeDto);
            case "DELETE":
                Data.Stocktakes.Remove(stocktake.Id);
                stream.Log(StocktakeService.Type, stocktake.Id, stocktake.Revision + 1, isDeleted: true);
                return FakeAnswer.Done;
            case "POST" when path.EndsWith("/post", StringComparison.Ordinal):
                if (stocktake.Counted == 0)
                {
                    return FakeAnswer.Refused("nothing_counted");
                }

                foreach (var line in stocktake.Items.Where(line => line.Difference is not (null or 0)))
                {
                    Move(line.ItemId, stocktake.LocationId, StockMovementKind.Adjustment, line.Difference!.Value, null, StocktakeService.Type, stocktake.Id, stocktake.LocationName);
                }

                return Ok(Store(stocktake with { Status = StocktakeStatus.Posted, Posted = Now, Revision = stocktake.Revision + 1 }), StockJson.Default.StocktakeDto);
            default:
                return FakeAnswer.NotFound;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- receipts and the proposal

    private FakeAnswer Receive(Guid order, ReceiptInput input)
    {
        if (input.Id is { } chosen && Data.Receipts.Find(known => known.Id == chosen) is { } there)
        {
            return Ok(there, PurchasingJson.Default.ReceiptDto); // the same create once more
        }

        if (!modules.Documents.IsThere(order))
        {
            return FakeAnswer.NotFound;
        }

        var document = modules.Documents.Find(order);
        var open = Data.OpenOf(document);
        var taken = (input.Lines ?? [.. open.Select(line => new ReceiptLineInput(line.OrderLineId, line.Open))]).Where(line => line.Quantity > 0).ToList();
        if (!PurchasingService.IsExpected(document.State) && !(document.State == PurchaseOrderStates.Received && AllowsMoreThanOpen && input.Lines is not null))
        {
            return FakeAnswer.Refused(document.State == PurchaseOrderStates.Received ? "nothing_open" : "order_not_open");
        }

        if (open.All(line => line.Open == 0) && !AllowsMoreThanOpen)
        {
            return FakeAnswer.Refused("nothing_open");
        }

        if (taken.Any(line => open.Find(known => known.OrderLineId == line.OrderLineId) is not { } known || (known.Open < line.Quantity && !AllowsMoreThanOpen)))
        {
            return FakeAnswer.Refused("quantity_exceeds_open", "Lines");
        }

        var location = Data.LocationOf(input.LocationId ?? Data.Locations.First(known => known.IsDefault).Id);
        var receipt = new ReceiptDto
        {
            Id = input.Id ?? Guid.NewGuid(), Number = $"WE-2026-{Data.Receipts.Count + 60:0000}", State = ReceiptStates.Booked, StateLabel = "Eingebucht", Phase = DocumentPhase.Issued, ReceiptDate = input.ReceiptDate ?? AppClock.Today,
            OrderId = order, OrderNumber = document.Number, SupplierId = document.ContactId, SupplierName = document.Contact?.Name, DeliveryNote = input.DeliveryNote, LocationId = location.Id, LocationName = location.Name, BookedAt = Now,
            Revision = 1, Actions = [new DocumentActionDto(ReceiptActions.Reverse, "Wareneingang stornieren", DocumentEffect.Cancel, true)],
            Lines = [.. taken.Select((line, at) => (Line: line, At: at, Of: document.Lines.First(known => known.Id == line.OrderLineId))).Select(line => new ReceiptLineDto
            {
                Id = Guid.NewGuid(), Position = line.At + 1, OrderLineId = line.Of.Id, ItemId = line.Of.ItemId, ItemNumber = line.Of.ItemNumber, Name = line.Of.Name, Quantity = line.Line.Quantity, Unit = line.Of.Unit,
            })],
        };
        Data.Receipts.Add(receipt);
        foreach (var line in receipt.Lines.Where(line => line.ItemId is not null))
        {
            Move(line.ItemId!.Value, location.Id, StockMovementKind.Receipt, line.Quantity, null, PurchasingDocuments.Receipt, receipt.Id, receipt.Number);
        }

        FollowReceipts(order);
        return Ok(receipt, PurchasingJson.Default.ReceiptDto, isNew: true);
    }

    private FakeAnswer Reverse(Guid id, ReceiptReverseInput input)
    {
        var at = Data.Receipts.FindIndex(known => known.Id == id);
        if (at < 0)
        {
            return FakeAnswer.NotFound;
        }

        var receipt = Data.Receipts[at];
        if (string.IsNullOrWhiteSpace(input.Reason))
        {
            return FakeAnswer.Refused("required", "Reason");
        }

        if (input.Revision is { } seen && seen != receipt.Revision)
        {
            return new FakeAnswer(HttpStatusCode.Conflict, Node(receipt, PurchasingJson.Default.ReceiptDto), ApiCodes.Conflict);
        }

        Data.Receipts[at] = receipt with { State = ReceiptStates.Reversed, StateLabel = "Storniert", Phase = DocumentPhase.Cancelled, StateReason = input.Reason, Actions = [], Revision = receipt.Revision + 1 };
        foreach (var line in receipt.Lines.Where(line => line.ItemId is not null))
        {
            Move(line.ItemId!.Value, receipt.LocationId!.Value, StockMovementKind.Issue, -line.Quantity, input.Reason, PurchasingDocuments.Receipt, receipt.Id, receipt.Number);
        }

        FollowReceipts(receipt.OrderId!.Value);
        return Ok(Data.Receipts[at], PurchasingJson.Default.ReceiptDto);
    }

    private void FollowReceipts(Guid order)
    {
        var open = Data.OpenOf(modules.Documents.Find(order));
        modules.Documents.SetState(order, open.All(line => line.Received >= line.Ordered) ? PurchaseOrderStates.Received : open.Any(line => line.Received > 0) ? PurchaseOrderStates.PartiallyReceived : PurchaseOrderStates.Ordered);
    }

    private FakeAnswer OrderProposal(ReorderOrdersInput input)
    {
        var proposal = Data.Proposal();
        var wanted = proposal.Lines.Where(line => input.Items is not { Count: > 0 } items || items.Contains(line.ItemId)).ToList();
        var made = new List<ReorderOrderDto>();
        foreach (var lines in wanted.Where(line => line.SupplierId is not null).GroupBy(line => line.SupplierId!.Value))
        {
            var supplier = modules.Contacts.First(contact => contact.Id == lines.Key);
            var order = modules.Documents.Add(DocumentKinds.PurchaseOrder, SampleCompany.InputFor(supplier, []) with
            {
                TaxCase = Domain.Tax.TaxCaseKeys.Input,
                Lines = [.. lines.Select(line => new DocumentLineInput { Name = line.ItemName, ItemId = line.ItemId, ItemNumber = line.ItemNumber, Quantity = line.Quantity, Unit = line.Unit, UnitPrice = line.Price ?? 0, RateClass = "standard" })],
            }, PurchaseOrderStates.Draft);
            made.Add(new ReorderOrderDto(order.Id, lines.Key, supplier.Name, lines.Count()));
        }

        return Ok(new ReorderResultDto { Orders = made, WithoutSupplier = [.. wanted.Where(line => line.SupplierId is null).Select(line => line.ItemId)] }, PurchasingJson.Default.ReorderResultDto);
    }

    // ---------------------------------------------------------------------------------------------------------------- delivery notes

    private FakeAnswer Deliver(Guid order, OrderToDeliveryInput input)
    {
        if (input.Id is { } chosen && Data.Deliveries.TryGetValue(chosen, out var there))
        {
            return Ok(there, DocumentJson.Default.DeliveryDto);
        }

        if (!modules.Documents.IsThere(order))
        {
            return FakeAnswer.NotFound;
        }

        var document = modules.Documents.Find(order);
        var open = Data.ToDeliver(document);
        if (document.State is not (OrderStates.Confirmed or OrderStates.PartlyDelivered or OrderStates.Delivered))
        {
            return FakeAnswer.Refused(document.State == OrderStates.Completed ? "order_completed" : "source_not_issued");
        }

        if (open.All(line => line.Open == 0) && !AllowsMoreThanOpen)
        {
            return FakeAnswer.Refused("nothing_open");
        }

        var wanted = input.Lines is { Count: > 0 } lines ? lines.ToDictionary(line => line.LineId, line => line.Quantity) : open.Where(line => line.Open > 0).ToDictionary(line => line.LineId, line => line.Open);
        return wanted.Any(line => open.Find(known => known.LineId == line.Key) is not { } known || (known.Open < line.Value && !AllowsMoreThanOpen)) ? FakeAnswer.Refused("quantity_exceeds_open", "Lines")
            : Ok(Store(Data.Deliver(input.Id ?? Guid.NewGuid(), document, wanted)), DocumentJson.Default.DeliveryDto, isNew: true);
    }

    private FakeAnswer Change(string method, string path, DeliveryDto delivery, JsonObject? body)
    {
        if (body?["revision"]?.GetValue<long>() is { } seen && seen != delivery.Revision)
        {
            return new FakeAnswer(HttpStatusCode.Conflict, Node(delivery, DocumentJson.Default.DeliveryDto), ApiCodes.Conflict);
        }

        var isDraft = delivery.Phase == DocumentPhase.Draft;
        switch (method, path.Split('/')[^1])
        {
            case ("PUT", _):
                var input = body!.Deserialize(DocumentJson.Default.DeliveryInput)!;
                return !isDraft ? FakeAnswer.Refused("document_issued") : input.Packages < 0 ? FakeAnswer.Refused("packages_invalid", "Packages") : Ok(Store(delivery with
                {
                    DocumentDate = input.DocumentDate ?? delivery.DocumentDate, DeliveryDate = input.DeliveryDate, ShippingAddress = input.ShippingAddress ?? delivery.ShippingAddress, ShippingMethod = input.ShippingMethod,
                    TrackingNumber = input.TrackingNumber, Packages = input.Packages, Weight = input.Weight, Reference = input.Reference, Subject = input.Subject, IntroText = input.IntroText, ClosingText = input.ClosingText,
                    Revision = delivery.Revision + 1,
                }), DocumentJson.Default.DeliveryDto);
            case ("DELETE", _):
                if (!isDraft)
                {
                    return FakeAnswer.Refused("document_issued");
                }

                Data.Deliveries.Remove(delivery.Id);
                stream.Log("kernel.document", delivery.Id, delivery.Revision + 1, isDeleted: true);
                return FakeAnswer.Done;
            case ("POST", DeliveryActions.Issue) when isDraft:
                var issued = Store(InState(delivery, DeliveryStates.Issued, "Ausgestellt", DocumentPhase.Issued) with { Number = $"LS-2026-{Data.Deliveries.Count + 203:0000}", IssuedAt = Now });
                Follow(issued, StockMovementKind.Issue, -1);
                return Ok(issued, DocumentJson.Default.DeliveryDto);
            case ("POST", DeliveryActions.Cancel) when delivery.Phase == DocumentPhase.Issued:
                var cancelled = Store(InState(delivery, DeliveryStates.Cancelled, "Storniert", DocumentPhase.Cancelled) with { StateReason = body!["reason"]?.GetValue<string>() });
                Follow(cancelled, StockMovementKind.Receipt, 1);
                return Ok(cancelled, DocumentJson.Default.DeliveryDto);
            default:
                return FakeAnswer.Refused("action_not_allowed", "action");
        }
    }

    /// <summary>The goods leave the stock, or come back; the order knows how much was delivered.</summary>
    private void Follow(DeliveryDto delivery, StockMovementKind kind, int sign)
    {
        foreach (var line in delivery.Lines.Where(line => StockService.IsTracked(modules.Items.FirstOrDefault(item => item.Id == line.ItemId))))
        {
            Move(line.ItemId!.Value, Data.Locations.First(known => known.IsDefault).Id, kind, sign * line.Quantity, null, SalesDocuments.Delivery, delivery.Id, delivery.Number);
        }

        if (delivery.OrderId is { } order && modules.Documents.IsThere(order))
        {
            var open = Data.ToDeliver(modules.Documents.Find(order));
            modules.Documents.SetState(order, open.All(line => line.Taken >= line.Quantity) ? OrderStates.Delivered : open.Any(line => line.Taken > 0) ? OrderStates.PartlyDelivered : OrderStates.Confirmed);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- for all of them

    private static DateTime Now => AppClock.UtcNow.UtcDateTime;

    private static DeliveryDto InState(DeliveryDto delivery, string state, string label, DocumentPhase phase) =>
        delivery with { State = state, StateLabel = label, Phase = phase, Actions = SampleStock.DeliveryActionsOf(state), Revision = delivery.Revision + 1, Updated = Now };

    private FakeAnswer? Wrong(Guid? item) => modules.Items.FirstOrDefault(known => known.Id == item) is not { } known ? FakeAnswer.Refused("required", "ItemId")
        : StockService.IsTracked(known) ? null : FakeAnswer.Refused("not_tracked", "ItemId");

    private decimal OnHand(Guid item, Guid location) => Data.Places.Find(place => place.Item == item && place.Location == location)?.OnHand ?? 0;

    private MovementDto Move(Guid item, Guid location, StockMovementKind kind, decimal quantity, string? note, string? type = null, Guid? reference = null, string? label = null)
    {
        var at = Data.Places.FindIndex(place => place.Item == item && place.Location == location);
        if (at < 0)
        {
            Data.Places.Add(new SampleStock.Place(item, location, 0));
            at = Data.Places.Count - 1;
        }

        Data.Places[at] = Data.Places[at] with { OnHand = Data.Places[at].OnHand + quantity };
        var (known, place) = (modules.Items.First(one => one.Id == item), Data.LocationOf(location));
        var movement = new MovementDto
        {
            Id = Guid.NewGuid(), ItemId = item, ItemNumber = known.Number, ItemName = known.Name, Unit = known.UnitLabel, LocationId = location, LocationCode = place.Code, LocationName = place.Name, Kind = kind, Quantity = quantity,
            Balance = Data.Places[at].OnHand, MovementDate = AppClock.Today, Booked = Now, ReferenceType = type, ReferenceId = reference, ReferenceLabel = label, Note = note,
        };
        Data.Movements.Add(movement);
        stream.Log(Movement, movement.Id, 1, isDeleted: false);
        TellLevel(item, location);
        return movement;
    }

    private StocktakeLineDto LineOf(Guid item, decimal expected) => modules.Items.First(known => known.Id == item) is var known
        ? new StocktakeLineDto { Id = Guid.NewGuid(), ItemId = item, ItemNumber = known.Number, ItemName = known.Name, Unit = known.UnitLabel, Expected = expected } : null!;

    private StocktakeDto Store(StocktakeDto stocktake)
    {
        Data.Stocktakes[stocktake.Id] = stocktake = SampleStock.Counted(stocktake);
        stream.Log(StocktakeService.Type, stocktake.Id, stocktake.Revision, isDeleted: false);
        return stocktake;
    }

    private DeliveryDto Store(DeliveryDto delivery)
    {
        Data.Deliveries[delivery.Id] = delivery;
        stream.Log("kernel.document", delivery.Id, delivery.Revision, isDeleted: false);
        return delivery;
    }

    /// <summary>The server has a row for each item at each location, and its id is in the stream.</summary>
    private void TellLevel(Guid item, Guid location) => Tell(StockService.LevelType, $"{item}/{location}", item);

    private void TellSetting(Guid item) => Tell(Setting, $"{item}", item);

    private void Tell(string type, string what, Guid item)
    {
        var id = new Guid(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(type + what)));
        _items[id] = item;
        stream.Log(type, id, _revision++, isDeleted: false);
    }

    private long _revision = 1;

    private static JsonNode Node<T>(T value, JsonTypeInfo<T> json) => JsonSerializer.SerializeToNode(value, json)!;

    private static FakeAnswer Ok<T>(T value, JsonTypeInfo<T> json, bool isNew = false) => new(isNew ? HttpStatusCode.Created : HttpStatusCode.OK, Node(value, json));
}
