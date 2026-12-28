namespace MatBiz.Core.Models;

/// <summary>What a waiting draft does at the server.</summary>
public enum OutboxOperation
{
    /// <summary>It is new.</summary>
    Create = 0,

    /// <summary>It changes a draft the server has.</summary>
    Update = 1,
}

/// <summary>How far a waiting draft is.</summary>
public enum OutboxState
{
    /// <summary>It was not sent yet.</summary>
    Pending = 0,

    /// <summary>It was sent, and nobody knows what became of it: it goes again with the same key and must not change until then.</summary>
    Sent = 1,

    /// <summary>The server has another state of the document, or not the document any more. The person decides.</summary>
    Conflict = 2,

    /// <summary>The server said no (<see cref="OutboxEntry.Error"/>).</summary>
    Refused = 3,
}

/// <summary>A draft that was written without the server and is not there yet. There is one for a document at most.</summary>
public sealed record OutboxEntry
{
    /// <summary>The <c>Idempotency-Key</c> of its call. It stands for exactly one content: other words get another one.</summary>
    public required Guid Id { get; init; }

    public required string Module { get; init; }

    /// <summary>The type of the document (<c>sales.quote</c>).</summary>
    public required string Kind { get; init; }

    /// <summary>The document; a new one has this id at the server too.</summary>
    public required Guid RecordId { get; init; }

    public required OutboxOperation Operation { get; init; }

    /// <summary>The revision the person changed; 0 for a new document.</summary>
    public long BaseRevision { get; init; }

    /// <summary>The body of the call, letter by letter: what goes a second time has to be what went the first time.</summary>
    public required string Json { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    public OutboxState State { get; init; }

    /// <summary>How often it was sent.</summary>
    public int Attempts { get; init; }

    /// <summary>What the server said, or why it did not arrive.</summary>
    public string? Error { get; init; }

    /// <summary>The input <see cref="Error"/> is about, as the server names it.</summary>
    public string? Field { get; init; }

    /// <summary>The document as the server has it, for a conflict; null in one: the server does not have it any more.</summary>
    public string? ServerJson { get; init; }

    /// <summary>It goes to the server by itself.</summary>
    public bool IsWaiting => State is OutboxState.Pending or OutboxState.Sent;

    /// <summary>Another program or person deleted the document at the server.</summary>
    public bool IsGone => State == OutboxState.Conflict && ServerJson is null;
}
