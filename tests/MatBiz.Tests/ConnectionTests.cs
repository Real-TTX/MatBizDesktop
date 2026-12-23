using System.Net;
using MatBiz.Contracts.Client;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Tests;

/// <summary>A computer and its MatBiz servers: signing in in the browser, checking, choosing the company, disconnecting – and what must never happen to the key or to a newer choice.</summary>
public sealed class ConnectionTests : IDisposable
{
    private const string Server = "https://biz.example.com";
    private const string OtherServer = "https://erp.example.org";

    private readonly TestData _data = new();
    private readonly FakeMatBiz _biz = new();
    private readonly List<string> _opened = [];

    public void Dispose()
    {
        _biz.Dispose();
        _data.Dispose();
    }

    [Fact]
    public async Task This_computer_signs_in_in_the_browser_and_gets_its_own_key()
    {
        AppInfo.Pin("0.1.42", "release", buildNumber: 42);
        ServerHttp.UseHandlerForTests(_biz, ServerHttp.DelayForTests); // the client is made once, with the version of then
        MatDeviceStart? shown = null;
        var signIn = ConnectionService.ConnectAsync(" biz.example.com/Account/Login?x=1 ", _opened.Add, new Report<MatDeviceStart>(start => shown = start));
        await Until(() => _biz.Calls.Any(call => call.Name == "POST device/poll")); // asked once: nobody decided yet
        Assert.Equal(FakeMatBiz.UserCode, shown!.UserCode);
        Assert.Equal([$"{Server}/Account/Devices/Link?code=WXYZ-1234"], _opened);
        Assert.Empty(ConnectionService.List());

        _biz.Approve();
        var connection = await signIn;
        Assert.Equal((Server, "MatBiz", "anna@klangwerk.example", ConnectionState.Connected, true),
            (connection!.ServerUrl, connection.ServerName, connection.AccountName, connection.State, connection.IsOpen));
        Assert.Equal(connection, Assert.Single(ConnectionService.List()));
        Assert.Equal((SampleCompany.Id, SampleCompany.Name), (connection.CompanyId, connection.CompanyName));
        Assert.NotNull(connection.CheckedAt);

        // me is read, and the pages may ask
        Assert.Equal("Klangwerk HiFi GmbH", Session.Company?.Name);
        Assert.True(Session.HasModule("contacts") && Session.Can("contacts.write") && Session.Has("documents.filing"));
        Assert.False(Session.HasModule("stock") || Session.Can("stock.read") || Session.Has("stock.none"));

        // what the server got: the program, the name of this computer, its system; and later the key of this computer
        Assert.Equal("matbiz-desktop", _biz.LastSignIn!["client"]!.GetValue<string>());
        Assert.StartsWith("MatBiz · ", _biz.LastSignIn["deviceName"]!.GetValue<string>());
        if (!OperatingSystem.IsLinux())
        {
            var platform = OperatingSystem.IsMacOS() ? "macos" : "windows";
            Assert.Equal(platform, _biz.LastSignIn["platform"]!.GetValue<string>());
            Assert.All(_biz.Calls, call => Assert.Equal($"MatBiz/42 ({platform})", call.UserAgent));
        }

        Assert.All(_biz.Calls, call => Assert.Equal(call.Name.Contains("device/", StringComparison.Ordinal) ? null : FakeMatBiz.Key, call.Key));
    }

    [Fact]
    public async Task A_denied_or_expired_sign_in_and_an_old_server_are_told_in_german()
    {
        Assert.Equal("Du hast diesen Computer im Browser abgelehnt.", await Refusal(_biz.Deny));
        Assert.Equal("Der Code ist abgelaufen, melde dich noch einmal an.", await Refusal(_biz.Expire));
        _biz.KeyInstead = "abc_other";
        Assert.Equal("Der Server hat keinen gültigen Schlüssel geschickt.", await Refusal(_biz.Approve));
        _biz.KeyInstead = "mbz_two\r\nlines"; // .NET would name it in the text of an error
        Assert.Equal("Der Server hat keinen gültigen Schlüssel geschickt.", await Refusal(_biz.Approve));
        _biz.KeyInstead = null;
        _biz.SupportsSignIn = false;
        Assert.Equal("Dieser Server kennt die Anmeldung im Browser noch nicht.", await Refusal(() => { }));
        _biz.IsReachable = false;
        Assert.Equal("Der Server ist unter dieser Adresse nicht erreichbar.", await Refusal(() => { }));
        Assert.Empty(ConnectionService.List());
        Assert.Null(Session.Client);
    }

    [Theory]
    [InlineData("", "Gib die Adresse deines Servers ein.")]
    [InlineData("https://", "Das ist keine Adresse eines Servers.")]
    [InlineData("ftp://biz.example.com", "Das ist keine Adresse eines Servers.")]
    [InlineData("file:///C:/biz", "Das ist keine Adresse eines Servers.")]
    [InlineData("http://biz.example.com", "Diese Adresse braucht https.")]
    [InlineData("http://8.8.8.8", "Diese Adresse braucht https.")]
    [InlineData("http://172.32.0.1", "Diese Adresse braucht https.")]
    [InlineData("http://192.169.0.1", "Diese Adresse braucht https.")]
    [InlineData("http://[2001:db8::1]", "Diese Adresse braucht https.")]
    [InlineData("http://[::ffff:8.8.8.8]", "Diese Adresse braucht https.")]
    [InlineData("http://nas.local.example.com", "Diese Adresse braucht https.")]
    [InlineData("http://localhost@biz.example.com", "Diese Adresse braucht https.")]
    public async Task An_address_that_is_none_or_would_send_the_key_in_the_open_is_refused_before_any_call(string typed, string sentence)
    {
        var refused = await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.ConnectAsync(typed, _opened.Add));
        Assert.Equal((sentence, ConnectionService.AddressField), (refused.Message, refused.Field));
        Assert.Empty(_biz.Calls);
    }

    [Theory]
    [InlineData("biz.example.com", "https://biz.example.com")]
    [InlineData("  HTTPS://Biz.Example.com:443/Sales/Orders?id=1#x  ", "https://biz.example.com")]
    [InlineData("https://anna:secret@biz.example.com:8443/", "https://biz.example.com:8443")]
    [InlineData("http://localhost:2501", "http://localhost:2501")]
    [InlineData("http://127.0.0.1", "http://127.0.0.1")]
    [InlineData("http://10.0.0.7:2501", "http://10.0.0.7:2501")]
    [InlineData("http://172.16.0.1", "http://172.16.0.1")]
    [InlineData("http://172.31.255.1", "http://172.31.255.1")]
    [InlineData("http://192.168.1.20", "http://192.168.1.20")]
    [InlineData("http://169.254.3.4", "http://169.254.3.4")]
    [InlineData("http://[::1]:2501", "http://[::1]:2501")]
    [InlineData("http://[fd12:3456::1]", "http://[fd12:3456::1]")]
    [InlineData("http://[fc00::1]", "http://[fc00::1]")]
    [InlineData("http://[fe80::1]", "http://[fe80::1]")]
    [InlineData("http://nas.local", "http://nas.local")]
    [InlineData("http://server", "http://server")]
    public void An_address_is_https_and_http_only_in_the_own_network(string typed, string address) => Assert.Equal(address, ServerAddress.Parse(typed));

    [Fact]
    public async Task A_redirect_never_gets_the_key()
    {
        var connection = await SignIn();
        _biz.RedirectTo = "https://elsewhere.example.net/api/apps/v1/me";
        var told = await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.CheckAsync(connection.Id));
        Assert.Equal("An dieser Adresse antwortet kein MatBiz-Server.", told.Message);
        Assert.False(await ConnectionService.DisconnectAsync(connection.Id));
        await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.ConnectAsync(OtherServer, _opened.Add));
        Assert.DoesNotContain(_biz.Calls, call => call.Host == "elsewhere.example.net");

        // the fake stands in for the handler, which would follow the redirect: the one MatBiz really uses does not
        using var handler = ServerHttp.NewHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public async Task The_key_never_appears_in_the_database_file_the_log_or_a_message()
    {
        var connection = await SignIn();
        var texts = new List<string> { connection.ToString(), Session.Client!.ToString()!, Session.Ask()!.ToString(), Session.Access!.ToString()! };
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        foreach (var trouble in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.TooManyRequests, HttpStatusCode.Forbidden, HttpStatusCode.NotFound })
        {
            _biz.Trouble = trouble; // the words of the server name the key
            texts.Add((await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.CheckAsync(connection.Id))).ToString());
            Assert.False(await ConnectionService.DisconnectAsync(connection.Id));
        }

        _biz.Trouble = null;
        _biz.IsReachable = false;
        texts.Add((await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.CheckAsync(connection.Id))).ToString());
        _biz.IsReachable = true;
        texts.Add((await Reconnect(connection.Id))!.ToString());
        texts.Add(await Refusal(_biz.Deny));
        _biz.RemoveDevice();
        texts.Add((await ConnectionService.CheckAsync(connection.Id)).ToString());
        Assert.All(texts, text => Assert.DoesNotContain("mbz_", text));
        Assert.All(texts, text => Assert.DoesNotContain("Words of the server", text));

        // the files as they lie on the disk while MatBiz runs: the database, its journal, the logs
        var files = Directory.EnumerateFiles(AppPaths.DataDirectory, "*", SearchOption.AllDirectories).ToList();
        Assert.Contains(AppPaths.DatabaseFile, files);
        Assert.Contains(files, file => file.EndsWith(".log", StringComparison.Ordinal));
        foreach (var file in files)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            var content = await reader.ReadToEndAsync();
            Assert.DoesNotContain("mbz_", content);
            Assert.DoesNotContain("secret-code-of-the-device", content);
        }
    }

    [Fact]
    public async Task A_device_removed_on_the_server_is_lost_and_reconnecting_replaces_the_key()
    {
        var connection = await SignIn();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        _biz.RemoveDevice();
        var lost = await ConnectionService.CheckAsync(connection.Id);
        Assert.Equal(ConnectionState.Lost, lost.State);
        Assert.Null(Session.Client); // nobody uses the dead key any more
        Assert.False(Session.HasModule("contacts"));
        Assert.Equal(SampleCompany.OtherName, ConnectionService.Current?.CompanyName); // the row stays, with what it was

        // a sign-in that does not work changes nothing
        Assert.Equal("Du hast diesen Computer im Browser abgelehnt.", await Refusal(_biz.Deny, connection.Id));
        Assert.Equal(lost, ConnectionService.Find(connection.Id));

        var again = await Reconnect(connection.Id);
        Assert.Equal((connection.Id, ConnectionState.Connected, true), (again!.Id, again.State, again.IsOpen));
        Assert.Equal(SampleCompany.OtherId, again.CompanyId); // the same account keeps its company
        Assert.Equal(SampleCompany.OtherName, Session.Company?.Name);
        Assert.Equal("mbz_test2", _biz.Calls[^1].Key);
        Assert.Equal(["mbz_test2"], _biz.ValidKeys);
        Assert.Null(DeviceKeys.Read(connection.KeyId, "")); // the old key is gone from this computer
        Assert.Single(ConnectionService.List());
    }

    [Fact]
    public async Task A_server_without_the_sign_in_refuses_a_lost_computer_and_leaves_a_connected_one_alone()
    {
        var connection = await SignIn();
        _biz.SupportsSignIn = false;
        await Refusal(() => { }, connection.Id);
        Assert.Equal(ConnectionState.Connected, ConnectionService.Find(connection.Id)!.State); // its key still works
        _biz.RemoveDevice();
        await ConnectionService.CheckAsync(connection.Id);
        await Refusal(() => { }, connection.Id);
        Assert.Equal(ConnectionState.Refused, ConnectionService.Find(connection.Id)!.State);
    }

    [Theory]
    [InlineData(Server)] // another account at the same server
    [InlineData(OtherServer)] // the same person at another server
    public async Task Signing_in_with_another_account_or_server_drops_what_belonged_to_the_old_one(string server)
    {
        var connection = await SignIn();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        if (server == Server)
        {
            _biz.Account = "ben@klangwerk.example";
        }

        // while the person is in the browser, and when it fails, the old connection works on
        var client = Session.Client;
        await Refusal(_biz.Deny, connection.Id, server);
        Assert.Same(client, Session.Client);
        Assert.Equal("mbz_test", (await KeyInUse())!);

        var again = await Reconnect(connection.Id, server);
        Assert.Equal((connection.Id, server, SampleCompany.Id), (again!.Id, again.ServerUrl, again.CompanyId)); // not the company of the old account
        Assert.Equal(SampleCompany.Name, Session.Company?.Name);
        Assert.Equal(_biz.Account, Session.Me?.Person?.Email);
        Assert.Equal("mbz_test2", (await KeyInUse())!);
        Assert.Contains(_biz.Calls, call => call is { Name: "DELETE device", Key: "mbz_test", Host: "biz.example.com" }); // nobody has the old key any more: it ends at its server
        Assert.Equal(["mbz_test2"], _biz.ValidKeys);
        Assert.Null(DeviceKeys.Read(connection.KeyId, ""));
        Assert.Single(ConnectionService.List());
    }

    [Fact]
    public async Task The_same_account_is_connected_once()
    {
        var first = await SignIn();
        var second = await SignIn(OtherServer);
        Assert.Equal([false, true], ConnectionService.List().Select(connection => connection.IsOpen)); // exactly one is open: the newest
        Assert.Equal("erp.example.org", ConnectionService.Current!.Host);

        // signing in at the first server again takes the place of its connection
        var again = await SignIn();
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(2, ConnectionService.List().Count);

        // moving the second connection to the first server replaces the other one: the server has one device per account and computer
        var moved = await Reconnect(second.Id, Server);
        Assert.Equal(moved, Assert.Single(ConnectionService.List()));
        Assert.True(moved!.IsOpen);
    }

    [Fact]
    public async Task Disconnecting_removes_key_and_row_on_this_computer()
    {
        var connection = await SignIn();
        Assert.Equal(FakeMatBiz.Key, DeviceKeys.Read(connection.KeyId, ""));
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id));
        Assert.Equal("DELETE device", _biz.Calls[^1].Name); // the server knows it first
        Assert.Empty(_biz.ValidKeys);
        Assert.Empty(ConnectionService.List());
        Assert.Null(DeviceKeys.Read(connection.KeyId, ""));
        Assert.Null(Session.Me);
        Assert.Null(Session.Client);
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id)); // twice is no error
    }

    [Fact]
    public async Task A_server_that_does_not_answer_leaves_the_choice_to_disconnect_only_here()
    {
        var connection = await SignIn();
        _biz.IsReachable = false;
        Assert.False(await ConnectionService.DisconnectAsync(connection.Id));
        Assert.Equal(connection, Assert.Single(ConnectionService.List())); // nothing happened yet
        Assert.NotNull(Session.Client);
        _biz.IsReachable = true;
        _biz.Trouble = HttpStatusCode.ServiceUnavailable;
        Assert.False(await ConnectionService.DisconnectAsync(connection.Id));

        var calls = _biz.Calls.Count;
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id, onlyHere: true));
        Assert.Equal(calls, _biz.Calls.Count);
        Assert.Empty(ConnectionService.List());
        Assert.Null(DeviceKeys.Read(connection.KeyId, ""));
    }

    [Fact]
    public async Task A_device_the_server_removed_already_disconnects_without_a_question()
    {
        var connection = await SignIn();
        _biz.RemoveDevice(); // the program does not know it yet: the server answers 401
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id));
        Assert.Empty(ConnectionService.List());

        // and a lost one also without the server
        connection = await SignIn();
        _biz.RemoveDevice();
        await ConnectionService.CheckAsync(connection.Id);
        _biz.IsReachable = false;
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id));
        Assert.Empty(ConnectionService.List());
    }

    [Fact]
    public async Task When_the_open_connection_goes_the_oldest_of_the_others_opens()
    {
        await SignIn();
        var second = await SignIn(OtherServer);
        await ConnectionService.DisconnectAsync(second.Id);
        var left = Assert.Single(ConnectionService.List());
        Assert.True(left.IsOpen);
        Assert.Equal(left.Id, Session.ConnectionId);
        Assert.Equal("Klangwerk HiFi GmbH", Session.Company?.Name);
    }

    [Fact]
    public async Task The_chosen_company_is_kept_and_sent_as_header_with_every_call()
    {
        var connection = await SignIn();
        var changes = 0;
        void Count(object? sender, EventArgs e) => changes++;
        Session.Changed += Count;
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Session.Changed -= Count;
        Assert.Equal(1, changes);
        Assert.Equal(SampleCompany.OtherId.ToString("D"), _biz.LastCompanyHeader);
        Assert.False(Session.Has("documents.filing")); // rights, modules and features are the ones of the new company
        Assert.False(Session.Can("contacts.write"));

        // another start of the program
        Restart();
        await ConnectionService.OpenLastAsync();
        Assert.Equal(SampleCompany.OtherName, Session.Company?.Name);
        Assert.Equal(SampleCompany.OtherId.ToString("D"), _biz.LastCompanyHeader);
        await Session.Client!.GetAsync("me", MatBizJson.Default.MeDto);
        Assert.Equal(SampleCompany.OtherId.ToString("D"), _biz.LastCompanyHeader);

        // the person may no longer work there: the first company the server names
        _biz.Companies = [new MeCompanyChoiceDto(SampleCompany.Id, SampleCompany.Name)];
        _biz.LastCompany = null;
        await Session.RefreshAsync();
        Assert.Equal(SampleCompany.Name, Session.Company?.Name);
        Assert.Equal(SampleCompany.Id.ToString("D"), _biz.LastCompanyHeader);
        Assert.Equal((SampleCompany.Id, SampleCompany.Name), (ConnectionService.Find(connection.Id)!.CompanyId, ConnectionService.Current!.CompanyName));
        await Assert.ThrowsAsync<BusinessException>(() => ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId));
    }

    [Fact]
    public async Task A_person_with_several_companies_and_no_choice_yet_starts_in_the_first_one()
    {
        _biz.LastCompany = null;
        await SignIn();
        Assert.Equal(SampleCompany.Name, Session.Company?.Name);
        Assert.True(Session.HasModule("contacts"));

        _biz.Companies = [];
        var other = await SignIn(OtherServer);
        Assert.Null(other.CompanyId);
        Assert.Null(Session.Company);
        Assert.NotNull(Session.Me);
    }

    [Fact]
    public async Task An_answer_for_the_company_before_never_overwrites_the_one_chosen_last()
    {
        var third = Guid.NewGuid();
        _biz.Companies = [.. SampleCompany.Me().Companies, new MeCompanyChoiceDto(third, "Dritte GmbH")];
        await SignIn();
        var seen = new List<string?>();
        void Note(object? sender, EventArgs e) => seen.Add(Session.Company?.Name);
        Session.Changed += Note;

        var held = _biz.Hold(SampleCompany.OtherId);
        var slow = ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await ConnectionService.ChooseCompanyAsync(third);
        held.SetResult();
        await slow;
        Assert.Equal(["Dritte GmbH"], seen); // once, and the slow answer changed nothing
        Assert.Equal((third, "Dritte GmbH"), (ConnectionService.Current!.CompanyId, ConnectionService.Current.CompanyName));

        // choosing the company of now takes back a choice that is still on its way
        held = _biz.Hold(SampleCompany.OtherId);
        slow = ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await ConnectionService.ChooseCompanyAsync(third);
        held.SetResult();
        await slow;
        Assert.Equal("Dritte GmbH", Session.Company?.Name);

        // a refresh of the old company that comes after the switch
        held = _biz.Hold(third);
        var refresh = Session.RefreshAsync();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        var client = Session.Client!;
        held.SetResult();
        await refresh;
        Assert.True(Session.IsCurrent(client));
        Assert.Equal((SampleCompany.Name, SampleCompany.Id), (Session.Company?.Name, ConnectionService.Current.CompanyId));
        Session.Changed -= Note;
        Assert.Equal(["Dritte GmbH", SampleCompany.Name], seen);
    }

    [Fact]
    public async Task An_answer_that_comes_after_disconnecting_or_opening_another_connection_is_dropped()
    {
        var first = await SignIn();
        var held = _biz.Hold(SampleCompany.Id);
        var check = Session.RefreshAsync();
        await ConnectionService.DisconnectAsync(first.Id);
        held.SetResult();
        await check;
        Assert.Null(Session.Me);
        Assert.Null(Session.Client);
        Assert.Empty(ConnectionService.List());

        // the same with a company that was being chosen
        first = await SignIn();
        held = _biz.Hold(SampleCompany.OtherId);
        var choice = ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        await ConnectionService.DisconnectAsync(first.Id);
        held.SetResult();
        await choice;
        Assert.Null(Session.Me);
        Assert.Empty(ConnectionService.List());

        // two connections: the slow answer of the older one does not close or change the newer one, not even its 401
        first = await SignIn();
        var second = await SignIn(OtherServer);
        await ConnectionService.OpenAsync(first.Id);
        held = _biz.Hold(SampleCompany.Id);
        check = Session.RefreshAsync();
        await ConnectionService.OpenAsync(second.Id);
        held.SetResult();
        await check;
        Assert.Equal(second.Id, Session.ConnectionId);
        Assert.Equal(second.Id, ConnectionService.Current!.Id);
        Assert.NotNull(Session.Me);
    }

    [Fact]
    public async Task An_older_question_answered_late_does_not_overwrite_the_newer_answer()
    {
        await SignIn();
        var held = _biz.Hold(SampleCompany.Id);
        var older = Session.RefreshAsync(); // answered with the documents, but on its way for long
        _biz.Companies = [new MeCompanyChoiceDto(SampleCompany.Id, "Klangwerk AG")];
        await Session.RefreshAsync();
        Assert.Equal("Klangwerk AG", Session.Company?.Name);
        held.SetResult();
        await older;
        Assert.Equal("Klangwerk AG", Session.Company?.Name);
    }

    [Fact]
    public async Task A_cancelled_sign_in_leaves_nothing_behind()
    {
        using var cancel = new CancellationTokenSource();
        var signIn = ConnectionService.ConnectAsync(Server, _opened.Add, null, cancel.Token);
        await Until(() => _biz.Calls.Any(call => call.Name == "POST device/poll"));
        await cancel.CancelAsync();
        Assert.Null(await signIn);
        Assert.Empty(ConnectionService.List());

        // the person allowed it, but the first answer did not come: the key nobody keeps ends at the server
        _biz.Trouble = HttpStatusCode.InternalServerError;
        Assert.Equal("Der Server hat gerade ein Problem, versuch es später noch einmal.", await Refusal(_biz.Approve));
        Assert.Equal("DELETE device", _biz.Calls[^1].Name);
        Assert.Empty(ConnectionService.List());
        Assert.Null(Session.Client);
    }

    [Fact]
    public async Task The_start_of_the_program_reads_who_is_signed_in_and_again_every_quarter_of_an_hour()
    {
        var start = new DateTimeOffset(2026, 12, 14, 8, 47, 0, TimeSpan.Zero);
        AppClock.Pin(start);
        Assert.False(Session.IsDue); // nothing is open
        var connection = await SignIn();
        Assert.False(Session.IsDue);
        AppClock.Pin(start.AddMinutes(14));
        Assert.False(Session.IsDue);
        AppClock.Pin(start.AddMinutes(15));
        Assert.True(Session.IsDue);
        await Session.RefreshAsync();
        Assert.False(Session.IsDue);
        Assert.Equal(start.AddMinutes(15), ConnectionService.Find(connection.Id)!.CheckedAt);

        // a start without the network: the connection is open, its company known, and MatBiz asks again soon
        Restart();
        _biz.IsReachable = false;
        await ConnectionService.OpenLastAsync();
        Assert.NotNull(Session.Client);
        Assert.Null(Session.Me);
        Assert.True(Session.IsDue);
        Assert.Equal((SampleCompany.Name, ConnectionState.Connected), (ConnectionService.Current!.CompanyName, ConnectionService.Current.State));
        _biz.IsReachable = true;
        await Session.RefreshAsync();
        Assert.NotNull(Session.Me);
    }

    [Fact]
    public async Task A_key_that_is_gone_from_this_computer_asks_for_a_new_sign_in()
    {
        var connection = await SignIn();
        DeviceKeys.Delete(connection.KeyId);
        Restart();
        await ConnectionService.OpenLastAsync();
        Assert.Equal(ConnectionState.Lost, ConnectionService.Current!.State);
        Assert.Null(Session.Client);
        Assert.Equal(ConnectionState.Connected, (await Reconnect(connection.Id))!.State);
    }

    [Fact]
    public async Task A_connection_that_is_not_open_is_checked_with_its_own_key()
    {
        var first = await SignIn();
        await SignIn(OtherServer);
        var before = _biz.Calls.Count;
        Assert.Equal(ConnectionState.Connected, (await ConnectionService.CheckAsync(first.Id)).State);
        Assert.Equal(("biz.example.com", "GET me", "mbz_test"), (_biz.Calls[before].Host, _biz.Calls[before].Name, _biz.Calls[before].Key));
        Assert.Equal(OtherServer, ConnectionService.Current!.ServerUrl);
        _biz.RemoveDevice();
        Assert.Equal(ConnectionState.Lost, (await ConnectionService.CheckAsync(first.Id)).State);
        Assert.NotNull(Session.Client); // the open one was not asked
    }

    [Fact]
    public void The_sample_company_opens_without_a_server()
    {
        _biz.IsReachable = false;
        Session.OpenSample();
        Assert.Equal("Klangwerk HiFi GmbH", Session.Company?.Name);
        Assert.Equal(2, Session.Me!.Companies.Count);
        Assert.Equal("erp.klangwerk.example", ConnectionService.Current!.Host);
        Assert.Empty(_biz.Calls);
    }

    private async Task<Connection> SignIn(string server = Server)
    {
        var signIn = ConnectionService.ConnectAsync(server, _opened.Add, new Report<MatDeviceStart>(_ => _biz.Approve()));
        return Assert.IsType<Connection>(await signIn);
    }

    private Task<Connection?> Reconnect(Guid id, string server = Server) =>
        ConnectionService.ReconnectAsync(id, server, _opened.Add, new Report<MatDeviceStart>(_ => _biz.Approve()));

    /// <summary>The sentence of a sign-in that does not work; <paramref name="decide"/> is what the person does in the browser.</summary>
    private async Task<string> Refusal(Action decide, Guid? id = null, string server = Server)
    {
        var progress = new Report<MatDeviceStart>(_ => decide());
        var refused = await Assert.ThrowsAsync<BusinessException>(() => id is { } known
            ? ConnectionService.ReconnectAsync(known, server, _opened.Add, progress)
            : ConnectionService.ConnectAsync(server, _opened.Add, progress));
        Assert.Equal(ConnectionService.AddressField, refused.Field);
        return refused.Message;
    }

    private async Task<string?> KeyInUse()
    {
        await Session.RefreshAsync();
        return _biz.Calls[^1].Key;
    }

    /// <summary>The program ends and starts again: only what is stored is left.</summary>
    private static void Restart()
    {
        Session.Reset();
        Database.Close();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var round = 0; round < 500 && !condition(); round++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    /// <summary>Reports at once, where it is called.</summary>
    private sealed class Report<T>(Action<T> report) : IProgress<T>
    {
        void IProgress<T>.Report(T value) => report(value);
    }
}
