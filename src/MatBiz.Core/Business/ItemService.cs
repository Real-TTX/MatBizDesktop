using MatBiz.Contracts.Items;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Items;
using MatBiz.Domain.Tax;

namespace MatBiz.Core.Business;

/// <summary>How a list of items is ordered.</summary>
public enum ItemOrder
{
    Name = 0,
    Number = 1,
    Price = 2,
}

/// <summary>Which items a list shows; null: all of them. A category brings the ones below it too.</summary>
public sealed record ItemFilter(string Search = "", ItemKind? Kind = null, Guid? Category = null, ItemOrder Order = ItemOrder.Name);

/// <summary>A rate class a person can choose.</summary>
/// <param name="Key">The class, as the server calls it (<c>standard</c>).</param>
/// <param name="Name">Its name with the rate of today ("Regelsatz, 19 %").</param>
/// <param name="Percent">The rate of today; null when the class has none.</param>
public sealed record RateClassChoice(string Key, string Name, decimal? Percent);

/// <summary>
/// The goods and services of the open company. Read from the cache, saved at the server (<see cref="Records"/>); the further prices have a path of their own there, they are read online and saved at
/// once. Every price is calculated by <c>MatBiz.Domain</c>, with the rules the server uses.
/// </summary>
public static class ItemService
{
    /// <summary>The kind, as the server calls it.</summary>
    public const string Type = "items.item";

    public const string ReadRight = "items.read";
    public const string WriteRight = "items.write";
    public const string DeleteRight = "items.delete";

    /// <summary>The value list the prices of a group take theirs from: the groups of the contacts.</summary>
    public const string PriceGroupList = "contacts.group";

    private const string Prices = "prices";

    /// <summary>The kind of the module, before <see cref="SyncService.Start"/>.</summary>
    public static void RegisterKinds() => CacheKinds.Register("items", Type, new RecordPaths("items"), ItemJson.Default.ItemDto, item => item.Name,
        item => string.Join('\n', item.Number, item.ShortDescription, item.Gtin, item.Manufacturer, item.ManufacturerNumber, string.Join('\n', item.Tags ?? [])));

    /// <summary>Purchase prices and margins may be seen: the person has the right, and the company keeps them. A server that does not say whether it does is taken to.</summary>
    public static bool SeesPurchasePrices => Session.Can(ItemRights.PurchasePrices) && Lookups.NewItem is not { UsesPurchasePrices: false };

    // ---------------------------------------------------------------------------------------------------------------- reading

    /// <summary>The items of a list, in its order.</summary>
    public static IReadOnlyList<ItemDto> List(ItemFilter? filter = null)
    {
        var wanted = filter ?? new ItemFilter();
        return [.. Arrange(Cache.All<ItemDto>().Where(item => Matches(item, wanted.Search)), wanted)];
    }

    /// <summary>The choices and the order of a list, without its search.</summary>
    public static IEnumerable<ItemDto> Arrange(IEnumerable<ItemDto> items, ItemFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var names = StringComparer.CurrentCultureIgnoreCase;
        var categories = filter.Category is { } category ? WithThoseBelow(category) : null;
        var chosen = items.Where(item => (filter.Kind is not { } kind || item.Kind == kind) && (categories is null || (item.CategoryId is { } own && categories.Contains(own))));
        return filter.Order switch
        {
            ItemOrder.Number => chosen.OrderBy(item => item.Number, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Name, names),
            ItemOrder.Price => chosen.Select(item => (Item: item, Net: NetPriceOf(item))).OrderBy(row => row.Net is null).ThenBy(row => row.Net).ThenBy(row => row.Item.Name, names).Select(row => row.Item),
            _ => chosen.OrderBy(item => item.Name, names).ThenBy(item => item.Number, StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>Every word of a search stands in the item, without regard to case and accents.</summary>
    public static bool Matches(ItemDto item, string search)
    {
        ArgumentNullException.ThrowIfNull(item);
        return SearchWords.Match(search, item.Name, item.Number, item.ShortDescription, item.Gtin, item.Manufacturer, item.ManufacturerNumber);
    }

    public static ItemDto? Find(Guid id) => Cache.Find<ItemDto>(id);

    /// <summary>The item a scanner means: the one with this GTIN, else the one with this number. An item that is still sold comes before one that is not. Null: there is none.</summary>
    /// <exception cref="BusinessException">Several have the code, and nobody can say which one it is.</exception>
    public static ItemDto? FindByCode(string code)
    {
        var wanted = Gtin.Clean(code);
        if (wanted.Length == 0)
        {
            return null;
        }

        var all = Cache.All<ItemDto>();
        var found = all.Where(item => IsSameGtin(Gtin.Clean(item.Gtin), wanted)).ToList();
        if (found.Count == 0)
        {
            found = [.. all.Where(item => string.Equals(item.Number, code.Trim(), StringComparison.OrdinalIgnoreCase))];
        }

        var sold = found.Where(item => item.Status == ItemStatus.Active).ToList();
        found = sold.Count > 0 ? sold : found;
        return found.Count > 1 ? throw new BusinessException(F("Mehrere Artikel haben den Code {0}.", "Several items have the code {0}.", code)) : found.FirstOrDefault();
    }

    /// <summary>An item nobody deals in any more: no list offers it, so a scan does not bring it either.</summary>
    /// <exception cref="BusinessException">It is not active.</exception>
    public static void DemandActive(ItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Status == ItemStatus.Inactive)
        {
            throw new BusinessException(F("„{0}“ ist nicht aktiv.", "“{0}” is not active.", item.Name));
        }
    }

    /// <summary>The word a document has for the unit of an item: the server stores the words, not the key.</summary>
    public static string? UnitWordOf(ItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Lookups.LabelOf(Lookups.UnitList, item.Unit) is { } label && label != item.Unit ? label : item.UnitLabel;
    }

    /// <summary>The same number: a scanner may send the twelve digits of a UPC with a zero before them or without.</summary>
    private static bool IsSameGtin(string gtin, string code) => gtin.Length > 0 && (string.Equals(gtin, code, StringComparison.OrdinalIgnoreCase)
        || (gtin.Length >= 12 && code.Length >= 12 && gtin.All(char.IsAsciiDigit) && code.All(char.IsAsciiDigit) && gtin.TrimStart('0') == code.TrimStart('0')));

    /// <summary>The address of the server's page of an item.</summary>
    public static string? WebUrlOf(Guid id) => ShellService.WebUrlOf(Type, id);

    /// <summary>The rate classes of the country of the open company with their rates of today. <paramref name="known"/> is the one of the item: it is offered too, whatever it is.</summary>
    public static IReadOnlyList<RateClassChoice> RateClasses(string? known = null)
    {
        var profile = Profile;
        var classes = (profile?.Rates.Where(rate => rate.Country == profile.Country).Select(rate => rate.RateClass) ?? [TaxRateClasses.Standard]).Append(known).OfType<string>()
            .Where(name => name.Length > 0).Distinct(StringComparer.Ordinal);
        return
        [
            .. classes.Select(name => (Key: name, Percent: PercentOf(name))).OrderByDescending(entry => entry.Key == TaxRateClasses.Standard).ThenByDescending(entry => entry.Percent)
                .Select(entry => new RateClassChoice(entry.Key, entry.Percent is { } percent ? F("{0}, {1:0.##} %", "{0}, {1:0.##} %", NameOf(entry.Key), percent) : NameOf(entry.Key), entry.Percent)),
        ];
    }

    /// <summary>The rate of a class in the country of the open company today; null: none is known.</summary>
    public static decimal? PercentOf(string rateClass) => Profile?.Rate(rateClass, AppClock.Today)?.Percent;

    /// <summary>
    /// The rates that turn the price of an item between net and gross on a day, as at the server: those of the country, and 0 when the open company is a small business, whose net and gross
    /// price are the same.
    /// </summary>
    internal static PriceRates RatesOf(TaxProfile profile, DateOnly day) => new(profile, Session.Company?.SmallBusiness == true, day);

    /// <summary>The sales price without the tax: a gross one is taken net at the rate of today. Null without a price or a rate.</summary>
    public static decimal? NetPriceOf(ItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return NetPriceOf(item.SalesPrice, item.PriceMode, item.RateClass);
    }

    /// <summary>The same for a price that is just being typed.</summary>
    public static decimal? NetPriceOf(decimal? price, PriceMode mode, string rateClass) =>
        price is not { } amount ? null : mode == PriceMode.Net ? amount : Profile is { } profile ? RatesOf(profile, AppClock.Today).Convert(amount, mode, PriceMode.Net, rateClass) : null;

    /// <summary>What an item costs for a quantity, a price group and a day, as the server will calculate it in a document. The price has the mode of the item (net or gross).</summary>
    public static decimal? PriceFor(ItemDto item, IEnumerable<ItemPriceDto> tiers, decimal quantity, string? group, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(item);
        return PriceFor(item.SalesPrice, tiers, quantity, group, day);
    }

    /// <summary>The same with a base price that is just being typed.</summary>
    public static decimal? PriceFor(decimal? basePrice, IEnumerable<ItemPriceDto> tiers, decimal quantity, string? group, DateOnly day) =>
        PriceRules.Resolve(basePrice, tiers.Select(tier => new PriceTier(tier.MinQuantity, tier.Price, tier.PriceGroup, tier.ValidFrom, tier.ValidTo)), quantity, group, day);

    // ---------------------------------------------------------------------------------------------------------------- an item

    /// <summary>What an empty form starts with: what the company set for new items. Null where the server does not say it: then it fills in what it takes itself.</summary>
    public static ItemInput New(ItemKind kind)
    {
        var usual = Lookups.NewItem;
        var unit = usual is null ? kind == ItemKind.Service ? "stunde" : "stueck" : kind == ItemKind.Service ? usual.ServiceUnit : usual.GoodsUnit;
        return new ItemInput
        {
            Kind = kind, Unit = Lookups.Units().Any(known => known.Key == unit) ? unit : null, PriceMode = usual?.PriceMode, RateClass = usual?.RateClass, TracksStock = kind == ItemKind.Goods,
        };
    }

    /// <summary>An item as the server wants it back: with everything it holds, also what no form here shows. What is left out would be cleared.</summary>
    public static ItemInput InputOf(ItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new ItemInput
        {
            Number = item.Number, Kind = item.Kind, Status = item.Status, Name = item.Name, ShortDescription = item.ShortDescription, Description = item.Description, CategoryId = item.CategoryId,
            Unit = item.Unit, SalesPrice = item.SalesPrice, PriceMode = item.PriceMode, PurchasePrice = item.PurchasePrice, RateClass = item.RateClass, TracksStock = item.TracksStock, Gtin = item.Gtin,
            WeightKg = item.WeightKg, LengthCm = item.LengthCm, WidthCm = item.WidthCm, HeightCm = item.HeightCm, PackagingUnit = item.PackagingUnit,
            Manufacturer = item.Manufacturer, ManufacturerNumber = item.ManufacturerNumber, CustomsTariff = item.CustomsTariff, CountryOfOrigin = item.CountryOfOrigin,
            Tags = item.Tags, Remarks = item.Remarks, CustomFields = item.CustomFields,
        };
    }

    /// <summary>What obviously stands in the way; everything else the server says.</summary>
    public static IReadOnlyList<FieldProblem> ProblemsOf(ItemInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = new List<FieldProblem>();
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            problems.Add(new FieldProblem("name", T("Gib einen Namen ein.", "Enter a name.")));
        }

        if (!string.IsNullOrWhiteSpace(input.Gtin) && !Gtin.IsValid(input.Gtin))
        {
            problems.Add(new FieldProblem("gtin", T("Diese GTIN stimmt nicht, prüf die Ziffern.", "This GTIN is not right, check the digits.")));
        }

        foreach (var (field, price) in new[] { ("salesPrice", input.SalesPrice), ("purchasePrice", input.PurchasePrice) })
        {
            if (price < 0)
            {
                problems.Add(new FieldProblem(field, NotNegative));
            }
        }

        return problems;
    }

    /// <summary>Saves an item; without an <paramref name="id"/> a new one, whose number the server gives.</summary>
    /// <param name="id">The item; null: a new one.</param>
    /// <param name="input">Everything of it (<see cref="InputOf"/>).</param>
    /// <param name="revision">The state the form was filled with; of no meaning for a new one.</param>
    /// <param name="attempt">The form's.</param>
    /// <param name="keepsPurchasePrice">
    /// The person was shown no purchase price and typed none. The item may have one all the same (they only see them since a moment ago, or somebody set it): it stays, nobody wanted it gone.
    /// </param>
    /// <param name="ct">Ends the waiting.</param>
    public static async Task<ItemDto> SaveAsync(Guid? id, ItemInput input, long revision, WriteAttempt attempt, bool keepsPurchasePrice = false, CancellationToken ct = default)
    {
        WriteAccess.Demand(WriteRight, attempt);
        FieldProblem.Demand(ProblemsOf(input));
        if (keepsPurchasePrice && id is { } there)
        {
            // whatever this computer thinks the person may see: the server may show prices since a moment ago, and would take an empty one for a deleted one
            // also of a newer revision: the server then says that somebody was faster
            input = input with { PurchasePrice = (await Records.FreshAsync<ItemDto>(there, attempt, ct: ct).ConfigureAwait(false))?.PurchasePrice };
        }

        var words = RecordInput.Of(input, ItemJson.Default.ItemInput);
        return id is { } known
            ? await Records.SaveAsync<ItemDto>(known, words, revision, attempt, ct: ct).ConfigureAwait(false)
            : await Records.CreateAsync<ItemDto>(words, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Deletes an item. Null: it is gone. An item: the server kept it, and this is how it is now.</summary>
    public static async Task<ItemDto?> DeleteAsync(Guid id, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(DeleteRight, attempt);
        return await Records.DeleteAsync<ItemDto>(id, revision, attempt, ct: ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------------------------------------------------- its further prices and its picture

    /// <summary>The prices beside the base price: from a quantity on, for a group of customers, for a time.</summary>
    public static Task<ServerAnswer<List<ItemPriceDto>>> PricesAsync(Guid id, CancellationToken ct = default) => ShellService.AskAsync($"items/{id:D}/{Prices}", ItemJson.Default.ListItemPriceDto, ct);

    /// <summary>Adds a price; the server has no way to change one, a wrong one is removed and written anew.</summary>
    public static async Task AddPriceAsync(Guid id, ItemPriceInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(WriteRight, attempt);
        if (input.Price is not { } price)
        {
            throw new BusinessException(T("Gib einen Preis ein.", "Enter a price."), "price");
        }

        switch (PriceRules.Problem(new PriceTier(input.MinQuantity ?? 1, price, input.PriceGroup, input.ValidFrom, input.ValidTo)))
        {
            case nameof(PriceTier.MinQuantity):
                throw new BusinessException(T("Die Menge muss größer als 0 sein.", "The quantity must be more than 0."), "minQuantity");
            case nameof(PriceTier.Price):
                throw new BusinessException(NotNegative, "price");
            case nameof(PriceTier.ValidTo):
                throw new BusinessException(T("Das Ende liegt vor dem Anfang.", "The end is before the beginning."), "validTo");
        }

        await Records.CreatePartAsync<ItemDto>(id, Prices, RecordInput.Of(input, ItemJson.Default.ItemPriceInput), attempt, ct: ct).ConfigureAwait(false);
    }

    public static async Task RemovePriceAsync(Guid id, Guid priceId, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(WriteRight, attempt);
        await Records.DeletePartAsync<ItemDto>(id, Prices, priceId, null, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>The first picture of an item, to look at; null when it has none, or the server did not give it.</summary>
    public static async Task<byte[]?> PictureAsync(ItemDto item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.MainImageFileId is null || Session.Client is not { } client)
        {
            return null;
        }

        var images = await ShellService.AskAsync($"items/{item.Id:D}/images", ItemJson.Default.ListItemImageDto, ct).ConfigureAwait(false);
        if (images.Value?.OrderByDescending(image => image.IsMain).ThenBy(image => image.SortOrder).FirstOrDefault() is not { } first)
        {
            return null;
        }

        try
        {
            using var file = await client.GetFileAsync($"items/{item.Id:D}/images/{first.Id:D}/content", ct).ConfigureAwait(false);
            using var picture = new MemoryStream();
            await file.Content.CopyToAsync(picture, ct).ConfigureAwait(false);
            return Session.IsCurrent(client) ? picture.ToArray() : null;
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            ct.ThrowIfCancellationRequested();
            Log.Info($"The picture of an item was not answered: {ApiErrors.Kind(exception)}");
            return null; // the form does without
        }
    }

    private static string NotNegative => T("Der Preis darf nicht negativ sein.", "The price must not be negative.");

    private static TaxProfile? Profile => TaxProfiles.Find(Session.Company?.Country);

    private static HashSet<Guid> WithThoseBelow(Guid category)
    {
        var found = new HashSet<Guid> { category };
        var all = Lookups.Categories();
        while (all.Where(known => known.ParentId is { } parent && found.Contains(parent) && !found.Contains(known.Id)).Select(known => known.Id).ToList() is { Count: > 0 } below)
        {
            found.UnionWith(below);
        }

        return found;
    }

    private static string NameOf(string rateClass) => rateClass switch
    {
        TaxRateClasses.Standard => T("Regelsatz", "Standard rate"),
        TaxRateClasses.Reduced => T("Ermäßigter Satz", "Reduced rate"),
        TaxRateClasses.Zero => T("Nullsatz", "Zero rate"),
        TaxRateClasses.RestaurantFood => T("Speisen in der Gastronomie", "Food in restaurants"),
        TaxRateClasses.ReducedSecond => T("Zweiter ermäßigter Satz", "Second reduced rate"),
        TaxRateClasses.BasicFood => T("Grundnahrungsmittel", "Basic food"),
        TaxRateClasses.Accommodation => T("Beherbergung", "Accommodation"),
        _ => rateClass,
    };
}
