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
