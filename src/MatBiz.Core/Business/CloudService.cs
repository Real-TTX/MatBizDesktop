using System.Diagnostics;
using System.Net;
using System.Text.Json;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatCloud.Contract;
using Microsoft.Data.Sqlite;

namespace MatBiz.Core.Business;

/// <summary>What a person compares while they are in the browser: the code, and the page of MatCloud that shows it too.</summary>
public sealed record CloudCode(string Code, string VerificationUrl);

/// <summary>
/// The sign-in of this computer at MatCloud: in the browser, or with what MatLauncher left when it installed MatBiz. It brings the list of the person's servers (<see cref="ServerDirectory"/>)
/// and nothing else: MatBiz works the same without it, and signing out leaves every connection to a server as it is. A MatCloud that cannot be reached changes nothing. An error a person can do
/// something about is a <see cref="BusinessException"/> at <see cref="AddressField"/>.
/// </summary>
public static class CloudService
{
    /// <summary>The MatCloud of the address field: the one most people have.</summary>
    public const string DefaultServer = "https://matcloud.info";

    /// <summary>The field every error of MatCloud belongs to.</summary>
    public const string AddressField = nameof(CloudAccount.ServerUrl);

    private const int LongestKey = 1000;
    private const int LongestWords = 300;
    private const int FailuresInARow = 3;

    private static readonly TimeSpan SlowDown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SignOffTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TimeToTryAgain = TimeSpan.FromMinutes(15);

    private static DateTimeOffset? _failedAt;

    /// <summary>The sign-in came, went or changed (any thread).</summary>
    public static event EventHandler? StatusChanged;

    /// <summary>The account of this computer, null when it is not signed in.</summary>
    public static CloudAccount? Account => SettingsStore.Read().Cloud;

    public static CloudState Status => Account?.State ?? CloudState.None;

    public static bool IsConnected => Status == CloudState.Connected;

    /// <summary>MatCloud took the key the last time it was asked, also when MatBiz is switched off there. A lost sign-in does not hold.</summary>
    private static bool Holds => Status is CloudState.Connected or CloudState.SwitchedOff;

    /// <summary>MatCloud could not be reached a while ago, so what it has to hear or to tell waits: it is time to ask again.</summary>
    internal static bool IsDue => _failedAt is { } failedAt && (AppClock.UtcNow - failedAt).Duration() >= TimeToTryAgain;

    // ---------------------------------------------------------------------------------------------------------------- start of the program

    /// <summary>At the start of the program, in the background: the sign-in MatLauncher left, then the list of servers. No network is no error here, it is tried again (<see cref="IsDue"/>).</summary>
    public static Task StartAsync() => Task.Run(() => ConnectionService.QuietlyAsync(async () =>
    {
        _failedAt = null;
        await ConnectFromLauncherAsync().ConfigureAwait(false);
        await ServerDirectory.SyncAsync().ConfigureAwait(false);
    }));

    // ---------------------------------------------------------------------------------------------------------------- sign in

    /// <summary>
    /// Signs this computer in: <paramref name="progress"/> gets the code to show, <paramref name="openBrowser"/> the page of MatCloud (both on the thread this was called on). Null when it was
    /// cancelled. Until it has worked, the sign-in of before stays; then the new one takes its place.
    /// </summary>
    public static async Task<CloudAccount?> ConnectInBrowserAsync(string serverUrl, Action<string> openBrowser, IProgress<CloudCode>? progress = null, CancellationToken ct = default)
    {
        var server = ServerAddress.Parse(serverUrl);
        DeviceLoginResponse login;
        using (var client = new CloudClient(server, null))
        {
            try
            {
                var start = await client.StartLinkAsync(ct); // back to where the caller is: the two calls below may touch its window
                if (string.IsNullOrEmpty(start.Code) || string.IsNullOrEmpty(start.PollToken) || PageOf(start, server) is not { } page)
                {
                    Log.Warning($"Sign-in at {server}: the answer has no code or no page that may be opened");
                    throw new BusinessException(Unexpected, AddressField);
                }

                progress?.Report(new CloudCode(start.Code, page));
                openBrowser(page);
                login = await WaitForThePersonAsync(client, start, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsFault(exception))
            {
                if (ct.IsCancellationRequested)
                {
                    return null;
                }

                throw Told(exception, server);
            }
        }

        return await TakeLoginAsync(server, login, isHandover: false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The sign-in MatLauncher left when it installed MatBiz: fetched once, without the browser. One that has expired, was used or comes too late goes away; when MatCloud cannot be reached it
    /// stays for the next try. A sign-in of the person that still holds counts more, also one made while MatCloud was asked. True when this computer is signed in with it now.
    /// </summary>
    public static async Task<bool> ConnectFromLauncherAsync(CancellationToken ct = default)
    {
        if (CloudHandoff.Exists(CloudApps.Biz) && Holds)
        {
            CloudHandoff.Remove(CloudApps.Biz); // the person has signed in themselves meanwhile
            return false;
        }

        if (CloudHandoff.Find(CloudApps.Biz) is not { } handoff)
        {
            return false;
        }

        DeviceLoginResponse? login;
        string server;
        try
        {
            server = ServerAddress.Parse(handoff.ServerUrl);
            using var client = new CloudClient(server, null);
            login = await client.RedeemHandoffAsync(handoff, ct).ConfigureAwait(false);
        }
        catch (BusinessException)
        {
            Log.Warning("The sign-in MatLauncher left names no address of a MatCloud");
            CloudHandoff.Remove(CloudApps.Biz);
            return false;
        }
        catch (Exception exception) when (IsFault(exception))
        {
            ct.ThrowIfCancellationRequested();
            Log.Info($"The sign-in MatLauncher left waits: {Kind(exception)}");
            _failedAt = AppClock.UtcNow;
            return false;
        }

        CloudHandoff.Remove(CloudApps.Biz);
        if (login is null)
        {
            Log.Info("The sign-in MatLauncher left has expired or was used");
            return false;
        }

        if (Holds && login.Account is { } offered && IsAccount(Account, server, offered.UserName))
        {
            // the same account signed in meanwhile: MatCloud keeps one key per account and computer, so ask whether the one of the person is still it
            await ConnectionService.QuietlyAsync(() => AskAsync((client, _) => client.GetAccountAsync(ct), ct)).ConfigureAwait(false);
        }

        return await TakeLoginAsync(server, login, isHandover: true, ct).ConfigureAwait(false) is not null;
    }

    /// <summary>Asks until the person decided on the page of MatCloud, or the code is too old. A network that is away for a moment ends nothing.</summary>
    private static async Task<DeviceLoginResponse> WaitForThePersonAsync(CloudClient client, DeviceLinkStart start, CancellationToken ct)
    {
        var life = TimeSpan.FromSeconds(Math.Clamp(start.ExpiresInSeconds, 1, 86400));
        var interval = TimeSpan.FromSeconds(Math.Clamp(start.IntervalSeconds, 1, 60));
        var clock = Stopwatch.StartNew(); // the calls take time too
        var waited = TimeSpan.Zero;
        var failures = 0;
        while (waited < life && clock.Elapsed < life)
        {
            await CloudClient.DelayAsync(interval, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            waited += interval;

            DeviceLinkPollResponse answer;
            try
            {
                answer = await client.PollLinkAsync(start.PollToken, ct).ConfigureAwait(false);
                failures = 0;
            }
            catch (Exception exception) when (IsPassing(exception) && !ct.IsCancellationRequested)
            {
                failures++;
                if (failures >= FailuresInARow)
                {
                    throw;
                }

                interval += SlowDown;
                continue;
            }

            switch (answer.State)
            {
                case DeviceLinkState.Approved:
                    return answer.Login ?? throw new BusinessException(Unexpected, AddressField);
                case DeviceLinkState.Denied:
                    throw new BusinessException(T("Du hast diesen Computer im Browser abgelehnt.", "You refused this computer in the browser."), AddressField);
                case DeviceLinkState.Expired:
                    throw new BusinessException(TooLate, AddressField);
            }
        }

        throw new BusinessException(TooLate, AddressField);
    }

    /// <summary>MatCloud gave this computer a key, once: it is kept, or signed off again. Null when the person cancelled meanwhile, or signed in themselves while the hand-over was fetched.</summary>
    private static async Task<CloudAccount?> TakeLoginAsync(string server, DeviceLoginResponse login, bool isHandover, CancellationToken ct)
    {
        if (!IsKey(login.Token) || login.Account is not { UserName.Length: > 0 })
        {
            Log.Warning($"Sign-in at {server}: the answer has no key or no account");
            throw new BusinessException(Unexpected, AddressField);
        }

        var keyId = Guid.NewGuid();
        CloudAccount? account = null;
        CloudAccount? before = null;
        string? keyBefore = null;
        try
        {
            await Task.Run(() =>
            {
                account = new CloudAccount
                {
                    ServerUrl = server,
                    UserName = login.Account.UserName,
                    DisplayName = login.Account.DisplayName ?? "",
                    CheckedAt = AppClock.UtcNow,
                    KeyId = keyId,
                    ProtectedKey = CloudKeys.Save(keyId, login.Token),
                };
                before = Account;
                keyBefore = before is null ? null : CloudKeys.Read(before.KeyId, before.ProtectedKey);
                ct.ThrowIfCancellationRequested();
                lock (Database.Gate)
                {
                    if (isHandover && Holds)
                    {
                        throw new OperationCanceledException("The person has signed in meanwhile.");
                    }

                    ServerDirectory.StartAnew(isSameAccount: IsAccount(before, server, account.UserName)); // first: when it fails, the sign-in of before stays
                    SettingsStore.Update(settings => settings with { Cloud = account });
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or SqliteException or IOException or UnauthorizedAccessException)
        {
            // MatCloud gave the key out once: nobody keeps it, so it ends there too
            await Task.Run(() => CloudKeys.Delete(keyId), CancellationToken.None).ConfigureAwait(false);
            await SignOffAsync(server, login.Token, CancellationToken.None).ConfigureAwait(false);
            if (exception is OperationCanceledException || ct.IsCancellationRequested)
            {
                return null;
            }

            Log.Warning($"The sign-in at {server} could not be stored: {exception.GetType().Name}");
            throw new BusinessException(T("Die Anmeldung lässt sich auf diesem Computer nicht speichern.", "The sign-in can’t be saved on this computer."), AddressField);
        }

        Log.Info($"Signed in at MatCloud ({server})");
        _failedAt = null;
        Raise();
        if (before is not null)
        {
            await Task.Run(() => CloudKeys.Delete(before.KeyId), CancellationToken.None).ConfigureAwait(false);
            if (keyBefore is not null)
            {
                await SignOffAsync(before.ServerUrl, keyBefore, CancellationToken.None).ConfigureAwait(false);
            }
        }

        ServerDirectory.SyncSoon();
        return account;
    }

    // ---------------------------------------------------------------------------------------------------------------- check, sign out

    /// <summary>"Prüfen": asks MatCloud whether it still knows this computer, reads the list of servers and returns the account as it is now. No network is a <see cref="BusinessException"/>.</summary>
    public static async Task<CloudAccount?> CheckAsync(CancellationToken ct = default)
    {
        var isKnown = await AskAsync(async (client, keyId) =>
        {
            var account = await client.GetAccountAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(account.UserName))
            {
                throw new JsonException("The answer names no account.");
            }

            Change(keyId, before => before with { UserName = account.UserName, DisplayName = account.DisplayName ?? "" });
        }, ct).ConfigureAwait(false);
        if (isKnown)
        {
            await ServerDirectory.SyncAsync(ct).ConfigureAwait(false);
        }

        return Account;
    }

    /// <summary>
    /// "Trennen": MatCloud forgets this computer, and the key and the list of servers go here. Every connection to a server stays. False (and nothing is removed) when MatCloud did not confirm it:
    /// then the person decides whether to disconnect <paramref name="onlyHere"/>.
    /// </summary>
    public static async Task<bool> DisconnectAsync(bool onlyHere = false, CancellationToken ct = default)
    {
        if (Account is not { } account)
        {
            return true;
        }

        if (!onlyHere)
        {
            var key = await Task.Run(() => CloudKeys.Read(account.KeyId, account.ProtectedKey), ct).ConfigureAwait(false);
            // no key: MatCloud may have said meanwhile, to the sync in the background, that it does not know this computer any more
            if (key is not null ? !await SignOffAsync(account.ServerUrl, key, ct).ConfigureAwait(false) : Account is { } now && (now.KeyId != account.KeyId || now.State != CloudState.Lost))
            {
                return false;
            }
        }

        await Task.Run(() =>
        {
            lock (Database.Gate)
            {
                account = Account ?? account; // a sign-in may have given it another key meanwhile
                SettingsStore.Update(settings => settings with { Cloud = null });
                ServerListStore.Clear();
            }

            CloudKeys.Delete(account.KeyId);
        }, CancellationToken.None).ConfigureAwait(false);
        _failedAt = null;
        Log.Info($"Signed out of MatCloud{(onlyHere ? " (only here)" : "")}");
        Raise();
        return true;
    }

    /// <summary>True when MatCloud does not know the key (any more).</summary>
    private static async Task<bool> SignOffAsync(string server, string key, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(SignOffTime);
        try
        {
            using var client = new CloudClient(server, key);
            await client.LogoutAsync(patience.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (IsFault(exception) && !ct.IsCancellationRequested)
        {
            if (exception is CloudException { IsUnauthorized: true })
            {
                return true;
            }

            Log.Info($"This computer could not be signed off at MatCloud: {Kind(exception)}");
            return false;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- calls with the key

    /// <summary>
    /// Calls MatCloud as this computer and draws the conclusion about the sign-in: an answer means that it holds, 401 that MatCloud does not know this computer any more, 403 that MatBiz is
    /// switched off there. False when it does not hold, or nobody is signed in; everything else is a <see cref="BusinessException"/> and changes nothing.
    /// </summary>
    internal static async Task<bool> AskAsync(Func<CloudClient, Guid, Task> ask, CancellationToken ct)
    {
        if (Account is not { } account)
        {
            return false;
        }

        if (await Task.Run(() => CloudKeys.Read(account.KeyId, account.ProtectedKey), ct).ConfigureAwait(false) is not { } key)
        {
            Lose(account.KeyId, isRemoved: false);
            return false;
        }

        try
        {
            using var client = new CloudClient(account.ServerUrl, key);
            await ask(client, account.KeyId).ConfigureAwait(false);
        }
        catch (CloudException exception) when (exception.IsUnauthorized)
        {
            Lose(account.KeyId, isRemoved: true);
            return false;
        }
        catch (CloudException exception) when (exception.IsForbidden)
        {
            Change(account.KeyId, before => before with { State = CloudState.SwitchedOff, Notice = WordsOf(exception), CheckedAt = AppClock.UtcNow });
            return false;
        }
        catch (Exception exception) when (IsFault(exception) && !ct.IsCancellationRequested)
        {
            _failedAt = AppClock.UtcNow;
            throw Told(exception, account.ServerUrl);
        }

        _failedAt = null;
        Change(account.KeyId, before => before with { State = CloudState.Connected, Notice = "", CheckedAt = AppClock.UtcNow });
        return true;
    }

    /// <summary>MatCloud does not know this computer any more (or this computer has lost its key): the person signs in again. The connections to the servers stay.</summary>
    private static void Lose(Guid keyId, bool isRemoved)
    {
        lock (Database.Gate)
        {
            if (Account is not { } account || account.KeyId != keyId)
            {
                return;
            }

            SettingsStore.Update(settings => settings with { Cloud = account with { State = CloudState.Lost, Notice = "", ProtectedKey = isRemoved ? "" : account.ProtectedKey } });
        }

        if (isRemoved)
        {
            CloudKeys.Delete(keyId);
        }

        Log.Info("MatCloud does not know this computer any more");
        Raise();
    }

    /// <summary>Changes the account as long as it is still the sign-in of <paramref name="keyId"/>: a late answer never lands in another one.</summary>
    private static void Change(Guid keyId, Func<CloudAccount, CloudAccount> change)
    {
        lock (Database.Gate)
        {
            if (Account is not { } account || account.KeyId != keyId)
            {
                return;
            }

            SettingsStore.Update(settings => settings with { Cloud = change(account) });
        }

        Raise();
    }

    // ---------------------------------------------------------------------------------------------------------------- helpers

    /// <summary>The page of the sign-in, when it is one the browser may be sent to: https, or http when MatCloud itself is in the person's own network without it.</summary>
    private static string? PageOf(DeviceLinkStart start, string server) =>
        Uri.TryCreate(start.VerificationUrl, UriKind.Absolute, out var page)
        && (page.Scheme == Uri.UriSchemeHttps || (page.Scheme == Uri.UriSchemeHttp && server.StartsWith("http://", StringComparison.Ordinal)))
            ? page.AbsoluteUri
            : null;

    private static bool IsAccount(CloudAccount? account, string server, string? userName) =>
        account is not null && account.ServerUrl == server && string.Equals(account.UserName, userName, StringComparison.OrdinalIgnoreCase);

    /// <summary>A key that fits into a header. Another one would stand in the text of the error .NET makes of it.</summary>
    private static bool IsKey(string? key) => key is { Length: > 0 and <= LongestKey } && key.All(c => c is > ' ' and < (char)127);

    /// <summary>What a call to MatCloud may end with: its no, no network, no answer in time, an answer that is none of MatCloud.</summary>
    private static bool IsFault(Exception exception) => exception is CloudException || ApiErrors.IsServerFault(exception);

    /// <summary>MatCloud is away or busy, which may be over in a moment.</summary>
    private static bool IsPassing(Exception exception) => exception is CloudException { StatusCode: HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError }
        or HttpRequestException or OperationCanceledException or IOException;

    private static string Kind(Exception exception) => exception is CloudException cloud ? $"status {(int)cloud.StatusCode}" : ApiErrors.Kind(exception);

    /// <summary>The sentence MatCloud wrote for the person, on one line.</summary>
    private static string WordsOf(CloudException exception)
    {
        var words = new string([.. exception.Message.Where(c => !char.IsControl(c))]).Trim();
        return words.Length > LongestWords ? words[..LongestWords] : words;
    }

    private static BusinessException Told(Exception exception, string server)
    {
        Log.Info($"{server}: {Kind(exception)}");
        return new BusinessException(
            exception switch
            {
                CloudException { StatusCode: >= HttpStatusCode.InternalServerError } => T("MatCloud hat gerade ein Problem, versuch es später noch einmal.", "MatCloud has a problem right now, try again later."),
                CloudException { StatusCode: HttpStatusCode.TooManyRequests } => T("Das waren zu viele Anfragen, versuch es gleich noch einmal.", "Those were too many requests, try again in a moment."),
                CloudException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Forbidden } cloud => WordsOf(cloud), // MatBiz is switched off there, or too old for it
                CloudException or JsonException or NotSupportedException => T("An dieser Adresse antwortet keine MatCloud.", "No MatCloud answers at this address."),
                _ => T("MatCloud ist unter dieser Adresse nicht erreichbar.", "MatCloud can’t be reached at this address."),
            },
            AddressField);
    }

    private static string Unexpected => T("MatCloud hat unerwartet geantwortet, versuch es noch einmal.", "MatCloud gave an unexpected answer, try again.");

    private static string TooLate => T("Der Code ist abgelaufen, melde dich noch einmal an.", "The code has expired, sign in again.");

    /// <summary>The pictures and the tests of the pages: this account and these servers, without MatCloud (null: not signed in).</summary>
    internal static void ShowSample(CloudAccount? account, params IReadOnlyList<OfferedServer> offered)
    {
        lock (Database.Gate)
        {
            SettingsStore.Update(settings => settings with { Cloud = account });
            ServerListStore.Clear();
            ServerListStore.ReplaceOthers(offered.Select((server, index) => (server, AppClock.UtcNow.AddMinutes(-index))));
        }

        Raise();
    }

    /// <summary>Tests: as if the program had just started.</summary>
    internal static void Reset() => _failedAt = null;

    private static void Raise() => StatusChanged?.Invoke(null, EventArgs.Empty);
}
