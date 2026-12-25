using MatBiz.Contracts.Stock;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// The stocktakes: somebody begins one for a location, one or several people count its items one after the other, and closing it books the differences. Until then nothing changes in the stock,
/// afterwards nothing changes in the stocktake.
/// </summary>
public static class StocktakeService
{
    /// <summary>The kind, as the server calls it.</summary>
    public const string Type = "stock.stocktake";

    /// <summary>The ones being counted first, then the newest.</summary>
    public static IReadOnlyList<StocktakeDto> List() =>
        [.. Cache.All<StocktakeDto>().OrderBy(stocktake => stocktake.Status).ThenByDescending(stocktake => stocktake.CountDate).ThenByDescending(stocktake => stocktake.Posted)];

    public static StocktakeDto? Find(Guid id) => Cache.Find<StocktakeDto>(id);

    /// <summary>Begins a stocktake of a location with everything that should be there.</summary>
    public static async Task<StocktakeDto> StartAsync(Guid? location, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(StockService.BookRight, attempt);
        if (location is null)
        {
            throw new BusinessException(T("Wähle einen Lagerort.", "Choose a location."), "locationId");
        }

        return await Records.CreateAsync<StocktakeDto>(RecordInput.Of(new StocktakeStartInput { LocationId = location }, StockJson.Default.StocktakeStartInput), attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes down what was counted: a number for each item, null takes one back. An item that is not on the list comes onto it. Without a <paramref name="revision"/> several people can count at once,
    /// each other items; of the same item the last number counts.
    /// </summary>
    public static async Task<StocktakeDto> SaveCountsAsync(Guid id, IReadOnlyList<StocktakeCountInput> counts, long? revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(counts);
        DemandOpen(id, attempt);
        foreach (var count in counts.Where(count => count.Counted is not null))
        {
            StockService.DemandCounted(count.Counted!.Value);
        }

        return await Records.SaveAsync<StocktakeDto>(id, RecordInput.Of(new StocktakeCountsInput { Counts = counts }, StockJson.Default.StocktakeCountsInput), revision, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Books the differences and closes the stocktake. What was not counted stays as it is.</summary>
    public static async Task<StocktakeDto> PostAsync(Guid id, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        DemandOpen(id, attempt);
        return await Records.ActionAsync<StocktakeDto>(id, "post", attempt, RecordInput.Of(new StockRevisionInput(revision), StockJson.Default.StockRevisionInput), ct: ct).ConfigureAwait(false);
    }

    /// <summary>Throws a stocktake away; nothing was booked.</summary>
    public static async Task DiscardAsync(Guid id, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        DemandOpen(id, attempt);
        await Records.DeleteAsync<StocktakeDto>(id, revision, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>The item to be counted next: the first one without a number after <paramref name="after"/>, then from the top; null: everything is counted.</summary>
    public static StocktakeLineDto? NextOf(StocktakeDto stocktake, Guid? after = null)
    {
        ArgumentNullException.ThrowIfNull(stocktake);
        var at = stocktake.Items.ToList().FindIndex(line => line.ItemId == after);
        return stocktake.Items.Skip(at + 1).Concat(stocktake.Items.Take(at + 1)).FirstOrDefault(line => line.Counted is null && line.ItemId != after);
    }

    private static void DemandOpen(Guid id, WriteAttempt attempt)
    {
        WriteAccess.Demand(StockService.BookRight, attempt);
        if (Find(id) is { Status: StocktakeStatus.Posted })
        {
            throw new BusinessException(T("Diese Inventur ist abgeschlossen und ändert sich nicht mehr.", "This stocktake is closed and doesn’t change any more."));
        }
    }
}
