using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace MatBiz.Core.Business;

/// <summary>
/// One thing a person does, however often it is sent. A form keeps one from its opening to its end and gives it to every call of <see cref="Records"/>: pressing "Speichern" again after the
/// server did not answer then saves once, not twice. The same words go with the same <c>Idempotency-Key</c>, other words with a new one; a new record keeps its id all the time.
/// </summary>
public sealed class WriteAttempt
{
    private string? _request;

    /// <summary>The id of a record that is being created.</summary>
    internal Guid NewId { get; private set; } = Guid.CreateVersion7();

    internal string Key { get; private set; } = "";

    /// <summary>The last call ended without an answer: the server may have done it.</summary>
    internal bool IsUncertain { get; set; }

    internal bool IsSame(string request) => _request == request;

    /// <summary>The key that goes with these words.</summary>
    internal string KeyFor(string request)
    {
        if (_request != request)
        {
            (_request, Key) = (request, Guid.NewGuid().ToString("D"));
        }

        return Key;
    }

    /// <summary>The next call gets a new key, whatever it says.</summary>
    internal void DropKey() => _request = null;

    internal void TakeNewId() => NewId = Guid.CreateVersion7();

    /// <summary>The server did it: what comes next is another thing.</summary>
    internal void Finish()
    {
        (_request, Key, IsUncertain) = (null, "", false);
        TakeNewId();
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
