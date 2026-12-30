using System.Text.Json;
using MatDesktop;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Devices;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Business;

/// <summary>
/// The connections of this computer to MatBiz servers: sign in (in the browser, MatDesktop's <see cref="MatDeviceClient"/>), check, open, choose the company, disconnect. Everything else goes
/// through the client of the open connection (<see cref="Session"/>). An error a person can do something about is a <see cref="BusinessException"/> at <see cref="AddressField"/>, in a sentence
/// of MatBiz, never one of the server. Several connections are possible, exactly one is open.
/// </summary>
public static class ConnectionService
{
    /// <summary>The field every error of a server belongs to.</summary>
    public const string AddressField = nameof(Connection.ServerUrl);

    private const string KeyPrefix = "mbz_";
    private const int LongestKey = 200;

    /// <summary>How long signing this computer off may take: the person waits for it.</summary>
    private static readonly TimeSpan SignOffTime = TimeSpan.FromSeconds(10);

    /// <summary>A connection came, went or changed (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>Every connection, the oldest first.</summary>
    public static IReadOnlyList<Connection> List() => AppStore.List();

    /// <summary>The open connection, null without any.</summary>
    public static Connection? Current => AppStore.List().FirstOrDefault(connection => connection.IsOpen);

    public static Connection? Find(Guid id) => AppStore.Find(id);

    // ---------------------------------------------------------------------------------------------------------------- sign in

    /// <summary>
    /// Connects to a server: <paramref name="progress"/> gets the code to show, <paramref name="openBrowser"/> the page of the server (both on the thread this was called on), and once the
    /// person allowed this computer there, the connection is stored and open. Null when it was cancelled. The account of a connection that is there already takes its place.
    /// </summary>
    public static Task<Connection?> ConnectAsync(string serverUrl, Action<string> openBrowser, IProgress<MatDeviceStart>? progress = null, CancellationToken ct = default) =>
        SignInAsync(null, serverUrl, openBrowser, progress, null, ct);

    /// <summary>
    /// Signs in again for a connection, at its server or at another one. Until that has worked everything stays as it is; then the new key takes the place of the old one. The company stays
    /// when the account is still the same one; with another account or server nothing of the old one is kept, and its key is signed off.
    /// </summary>
    /// <param name="id">The connection.</param>
    /// <param name="serverUrl">The address of the server.</param>
    /// <param name="openBrowser">Opens the page of the server.</param>
    /// <param name="progress">Gets the code to show.</param>
    /// <param name="mayDiscard">
    /// Drafts of the old account still wait (<see cref="Outbox"/>) and would be deleted: whether that may be, asked on any thread with their number. Without a yes everything stays as it is.
    /// </param>
    /// <param name="ct">Ends the sign-in.</param>
    public static Task<Connection?> ReconnectAsync(Guid id, string serverUrl, Action<string> openBrowser, IProgress<MatDeviceStart>? progress = null, Func<int, Task<bool>>? mayDiscard = null,
        CancellationToken ct = default) => SignInAsync(id, serverUrl, openBrowser, progress, mayDiscard, ct);

    private static async Task<Connection?> SignInAsync(Guid? id, string serverUrl, Action<string> openBrowser, IProgress<MatDeviceStart>? progress, Func<int, Task<bool>>? mayDiscard, CancellationToken ct)
    {
        var server = ServerAddress.Parse(serverUrl);
        MatDeviceSignInResult result;
        using (var device = new MatDeviceClient(new MatDeviceClientOptions(server, DeviceClients.Desktop, MatDeviceClient.DefaultDeviceName(AppInfo.ProductName))
               {
                   UserAgent = ServerHttp.UserAgent,
                   Handler = ServerHttp.HandlerForTests,
                   Delay = ServerHttp.DelayForTests,
               }))
        {
            result = await device.SignInAsync(openBrowser, progress, ct).ConfigureAwait(false);
        }

        if (result.Outcome == MatDeviceOutcome.Cancelled)
        {
            return null;
        }

        if (result.Outcome != MatDeviceOutcome.SignedIn)
        {
            Log.Info($"Sign-in at {server}: {result.Outcome} ({result.Detail})");
            if (result.Outcome == MatDeviceOutcome.NotSupported && id is { } known && AppStore.Find(known) is { State: ConnectionState.Lost } lost && lost.ServerUrl == server)
            {
                AppStore.SetState(lost.Id, lost.KeyId, ConnectionState.Refused);
                Raise();
            }

            throw new BusinessException(Sentence(result.Outcome), AddressField);
        }

        if (!IsKey(result.Token))
        {
            Log.Warning($"Sign-in at {server}: the answer has no key of MatBiz");
            throw new BusinessException(T("Der Server hat keinen gültigen Schlüssel geschickt.", "The server sent no valid key."), AddressField);
        }

        var access = new ServerAccess(id ?? Guid.NewGuid(), Guid.NewGuid(), server, result.Token!, company: null);
        try
        {
            return await Task.Run(() => TakeKeyAsync(id, server, access, result.Token!, mayDiscard, ct), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsServerFault(exception) || exception is InvalidOperationException or SqliteException or IOException or UnauthorizedAccessException)
        {
            // the server gave the key out once: nobody keeps it, so it ends there too
            await SignOffAsync(access).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                return null;
            }

            if (IsServerFault(exception))
            {
                throw Told(exception, server);
            }

            Log.Warning($"The connection to {server} could not be stored: {exception.GetType().Name}");
            throw new BusinessException(T("Die Verbindung lässt sich auf diesem Computer nicht speichern.", "The connection can’t be saved on this computer."), AddressField);
        }
    }

    /// <summary>The person allowed this computer: who it is, which company, and then the key and the row in one go.</summary>
    private static async Task<Connection?> TakeKeyAsync(Guid? id, string server, ServerAccess access, string key, Func<int, Task<bool>>? mayDiscard, CancellationToken ct)
    {
        var me = await access.Client.MeAsync(ct).ConfigureAwait(false);
        var before = id is { } known ? AppStore.Find(known) : AppStore.List().FirstOrDefault(IsSameAccount);
        var companyBefore = before is not null && IsSameAccount(before) ? before.CompanyId : null;
        (var now, me) = await InCompanyAsync(access.For(before?.Id), me, companyBefore, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (id is not null && AppStore.Find(id.Value) is null)
        {
            await SignOffAsync(access, CancellationToken.None).ConfigureAwait(false); // disconnected meanwhile: nobody waits for this key
            return null;
        }

        if (before is not null && !IsSameAccount(before) && Outbox.CountOf(before.Id) is var (count, isUnclear) && (count > 0 || isUnclear) && (mayDiscard is null || !await mayDiscard(count).ConfigureAwait(false)))
        {
            await SignOffAsync(access, CancellationToken.None).ConfigureAwait(false); // the key the server gave out is not used
            throw new BusinessException(T("Es bleibt beim bisherigen Konto, dort warten noch Entwürfe.", "The account stays as it was, drafts are still waiting there."), AddressField);
        }

        // the server has one device per account, program and computer: another connection to the same account has a dead key by now
        var twins = AppStore.List().Where(other => other.Id != now.ConnectionId && IsSameAccount(other)).ToList();
        var other = before is not null && !IsSameAccount(before) ? Load(before) : null;
        var connection = new Connection
        {
            Id = now.ConnectionId,
            ServerUrl = server,
            ServerName = me.Server.Name,
            AccountName = me.Person?.Email ?? "",
            AccountId = me.Person?.Id,
            CompanyId = now.Company,
            CompanyName = me.Company?.Name ?? "",
            State = ConnectionState.Connected,
            CheckedAt = AppClock.UtcNow,
            IsOpen = before is not { IsOpen: false } || twins.Exists(twin => twin.IsOpen) || Current is null,
            KeyId = now.KeyId,
        };

        var protectedKey = DeviceKeys.Save(connection.KeyId, key);
        bool Store()
        {
            AppStore.Save(connection, protectedKey, twins.Select(twin => twin.Id));
            return true;
        }

        try
        {
            // a wish that comes in this very moment opens something else: the connection is stored all the same
            if (!connection.IsOpen || !Session.Begin(Session.Wish(), now, me, Store))
            {
                Store();
            }
        }
        catch
        {
            DeviceKeys.Delete(connection.KeyId);
            throw;
        }

        foreach (var old in new[] { before }.Concat(twins).OfType<Connection>()) // the one of before first: what waits in a twin takes its place
        {
            DeviceKeys.Delete(old.KeyId);
            if (!IsSameAccount(old) || old.Id != connection.Id)
            {
                await SyncService.ForgetAsync(old.Id).ConfigureAwait(false); // another account has other rights, another server other records
                await (IsSameAccount(old) ? Outbox.MoveAsync(old.Id, connection.Id) : Outbox.ForgetAsync(old.Id)).ConfigureAwait(false);
            }
        }

        Log.Info($"Connected to {server}");
        Raise();
        if (other is not null)
        {
            await SignOffAsync(other).ConfigureAwait(false);
        }

        return connection;

        bool IsSameAccount(Connection candidate) => candidate.ServerUrl == server && candidate.AccountId is not null && candidate.AccountId == me.Person?.Id;
    }

    // ---------------------------------------------------------------------------------------------------------------- check, open, choose the company

    /// <summary>"Prüfen": asks the server who is signed in and returns the connection as it is now. A server that cannot be reached is a <see cref="BusinessException"/>.</summary>
    public static async Task<Connection> CheckAsync(Guid id, CancellationToken ct = default)
    {
        var connection = AppStore.Find(id) ?? throw Gone();
        if (Session.ConnectionId == id)
        {
            await RefreshAsync(ct).ConfigureAwait(false);
        }
        else if (connection.IsOpen)
        {
            await OpenAsync(id, ct).ConfigureAwait(false);
        }
        else if (await Task.Run(() => Load(connection), ct).ConfigureAwait(false) is { } access)
        {
            try
            {
                var me = await access.In(null).Client.MeAsync(ct).ConfigureAwait(false);
                AppStore.SetChecked(id, access.KeyId, me.Server.Name, me.Person?.Email ?? "");
                Raise();
            }
            catch (Exception exception) when (IsServerFault(exception) && !ct.IsCancellationRequested)
            {
                LoseOrThrow(exception, connection.ServerUrl, access.KeyId, id);
            }
        }
        else
        {
            Lose(id, connection.KeyId);
        }

        return AppStore.Find(id) ?? throw Gone();
    }

    /// <summary>
    /// Works with this connection from now on and reads who is signed in there. The connection is open even when the server cannot be reached (a <see cref="BusinessException"/>); then what the
    /// cache has can be read, unless the server had signed this computer off.
    /// </summary>
    public static async Task OpenAsync(Guid id, CancellationToken ct = default)
    {
        var wish = Session.Wish();
        var connection = AppStore.Find(id) ?? throw Gone();
        // after the server signed this computer off, nothing is shown until it takes the key again
        var (access, me) = await Task.Run(() => (Load(connection), connection.State == ConnectionState.Connected ? Remembered(connection, connection.CompanyId) : null), ct).ConfigureAwait(false);
        if (access is null)
        {
            // the key is gone from this computer: signing in again is the way
            if (Session.IsWanted(wish))
            {
                Session.End(_ => true, () => AppStore.SetOpen(id));
                Lose(id, connection.KeyId);
                Raise();
            }

            return;
        }

        if (Session.Begin(wish, access, me, () => AppStore.SetOpen(id), isRemembered: true))
        {
            Raise();
            await RefreshAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>At the start of the program: the connection that was open. A server that cannot be reached is no error here, it is asked again (<see cref="Session.IsDue"/>).</summary>
    public static async Task OpenLastAsync()
    {
        if (Current is { } connection)
        {
            await QuietlyAsync(() => OpenAsync(connection.Id)).ConfigureAwait(false);
        }
    }

    /// <summary>Work in the background nobody waits for: a server that cannot be reached goes into the log.</summary>
    public static async Task QuietlyAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (BusinessException exception)
        {
            Log.Info($"In the background: {exception.Message}");
        }
    }

    /// <summary>
    /// Works in another company of the open connection. The old company stays until the server answered for the new one, then everything changes at once; what was chosen last counts. When the
    /// person may not work there any more, it is the first company the server names. Without the server it is what the cache has of the company; when it has nothing, the old one stays.
    /// </summary>
    public static async Task ChooseCompanyAsync(Guid companyId, CancellationToken ct = default)
    {
        var wish = Session.Wish(); // first: choosing the company of now takes back the choice before
        if (Session.Access is not { } access || Session.Me?.Companies.Any(company => company.Id == companyId) != true)
        {
            throw new BusinessException(T("Diese Firma gibt es nicht mehr.", "This company no longer exists."));
        }

        if (access.Company == companyId)
        {
            return;
        }

        try
        {
            var (now, me) = await ReadMeAsync(access.In(companyId), ct).ConfigureAwait(false);
            if (Session.Begin(wish, now, me, () => AppStore.SetCompany(now.ConnectionId, now.KeyId, now.Company, me.Company?.Name ?? "")))
            {
                Raise();
            }
        }
        catch (Exception exception) when (IsServerFault(exception) && !ct.IsCancellationRequested)
        {
            if (!Session.IsWanted(wish) || AppStore.Find(access.ConnectionId) is not { } connection)
            {
                return;
            }

            // without the server a company that was open here before can still be read
            if (!IsNo(exception) && await Task.Run(() => Remembered(connection, companyId), CancellationToken.None).ConfigureAwait(false) is { } me)
            {
                if (Session.Begin(wish, access.In(companyId), me, () => AppStore.SetCompany(access.ConnectionId, access.KeyId, companyId, me.Company?.Name ?? ""), isRemembered: true))
                {
                    Raise();
                }

                return;
            }

            LoseOrThrow(exception, connection.ServerUrl, access.KeyId, access.ConnectionId);
        }
    }

    internal static async Task RefreshAsync(CancellationToken ct)
    {
        if (Session.Ask() is not { } question)
        {
            return;
        }

        var asked = question.Access;
        try
        {
            var (now, me) = await ReadMeAsync(asked, ct).ConfigureAwait(false);
            var isTaken = Session.Take(question, now, me, () => AppStore.SetChecked(now.ConnectionId, now.KeyId, me.Server.Name, me.Person?.Email ?? "")
                && (now.Company == AppStore.Find(now.ConnectionId)?.CompanyId || AppStore.SetCompany(now.ConnectionId, now.KeyId, now.Company, me.Company?.Name ?? "")));
            if (isTaken)
            {
                Raise();
            }
        }
        catch (Exception exception) when (IsServerFault(exception) && !ct.IsCancellationRequested)
        {
            // the answer to a connection, a key or a company of before says nothing about the one of now
            if (ReferenceEquals(Session.Access, asked) && AppStore.Find(asked.ConnectionId) is { } connection)
            {
                LoseOrThrow(exception, connection.ServerUrl, asked.KeyId, asked.ConnectionId);
            }
        }
    }

    /// <summary>
    /// Reads <c>GET me</c> for the company of <paramref name="access"/> and returns the access whose company the answer is about: rights, modules and features hold for that one only. A company
    /// the person may no longer work in gives way to the first of those the server names.
    /// </summary>
    private static async Task<(ServerAccess Access, MeDto Me)> ReadMeAsync(ServerAccess access, CancellationToken ct)
    {
        try
        {
            return await InCompanyAsync(access, await access.Client.MeAsync(ct).ConfigureAwait(false), access.Company, ct).ConfigureAwait(false);
        }
        catch (MatBizApiException exception) when (exception.Code == ApiCodes.CompanyForbidden && access.Company is not null)
        {
            var any = access.In(null);
            var me = await any.Client.MeAsync(ct).ConfigureAwait(false);
            return await InCompanyAsync(any, me, me.Companies.FirstOrDefault()?.Id, ct).ConfigureAwait(false);
        }
    }

    private static async Task<(ServerAccess Access, MeDto Me)> InCompanyAsync(ServerAccess access, MeDto me, Guid? wanted, CancellationToken ct)
    {
        var company = me.Companies.Any(choice => choice.Id == wanted) ? wanted : me.Company?.Id ?? me.Companies.FirstOrDefault()?.Id;
        access = access.In(company);
        return (access, me.Company?.Id == company ? me : await access.Client.MeAsync(ct).ConfigureAwait(false));
    }

    // ---------------------------------------------------------------------------------------------------------------- disconnect

    /// <summary>
    /// "Trennen": signs this computer off at the server, then removes the key, the connection and its cache here; the data at the server stays. False (and nothing is removed) when the server did not
    /// confirm it: then the person decides whether to disconnect <paramref name="onlyHere"/>. A server that does not take the key any more has disconnected this computer already. When the open
    /// connection goes, the oldest of the others opens.
    /// </summary>
    /// <param name="id">The connection.</param>
    /// <param name="onlyHere">Whether the server confirms it does not matter.</param>
    /// <param name="discardsDrafts">The person knows that drafts still wait (<see cref="Outbox"/>) and lets them go. Without it the connection stays while there are any.</param>
    /// <param name="ct">Ends the waiting.</param>
    /// <exception cref="BusinessException">Drafts still wait.</exception>
    public static async Task<bool> DisconnectAsync(Guid id, bool onlyHere = false, bool discardsDrafts = false, CancellationToken ct = default)
    {
        if (AppStore.Find(id) is not { } connection)
        {
            return true;
        }

        if (!discardsDrafts && await Task.Run(() => Outbox.CountOf(id), ct).ConfigureAwait(false) is not (0, false))
        {
            throw new BusinessException(T("Hier warten noch Entwürfe, die nicht am Server sind.", "Drafts that are not at the server are still waiting here."));
        }

        if (!onlyHere)
        {
            var access = await Task.Run(() => Load(connection), ct).ConfigureAwait(false);
            var isSignedOff = access is not null && await SignOffAsync(access, ct).ConfigureAwait(false);
            if (!isSignedOff && connection.State == ConnectionState.Connected)
            {
                return false;
            }
        }

        // the row as it is now: a sign-in may have given it another key meanwhile
        connection = AppStore.Find(id) ?? connection;
        Session.End(access => access.ConnectionId == id, () => AppStore.Delete(id));
        await Outbox.ForgetAsync(id).ConfigureAwait(false); // at once: the program may end while the last sync still does
        await Task.Run(() => DeviceKeys.Delete(connection.KeyId), CancellationToken.None).ConfigureAwait(false);
        await SyncService.ForgetAsync(id).ConfigureAwait(false);
        await Outbox.ForgetAsync(id).ConfigureAwait(false); // nobody writes any more
        await Task.Run(DocumentFiles.DeleteOpened, CancellationToken.None).ConfigureAwait(false); // the PDF files somebody opened are of the server too
        Log.Info($"Disconnected from {connection.ServerUrl}{(onlyHere ? " (only here)" : "")}");
        Raise();
        if (connection.IsOpen && AppStore.List() is [var next, ..])
        {
            await QuietlyAsync(() => OpenAsync(next.Id, ct)).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>True when the server does not know the key (any more).</summary>
    private static async Task<bool> SignOffAsync(ServerAccess access, CancellationToken ct = default)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(SignOffTime);
        try
        {
            await access.In(null).Client.DisconnectAsync(patience.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (IsServerFault(exception) && !ct.IsCancellationRequested)
        {
            if (IsSignedOff(exception))
            {
                return true;
            }

            Log.Info($"This computer could not be signed off: {Kind(exception)}");
            return false;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- helpers

    private static ServerAccess? Load(Connection connection) =>
        AppStore.ProtectedKeyOf(connection) is { } value && DeviceKeys.Read(connection.KeyId, value) is { } key
            ? new ServerAccess(connection.Id, connection.KeyId, connection.ServerUrl, key, connection.CompanyId)
            : null;

    /// <summary>The server does not take the key: the connection stays in the list and waits for "Neu verbinden". Nothing happens when it has another key by now.</summary>
    private static void Lose(Guid id, Guid keyId)
    {
        var isChanged = false;
        Session.End(access => access.KeyId == keyId, () => isChanged = AppStore.SetState(id, keyId, ConnectionState.Lost));
        if (isChanged)
        {
            Log.Info("The server does not know this computer any more");
            Raise();
        }
    }

    private static void LoseOrThrow(Exception exception, string server, Guid keyId, Guid id)
    {
        if (!IsSignedOff(exception))
        {
            throw Told(exception, server);
        }

        Lose(id, keyId);
    }

    /// <summary>A key of MatBiz: the prefix and characters that fit into a header. Another one would stand in the text of the error .NET makes of it.</summary>
    private static bool IsKey(string? key) => key is { Length: <= LongestKey } && key.StartsWith(KeyPrefix, StringComparison.Ordinal) && key.Length > KeyPrefix.Length
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static bool IsSignedOff(Exception exception) => exception is MatBizApiException { Status: 401 };

    /// <summary>The server answered and refuses; not that it is away, busy or in trouble.</summary>
    private static bool IsNo(Exception exception) => exception is MatBizApiException { Status: >= 400 and < 500 and not 429 };

    /// <summary>
    /// What the cache remembers of <c>GET me</c> in a company of this connection; the menu it remembers goes to <see cref="ShellService"/>, what the forms offer to <see cref="Lookups"/>.
    /// </summary>
    private static MeDto? Remembered(Connection connection, Guid? company)
    {
        if (company is not { } id)
        {
            return null;
        }

        var (me, menu, lookups) = CacheStore.ReadRemembered(new CacheOwner(connection.Id, id, connection.AccountId, connection.ServerUrl));
        if (me is not null && menu is not null)
        {
            ShellService.Remember(connection.KeyId, id, menu);
        }

        if (me is not null && lookups is not null)
        {
            Lookups.Remember(connection.KeyId, id, lookups);
        }

        return me;
    }

    /// <summary>What a call to a server may end with: its no, no network, no answer in time, an answer that is none of MatBiz.</summary>
    private static bool IsServerFault(Exception exception) => ApiErrors.IsServerFault(exception);

    /// <summary>What happened, for the log: never the words of the server, which could be anything.</summary>
    private static string Kind(Exception exception) => ApiErrors.Kind(exception);

    private static BusinessException Told(Exception exception, string server)
    {
        Log.Info($"{server}: {Kind(exception)}");
        return new BusinessException(
            exception switch
            {
                MatBizApiException { Status: >= 500 } => T("Der Server hat gerade ein Problem, versuch es später noch einmal.", "The server has a problem right now, try again later."),
                MatBizApiException { Status: 429 } => T("Das waren zu viele Anfragen, versuch es gleich noch einmal.", "Those were too many requests, try again in a moment."),
                MatBizApiException or JsonException or NotSupportedException => T("An dieser Adresse antwortet kein MatBiz-Server.", "No MatBiz server answers at this address."),
                _ => Sentence(MatDeviceOutcome.Unreachable),
            },
            AddressField);
    }

    private static string Sentence(MatDeviceOutcome outcome) => outcome switch
    {
        MatDeviceOutcome.Denied => T("Du hast diesen Computer im Browser abgelehnt.", "You refused this computer in the browser."),
        MatDeviceOutcome.Expired => T("Der Code ist abgelaufen, melde dich noch einmal an.", "The code has expired, sign in again."),
        MatDeviceOutcome.Unreachable => T("Der Server ist unter dieser Adresse nicht erreichbar.", "The server can’t be reached at this address."),
        MatDeviceOutcome.NotSupported => T("Dieser Server kennt die Anmeldung im Browser noch nicht.", "This server doesn’t know the sign-in in the browser yet."),
        _ => T("Der Server hat unerwartet geantwortet, versuch es noch einmal.", "The server gave an unexpected answer, try again."),
    };

    private static BusinessException Gone() => new(T("Diese Verbindung gibt es nicht mehr.", "This connection no longer exists."), AddressField);

    private static void Raise()
    {
        ServerDirectory.Follow();
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
