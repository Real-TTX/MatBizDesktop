using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatBiz.Contracts.Client;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Tests;

/// <summary>
/// The connections against a real MatBiz server on this computer, over the network and with the waits of the program: what <see cref="FakeMatBiz"/> only plays. Skipped unless
/// <c>MATBIZ_LIVE_SERVER</c>, <c>MATBIZ_LIVE_USER</c> and <c>MATBIZ_LIVE_PASSWORD</c> name a server on localhost and a test account with several companies (the demo data of the server makes them).
/// The person in the browser is a <see cref="LiveBrowser"/>. The server takes 30 calls of the sign-in a minute, one run needs most of them: wait a minute before the next.
/// </summary>
public sealed class LiveServerTests : IClassFixture<LiveServerTests.LiveBrowser>, IAsyncLifetime
{
    private readonly TestData _data = new();
    private readonly LiveBrowser _browser;

    public LiveServerTests(LiveBrowser browser)
    {
        _browser = browser;
        ServerHttp.UseHandlerForTests(null); // the network, exactly as the program takes it; keys and database stay those of the test
    }

    private static string ThisComputer => MatDeviceClient.DefaultDeviceName(AppInfo.ProductName);

    /// <summary>What a run that failed left at the server is gone; without a server the tests are skipped and there is nothing to do.</summary>
    public async Task InitializeAsync()
    {
        if (LiveServer.Missing is null && (await _browser.DevicesAsync()).Any(device => device.Name == ThisComputer))
        {
            await _browser.RemoveAsync(ThisComputer);
        }
    }

    public Task DisposeAsync()
    {
        _data.Dispose();
        return Task.CompletedTask;
    }

    [LiveServerFact]
    public async Task This_computer_signs_in_and_reads_who_works_where()
    {
        using var network = new Recorder();
        ServerHttp.UseHandlerForTests(network);
        var connection = await SignInAsync(allow: true, before: () => UntilAsync(() => network.Answers.Contains("POST device/poll 428"))); // asked once before the person decided
        Assert.NotNull(connection);
        Assert.Equal((LiveServer.Address, LiveServer.User, ConnectionState.Connected, true), (connection.ServerUrl, connection.AccountName, connection.State, connection.IsOpen));
        Assert.Equal(connection, Assert.Single(ConnectionService.List()));

        var me = Session.Me!;
        Assert.Equal(LiveServer.User, me.Person!.Email);
        Assert.Equal(("matbiz-desktop", ThisComputer), (me.Device!.Client, me.Device.Name));
        Assert.True(me.Companies.Count > 1, "The account needs several companies: make the demo data of the server.");
        Assert.Equal((connection.CompanyId, connection.CompanyName), (me.Company!.Id, me.Company.Name));
        Assert.True(Session.Can(me.Rights[0]) && Session.HasModule(me.Modules[0].Id) && Session.Has(me.Features[0]));
        var device = Assert.Single(await _browser.DevicesAsync(), device => device.Name == ThisComputer);
        Assert.Contains(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux", device.Program, StringComparison.OrdinalIgnoreCase);

        // another company: its own answer, kept over a restart; one that is not (any more) theirs gives way to one that is
        var other = me.Companies.First(company => company.Id != me.Company.Id);
        await ConnectionService.ChooseCompanyAsync(other.Id);
        Assert.Equal((other.Id, other.Name), (Session.Company!.Id, Session.Company.Name));
        Session.Reset();
        Database.Close();
        await ConnectionService.OpenLastAsync();
        Assert.Equal(other.Id, Session.Company?.Id);
        AppStore.SetCompany(connection.Id, ConnectionService.Find(connection.Id)!.KeyId, Guid.NewGuid(), "Gone");
        await ConnectionService.OpenAsync(connection.Id);
        Assert.Contains("GET me 403", network.Answers);
        Assert.Contains(me.Companies, company => company.Id == Session.Company!.Id);

        var before = ConnectionService.Find(connection.Id)!;
        Assert.Equal((ConnectionState.Connected, Session.Company!.Id), (before.State, before.CompanyId!.Value));
        var asked = network.Answers.Count;
        Assert.Equal(ConnectionState.Connected, (await ConnectionService.CheckAsync(connection.Id)).State);
        Assert.Equal(["GET me 200"], network.Answers.Skip(asked));
        Assert.True(await ConnectionService.DisconnectAsync(connection.Id));
    }

    [LiveServerFact]
    public async Task Connecting_again_ends_the_old_key_and_disconnecting_the_new_one()
    {
        var connection = (await SignInAsync(allow: true))!;
        var old = KeyOf(connection);
        await AssertWorksAsync(old);

        var again = (await SignInAsync(allow: true, connection.Id))!;
        var key = KeyOf(again);
        Assert.True(old != key && again.Id == connection.Id);
        Assert.Equal(connection.CompanyId, again.CompanyId);
        await AssertEndedAsync(old);
        await AssertWorksAsync(key);
        Assert.Single(await _browser.DevicesAsync(), device => device.Name == ThisComputer); // one device for this computer, not two

        Assert.True(await ConnectionService.DisconnectAsync(again.Id));
        await AssertEndedAsync(key);
        Assert.DoesNotContain(await _browser.DevicesAsync(), device => device.Name == ThisComputer);
        Assert.Empty(ConnectionService.List());
        Assert.Null(Session.Me);
    }

    [LiveServerFact]
    public async Task Refusing_in_the_browser_ends_the_sign_in_with_a_sentence()
    {
        var refused = await Assert.ThrowsAsync<BusinessException>(() => SignInAsync(allow: false));
        Assert.Equal(("Du hast diesen Computer im Browser abgelehnt.", ConnectionService.AddressField), (refused.Message, refused.Field));
        Assert.Empty(ConnectionService.List());
        Assert.DoesNotContain(await _browser.DevicesAsync(), device => device.Name == ThisComputer);
    }

    [LiveServerFact]
    public async Task A_computer_removed_in_the_browser_is_lost_until_it_signs_in_again()
    {
        var connection = (await SignInAsync(allow: true))!;
        var old = KeyOf(connection);
        await _browser.RemoveAsync(ThisComputer);
        Assert.Equal(ConnectionState.Lost, (await ConnectionService.CheckAsync(connection.Id)).State);
        Assert.Null(Session.Me);
        await AssertEndedAsync(old);

        var again = (await SignInAsync(allow: true, connection.Id))!;
        Assert.Equal((connection.Id, ConnectionState.Connected, connection.CompanyId), (again.Id, again.State, again.CompanyId));
        await _browser.RemoveAsync(ThisComputer);
        Assert.True(await ConnectionService.DisconnectAsync(again.Id)); // the server answers 401: disconnected already, no question
    }

    /// <summary>An older server has no menu: what the client puts together from the modules then has the keys, icons and addresses of the real one, so a page is registered once for both.</summary>
    [LiveServerFact]
    public async Task The_menu_of_the_modules_has_the_entries_of_the_servers_menu()
    {
        Assert.NotNull(await SignInAsync(allow: true));
        var menu = (await ShellService.MenuAsync()).Value;
        Assert.NotNull(menu);
        static IEnumerable<string> EntriesOf(NavModel model) => model.Groups.SelectMany(group => group.Items).Select(entry => $"{entry.Key} {entry.Area} {entry.Icon} {entry.WebHref}");
        var built = NavModel.Build(Session.Me, null);
        var known = built with { Groups = [.. built.Groups.Select(group => group with { Items = [.. group.Items.Where(entry => entry.Key != entry.ModuleId)] })] }; // the others the client has never heard of
        Assert.NotEmpty(EntriesOf(known));
        Assert.Empty(EntriesOf(known).Except(EntriesOf(NavModel.Build(Session.Me, menu))));
    }

    [LiveServerFact]
    public async Task The_fake_server_of_the_tests_answers_as_the_real_one()
    {
        using var network = new HttpClient(ServerHttp.NewHandler());
        var real = await TalkAsync(network, LiveServer.Address, "contacts", "name", (page, allow) => _browser.DecideAsync(page, code: null, allow));
        using var biz = NewFake();
        using var memory = new HttpClient(biz, disposeHandler: false);
        var fake = await TalkAsync(memory, "https://biz.example.com", FakeNotes.List, "title", (_, allow) =>
        {
            (allow ? (Action)biz.Approve : biz.Deny)();
            return Task.CompletedTask;
        });
        static IEnumerable<string> Questions(List<string> talk) => talk.Select(line => line.Split(':')[0]);
        Assert.Equal(Questions(real), Questions(fake)); // each asks the same: a question less on one side hangs on what the server has
        var differences = real.Zip(fake).Where(pair => pair.First != pair.Second).Select(pair => $"\nreal {pair.First}\nfake {pair.Second}").ToList();
        Assert.True(differences.Count == 0, string.Concat(differences));
    }

    /// <summary>As the demo data of the server: goods can move from one location to another.</summary>
    private static FakeMatBiz NewFake()
    {
        var biz = new FakeMatBiz();
        biz.Records().ChangeStock(stock => stock.Data.Locations.AddRange(new[] { ("HL", "Hauptlager"), ("WS", "Werkstatt") }.Select((place, at) =>
            new Contracts.Stock.LocationDto { Id = Guid.NewGuid(), Code = place.Item1, Name = place.Item2, IsDefault = at == 0, IsActive = true, HasMovements = true, Revision = 1 })));
        return biz;
    }

    /// <summary>The half of the talk that needs no server: every question of it has an answer here, so a run with a real one compares two whole talks.</summary>
    [Fact]
    public async Task The_fake_server_of_the_tests_takes_part_in_the_whole_talk()
    {
        using var biz = NewFake();
        using var memory = new HttpClient(biz, disposeHandler: false);
        var talk = await TalkAsync(memory, "https://biz.example.com", FakeNotes.List, "title", (_, allow) =>
        {
            (allow ? (Action)biz.Approve : biz.Deny)();
            return Task.CompletedTask;
        });
        Assert.Contains("the menu: 200 application/json groups manage top; first today / kernel, an entry also badge children href icon key moduleId title, a group area items title", talk);
        Assert.Contains(talk, line => line.StartsWith("today: 200 application/json date dueCount from greeting period", StringComparison.Ordinal) && line.EndsWith("of the Week", StringComparison.Ordinal));
        Assert.Contains("a search for one letter: 200 application/json count groups text; 0", talk);
        Assert.Contains(talk, line => line.StartsWith("the point closed again: 200 ", StringComparison.Ordinal) && line.EndsWith("True Done", StringComparison.Ordinal));
        Assert.Contains("a point nobody has: 404 application/problem+json not_found", talk);
        Assert.Contains("an action it does not have: 422 action_not_allowed at action, in current False", talk);
        Assert.Contains("cancelled without a reason: 422 required at reason, in current False", talk);
        Assert.Contains("the copy has an id False, its line False, a currency True, a day of supply False", talk);
        Assert.Contains("a bill of an order nobody confirmed: 422 source_not_issued at Sources, in current False", talk);
        Assert.Contains("open: 4 -2", talk);
        Assert.Contains("its lines: Item 3 at 20.00 from one True Text 0 at 0.00 from one False Item -1 at 5.00 from one True", talk.Select(line => line.Replace(',', '.')));
        Assert.Contains("now: Gross 23.80 0.00 5.95 7.00 kept 29.75", talk.Select(line => line.Replace(',', '.')));
    }

    /// <summary>Signs in as the program does; the person signs in at the server when needed, compares the code and decides. What goes wrong in the browser ends the sign-in and fails the test.</summary>
    private async Task<Connection?> SignInAsync(bool allow, Guid? id = null, Func<Task>? before = null)
    {
        using var end = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var shown = "";
        var person = Task.CompletedTask;
        var progress = new Report<MatDeviceStart>(start => shown = start.UserCode);
        async Task DecideAsync(string page)
        {
            try
            {
                await (before?.Invoke() ?? Task.CompletedTask);
                await _browser.DecideAsync(page, shown, allow);
            }
            catch
            {
                await end.CancelAsync();
                throw;
            }
        }

        void Open(string page) => person = DecideAsync(page);
        try
        {
            return id is { } known
                ? await ConnectionService.ReconnectAsync(known, LiveServer.Address, Open, progress, ct: end.Token)
                : await ConnectionService.ConnectAsync(LiveServer.Address, Open, progress, end.Token);
        }
        finally
        {
            await person;
        }
    }

    private static string KeyOf(Connection connection) => DeviceKeys.Read(connection.KeyId, AppStore.ProtectedKeyOf(connection)!)!;

    private static async Task AssertWorksAsync(string key) => Assert.Equal(LiveServer.User, (await ClientOf(key).MeAsync()).Person?.Email);

    private static async Task AssertEndedAsync(string key)
    {
        var refused = await Assert.ThrowsAsync<MatBizApiException>(() => ClientOf(key).MeAsync());
        Assert.Equal((401, ApiCodes.Unauthorized), (refused.Status, refused.Code));
    }

    private static MatBizClient ClientOf(string key) => new ServerAccess(Guid.NewGuid(), Guid.NewGuid(), LiveServer.Address, key, company: null).Client;

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var round = 0; round < 300 && !condition(); round++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }

    // ---------------------------------------------------------------------------------------------------------------- the same talk with both servers

    /// <summary>
    /// One talk about everything the program asks today; each line is a question with the status and the form of the answer: its fields and their kinds, no value but the code and the pause.
    /// A record is a contact at the real server and a note at the other one: <paramref name="list"/> is where it lives, <paramref name="name"/> the field a person types.
    /// </summary>
    private static async Task<List<string>> TalkAsync(HttpClient http, string server, string list, string name, Func<string, bool, Task> decide)
    {
        var lines = new List<string>();
        async Task<JsonNode?> AskAsync(string what, string method, string path, JsonObject? body = null, string? key = null, string? company = null, string? idempotencyKey = null)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), $"{server}/api/apps/v1/{path}");
            request.Content = body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            request.Headers.Authorization = key is null ? null : new AuthenticationHeaderValue("Bearer", key);
            if (company is not null)
            {
                request.Headers.Add(ApiHeaders.Company, company);
            }

            if (idempotencyKey is not null)
            {
                request.Headers.Add(ApiHeaders.IdempotencyKey, idempotencyKey);
            }

            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            var answer = text.Length == 0 ? null : JsonNode.Parse(text);
            if (path == "me")
            {
                (answer?["company"] as JsonObject)?.Remove("smallBusiness"); // a server of today says more of a company than the package this client is built with
            }

            lines.Add($"{what}: {method} {path} {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {(answer as JsonObject)?["code"]}{(answer as JsonObject)?["interval"]} {Form(answer)}");
            return answer;
        }

        async Task<JsonObject> StartAsync(bool allow)
        {
            var start = (await AskAsync("start", "POST", "device/start", new JsonObject { ["client"] = "matbiz-desktop", ["deviceName"] = "The talk of the tests", ["platform"] = "windows" }))!;
            var code = new JsonObject { ["deviceCode"] = start["deviceCode"]!.GetValue<string>() };
            await AskAsync("nobody decided", "POST", "device/poll", code);
            await decide(start["verificationUrl"]!.GetValue<string>(), allow);
            return code;
        }

        await AskAsync("refused", "POST", "device/poll", await StartAsync(allow: false));
        var allowed = await StartAsync(allow: true);
        var key = (await AskAsync("allowed", "POST", "device/poll", allowed))!["token"]!.GetValue<string>();
        await AskAsync("used code", "POST", "device/poll", allowed);
        await AskAsync("no key", "GET", "me");
        await AskAsync("wrong key", "GET", "me", key: "mbz_wrong");
        var companies = (await AskAsync("me", "GET", "me", key: key))!["companies"]!;
        lines.RemoveAt(lines.Count - 1); // its company is null as long as this person chose none
        string? company = null; // a German one with everything the talk is about: the rates of the country are in some of its lines
        foreach (var choice in companies.AsArray())
        {
            var choiceId = choice!["id"]!.GetValue<string>();
            var me = (await AskAsync("a company", "GET", "me", key: key, company: choiceId))!;
            if (me["company"]?["country"]?.GetValue<string>() == "DE" && me["modules"]!.AsArray().Count(module => module!["id"]!.GetValue<string>() is "contacts" or "items" or "sales" or "invoicing") == 4)
            {
                company = choiceId;
                break;
            }

            lines.RemoveAt(lines.Count - 1);
        }

        Assert.True(company is not null, "The account needs a German company with contacts, items, sales and invoicing: make the demo data of the server.");
        async Task<string> ChangesAsync(string what, string query)
        {
            var answer = (await AskAsync(what, "GET", "changes" + query, key: key, company: company))!;
            // what changed, whether there is more and the cursor are the server's own: the line says what the cache builds on
            lines[^1] = $"{what}: {string.Join(' ', answer.AsObject().Select(field => field.Key).Order())}, full {answer["full"]}, a list {answer["changes"] is JsonArray}";
            return answer["cursor"]!.GetValue<string>();
        }

        var cursor = await ChangesAsync("changes from the beginning", "");
        await ChangesAsync("changes after a cursor", "?since=" + Uri.EscapeDataString(cursor));
        await ChangesAsync("changes after a cursor of nobody", "?since=nobody");
        await AskAsync("changes of a foreign company", "GET", "changes", key: key, company: Guid.NewGuid().ToString("D"));
        await AskAsync("changes, no key", "GET", "changes");

        // one record from its beginning to its end, as Records changes it: every change with a key of its own unless it is sent again
        var id = Guid.NewGuid().ToString("D");
        async Task<long> RecordAsync(string what, string method, string? words = null, long? revision = null, string? idempotencyKey = null)
        {
            var body = method == "GET" ? null : new JsonObject { ["id"] = id };
            if (words is not null)
            {
                body![name] = words;
            }

            if (revision is not null)
            {
                body!["revision"] = revision;
            }

            var answer = await AskAsync(what, method, method == "POST" ? list : $"{list}/{id}", body, key, company, method == "GET" ? null : idempotencyKey ?? Guid.NewGuid().ToString("D"));
            var status = lines[^1].Split(' ').First(part => int.TryParse(part, out var number) && number is >= 200 and < 600);
            var record = answer?["code"] is null ? answer : answer["current"];
            // a contact has other fields than a note: the line says what the program builds on
            lines[^1] = $"{what}: {method} {status} {answer?["code"]}, the record {record?["id"]?.GetValue<string>() == id} {record?[name]}, in current {answer?["current"] is not null}";
            return record?["revision"]?.GetValue<long>() ?? 0;
        }

        var once = Guid.NewGuid().ToString("D");
        var first = await RecordAsync("a new record", "POST", "The talk of the tests", idempotencyKey: once);
        await RecordAsync("the same call again", "POST", "The talk of the tests", idempotencyKey: once);
        await RecordAsync("other words with its key", "POST", "Other words", idempotencyKey: once);
        await RecordAsync("other words with its id", "POST", "Other words"); // the first words come back: what Records looks for before
        await RecordAsync("how it is now", "GET");
        var second = await RecordAsync("a change", "PUT", "The talk of the tests, changed", first);
        await RecordAsync("a change of what was", "PUT", "Too late", first);
        await RecordAsync("deleting what was", "DELETE", revision: first);
        await RecordAsync("deleted", "DELETE", revision: second);
        await RecordAsync("is it gone", "GET"); // asked after every delete
        await RecordAsync("deleted again", "DELETE", revision: second);
        await RecordAsync("a change of what is gone", "PUT", "Too late", second);
        await RecordAsync("a new record with the id of a deleted one", "POST", "Too late");

        // what the window asks for beside the records: each line says what the program builds on
        async Task<JsonNode> ShellAsync(string what, string method, string path, Func<JsonNode, string> form, JsonObject? body = null)
        {
            var answer = (await AskAsync(what, method, path, body, key, company, method == "GET" ? null : Guid.NewGuid().ToString("D")))!;
            lines[^1] = $"{what}: {string.Join(' ', lines[^1].Split(' ').SkipWhile(part => !int.TryParse(part, out var number) || number < 200).Take(2))} {form(answer)}";
            return answer;
        }

        static string Fields(JsonNode? node) => string.Join(' ', node!.AsObject().Select(field => field.Key).Order(StringComparer.Ordinal));
        await ShellAsync("the menu", "GET", "menu", menu => $"{Fields(menu)}; first {menu["top"]![0]!["key"]} {menu["top"]![0]!["href"]} {menu["top"]![0]!["moduleId"]}, an entry {Fields(menu["top"]![0])}, a group {Fields(menu["groups"]![0])}");
        await ShellAsync("today", "GET", "home?period=week", home => $"{Fields(home)}; of the {home["period"]}");
        await ShellAsync("today without a period", "GET", "home", home => $"{Fields(home)}; of the {home["period"]}"); // the server remembers the choice, the line before set it
        await ShellAsync("a search for nothing there is", "GET", "search?q=" + Guid.NewGuid().ToString("N"), found => $"{Fields(found)}; {found["groups"]!.AsArray().Count}");
        await ShellAsync("a search for one letter", "GET", "search?q=a", found => $"{Fields(found)}; {found["groups"]!.AsArray().Count}");
        await ShellAsync("the figures of a period", "GET", "reports/summary?period=quarter", report => $"{Fields(report)}; {Fields(report["period"])}; a figure {Fields(report["figures"]![0])}");
        await ShellAsync("the revenue over time", "GET", "reports/series?measure=revenue&period=quarter", report => $"{Fields(report)}; by {report["grain"]}, a point {Fields(report["points"]![0])}");
        var todo = Guid.NewGuid().ToString("D");
        string Point(JsonNode point) => $"{Fields(point)}; {point["id"]!.GetValue<string>() == todo} {point["state"]}";
        await ShellAsync("a point", "POST", "todos", Point, new JsonObject { ["id"] = todo, ["title"] = "The talk of the tests" });
        await ShellAsync("the point closed", "POST", $"todos/{todo}/close", Point, []);
        await ShellAsync("the point closed again", "POST", $"todos/{todo}/close", Point, []);
        await AskAsync("the point deleted", "DELETE", $"todos/{todo}", key: key, company: company, idempotencyKey: Guid.NewGuid().ToString("D"));
        lines[^1] = lines[^1].Replace(todo, "id", StringComparison.Ordinal);
        await ShellAsync("a point nobody has", "POST", $"todos/{Guid.NewGuid()}/close", problem => $"{problem["code"]}", []);

        // a contact and an item with what lies below them, and what their forms offer
        async Task<JsonNode> PartAsync(string what, string method, string path, JsonObject? body = null)
        {
            var isNew = lines.Count;
            var answer = await AskAsync(what, method, path, body, key, company, method == "GET" ? null : Guid.NewGuid().ToString("D"));
            var status = lines[isNew].Split(' ').First(part => int.TryParse(part, out var number) && number is >= 200 and < 600);
            lines[isNew] = $"{what}: {status} " + answer switch
            {
                JsonArray { Count: > 0 } list => $"a list of {Fields(list[0])}",
                JsonArray => "an empty list",
                JsonObject { } problem when problem["code"] is not null => $"{problem["code"]} at {problem["field"]}, in current {problem["current"] is not null}",
                JsonObject record => Fields(record),
                _ => "nothing",
            };
            return answer ?? new JsonObject();
        }

        // a document from its draft to its counter document, and what lies beside it
        await PartAsync("the payment terms", "GET", "payment-terms");
        foreach (var path in new[] { "sales/quotes", "sales/orders", "invoicing/invoices" })
        {
            await PartAsync("the list of " + path, "GET", path + "?pageSize=1");
        }

        var customer = $"contacts/{Guid.NewGuid():D}";
        await PartAsync("a customer", "POST", "contacts", new JsonObject { ["id"] = customer.Split('/')[1], ["name"] = "The talk of the tests", ["street"] = "Kai 1", ["postalCode"] = "24103", ["city"] = "Kiel", ["country"] = "DE" });
        var prepared = await PartAsync("what a new quote starts with", "POST", "sales/quotes/prepare", new JsonObject { ["contactId"] = customer.Split('/')[1] });
        lines.Add($"it knows the customer: {prepared["contact"]?["name"]}, {prepared["billingAddress"]?["city"]}");
        prepared["id"] = Guid.NewGuid().ToString("D");
        prepared["subject"] = "The talk of the tests";
        var lineId = Guid.NewGuid().ToString("D");
        prepared["lines"] = new JsonArray(new JsonObject { ["id"] = lineId, ["kind"] = "Item", ["name"] = "Work", ["quantity"] = 4, ["unitPrice"] = 25 });
        var quote = await PartAsync("a quote", "POST", "sales/quotes", (JsonObject)prepared.DeepClone());
        string Of(JsonNode document) => $"{document["state"]} {document["phase"]}, a number {document["number"] is not null}, net {document["totals"]?["net"]?.GetValue<decimal>():0.00}, the line {document["lines"]?[0]?["id"]?.GetValue<string>() == lineId}, "
            + $"can {string.Join(' ', (document["actions"] as JsonArray ?? []).Select(action => $"{action!["action"]}:{action["effect"]}"))}";
        lines.Add(Of(quote));
        var quotePath = $"sales/quotes/{quote["id"]}";
        lines.Add(Of(await PartAsync("the quote", "GET", quotePath)));
        await PartAsync("its chain", "GET", quotePath + "/chain");
        await PartAsync("an order from a quote nobody sent", "POST", quotePath + "/order", new JsonObject { ["id"] = Guid.NewGuid().ToString("D") });
        await PartAsync("an action it does not have", "POST", quotePath + "/actions/confirm", new JsonObject { ["revision"] = quote["revision"]!.GetValue<long>() });
        quote = await PartAsync("the quote sent", "POST", quotePath + "/actions/send", new JsonObject { ["revision"] = quote["revision"]!.GetValue<long>() });
        lines.Add(Of(quote));
        await PartAsync("the quote as it was", "POST", quotePath + "/actions/accept", new JsonObject { ["revision"] = 0 });
        var orderId = Guid.NewGuid().ToString("D");
        var order = await PartAsync("an order", "POST", quotePath + "/order", new JsonObject { ["id"] = orderId });
        order = await PartAsync("the order again", "POST", quotePath + "/order", new JsonObject { ["id"] = orderId });
        lines.Add($"it is the same one: {order["id"]?.GetValue<string>() == orderId}");
        order = await PartAsync("the order confirmed", "POST", $"sales/orders/{orderId}/actions/confirm", new JsonObject { ["revision"] = order["revision"]!.GetValue<long>() });
        var open = await PartAsync("what is open", "GET", $"sales/orders/{orderId}/open-quantities?target=invoicing.invoice");
        var part = open[0]!["lineId"]!.GetValue<string>();
        JsonObject Part(int quantity) => new() { ["id"] = Guid.NewGuid().ToString("D"), ["sources"] = new JsonArray(orderId), ["lines"] = new JsonArray(new JsonObject { ["lineId"] = part, ["quantity"] = quantity }) };
        await PartAsync("more than is open", "POST", "invoicing/invoices/from", Part(5));
        var invoice = await PartAsync("an invoice of a part", "POST", "invoicing/invoices/from", Part(3));
        open = await PartAsync("what is open now", "GET", $"sales/orders/{orderId}/open-quantities?target=invoicing.invoice");
        lines.Add($"open: {open[0]!["open"]?.GetValue<decimal>():0}");
        var invoicePath = $"invoicing/invoices/{invoice["id"]}";
        await PartAsync("a counter document of a draft", "POST", invoicePath + "/counter", new JsonObject { ["id"] = Guid.NewGuid().ToString("D") });
        invoice = await PartAsync("the invoice issued", "POST", invoicePath + "/actions/issue", new JsonObject { ["revision"] = invoice["revision"]!.GetValue<long>() });
        lines.Add($"it has a number: {invoice["number"] is not null} {invoice["phase"]}");
        await PartAsync("deleting what is issued", "DELETE", invoicePath, new JsonObject { ["revision"] = invoice["revision"]!.GetValue<long>() });
        await PartAsync("what is owed", "GET", invoicePath + "/balance");
        await PartAsync("cancelled without a reason", "POST", invoicePath + "/actions/cancel", new JsonObject { ["revision"] = invoice["revision"]!.GetValue<long>() });
        var credit = await PartAsync("a credit note", "POST", invoicePath + "/counter", new JsonObject { ["id"] = Guid.NewGuid().ToString("D"), ["lines"] = new JsonArray(new JsonObject { ["lineId"] = invoice["lines"]![0]!["id"]!.GetValue<string>(), ["quantity"] = 1 }) });
        lines.Add($"{credit["typeId"]} {credit["kind"]} {credit["phase"]}, {credit["totals"]?["net"]?.GetValue<decimal>():0.00}");
        await PartAsync("the invoice cancelled while its credit note is a draft", "POST", invoicePath + "/actions/cancel", new JsonObject { ["revision"] = invoice["revision"]!.GetValue<long>(), ["reason"] = "Wrong" });
        await PartAsync("a credit note of more than is left", "POST", invoicePath + "/counter", new JsonObject { ["lines"] = new JsonArray(new JsonObject { ["lineId"] = invoice["lines"]![0]!["id"]!.GetValue<string>(), ["quantity"] = 3 }) });
        await PartAsync("the credit note deleted", "DELETE", $"invoicing/credit-notes/{credit["id"]}", new JsonObject { ["revision"] = credit["revision"]!.GetValue<long>() });
        await PartAsync("cancelled with too many words", "POST", invoicePath + "/actions/cancel", new JsonObject { ["revision"] = invoice["revision"]!.GetValue<long>(), ["reason"] = new string('x', 1001) });
        order = await PartAsync("the order with its bill", "GET", $"sales/orders/{orderId}");
        await PartAsync("the order cancelled after its bill", "POST", $"sales/orders/{orderId}/actions/cancel", new JsonObject { ["revision"] = order["revision"]!.GetValue<long>(), ["reason"] = "Wrong" });
        await PartAsync("a second order from the quote", "POST", quotePath + "/order", new JsonObject { ["id"] = Guid.NewGuid().ToString("D") });

        // a copy has no ids of its own
        var copy = await PartAsync("what a copy starts with", "POST", "sales/quotes/prepare", new JsonObject { ["copyOf"] = quote["id"]!.GetValue<string>() });
        lines.Add($"the copy has an id {copy["id"] is not null}, its line {copy["lines"]?[0]?["id"] is not null}, a currency {copy["currency"] is not null}, a day of supply {copy["supplyDate"] is not null}");
        await PartAsync("a copy of another type", "POST", "sales/orders/prepare", new JsonObject { ["copyOf"] = quote["id"]!.GetValue<string>() });

        // an order with an agreed price and a deduction becomes a bill in parts
        var goods = Guid.NewGuid().ToString("D");
        await PartAsync("an item with a price", "POST", "items", new JsonObject { ["id"] = goods, ["name"] = "The talk of the tests", ["salesPrice"] = 25, ["priceMode"] = "Net" });
        var deal = await PartAsync("an order with a deduction", "POST", "sales/orders", new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString("D"), ["contactId"] = customer.Split('/')[1], ["contact"] = prepared["contact"]!.DeepClone(), ["billingAddress"] = prepared["billingAddress"]!.DeepClone(),
            ["lines"] = new JsonArray(new JsonObject { ["kind"] = "Item", ["itemId"] = goods, ["name"] = "Goods", ["quantity"] = 4, ["unitPrice"] = 20 }, new JsonObject { ["kind"] = "Text", ["name"] = "A text" },
                new JsonObject { ["kind"] = "Item", ["name"] = "Deduction", ["quantity"] = -2, ["unitPrice"] = 5 }),
        });
        var dealPath = $"sales/orders/{deal["id"]}";
        JsonObject From(params (int Line, int Quantity)[] parts) => new()
        {
            ["id"] = Guid.NewGuid().ToString("D"), ["sources"] = new JsonArray(deal["id"]!.GetValue<string>()),
            ["lines"] = new JsonArray([.. parts.Select(wanted => new JsonObject { ["lineId"] = deal["lines"]![wanted.Line]!["id"]!.GetValue<string>(), ["quantity"] = wanted.Quantity })]),
        };
        await PartAsync("a bill of an order nobody confirmed", "POST", "invoicing/invoices/from", From((0, 1)));
        deal = await PartAsync("the order with a deduction confirmed", "POST", dealPath + "/actions/confirm", new JsonObject { ["revision"] = deal["revision"]!.GetValue<long>() });
        open = await PartAsync("what is open of it", "GET", dealPath + "/open-quantities?target=invoicing.invoice");
        lines.Add($"open: {string.Join(' ', open.AsArray().Select(line => $"{line!["open"]!.GetValue<decimal>():0}"))}");
        await PartAsync("what is open for nothing there is", "GET", dealPath + "/open-quantities?target=nothing");
        await PartAsync("less than nothing of a line", "POST", "invoicing/invoices/from", From((0, -1)));
        await PartAsync("a line twice", "POST", "invoicing/invoices/from", From((0, 1), (0, 1)));
        await PartAsync("too much of a deduction", "POST", "invoicing/invoices/from", From((2, 3)));
        var bill = await PartAsync("a bill with a part of the deduction", "POST", "invoicing/invoices/from", From((0, 3), (2, 1)));
        lines.Add($"its lines: {string.Join(' ', bill["lines"]!.AsArray().Select(line => $"{line!["kind"]} {line["quantity"]!.GetValue<decimal>():0} at {line["unitPrice"]!.GetValue<decimal>():0.00} from one {line["sourceLineId"] is not null}"))}");
        deal = await PartAsync("the order cancelled while its bill is a draft", "POST", dealPath + "/actions/cancel", new JsonObject { ["revision"] = deal["revision"]!.GetValue<long>(), ["reason"] = "Wrong" });
        lines.Add($"it is {deal["state"]}");
        await PartAsync("the bill of a cancelled order issued", "POST", $"invoicing/invoices/{bill["id"]}/actions/issue", new JsonObject { ["revision"] = bill["revision"]!.GetValue<long>() });

        // the prices the other way: what was agreed is converted, a price somebody typed keeps its number and is named
        var typed = JsonSerializer.SerializeToNode(DocumentService.InputOf(bill.Deserialize(DocumentJson.Default.DocumentDto)!), DocumentJson.Default.DocumentInput)!;
        typed["lines"]!.AsArray().Add(new JsonObject { ["kind"] = "Item", ["itemId"] = goods, ["name"] = "Typed", ["quantity"] = 1, ["unitPrice"] = 7 });
        typed["lines"]!.AsArray().Add(new JsonObject { ["kind"] = "Item", ["itemId"] = goods, ["name"] = "By the list", ["quantity"] = 1, ["unitPrice"] = 25 });
        var turned = await PartAsync("the prices of the bill gross", "POST", "invoicing/invoices/price-mode", new JsonObject { ["input"] = typed.DeepClone(), ["priceMode"] = "Gross" });
        lines.Add($"now: {turned["input"]?["priceMode"]} {string.Join(' ', turned["input"]!["lines"]!.AsArray().Select(line => $"{line!["unitPrice"]!.GetValue<decimal>():0.00}{(turned["kept"]!.AsArray().Any(kept => kept!.GetValue<string>() == line["id"]?.GetValue<string>()) ? " kept" : "")}"))}");
        await PartAsync("a document nobody has", "GET", $"sales/orders/{Guid.NewGuid():D}");

        // the goods of an item: its places, a booking in and out, a count, a move, a stocktake, an order to a supplier, a delivery note. Only with a server that has these modules.
        async Task TalkOfStockAsync()
        {
            var modules = (await AskAsync("the modules", "GET", "me", key: key, company: company))!["modules"]!.AsArray().Select(module => module!["id"]!.GetValue<string>()).ToList();
            lines.RemoveAt(lines.Count - 1);
            if (!modules.Contains("stock") || !modules.Contains("purchasing"))
            {
                return;
            }

            await PartAsync("the state of the stock", "GET", "stock/summary");
            await PartAsync("the levels", "GET", "stock/levels?pageSize=1");
            var places = (await PartAsync("the locations", "GET", "stock/locations")).AsArray();
            var goods = Guid.NewGuid().ToString("D");
            await PartAsync("goods", "POST", "items", new JsonObject { ["id"] = goods, ["name"] = "The talk of the tests", ["kind"] = "Goods", ["tracksStock"] = true });
            JsonObject Booking(int quantity) => new() { ["id"] = Guid.NewGuid().ToString("D"), ["itemId"] = goods, ["quantity"] = quantity };
            await PartAsync("goods in", "POST", "stock/bookings", Booking(5));
            await PartAsync("goods out", "POST", "stock/bookings", Booking(-2));
            await PartAsync("more out than there is", "POST", "stock/bookings", Booking(-100));
            await PartAsync("counted", "POST", "stock/counts", new JsonObject { ["id"] = Guid.NewGuid().ToString("D"), ["itemId"] = goods, ["counted"] = 4, ["note"] = "Count" });
            if (places.Count > 1)
            {
                await PartAsync("a move", "POST", "stock/transfers", new JsonObject { ["id"] = Guid.NewGuid().ToString("D"), ["itemId"] = goods, ["quantity"] = 1, ["fromLocationId"] = places[0]!["id"]!.GetValue<string>(), ["toLocationId"] = places[1]!["id"]!.GetValue<string>() });
            }

            await PartAsync("the movements", "GET", $"stock/movements?item={goods}&pageSize=1");
            await PartAsync("the orders to suppliers", "GET", "purchasing/orders?pageSize=1");
            await PartAsync("what a new order starts with", "POST", "purchasing/orders/prepare", []);
            await PartAsync("the proposal", "GET", "purchasing/reorder-proposal");
            await PartAsync("a receipt nobody has", "GET", $"purchasing/receipts/{Guid.NewGuid():D}");
            await PartAsync("the delivery notes", "GET", "sales/deliveries?pageSize=1");
            await PartAsync("a delivery note nobody has", "GET", $"sales/deliveries/{Guid.NewGuid():D}");

            // an order to its delivery note: what is open has the same words for every type of document
            var sold = await PartAsync("an order of the goods", "POST", "sales/orders", new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString("D"), ["contactId"] = customer.Split('/')[1], ["contact"] = prepared["contact"]!.DeepClone(), ["billingAddress"] = prepared["billingAddress"]!.DeepClone(),
                ["lines"] = new JsonArray(new JsonObject { ["kind"] = "Item", ["itemId"] = goods, ["name"] = "Goods", ["quantity"] = 2, ["unitPrice"] = 5 }),
            });
            var soldPath = $"sales/orders/{sold["id"]}";
            await PartAsync("the order of the goods confirmed", "POST", soldPath + "/actions/confirm", new JsonObject { ["revision"] = sold["revision"]!.GetValue<long>() });
            var toDeliver = await PartAsync("what is to be delivered", "GET", soldPath + "/open-quantities?target=sales.delivery");
            Assert.True(toDeliver is JsonArray, lines[^1]);
            var soldLine = toDeliver[0]!["lineId"]!.GetValue<string>();
            var delivery = await PartAsync("a delivery note", "POST", soldPath + "/deliveries", new JsonObject { ["id"] = Guid.NewGuid().ToString("D"), ["lines"] = new JsonArray(new JsonObject { ["lineId"] = soldLine, ["quantity"] = 1 }) });
            await PartAsync("more than is to be delivered", "POST", soldPath + "/deliveries", new JsonObject { ["id"] = Guid.NewGuid().ToString("D"), ["lines"] = new JsonArray(new JsonObject { ["lineId"] = soldLine, ["quantity"] = 100 }) });
            var left = await PartAsync("what is to be delivered now", "GET", soldPath + "/open-quantities?target=sales.delivery");
            lines.Add($"on the draft {left[0]!["drafted"]?.GetValue<decimal>():0}, open {left[0]!["open"]?.GetValue<decimal>():0}");
            await PartAsync("the draft deleted", "DELETE", $"sales/deliveries/{delivery["id"]}", new JsonObject { ["revision"] = delivery["revision"]!.GetValue<long>() });

            // an order to a supplier, what is expected of it and a receipt of a part
            var supplies = await PartAsync("an order to a supplier", "POST", "purchasing/orders", new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString("D"), ["contactId"] = customer.Split('/')[1], ["contact"] = prepared["contact"]!.DeepClone(), ["billingAddress"] = prepared["billingAddress"]!.DeepClone(),
                ["lines"] = new JsonArray(new JsonObject { ["kind"] = "Item", ["itemId"] = goods, ["name"] = "Goods", ["quantity"] = 4, ["unitPrice"] = 2 }),
            });
            var supplyPath = $"purchasing/orders/{supplies["id"]}";
            supplies = await PartAsync("the order placed", "POST", supplyPath + "/actions/place", new JsonObject { ["revision"] = supplies["revision"]!.GetValue<long>() });
            var expected = (await PartAsync("what is expected now", "GET", "purchasing/receipts/expected")).AsArray().First(known => known!["orderId"]!.GetValue<string>() == supplies["id"]!.GetValue<string>())!;
            lines.Add($"its line: {Fields(expected["lines"]![0])}");
            var receipt = await PartAsync("goods of the order", "POST", supplyPath + "/receipts", new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString("D"), ["lines"] = new JsonArray(new JsonObject { ["orderLineId"] = expected["lines"]![0]!["orderLineId"]!.GetValue<string>(), ["quantity"] = 3 }),
            });
            lines.Add($"its line: {Fields(receipt["lines"]![0])}");
            await PartAsync("more than is open of it", "POST", supplyPath + "/receipts", new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString("D"), ["lines"] = new JsonArray(new JsonObject { ["orderLineId"] = expected["lines"]![0]!["orderLineId"]!.GetValue<string>(), ["quantity"] = 100 }),
            });
            await PartAsync("the receipts of the order", "GET", supplyPath + "/receipts");
            await PartAsync("the receipt taken back", "POST", $"purchasing/receipts/{receipt["id"]}/reverse", new JsonObject { ["reason"] = "Talk", ["revision"] = receipt["revision"]!.GetValue<long>() });
        }

        var (contact, item) = ($"contacts/{Guid.NewGuid():D}", $"items/{Guid.NewGuid():D}");
        JsonObject New(string path, string words) => new() { ["id"] = path.Split('/')[1], ["name"] = words };
        await PartAsync("a contact", "POST", "contacts", New(contact, "The talk of the tests"));
        await PartAsync("a contact without a name", "POST", "contacts", New($"contacts/{Guid.NewGuid():D}", ""));
        var wrong = New($"contacts/{Guid.NewGuid():D}", "The talk of the tests");
        wrong["email"] = "anna@klangwerk";
        await PartAsync("a contact with a wrong address", "POST", "contacts", wrong);
        await PartAsync("no address yet", "GET", contact + "/addresses");
        var address = await PartAsync("an address", "POST", contact + "/addresses", new JsonObject { ["kind"] = "Shipping", ["city"] = "Kiel" });
        await PartAsync("an address without a city", "POST", contact + "/addresses", new JsonObject { ["kind"] = "Shipping" });
        var addressPath = $"{contact}/addresses/{address["id"]}";
        await PartAsync("the address changed", "PUT", addressPath, new JsonObject { ["kind"] = "Shipping", ["city"] = "Laboe", ["revision"] = address["revision"]!.GetValue<long>() });
        await PartAsync("the address as it was", "PUT", addressPath, new JsonObject { ["kind"] = "Shipping", ["city"] = "Kiel", ["revision"] = address["revision"]!.GetValue<long>() });
        var chosen = Guid.NewGuid().ToString("D");
        var again = await PartAsync("an address with an id", "POST", contact + "/addresses", new JsonObject { ["id"] = chosen, ["kind"] = "Shipping", ["city"] = "Eutin" });
        lines.Add($"it has the id: {again["id"]?.GetValue<string>() == chosen}");
        again = await PartAsync("other words with its id", "POST", contact + "/addresses", new JsonObject { ["id"] = chosen, ["kind"] = "Shipping", ["city"] = "Malente" });
        lines.Add($"it is the first one: {again["city"]}"); // what Records looks for after an answer that never came
        await PartAsync("the addresses", "GET", contact + "/addresses");
        await PartAsync("the address deleted", "DELETE", addressPath);
        await PartAsync("the address deleted again", "DELETE", addressPath);
        var person = $"contacts/{Guid.NewGuid():D}";
        await PartAsync("a person", "POST", "contacts", new JsonObject { ["id"] = person.Split('/')[1], ["kind"] = "Person", ["lastName"] = "Talk" });
        await PartAsync("the person in the company", "POST", contact + "/persons", new JsonObject { ["personId"] = person.Split('/')[1], ["position"] = "Test" });
        await PartAsync("the people", "GET", contact + "/persons");
        foreach (var (who, other, path) in new[] { ("company", person, contact), ("person", contact, person) })
        {
            var linked = await PartAsync("the " + who + " that is linked", "GET", path);
            lines.Add($"its main contact: {linked["mainContactId"]?.GetValue<string>() == other.Split('/')[1]} {linked["mainContactName"]} {linked["revision"]}");
        }

        await PartAsync("the person out of it", "DELETE", $"{contact}/persons/{person.Split('/')[1]}");
        var note = await PartAsync("a note", "POST", contact + "/notes", new JsonObject { ["kind"] = "Call", ["text"] = "The talk of the tests" });
        var notes = await PartAsync("the notes", "GET", contact + "/notes");
        lines.Add($"the author is named: {notes[0]!["author"]?.GetValue<string>().Length > 0}");
        await PartAsync("the note deleted", "DELETE", $"{contact}/notes/{note["id"]}");
        await PartAsync("a note with an id", "POST", contact + "/notes", new JsonObject { ["id"] = chosen, ["kind"] = "Note", ["text"] = "Once" });
        again = await PartAsync("another note with its id", "POST", contact + "/notes", new JsonObject { ["id"] = chosen, ["kind"] = "Note", ["text"] = "Twice" });
        lines.Add($"it is the first one: {again["text"]}");
        await PartAsync("a note without words", "POST", contact + "/notes", new JsonObject { ["kind"] = "Note" });
        var locked = New($"contacts/{Guid.NewGuid():D}", "The talk of the tests");
        locked["status"] = "Locked"; // only the server locks one, when a document names it
        await PartAsync("a contact locked by hand", "POST", "contacts", locked);
        await PartAsync("the person deleted", "DELETE", person);
        await PartAsync("the contact deleted", "DELETE", contact);
        await PartAsync("the addresses of nobody", "GET", contact + "/addresses");
        await PartAsync("an item", "POST", "items", New(item, "The talk of the tests"));
        var gtin = New($"items/{Guid.NewGuid():D}", "The talk of the tests");
        gtin["gtin"] = "4006381333932";
        await PartAsync("an item with a wrong GTIN", "POST", "items", gtin);
        var price = await PartAsync("a price", "POST", item + "/prices", new JsonObject { ["minQuantity"] = 10, ["price"] = 5 });
        await PartAsync("a price without one", "POST", item + "/prices", new JsonObject { ["minQuantity"] = 10 });
        await PartAsync("a price below nothing", "POST", item + "/prices", new JsonObject { ["minQuantity"] = 10, ["price"] = -5 });
        await PartAsync("a price that ends before it starts", "POST", item + "/prices", new JsonObject { ["minQuantity"] = 10, ["price"] = 5, ["validFrom"] = "2026-12-14", ["validTo"] = "2026-12-01" });
        await PartAsync("a price with an id", "POST", item + "/prices", new JsonObject { ["id"] = chosen, ["minQuantity"] = 20, ["price"] = 4 });
        again = await PartAsync("another price with its id", "POST", item + "/prices", new JsonObject { ["id"] = chosen, ["minQuantity"] = 20, ["price"] = 3 });
        lines.Add($"it is the first one: {again["price"]?.GetValue<decimal>():0}");
        await PartAsync("the prices", "GET", item + "/prices");
        await PartAsync("the price deleted", "DELETE", $"{item}/prices/{price["id"]}");
        await PartAsync("the pictures", "GET", item + "/images");
        try
        {
            await TalkOfStockAsync();
        }
        catch (Exception exception) when (exception is not Xunit.Sdk.XunitException)
        {
            throw new InvalidOperationException("The talk broke off after\n" + string.Join('\n', lines[^5..]), exception);
        }

        await PartAsync("the item deleted", "DELETE", item);
        await PartAsync("what a new item starts with", "GET", "items/defaults");
        await PartAsync("what a new contact starts with", "GET", "contacts/defaults");
        await PartAsync("the value lists", "GET", "lookups");
        await PartAsync("the fields of nothing", "GET", "fields/nobody.nothing");
        await AskAsync("the company of before", "GET", "me", key: key);
        await AskAsync("a foreign company", "GET", "me", key: key, company: Guid.NewGuid().ToString("D"));
        await AskAsync("no such way", "GET", "no-such-way", key: key);
        await AskAsync("no such way, no key", "GET", "no-such-way");
        await AskAsync("signed off", "DELETE", "device", key: key);
        await AskAsync("signed off already", "DELETE", "device", key: key);
        await AskAsync("ended key", "GET", "me", key: key);
        return lines;
    }

    private static string Form(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject json => "{" + string.Join(',', json.OrderBy(field => field.Key, StringComparer.Ordinal).Select(field => $"{field.Key}:{Form(field.Value)}")) + "}",
        JsonArray list => $"[{(list.Count == 0 ? "" : Form(list[0]))}]",
        _ => node.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? "Bool" : node.GetValueKind().ToString(),
    };

    /// <summary>The network, and what came back from it: <c>GET me 200</c>.</summary>
    private sealed class Recorder() : DelegatingHandler(ServerHttp.NewHandler())
    {
        private readonly List<string> _answers = [];

        public IReadOnlyList<string> Answers
        {
            get
            {
                lock (_answers)
                {
                    return [.. _answers];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            lock (_answers)
            {
                _answers.Add($"{request.Method} {request.RequestUri!.AbsolutePath.Replace("/api/apps/v1/", "", StringComparison.Ordinal)} {(int)response.StatusCode}");
            }

            return response;
        }
    }

    /// <summary>
    /// The person in the browser: an HTTP client with cookies that reads the pages of the server and sends their forms as they stand there (with the token against forgery). It signs in where the
    /// server asks for it and comes back to the page it wanted.
    /// </summary>
    public sealed class LiveBrowser : IDisposable
    {
        private readonly HttpClient _http = new(new SocketsHttpHandler { CookieContainer = new CookieContainer() });

        public void Dispose() => _http.Dispose();

        /// <summary>Opens the page of a sign-in, compares the code (null: does not look) and presses "Erlauben" or "Ablehnen".</summary>
        internal async Task DecideAsync(string address, string? code, bool allow)
        {
            var page = await OpenAsync(address);
            var form = Block(page.Html, "<form id=\"device-link-form\"", "</form>");
            var there = Decode(Regex.Match(form, "data-device-code[^>]*>([^<]*)<").Groups[1].Value);
            Assert.True(code is null || code == there, $"The program shows {code}, the page {there}.");
            var target = Regex.Match(form, $"formaction=\"([^\"]*handler={(allow ? "Allow" : "Deny")}[^\"]*)\"").Groups[1].Value;
            page = await SendAsync(page.Address, target, form, []);
            Assert.Equal("/Account/Devices", page.Address.AbsolutePath);
        }

        /// <summary>"Verbundene Geräte".</summary>
        internal async Task<IReadOnlyList<LiveDevice>> DevicesAsync() => Devices((await OpenAsync(LiveServer.Address + "/Account/Devices")).Html);

        /// <summary>"Trennen" in the list of the server.</summary>
        internal async Task RemoveAsync(string name)
        {
            var page = await OpenAsync(LiveServer.Address + "/Account/Devices");
            var device = Assert.Single(Devices(page.Html), device => device.Name == name);
            var target = Regex.Match(device.Row, "<form[^>]*action=\"([^\"]*)\"").Groups[1].Value;
            page = await SendAsync(page.Address, target, device.Row, []);
            Assert.DoesNotContain(Devices(page.Html), left => left.Name == name);
        }

        private static List<LiveDevice> Devices(string html) =>
        [
            .. Regex.Matches(html, "<tr>.*?</tr>", RegexOptions.Singleline).Select(row => row.Value).Where(row => row.Contains("handler=Disconnect", StringComparison.Ordinal))
                .Select(row => (Row: row, Cells: Regex.Matches(row, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline)))
                .Select(row => new LiveDevice(Decode(row.Cells[0].Groups[1].Value), Decode(row.Cells[1].Groups[1].Value), row.Row)),
        ];

        private async Task<Page> OpenAsync(string address)
        {
            var page = await ReadAsync(await _http.GetAsync(address));
            if (page.Address.AbsolutePath != "/Account/Login")
            {
                return page;
            }

            var form = Block(page.Html, "<form id=\"login-form\"", "</form>");
            var back = await SendAsync(page.Address, page.Address.PathAndQuery, form, new() { ["Email"] = LiveServer.User, ["Password"] = LiveServer.Password });
            Assert.True(back.Address.AbsolutePath != "/Account/Login", "The server did not take the test account.");
            Assert.Equal(new Uri(address).PathAndQuery, back.Address.PathAndQuery); // the way back kept the code
            return back;
        }

        /// <summary>Sends a form with its hidden fields.</summary>
        private async Task<Page> SendAsync(Uri page, string target, string form, Dictionary<string, string> typed)
        {
            foreach (Match field in Regex.Matches(form, "<input[^>]*type=\"hidden\"[^>]*>"))
            {
                typed[Attribute(field.Value, "name")] = Attribute(field.Value, "value");
            }

            Assert.Contains("__RequestVerificationToken", typed.Keys);
            using var content = new FormUrlEncodedContent(typed);
            return await ReadAsync(await _http.PostAsync(new Uri(page, Decode(target)), content));
        }

        private static async Task<Page> ReadAsync(HttpResponseMessage response)
        {
            using (response)
            {
                var address = response.RequestMessage!.RequestUri!;
                Assert.True(response.IsSuccessStatusCode, $"{address.AbsolutePath} answered {(int)response.StatusCode}.");
                return new Page(address, await response.Content.ReadAsStringAsync());
            }
        }

        private static string Block(string html, string start, string end)
        {
            var from = html.IndexOf(start, StringComparison.Ordinal);
            Assert.True(from >= 0, $"The page has no {start}");
            return html[from..html.IndexOf(end, from, StringComparison.Ordinal)];
        }

        private static string Attribute(string tag, string name) => Decode(Regex.Match(tag, $"\\b{name}=\"([^\"]*)\"").Groups[1].Value);

        private static string Decode(string html) => WebUtility.HtmlDecode(html).Trim();

        private sealed record Page(Uri Address, string Html);
    }

    /// <summary>A row of "Verbundene Geräte".</summary>
    internal sealed record LiveDevice(string Name, string Program, string Row);
}

/// <summary>The server and the test account of <see cref="LiveServerTests"/>, from the environment only.</summary>
internal static class LiveServer
{
    public static string Address { get; } = Read("SERVER").TrimEnd('/');

    public static string User { get; } = Read("USER");

    public static string Password { get; } = Read("PASSWORD");

    /// <summary>Why the tests are skipped, or null.</summary>
    public static string? Missing { get; } =
        Address.Length == 0 || User.Length == 0 || Password.Length == 0
            ? "Needs a running MatBiz server on this computer: set MATBIZ_LIVE_SERVER (http://localhost:<port>), MATBIZ_LIVE_USER and MATBIZ_LIVE_PASSWORD (a test account)."
            : Uri.TryCreate(Address, UriKind.Absolute, out var uri) && uri.IsLoopback
                ? null
                : "MATBIZ_LIVE_SERVER is not on this computer: these tests connect and remove devices, so they only take localhost.";

    private static string Read(string name) => Environment.GetEnvironmentVariable("MATBIZ_LIVE_" + name)?.Trim() ?? "";
}

/// <summary>A test that needs the server of <see cref="LiveServer"/>.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class LiveServerFactAttribute : FactAttribute
{
    public LiveServerFactAttribute() => Skip = LiveServer.Missing;
}
