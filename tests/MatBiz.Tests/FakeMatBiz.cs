using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Shell;
using MatBiz.Contracts.Todos;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Tests;

/// <summary>
/// MatBiz's client API in memory (docs/API.md of the server), as the real one answers: the sign-in of a device, <c>me</c> per company, <c>changes</c>, <c>DELETE device</c>, problem details with a
/// fixed code. The records of its companies are notes (<see cref="FakeNotes"/>, a kind only the tests have). It answers for every address, each one a server of its own; the packages of the
/// modules add their endpoints here. While it lives, no call of MatBiz leaves the test. That it answers as the real one is what
/// <c>LiveServerTests.The_fake_server_of_the_tests_answers_as_the_real_one</c> compares.
/// </summary>
internal sealed class FakeMatBiz : HttpMessageHandler
{
    /// <summary>The key of the first sign-in; the next ones are <c>mbz_test2</c>, <c>mbz_test3</c> …</summary>
    public const string Key = "mbz_test";

    public const string UserCode = "WXYZ-1234";

    private const string Api = "/api/apps/v1/";
    private const string DeviceCode = "secret-code-of-the-device";

    /// <summary>What there is behind a key; any other path is 404, with a key or without.</summary>
    private static readonly string[] Paths = ["me", "device", "changes"];

    /// <summary>The points somebody wrote with <c>POST todos</c>.</summary>
    private readonly List<TodoDto> _ownTodos = [];

    private readonly Lock _gate = new();
    private readonly List<Device> _devices = [];
    private readonly List<Call> _calls = [];
    private readonly Dictionary<Guid, TaskCompletionSource> _held = [];
    private readonly Dictionary<Guid, FakeNotes> _notes = [];
    private readonly List<(string Name, TaskCompletionSource Source)> _heldCalls = [];
    private TaskCompletionSource _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string _signIn = "none";
    private int _keys;
    private int _waits;

    public FakeMatBiz() => ServerHttp.UseHandlerForTests(this, WaitAsync);

    /// <summary>Who allows the next sign-in: an e-mail address; every address is an account of its own.</summary>
    public string Account { get; set; } = "anna@klangwerk.example";

    /// <summary>The companies the person may work in.</summary>
    public IReadOnlyList<MeCompanyChoiceDto> Companies { get; set; } = SampleCompany.Me().Companies;

    /// <summary>The companies are small businesses (section 19 UStG).</summary>
    public bool IsSmallBusiness { get; set; }

    /// <summary>The company the server names when the call names none; null: the person has several and chose none yet.</summary>
    public Guid? LastCompany { get; set; } = SampleCompany.Id;

    /// <summary>False: an old server without the sign-in in the browser.</summary>
    public bool SupportsSignIn { get; set; } = true;

    /// <summary>False: nobody answers.</summary>
    public bool IsReachable { get; set; } = true;

    /// <summary>Every call is sent to this address instead (302).</summary>
    public string? RedirectTo { get; set; }

    /// <summary>What the server gives out as the key, when it is no good one.</summary>
    public string? KeyInstead { get; set; }

    /// <summary>The status of every answer but the sign-in's (503: a server that is just starting).</summary>
    public HttpStatusCode? Trouble { get; set; }

    /// <summary>How long the server asks to wait when it is in <see cref="Trouble"/>.</summary>
    public TimeSpan? RetryAfter { get; set; }

    /// <summary>Only the calls whose name starts with this are in <see cref="Trouble"/> (<c>GET changes</c>); null: all.</summary>
    public string? TroubleOnly { get; set; }

    /// <summary>The code of <see cref="Trouble"/>; null: it is no answer of MatBiz but the page of a proxy before it.</summary>
    public string? TroubleCode { get; set; } = "trouble";

    /// <summary>The field <see cref="Trouble"/> names.</summary>
    public string? TroubleField { get; set; }

    /// <summary>So many of the next changes are done, but their answers never arrive: the program waits until it gives up.</summary>
    public int LostAnswers { get; set; }

    /// <summary>The next change is done, but its answer never arrives.</summary>
    public void FailNextAfterProcessing() => LostAnswers++;

    /// <summary>So many of the next changes are done, and then the server fails (500) before it can say so.</summary>
    public int FaultsAfterProcessing { get; set; }

    /// <summary>The currency of the companies; null: the one of the sample.</summary>
    public string? CompanyCurrency { get; set; }

    /// <summary>The menu, "Heute", its points and the search: what the server says about the sample company. <c>Shell.Missing</c> are the endpoints this server does not have (<c>home</c>).</summary>
    public SampleAnswers Shell { get; } = new();

    /// <summary>What <c>home</c> answers instead.</summary>
    public HomeDto? HomeInstead { get; set; }

    /// <summary>What the reports answer in place of the sample (path and query); null: the sample.</summary>
    public Func<string, string, string?>? ReportsInstead { get; set; }

    /// <summary>What <c>menu</c> answers instead.</summary>
    public MenuDto? MenuInstead { get; set; }

    /// <summary>The modules of the sample company that are on; null: all.</summary>
    public IReadOnlyCollection<string>? Modules
    {
        get => Shell.Modules;
        set => Shell.Modules = value;
    }

    /// <summary>What the person may do; null: everything they may in the sample company.</summary>
    public IReadOnlyList<string>? Rights { get; set; }

    /// <summary>The modules that are on beside the ones of the sample company.</summary>
    public IReadOnlyList<string> MoreModules { get; set; } = [FakeNotes.Module];

    /// <summary>The entries of one answer of <c>changes</c>.</summary>
    public int PageSize { get; set; } = 2000;

    /// <summary>What <c>changes</c> answers instead, given the cursor it was asked with.</summary>
    public Func<string?, ChangesDto>? ChangesInstead { get; set; }

    /// <summary>The invoices of suppliers somebody uploaded.</summary>
    public FakeImports Imports { get; } = new();

    /// <summary>What <c>notifications</c> answers.</summary>
    public List<Contracts.Notifications.NotificationDto> Notifications { get; } = [];

    /// <summary>The notes of a company; null: the sample one.</summary>
    public FakeNotes Notes(Guid? company = null)
    {
        lock (_gate)
        {
            var id = company ?? SampleCompany.Id;
            return _notes.TryGetValue(id, out var notes) ? notes : _notes[id] = new FakeNotes(_gate, id);
        }
    }

    /// <summary>The contacts and items of a company; null: the sample one.</summary>
    public FakeModules Records(Guid? company = null) => Notes(company).Modules;

    public void GoOffline() => IsReachable = false;

    public void GoOnline() => IsReachable = true;

    /// <summary>The calls of this name, in their order.</summary>
    public IReadOnlyList<Call> CallsOf(string name) => [.. Calls.Where(call => call.Name == name)];

    /// <summary>The answer to the next call of this name (<c>GET changes</c>) is made at once and comes only when the returned source is completed.</summary>
    public TaskCompletionSource HoldCall(string name)
    {
        lock (_gate)
        {
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _heldCalls.Add((name, source));
            return source;
        }
    }

    /// <summary>The body of the last <c>device/start</c>.</summary>
    public JsonObject? LastSignIn { get; private set; }

    /// <summary>The company the last call named (<c>X-MatBiz-Company</c>).</summary>
    public string? LastCompanyHeader => Calls.LastOrDefault()?.Company;

    /// <summary>Every call, in its order.</summary>
    public IReadOnlyList<Call> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>The keys the servers still take.</summary>
    public IReadOnlyList<string> ValidKeys
    {
        get
        {
            lock (_gate)
            {
                return [.. _devices.Select(device => device.Key)];
            }
        }
    }

    /// <summary>The person allows this computer in the browser.</summary>
    public void Approve() => Decide("approved");

    /// <summary>The person says no.</summary>
    public void Deny() => Decide("denied");

    /// <summary>Nobody allowed it in time.</summary>
    public void Expire() => Decide("expired");

    /// <summary>The person removes every device at the server: from now on its keys are no good.</summary>
    public void RemoveDevice()
    {
        lock (_gate)
        {
            _devices.Clear();
        }
    }

    /// <summary>The answer to the next <c>me</c> of this company is made at once and comes only when the returned source is completed.</summary>
    public TaskCompletionSource Hold(Guid company)
    {
        lock (_gate)
        {
            return _held[company] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    protected override void Dispose(bool disposing)
    {
        ServerHttp.UseHandlerForTests(new NoNetwork());
        base.Dispose(disposing);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath.StartsWith(Api, StringComparison.Ordinal) ? uri.AbsolutePath[Api.Length..] : uri.AbsolutePath;
        var key = request.Headers.Authorization?.Parameter;
        var company = request.Headers.TryGetValues(ApiHeaders.Company, out var values) ? values.Single() : null;
        var upload = await FakeImports.ReadAsync(request.Content, cancellationToken);
        var body = request.Content is null || upload is not null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
        HttpResponseMessage answer;
        Task held = Task.CompletedTask;
        lock (_gate)
        {
            var name = $"{request.Method} {path}";
            var idempotencyKey = request.Headers.TryGetValues(ApiHeaders.IdempotencyKey, out var keys) ? keys.Single() : null;
            _calls.Add(new Call(uri.Authority, name, key, company, request.Headers.UserAgent.ToString(), idempotencyKey, body?.ToJsonString() ?? upload?.Name, Uri.UnescapeDataString(uri.Query)));
            if (!IsReachable)
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection could be made.");
            }

            answer = Answer(uri, request.Method, path, key, company, body, idempotencyKey, upload);
            if (idempotencyKey is not null && LostAnswers > 0)
            {
                LostAnswers--;
                throw new TaskCanceledException("No answer in time.", new TimeoutException()); // as HttpClient ends a call that takes too long
            }

            if (idempotencyKey is not null && answer.IsSuccessStatusCode && FaultsAfterProcessing > 0)
            {
                FaultsAfterProcessing--;
                answer = Error(HttpStatusCode.InternalServerError, "unexpected");
            }

            if (_heldCalls.FindIndex(call => call.Name == name) is var at and >= 0)
            {
                held = _heldCalls[at].Source.Task;
                _heldCalls.RemoveAt(at);
            }

            if (path == "me" && Guid.TryParse(company, out var id) && _held.Remove(id, out var source))
            {
                held = source.Task;
            }
        }

        await held.WaitAsync(cancellationToken);
        return answer;
    }

    private HttpResponseMessage Answer(Uri uri, HttpMethod method, string path, string? key, string? company, JsonObject? body, string? idempotencyKey, FakeUpload? upload)
    {
        if (RedirectTo is { } target)
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(target);
            return redirect;
        }

        switch (method.Method, path)
        {
            case ("POST", "device/start") when SupportsSignIn:
                LastSignIn = body;
                (_signIn, _waits, _decision) = ("pending", 0, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                return Json(new JsonObject
                {
                    ["deviceCode"] = DeviceCode, ["userCode"] = UserCode, ["verificationUrl"] = $"{uri.Scheme}://{uri.Authority}/Account/Devices/Link?code={UserCode}",
                    ["interval"] = 3, ["expiresIn"] = 600,
                });
            case ("POST", "device/poll") when SupportsSignIn:
                return Poll(uri.Authority, body?["deviceCode"]?.GetValue<string>());
            case ("POST", "device/start" or "device/poll"):
                return Error(HttpStatusCode.NotFound, ApiCodes.NotFound);
        }

        if (Trouble is { } trouble && (TroubleOnly is null || $"{method} {path}".StartsWith(TroubleOnly, StringComparison.Ordinal)))
        {
            var answer = TroubleCode is { } code ? Error(trouble, code, field: TroubleField) : new HttpResponseMessage(trouble) { Content = new StringContent("<html>Not here</html>", Encoding.UTF8, "text/html") };
            answer.Headers.RetryAfter = RetryAfter is { } time ? new System.Net.Http.Headers.RetryConditionHeaderValue(time) : null;
            return answer;
        }

        var isOfShell = SampleAnswers.Paths.Contains(path.Split('/')[0]) && !Shell.Missing.Contains(path.Split('/')[0]);
        if (!Paths.Contains(path) && path.Split('/')[0] != "notifications" && !FakeNotes.Has(path) && !isOfShell)
        {
            return Error(HttpStatusCode.NotFound, ApiCodes.NotFound);
        }

        if (Shell.Missing.Contains(path))
        {
            return Error(HttpStatusCode.NotFound, ApiCodes.NotFound); // an older server that has only the rest of the module
        }

        if (_devices.Find(device => device.Host == uri.Authority && device.Key == key) is not { } known)
        {
            return Error(HttpStatusCode.Unauthorized, ApiCodes.Unauthorized);
        }

        if (method == HttpMethod.Delete && path == "device")
        {
            _devices.Remove(known);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        Guid? wanted = company is null ? null : Guid.Parse(company);
        if (wanted is not null && Companies.All(choice => choice.Id != wanted))
        {
            return Error(HttpStatusCode.Forbidden, ApiCodes.CompanyForbidden);
        }

        if (FakeDocuments.TypeOf(path) is { } type && Modules?.Contains(type.Split('.')[0]) == false)
        {
            return Error(HttpStatusCode.NotFound, ApiCodes.ModuleOff);
        }

        if (path == FakeImports.Path && method == HttpMethod.Post && Modules?.Contains("purchasing") != false)
        {
            var isAllowed = (Rights ?? SampleCompany.Me(wanted ?? LastCompany, Modules).Rights).Contains("purchasing.invoices.write");
            var (status, made, code) = Imports.Answer(wanted ?? LastCompany ?? Guid.Empty, upload, $"{key} {idempotencyKey}", isAllowed);
            return code is null ? Text(status, made) : Error(status, code, field: code is ApiCodes.Forbidden or ApiCodes.IdempotencyMismatch ? null : "file");
        }

        if (path == "notifications" && method == HttpMethod.Get)
        {
            return Text(HttpStatusCode.OK, JsonSerializer.Serialize(new Contracts.Lists.PageResult<Contracts.Notifications.NotificationDto>([.. Notifications.Where(item => !item.IsRead).OrderByDescending(item => item.CreatedUtc)], Notifications.Count, Notifications.Count, 1, 20), ShellJson.Default.PageResultNotificationDto));
        }

        if (path.Split('/') is ["notifications", var notification, "read"] && Notifications.FindIndex(item => item.Id.ToString("D") == notification) is var place and >= 0)
        {
            Notifications[place] = Notifications[place] with { IsRead = true };
            return Text(HttpStatusCode.OK, JsonSerializer.Serialize(Notifications[place], ShellJson.Default.NotificationDto));
        }

        if (path.Split('/')[0] is "stock" or "purchasing" or "sales" && Modules?.Contains(path.Split('/')[0]) == false)
        {
            return Error(HttpStatusCode.NotFound, ApiCodes.ModuleOff);
        }

        if (method == HttpMethod.Get && FakeDocuments.TypeOf(path) is { } read && !IsReadable(read))
        {
            return Error(HttpStatusCode.Forbidden, ApiCodes.Forbidden);
        }

        if (Records(wanted ?? LastCompany).Picture(path) is { } picture)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(picture) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") } } };
        }

        if (Records(wanted ?? LastCompany).Documents.File(path, uri.Query) is { } file || (file = Records(wanted ?? LastCompany).Stock.File(path)) is not null)
        {
            return file;
        }

        if (path == "changes" || FakeNotes.Has(path))
        {
            return Records(method.Method, path, uri.Query, body, idempotencyKey is null ? null : $"{key} {idempotencyKey}", Notes(wanted ?? LastCompany)); // the server keeps such a key per device key
        }

        if (path == "home" && HomeInstead is { } home)
        {
            return Text(HttpStatusCode.OK, JsonSerializer.Serialize(home, ShellJson.Default.HomeDto));
        }

        if (path.StartsWith("reports/", StringComparison.Ordinal) && ReportsInstead?.Invoke(path, uri.Query) is { } report)
        {
            return Text(HttpStatusCode.OK, report);
        }

        if (path == "menu" && MenuInstead is { } menu)
        {
            return Text(HttpStatusCode.OK, JsonSerializer.Serialize(menu, ShellJson.Default.MenuDto));
        }

        if (isOfShell)
        {
            return OwnTodo(method.Method, path, body) ?? (Shell.Answer(method.Method, path, uri.Query, wanted ?? LastCompany) is { } answer
                ? Text(HttpStatusCode.OK, answer)
                : Error(HttpStatusCode.NotFound, ApiCodes.NotFound));
        }

        return (method.Method, path) switch
        {
            ("GET", "me") => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(Me(known.Account, wanted ?? LastCompany), MatBizJson.Default.MeDto), Encoding.UTF8, "application/json"),
            },
            _ => Error(HttpStatusCode.NotFound, ApiCodes.NotFound),
        };
    }

    /// <summary>A point a person wrote: written, closed (also twice) and deleted; null for any other.</summary>
    private HttpResponseMessage? OwnTodo(string method, string path, JsonObject? body)
    {
        if ((method, path) == ("POST", "todos"))
        {
            var made = new TodoDto(Guid.Parse(body!["id"]!.GetValue<string>()), null, null, null, body["title"]!.GetValue<string>(), null, null, null, null, null, "check", TodoSeverity.Info, null, null, null,
                TodoState.Open, null, null, IsOwn: true, IsDue: false, DateTimeOffset.UnixEpoch, 1);
            _ownTodos.Add(made);
            return Text(HttpStatusCode.Created, JsonSerializer.Serialize(made, ShellJson.Default.TodoDto));
        }

        var id = path.Split('/').ElementAtOrDefault(1);
        var at = _ownTodos.FindIndex(todo => todo.Id.ToString("D") == id);
        if (at < 0)
        {
            return null;
        }

        if (method == "DELETE")
        {
            _ownTodos.RemoveAt(at);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (_ownTodos[at] is { State: TodoState.Open } open)
        {
            _ownTodos[at] = open with { State = TodoState.Done, ClosedBy = TodoClosedBy.Person, ClosedUtc = DateTimeOffset.UnixEpoch, Revision = open.Revision + 1 };
        }

        return Text(HttpStatusCode.OK, JsonSerializer.Serialize(_ownTodos[at], ShellJson.Default.TodoDto));
    }

    private HttpResponseMessage Records(string method, string path, string query, JsonObject? body, string? idempotencyKey, FakeNotes notes)
    {
        if (path == "changes")
        {
            var since = HttpUtility.ParseQueryString(query)["since"];
            var access = string.Join(',', [.. MoreModules, .. Modules is { } on ? on.Prepend("only") : [], .. Rights is { } rights ? rights.Prepend("rights") : []]); // other modules or rights: everything anew
            var changes = ChangesInstead?.Invoke(since) ?? notes.Changes(since, PageSize, access + (notes.Modules.NewItem.UsesPurchasePrices ? "" : ",no-purchase-prices"));
            changes = changes with { Changes = [.. changes.Changes.Where(entry => (entry.Module is "stock" or "purchasing") ? Modules?.Contains(entry.Module) != false && Rights?.Contains(entry.Module + ".read") != false : entry.Type != "kernel.document" || entry.Deleted || IsReadable(notes.Modules.Documents.IsThere(entry.Id) ? notes.Modules.Documents.Find(entry.Id).TypeId : DocumentKinds.Delivery))] };
            return Text(HttpStatusCode.OK, JsonSerializer.Serialize(changes, MatBizJson.Default.ChangesDto));
        }

        var (status, answer, code, field) = notes.Answer(method, path, body, idempotencyKey, query);
        return code is null ? Text(status, answer?.ToJsonString()) : Error(status, code, field: field, current: answer);
    }

    /// <summary>The stream leaves out the documents the person may not read, without a word about them.</summary>
    private bool IsReadable(string type) => Modules?.Contains(type.Split('.')[0]) != false && Rights?.Contains(FakeDocuments.RightOf(type, "read")) != false;

    private static HttpResponseMessage Text(HttpStatusCode status, string? json) => json is null
        ? new HttpResponseMessage(status)
        : new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private MeDto Me(string account, Guid? company)
    {
        var sample = SampleCompany.Me(company, Modules);
        var named = Companies.FirstOrDefault(choice => choice.Id == company);
        return sample with
        {
            Person = sample.Person! with { Id = AccountId(account), Email = account },
            Companies = Companies,
            Company = named is null ? null : sample.Company! with { Id = named.Id, Name = named.Name, SmallBusiness = IsSmallBusiness, Currency = CompanyCurrency ?? sample.Company.Currency },
            Rights = named is null ? [] : Rights ?? sample.Rights,
            Modules = named is null ? [] : [.. sample.Modules, .. MoreModules.Select((module, at) => new MeModuleDto(module, module, "operations", "box", 200 + at))],
            Features = named is null ? [] : sample.Features,
        };
    }

    private static Guid AccountId(string account) => new(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(account)).AsSpan(0, 16));

    private HttpResponseMessage Poll(string host, string? code)
    {
        switch (code == DeviceCode ? _signIn : "expired")
        {
            case "pending":
                return Error((HttpStatusCode)428, ApiCodes.AuthorizationPending, ofSignIn: true);
            case "approved":
                _signIn = "done";
                var key = KeyInstead ?? (++_keys == 1 ? Key : Key + _keys);
                // the same account on the same computer has one device: the old key ends
                _devices.RemoveAll(device => device.Host == host && device.Account == Account);
                _devices.Add(new Device(host, key, Account));
                return Json(new JsonObject { ["token"] = key, ["accountName"] = "Anna Beispiel" });
            case "denied":
                return Error(HttpStatusCode.BadRequest, ApiCodes.AccessDenied, ofSignIn: true);
            default:
                return Error(HttpStatusCode.BadRequest, ApiCodes.ExpiredToken, ofSignIn: true);
        }
    }

    private void Decide(string decision)
    {
        lock (_gate)
        {
            _signIn = decision;
            _decision.TrySetResult();
        }
    }

    /// <summary>In place of the seconds between two questions: the first one comes at once (nobody decided yet), the next one when the person has decided.</summary>
    private Task WaitAsync(TimeSpan pause, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ++_waits == 1 ? Task.CompletedTask : _decision.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Problem details; those of the sign-in name the code and the sentence a second time, as every Mat server does there.</summary>
    private static HttpResponseMessage Error(HttpStatusCode status, string code, bool ofSignIn = false, string? field = null, JsonNode? current = null)
    {
        var sentence = $"Words of the server about {Key}."; // it may hold anything, also the key: MatBiz shows its own
        var problem = new JsonObject
        {
            ["type"] = $"https://biz.example.com/docs/API.md#{code.Replace('_', '-')}", ["title"] = code, ["status"] = (int)status, ["detail"] = sentence, ["code"] = code,
        };
        if (field is not null)
        {
            problem["field"] = field;
        }

        if (current is not null)
        {
            problem["current"] = current;
        }

        if (ofSignIn)
        {
            (problem["error"], problem["message"]) = (code, sentence);
        }

        return new HttpResponseMessage(status) { Content = new StringContent(problem.ToJsonString(), Encoding.UTF8, "application/problem+json") };
    }

    private static HttpResponseMessage Json(JsonObject body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    /// <summary>One call as the server saw it.</summary>
    internal sealed record Call(string Host, string Name, string? Key, string? Company, string UserAgent, string? IdempotencyKey = null, string? Body = null, string Query = "");

    private sealed record Device(string Host, string Key, string Account);
}

/// <summary>In place of the network: a call no test answers fails, it never goes out.</summary>
internal sealed class NoNetwork : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new HttpRequestException(HttpRequestError.ConnectionError, $"A test called {request.RequestUri?.Host} without a FakeMatBiz.");
}
