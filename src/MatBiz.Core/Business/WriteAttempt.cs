using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>What is known about the calls of a <see cref="WriteAttempt"/>.</summary>
internal enum AttemptState
{
    /// <summary>Nothing is open: not sent yet, refused, or done.</summary>
    Settled = 0,

    /// <summary>No answer came to <see cref="WriteAttempt.Open"/>: the server may have done it.</summary>
    Unanswered = 1,

    /// <summary>The server said last that it still works on <see cref="WriteAttempt.Open"/>.</summary>
    Running = 2,
}

/// <summary>One change on its way to the server. The same words go with the same <c>Idempotency-Key</c>, other words are another call.</summary>
internal sealed record WriteCall(HttpMethod Method, string Path, string Body)
{
    public string Key { get; init; } = Guid.NewGuid().ToString("D");

    /// <summary>The device key it was made with: the server knows <see cref="Key"/> only together with that one.</summary>
    public Guid DeviceKeyId { get; init; }

    public bool Says(HttpMethod method, string path, string body) => (Method, Path, Body) == (method, path, body);
}

/// <summary>
/// One thing a person does, however often it is sent. A form makes one when it opens, keeps it to its end and gives it to every call of <see cref="Records"/>; a button without a form makes one
/// for each press. Pressing "Speichern" again after the server did not answer then saves once, not twice, and what was typed for one company is never written into another: the attempt belongs
/// to the connection and the company that are open when it is made.
/// </summary>
public sealed class WriteAttempt
{
    private readonly Guid? _connection;
    private readonly Guid? _company;
    private readonly Lock _gate = new();
    private WriteCall? _sent; // on its way: nobody knows yet how it ends
    private int _isClaimed;

    public WriteAttempt()
    {
        var access = Session.Access;
        (_connection, _company) = (access?.ConnectionId, access?.Company);
    }

    /// <summary>The id of a record that is being created: the same until it is there.</summary>
    internal Guid NewId { get; private set; } = Guid.CreateVersion7();

    internal AttemptState State { get; private set; }

    /// <summary>A call went out under <see cref="NewId"/> and did not succeed. Also one the server failed at may have left the record there.</summary>
    internal bool WasSent { get; private set; }

    /// <summary>The call nobody knows the end of; null when the attempt is <see cref="AttemptState.Settled"/>.</summary>
    internal WriteCall? Open { get; private set; }

    /// <summary>The connection and the company it was made for; null: none was open.</summary>
    internal (Guid Connection, Guid Company)? Home => _connection is { } connection && _company is { } company ? (connection, company) : null;

    /// <summary>What is done once after the yes (a print) belongs to whoever asks first: several may hear of the same yes. True: do it.</summary>
    internal bool Claim() => Interlocked.Exchange(ref _isClaimed, 1) == 0;

    internal bool BelongsTo(SyncRun run) => run.ConnectionId == _connection && run.CompanyId == _company;

    /// <summary>The call with these words: the open one once more, the one that is on its way when somebody pressed twice, or a new one.</summary>
    internal WriteCall CallFor(HttpMethod method, string path, string body, Guid deviceKeyId = default)
    {
        lock (_gate)
        {
            return Open is { } open && open.Says(method, path, body) ? open
                : _sent is { } sent && sent.Says(method, path, body) ? sent
                : _sent = new WriteCall(method, path, body) { DeviceKeyId = deviceKeyId };
        }
    }

    /// <summary>A call did not succeed. What says nothing about an open call leaves it open.</summary>
    internal void Failed(WriteCall call, ChangeOutcome outcome)
    {
        lock (_gate)
        {
            _sent = _sent == call ? null : _sent;
            WasSent = true;
            (Open, State) = outcome switch
            {
                ChangeOutcome.Running => (call, AttemptState.Running),
                ChangeOutcome.Unknown => (call, AttemptState.Unanswered),
                ChangeOutcome.Refused when call == Open => (null, AttemptState.Settled),
                _ => (Open, Open is null ? AttemptState.Settled : AttemptState.Unanswered),
            };
        }
    }

    /// <summary>The server did it, or the id is taken: what comes next is another thing.</summary>
    internal void StartAnew()
    {
        lock (_gate)
        {
            (NewId, Open, State, _sent, WasSent) = (Guid.CreateVersion7(), null, AttemptState.Settled, null, false);
        }
    }
}

/// <summary>What a person typed, for the server: the input DTO of the module as JSON. <see cref="Records"/> adds the id and the revision itself.</summary>
public sealed class RecordInput
{
    private readonly JsonObject _fields;

    private RecordInput(JsonObject fields) => _fields = fields;

    /// <summary>The input as JSON; <paramref name="json"/> comes from the source generator of the module (the published program is trimmed).</summary>
    public static RecordInput Of<TInput>(TInput input, JsonTypeInfo<TInput> json) =>
        new(JsonSerializer.SerializeToNode(input, json) as JsonObject ?? throw new ArgumentException("The input is no JSON object.", nameof(input)));

    /// <summary>The body of a call.</summary>
    internal static string Body(RecordInput? input, Guid? id, long? revision)
    {
        var fields = input?._fields.DeepClone().AsObject() ?? [];
        if (id is { } chosen)
        {
            fields["id"] = chosen;
        }

        if (revision is { } seen)
        {
            fields["revision"] = seen;
        }

        return fields.ToJsonString();
    }

    internal static HttpContent Content(string body) => new StringContent(body, Encoding.UTF8, "application/json");
}
