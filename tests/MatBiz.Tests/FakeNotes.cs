using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Core.Business;

namespace MatBiz.Tests;

/// <summary>The record of the tests, a kind no module of MatBiz has: the real ones come with their packages (D-05).</summary>
internal sealed record NoteDto(Guid Id, long Revision, string Title, string? Text = null, bool IsDone = false, bool IsLocked = false);

internal sealed record NoteInput(string? Title, string? Text = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(NoteDto))]
[JsonSerializable(typeof(NoteInput))]
internal sealed partial class NoteJson : JsonSerializerContext;

/// <summary>
/// The notes of one company of <see cref="FakeMatBiz"/>: a list with its changes in their order, as the server keeps them, and the rules of every module's endpoint (docs/API.md): the revision, the
/// id the client chose, the <c>Idempotency-Key</c>, <c>409</c> with the record of now.
/// </summary>
internal sealed class FakeNotes(Lock gate, Guid company)
{
    public const string Module = "sample";
    public const string Type = "sample.note";
    public const string List = "sample/notes";

    private readonly Dictionary<Guid, NoteDto> _notes = [];
    private readonly HashSet<Guid> _deleted = [];
    private int _generation;
    private readonly List<(string Type, Guid Id, long Revision, bool IsDeleted)> _log = [];
    private readonly Dictionary<string, (string Request, HttpStatusCode Status, string? Answer, string? Code, string? Field)> _done = [];
    private readonly Dictionary<string, (string Method, string Path, JsonObject? Body)> _slow = [];
    private FakeModules? _modules;

    /// <summary>The records of the modules; they stand in the same stream.</summary>
    public FakeModules Modules => _modules ??= new FakeModules(gate, this);

    /// <summary>The stream only names the records, without what stands in them: their kind has no reader at the server.</summary>
    public bool NamesOnly { get; set; }

    /// <summary>Every note.</summary>
    public IReadOnlyList<NoteDto> All
    {
        get
        {
            lock (gate)
            {
                return [.. _notes.Values];
            }
        }
    }

    /// <summary>So many of the next calls with an <c>Idempotency-Key</c> find the first one still running.</summary>
    public int StillRunning { get; set; }

    /// <summary>So many of the next calls with an <c>Idempotency-Key</c> are begun and not done before <see cref="FinishSlow"/>: nobody sees anything of them until then.</summary>
    public int SlowCalls { get; set; }

    /// <summary>The code every change is refused with, for a reason that lies elsewhere (a link that is still there); null: none is.</summary>
    public string? Refusal { get; set; }

    /// <summary>What a retained document names: deleting it locks it, the answer is <c>200</c> with the record. Deleting it once more changes nothing and answers the same.</summary>
    public HashSet<Guid> Retained { get; } = [];

    public static bool Has(string path) => path == List || path.StartsWith(List + "/", StringComparison.Ordinal) || FakeModules.Has(path);

    /// <summary>A line of the stream about a record of another kind.</summary>
    internal void Log(string type, Guid id, long revision, bool isDeleted) => _log.Add((type, id, revision, isDeleted));

    /// <summary>The program registers the kind of the tests.</summary>
    public static CacheKind<NoteDto> Register() =>
        CacheKinds.Register(Module, Type, new RecordPaths(List), NoteJson.Default.NoteDto, note => note.Title, note => note.Text ?? "");

    public static RecordInput Input(string title, string? text = null) => RecordInput.Of(new NoteInput(title, text), NoteJson.Default.NoteInput);

    public NoteDto? Find(Guid id)
    {
        lock (gate)
        {
            return _notes.GetValueOrDefault(id);
        }
    }

    /// <summary>Somebody else makes a note.</summary>
    public NoteDto AddOnServer(string title, string? text = null)
    {
        lock (gate)
        {
            return Store(new NoteDto(Guid.NewGuid(), 1, title, text));
        }
    }

    /// <summary>Somebody else changes a note.</summary>
    public NoteDto ChangeOnServer(Guid id, Func<NoteDto, NoteDto> change)
    {
        lock (gate)
        {
            return Store(change(_notes[id]) with { Id = id, Revision = _notes[id].Revision + 1 });
        }
    }

    /// <summary>The server is set up again with only this note, from a backup: the old cursors are no good any more. The real server does the same, its cursor changes with every restore.</summary>
    public void StartAgain(NoteDto note)
    {
        lock (gate)
        {
            _generation++;
            _notes.Clear();
            _log.Clear();
            Store(note);
        }
    }

    public void DeleteOnServer(Guid id)
    {
        lock (gate)
        {
            Delete(id);
        }
    }

    /// <summary>A note is gone and the stream never says so.</summary>
    public void Forget(Guid id)
    {
        lock (gate)
        {
            _notes.Remove(id);
        }
    }

    /// <summary>A day has passed: the server does not know the keys of the calls any more.</summary>
    public void ForgetKeys()
    {
        lock (gate)
        {
            _done.Clear();
        }
    }

    /// <summary>The server is done with its slow calls.</summary>
    public void FinishSlow()
    {
        lock (gate)
        {
            foreach (var (key, (method, path, body)) in _slow)
            {
                Remember(key, $"{method} {path} {body?.ToJsonString()}", Do(method, path, body));
            }

            _slow.Clear();
        }
    }

    /// <summary>A record of a kind this client does not know, or of one it has no content for.</summary>
    public Guid AddOther(string type)
    {
        lock (gate)
        {
            var id = Guid.NewGuid();
            _log.Add((type, id, 1, false));
            return id;
        }
    }

    /// <summary>
    /// <c>GET changes</c>: the lines after the cursor, of every record only the newest line of the page, with the record as it is now. The cursor holds the company, what the person may see and
    /// the position; any other one starts from the beginning. The generation in it is the one of the real server's cursor: a restore of the server renews it.
    /// </summary>
    public ChangesDto Changes(string? since, int pageSize, string modules)
    {
        lock (gate)
        {
            var prefix = $"{company:N}.{_generation}.{modules}.";
            var known = Decode(since);
            var from = known?.StartsWith(prefix, StringComparison.Ordinal) == true ? int.Parse(known[prefix.Length..]) : (int?)null;
            var page = _log.Skip(from ?? 0).Take(pageSize).ToList();
            var to = (from ?? 0) + page.Count;
            var entries = page.Where((line, at) => page.FindLastIndex(other => other.Id == line.Id) == at).Select(Entry).ToList();
            return new ChangesDto(Convert.ToBase64String(Encoding.UTF8.GetBytes(prefix + to)), to < _log.Count, from is null, entries);
        }
    }

    /// <summary>The endpoints; a code instead of a body is a problem.</summary>
    public (HttpStatusCode Status, JsonNode? Answer, string? Code, string? Field) Answer(string method, string path, JsonObject? body, string? idempotencyKey, string query = "")
    {
        var request = $"{method} {path} {body?.ToJsonString()}";
        if (idempotencyKey is null)
        {
            return Do(method, path, body, query);
        }

        if (StillRunning > 0)
        {
            StillRunning--;
            return (HttpStatusCode.Conflict, null, ApiCodes.IdempotencyInProgress, null);
        }

        if (_slow.ContainsKey(idempotencyKey) || SlowCalls > 0)
        {
            SlowCalls -= _slow.TryAdd(idempotencyKey, (method, path, body)) ? 1 : 0;
            return (HttpStatusCode.Conflict, null, ApiCodes.IdempotencyInProgress, null);
        }

        FinishSlow(); // another change of the record waits in the database for the slow one

        if (_done.TryGetValue(idempotencyKey, out var done))
        {
            return done.Request == request
                ? (done.Status, done.Answer is null ? null : JsonNode.Parse(done.Answer), done.Code, done.Field)
                : (HttpStatusCode.UnprocessableEntity, null, ApiCodes.IdempotencyMismatch, null);
        }

        var answer = Do(method, path, body);
        Remember(idempotencyKey, request, answer);
        return answer;
    }

    private void Remember(string key, string request, (HttpStatusCode Status, JsonNode? Answer, string? Code, string? Field) answer) =>
        _done[key] = (request, answer.Status, answer.Answer?.ToJsonString(), answer.Code, answer.Field);

    private (HttpStatusCode Status, JsonNode? Answer, string? Code, string? Field) Do(string method, string path, JsonObject? body, string query = "")
    {
        if (FakeModules.Has(path))
        {
            var (status, answer, code, field) = Modules.Answer(method, path, body, query);
            return (status, answer, code, field);
        }

        if (path == List)
        {
            return method == "POST" ? Create(body!) : (HttpStatusCode.MethodNotAllowed, null, "method", null);
        }

        var parts = path[(List.Length + 1)..].Split('/');
        if (!Guid.TryParse(parts[0], out var id) || !_notes.TryGetValue(id, out var note))
        {
            return (HttpStatusCode.NotFound, null, ApiCodes.NotFound, null);
        }

        if (method == "GET")
        {
            return Ok(note);
        }

        if (body?["revision"]?.GetValue<long>() is { } seen && seen != note.Revision)
        {
            return (HttpStatusCode.Conflict, Json(note), ApiCodes.Conflict, null);
        }

        switch (method, parts)
        {
            case ("PUT", [_]):
                return Rule(body!) ?? Ok(Store(note with { Revision = note.Revision + 1, Title = Title(body!), Text = body!["text"]?.GetValue<string>() }));
            case ("DELETE", [_]) when Refusal is { } code:
                return (HttpStatusCode.UnprocessableEntity, null, code, null);
            case ("DELETE", [_]) when Retained.Contains(id):
                return Ok(note.IsLocked ? note : Store(note with { Revision = note.Revision + 1, IsLocked = true }));
            case ("DELETE", [_]):
                Delete(id);
                return (HttpStatusCode.NoContent, null, null, null);
            case ("POST", [_, "actions", "finish"]):
                return Ok(Store(note with { Revision = note.Revision + 1, IsDone = true }));
            default:
                return (HttpStatusCode.NotFound, null, ApiCodes.NotFound, null);
        }
    }

    private (HttpStatusCode, JsonNode?, string?, string?) Create(JsonObject body)
    {
        var id = body["id"]?.GetValue<Guid>() ?? Guid.NewGuid();
        if (_notes.TryGetValue(id, out var there))
        {
            return Ok(there); // the same create once more
        }

        return _deleted.Contains(id)
            ? (HttpStatusCode.Conflict, null, "id_taken", null)
            : Rule(body) ?? (HttpStatusCode.Created, Json(Store(new NoteDto(id, 1, Title(body), body["text"]?.GetValue<string>()))), null, null);
    }

    private (HttpStatusCode, JsonNode?, string?, string?)? Rule(JsonObject body) =>
        Refusal is { } code ? (HttpStatusCode.UnprocessableEntity, null, code, null)
        : Title(body).Length == 0 ? (HttpStatusCode.UnprocessableEntity, null, "required", "title") : null;

    private static string Title(JsonObject body) => body["title"]?.GetValue<string>() ?? "";

    private NoteDto Store(NoteDto note)
    {
        _notes[note.Id] = note;
        _log.Add((Type, note.Id, note.Revision, false));
        return note;
    }

    private void Delete(Guid id)
    {
        _log.Add((Type, id, _notes[id].Revision + 1, true));
        _notes.Remove(id);
        _deleted.Add(id);
    }

    private ChangeEntryDto Entry((string Type, Guid Id, long Revision, bool IsDeleted) line)
    {
        var note = _notes.GetValueOrDefault(line.Id);
        var ofModule = Modules.Record(line.Type, line.Id);
        var isDeleted = line.IsDeleted || (line.Type == Type && note is null) || (line.Type is ContactService.Type or ItemService.Type && ofModule is null) || (line.Type == "kernel.document" && !Modules.Documents.IsThere(line.Id) && !Modules.Stock.Data.Deliveries.ContainsKey(line.Id));
        JsonElement? record = isDeleted || NamesOnly ? null
            : ofModule is not null ? JsonSerializer.SerializeToElement(ofModule)
            : note is not null ? JsonSerializer.SerializeToElement(note, NoteJson.Default.NoteDto)
            : line.Type.EndsWith(".empty", StringComparison.Ordinal) || line.Type == "kernel.document" ? null
            : JsonSerializer.SerializeToElement(new JsonObject { ["id"] = line.Id, ["revision"] = line.Revision, ["fromTheFuture"] = true });
        return new ChangeEntryDto(line.Type.Split('.')[0], line.Type, line.Id, line.Revision, isDeleted, Now, record);
    }

    private static DateTimeOffset Now => Core.Infrastructure.AppClock.UtcNow;

    private static (HttpStatusCode, JsonNode?, string?, string?) Ok(NoteDto note) => (HttpStatusCode.OK, Json(note), null, null);

    private static JsonNode Json(NoteDto note) => JsonSerializer.SerializeToNode(note, NoteJson.Default.NoteDto)!;

    private static string? Decode(string? cursor)
    {
        try
        {
            return cursor is null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
