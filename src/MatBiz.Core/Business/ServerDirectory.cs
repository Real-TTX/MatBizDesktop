using System.Text.Json;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatCloud.Contract;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Business;

/// <summary>
/// The servers of a person, in the general sync of MatCloud (collection <see cref="Collection"/>): every computer writes the connections it has, with the address, the name and the company, and
/// is offered those of the others. A key never leaves its computer, and nothing connects by itself: the person signs in at an offered server like at any other. Each computer writes only its own
/// entries, so "Trennen" here takes one entry away and touches no other computer.
/// </summary>
public static class ServerDirectory
{
    public const string Collection = "servers";

    private const int LongestName = 200;
    private const int MostPages = 50;

    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    private static readonly Lock SoonGate = new();
    private static Task _soon = Task.CompletedTask;
    private static bool _isWaiting;

    /// <summary>The list of offered servers was read anew (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>The servers of the person's other computers this one has no connection to, each address once. Empty without a sign-in at MatCloud.</summary>
    public static IReadOnlyList<OfferedServer> ListOffered()
    {
        if (!CloudService.IsConnected)
        {
            return [];
        }

        var connected = AppStore.List().Select(connection => connection.ServerUrl).ToHashSet();
        return [.. ServerListStore.Others().Where(server => !connected.Contains(server.ServerUrl)).DistinctBy(server => server.ServerUrl)];
    }

    /// <summary>Tells MatCloud what changed on this computer and reads what the others have. Without a sign-in nothing happens; no network is a <see cref="BusinessException"/> and changes nothing.</summary>
    public static async Task SyncAsync(CancellationToken ct = default)
    {
        await OneAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (SoonGate)
            {
                _isWaiting = false; // what changes from now on needs another round
            }

            if (CloudService.Status is CloudState.None or CloudState.Lost)
            {
                return;
            }

            Note();
            await CloudService.AskAsync(async (client, keyId) =>
            {
                await PushAsync(client, keyId, ct).ConfigureAwait(false);
                await ReadAsync(client, keyId, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsStorageFault(exception))
        {
            Log.Warning($"The list of servers could not be stored: {exception.GetType().Name}");
            throw new BusinessException(T("Die Server aus MatCloud lassen sich auf diesem Computer nicht speichern.", "The servers from MatCloud can’t be saved on this computer."), CloudService.AddressField);
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    /// <summary>
    /// The connections of this computer changed: MatCloud hears of it in the background when it matters to the list. The list is an extra: when it cannot be written, the connection is stored all
    /// the same, and the next sync notes the change.
    /// </summary>
    internal static void Follow()
    {
        try
        {
            if (CloudService.Account is not null && Note())
            {
                SyncSoon();
            }
        }
        catch (Exception exception) when (IsStorageFault(exception))
        {
            Log.Warning($"The list of servers could not be stored: {exception.GetType().Name}");
        }
    }

    private static bool IsStorageFault(Exception exception) => exception is SqliteException or IOException or UnauthorizedAccessException;

    /// <summary>Syncs in the background. Several changes in a row are one round.</summary>
    internal static void SyncSoon()
    {
        lock (SoonGate)
        {
            if (!_isWaiting)
            {
                _isWaiting = true;
                _soon = Task.Run(() => ConnectionService.QuietlyAsync(() => SyncAsync()));
            }
        }
    }

    /// <summary>What runs in the background has ended (tests, and before their data folder goes).</summary>
    internal static Task SettledAsync()
    {
        lock (SoonGate)
        {
            return _soon;
        }
    }

    /// <summary>
    /// Another sign-in. The same account hears once more of everything here, also of a connection that ended while MatCloud could not be told; of the list of another account nothing is known, and it
    /// knows nothing of this computer.
    /// </summary>
    internal static void StartAnew(bool isSameAccount)
    {
        lock (Database.Gate)
        {
            if (isSameAccount)
            {
                ServerListStore.SendOwnAgain();
            }
            else
            {
                ServerListStore.Clear();
            }

            Note();
        }
    }

    /// <summary>Compares the connections of this computer with what MatCloud has of them and notes what it has to hear. True when something is new.</summary>
    private static bool Note()
    {
        lock (Database.Gate)
        {
            var known = ServerListStore.Own().ToDictionary(server => server.Id);
            var isNew = false;
            foreach (var connection in AppStore.List())
            {
                var before = known.GetValueOrDefault(connection.Id);
                known.Remove(connection.Id);
                var entry = new ServerEntry(connection.ServerUrl, Clean(connection.ServerName), connection.CompanyId, Clean(connection.CompanyName));
                if (before is null || before.IsDeleted || before.Entry != entry)
                {
                    ServerListStore.SaveOwn(new OwnServer(connection.Id, entry, After(before?.ChangedAt), IsDeleted: false, IsPending: true));
                    isNew = true;
                }
            }

            foreach (var gone in known.Values.Where(server => !server.IsDeleted))
            {
                ServerListStore.SaveOwn(gone with { ChangedAt = After(gone.ChangedAt), IsDeleted = true, IsPending = true });
                isNew = true;
            }

            return isNew;
        }
    }

    private static async Task PushAsync(CloudClient client, Guid keyId, CancellationToken ct)
    {
        // an entry MatCloud has with a later time (the clock of this computer was ahead once) needs a second round
        for (var round = 0; round < 3; round++)
        {
            var pending = ServerListStore.Own().Where(server => server.IsPending).ToList();
            if (pending.Count == 0)
            {
                return;
            }

            foreach (var batch in pending.Chunk(SyncContract.MaxBatchSize))
            {
                var answer = await client.PushAsync([.. batch.Select(ToItem)], ct).ConfigureAwait(false);
                Keep(keyId, () => TakeResults(batch, answer.Results ?? throw new JsonException("The answer has no results.")));
            }
        }
    }

    private static void TakeResults(IReadOnlyList<OwnServer> sent, IReadOnlyList<SyncPushResult> results)
    {
        var now = ServerListStore.Own().ToDictionary(server => server.Id);
        foreach (var server in sent)
        {
            // it changed again while it was on its way: the next round sends that
            if (now.GetValueOrDefault(server.Id) != server || results.FirstOrDefault(result => result.Collection == Collection && result.Key == KeyOf(server.Id)) is not { } result)
            {
                continue;
            }

            if (!result.Applied && result.Current is { } newer)
            {
                ServerListStore.SaveOwn(server with { ChangedAt = After(newer.UpdatedAt) }); // only this computer writes this entry, so its own word counts
            }
            else if (server.IsDeleted)
            {
                ServerListStore.Delete(server.Id);
            }
            else
            {
                ServerListStore.SaveOwn(server with { IsPending = false });
            }
        }
    }

    /// <summary>Reads the whole list: it has a handful of entries, and so nothing is left of what MatCloud has not any more.</summary>
    private static async Task ReadAsync(CloudClient client, Guid keyId, CancellationToken ct)
    {
        var items = new Dictionary<string, SyncItemDto>(StringComparer.Ordinal);
        long since = 0;
        for (var page = 0; page < MostPages; page++)
        {
            var changes = await client.GetChangesAsync(since, ct).ConfigureAwait(false);
            foreach (var item in (changes.Items ?? throw new JsonException("The answer has no items.")).Where(item => item.Collection == Collection))
            {
                items[item.Key] = item;
            }

            if (!changes.HasMore || changes.Latest <= since)
            {
                break;
            }

            since = changes.Latest;
        }

        var offered = items.Values.Select(item => (Server: Read(item), item.UpdatedAt)).ToList();
        Keep(keyId, () =>
        {
            var own = AppStore.List().Select(connection => connection.Id).Concat(ServerListStore.Own().Select(server => server.Id)).ToHashSet();
            ServerListStore.ReplaceOthers(offered.Where(offer => offer.Server is not null && !own.Contains(offer.Server.Id)).Select(offer => (offer.Server!, offer.UpdatedAt)));
        });
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Stores an answer as long as the sign-in it belongs to is still the one of this computer.</summary>
    private static void Keep(Guid keyId, Action store)
    {
        lock (Database.Gate)
        {
            if (CloudService.Account?.KeyId == keyId)
            {
                store();
            }
        }
    }

    private static SyncItemDto ToItem(OwnServer server) => new()
    {
        Collection = Collection,
        Key = KeyOf(server.Id),
        Data = server.IsDeleted ? null : JsonSerializer.Serialize(server.Entry, CloudJson.Default.ServerEntry),
        UpdatedAt = server.ChangedAt,
        IsDeleted = server.IsDeleted,
    };

    /// <summary>An entry of another computer; null for one that is gone or that this program cannot read (a newer version may write others).</summary>
    private static OfferedServer? Read(SyncItemDto item)
    {
        if (item.IsDeleted || item.Data is null || !Guid.TryParse(item.Key, out var id))
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize(item.Data, CloudJson.Default.ServerEntry);
            return entry is null ? null : new OfferedServer(id, ServerAddress.Parse(entry.ServerUrl), Clean(entry.ServerName), entry.CompanyId, Clean(entry.CompanyName));
        }
        catch (Exception exception) when (exception is JsonException or BusinessException)
        {
            return null;
        }
    }

    private static string KeyOf(Guid id) => id.ToString("D");

    /// <summary>Now, and always later than <paramref name="before"/>: the newer change wins in MatCloud. In whole milliseconds, which every store keeps.</summary>
    private static DateTimeOffset After(DateTimeOffset? before)
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(AppClock.UtcNow.ToUnixTimeMilliseconds());
        return before is { } time && now <= time ? DateTimeOffset.FromUnixTimeMilliseconds(time.ToUnixTimeMilliseconds() + 1) : now;
    }

    private static string Clean(string? name)
    {
        var words = new string([.. (name ?? "").Where(c => !char.IsControl(c))]).Trim();
        return words.Length > LongestName ? words[..LongestName] : words;
    }
}
