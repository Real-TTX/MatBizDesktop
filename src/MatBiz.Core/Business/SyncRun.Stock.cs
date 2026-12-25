using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Stock;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>
/// The stock. The server keeps a row for each item at each location, and the stream names those rows; the record that comes with every one of them is the stock of the whole item
/// (<see cref="StockLevelDto"/>). Here it is one record for each item, under the id of the item, so a page asks for the stock of an item and never sees half of a transfer. The rows count their
/// revisions each on its own: this computer counts the states of an item itself, in the order in which they came.
/// </summary>
internal sealed partial class SyncRun
{
    /// <summary>The reorder level of an item; its record in the stream is the stock of the item too.</summary>
    private const string StockSetting = "stock.setting";

    private static List<ChangeEntryDto> WithStock(CacheStore store, List<ChangeEntryDto> entries)
    {
        if (!entries.Exists(IsStock) || CacheKinds.All.All(kind => kind.Type != StockService.LevelType))
        {
            return entries;
        }

        var all = new List<ChangeEntryDto>(entries.Count);
        var levels = new Dictionary<Guid, ChangeEntryDto>();
        foreach (var entry in entries)
        {
            if (!IsStock(entry))
            {
                all.Add(entry);
            }
            else if (!entry.Deleted && entry.Record is { ValueKind: JsonValueKind.Object } record && record.TryGetProperty("itemId", out var text) && text.TryGetGuid(out var item))
            {
                levels[item] = entry with { Type = StockService.LevelType, Id = item, Revision = NextOf(store, item) }; // the last one is the newest; a row that is gone says nothing about the item
            }
        }

        all.AddRange(levels.Values);
        return all;
    }

    /// <summary>Takes the stock of an item the server just answered with.</summary>
    public void TakeLevel(StockLevelDto level)
    {
        var json = JsonSerializer.Serialize(level, StockJson.Default.StockLevelDto);
        Edit(() => _store is { } store && Session.IsCurrent(Client) && store.Take(StockService.Module, StockService.LevelType, level.ItemId, NextOf(store, level.ItemId), json, isOwnChange: false)
            ? [new CacheEdit(StockService.LevelType, level.ItemId, json)] : []);
    }

    private static bool IsStock(ChangeEntryDto entry) => entry.Type is StockService.LevelType or StockSetting;

    private static long NextOf(CacheStore store, Guid item) => (store.RevisionOf(StockService.LevelType, item) ?? 0) + 1;
}
