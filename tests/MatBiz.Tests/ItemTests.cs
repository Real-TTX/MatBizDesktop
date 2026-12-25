using MatBiz.Contracts.Items;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Items;

namespace MatBiz.Tests;

/// <summary>The items of the open company, their prices and what only some people may see of them.</summary>
public sealed class ItemTests : SyncWorld
{
    private static readonly Guid Turntable = SampleCompany.IdOf(SampleCompany.Turntable);
    private static readonly DateOnly Day = new(2026, 12, 14);

    public ItemTests()
    {
        AppClock.Pin(new DateTimeOffset(2026, 12, 14, 9, 47, 0, TimeSpan.Zero));
        ItemService.RegisterKinds();
        Biz.Records().AddSample();
    }

    [Fact]
    public async Task The_tier_price_shown_is_the_one_of_the_domain_package()
    {
        await Open();
        var item = ItemService.Find(Turntable)!;
        var tiers = (await ItemService.PricesAsync(Turntable)).Value!;
        Assert.Equal([5, 10, 1], tiers.Select(tier => (int)tier.MinQuantity));
        var rules = tiers.Select(tier => new PriceTier(tier.MinQuantity, tier.Price, tier.PriceGroup, tier.ValidFrom, tier.ValidTo)).ToList();
        foreach (var (quantity, group, expected) in new[] { (1m, (string?)null, 749m), (4.5m, null, 749), (5, null, 719), (10, null, 689), (1, "haendler", 699), (1, "endkunde", 749) })
        {
            Assert.Equal(expected, ItemService.PriceFor(item, tiers, quantity, group, Day));
            Assert.Equal(PriceRules.Resolve(item.SalesPrice, rules, quantity, group, Day), ItemService.PriceFor(item, tiers, quantity, group, Day));
        }

        Assert.Equal(749, ItemService.PriceFor(item, tiers, 1, "haendler", new DateOnly(2025, 12, 31))); // before the group price begins

        // a new one is there with the next question, a removed one is not
        await ItemService.AddPriceAsync(Turntable, new ItemPriceInput(25, 649), new WriteAttempt());
        tiers = (await ItemService.PricesAsync(Turntable)).Value!;
        Assert.Equal(649, ItemService.PriceFor(item, tiers, 30, null, Day));
        await ItemService.RemovePriceAsync(Turntable, tiers.Single(tier => tier.MinQuantity == 25).Id, new WriteAttempt());
        Assert.Equal(3, (await ItemService.PricesAsync(Turntable)).Value!.Count);
        foreach (var (input, field) in new[] { (new ItemPriceInput(5, null), "price"), (new ItemPriceInput(0, 5), "minQuantity"), (new ItemPriceInput(5, -1), "price"), (new ItemPriceInput(5, 5, ValidFrom: Day, ValidTo: Day.AddDays(-1)), "validTo") })
        {
            Assert.Equal(field, (await Assert.ThrowsAsync<BusinessException>(() => ItemService.AddPriceAsync(Turntable, input, new WriteAttempt()))).Field);
        }

        // a gross price is taken net with the rate of the country
        Assert.Equal(100, ItemService.NetPriceOf(119, PriceMode.Gross, "standard"));
        Assert.Equal(19, ItemService.RateClasses()[0].Percent);
        Assert.Contains(ItemService.RateClasses("old_class"), rate => rate is { Key: "old_class", Percent: null });
    }

    [Fact]
    public async Task Purchase_prices_show_only_with_the_right()
    {
        await Open();
        Assert.True(ItemService.SeesPurchasePrices);
        Assert.Equal(472.50m, ItemService.Find(Turntable)?.PurchasePrice);

        Biz.Rights = [ItemService.ReadRight, ItemService.WriteRight];
        Biz.Records().SeesPurchasePrices = false;
        await Session.RefreshAsync();
        Assert.False(ItemService.SeesPurchasePrices);
        Biz.Records().Store(Biz.Records().Items.Single(item => item.Id == Turntable));
        await SyncService.SyncNowAsync();
        var item = ItemService.Find(Turntable)!;
        Assert.Null(item.PurchasePrice);
        Assert.Null(item.Margin);

        // saved by somebody who does not see it, it stays what it was
        await ItemService.SaveAsync(item.Id, ItemService.InputOf(item) with { SalesPrice = 799 }, item.Revision, new WriteAttempt());
        Assert.Equal((799m, 472.50m), Biz.Records().Items.Where(known => known.Id == Turntable).Select(known => (known.SalesPrice!.Value, known.PurchasePrice!.Value)).Single());
    }

    [Fact]
    public async Task A_purchase_price_the_person_was_not_shown_stays()
    {
        Biz.Records().SeesPurchasePrices = false;
        await Open();
        var item = ItemService.Find(Turntable)!;
        Assert.Null(item.PurchasePrice);
        Biz.Records().SeesPurchasePrices = true; // the stream does not say so, the revision is the same
        var saved = await ItemService.SaveAsync(item.Id, ItemService.InputOf(item) with { Name = "PS-201" }, item.Revision, new WriteAttempt(), keepsPurchasePrice: true);
        Assert.Equal(("PS-201", 472.50m), (saved.Name, saved.PurchasePrice));

        // somebody else was faster: nothing is overwritten
        Biz.Records().Store(saved with { PurchasePrice = 480 });
        await Assert.ThrowsAsync<ConflictException>(() => ItemService.SaveAsync(item.Id, ItemService.InputOf(item), saved.Revision, new WriteAttempt(), keepsPurchasePrice: true));
        Assert.Equal(480, Biz.Records().Items.Single(known => known.Id == Turntable).PurchasePrice);
    }

    [Fact]
    public async Task A_purchase_price_stays_also_while_this_computer_does_not_know_yet_that_it_may_be_seen()
    {
        Biz.Records().NewItem = Biz.Records().NewItem with { UsesPurchasePrices = false };
        await Open();
        await Lookups.RefreshAsync();
        var item = ItemService.Find(Turntable)!;
        Assert.False(ItemService.SeesPurchasePrices);

        // switched on a moment ago: the server takes a purchase price from now on, nobody told this computer
        Biz.Records().NewItem = Biz.Records().NewItem with { UsesPurchasePrices = true };
        var saved = await ItemService.SaveAsync(item.Id, ItemService.InputOf(item) with { Name = "PS-201" }, item.Revision, new WriteAttempt(), keepsPurchasePrice: true);
        Assert.Equal(("PS-201", 472.50m), (saved.Name, Biz.Records().Items.Single(known => known.Id == Turntable).PurchasePrice));
    }

    [Fact]
    public async Task A_company_that_keeps_no_purchase_prices_shows_none_to_anybody()
    {
        Biz.Records().NewItem = Biz.Records().NewItem with { UsesPurchasePrices = false };
        Lookups.Start();
        await Open();
        await Until(() => Lookups.NewItem is not null);
        Assert.True(Session.Can(ItemRights.PurchasePrices));
        Assert.False(ItemService.SeesPurchasePrices);
        Assert.Null(ItemService.Find(Turntable)?.PurchasePrice);

        // switched on: the stream begins anew, and with it comes the question who is signed in and what the company set
        Biz.Records().NewItem = Biz.Records().NewItem with { UsesPurchasePrices = true };
        await SyncService.SyncNowAsync();
        await Until(() => ItemService.SeesPurchasePrices);
        Assert.Equal(472.50m, ItemService.Find(Turntable)?.PurchasePrice);
    }

    [Fact]
    public async Task A_new_item_starts_with_what_the_company_set()
    {
        Biz.Records().NewItem = new ItemDefaultsDto("reduced", PriceMode.Gross, "m", "gone", UsesPurchasePrices: true);
        await Open();
        await Lookups.RefreshAsync();
        var goods = ItemService.New(ItemKind.Goods);
        Assert.Equal((PriceMode.Gross, "reduced", "m"), (goods.PriceMode, goods.RateClass, goods.Unit));
        Assert.Null(ItemService.New(ItemKind.Service).Unit); // nobody can choose it any more

        // an older server does not say it: it fills in what it takes itself, and no price that was typed as gross becomes a net one
        Biz.Shell.Missing.Add("items/defaults");
        await Lookups.RefreshAsync();
        goods = ItemService.New(ItemKind.Goods);
        Assert.Equal((null, null, "stueck"), (goods.PriceMode, goods.RateClass, goods.Unit));
        var made = await ItemService.SaveAsync(null, goods with { Name = "Kabel", SalesPrice = 119 }, 0, new WriteAttempt());
        Assert.Equal((PriceMode.Gross, "reduced"), (made.PriceMode, made.RateClass));
        Assert.True(ItemService.SeesPurchasePrices);
    }

    [Fact]
    public async Task Other_words_for_a_price_after_no_answer_never_make_a_second_one()
    {
        await Open();
        var attempt = new WriteAttempt();
        Biz.LostAnswers = 2;
        await Assert.ThrowsAsync<BusinessException>(() => ItemService.AddPriceAsync(Turntable, new ItemPriceInput(25, 649), attempt));
        await Assert.ThrowsAsync<ConflictException>(() => ItemService.AddPriceAsync(Turntable, new ItemPriceInput(25, 639), attempt));
        Assert.Equal(649, Biz.Records().PricesOf(Turntable).Single(price => price.MinQuantity == 25).Price);
    }

    [Fact]
    public async Task An_item_is_saved_and_the_list_is_chosen_and_ordered()
    {
        await Open();
        await Lookups.RefreshAsync();
        var made = await ItemService.SaveAsync(null, ItemService.New(ItemKind.Service) with { Name = "Beratung", SalesPrice = 95 }, 0, new WriteAttempt());
        Assert.StartsWith("L-", made.Number, StringComparison.Ordinal);
        Assert.Equal((made.Number, made.Revision), (ItemService.Find(made.Id)?.Number, ItemService.Find(made.Id)?.Revision ?? 0));
        Assert.Equal("gtin", (await Assert.ThrowsAsync<BusinessException>(() => ItemService.SaveAsync(null, ItemService.New(ItemKind.Goods) with { Name = "Kabel", Gtin = "4006381333932" }, 0, new WriteAttempt()))).Field);
        Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => ItemService.SaveAsync(null, ItemService.New(ItemKind.Goods), 0, new WriteAttempt()))).Field);

        Assert.Equal(["Beratung", "Einmessung vor Ort"], ItemService.List(new ItemFilter(Kind: ItemKind.Service)).Select(item => item.Name));
        var devices = Lookups.Categories().Single(category => category.Name == "Geräte").Id;
        Assert.Equal([149m, 749m, 899m], ItemService.List(new ItemFilter(Category: devices, Order: ItemOrder.Price)).Select(item => item.SalesPrice)); // with the categories below it
        Assert.Equal("Plattenspieler PS-200", ItemService.List(new ItemFilter("4006381333931")).Single().Name);
    }
}
