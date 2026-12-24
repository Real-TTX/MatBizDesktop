using System.Net;
using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Todos;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>The menu, "Heute", the points and the search with a server that has them, has them not, is away, or does not take the key any more.</summary>
public sealed class ShellServiceTests : SyncWorld
{
    [Fact]
    public async Task The_server_answers_for_the_company_that_is_open()
    {
        await SignIn();
        var menu = await ShellService.MenuAsync();
        Assert.Equal((AnswerState.Here, 3), (menu.State, menu.Value!.Groups.Count));
        Assert.Equal(menu.Value, ShellService.LastMenu());

        var home = await ShellService.HomeAsync(HomePeriod.Quarter);
        Assert.Equal((HomePeriod.Quarter, 5), (home.Value!.Period, home.Value.Todos.Count));
        Assert.Equal("?period=quarter", Biz.CallsOf("GET home")[^1].Query);
        Assert.Equal(HomePeriod.Quarter, (await ShellService.HomeAsync()).Value!.Period); // the server knows what the person chose last
        Assert.Equal("", Biz.CallsOf("GET home")[^1].Query);

        var found = await ShellService.SearchAsync("  Nord & Süd? ");
        Assert.Equal("?q=Nord & Süd?&perType=50", Biz.CallsOf("GET search")[^1].Query);
        Assert.Empty(found.Value!.Groups);
        Assert.Equal(["contacts.contact", "sales.quote", "invoicing.invoice", "items.item"], (await ShellService.SearchAsync("nord")).Value!.Groups.Select(group => group.Type));
        Assert.All(Biz.Calls.Where(call => call.Name is "GET menu" or "GET home" or "GET search"), call => Assert.Equal((FakeMatBiz.Key, SampleCompany.Id.ToString("D")), (call.Key, call.Company)));

        // fewer than two letters are no question
        var asked = Biz.CallsOf("GET search").Count;
        Assert.Empty((await ShellService.SearchAsync(" n ")).Value!.Groups);
        Assert.Equal(asked, Biz.CallsOf("GET search").Count);
    }

    [Fact]
    public async Task A_server_without_the_endpoints_is_told_from_one_that_is_away()
    {
        Assert.Equal(AnswerState.NotReached, (await ShellService.MenuAsync()).State); // nobody is signed in
        await SignIn();
        await ShellService.MenuAsync();
        Biz.Shell.Missing.UnionWith(SampleAnswers.Paths);
        Assert.Equal((AnswerState.Missing, AnswerState.Missing), ((await ShellService.MenuAsync()).State, (await ShellService.HomeAsync()).State));
        Assert.Null(ShellService.LastMenu()); // the modules of me from now on

        Biz.Shell.Missing.Clear();
        await ShellService.MenuAsync();
        Biz.GoOffline();
        Assert.Equal((AnswerState.NotReached, AnswerState.NotReached), ((await ShellService.MenuAsync()).State, (await ShellService.HomeAsync()).State));
        Assert.NotNull(ShellService.LastMenu()); // what is known stays
        Biz.GoOnline();
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.InternalServerError, "GET home");
        Assert.Equal(AnswerState.NotReached, (await ShellService.HomeAsync()).State);
    }

    [Fact]
    public async Task A_404_that_is_none_of_MatBiz_takes_nothing_away()
    {
        await SignIn();
        await ShellService.MenuAsync();
        var known = ShellService.LastMenu();
        Assert.NotNull(known);

        // the server restarts, and the proxy before it answers in its own words
        (Biz.Trouble, Biz.TroubleCode) = (HttpStatusCode.NotFound, null);
        Assert.Equal((AnswerState.NotReached, AnswerState.NotReached, AnswerState.NotReached),
            ((await ShellService.MenuAsync()).State, (await ShellService.HomeAsync()).State, (await ShellService.SearchAsync("nord")).State));
        Assert.Same(known, ShellService.LastMenu());

        // the same status with MatBiz's own code: this server does not have it
        Biz.TroubleCode = ApiCodes.NotFound;
        Assert.Equal((AnswerState.Missing, AnswerState.Missing, AnswerState.Missing),
            ((await ShellService.MenuAsync()).State, (await ShellService.HomeAsync()).State, (await ShellService.SearchAsync("nord")).State));
        Assert.Null(ShellService.LastMenu());
    }

    [Fact]
    public async Task The_browser_opens_the_company_that_is_open_here()
    {
        await SignIn();
        Assert.Equal($"{Server}/Company/Open/{SampleCompany.Id:D}?returnUrl=%2Fstock", ShellService.WebUrlOf("/stock"));
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Assert.Equal($"{Server}/Company/Open/{SampleCompany.OtherId:D}?returnUrl=%2Fstock", ShellService.WebUrlOf("/stock"));
        Assert.Null(ShellService.WebUrlOf("//evil.example.com/"));
        Assert.Null(ShellService.WebUrlOf("https://evil.example.com/"));

        // with one company there is nothing to choose
        Biz.Companies = [.. Biz.Companies.Where(company => company.Id == SampleCompany.OtherId)];
        await Session.RefreshAsync();
        Assert.Equal($"{Server}/stock", ShellService.WebUrlOf("/stock"));
    }

    [Theory]
    [InlineData("GET menu")]
    [InlineData("GET home")]
    [InlineData("GET search")]
    public async Task An_answer_that_comes_after_the_company_changed_is_nobodys(string call)
    {
        await SignIn();
        var held = Biz.HoldCall(call);
        async Task<AnswerState> AskAsync() => call switch
        {
            "GET menu" => (await ShellService.MenuAsync()).State,
            "GET home" => (await ShellService.HomeAsync()).State,
            _ => (await ShellService.SearchAsync("nord")).State,
        };
        var answer = AskAsync();
        await Until(() => Biz.CallsOf(call).Count == 1);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        held.SetResult();
        Assert.Equal(AnswerState.Outdated, await answer);
        Assert.Null(ShellService.LastMenu()); // the menu of the first company is not the one of the second

        Assert.Equal(AnswerState.Here, await AskAsync());
        Assert.Equal(SampleCompany.OtherId.ToString("D"), Biz.CallsOf(call)[^1].Company);
    }

    [Fact]
    public async Task A_key_the_server_does_not_take_any_more_ends_the_session()
    {
        var connection = await Open();
        Biz.RemoveDevice();
        Assert.Equal(AnswerState.NotReached, (await ShellService.HomeAsync()).State);
        await Until(() => ConnectionService.Find(connection.Id)!.State == ConnectionState.Lost && Session.Me is null);
    }

    [Fact]
    public async Task A_server_of_two_minds_is_not_asked_in_a_circle()
    {
        // me says that everything is fine, the menu that the company is not theirs; the page asks again whenever me was read
        await Open();
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (HttpStatusCode.Forbidden, "GET menu", ApiCodes.CompanyForbidden);
        var before = Biz.CallsOf("GET me").Count;
        var asked = 0;
        async void AskAgain(object? sender, EventArgs e)
        {
            await ShellService.MenuAsync();
            Interlocked.Increment(ref asked);
        }

        Session.Changed += AskAgain;
        await ShellService.MenuAsync();
        await Until(() => asked == 1);
        await ShellService.MenuAsync();
        await SyncService.SyncNowAsync();
        Session.Changed -= AskAgain;
        Assert.Equal((before + 1, 1), (Biz.CallsOf("GET me").Count, asked));
    }

    [Fact]
    public async Task The_menu_is_there_again_at_a_start_without_the_server()
    {
        await Open();
        Assert.Null(ShellService.LastMenu());
        var menu = (await ShellService.MenuAsync()).Value!;
        Assert.True(await SyncService.SyncNowAsync()); // the cache keeps it
        Biz.GoOffline();
        await Restart();
        Assert.Equal(Text(menu), Text(ShellService.LastMenu()));
        Assert.Equal(["Heute", "Aufgaben", "Suche"], NavModel.Build(Session.Me, ShellService.LastMenu()).Top.Select(entry => entry.Label));

        // another account at the same place never sees it
        Biz.GoOnline();
        Biz.Account = "ben@klangwerk.example";
        await SignIn(ConnectionService.Current!.Id);
        Assert.Null(ShellService.LastMenu());

        static string Text(Contracts.Shell.MenuDto? menu) => JsonSerializer.Serialize(menu, ShellJson.Default.MenuDto);
    }

    [Fact]
    public async Task Without_the_server_the_search_looks_into_the_cache()
    {
        Notes.AddOnServer("Kabel für Studio Nordlicht");
        Notes.AddOnServer("Nordwind anrufen");
        Notes.AddOnServer("Etwas anderes");
        await Open();

        // a server without a search, one with a problem, and one that is away: the state says whose hits they are
        Biz.Shell.Missing.Add("search");
        await Finds(AnswerState.Missing);
        Biz.Shell.Missing.Clear();
        (Biz.Trouble, Biz.TroubleOnly) = (HttpStatusCode.ServiceUnavailable, "GET search");
        await Finds(AnswerState.NotReached);
        Biz.Trouble = null;
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        await Finds(AnswerState.NotReached);
        Assert.True(Cache.CanSearch);

        // known to be away: it is not asked once more
        var asked = Biz.CallsOf("GET search").Count;
        var nothing = await ShellService.SearchAsync("xylophon");
        Assert.Equal((AnswerState.NotReached, 0), (nothing.State, nothing.Value!.Groups.Count));
        Assert.Equal(asked, Biz.CallsOf("GET search").Count);

        // somebody asks for it (Enter): this computer has hits, those are shown at once; it has none, the server is asked, and the sync hears that it is back
        Biz.GoOnline();
        Assert.Equal(AnswerState.NotReached, (await ShellService.SearchAsync("studio", isAsked: true)).State);
        Assert.Equal(asked, Biz.CallsOf("GET search").Count);
        Assert.Equal(AnswerState.Here, (await ShellService.SearchAsync("xylophon", isAsked: true)).State);
        Assert.Equal(asked + 1, Biz.CallsOf("GET search").Count);

        async Task Finds(AnswerState state)
        {
            var found = await ShellService.SearchAsync("nord");
            var group = Assert.Single(found.Value!.Groups);
            Assert.Equal((state, FakeNotes.Type), (found.State, group.Type));
            Assert.Equal(["Nordwind anrufen", "Kabel für Studio Nordlicht"], group.Items.Select(item => item.Title));
        }
    }

    [Fact]
    public async Task The_cache_brings_as_many_of_a_kind_as_the_server_and_no_kind_pushes_another_out()
    {
        CacheKinds.Register(FakeNotes.Module, "sample.other", new RecordPaths("sample/others"), NoteJson.Default.NoteDto, note => note.Title, _ => "");
        for (var at = 0; at < ShellService.MostOfAKind + 10; at++)
        {
            Notes.AddOnServer($"Nord {at:00}");
        }

        var other = new NoteDto(Guid.NewGuid(), 1, "Der letzte im Norden");
        Biz.ChangesInstead = since => Notes.Changes(since, 2000, FakeNotes.Module) is var changes && since is null
            ? changes with { Changes = [.. changes.Changes, changes.Changes[0] with { Type = "sample.other", Id = other.Id, Record = JsonSerializer.SerializeToElement(other, NoteJson.Default.NoteDto) }] }
            : changes;
        await Open();
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        var groups = (await ShellService.SearchAsync("nord")).Value!.Groups;
        Assert.Equal([(FakeNotes.Type, ShellService.MostOfAKind), ("sample.other", 1)], groups.Select(group => (group.Type, group.Items.Count)));
    }

    [Fact]
    public async Task The_search_in_the_cache_leaves_out_the_points()
    {
        CacheKinds.Reset();
        ShellService.RegisterKinds();
        await Open();
        Assert.False(Cache.CanSearch); // nothing a search could list: it must not say that there is nothing
        var first = (await ShellService.HomeAsync()).Value!.Todos[0];
        await ShellService.CloseTodoAsync(first.Id, new WriteAttempt());
        Assert.Equal(TodoState.Done, Cache.Find<TodoDto>(first.Id)?.State); // it stays in the cache, for its page and for "Erledigt"
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        Assert.Empty((await ShellService.SearchAsync("0412")).Value!.Groups);
        Assert.Empty(Cache.Search("0412"));
    }

    [Fact]
    public async Task A_point_is_closed_at_the_server_and_never_kept_for_later()
    {
        ShellService.RegisterKinds();
        await Open();
        var home = (await ShellService.HomeAsync()).Value!;
        var first = home.Todos[0];
        var closed = await ShellService.CloseTodoAsync(first.Id, new WriteAttempt());
        Assert.Equal((first.Id, TodoState.Done), (closed.Id, closed.State));
        var call = Assert.Single(Biz.CallsOf($"POST todos/{first.Id}/close"));
        Assert.NotNull(call.IdempotencyKey);
        var after = (await ShellService.HomeAsync()).Value!;
        Assert.DoesNotContain(after.Todos, todo => todo.Id == first.Id);
        Assert.False(ShellService.IsSame(home, after));
        Assert.True(ShellService.IsSame(after, (await ShellService.HomeAsync()).Value));

        // a point that is gone is told, an offline one is not sent
        await Assert.ThrowsAsync<BusinessException>(() => ShellService.CloseTodoAsync(Guid.NewGuid(), new WriteAttempt()));
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        var calls = Biz.Calls.Count;
        await Assert.ThrowsAsync<BusinessException>(() => ShellService.CloseTodoAsync(home.Todos[1].Id, new WriteAttempt()));
        Assert.Equal(calls, Biz.Calls.Count);
    }

    [Fact]
    public void A_tile_of_a_newer_server_is_read_without_its_kind()
    {
        const string json = """
            {"greeting":"Guten Morgen","date":"Montag","dueCount":0,"period":"decade","from":"2026-12-01","to":"2026-12-14",
             "tiles":[{"id":"x.map","kind":"map","title":"Karte","map":{"pins":[1,2]}},{"id":"x.kpi","kind":"kpi","title":"Zahl","kpi":{"value":"1","deltaTone":"purple"}}],"todos":[],"today":"2026-12-14"}
            """;
        var home = JsonSerializer.Deserialize(json, ShellJson.Default.HomeDto)!;
        Assert.Equal((null, null, null, null), (home.Tiles[0].Kpi, home.Tiles[0].Chart, home.Tiles[0].List, home.Tiles[0].Meter));
        Assert.Equal(("1", TileTone.None), (home.Tiles[1].Kpi!.Value, home.Tiles[1].Kpi!.DeltaTone));
    }
}
