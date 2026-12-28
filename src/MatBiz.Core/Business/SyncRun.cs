using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Shell;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>What came out of one sync.</summary>
internal enum SyncResult
{
    /// <summary>The server was not reached, or the cache failed.</summary>
    NotReached = 0,

    /// <summary>The server has more than one sync takes: the next one goes on.</summary>
    Filling = 1,

    /// <summary>Everything the server had is here.</summary>
    Complete = 2,
}

/// <summary>
/// The sync of one company with one key, from its opening to its end: the cache file, the records in memory and the loop that asks <c>GET changes</c>. It belongs to one client and never changes
/// company, so whatever comes late lands in its own cache or nowhere. All of it runs in the background; <see cref="SyncService"/> starts and ends it and tells the pages.
/// </summary>
internal sealed partial class SyncRun
{
    /// <summary>The answers one sync takes at most (2000 records each); what is left comes with the next one.</summary>
    internal const int MostAnswers = 200;

    /// <summary>The records fetched one by one in one sync: the server allows 600 calls a minute, for everything this computer does.</summary>
    internal const int MostFetched = 50;

    /// <summary>A server may ask for patience, but not for ever.</summary>
    private static readonly TimeSpan LongestPatience = TimeSpan.FromMinutes(10);

    /// <summary>How long a record that could not be fetched because of a fault of the server waits for the next try.</summary>
    private static readonly TimeSpan FaultPasses = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan LastSyncIsWritten = TimeSpan.FromMinutes(5);
    private static readonly int[] Backoff = [5, 10, 20, 40, 60];

    private readonly CacheOwner _owner;
    private readonly string _host;
    private readonly CancellationTokenSource _end = new();
    private readonly Lock _writing = new(); // the file and the lists change in the same order
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, GivenUp> _givenUp = [];
    private CacheStore? _store;
    private TaskCompletionSource<SyncResult>? _wish;
    private TaskCompletionSource? _wake;
    private bool _isWoken;
    private bool _isOver;
    private bool _isRebuildWanted;
    private volatile bool _isMeWanted;
    private MeDto? _rememberedMe;
    private volatile MenuDto? _menu;
    private MenuDto? _rememberedMenu;
    private LookupData? _rememberedLookups;
    private DateTimeOffset? _lastSync;
    private DateTimeOffset? _writtenSync;
    private bool _hasAnswered;
    private int _failures;
    private int _storeFailures;

    public SyncRun(ServerAccess access, CacheOwner owner)
    {
        (Client, DeviceKeyId, _owner, _host) = (access.Client, access.KeyId, owner, access.Host);
        Tables = CacheKinds.All.ToDictionary(kind => kind, kind => kind.NewTable());
        Status = new SyncStatus(SyncState.Syncing, _host);
    }

    public MatBizClient Client { get; }

    /// <summary>Which device key it asks with: "Neu verbinden" brings another one for the same connection.</summary>
    public Guid DeviceKeyId { get; }

    /// <summary>Whose records these are. The drafts that wait for the server lie under the same (<see cref="Outbox"/>).</summary>
    public CacheOwner Owner => _owner;

    public Guid ConnectionId => _owner.ConnectionId;

    public Guid CompanyId => _owner.CompanyId;

    /// <summary>The records in memory.</summary>
    public IReadOnlyDictionary<CacheKind, CacheTable> Tables { get; }

    public SyncStatus Status { get; private set; }

    /// <summary>The folder for the files of documents; null: nothing is kept (the cache has no file, or is not open).</summary>
    public string? Files => _store?.Files;

    /// <summary>A full answer has begun and not all of it is here, also when it broke off before this start of the program.</summary>
    private bool IsFilling => _lastSync is null && _store?.Cursor is not null;

    /// <summary>Completes, never with an error, when nothing of this sync runs any more and its file is closed.</summary>
    public Task Ended { get; private set; } = Task.CompletedTask;

    /// <summary>Starts once <paramref name="before"/> has ended: a cache file has one user.</summary>
    public void Begin(Task before) => Ended = Task.Run(() => RunAsync(before));

    /// <summary>Ends it: a call on its way is given up, an answer that comes all the same is dropped.</summary>
    public void End() => _ = EndAsync();

    /// <summary>The token is cancelled when this returns; what hangs on it ends on other threads, never on the one of the window.</summary>
    private async Task EndAsync()
    {
        try
        {
            await _end.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException exception)
        {
            Log.Error("A sync did not end cleanly", exception);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- what others ask for

    /// <summary>Asks the server at once. Without waiting for it (after a change of one's own).</summary>
    public void Wake()
    {
        lock (_gate)
        {
            _isWoken = true;
            _wake?.TrySetResult();
        }
    }

    /// <summary>The server said no to a right, a module or the key: who is signed in and what they may do is asked again.</summary>
    public void AskWhoIsSignedIn()
    {
        _isMeWanted = true;
        Wake();
    }

    /// <summary>The menu the server gave the person: the cache keeps it for a start without the server (written with the next sync).</summary>
    public void RememberMenu(MenuDto menu) => _menu = menu;


    /// <summary>Asks the server at once. <paramref name="fromTheStart"/>: the cache is filled anew; one that is just being filled goes on instead of starting again.</summary>
    public Task<SyncResult> SyncAsync(bool fromTheStart)
    {
        lock (_gate)
        {
            if (_isOver || _end.IsCancellationRequested)
            {
                return Task.FromResult(SyncResult.NotReached);
            }

            _isRebuildWanted |= fromTheStart && !IsFilling;
            _wish ??= new TaskCompletionSource<SyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _isWoken = true;
            _wake?.TrySetResult();
            return _wish.Task;
        }
    }

    /// <summary>
    /// Takes a record the server answered to a change or a conflict; returns it as its DTO, null when this client cannot read it. It is in the cache at once, unless the company was left meanwhile
    /// or a newer one is there.
    /// </summary>
    public T? Take<T>(CacheKind<T> kind, Guid id, JsonElement record)
        where T : class
    {
        var json = record.GetRawText();
        var read = kind.Read(json) as T;
        if (IdOf(record) == id && RevisionOf(record) is { } revision)
        {
            EditOwn(() => _store is { } store ? Put(store, kind, id, revision, json, read, isOwnChange: true) : []);
        }

        return read;
    }

    /// <summary>
    /// A record the server does not have (any more), whatever the stream said. It stays away until the server has a newer state of it than the one here and the one that was
    /// <paramref name="seen"/> (0: none).
    /// </summary>
    public void Remove(CacheKind kind, Guid id, long seen) => EditOwn(() =>
    {
        var row = kind.Row is { } rows ? _store?.RevisionOf(rows.Kind.Type, id) ?? 0 : 0;
        var revision = Math.Max(Math.Max(_store?.RevisionOf(kind.Type, id) ?? 0, row), seen);
        return revision > 0 && _store is { } store ? Drop(store, kind, id, revision) : [];
    });

    /// <summary>Puts a record into the file, and the row of it (<see cref="CacheKind.Row"/>).</summary>
    private List<CacheEdit> Put(CacheStore store, CacheKind kind, Guid id, long revision, string json, object? record, bool isOwnChange)
    {
        if (!store.Take(kind.Module, kind.Type, id, revision, json, isOwnChange))
        {
            return [];
        }

        var edits = new List<CacheEdit> { new(kind.Type, id, json) };
        if (record is not null && kind.Row is { } row && row.Of(record, Tables[row.Kind], id) is { } made
            && store.Take(row.Kind.Module, row.Kind.Type, id, made.Revision, made.Json, isOwnChange))
        {
            edits.Add(new CacheEdit(row.Kind.Type, id, made.Json));
        }

        return edits;
    }

    /// <summary>Takes a record out of the file, and the row of it.</summary>
    private static List<CacheEdit> Drop(CacheStore store, CacheKind kind, Guid id, long revision) =>
        [.. new[] { kind, kind.Row?.Kind }.OfType<CacheKind>().Where(gone => store.Remove(gone.Module, gone.Type, id, revision)).Select(gone => new CacheEdit(gone.Type, id, null))];

    public static Guid? IdOf(JsonElement record) =>
        record.ValueKind == JsonValueKind.Object && record.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var value) ? value : null;

    public static long? RevisionOf(JsonElement record) =>
        record.ValueKind == JsonValueKind.Object && record.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var value) ? value : null;

    /// <summary>The server has the change; a cache that does not take it is no reason to say that it failed. The sync finds out what is wrong with it.</summary>
    private void EditOwn(Func<IReadOnlyList<CacheEdit>> change)
    {
        try
        {
            Edit(change);
        }
        catch (CacheStoreException exception)
        {
            Log.Warning($"The cache did not take a change of this computer: {exception.Message}");
        }
    }

    private void Edit(Func<IReadOnlyList<CacheEdit>> change)
    {
        IReadOnlyList<CacheEdit> edits;
        lock (_writing)
        {
            edits = change();
            Show(edits, isFull: false);
        }

        Tell(edits, isFull: false);
    }

    // ---------------------------------------------------------------------------------------------------------------- the loop

    private async Task RunAsync(Task before)
    {
        var ct = _end.Token;
        try
        {
            await before.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            while (true)
            {
                TaskCompletionSource<SyncResult>? wish;
                lock (_gate)
                {
                    (wish, _wish, _isWoken) = (_wish, null, false);
                }

                var result = SyncResult.NotReached;
                TimeSpan pause;
                try
                {
                    (result, pause) = await TryAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    wish?.TrySetResult(result);
                }

                await PauseAsync(pause, ct).ConfigureAwait(false);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // the company or the connection was left, or the program ends
        }
        catch (Exception exception)
        {
            Log.Error("The sync ended", exception);
            SetStatus(SyncState.Offline); // nothing comes any more: the pages must not say that it does
        }
        finally
        {
            Close();
        }
    }

    /// <summary>One sync, and how long to wait for the next one. Nothing but the end of the run comes out of it as an exception.</summary>
    private async Task<(SyncResult Result, TimeSpan Pause)> TryAsync(CancellationToken ct)
    {
        var retryAfter = ServerHttp.WatchRetryAfter();
        try
        {
            if (_store is null)
            {
                Open();
            }

            var result = await SyncOnceAsync(ct).ConfigureAwait(false);
            (_failures, _storeFailures) = (0, 0);
            return (result, Longer(SettingsService.SyncInterval, retryAfter.Time));
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct); // the end of the run says nothing about the server
        }
        catch (CacheStoreException exception)
        {
            Replace(exception);
            return (SyncResult.NotReached, TimeSpan.FromSeconds(Backoff[0]));
        }
        catch (Exception exception)
        {
            await FailAsync(exception, ct).ConfigureAwait(false);
            return (SyncResult.NotReached, Longer(TimeSpan.FromSeconds(Backoff[Math.Min(_failures, Backoff.Length) - 1]), retryAfter.Time));
        }
    }

    private static TimeSpan Longer(TimeSpan pause, TimeSpan? asked) => asked is { } time && time > pause ? time < LongestPatience ? time : LongestPatience : pause;

    private async Task FailAsync(Exception exception, CancellationToken ct)
    {
        if (++_failures == 1)
        {
            if (ApiErrors.IsServerFault(exception))
            {
                Log.Info($"No sync with {_host}: {ApiErrors.Kind(exception)}");
            }
            else
            {
                Log.Error("The sync failed", exception);
            }
        }

        if (exception is MatBizApiException { Status: 401 } or MatBizApiException { Code: ApiCodes.CompanyForbidden or ApiCodes.ModuleOff })
        {
            // the key is no good any more, or the person works in another company: me says so, and the session goes on from there (which ends this run)
            await ReadMeAsync(ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        SetStatus(SyncState.Offline, isCacheBroken: !ApiErrors.IsServerFault(exception));
    }

    private async Task<SyncResult> SyncOnceAsync(CancellationToken ct)
    {
        var store = _store!;
        bool fromTheStart;
        lock (_gate)
        {
            (fromTheStart, _isRebuildWanted) = (_isRebuildWanted, false);
        }

        RememberMe(store);
        var wasAway = _failures > 0;
        var beginnings = 0;
        var cursor = fromTheStart ? null : store.Cursor;
        for (var answers = 1; ; answers++)
        {
            var asked = store.Ask();
            var answer = await AskAsync(store, cursor, ct).ConfigureAwait(false);
            if (answer.Cursor is null || answer.Changes is null)
            {
                throw new JsonException("The answer is none of GET changes.");
            }

            ct.ThrowIfCancellationRequested();
            if (!Session.IsCurrent(Client))
            {
                return SyncResult.NotReached; // the company was left while the answer was on its way: this run ends in a moment
            }

            var isFull = answer.Full || cursor is null;
            if (isFull)
            {
                _givenUp.Clear();
                _listsFailedAt = null;
                _isMeWanted = true; // rights or modules may be others; nobody says it again, also not after a rebuild
                if (cursor is not null && ++beginnings > 2)
                {
                    throw new JsonException("The server starts again and again.");
                }
            }

            _hasAnswered = true;
            if (isFull || answer.Changes.Count > 0 || answer.Cursor != cursor)
            {
                Apply(store, answer, isFull, asked);
            }

            if (!answer.HasMore || answer.Cursor == cursor) // a cursor that stands still would go on for ever
            {
                break;
            }

            cursor = answer.Cursor;
            SetStatus(SyncState.Syncing);
            if (answers == MostAnswers)
            {
                return SyncResult.Filling;
            }
        }

        if (_isMeWanted)
        {
            // the server began anew, so rights or modules may be others: which documents are looked up hangs on them, and what a list does not have counts as none of this client's from then on
            await ReadMeAsync(ct).ConfigureAwait(false);
            RememberMe(store);
            if (!Session.IsCurrent(Client))
            {
                return SyncResult.NotReached;
            }
        }

        await FetchDocumentsAsync(store, ct).ConfigureAwait(false); // before it is told that everything is here: a list of invoices without its rows is not
        if (!Session.IsCurrent(Client))
        {
            return SyncResult.NotReached;
        }

        ForgetOldFiles(store, isAfterFull: _lastSync is null);
        _lastSync = AppClock.UtcNow;
        if (_writtenSync is not { } written || (_lastSync.Value - written).Duration() >= LastSyncIsWritten)
        {
            store.SetSynced(_lastSync.Value);
            _writtenSync = _lastSync;
        }

        SetStatus(SyncState.Online);
        if (_isMeWanted || (wasAway && Session.IsDue))
        {
            await ReadMeAsync(ct).ConfigureAwait(false);
            RememberMe(store);
        }

        await Outbox.ReplayAsync(this, ct).ConfigureAwait(false); // now what waits meets the state of now
        await FetchMissingAsync(store, ct).ConfigureAwait(false);
        return SyncResult.Complete;
    }

    private async Task<ChangesDto> AskAsync(CacheStore store, string? cursor, CancellationToken ct)
    {
        try
        {
            return await Client.ChangesAsync(cursor, ct).ConfigureAwait(false);
        }
        catch (MatBizApiException exception) when (cursor is not null && exception.Status is 400 or 414 or 422)
        {
            store.ForgetCursor(); // the server cannot even read it: from the beginning
            return await Client.ChangesAsync(null, ct).ConfigureAwait(false);
        }
    }

    private void Apply(CacheStore store, ChangesDto answer, bool isFull, long asked)
    {
        IReadOnlyList<CacheEdit> edits;
        lock (_writing)
        {
            edits = store.Apply(WithStock(store, WithDocuments(answer.Changes)), answer.Cursor, isFull, asked);
            if (isFull)
            {
                (_lastSync, _writtenSync) = (null, null); // what was complete is gone, and the rest of the answer may never come
            }

            Show(edits, isFull);
        }

        Tell(edits, isFull);
    }

    /// <summary>
    /// The records the server only named (their kind has no reader in the stream): one after the other from their modules. What cannot be fetched now stays marked in the file, so nothing is lost
    /// when the program ends in the middle.
    /// </summary>
    private async Task FetchMissingAsync(CacheStore store, CancellationToken ct)
    {
        var kinds = Tables.Keys.ToDictionary(kind => kind.Type);
        foreach (var missing in store.Missing(kinds.Keys.ToHashSet()).Where(missing => !IsGivenUp(missing)).Take(MostFetched))
        {
            try
            {
                var record = await Client.GetAsync(kinds[missing.Type].Paths.Record(missing.Id), MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
                if (!Session.IsCurrent(Client))
                {
                    return;
                }

                if (record.ValueKind != JsonValueKind.Object)
                {
                    _givenUp[missing.Id] = new GivenUp(missing.Revision, FaultAt: null);
                    continue;
                }

                var (json, revision) = (record.GetRawText(), Math.Max(missing.Revision, RevisionOf(record) ?? 0));
                Edit(() => store.Take(missing.Module, missing.Type, missing.Id, revision, json, isOwnChange: false) ? [new CacheEdit(missing.Type, missing.Id, json)] : []);
            }
            catch (MatBizApiException exception) when (exception is { Status: 404, Code: ApiCodes.NotFound })
            {
                Edit(() => store.Remove(missing.Module, missing.Type, missing.Id, missing.Revision) ? [new CacheEdit(missing.Type, missing.Id, null)] : []);
            }
            catch (MatBizApiException exception) when (exception.Status == 429)
            {
                return; // the stream itself was answered: the rest has time
            }
            catch (MatBizApiException exception) when (exception.Status is not (401 or 502 or 503 or 504))
            {
                _givenUp[missing.Id] = new GivenUp(missing.Revision, exception.Status is 408 or >= 500 ? AppClock.UtcNow : null); // this one record: the others are not to wait for it
                Log.Info($"A record of {missing.Type} could not be fetched: {ApiErrors.Kind(exception)}");
            }
        }
    }

    /// <summary>The server did not give this state of the record: asking every few seconds would not help. A newer state is another question, and a fault goes by.</summary>
    private bool IsGivenUp(MissingRecord missing) => _givenUp.TryGetValue(missing.Id, out var given) && missing.Revision <= given.Revision
        && (given.FaultAt is not { } faultAt || (AppClock.UtcNow - faultAt).Duration() < FaultPasses);

    /// <summary>Asks who is signed in; what follows from it (another company, no key any more) the session does. Without an answer the next sync asks again.</summary>
    private async Task ReadMeAsync(CancellationToken ct)
    {
        _isMeWanted = false; // first: whoever wants it from now on wants it once more
        try
        {
            await Session.RefreshAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            _isMeWanted = true;
            Log.Info($"Who is signed in could not be asked: {(exception is BusinessException ? exception.Message : ApiErrors.Kind(exception))}"); // the records go on without it
        }
    }

    private void RememberMe(CacheStore store)
    {
        if (Session.MeOf(Client) is { } me && !ReferenceEquals(me, _rememberedMe) && me.Company?.Id == CompanyId)
        {
            store.SetMe(me);
            _rememberedMe = me;
        }

        if (_menu is { } menu && !ReferenceEquals(menu, _rememberedMenu))
        {
            store.SetMenu(menu);
            _rememberedMenu = menu;
        }

        // asked here and not told from there: the lists may have come before this cache was open
        if (Lookups.Of(Client) is { } lookups && !ReferenceEquals(lookups, _rememberedLookups))
        {
            store.SetLookups(lookups);
            _rememberedLookups = lookups;
        }
    }

    /// <summary>Waits, but no longer than until somebody wants a sync.</summary>
    private async Task PauseAsync(TimeSpan time, CancellationToken ct)
    {
        Task wake;
        lock (_gate)
        {
            if (_isWoken)
            {
                return;
            }

            _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wake = _wake.Task;
        }

        using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pause = Pause.WaitAsync(time, over.Token);
        await Task.WhenAny(pause, wake).ConfigureAwait(false);
        await over.CancelAsync().ConfigureAwait(false);
        await pause.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        ct.ThrowIfCancellationRequested();
    }

    // ---------------------------------------------------------------------------------------------------------------- the file and the lists

    /// <summary>Opens the file and reads the lists from it. When that fails, the next sync tries it again; "Cache neu aufbauen" starts with an empty file.</summary>
    private void Open()
    {
        bool isRebuild;
        lock (_gate)
        {
            isRebuild = _isRebuildWanted;
        }

        lock (_writing)
        {
            var store = CacheStore.Open(_owner, discard: isRebuild);
            try
            {
                foreach (var (kind, table) in Tables)
                {
                    table.Change([.. store.All(kind.Type).Select(record => (record.Id, kind.Read(record.Json!)))], isFull: true);
                }

                (_store, _lastSync, _writtenSync) = (store, store.LastSync, store.LastSync);
            }
            catch (CacheStoreException exception)
            {
                store.Dispose();
                Replace(exception);
            }
            catch
            {
                store.Dispose();
                throw;
            }
        }

        SetStatus(SyncState.Syncing);
        Tell([], isFull: true);
    }

    /// <summary>
    /// The file failed in the middle of the work. A damaged one is made anew; when that does not help, or the disk is full or locked, the cache lives in memory. The lists stay as they are until the
    /// server has sent everything again.
    /// </summary>
    private void Replace(CacheStoreException exception)
    {
        Log.Warning($"The cache is filled again: {exception.Message}");
        _givenUp.Clear();
        lock (_writing)
        {
            _store?.Dispose();
            _store = null;
            _store = CacheStore.Open(_owner, discard: true, inMemory: !exception.IsBroken || ++_storeFailures > 1);
            (_rememberedMe, _rememberedMenu, _rememberedLookups, _writtenSync) = (null, null, null, null);
        }
    }

    private void Close()
    {
        lock (_writing)
        {
            try
            {
                if (_store is { Cursor: not null } && _lastSync is { } synced && synced != _writtenSync)
                {
                    _store.SetSynced(synced);
                }
            }
            catch (CacheStoreException exception)
            {
                Log.Warning($"The cache was not closed properly: {exception.Message}");
            }

            _store?.Dispose();
            _store = null;
        }

        lock (_gate)
        {
            _isOver = true;
            _wish?.TrySetResult(SyncResult.NotReached);
            _wish = null;
        }
    }

    /// <summary>Brings the lists to where the file is.</summary>
    private void Show(IReadOnlyList<CacheEdit> edits, bool isFull)
    {
        var byType = edits.ToLookup(edit => edit.Type);
        foreach (var (kind, table) in Tables)
        {
            if (isFull || byType.Contains(kind.Type))
            {
                table.Change([.. byType[kind.Type].Select(edit => (edit.Id, edit.Json is null ? null : kind.Read(edit.Json)))], isFull);
            }
        }
    }

    private void Tell(IReadOnlyList<CacheEdit> edits, bool isFull)
    {
        if (isFull || edits.Count > 0)
        {
            SyncService.TellChanged(this, edits.Select(edit => edit.Type).ToHashSet(), isFull);
        }
    }

    private void SetStatus(SyncState state, bool isCacheBroken = false) => SyncService.TellStatus(this, () =>
        Status = new SyncStatus(state, _host, _lastSync, CanWrite: state == SyncState.Online || (state == SyncState.Syncing && _hasAnswered))
        {
            IsFilling = IsFilling, IsCacheBroken = isCacheBroken,
        });

    /// <summary>A state of a record that could not be fetched. <paramref name="FaultAt"/>: when the server had a fault; null: it said no.</summary>
    private sealed record GivenUp(long Revision, DateTimeOffset? FaultAt);
}
