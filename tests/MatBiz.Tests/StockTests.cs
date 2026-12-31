using System.Net;
using MatBiz.Contracts.Items;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Stock;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>The stock: what is where, what is booked and what a stocktake says.</summary>
public sealed class StockTests : SyncWorld
{
    private const string Bookings = "POST stock/bookings";

    public StockTests()
    {
        AppClock.Pin(new DateTimeOffset(new DateTime(2026, 12, 14, 9, 47, 0, DateTimeKind.Local)));
        ItemService.RegisterKinds();
        DocumentService.RegisterKinds();
        DeliveryService.RegisterKinds();
        StockService.RegisterKinds();
        PurchasingService.RegisterKinds();
        Biz.Records().AddSample();
        Biz.Records().Documents.AddSample();
        Biz.Records().AddStock();
    }

    private SampleStock Data => Biz.Records().Stock.Data;

    private static StockRow At(Guid item, Guid location) => StockService.Levels().Single(row => row.ItemId == item && row.LocationId == location);

    private static BookingInput Booking(decimal quantity, Guid? location = null) => new() { ItemId = SampleStock.Belt, LocationId = location ?? SampleStock.Workshop, Quantity = quantity };

    private static async Task<BusinessException> Refused(Func<Task> action) => await Assert.ThrowsAnyAsync<BusinessException>(action);

    [Fact]
    public async Task The_levels_come_with_the_sync_per_item_and_location()
    {
        await Open();
        Assert.Equal(7, StockService.Levels().Count);
        Assert.Equal(["Hauptlager", "Außenlager", "Werkstatt"], StockService.Locations().Select(location => location.Name).OrderBy(name => name == "Hauptlager" ? 0 : 1).ThenBy(name => name, StringComparer.CurrentCultureIgnoreCase));
        var cable = At(SampleStock.Cable, SampleStock.MainStore);
        Assert.Equal((8m, 10m, -2m, 10m, true), (cable.OnHand, cable.Reserved, cable.Available, cable.ReorderLevel, cable.IsLow));

        // the filters
        Assert.All(StockService.Levels(new StockFilter(Location: SampleStock.Workshop)), row => Assert.Equal(SampleStock.Workshop, row.LocationId));
        Assert.DoesNotContain(StockService.Levels(new StockFilter(Show: StockShow.Low)), row => !row.IsLow);
        Assert.Equal(3, StockService.Levels(new StockFilter(Show: StockShow.Reserved)).Count);
        Assert.Equal(["A-00301", "A-00301"], StockService.Levels(new StockFilter("riemen")).Select(row => row.Number));

        // what is on its way comes from the server, with the numbers above the list
        Assert.Equal(AnswerState.Here, await StockService.RefreshSummaryAsync());
        Assert.Equal(StockService.CountLow(), StockService.Summary()!.Summary.BelowReorderLevel);
        Assert.Equal(12, At(SampleStock.Belt, SampleStock.MainStore).Ordered);
        Assert.Contains(StockService.Levels(new StockFilter(Show: StockShow.Ordered)), row => row.ItemId == SampleStock.Cable && row.OrderNumber == "B-2026-0073");
    }

    [Fact]
    public async Task A_booking_goes_to_the_server_and_the_list_shows_its_answer()
    {
        await Open();
        var made = await StockService.BookAsync(Booking(2.5m) with { Note = "Fund" }, new WriteAttempt());
        Assert.Equal((2.5m, 12.5m, StockMovementKind.Receipt), (made.Quantity, made.Balance, made.Kind));
        await Until(() => At(SampleStock.Belt, SampleStock.Workshop).OnHand == 12.5m);

        await StockService.TransferAsync(new TransferInput { ItemId = SampleStock.Belt, FromLocationId = SampleStock.Workshop, ToLocationId = SampleStock.Outside, Quantity = 2.5m }, new WriteAttempt());
        await Until(() => StockService.Levels().Any(row => row.ItemId == SampleStock.Belt && row.LocationId == SampleStock.Outside));
        Assert.Equal((10m, 2.5m), (At(SampleStock.Belt, SampleStock.Workshop).OnHand, At(SampleStock.Belt, SampleStock.Outside).OnHand));

        await StockService.CountAsync(new CountInput { ItemId = SampleStock.Belt, LocationId = SampleStock.Outside, Counted = 2 }, new WriteAttempt());
        await Until(() => At(SampleStock.Belt, SampleStock.Outside).OnHand == 2);

        // the journal is asked for, page by page
        var journal = (await StockService.MovementsAsync(new MovementFilter(Item: SampleStock.Belt, PageSize: 3))).Value!;
        Assert.Equal([-0.5m, 2.5m, -2.5m], journal.Rows.Items.Select(row => row.Quantity));
        Assert.Equal(6, journal.Rows.Matching);
        Assert.Equal([StockMovementKind.Transfer], (await StockService.MovementsAsync(new MovementFilter(Kind: StockMovementKind.Transfer, Location: SampleStock.Outside, Item: SampleStock.Belt))).Value!.Rows.Items.Select(row => row.Kind));
    }

    [Fact]
    public async Task A_double_click_books_once()
    {
        await Open();
        var attempt = new WriteAttempt();
        var hold = Biz.HoldCall(Bookings);
        var first = StockService.BookAsync(Booking(3), attempt);
        await Until(() => Biz.CallsOf(Bookings).Count == 1);
        var second = StockService.BookAsync(Booking(3), attempt);
        await Until(() => Biz.CallsOf(Bookings).Count == 2); // it is out while the first one has no answer yet
        hold.SetResult();
        await first;
        await second;
        Assert.Equal(13, Data.Places.Single(place => place.Item == SampleStock.Belt && place.Location == SampleStock.Workshop).OnHand);
        Assert.Single(Biz.CallsOf(Bookings).Select(call => call.IdempotencyKey).Distinct());
        Assert.NotNull(Biz.CallsOf(Bookings)[0].IdempotencyKey);
    }

    [Fact]
    public async Task A_booking_whose_answer_got_lost_is_not_booked_again()
    {
        await Open();
        Biz.LostAnswers = 1;
        await StockService.BookAsync(Booking(3), new WriteAttempt());
        Assert.Equal(13, Data.Places.Single(place => place.Item == SampleStock.Belt && place.Location == SampleStock.Workshop).OnHand);
        Assert.Single(Biz.CallsOf(Bookings).Select(call => call.IdempotencyKey).Distinct());
    }

    [Fact]
    public async Task After_a_new_sign_in_an_unanswered_booking_is_looked_for_before_it_is_booked_again()
    {
        var connection = await Open();
        var attempt = new WriteAttempt();
        decimal OnHand() => Data.Places.Single(place => place.Item == SampleStock.Belt && place.Location == SampleStock.Workshop).OnHand;
        Biz.LostAnswers = 2; // also the one of the second try the client makes by itself
        await Refused(() => StockService.BookAsync(Booking(3), attempt));
        Assert.Equal(13, OnHand());

        // "Neu verbinden": the server knows the key of a call only together with the device key, so it would book once more
        await SignIn(connection.Id);
        Assert.True(await SyncService.SyncNowAsync());
        var calls = Biz.CallsOf(Bookings).Count;
        Assert.Contains("ohne Antwort", (await Refused(() => StockService.BookAsync(Booking(3), attempt))).Message, StringComparison.Ordinal);
        Assert.Equal((calls, 13m), (Biz.CallsOf(Bookings).Count, OnHand()));

        // the person has read it, and wants it all the same
        await StockService.BookAsync(Booking(3), attempt);
        Assert.Equal(16, OnHand());
    }

    [Fact]
    public async Task An_item_nobody_counts_any_more_is_not_low()
    {
        await Open();
        var before = StockService.CountLow();
        Assert.True(StockService.LevelOf(SampleStock.Cable)!.IsLow);
        Biz.Records().Store(Biz.Records().Items.First(item => item.Id == SampleStock.Cable) with { TracksStock = false });
        Assert.True(await SyncService.SyncNowAsync());
        Assert.False(ItemService.Find(SampleStock.Cable)!.TracksStock);
        Assert.True(StockService.LevelOf(SampleStock.Cable)!.IsLow); // the server sends the item only
        Assert.Equal(before - 1, StockService.CountLow());
        Assert.DoesNotContain(StockService.Levels(), row => row.ItemId == SampleStock.Cable);
    }

    [Fact]
    public async Task A_location_that_was_renamed_has_its_new_name_everywhere()
    {
        await Open();
        Biz.Records().ChangeStock(stock => stock.Rename(SampleStock.Workshop, "Lager 2"));
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal("Lager 2", At(SampleStock.Belt, SampleStock.Workshop).LocationName);
        var stocktake = StocktakeService.Find(SampleStock.PostedStocktake)!;
        Assert.Equal("Lager 2", StockService.NameOfLocation(stocktake.LocationId, stocktake.LocationName));
        Assert.Equal("Früher", StockService.NameOfLocation(Guid.NewGuid(), "Früher")); // one this computer does not have
    }

    [Fact]
    public async Task What_is_on_order_is_read_to_the_last_page()
    {
        await Open();
        Data.LargestPage = 1;
        Assert.Equal(AnswerState.Here, await StockService.RefreshSummaryAsync());
        var ordered = StockService.Levels(new StockFilter(Show: StockShow.Ordered)).Select(row => row.ItemId).ToHashSet();
        Assert.True(ordered.SetEquals([SampleStock.Belt, SampleStock.Cable, SampleCompany.IdOf(SampleCompany.Preamplifier)]));
        Assert.True(Biz.CallsOf("GET stock/levels").Count >= 3);
    }

    [Fact]
    public async Task A_refusal_below_zero_shows_at_the_quantity()
    {
        await Open();
        var refusal = await Refused(() => StockService.BookAsync(Booking(-11), new WriteAttempt()));
        Assert.Equal("quantity", refusal.Field, ignoreCase: true);
        Assert.NotEmpty(refusal.Message);
        Assert.Equal("quantity", (await Refused(() => StockService.TransferAsync(new TransferInput { ItemId = SampleStock.Belt, FromLocationId = SampleStock.Workshop, ToLocationId = SampleStock.Outside, Quantity = 11 }, new WriteAttempt()))).Field,
            ignoreCase: true);
        Assert.Equal(10, At(SampleStock.Belt, SampleStock.Workshop).OnHand);

        // what can be known here is said here
        var before = Biz.Calls.Count;
        Assert.Equal("quantity", (await Refused(() => StockService.BookAsync(Booking(0), new WriteAttempt()))).Field);
        Assert.Equal("itemId", (await Refused(() => StockService.BookAsync(new BookingInput { Quantity = 1, LocationId = SampleStock.Workshop }, new WriteAttempt()))).Field);
        Assert.Equal("toLocationId", (await Refused(() => StockService.TransferAsync(new TransferInput { ItemId = SampleStock.Belt, FromLocationId = SampleStock.Workshop, ToLocationId = SampleStock.Workshop, Quantity = 1 }, new WriteAttempt()))).Field);
        Assert.Equal("counted", (await Refused(() => StockService.CountAsync(new CountInput { ItemId = SampleStock.Belt, LocationId = SampleStock.Workshop, Counted = -1 }, new WriteAttempt()))).Field);
        Assert.Equal("targetLevel", (await Refused(() => StockService.SetReorderLevelAsync(SampleStock.Belt, new ReorderInput { ReorderLevel = 5, TargetLevel = 4 }, new WriteAttempt()))).Field);
        Assert.Equal(before, Biz.Calls.Count);
    }

    [Fact]
    public async Task Offline_levels_read_and_no_booking_transfer_count_or_receipt_is_sent()
    {
        await Open();
        await StockService.RefreshSummaryAsync();
        var seenAt = StockService.Summary()!.At;
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        Assert.Equal(7, StockService.Levels().Count);
        Assert.Equal(AnswerState.NotReached, await StockService.RefreshSummaryAsync());
        Assert.Equal(seenAt, StockService.Summary()!.At); // the numbers are the ones of then
        Assert.Equal(AnswerState.NotReached, (await StockService.MovementsAsync(new MovementFilter())).State);
        Assert.Equal(AnswerState.NotReached, (await PurchasingService.ProposalAsync()).State);

        var stocktake = StocktakeService.Find(SampleStock.OpenStocktake)!;
        var line = Biz.Records().Documents.Find(SampleStock.PartlyReceivedOrder).Lines[0].Id;
        Func<Task>[] changes =
        [
            () => StockService.BookAsync(Booking(1), new WriteAttempt()),
            () => StockService.TransferAsync(new TransferInput { ItemId = SampleStock.Belt, FromLocationId = SampleStock.Workshop, ToLocationId = SampleStock.Outside, Quantity = 1 }, new WriteAttempt()),
            () => StockService.CountAsync(new CountInput { ItemId = SampleStock.Belt, LocationId = SampleStock.Workshop, Counted = 9 }, new WriteAttempt()),
            () => StockService.SetReorderLevelAsync(SampleStock.Belt, new ReorderInput { ReorderLevel = 5 }, new WriteAttempt()),
            () => StocktakeService.StartAsync(SampleStock.Outside, new WriteAttempt()),
            () => StocktakeService.SaveCountsAsync(stocktake.Id, [new StocktakeCountInput(SampleStock.Belt, 4)], stocktake.Revision, new WriteAttempt()),
            () => StocktakeService.PostAsync(stocktake.Id, stocktake.Revision, new WriteAttempt()),
            () => PurchasingService.ReceiveAsync(SampleStock.PartlyReceivedOrder, new ReceiptInput { Lines = [new ReceiptLineInput(line, 1)] }, new WriteAttempt()),
            () => PurchasingService.ReverseAsync(Data.Receipts[0].Id, "Falsch", 1, new WriteAttempt()),
            () => PurchasingService.CreateOrdersAsync([SampleStock.Cable], new WriteAttempt()),
            () => DeliveryService.CreateAsync(SampleCompany.IdOf(SampleCompany.ConfirmedOrder), null, new WriteAttempt()),
        ];
        foreach (var change in changes)
        {
            Assert.Equal(ApiErrors.Offline, (await Refused(change)).Message);
        }

        Assert.DoesNotContain(Biz.Calls, call => call.Name.StartsWith("P", StringComparison.Ordinal) && (call.Name.Contains("stock/", StringComparison.Ordinal) || call.Name.Contains("purchasing/", StringComparison.Ordinal)));
        Biz.GoOnline();
        Assert.True(await SyncService.SyncNowAsync());
        Assert.Equal(10, At(SampleStock.Belt, SampleStock.Workshop).OnHand); // nothing waited
    }

    [Fact]
    public async Task A_posted_stocktake_is_read_only()
    {
        await Open();
        var stocktake = StocktakeService.Find(SampleStock.OpenStocktake)!;
        Assert.Equal((5, 2), (stocktake.Items.Count, stocktake.Counted));
        var next = StocktakeService.NextOf(stocktake)!;
        Assert.Equal(SampleCompany.IdOf(52), next.ItemId);
        Assert.Equal(SampleStock.Cable, StocktakeService.NextOf(stocktake, next.ItemId)!.ItemId);

        // two people count: neither needs what the other one saw
        stocktake = await StocktakeService.SaveCountsAsync(stocktake.Id, [new StocktakeCountInput(next.ItemId, 1)], null, new WriteAttempt());
        stocktake = await StocktakeService.SaveCountsAsync(stocktake.Id, [new StocktakeCountInput(SampleStock.Cable, 7)], null, new WriteAttempt());
        Assert.Equal((4, 2), (stocktake.Counted, stocktake.Differences));
        var posted = await StocktakeService.PostAsync(stocktake.Id, stocktake.Revision, new WriteAttempt());
        Assert.Equal(StocktakeStatus.Posted, posted.Status);
        await Until(() => At(SampleStock.Cable, SampleStock.MainStore).OnHand == 7);
        Assert.Equal(4, At(SampleStock.Belt, SampleStock.MainStore).OnHand); // not counted: as it was

        var before = Biz.Calls.Count(call => !call.Name.StartsWith("GET", StringComparison.Ordinal));
        await Refused(() => StocktakeService.SaveCountsAsync(stocktake.Id, [new StocktakeCountInput(SampleStock.Belt, 3)], null, new WriteAttempt()));
        await Refused(() => StocktakeService.PostAsync(stocktake.Id, posted.Revision, new WriteAttempt()));
        await Refused(() => StocktakeService.DiscardAsync(stocktake.Id, posted.Revision, new WriteAttempt()));
        Assert.Equal(before, Biz.Calls.Count(call => !call.Name.StartsWith("GET", StringComparison.Ordinal)));

        // a new one of the same place, thrown away again
        var second = await StocktakeService.StartAsync(SampleStock.MainStore, new WriteAttempt());
        Assert.Equal(5, second.Items.Count);
        Assert.Equal("LocationId", (await Refused(() => StocktakeService.StartAsync(SampleStock.MainStore, new WriteAttempt()))).Field, ignoreCase: true);
        await StocktakeService.DiscardAsync(second.Id, second.Revision, new WriteAttempt());
        Assert.Null(StocktakeService.Find(second.Id));
    }

    /// <summary>What stands on the list lies on the shelf, whatever became of it since. What does not stand on it has to be an item one still deals in.</summary>
    [Fact]
    public async Task An_inactive_item_is_counted_only_where_it_stands_on_the_list()
    {
        await Open();
        var stocktake = StocktakeService.Find(SampleStock.OpenStocktake)!;
        var belt = Biz.Records().Items.Single(item => item.Id == SampleStock.Belt) with { Status = ItemStatus.Inactive };
        var other = Biz.Records().Store(belt with { Id = Guid.NewGuid(), Number = "A-00999", Name = "Riemen Typ C" });
        Biz.Records().Store(belt);
        Assert.True(await SyncService.SyncNowAsync());
        var before = stocktake.Items.Single(line => line.ItemId == SampleStock.Belt).Counted ?? 0;
        Assert.Equal(before + 1, await StocktakeService.CountOneAsync(stocktake.Id, SampleStock.Belt, new WriteAttempt()));
        Assert.Equal($"„{other.Name}“ ist nicht aktiv.", (await Refused(() => StocktakeService.CountOneAsync(stocktake.Id, other.Id, new WriteAttempt()))).Message);
        Assert.Equal(5, StocktakeService.Find(stocktake.Id)!.Items.Count);
    }

    [Fact]
    public async Task A_stocktake_somebody_counted_on_meanwhile_is_not_closed_unseen()
    {
        await Open();
        var seen = StocktakeService.Find(SampleStock.OpenStocktake)!;
        await StocktakeService.SaveCountsAsync(seen.Id, [new StocktakeCountInput(SampleStock.Belt, 4)], null, new WriteAttempt());
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => StocktakeService.PostAsync(seen.Id, seen.Revision, new WriteAttempt()));
        Assert.Equal(3, Assert.IsType<StocktakeDto>(conflict.Current).Counted);
        Assert.Equal(StocktakeStatus.Open, Data.Stocktakes[seen.Id].Status);
    }

    [Fact]
    public async Task Without_the_right_to_book_the_services_refuse()
    {
        Biz.Rights = [ItemService.ReadRight, StockService.ReadRight, PurchasingService.ReadRight, "sales.orders.read"];
        await Open();
        Assert.Equal(7, StockService.Levels().Count);
        var before = Biz.Calls.Count;
        var stocktake = StocktakeService.Find(SampleStock.OpenStocktake)!;
        await Refused(() => StockService.BookAsync(Booking(1), new WriteAttempt()));
        await Refused(() => StockService.TransferAsync(new TransferInput { ItemId = SampleStock.Belt, FromLocationId = SampleStock.Workshop, ToLocationId = SampleStock.Outside, Quantity = 1 }, new WriteAttempt()));
        await Refused(() => StockService.CountAsync(new CountInput { ItemId = SampleStock.Belt, LocationId = SampleStock.Workshop, Counted = 9 }, new WriteAttempt()));
        await Refused(() => StockService.SetReorderLevelAsync(SampleStock.Belt, new ReorderInput { ReorderLevel = 5 }, new WriteAttempt()));
        await Refused(() => StocktakeService.StartAsync(SampleStock.Outside, new WriteAttempt()));
        await Refused(() => StocktakeService.PostAsync(stocktake.Id, stocktake.Revision, new WriteAttempt()));
        await Refused(() => PurchasingService.ReceiveAsync(SampleStock.PartlyReceivedOrder, new ReceiptInput { Lines = [new ReceiptLineInput(Guid.NewGuid(), 1)] }, new WriteAttempt()));
        await Refused(() => PurchasingService.CreateOrdersAsync([SampleStock.Cable], new WriteAttempt()));
        await Refused(() => DeliveryService.CreateAsync(SampleCompany.IdOf(SampleCompany.ConfirmedOrder), null, new WriteAttempt()));
        Assert.Equal(before, Biz.Calls.Count);
    }

    [Fact]
    public async Task A_reorder_level_somebody_else_changed_is_not_overwritten()
    {
        await Open();
        var seen = StockService.LevelOf(SampleStock.Belt)!;
        var saved = await StockService.SetReorderLevelAsync(SampleStock.Belt, new ReorderInput { ReorderLevel = 10, TargetLevel = 30, Revision = seen.Revision }, new WriteAttempt());
        Assert.Equal((10m, false), (StockService.LevelOf(SampleStock.Belt)!.ReorderLevel, saved.IsLow));
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => StockService.SetReorderLevelAsync(SampleStock.Belt, new ReorderInput { ReorderLevel = 1, Revision = seen.Revision }, new WriteAttempt()));
        Assert.Equal(10, Assert.IsType<StockLevelDto>(conflict.Current).ReorderLevel);
    }

    [Fact]
    public async Task A_server_without_the_stock_leaves_no_trace_of_it()
    {
        Biz.Modules = ["contacts", "items", "sales", "invoicing"];
        await Open();
        Assert.False(StockService.IsReadable);
        Assert.Empty(StockService.Levels());
        Assert.Equal(0, StockService.CountLow());
        Assert.DoesNotContain(Biz.Calls, call => call.Name.Contains("stock", StringComparison.Ordinal) || call.Name.Contains("purchasing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_fault_of_the_server_is_no_booking()
    {
        await Open();
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.InternalServerError, Bookings);
        var attempt = new WriteAttempt();
        await Refused(() => StockService.BookAsync(Booking(3), attempt));
        (Biz.Trouble, Biz.TroubleOnly) = (null, null);
        await StockService.BookAsync(Booking(3), attempt);
        Assert.Equal(13, Data.Places.Single(place => place.Item == SampleStock.Belt && place.Location == SampleStock.Workshop).OnHand);
    }
}
