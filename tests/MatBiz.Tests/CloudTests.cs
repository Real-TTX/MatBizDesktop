using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatCloud.Contract;
using MatDesktop;

namespace MatBiz.Tests;

/// <summary>The sign-in of this computer at MatCloud: in the browser and from MatLauncher, what ends it and what does not, and where its key lies.</summary>
public sealed class CloudTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly List<string> _opened = [];

    public void Dispose()
    {
        _cloud.Dispose();
        _data.Dispose();
    }

    [Fact]
    public void The_copy_of_the_MatCloud_contract_is_unchanged()
    {
        // copied with "node <MatCloud>/tools/contract-copy.js src/MatBiz.Core" and never edited here: every file has the hash its manifest names, and there is no other
        var folder = Path.Combine(Repository.Root, "src", "MatBiz.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract 1.45.0 ", lines[0]);
        var listed = lines.Skip(1).Where(line => line.Length > 0).Select(line => (Hash: line[..64], File: line[66..])).ToList();
        foreach (var (hash, file) in listed)
        {
            var text = Repository.Read("src", "MatBiz.Core", "MatCloud", file);
            Assert.StartsWith("// MatCloud.Contract ", text);
            Assert.True(hash == Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))), $"MatCloud/{file} was changed: copy the contract again instead of editing it");
        }

        var present = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
        Assert.Equal(listed.Select(entry => entry.File).Order(StringComparer.Ordinal), present.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_contract_knows_biz()
    {
        Assert.Equal("biz", CloudApps.Biz);
        Assert.True(CloudApps.IsKnown("biz"));
        Assert.Equal("MatBiz", CloudApps.NameOf("biz"));
        Assert.True(SyncContract.IsValidCollection(ServerDirectory.Collection));
        Assert.False(SyncContract.IsServerCollection(ServerDirectory.Collection));
    }

    [Fact]
    public async Task This_computer_signs_in_in_the_browser_as_biz()
    {
        AppInfo.Pin("0.1.42", "release", buildNumber: 42, machineName: "ANNA-PC");
        CloudCode? shown = null;
        var signIn = CloudService.ConnectInBrowserAsync(" cloud.example.com/Connect?x=1 ", _opened.Add, new Report<CloudCode>(code => shown = code));
        await Until(() => shown is not null && _opened.Count == 1);
        Assert.Equal(new CloudCode("ABCD-EFGH", "https://cloud.example.com/Connect?code=ABCD-EFGH"), shown);
        Assert.Equal([shown!.VerificationUrl], _opened);
        Assert.Equal((CloudState.None, false), (CloudService.Status, CloudService.IsConnected));

        _cloud.Approve();
        var account = await signIn;
        Assert.Equal(account!.KeyId, CloudService.Account!.KeyId); // the sync that follows notes when MatCloud answered last
        Assert.Equal((FakeCloud.Server, "anna@klangwerk.example", "Anna Berger", CloudState.Connected), (account.ServerUrl, account.UserName, account.DisplayName, account.State));
        Assert.True(CloudService.IsConnected);

        // what MatCloud got: the app, the program with its version, the name of this computer
        var platform = OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsWindows() ? "windows" : "linux";
        Assert.All(_cloud.Calls, call => Assert.Equal($"MatBiz/42 ({platform})", call.UserAgent));
        var asked = JsonNode.Parse(_cloud.Calls[0].Body!)!;
        Assert.Equal(("biz", "0.1.42", "ANNA-PC"), (asked["app"]!.GetValue<string>(), asked["appVersion"]!.GetValue<string>(), asked["deviceName"]!.GetValue<string>()));
        Assert.Equal("ANNA-PC", Assert.Single(_cloud.Devices).Name);

        // the key comes after the sign-in, never before it
        Assert.All(_cloud.Calls.Where(call => call.Name.Contains("/link", StringComparison.Ordinal)), call => Assert.Null(call.Key));
        await ServerDirectory.SettledAsync();
        Assert.All(_cloud.Calls.Where(call => call.Name.Contains("/sync/", StringComparison.Ordinal)), call => Assert.Equal(_cloud.Devices[0].Key, call.Key));
        Assert.Contains(_cloud.Calls, call => call.Name == "GET /api/v1/sync/changes");
    }

    [Fact]
    public async Task The_calls_have_the_fields_of_the_contract()
    {
        // the names as docs/CONTRACT.md of MatCloud 1.45.0 writes them (its tables "Devices" and "General sync"); FakeCloud answers with these and no others, and refuses a request with another one
        await SignIn();
        AppStore.Save(SampleCompany.Connection, "none");
        await ServerDirectory.SyncAsync();
        AppStore.Delete(SampleCompany.Connection.Id);
        await ServerDirectory.SyncAsync();
        await CloudService.CheckAsync();
        Assert.True(await CloudService.DisconnectAsync());

        Assert.Equal(["app", "appVersion", "deviceName", "platform"], FieldsOf("POST /api/v1/devices/link"));
        Assert.Equal(["pollToken"], FieldsOf("POST /api/v1/devices/link/poll"));
        Assert.Equal(["items"], FieldsOf("POST /api/v1/sync/push"));
        var items = _cloud.Calls.Where(call => call.Name == "POST /api/v1/sync/push").SelectMany(call => JsonNode.Parse(call.Body!)!["items"]!.AsArray()).ToList();
        Assert.Equal(["collection", "data", "isDeleted", "key", "revision", "updatedAt"], items[0]!.AsObject().Select(field => field.Key).Order()); // the entry
        Assert.Equal(["collection", "isDeleted", "key", "revision", "updatedAt"], items[^1]!.AsObject().Select(field => field.Key).Order()); // its end
        Assert.Contains(_cloud.Calls, call => call.Name == "GET /api/v1/account");
        Assert.Contains(_cloud.Calls, call => call.Name == "POST /api/v1/devices/logout");

        // every answer of the contract arrives in the copied classes: nothing of it is lost by a name that is written differently
        var login = System.Text.Json.JsonSerializer.Deserialize<DeviceLinkPollResponse>(
            """{"state":"Approved","login":{"token":"t","deviceId":4,"account":{"userName":"anna","displayName":"Anna","deviceName":"PC","app":"biz","serverVersion":"1","userId":7}}}""", CloudContract.Json);
        Assert.Equal(new DeviceLinkPollResponse(DeviceLinkState.Approved, new DeviceLoginResponse("t", 4, new AccountInfo("anna", "Anna", "PC", "biz", "1", 7))), login);
        Assert.Equal(new DeviceLinkStart("ABCD-EFGH", "https://c/Connect?code=ABCD-EFGH", "p", 600, 2), System.Text.Json.JsonSerializer.Deserialize<DeviceLinkStart>(
            """{"code":"ABCD-EFGH","verificationUrl":"https://c/Connect?code=ABCD-EFGH","pollToken":"p","expiresInSeconds":600,"intervalSeconds":2}""", CloudContract.Json));
    }

    [Fact]
    public async Task A_denied_or_expired_sign_in_leaves_the_one_of_before()
    {
        Assert.Equal("Du hast diesen Computer im Browser abgelehnt.", await Refusal(_cloud.Deny));
        Assert.Equal("Der Code ist abgelaufen, melde dich noch einmal an.", await Refusal(_cloud.Expire));
        Assert.Null(CloudService.Account);

        var before = await SignIn();
        await Refusal(_cloud.Deny);
        Assert.Equal(before!.KeyId, CloudService.Account!.KeyId);
        Assert.True((await CloudService.CheckAsync())!.State == CloudState.Connected);
    }

    [Fact]
    public async Task What_is_no_MatCloud_or_has_a_problem_is_told_in_a_sentence()
    {
        Assert.Equal("Gib die Adresse deines Servers ein.", await Refusal(() => { }, ""));
        Assert.Equal("Diese Adresse braucht https.", await Refusal(() => { }, "http://cloud.example.com"));
        Assert.Empty(_cloud.Calls);

        foreach (var (trouble, sentence) in new[]
        {
            (HttpStatusCode.NotFound, "An dieser Adresse antwortet keine MatCloud."),
            (HttpStatusCode.Found, "An dieser Adresse antwortet keine MatCloud."), // no redirect is followed
            (HttpStatusCode.OK, "An dieser Adresse antwortet keine MatCloud."), // a page in place of an answer
            (HttpStatusCode.TooManyRequests, "Das waren zu viele Anfragen, versuch es gleich noch einmal."),
            (HttpStatusCode.BadGateway, "MatCloud hat gerade ein Problem, versuch es später noch einmal."),
        })
        {
            _cloud.Trouble = trouble;
            Assert.Equal(sentence, await Refusal(() => { }));
        }

        _cloud.Trouble = null;
        _cloud.IsReachable = false;
        Assert.Equal("MatCloud ist unter dieser Adresse nicht erreichbar.", await Refusal(() => { }));
        _cloud.IsReachable = true;
        _cloud.IsSwitchedOff = true;
        Assert.Equal(FakeCloud.SwitchedOffWords, await Refusal(() => { }));
        _cloud.IsSwitchedOff = false;

        // a page the browser must not be sent to, and a key that would end a header
        foreach (var page in new[] { "http://cloud.example.com/Connect", "file:///C:/Windows/System32/calc.exe", "javascript:alert(1)" })
        {
            _cloud.Page = page;
            Assert.Equal("MatCloud hat unerwartet geantwortet, versuch es noch einmal.", await Refusal(() => { }));
        }

        Assert.Empty(_opened);
        _cloud.Page = null;
        _cloud.KeyInstead = "two\r\nlines";
        Assert.Equal("MatCloud hat unerwartet geantwortet, versuch es noch einmal.", await Refusal(_cloud.Approve));
        Assert.Null(CloudService.Account);
    }

    [Fact]
    public async Task A_network_that_is_away_for_a_moment_does_not_end_the_sign_in()
    {
        _cloud.LostPolls = 2;
        Assert.NotNull(await SignIn());
        _cloud.LostPolls = 3;
        Assert.Equal("MatCloud ist unter dieser Adresse nicht erreichbar.", await Refusal(_cloud.Approve));
    }

    [Fact]
    public async Task A_cancelled_sign_in_changes_nothing()
    {
        using var cancel = new CancellationTokenSource();
        var signIn = CloudService.ConnectInBrowserAsync(FakeCloud.Server, _opened.Add, null, cancel.Token);
        await Until(() => _opened.Count == 1);
        await cancel.CancelAsync();
        Assert.Null(await signIn);
        Assert.Null(CloudService.Account);
    }

    [Fact]
    public async Task A_sign_in_left_by_MatLauncher_connects_without_the_browser_once()
    {
        _cloud.LeaveHandoff();
        await CloudService.StartAsync();
        Assert.Equal((FakeCloud.Server, "anna@klangwerk.example", CloudState.Connected), (CloudService.Account!.ServerUrl, CloudService.Account.UserName, CloudService.Status));
        Assert.Empty(_opened);
        Assert.False(CloudHandoff.Exists(CloudApps.Biz));
        Assert.Single(_cloud.Calls, call => call.Name.EndsWith("/link/poll", StringComparison.Ordinal));
        Assert.DoesNotContain(_cloud.Calls, call => call.Name.EndsWith("/devices/link", StringComparison.Ordinal));

        // the next start has nothing to fetch
        await CloudService.StartAsync();
        Assert.Single(_cloud.Calls, call => call.Name.EndsWith("/link/poll", StringComparison.Ordinal));
        Assert.Single(_cloud.Devices);
    }

    [Fact]
    public async Task A_sign_in_left_by_MatLauncher_never_replaces_the_one_of_the_person()
    {
        var account = await SignIn();
        _cloud.LeaveHandoff();
        Assert.False(await CloudService.ConnectFromLauncherAsync());
        Assert.Equal(account!.KeyId, CloudService.Account!.KeyId);
        Assert.False(CloudHandoff.Exists(CloudApps.Biz));
    }

    [Fact]
    public async Task A_sign_in_left_by_MatLauncher_takes_the_place_of_a_lost_one()
    {
        await SignIn();
        await ServerDirectory.SettledAsync();
        _cloud.RemoveDevices();
        await CloudService.CheckAsync();
        Assert.Equal(CloudState.Lost, CloudService.Status);
        _cloud.LeaveHandoff(); // MatBiz was installed again, its data was kept
        await CloudService.StartAsync();
        Assert.Equal(CloudState.Connected, CloudService.Status);
        Assert.Equal(CloudState.Connected, (await CloudService.CheckAsync())!.State);
        Assert.Single(_opened); // the browser of the first sign-in, no other

        // switched off is not lost: the key still holds
        _cloud.IsSwitchedOff = true;
        await CloudService.CheckAsync();
        _cloud.LeaveHandoff();
        var keyId = CloudService.Account!.KeyId;
        Assert.False(await CloudService.ConnectFromLauncherAsync());
        Assert.Equal(keyId, CloudService.Account!.KeyId);
    }

    [Fact]
    public async Task A_slow_hand_over_does_not_replace_the_account_the_person_signed_in_with_meanwhile()
    {
        _cloud.LeaveHandoff();
        var (reached, go) = _cloud.HoldPoll(isBefore: false);
        var handover = CloudService.ConnectFromLauncherAsync();
        await reached.WaitAsync(TimeSpan.FromSeconds(30));
        _cloud.Account = "ben@klangwerk.example";
        var account = await SignIn();
        await ServerDirectory.SettledAsync();
        Assert.Equal(2, _cloud.Devices.Count);

        go.SetResult();
        Assert.False(await handover);
        Assert.Equal((account!.KeyId, "ben@klangwerk.example"), (CloudService.Account!.KeyId, CloudService.Account.UserName));
        Assert.Equal("ben@klangwerk.example", Assert.Single(_cloud.Devices).User); // the fetched key is signed off
        Assert.Equal(CloudState.Connected, (await CloudService.CheckAsync())!.State);
        Assert.False(CloudHandoff.Exists(CloudApps.Biz));
    }

    [Theory]
    [InlineData(true)] // the hand-over is redeemed after the sign-in, whose key ends with it
    [InlineData(false)] // the sign-in came last, and the key of the hand-over is the dead one
    public async Task A_slow_hand_over_of_the_same_account_leaves_a_key_that_works(bool isBefore)
    {
        _cloud.LeaveHandoff();
        var (reached, go) = _cloud.HoldPoll(isBefore);
        var handover = CloudService.ConnectFromLauncherAsync();
        await reached.WaitAsync(TimeSpan.FromSeconds(30));
        await SignIn();
        await ServerDirectory.SettledAsync();
        go.SetResult();
        Assert.Equal(isBefore, await handover);
        Assert.Single(_cloud.Devices);
        Assert.Equal((CloudState.Connected, "anna@klangwerk.example"), ((await CloudService.CheckAsync())!.State, CloudService.Account!.UserName));
    }

    [Fact]
    public async Task An_expired_hand_over_is_removed()
    {
        _cloud.LeaveHandoff(expiresAt: "2020-01-01T00:00:00Z");
        Assert.False(await CloudService.ConnectFromLauncherAsync());
        Assert.False(CloudHandoff.Exists(CloudApps.Biz));
        Assert.Empty(_cloud.Calls); // nobody was asked

        // MatCloud says that it is too old or was used
        _cloud.LeaveHandoff();
        using (var other = new CloudClient(FakeCloud.Server, null))
        {
            Assert.NotNull(await other.RedeemHandoffAsync(CloudHandoff.Find(CloudApps.Biz)!, default));
        }

        Assert.False(await CloudService.ConnectFromLauncherAsync());
        Assert.False(CloudHandoff.Exists(CloudApps.Biz));

        // an address the key must not be sent to
        _cloud.LeaveHandoff(server: "http://cloud.example.com");
        Assert.False(await CloudService.ConnectFromLauncherAsync());
        Assert.False(CloudHandoff.Exists(CloudApps.Biz));
        Assert.Null(CloudService.Account);
    }

    [Fact]
    public async Task A_hand_over_stays_when_MatCloud_cannot_be_reached()
    {
        AppClock.Pin(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        _cloud.LeaveHandoff();
        _cloud.IsReachable = false;
        await CloudService.StartAsync();
        Assert.True(CloudHandoff.Exists(CloudApps.Biz));
        Assert.Null(CloudService.Account);

        // it is tried again after a while, without a new start
        Assert.False(CloudService.IsDue);
        AppClock.Pin(new DateTimeOffset(2026, 12, 14, 8, 15, 0, TimeSpan.Zero));
        Assert.True(CloudService.IsDue);
        _cloud.IsReachable = true;
        await CloudService.StartAsync();
        Assert.True(CloudService.IsConnected);
        Assert.False(CloudService.IsDue);
    }

    [Fact]
    public async Task A_removed_device_is_lost_and_a_switched_off_app_says_so()
    {
        var changes = 0;
        CloudService.StatusChanged += Count;
        try
        {
            await SignIn();
            await ServerDirectory.SettledAsync();
            _cloud.IsSwitchedOff = true;
            var account = await CloudService.CheckAsync();
            Assert.Equal((CloudState.SwitchedOff, FakeCloud.SwitchedOffWords), (account!.State, account.Notice)); // the words of MatCloud
            _cloud.IsSwitchedOff = false;
            account = await CloudService.CheckAsync();
            Assert.Equal((CloudState.Connected, ""), (account!.State, account.Notice)); // the same key works again

            _cloud.RemoveDevices();
            account = await CloudService.CheckAsync();
            Assert.Equal(CloudState.Lost, account!.State);
            Assert.False(CloudService.IsConnected);
            Assert.Null(CloudKeys.Read(account.KeyId, account.ProtectedKey)); // a key nobody takes is not kept

            // "Neu verbinden", and nothing asked with the dead key meanwhile
            var asked = _cloud.Calls.Count;
            await CloudService.StartAsync();
            Assert.Equal(asked, _cloud.Calls.Count);
            Assert.Equal(CloudState.Connected, (await SignIn())!.State);
            Assert.True(changes > 4);
        }
        finally
        {
            CloudService.StatusChanged -= Count;
        }

        void Count(object? sender, EventArgs e) => changes++;
    }

    [Fact]
    public async Task No_network_and_a_problem_at_MatCloud_do_not_end_the_sign_in()
    {
        var account = await SignIn();
        await ServerDirectory.SettledAsync();
        _cloud.IsReachable = false;
        Assert.Equal(CloudService.AddressField, (await Assert.ThrowsAsync<BusinessException>(() => CloudService.CheckAsync())).Field);
        await CloudService.StartAsync(); // a start without the network says nothing
        _cloud.IsReachable = true;
        foreach (var trouble in new[] { HttpStatusCode.NotFound, HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, HttpStatusCode.TooManyRequests, HttpStatusCode.OK })
        {
            _cloud.Trouble = trouble;
            await Assert.ThrowsAsync<BusinessException>(() => CloudService.CheckAsync());
        }

        _cloud.Trouble = null;
        Assert.Equal((account!.KeyId, CloudState.Connected), (CloudService.Account!.KeyId, CloudService.Status));
        Assert.Equal(CloudState.Connected, (await CloudService.CheckAsync())!.State);
    }

    [Fact]
    public async Task Signing_out_is_told_to_MatCloud_or_the_person_decides()
    {
        await SignIn();
        _cloud.IsReachable = false;
        Assert.False(await CloudService.DisconnectAsync());
        Assert.True(CloudService.IsConnected);
        Assert.True(await CloudService.DisconnectAsync(onlyHere: true));
        Assert.Null(CloudService.Account);
        Assert.Single(_cloud.Devices); // it stays in the list there

        _cloud.IsReachable = true;
        var account = await SignIn();
        Assert.True(await CloudService.DisconnectAsync());
        Assert.Empty(_cloud.Devices);
        Assert.Null(CloudKeys.Read(account!.KeyId, "memory"));

        // removed there before: nothing is left to confirm
        await SignIn();
        _cloud.RemoveDevices();
        Assert.True(await CloudService.DisconnectAsync());
        Assert.Equal(CloudState.None, CloudService.Status);
    }

    [Fact]
    public async Task Signing_out_holds_when_the_sync_hears_first_that_this_computer_was_removed()
    {
        var keys = new Dictionary<string, string>();
        Action? beforeRead = null;
        CloudKeys.UseStoreForTests(new MatTokenStore("test", MatTokenKeeper.Keychain, (args, input) =>
        {
            if (input is not null)
            {
                var words = input.Split('"'); // add-generic-password -U -a "account" -s "service" -w "key"
                keys[words[1]] = words[5];
                return (0, "");
            }

            if (args[0] == "delete-generic-password")
            {
                return (keys.Remove(args[2]) ? 0 : MatKeychain.NotFound, "");
            }

            Interlocked.Exchange(ref beforeRead, null)?.Invoke();
            return keys.TryGetValue(args[2], out var key) ? (0, key + "\n") : (MatKeychain.NotFound, "");
        }));
        await SignIn();
        await ServerDirectory.SettledAsync();
        _cloud.RemoveDevices();
        beforeRead = () => CloudService.CheckAsync().GetAwaiter().GetResult(); // it asks between the press and the look into the key store, and the key goes
        Assert.True(await CloudService.DisconnectAsync());
        Assert.Null(beforeRead);
        Assert.Equal(CloudState.None, CloudService.Status);
    }

    [Fact]
    public async Task Another_account_takes_the_place_of_the_one_before_which_is_signed_off()
    {
        var before = await SignIn();
        _cloud.Account = "ben@klangwerk.example";
        var account = await SignIn();
        Assert.Equal("ben@klangwerk.example", account!.UserName);
        Assert.Equal("ben@klangwerk.example", Assert.Single(_cloud.Devices).User);
        Assert.Null(CloudKeys.Read(before!.KeyId, "memory"));
    }

    [Fact]
    public async Task The_key_lies_only_in_the_key_store()
    {
        var account = await SignIn();
        await ServerDirectory.SettledAsync();
        var texts = new List<string> { account!.ToString() };
        foreach (var trouble in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.NotFound, HttpStatusCode.BadRequest })
        {
            _cloud.Trouble = trouble; // the words of the server name the key
            texts.Add((await Assert.ThrowsAsync<BusinessException>(() => CloudService.CheckAsync())).ToString());
        }

        _cloud.Trouble = null;
        _cloud.RemoveDevices();
        await CloudService.CheckAsync();
        await SignIn();
        await ServerDirectory.SettledAsync();
        Assert.All(texts, text => Assert.DoesNotContain(FakeCloud.KeyStart, text));
        var files = Directory.EnumerateFiles(AppPaths.DataDirectory, "*", SearchOption.AllDirectories).ToList();
        Assert.Contains(AppPaths.SettingsFile, files);
        Assert.Contains(AppPaths.DatabaseFile, files);
        Assert.Contains(files, file => file.EndsWith(".log", StringComparison.Ordinal));
        foreach (var file in files)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            var content = await reader.ReadToEndAsync();
            Assert.DoesNotContain(FakeCloud.KeyStart, content);
            Assert.DoesNotContain("poll-", content);
        }
    }

    [Fact]
    public async Task The_sign_in_survives_a_restart_and_resetting_the_settings()
    {
        var account = await SignIn();
        SettingsService.Update(_ => new AppSettings());
        SettingsService.Remember(settings => settings with { WindowWidth = 1000, Cloud = null });
        SettingsStore.Reset(); // the program starts again and reads settings.json
        Assert.Equal(account!.KeyId, CloudService.Account!.KeyId);
        Assert.Equal(CloudState.Connected, (await CloudService.CheckAsync())!.State);
    }

    [Fact]
    public async Task A_key_store_that_refuses_leaves_no_device_behind()
    {
        CloudKeys.UseStoreForTests(new MatTokenStore("test", MatTokenKeeper.Plain, (_, _) => throw new InvalidOperationException()));
        Assert.Equal("Die Anmeldung lässt sich auf diesem Computer nicht speichern.", await Refusal(_cloud.Approve));
        Assert.Null(CloudService.Account);
        Assert.Empty(_cloud.Devices);
    }

    private IEnumerable<string> FieldsOf(string name) => JsonNode.Parse(_cloud.Calls.First(call => call.Name == name).Body!)!.AsObject().Select(field => field.Key).Order();

    private Task<CloudAccount?> SignIn() => CloudService.ConnectInBrowserAsync(FakeCloud.Server, _opened.Add, new Report<CloudCode>(_ => _cloud.Approve()));

    private async Task<string> Refusal(Action decide, string server = FakeCloud.Server)
    {
        var refused = await Assert.ThrowsAsync<BusinessException>(() => CloudService.ConnectInBrowserAsync(server, _opened.Add, new Report<CloudCode>(_ => decide())));
        Assert.Equal(CloudService.AddressField, refused.Field);
        return refused.Message;
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var round = 0; round < 500 && !condition(); round++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
