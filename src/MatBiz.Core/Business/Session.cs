using MatBiz.Contracts.Client;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>
/// The open connection as the pages see it: who is signed in, the company, and what the person may use there (the answer of <c>GET me</c>). Pages ask here and nowhere else. The rights, modules
/// and features hold for <see cref="Company"/>; after a change of the company everything changes at once, with one <see cref="Changed"/>.
/// <para>What was wished last counts: an answer to an older company, an older connection or an older question is dropped. A page that asks the server itself keeps the <see cref="Client"/> it
/// asked with and drops the answer when <see cref="IsCurrent"/> says no by then.</para>
/// </summary>
public static class Session
{
    /// <summary>How long the answer of <c>GET me</c> is good (<see cref="IsDue"/>).</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(15);

    private static readonly Lock Gate = new();
    private static readonly OpenConnection Nothing = new(null, null, null, 0);
    private static volatile OpenConnection _open = Nothing;
    private static long _wish;
    private static long _question;

    /// <summary>Another connection, another company or a new answer of the server (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>
    /// The answer of <c>GET me</c>; null while nothing is open and until the server answered. At a start without the server it is the last answer the cache remembers, so what is here can be read
    /// (<see cref="IsDue"/> is true then, <see cref="SyncService.Status"/> says that the server is away).
    /// </summary>
    public static MeDto? Me => _open.Me;

    /// <summary>The company the person works in; null without one.</summary>
    public static MeCompanyDto? Company => _open.Me?.Company;

    /// <summary>
    /// The client of the open connection: every call has the key and the company. Never keep it for later calls and never change it; another company has another client. Null while nothing is
    /// open and when the server does not know this computer any more.
    /// </summary>
    public static MatBizClient? Client => _open.Access?.Client;

    /// <summary>The open connection, null when there is none.</summary>
    public static Guid? ConnectionId => _open.Access?.ConnectionId;

    /// <summary>True when the server has not answered yet, or a quarter of an hour ago.</summary>
    public static bool IsDue => _open is { Access: not null } open && (open.ReadAt is not { } readAt || (AppClock.UtcNow - readAt).Duration() >= RefreshInterval);

    /// <summary>The feature of a module is on in the company (<c>documents.filing</c>).</summary>
    public static bool Has(string feature) => _open.Me?.Features.Contains(feature) == true;

    /// <summary>The person has the right in the company (<c>contacts.write</c>).</summary>
    public static bool Can(string right) => _open.Me?.Rights.Contains(right) == true;

    /// <summary>The module is on in the company and the person may use it.</summary>
    public static bool HasModule(string id) => _open.Me?.Modules.Any(module => module.Id == id) == true;

    /// <summary>True while an answer to this client still belongs to the open connection and its company.</summary>
    public static bool IsCurrent(MatBizClient client) => ReferenceEquals(client, Client);

    /// <summary>
    /// Reads <c>GET me</c> again. A key the server no longer takes makes the connection lost (<see cref="Models.ConnectionState.Lost"/>), a server that cannot be reached is a
    /// <see cref="Models.BusinessException"/> and changes nothing.
    /// </summary>
    public static Task RefreshAsync(CancellationToken ct = default) => ConnectionService.RefreshAsync(ct);

    // ---------------------------------------------------------------------------------------------------------------- for ConnectionService

    internal static ServerAccess? Access => _open.Access;

    /// <summary>What the server of the open connection said last about who is signed in; null while it is only remembered (<see cref="Begin"/>).</summary>
    internal static (Guid Connection, MeDto Me)? Answer => _open is { Access: { } access, Me: { } me, ReadAt: not null } ? (access.ConnectionId, me) : null;

    /// <summary>Who is signed in there, as long as <paramref name="client"/> is the one of the open connection.</summary>
    internal static MeDto? MeOf(MatBizClient client) => _open is { Access: { } access } open && ReferenceEquals(access.Client, client) ? open.Me : null;

    /// <summary>A person opens a connection or chooses a company: from now on every wish before this one is out of date.</summary>
    internal static long Wish()
    {
        lock (Gate)
        {
            return ++_wish;
        }
    }

    internal static bool IsWanted(long wish)
    {
        lock (Gate)
        {
            return wish == _wish;
        }
    }

    /// <summary>What a question to the server needs to be recognised when its answer comes; null while nothing is open.</summary>
    internal static Question? Ask()
    {
        lock (Gate)
        {
            return _open.Access is { } access ? new Question(access, ++_question) : null;
        }
    }

    /// <summary>
    /// Works from now on with <paramref name="access"/>, unless a newer wish came or <paramref name="store"/> says that the connection is gone. False: nothing changed.
    /// <paramref name="isRemembered"/>: <paramref name="me"/> is the answer of an earlier day (<see cref="CacheStore.ReadMe"/>); the server is still to be asked.
    /// </summary>
    internal static bool Begin(long wish, ServerAccess access, MeDto? me, Func<bool> store, bool isRemembered = false)
    {
        lock (Gate)
        {
            if (wish != _wish || !store())
            {
                return false;
            }

            _open = new OpenConnection(access, me, me is null || isRemembered ? null : AppClock.UtcNow, ++_question);
        }

        Raise();
        return true;
    }

    /// <summary>
    /// Takes the answer to a question, unless the connection, the key or the company is another one by now, a newer question was answered already, or <paramref name="store"/> says that the
    /// connection is gone. False: nothing changed.
    /// </summary>
    internal static bool Take(Question question, ServerAccess answered, MeDto me, Func<bool> store)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_open.Access, question.Access) || question.Number <= _open.Answered || !store())
            {
                return false;
            }

            _open = new OpenConnection(answered, me, AppClock.UtcNow, question.Number);
        }

        Raise();
        return true;
    }

    /// <summary>Ends the session when it matches; <paramref name="store"/> runs in any case, together with it.</summary>
    internal static void End(Func<ServerAccess, bool> matches, Action store)
    {
        lock (Gate)
        {
            store();
            if (_open.Access is not { } access || !matches(access))
            {
                return;
            }

            _wish++; // a company chosen for it is out of date as well
            _open = Nothing;
        }

        Raise();
    }

    /// <summary>
    /// The snapshots, the self test and the tests: the sample company without a server (<see cref="SampleCompany"/>). Its client gets the menu, "Heute" and the search from memory
    /// (<see cref="SampleAnswers"/>), any other call finds no network. Its records stand in the cache as if they had been synced.
    /// </summary>
    /// <param name="modules">The modules that are on; null: all of the company.</param>
    /// <param name="missing">What this server does not have (<c>home</c>).</param>
    internal static void OpenSample(IReadOnlyCollection<string>? modules = null, params string[] missing)
    {
        var connection = SampleCompany.Connection with { CheckedAt = AppClock.UtcNow };
        var access = new ServerAccess(connection.Id, connection.KeyId, connection.ServerUrl, "mbz_sample", connection.CompanyId, ServerHttp.Create(new SampleAnswers(modules, missing)));
        Lookups.Remember(connection.KeyId, SampleCompany.Id, SampleCompany.Lookups());
        Begin(Wish(), access, SampleCompany.Me(connection.CompanyId, modules), () =>
        {
            AppStore.Save(connection, "");
            return true;
        });
        SyncService.OpenSample(access, SampleCompany.Records());
    }

    /// <summary>The sample company goes again (the next picture shows the program without a server).</summary>
    internal static void CloseSample()
    {
        SyncService.CloseSample();
        End(_ => true, () => AppStore.Delete(SampleCompany.Connection.Id));
    }

    /// <summary>Between two tests.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _wish++;
            _open = Nothing;
        }

        ShellService.Reset();
        Lookups.Reset();
        SyncService.CloseSample();
    }

    private static void Raise() => Changed?.Invoke(null, EventArgs.Empty);

    internal sealed record Question(ServerAccess Access, long Number);

    private sealed record OpenConnection(ServerAccess? Access, MeDto? Me, DateTimeOffset? ReadAt, long Answered);
}
