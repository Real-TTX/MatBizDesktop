using System.Text.Json.Nodes;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Tests;

/// <summary>The list of a person's servers in MatCloud, from two computers with one account: what goes there (never a key), what comes to the other one, and what no trouble may change.</summary>
public sealed class ServerDirectoryTests : IDisposable
{
    private const string Server = "https://biz.example.com";
    private const string OtherServer = "https://erp.example.org";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly FakeMatBiz _biz = new();
    private readonly Computer _anna;
    private readonly Computer _office;

    public ServerDirectoryTests()
    {
        (_anna, _office) = (new Computer(_data, "ANNA-PC"), new Computer(_data, "OFFICE-MAC"));
        SitAt(_anna);
    }

    public void Dispose()
    {
        _biz.Dispose();
        _cloud.Dispose();
        _data.Dispose();
    }

    [Fact]
    public async Task A_server_connected_here_is_offered_on_the_other_computer_without_its_key()
    {
        await SignInAtTheCloud();
        await Connect(Server);
        await ServerDirectory.SettledAsync();

        SitAt(_office);
        Assert.Empty(ServerDirectory.ListOffered());
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        var offered = Assert.Single(ServerDirectory.ListOffered());
        Assert.Equal((Server, "MatBiz", SampleCompany.Id, SampleCompany.Name), (offered.ServerUrl, offered.ServerName, offered.CompanyId!.Value, offered.CompanyName));

        // it is offered and no more: nothing here is connected, and the server was not asked by this computer
        Assert.Empty(ConnectionService.List());
        Assert.Equal(1, _biz.Calls.Count(call => call.Name == "POST device/start"));

        // the person signs in there: a key of this computer's own, and the offer is taken
        var connection = await Connect(offered.ServerUrl);
        Assert.NotEqual(FakeMatBiz.Key, DeviceKeys.Read(connection.KeyId, "memory"));
        Assert.Empty(ServerDirectory.ListOffered());
        await ServerDirectory.SettledAsync();
        AssertOnlyAddressNameAndCompany();
    }

    [Fact]
    public async Task What_is_sent_has_only_the_address_the_name_and_the_company()
    {
        // connected before the sign-in at MatCloud, with everything that can happen to a connection
        var connection = await Connect(Server);
        await Connect(OtherServer);
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        await ConnectionService.OpenAsync(connection.Id);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await ServerDirectory.SettledAsync();
        await ConnectionService.ReconnectAsync(connection.Id, Server, _ => { }, new Report<MatDeviceStart>(_ => _biz.Approve()));
        await ConnectionService.CheckAsync(connection.Id);
        await CloudService.CheckAsync();
        await ConnectionService.DisconnectAsync(connection.Id);
        await ServerDirectory.SettledAsync();

        AssertOnlyAddressNameAndCompany();
        var names = Sent().Select(entry => entry["companyName"]!.GetValue<string>()).ToHashSet();
        Assert.Equal([SampleCompany.OtherName, SampleCompany.Name], names.Order()); // the company that is worked in goes along
    }

    [Fact]
    public async Task Disconnecting_a_server_removes_it_from_the_list_but_not_from_other_computers()
    {
        await SignInAtTheCloud();
        var here = await Connect(Server);
        await Connect(OtherServer);
        await ServerDirectory.SettledAsync();

        SitAt(_office);
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        Assert.Equal([Server, OtherServer], ServerDirectory.ListOffered().Select(server => server.ServerUrl).Order());
        await Connect(OtherServer);
        await ServerDirectory.SettledAsync();

        SitAt(_anna);
        Assert.True(await ConnectionService.DisconnectAsync(here.Id));
        await ConnectionService.DisconnectAsync(ConnectionService.List().Single().Id);
        await ServerDirectory.SettledAsync();
        Assert.All(_cloud.Items.Where(item => item["key"]!.GetValue<string>() == here.Id.ToString()), item => Assert.True(item["isDeleted"]!.GetValue<bool>() && item["data"] is null));

        SitAt(_office);
        await ServerDirectory.SyncAsync();
        Assert.Empty(ServerDirectory.ListOffered()); // the first server is gone from the list …
        Assert.Equal(OtherServer, Assert.Single(ConnectionService.List()).ServerUrl); // … and the connection of this computer is untouched
        Assert.Equal(ConnectionState.Connected, (await ConnectionService.CheckAsync(ConnectionService.Current!.Id)).State);

        // what this computer has is offered to the one that disconnected
        SitAt(_anna);
        await ServerDirectory.SyncAsync();
        Assert.Equal(OtherServer, Assert.Single(ServerDirectory.ListOffered()).ServerUrl);
    }

    [Fact]
    public async Task Signing_out_of_MatCloud_keeps_every_server_connection()
    {
        await SignInAtTheCloud();
        await Connect(Server);
        await Connect(OtherServer);
        await ServerDirectory.SettledAsync();
        var before = ConnectionService.List();

        Assert.True(await CloudService.DisconnectAsync());
        Assert.Equal(before, ConnectionService.List());
        Assert.NotNull(Session.Client);
        Assert.Equal(ConnectionState.Connected, (await ConnectionService.CheckAsync(before[0].Id)).State);
        Assert.Empty(ServerDirectory.ListOffered());

        // the entries stay for the person's other computers, and nothing more is sent
        Assert.Equal(2, _cloud.Items.Count(item => !item["isDeleted"]!.GetValue<bool>()));
        var asked = _cloud.Calls.Count;
        await ConnectionService.DisconnectAsync(before[0].Id);
        await ServerDirectory.SyncAsync();
        Assert.Equal(asked, _cloud.Calls.Count);

        // removed in the browser: the same
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        _cloud.RemoveDevices();
        await CloudService.CheckAsync();
        Assert.Equal(CloudState.Lost, CloudService.Status);
        Assert.Equal(before[1].Id, Assert.Single(ConnectionService.List()).Id);
        Assert.NotNull(Session.Client);
    }

    [Fact]
    public async Task Without_the_network_nothing_changes_and_what_happened_is_sent_later()
    {
        await SignInAtTheCloud();
        var gone = await Connect(Server);
        await ServerDirectory.SettledAsync();
        SitAt(_office);
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();

        _cloud.IsReachable = false;
        await Connect(OtherServer);
        await ServerDirectory.SettledAsync();
        Assert.Equal(Server, Assert.Single(ServerDirectory.ListOffered()).ServerUrl); // still offered, as of the last time
        await Assert.ThrowsAsync<BusinessException>(() => ServerDirectory.SyncAsync());
        Assert.True(CloudService.IsConnected);

        SitAt(_anna);
        Assert.True(await ConnectionService.DisconnectAsync(gone.Id));
        await ServerDirectory.SettledAsync();
        Restart(_anna); // the end of a connection is kept over a new start of the program
        _cloud.IsReachable = true;
        await CloudService.StartAsync();
        Assert.Equal(CloudState.Connected, CloudService.Status);
        SitAt(_office);
        await CloudService.StartAsync();
        Assert.Empty(ServerDirectory.ListOffered());
        SitAt(_anna);
        await ServerDirectory.SyncAsync();
        Assert.Equal(OtherServer, Assert.Single(ServerDirectory.ListOffered()).ServerUrl);
    }

    [Fact]
    public async Task Signing_in_again_with_the_same_account_still_tells_of_a_server_disconnected_meanwhile()
    {
        await SignInAtTheCloud();
        var gone = await Connect(Server);
        await Connect(OtherServer);
        await ServerDirectory.SettledAsync();
        _cloud.RemoveDevices();
        await CloudService.CheckAsync();
        Assert.Equal(CloudState.Lost, CloudService.Status);
        Assert.True(await ConnectionService.DisconnectAsync(gone.Id)); // nobody can be told now
        await ServerDirectory.SettledAsync();

        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        Assert.True(_cloud.Items.Single(item => item["key"]!.GetValue<string>() == gone.Id.ToString())["isDeleted"]!.GetValue<bool>());
        Assert.Empty(ServerDirectory.ListOffered());

        // another account hears nothing of it
        var entries = _cloud.Items.Count;
        _cloud.IsReachable = false;
        Assert.True(await ConnectionService.DisconnectAsync(ConnectionService.List().Single().Id));
        await ServerDirectory.SettledAsync();
        _cloud.IsReachable = true;
        _cloud.Account = "ben@klangwerk.example";
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        Assert.Equal(entries, _cloud.Items.Count);
    }

    [Fact]
    public async Task A_list_that_cannot_be_written_leaves_the_new_connection_and_its_key_alone()
    {
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        AppStore.Execute("DROP TABLE CloudServer");
        var connection = await Connect(Server);
        Assert.Equal(connection.Id, Assert.Single(ConnectionService.List()).Id);
        Assert.DoesNotContain(_biz.Calls, call => call.Name.StartsWith("DELETE", StringComparison.Ordinal)); // the server still knows the key
        Assert.Equal(ConnectionState.Connected, (await ConnectionService.CheckAsync(connection.Id)).State);
        await Assert.ThrowsAsync<BusinessException>(() => ServerDirectory.SyncAsync()); // a sentence, and nothing that ends the program
        await CloudService.StartAsync();
        Assert.True(CloudService.IsConnected);

        // the store works again: the next sync tells what was missed
        Restart(_anna);
        await ServerDirectory.SyncAsync();
        Assert.Contains(connection.Id.ToString(), Assert.Single(_cloud.Items)["key"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_word_of_this_computer_counts_for_its_own_entry_whatever_its_clock_says()
    {
        AppClock.Pin(new DateTimeOffset(2027, 6, 1, 8, 0, 0, TimeSpan.Zero)); // the clock was ahead
        await SignInAtTheCloud();
        var connection = await Connect(Server);
        await ServerDirectory.SettledAsync();
        AppClock.Pin(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero)); // and is right again
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await ServerDirectory.SettledAsync();
        Assert.Contains(SampleCompany.OtherName, Assert.Single(_cloud.Items)["data"]!.GetValue<string>());

        // a new sign-in knows nothing of the time of before
        await CloudService.DisconnectAsync();
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        await ConnectionService.DisconnectAsync(connection.Id);
        await ServerDirectory.SettledAsync();
        Assert.True(Assert.Single(_cloud.Items)["isDeleted"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Entries_this_program_cannot_use_are_left_out_and_each_address_is_offered_once()
    {
        var time = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        _cloud.PageSize = 2; // several answers
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000101", """{"serverUrl":"https://biz.example.com","serverName":"MatBiz","companyName":"Old name","later":{"field":1}}""", time);
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000102", """{"serverUrl":"https://biz.example.com/","serverName":"MatBiz","companyName":"New name"}""", time.AddDays(1));
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000103", """{"serverUrl":"https://erp.example.org"}""", time);
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000104", """{"serverUrl":"http://biz.example.net"}""", time); // the key would go in the open
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000105", """{"serverUrl":"file:///C:/x"}""", time);
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000106", "no json", time);
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000107", null, time);
        _cloud.Put("servers", "no-id", """{"serverUrl":"https://a.example.com"}""", time);
        _cloud.Put("views", "0198c1a0-0000-7000-8000-000000000108", """{"serverUrl":"https://b.example.com"}""", time);
        await SignInAtTheCloud();
        await ServerDirectory.SettledAsync();
        Assert.Equal([("New name", "biz.example.com"), ("erp.example.org", "erp.example.org")], ServerDirectory.ListOffered().Select(server => (server.Title, server.Host)));

        // and what is gone there is gone here
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000103", null, time.AddDays(2));
        await ServerDirectory.SyncAsync();
        Assert.Equal("New name", Assert.Single(ServerDirectory.ListOffered()).Title);
    }

    [Fact]
    public async Task Another_account_sees_nothing_of_the_one_before()
    {
        await SignInAtTheCloud();
        _cloud.Put("servers", "0198c1a0-0000-7000-8000-000000000101", """{"serverUrl":"https://biz.example.com"}""", new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        await ServerDirectory.SyncAsync();
        Assert.Single(ServerDirectory.ListOffered());
        _cloud.Account = "ben@klangwerk.example";
        await SignInAtTheCloud();
        Assert.Empty(ServerDirectory.ListOffered());
        await ServerDirectory.SettledAsync();
        Assert.Empty(ServerDirectory.ListOffered());
    }

    [Fact]
    public async Task Only_a_change_of_the_list_asks_MatCloud()
    {
        await SignInAtTheCloud();
        var connection = await Connect(Server);
        await ServerDirectory.SettledAsync();
        var asked = _cloud.Calls.Count;
        await ConnectionService.CheckAsync(connection.Id); // every quarter of an hour, by itself
        await ServerDirectory.SettledAsync();
        Assert.Equal(asked, _cloud.Calls.Count);
    }

    /// <summary>On every byte that went to MatCloud: no key of a server, none of the sign-in, and in the entries no other field than the four.</summary>
    private void AssertOnlyAddressNameAndCompany()
    {
        Assert.All(_cloud.Calls, call =>
        {
            Assert.DoesNotContain("mbz_", call.Body ?? "");
            Assert.DoesNotContain("mbz_", call.Head);
            Assert.DoesNotContain("secret-code-of-the-device", call.Body ?? "");
            Assert.DoesNotContain(FakeCloud.KeyStart, call.Body ?? "");
            Assert.DoesNotContain("memory", call.Body ?? ""); // what the key store returned
            Assert.DoesNotContain("anna@", call.Body ?? ""); // the account at the server is nobody's business either
        });
        Assert.DoesNotContain(_cloud.Items, item => item.ToJsonString().Contains("mbz_", StringComparison.Ordinal));
        var sent = Sent();
        Assert.NotEmpty(sent);
        Assert.All(sent, entry => Assert.Equal(["companyId", "companyName", "serverName", "serverUrl"], entry.Select(field => field.Key).Order()));
    }

    /// <summary>The data of every entry that was sent.</summary>
    private List<JsonObject> Sent() =>
    [
        .. _cloud.Calls.Where(call => call.Name == "POST /api/v1/sync/push")
            .SelectMany(call => JsonNode.Parse(call.Body!)!["items"]!.AsArray())
            .Select(item => item!["data"]?.GetValue<string>()).OfType<string>()
            .Select(data => JsonNode.Parse(data)!.AsObject()),
    ];

    private async Task SignInAtTheCloud() =>
        Assert.NotNull(await CloudService.ConnectInBrowserAsync(FakeCloud.Server, _ => { }, new Report<CloudCode>(_ => _cloud.Approve())));

    private async Task<Connection> Connect(string server) =>
        Assert.IsType<Connection>(await ConnectionService.ConnectAsync(server, _ => { }, new Report<MatDeviceStart>(_ => _biz.Approve())));

    /// <summary>The program of the computer before has ended; what is stored on this one is there.</summary>
    private static void SitAt(Computer computer) => Restart(computer);

    private static void Restart(Computer computer)
    {
        Session.Reset();
        Database.Close();
        AppPaths.UseDirectoryForTests(computer.Folder);
        SettingsStore.Reset();
        CloudService.Reset();
        DeviceKeys.UseStoreForTests(computer.Keys);
        CloudKeys.UseStoreForTests(computer.CloudKeys);
        AppInfo.Pin("0.1.42", "release", buildNumber: 42, machineName: computer.Name);
    }

    private sealed class Computer(TestData data, string name)
    {
        public string Name => name;

        public string Folder { get; } = Path.Combine(data.Folder, name);

        public MatTokenStore Keys { get; } = MatTokenStore.InMemory();

        public MatTokenStore CloudKeys { get; } = MatTokenStore.InMemory();
    }
}
