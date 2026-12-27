using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using MatBiz.Contracts.Items;
using MatBiz.Contracts.Stock;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Pages;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>The stock as a person uses it: the list, the bookings, a stocktake and the journal, against a server in memory.</summary>
public sealed class StockPageTests : RecordWorld
{
    public StockPageTests()
    {
        SamplePaper.Use();
        Biz.Records().Documents.AddSample();
        Biz.Records().AddStock();
    }

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    private static StockRow Row(Guid item, Guid location) => StockService.Levels().Single(row => row.ItemId == item && row.LocationId == location);

    private static async Task<StockPage> StockAsync(MainWindow window)
    {
        var page = await ShowAsync<StockPage>(window, StockService.MenuKey);
        await TestData.UntilAsync(() => !page.IsLoading);
        return page;
    }

    private static async Task<T> ClickToAsync<T>(MainWindow window, Button button)
    {
        button.Focus(); // as a mouse does
        WindowTests.Click(button);
        await SettledAsync(window);
        return Assert.IsType<T>(window.CurrentPage);
    }

    private static async Task<StocktakeForm> OpenStocktakeAsync(MainWindow window)
    {
        window.OpenRecord(StocktakeService.Type, SampleStock.OpenStocktake);
        await SettledAsync(window);
        return Assert.IsType<StocktakeForm>(window.CurrentPage);
    }

    private static void Choose(ComboBox box, Guid key) => box.SelectedItem = box.Items.OfType<ChoiceEntry>().Single(entry => entry.Key == key.ToString("D"));

    [AvaloniaFact]
    public async Task Stock_is_received_moved_and_counted_from_the_stock_page()
    {
        var window = await OpenAsync();
        (window.Width, window.Height) = (1320, 900);
        Assert.Equal(StockService.CountLow(), window.Menu.Find(StockService.MenuKey)!.Badge);
        var stock = await StockAsync(window);
        Assert.Equal(7, stock.List.Matching.Count);
        Assert.Equal(4, stock.TileValues.Count);
        Assert.DoesNotContain("–", stock.TileValues);
        Assert.True(stock.ShowsLatest);

        // goods come in, two items one after the other
        stock.List.Table.SelectedItem = Row(SampleStock.Belt, SampleStock.Workshop);
        var receipt = await ClickToAsync<StockBookingForm>(window, stock.ReceiptButton);
        Assert.Equal(SampleStock.Belt, receipt.Item.ChosenId);
        Assert.True(receipt.Quantity.IsKeyboardFocusWithin);
        receipt.Quantity.Text = "2,5";
        await TestData.UntilAsync(() => receipt.OnHandLine == "da sind 10 Stück, danach 12,5");
        WindowTests.Click(receipt.NextButton);
        await TestData.UntilAsync(() => receipt.Item.ChosenId is null);
        await SettledAsync(window);
        Assert.Same(receipt, window.CurrentPage);
        Assert.Contains("+2,5 Stück „Plattenspieler-Riemen Typ B“ gebucht, da sind jetzt 12,5.", receipt.Page.Message.Text, StringComparison.Ordinal);
        Assert.False(receipt.HasUnsavedInput);
        receipt.Item.Pick(new PickEntry(SampleStock.Cable, "Lautsprecherkabel", ""));
        receipt.Quantity.Text = "4";
        Choose(receipt.LocationChoice, SampleStock.MainStore);
        WindowTests.Click(receipt.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is StockPage);
        await TestData.UntilAsync(() => Row(SampleStock.Cable, SampleStock.MainStore).OnHand == 12 && Row(SampleStock.Belt, SampleStock.Workshop).OnHand == 12.5m);
        Assert.Contains("gebucht", stock.Page.Message.Text, StringComparison.Ordinal);

        // some of it goes to another place; the page chosen before is still the chosen row
        stock.List.Table.SelectedItem = Row(SampleStock.Belt, SampleStock.Workshop);
        var transfer = await ClickToAsync<StockTransferForm>(window, stock.TransferButton);
        Choose(transfer.ToChoice, SampleStock.Workshop);
        transfer.Quantity.Text = "2,5";
        WindowTests.Click(transfer.SaveButton);
        await SettledAsync(window);
        Assert.NotNull(transfer.Fields.Find("toLocationId")!.Error); // to where it is already
        Choose(transfer.ToChoice, SampleStock.Outside);
        WindowTests.Click(transfer.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is StockPage);
        await TestData.UntilAsync(() => StockService.Levels().Any(row => row.ItemId == SampleStock.Belt && row.LocationId == SampleStock.Outside));

        // more than there is: the server says no, at the field
        stock.List.Table.SelectedItem = Row(SampleStock.Belt, SampleStock.Workshop);
        var issue = await ClickToAsync<StockBookingForm>(window, stock.IssueButton);
        issue.Quantity.Text = "11";
        WindowTests.Click(issue.SaveButton);
        await TestData.UntilAsync(() => issue.Fields.Find("quantity")!.Error is not null);
        TestData.Keep(window, "stock-below-zero");
        issue.Quantity.Text = "1";
        WindowTests.Click(issue.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is StockPage);

        // and one item is counted
        await TestData.UntilAsync(() => Row(SampleStock.Belt, SampleStock.Workshop).OnHand == 9);
        stock.List.Table.SelectedItem = Row(SampleStock.Belt, SampleStock.Workshop);
        var count = await ClickToAsync<StockCountForm>(window, stock.CountButton);
        count.Quantity.Text = "8";
        await TestData.UntilAsync(() => count.DifferenceLine == "erwartet 9, Abweichung −1");
        WindowTests.Click(count.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is StockPage);
        await TestData.UntilAsync(() => Row(SampleStock.Belt, SampleStock.Workshop).OnHand == 8);

        // the journal has them all, the last one first
        var journal = await ClickToAsync<MovementsPage>(window, stock.JournalButton);
        await TestData.UntilAsync(() => !journal.IsLoading);
        Assert.Equal([-1m, -1m, 2.5m, -2.5m, 4m, 2.5m], journal.Table.List.Items.OfType<MovementDto>().Take(6).Select(row => row.Quantity));
        journal.KindChoice.SelectedIndex = 3;
        await TestData.UntilAsync(() => !journal.IsLoading);
        Assert.All(journal.Table.List.Items.OfType<MovementDto>(), row => Assert.Equal((StockMovementKind.Transfer, StockService.LocationType), (row.Kind, row.ReferenceType)));
        journal.Table.SelectedItem = journal.Table.List.Items.OfType<MovementDto>().First();
        await SettledAsync(window);
        Assert.False(journal.OpenButton.IsEnabled); // it refers to the other location, which is no document
        journal.KindChoice.SelectedIndex = 1;
        await TestData.UntilAsync(() => !journal.IsLoading);
        journal.Table.SelectedItem = journal.Table.List.Items.OfType<MovementDto>().First(row => row.ReferenceId is not null);
        await SettledAsync(window);
        Assert.True(journal.OpenButton.IsEnabled);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_stocktake_is_counted_item_by_item_and_closed_once()
    {
        var window = await OpenAsync();
        var stock = await StockAsync(window);
        var list = await ClickToAsync<StocktakesPage>(window, stock.StocktakeButton);
        Assert.Equal(2, list.List.Matching.Count);
        window.OpenRecord(StocktakeService.Type, SampleStock.OpenStocktake);
        await SettledAsync(window);
        var form = Assert.IsType<StocktakeForm>(window.CurrentPage);
        Assert.Equal(5, form.Table.ItemCount);

        // "Weiterzählen" goes from one to the next, the first without a number
        var count = await ClickToAsync<StocktakeCountForm>(window, form.CountButton);
        Assert.True(count.CountedBox.IsKeyboardFocusWithin);
        foreach (var counted in new[] { "1", "7", "4" })
        {
            count = Assert.IsType<StocktakeCountForm>(window.CurrentPage);
            count.CountedBox.Text = counted;
            var before = StocktakeService.Find(SampleStock.OpenStocktake)!.Counted;
            WindowTests.Click(count.NextButton);
            await TestData.UntilAsync(() => StocktakeService.Find(SampleStock.OpenStocktake)!.Counted == before + 1);
            await SettledAsync(window);
        }

        form = Assert.IsType<StocktakeForm>(window.CurrentPage); // nothing is left to count
        Assert.Equal(2, StocktakeService.Find(SampleStock.OpenStocktake)!.Differences);

        // closing asks before
        WindowTests.Click(form.PostButton);
        await AnswerAsync(confirmed: false);
        Assert.Equal(StocktakeStatus.Open, StocktakeService.Find(SampleStock.OpenStocktake)!.Status);
        WindowTests.Click(form.PostButton);
        await AnswerAsync(confirmed: true);
        await TestData.UntilAsync(() => StocktakeService.Find(SampleStock.OpenStocktake)!.Status == StocktakeStatus.Posted);
        await SettledAsync(window);
        Assert.False(form.CountButton.IsVisible || form.AddButton.IsVisible || form.PostButton.IsVisible || form.DiscardButton.IsVisible || form.OneButton.IsVisible);
        await TestData.UntilAsync(() => Row(SampleStock.Cable, SampleStock.MainStore).OnHand == 7);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task While_a_booking_runs_nothing_can_be_typed()
    {
        var window = await OpenAsync();
        var stock = await StockAsync(window);
        stock.List.Table.SelectedItem = Row(SampleStock.Belt, SampleStock.Workshop);
        var receipt = await ClickToAsync<StockBookingForm>(window, stock.ReceiptButton);
        receipt.Quantity.Text = "5";
        var hold = Biz.HoldCall("POST stock/bookings");
        WindowTests.Click(receipt.NextButton);
        await TestData.UntilAsync(() => Biz.CallsOf("POST stock/bookings").Count == 1);
        Assert.False(receipt.Item.IsEnabled || receipt.LocationChoice.IsEnabled);
        Assert.True(receipt.Quantity.IsReadOnly && receipt.NoteBox.IsReadOnly && receipt.Quantity.IsKeyboardFocusWithin);
        window.KeyTextInput("0");
        await TestData.SettleAsync(2);
        Assert.Equal("5", receipt.Quantity.Text); // it would belong neither to this booking nor to the next one

        hold.SetResult();
        await TestData.UntilAsync(() => receipt.Item.ChosenId is null);
        await SettledAsync(window);
        Assert.True(receipt.Item.IsEnabled && receipt.LocationChoice.IsEnabled && receipt.Item.IsKeyboardFocusWithin);
        Assert.False(receipt.Quantity.IsReadOnly || receipt.HasUnsavedInput);
        Assert.Contains("+5 ", receipt.Page.Message.Text, StringComparison.Ordinal);

        // an error leaves them free too
        receipt.Item.Pick(new PickEntry(SampleStock.Belt, "Plattenspieler-Riemen Typ B", ""));
        receipt.Quantity.Text = "viele";
        WindowTests.Click(receipt.NextButton);
        await TestData.UntilAsync(() => receipt.Fields.Find("quantity")!.Error is not null);
        Assert.True(receipt.Item.IsEnabled && !receipt.Quantity.IsReadOnly && receipt.Quantity.IsKeyboardFocusWithin);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_is_typed_while_a_count_is_saved_changes_neither_this_item_nor_the_next()
    {
        var window = await OpenAsync();
        var form = await OpenStocktakeAsync(window);
        var count = await ClickToAsync<StocktakeCountForm>(window, form.CountButton);
        var title = count.Page.Title;
        window.KeyTextInput("1");
        await TestData.UntilAsync(() => count.CountedBox.Text == "1"); // a click with the mouse would bring it at once
        var name = $"PUT stock/stocktakes/{SampleStock.OpenStocktake:D}";
        var hold = Biz.HoldCall(name);
        WindowTests.Click(count.NextButton);
        await TestData.UntilAsync(() => Biz.CallsOf(name).Count == 1);
        window.KeyTextInput("7"); // already the next one on the shelf
        await TestData.SettleAsync(2);
        Assert.Equal((true, "1"), (count.CountedBox.IsReadOnly, count.CountedBox.Text));

        hold.SetResult();
        await TestData.UntilAsync(() => count.Page.Title != title);
        await SettledAsync(window);
        Assert.Same(count, window.CurrentPage);
        Assert.False(count.CountedBox.IsReadOnly || count.HasUnsavedInput);
        Assert.True(string.IsNullOrEmpty(count.CountedBox.Text) && count.CountedBox.IsKeyboardFocusWithin);
        Assert.Equal(1, StocktakeService.Find(SampleStock.OpenStocktake)!.Items.Single(line => line.ItemId == SampleCompany.IdOf(52)).Counted);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task The_number_of_somebody_else_never_comes_into_the_field_a_person_types_in()
    {
        var window = await OpenAsync();
        var form = await OpenStocktakeAsync(window);
        var count = await ClickToAsync<StocktakeCountForm>(window, form.CountButton);
        var item = SampleCompany.IdOf(52);
        Assert.True(count.CountedBox.IsKeyboardFocusWithin);
        Biz.Records().ChangeStock(stock => stock.CountedBySomebody(SampleStock.OpenStocktake, item, 5));
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => count.DifferenceLine?.EndsWith(", schon gezählt: 5", StringComparison.Ordinal) == true);
        Assert.True(string.IsNullOrEmpty(count.CountedBox.Text));

        // nothing typed takes nothing back
        WindowTests.Click(count.SaveButton);
        await TestData.UntilAsync(() => count.Fields.Find("counted")!.Error is not null);
        Assert.Equal(5, StocktakeService.Find(SampleStock.OpenStocktake)!.Items.Single(line => line.ItemId == item).Counted);

        window.KeyTextInput("7");
        await TestData.SettleAsync(2);
        Assert.Equal("7", count.CountedBox.Text); // and not 57
        WindowTests.Click(count.NextButton);
        await TestData.UntilAsync(() => StocktakeService.Find(SampleStock.OpenStocktake)!.Items.Single(line => line.ItemId == item).Counted == 7);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_item_shows_its_stock_and_its_suppliers_and_a_service_neither()
    {
        var window = await OpenAsync();
        var stock = await StockAsync(window);
        stock.List.Table.SelectedItem = Row(SampleStock.Cable, SampleStock.MainStore);
        window.OpenRecord(ItemService.Type, SampleStock.Cable);
        await SettledAsync(window);
        var form = Assert.IsType<ItemForm>(window.CurrentPage);
        Assert.Equal(["Allgemein", "Preise", "Bestand", "Einkauf"], VisibleTabs(form.Tabs).Take(4));
        form.Tabs.SelectedIndex = 2;
        await TestData.UntilAsync(() => !form.IsLoading);
        Assert.Equal(8, Assert.Single(form.Stock.Places.List.Items.OfType<StockAtLocationDto>()).OnHand);
        Assert.Equal(2, form.Conditions.ItemCount);

        // the reorder level is a page of its own
        var level = await ClickToAsync<ReorderLevelForm>(window, form.Stock.LevelButton);
        Assert.Equal(("10", "20"), (level.LevelBox.Text, level.TargetBox.Text));
        level.LevelBox.Text = "30";
        WindowTests.Click(level.SaveButton);
        await TestData.UntilAsync(() => level.Fields.Find("targetLevel")!.Error is not null);
        level.LevelBox.Text = "5";
        WindowTests.Click(level.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is ItemForm);
        Assert.False(StockService.LevelOf(SampleStock.Cable)!.IsLow);

        var service = ItemService.List().First(item => item.Kind == ItemKind.Service);
        window.OpenRecord(ItemService.Type, service.Id);
        await SettledAsync(window);
        Assert.DoesNotContain("Bestand", VisibleTabs(Assert.IsType<ItemForm>(window.CurrentPage).Tabs));
        Assert.DoesNotContain("Einkauf", VisibleTabs(Assert.IsType<ItemForm>(window.CurrentPage).Tabs));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Offline_the_stock_reads_and_nothing_can_be_booked()
    {
        var window = await OpenAsync();
        var stock = await StockAsync(window);
        var tiles = stock.TileValues;
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        await SettledAsync(window);
        Assert.Equal(7, stock.List.Matching.Count);
        Assert.Equal(tiles, stock.TileValues);
        Assert.True(stock.Note.IsVisible);
        Assert.False(stock.ReceiptButton.IsEnabled || stock.IssueButton.IsEnabled || stock.TransferButton.IsEnabled || stock.CountButton.IsEnabled || stock.LevelButton.IsEnabled);
        var journal = await ClickToAsync<MovementsPage>(window, stock.JournalButton);
        await TestData.UntilAsync(() => !journal.IsLoading);
        Assert.NotNull(journal.Note);
        TestData.Keep(window, "movements-offline");
        WindowTests.Close(window);
    }

    [AvaloniaTheory]
    [InlineData("stock")]
    [InlineData("purchasing")]
    public async Task With_stock_off_there_is_no_entry_no_tab_and_no_card(string off)
    {
        Biz.Modules = [.. new[] { "contacts", "items", "sales", "invoicing", "stock", "purchasing" }.Where(module => module != off)];
        var window = await OpenAsync();
        var isStock = off == "stock";
        Assert.Equal(isStock, window.Menu.Find(StockService.MenuKey) is null);
        Assert.Equal(!isStock, window.Menu.Find(DocumentKinds.PurchasesKey) is null);

        window.OpenRecord(ItemService.Type, SampleStock.Cable);
        await SettledAsync(window);
        var tabs = VisibleTabs(Assert.IsType<ItemForm>(window.CurrentPage).Tabs);
        Assert.Equal(!isStock, tabs.Contains("Bestand"));
        Assert.Equal(isStock, tabs.Contains("Einkauf"));

        window.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.ConfirmedOrder));
        await SettledAsync(window);
        await TestData.UntilAsync(() => !window.IsLoading);
        Assert.Equal(!isStock, Assert.IsType<DocumentForm>(window.CurrentPage).Side.StockCard is not null);

        if (!isStock)
        {
            var stock = await StockAsync(window);
            Assert.False(stock.HasOrdered);
        }
        else
        {
            var purchases = await ShowAsync<DocumentListPage>(window, DocumentKinds.PurchasesKey);
            Assert.True(purchases.ReceiveButton.IsVisible);
            Assert.False(purchases.ProposalButton.IsVisible); // it looks at the reorder levels
        }

        Assert.DoesNotContain(Biz.Calls, call => call.Name.Contains(off + "/", StringComparison.Ordinal));
        WindowTests.Close(window);
    }
}

/// <summary>A company that has the module and no location yet: its first receipt makes one.</summary>
public sealed class FirstStockTests : RecordWorld
{
    [AvaloniaFact]
    public async Task The_second_booking_of_a_company_has_the_location_the_first_one_made()
    {
        var window = await OpenAsync();
        Assert.Empty(StockService.Locations());
        var stock = await ShowAsync<StockPage>(window, StockService.MenuKey);
        stock.ReceiptButton.Focus();
        WindowTests.Click(stock.ReceiptButton);
        await SettledAsync(window);
        var receipt = Assert.IsType<StockBookingForm>(window.CurrentPage);
        Assert.False(receipt.Fields.Find("locationId")!.IsVisible);
        Assert.NotNull(receipt.Page.Subtitle);
        receipt.Item.Pick(new PickEntry(SampleStock.Belt, "Plattenspieler-Riemen Typ B", ""));
        receipt.Quantity.Text = "5";
        WindowTests.Click(receipt.NextButton);
        await TestData.UntilAsync(() => StockService.Locations().Count == 1 && receipt.Fields.Find("locationId")!.IsVisible);
        await SettledAsync(window);
        Assert.Null(receipt.Page.Subtitle);
        Assert.False(receipt.HasUnsavedInput);
        Assert.Equal(StockService.Locations()[0].Id, StockPages.LocationIn(receipt.LocationChoice));

        receipt.Item.Pick(new PickEntry(SampleStock.Cable, "Lautsprecherkabel", ""));
        receipt.Quantity.Text = "3";
        WindowTests.Click(receipt.SaveButton);
        await TestData.UntilAsync(() => window.CurrentPage is StockPage);
        await TestData.UntilAsync(() => StockService.LevelOf(SampleStock.Cable)?.OnHand == 3 && StockService.LevelOf(SampleStock.Belt)?.OnHand == 5);
        WindowTests.Close(window);
    }
}
