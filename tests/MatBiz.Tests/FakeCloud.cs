using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using MatBiz.Core.Infrastructure;
using MatCloud.Contract;

namespace MatBiz.Tests;

/// <summary>
/// MatCloud in memory, after its docs/CONTRACT.md (1.45.0) and what its server does with a request (DeviceEndpoints, DeviceLinkService, SyncService): the sign-in in the browser, the hand-over of
/// MatLauncher, the account, signing out, and the general sync with one revision counter, tombstones and the last writer by <c>updatedAt</c>. It reads and writes the JSON by hand and refuses a
/// request with a field too many or too few, so the copied classes are checked against the words of the contract and not against themselves (<c>CloudTests.The_calls_have_the_fields_of_the_contract</c>).
/// </summary>
internal sealed class FakeCloud : HttpMessageHandler
{
    public const string Server = "https://cloud.example.com";

    public const string Code = "ABCD-EFGH";

    public const string SwitchedOffWords = "MatBiz ist in dieser MatCloud ausgeschaltet. Bitte an die Administration wenden.";

    /// <summary>What every key of this MatCloud starts with, so a test can look for one anywhere.</summary>
    public const string KeyStart = "mctoken-";

    private static readonly string[] ItemFields = ["collection", "key", "data", "contentHash", "updatedAt", "isDeleted", "source", "revision"];

    private readonly Lock _gate = new();
    private readonly List<Link> _links = [];
    private readonly List<Device> _devices = [];
    private readonly Dictionary<(string User, string Collection, string Key), JsonObject> _items = [];
    private readonly List<Call> _calls = [];
    private TaskCompletionSource _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private (bool IsBefore, TaskCompletionSource Reached, TaskCompletionSource Go)? _held;
    private long _revision;
    private int _made;

    public FakeCloud() => CloudClient.UseHandlerForTests(this, WaitAsync);

    /// <summary>Who is signed in in the browser.</summary>
    public string Account { get; set; } = "anna@klangwerk.example";

    /// <summary>False: nobody answers.</summary>
    public bool IsReachable { get; set; } = true;

    /// <summary>MatCloud (or what stands in front of it) answers every call with this status and its own words.</summary>
    public HttpStatusCode? Trouble { get; set; }

    /// <summary>The administration has switched MatBiz off.</summary>
    public bool IsSwitchedOff { get; set; }

    /// <summary>Another page than MatCloud's own for the sign-in.</summary>
    public string? Page { get; set; }

    /// <summary>This many of the next questions whether the person decided get no answer.</summary>
    public int LostPolls { get; set; }

    /// <summary>The largest number of items one answer of <c>changes</c> has (the real one stops at 200, or at 8 million characters).</summary>
    public int PageSize { get; set; } = 200;

    /// <summary>In place of the key of the next sign-in.</summary>
    public string? KeyInstead { get; set; }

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

    /// <summary>The computers signed in, as the page of the devices names them.</summary>
    public IReadOnlyList<Device> Devices
    {
        get
        {
            lock (_gate)
            {
                return [.. _devices];
            }
        }
    }

    /// <summary>Everything the account keeps, tombstones included.</summary>
    public IReadOnlyList<JsonObject> Items
    {
        get
        {
            lock (_gate)
            {
                return [.. _items.Values.Select(item => item.DeepClone().AsObject())];
            }
        }
    }

    public void Approve() => Decide("Approved");

    public void Deny() => Decide("Denied");

    public void Expire() => Decide("Expired");

    /// <summary>
    /// The next question whether the person decided takes long: MatCloud works on it only later (<paramref name="isBefore"/>), or has done so and its answer is on the way. Await the first task to
    /// know that the question is out, set the other for it to go on.
    /// </summary>
    public (Task Reached, TaskCompletionSource Go) HoldPoll(bool isBefore)
    {
        var held = (isBefore, Reached: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Go: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        _held = held;
        return (held.Reached.Task, held.Go);
    }

    /// <summary>The person removes every computer on the page of the devices.</summary>
    public void RemoveDevices()
    {
        lock (_gate)
        {
            _devices.Clear();
        }
    }

    /// <summary>Another program or a later version writes an entry of the account.</summary>
    public void Put(string collection, string key, string? data, DateTimeOffset updatedAt)
    {
        lock (_gate)
        {
            Store(new JsonObject { ["collection"] = collection, ["key"] = key, ["data"] = data, ["updatedAt"] = updatedAt, ["isDeleted"] = data is null }, "OTHER");
        }
    }

    /// <summary>MatLauncher leaves a sign-in for MatBiz on this computer, as it does before it installs it.</summary>
    public void LeaveHandoff(string expiresAt = "2100-01-01T00:00:00Z", string server = Server)
    {
        lock (_gate)
        {
            var link = new Link($"HAND-{++_made}", $"poll-{_made}", AppInfo.MachineName, AppInfo.PlatformName.ToLowerInvariant(), "Approved");
            _links.Add(link);
            CloudHandoff.Write(CloudApps.Biz, new DeviceHandoff(server, link.PollToken, Account, DateTimeOffset.Parse(expiresAt, System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    protected override void Dispose(bool disposing)
    {
        CloudClient.UseHandlerForTests(new NoNetwork());
        base.Dispose(disposing);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var held = request.RequestUri!.AbsolutePath.EndsWith("/link/poll", StringComparison.Ordinal) ? _held : null;
        _held = held is null ? _held : null;
        if (held is { IsBefore: true } before)
        {
            before.Reached.SetResult();
            await before.Go.Task.WaitAsync(cancellationToken);
        }

        var answer = Handle(request, body);
        if (held is { IsBefore: false } after)
        {
            after.Reached.SetResult();
            await after.Go.Task.WaitAsync(cancellationToken);
        }

        return answer;
    }

    private HttpResponseMessage Handle(HttpRequestMessage request, string? body)
    {
        lock (_gate)
        {
            var uri = request.RequestUri!;
            var key = request.Headers.Authorization is { Scheme: "Bearer" } authorization ? authorization.Parameter : null;
            var call = new Call(uri.Authority, $"{request.Method} {uri.AbsolutePath}", key, request.Headers.UserAgent.ToString(), body, request.ToString());
            _calls.Add(call);
            if (!IsReachable)
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection could be made.");
            }

            var answer = Answer(call, uri, request);
            answer.Headers.TryAddWithoutValidation("X-MatCloud-Protocol", "1");
            return answer;
        }
    }

    private HttpResponseMessage Answer(Call call, Uri uri, HttpRequestMessage request)
    {
        if (Trouble is { } trouble)
        {
            return new HttpResponseMessage(trouble) { Content = new StringContent($"<html>Words of the server {call.Key}</html>", Encoding.UTF8, "text/html") };
        }

        if (!request.Headers.TryGetValues("X-MatCloud-Protocol", out var protocol) || protocol.Single() != "1")
        {
            return Error(HttpStatusCode.BadRequest, "Diese App ist neuer als die MatCloud.");
        }

        var body = call.Body is { Length: > 0 } text ? JsonNode.Parse(text)!.AsObject() : [];
        switch (call.Name)
        {
            case "POST /api/v1/devices/link":
                return Start(body);
            case "POST /api/v1/devices/link/poll":
                return Poll(body);
        }

        if (_devices.Find(known => known.Key == call.Key) is not { } device)
        {
            return Error(HttpStatusCode.Unauthorized, "Dieses Gerät ist nicht (mehr) angemeldet.");
        }

        if (IsSwitchedOff && call.Name != "POST /api/v1/devices/logout")
        {
            return Error(HttpStatusCode.Forbidden, SwitchedOffWords);
        }

        switch (call.Name)
        {
            case "POST /api/v1/devices/logout":
                _devices.Remove(device);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case "GET /api/v1/account":
                return Json(AccountOf(device));
            case "GET /api/v1/sync/changes":
                return Changes(device, HttpUtility.ParseQueryString(uri.Query));
            case "POST /api/v1/sync/push":
                return Push(device, body);
            default:
                return Error(HttpStatusCode.NotFound, "Nicht gefunden.");
        }
    }

    private HttpResponseMessage Start(JsonObject body)
    {
        if (Wrong(body, "deviceName", "platform", "appVersion", "app") is { } wrong)
        {
            return wrong;
        }

        if (Text(body, "app") != "biz")
        {
            return Error(HttpStatusCode.BadRequest, "Diese App kennt die MatCloud nicht. Bitte die MatCloud aktualisieren.", "app");
        }

        if (Text(body, "deviceName") is not { Length: > 0 and <= 100 } name)
        {
            return Error(HttpStatusCode.BadRequest, "Der Gerätename fehlt oder ist zu lang (höchstens 100 Zeichen).", "deviceName");
        }

        if (IsSwitchedOff)
        {
            return Error(HttpStatusCode.BadRequest, SwitchedOffWords, "app");
        }

        _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var link = new Link(Code, $"poll-{++_made}", name, Text(body, "platform").ToLowerInvariant(), "Pending");
        _links.Add(link);
        return Json(new JsonObject
        {
            ["code"] = link.Code,
            ["verificationUrl"] = Page ?? $"{Server}/Connect?code={link.Code}",
            ["pollToken"] = link.PollToken,
            ["expiresInSeconds"] = 600,
            ["intervalSeconds"] = 2,
        });
    }

    private HttpResponseMessage Poll(JsonObject body)
    {
        if (Wrong(body, "pollToken") is { } wrong)
        {
            return wrong;
        }

        if (LostPolls > 0)
        {
            LostPolls--;
            throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection could be made.");
        }

        var link = _links.Find(known => known.PollToken == Text(body, "pollToken"));
        if (link is not { State: "Approved" })
        {
            return Json(new JsonObject { ["state"] = link?.State ?? "Expired" }); // unknown, too old or used
        }

        // the token goes out exactly once, and a computer that signs in again with the same app replaces its entry
        _links.Remove(link);
        _devices.RemoveAll(known => known.User == Account && known.Name == link.Name && known.Platform == link.Platform);
        var device = new Device(++_made, KeyInstead ?? KeyStart + _made, Account, link.Name, link.Platform);
        _devices.Add(device);
        return Json(new JsonObject
        {
            ["state"] = "Approved",
            ["login"] = new JsonObject { ["token"] = device.Key, ["deviceId"] = device.Id, ["account"] = AccountOf(device) },
        });
    }

    private HttpResponseMessage Changes(Device device, System.Collections.Specialized.NameValueCollection query)
    {
        var since = long.Parse(query["since"] ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var limit = Math.Clamp(int.Parse(query["limit"] ?? "200", System.Globalization.CultureInfo.InvariantCulture), 1, PageSize);
        var rows = _items.Where(item => item.Key.User == device.User).Select(item => item.Value).Where(item => Revision(item) > since).OrderBy(Revision).ToList();
        var page = rows.Take(limit).ToList();
        return Json(new JsonObject
        {
            ["items"] = new JsonArray([.. page.Select(item => item.DeepClone())]),
            ["latest"] = page.Count > 0 ? Revision(page[^1]) : since,
            ["hasMore"] = rows.Count > page.Count,
        });
    }

    private HttpResponseMessage Push(Device device, JsonObject body)
    {
        if (Wrong(body, "items") is { } wrong)
        {
            return wrong;
        }

        var items = body["items"]!.AsArray().Select(item => item!.AsObject()).ToList();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.FirstOrDefault(field => !ItemFields.Contains(field.Key)).Key is { } unknown)
            {
                return Error(HttpStatusCode.BadRequest, $"Unbekanntes Feld {unknown}.", $"items[{i}]");
            }

            if (!SyncContract.IsValidCollection(Text(item, "collection")) || !SyncContract.IsValidKey(Text(item, "key")))
            {
                return Error(HttpStatusCode.BadRequest, "Die Sammlung oder der Schlüssel ist ungültig.", $"items[{i}].key");
            }

            if (!IsDeleted(item) && item["data"] is null)
            {
                return Error(HttpStatusCode.BadRequest, "Ein Eintrag ohne Inhalt muss gelöscht sein.", $"items[{i}].data");
            }
        }

        if (items.Count > 200 || items.GroupBy(item => (Text(item, "collection"), Text(item, "key"))).Any(group => group.Count() > 1))
        {
            return Error(HttpStatusCode.BadRequest, "Ein Eintrag kommt zweimal vor.", "items");
        }

        var results = new JsonArray();
        foreach (var item in items)
        {
            var before = _items.GetValueOrDefault((device.User, Text(item, "collection"), Text(item, "key")));
            var isOld = before is not null && When(before) > When(item);
            var row = isOld ? before! : Store(item, device.Name, device.User);
            var result = new JsonObject { ["collection"] = Text(item, "collection"), ["key"] = Text(item, "key"), ["revision"] = Revision(row), ["applied"] = !isOld };
            if (isOld)
            {
                result["current"] = row.DeepClone();
            }

            results.Add(result);
        }

        return Json(new JsonObject { ["results"] = results, ["latest"] = _revision });
    }

    /// <summary>Stores an item as the server does: a tombstone loses its content, and a field without a value is not in the answers.</summary>
    private JsonObject Store(JsonObject item, string source, string? user = null)
    {
        var row = new JsonObject { ["collection"] = Text(item, "collection"), ["key"] = Text(item, "key") };
        if (!IsDeleted(item))
        {
            row["data"] = Text(item, "data");
        }

        row["updatedAt"] = When(item);
        row["isDeleted"] = IsDeleted(item);
        row["source"] = source;
        row["revision"] = ++_revision;
        _items[(user ?? Account, Text(item, "collection"), Text(item, "key"))] = row;
        return row;
    }

    private void Decide(string state)
    {
        lock (_gate)
        {
            for (var i = 0; i < _links.Count; i++)
            {
                _links[i] = _links[i].State == "Pending" ? _links[i] with { State = state } : _links[i];
            }

            _decision.TrySetResult();
        }
    }

    /// <summary>In place of the two seconds between two questions: until the person has decided, never the clock.</summary>
    private Task WaitAsync(TimeSpan time, CancellationToken ct)
    {
        lock (_gate)
        {
            return _decision.Task.WaitAsync(ct);
        }
    }

    private static JsonObject AccountOf(Device device) => new()
    {
        ["userName"] = device.User,
        ["displayName"] = "Anna Berger",
        ["deviceName"] = device.Name,
        ["app"] = "biz",
        ["serverVersion"] = "0.1.240",
        ["userId"] = 7,
    };

    /// <summary>A request has exactly the fields of the contract.</summary>
    private static HttpResponseMessage? Wrong(JsonObject body, params string[] fields) =>
        body.Select(field => field.Key).Order().SequenceEqual(fields.Order()) ? null : Error(HttpStatusCode.BadRequest, $"Felder: {string.Join(", ", body.Select(field => field.Key))}");

    private static string Text(JsonObject body, string field) => body[field]?.GetValue<string>() ?? "";

    private static bool IsDeleted(JsonObject item) => item["isDeleted"]?.GetValue<bool>() == true;

    private static long Revision(JsonObject item) => item["revision"]!.GetValue<long>();

    private static DateTimeOffset When(JsonObject item) => item["updatedAt"]!.GetValue<DateTimeOffset>();

    private static HttpResponseMessage Error(HttpStatusCode status, string message, string? field = null)
    {
        var body = new JsonObject { ["message"] = message };
        if (field is not null)
        {
            body["field"] = field;
        }

        return Json(body, status);
    }

    private static HttpResponseMessage Json(JsonObject body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    /// <summary>One call as MatCloud saw it; <paramref name="Body"/> is every byte that was sent, <paramref name="Head"/> the address and the headers.</summary>
    internal sealed record Call(string Host, string Name, string? Key, string UserAgent, string? Body, string Head);

    internal sealed record Device(long Id, string Key, string User, string Name, string Platform);

    private sealed record Link(string Code, string PollToken, string Name, string Platform, string State);
}
