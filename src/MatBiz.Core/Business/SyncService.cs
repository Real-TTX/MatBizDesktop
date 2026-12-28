using MatBiz.Contracts.Client;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// Keeps the cache of the open company up to date, in the background, from <see cref="Start"/> to <see cref="Stop"/>. It follows <see cref="Session"/>: whatever connection and company are open
/// there are the ones that are synced, with the very client the session has; when they change, the old sync ends and the new one opens its own cache (<see cref="SyncRun"/>). It asks every few
/// seconds (<see cref="SettingsService.SyncInterval"/>), at once after a change of one's own, and more slowly while the server is away.
/// </summary>
public static class SyncService
{
    /// <summary>How long deleting a cache waits for the sync that still has it open: it ends at once, unless the disk hangs.</summary>
    private static readonly TimeSpan EndTime = TimeSpan.FromSeconds(5);

    private static readonly Lock Gate = new();
    private static readonly List<SyncRun> Ending = [];
    private static volatile SyncRun? _run;
    private static volatile SyncStatus _status = new(SyncState.None);
    private static string _modules = "";
    private static MeDto? _tidied; // the answer whose companies were compared with the files last
    private static bool _isStarted;

    /// <summary>The state, the time of the last sync or what can be written changed (any thread).</summary>
    public static event EventHandler? StatusChanged;

    public static SyncStatus Status => _status;

    /// <summary>Records can be changed now. Pages switch their buttons off without it and show <c>OfflineNote</c>; <see cref="Records"/> refuses in any case.</summary>
    public static bool CanWrite => Status.CanWrite;

    /// <summary>
    /// A draft of this type can be saved now by this person: at the server, or without it on this computer, where it waits (<see cref="Outbox"/>). Everything else needs <see cref="CanWrite"/>.
    /// </summary>
    public static bool CanSaveDraft(string kind) => DocumentKinds.Find(kind) is { } type && Session.Can(type.WriteRight) && (CanWrite || Outbox.CanKeep(type));

    /// <summary>The bytes the cache of the open company takes on the disk.</summary>
    public static Task<long> SizeAsync() => _run is { } run ? Task.Run(() => CacheStore.SizeOf(run.ConnectionId, run.CompanyId)) : Task.FromResult(0L);

    /// <summary>From now on the open company is synced, the one of now and each that follows.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_isStarted)
            {
                return;
            }

            _isStarted = true;
            _run = null; // the sample has no sync
            Session.Changed += OnSessionChanged;
            ConnectionService.Changed += OnSessionChanged;
        }

        Follow();
        _ = Task.Run(DeleteOrphans);
    }

    /// <summary>The program ends. What was not finished comes again at the next start.</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            if (!_isStarted)
            {
                return;
            }

            _isStarted = false;
            Session.Changed -= OnSessionChanged;
            ConnectionService.Changed -= OnSessionChanged;
            EndRun();
            _status = new SyncStatus(SyncState.None);
        }

        TellPages();
    }

    /// <summary><see cref="Stop"/>, and every cache file is closed when it is done.</summary>
    public static Task StopAsync()
    {
        Stop();
        return EndedAsync(_ => true);
    }

    /// <summary>Asks the server now instead of in a few seconds. True: everything it had is here. False: nothing is open, the server was not reached or has more; <see cref="Status"/> says which.</summary>
    public static async Task<bool> SyncNowAsync(CancellationToken ct = default) =>
        _run is { } run && await run.SyncAsync(fromTheStart: false).WaitAsync(ct).ConfigureAwait(false) == SyncResult.Complete;

    /// <summary>
    /// "Cache neu aufbauen": everything of the open company comes from the server again. What is here stays until the first answer, so nothing is lost when the server does not answer; then it is
    /// a <see cref="BusinessException"/>. True: everything is here. False: a big company is still being filled, which goes on by itself.
    /// </summary>
    public static async Task<bool> RebuildAsync(CancellationToken ct = default)
    {
        var result = Status.CanRebuild && _run is { } run ? await run.SyncAsync(fromTheStart: true).WaitAsync(ct).ConfigureAwait(false) : SyncResult.NotReached;
        if (result == SyncResult.NotReached)
        {
            throw new BusinessException(T("Ohne Verbindung zum Server lässt sich der Cache nicht neu aufbauen.", "The cache can’t be rebuilt without a connection to the server."));
        }

        return result == SyncResult.Complete;
    }

    // ---------------------------------------------------------------------------------------------------------------- for the business layer

    /// <summary>The sync of the open company; null while there is none and in the moment between two companies.</summary>
    internal static SyncRun? Open => _run is { } run && Session.IsCurrent(run.Client) ? run : null;

    /// <summary>A cache is open: its kinds are fixed.</summary>
    internal static bool IsOpen => _run is not null;

    /// <summary>Deletes what is cached of a connection that was disconnected or belongs to somebody else now, as soon as nothing works with it any more.</summary>
    internal static async Task ForgetAsync(Guid connection)
    {
        try
        {
            await EndedAsync(run => run.ConnectionId == connection).WaitAsync(EndTime).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Warning("A sync did not end in time"); // the next start deletes its cache
        }

        await Task.Run(() => CacheStore.DeleteAll(connection)).ConfigureAwait(false);
    }

    internal static void TellStatus(SyncRun run, Action change)
    {
        lock (Gate)
        {
            change();
            if (run != _run)
            {
                return;
            }

            _status = run.Status;
        }

        TellPages();
    }

    internal static void TellChanged(SyncRun run, IReadOnlySet<string> types, bool isEverything)
    {
        if (run == _run)
        {
            Cache.Raise(types, isEverything);
        }
    }

    /// <summary>The pictures: a state without a server.</summary>
    internal static void ShowSample(SyncStatus status)
    {
        _status = status;
        TellPages();
    }

    /// <summary>
    /// The pictures and the self test: the records of the sample company in the lists, without a file and without a server. Nothing while the sync runs: that one follows the session itself.
    /// </summary>
    internal static void OpenSample(ServerAccess access, IEnumerable<(string Type, Guid Id, object Record)> records)
    {
        lock (Gate)
        {
            if (_isStarted || access.Company is not { } company)
            {
                return;
            }

            _run = new SyncRun(access, new CacheOwner(access.ConnectionId, company, null, ""));
            foreach (var kind in records.GroupBy(record => record.Type))
            {
                if (_run.Tables.FirstOrDefault(table => table.Key.Type == kind.Key).Value is { } table)
                {
                    table.Change([.. kind.Select(record => (record.Id, (object?)record.Record))], isFull: true);
                }
            }
        }

        Cache.Raise(new HashSet<string>(), isEverything: true);
    }

    /// <summary>The sample goes again, and with it its lists.</summary>
    internal static void CloseSample()
    {
        lock (Gate)
        {
            if (_isStarted || _run is null)
            {
                return;
            }

            _run = null;
        }

        Cache.Raise(new HashSet<string>(), isEverything: true);
    }

    // ---------------------------------------------------------------------------------------------------------------- following the session

    private static void OnSessionChanged(object? sender, EventArgs e) => Follow();

    /// <summary>Goes to where the session is by now. Quick: whoever changed the session waits for it, often the window.</summary>
    private static void Follow()
    {
        bool isOther;
        var answer = Session.Answer;
        lock (Gate)
        {
            if (!_isStarted)
            {
                return;
            }

            if (ReferenceEquals(answer?.Me, _tidied))
            {
                answer = null; // nothing new
            }
            else
            {
                _tidied = answer?.Me;
            }

            var access = Session.Access;
            var modules = string.Join(' ', Session.Me?.Modules.Select(module => module.Id) ?? []);
            isOther = modules != _modules; // other lists are shown, though no record changed
            _modules = modules;
            if (_run is null || _run.Client != access?.Client)
            {
                isOther |= _run is not null;
                EndRun();
                // the row and the key belong together; when they do not, a sign-in is just being stored and says so in a moment. A lost connection has no cache to read until the server takes its key.
                if (access is { Company: { } company } && AppStore.Find(access.ConnectionId) is { State: ConnectionState.Connected } connection && connection.KeyId == access.KeyId)
                {
                    _run = new SyncRun(access, new CacheOwner(connection.Id, company, connection.AccountId, connection.ServerUrl));
                    _run.Begin(EndedAsync(_ => true));
                }
            }

            _status = _run?.Status ?? (ConnectionService.Current is { State: not ConnectionState.Connected } lost ? new SyncStatus(SyncState.Lost, lost.Host) : new SyncStatus(SyncState.None));
        }

        if (answer is { } news)
        {
            _ = Task.Run(() => DeleteLeftAsync(news.Connection, news.Me));
        }

        if (isOther)
        {
            Cache.Raise(new HashSet<string>(), isEverything: true);
        }

        TellPages();
    }

    private static void EndRun()
    {
        Ending.RemoveAll(ended => ended.Ended.IsCompleted);
        if (_run is { } run)
        {
            _run = null;
            run.End();
            Ending.Add(run);
        }
    }

    private static Task EndedAsync(Func<SyncRun, bool> which)
    {
        lock (Gate)
        {
            return Task.WhenAll(Ending.Where(which).Select(run => run.Ended));
        }
    }

    /// <summary>The records of a company the person may not work in any more leave this computer; those of the one that was open as soon as its sync has ended.</summary>
    private static async Task DeleteLeftAsync(Guid connection, MeDto me)
    {
        try
        {
            await EndedAsync(run => run.ConnectionId == connection).ConfigureAwait(false);
            if (ReferenceEquals(Session.Answer?.Me, me)) // else a newer answer does it
            {
                CacheStore.DeleteAll(connection, me.Companies.Select(company => company.Id).ToHashSet());
            }
        }
        catch (Exception exception)
        {
            Log.Error("The cache of a company that was left was not deleted", exception); // nobody waits for this work
        }
    }

    private static void DeleteOrphans()
    {
        try
        {
            CacheStore.DeleteOrphans(ConnectionService.List);
            DocumentFiles.DeleteOpened();
            OutboxStore.DeleteLeftOver();
        }
        catch (Exception exception)
        {
            Log.Error("The caches of old connections were not deleted", exception); // nobody waits for this work
        }
    }

    /// <summary>Tells the pages. One that fails does not end the sync.</summary>
    private static void TellPages()
    {
        foreach (var page in StatusChanged?.GetInvocationList() ?? [])
        {
            try
            {
                ((EventHandler)page)(null, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                Log.Error("A page did not take the state of the sync", exception);
            }
        }
    }
}
