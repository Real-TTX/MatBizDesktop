namespace MatBiz.Core.Models;

/// <summary>How a question to the server ended that only reads.</summary>
public enum AnswerState
{
    /// <summary>The answer is here.</summary>
    Here = 0,

    /// <summary>This server does not have it (an older one): the page does without.</summary>
    Missing = 1,

    /// <summary>No answer: the server is away or has a problem. What the page shows already stays.</summary>
    NotReached = 2,

    /// <summary>Another company is open by now: the answer is nobody's any more.</summary>
    Outdated = 3,

    /// <summary>The server is there and said no (a right that is gone, a rule): asking again changes nothing. Only the questions that ask for it get it (<see cref="ServerAnswer{T}.Reason"/>).</summary>
    Refused = 4,
}

/// <summary>
/// An answer of the server for a page that reads; <paramref name="Value"/> is null unless it is <see cref="AnswerState.Here"/>. Only the search has a value without an answer: what this computer
/// knows, and the state says that it is not the server's.
/// </summary>
public sealed record ServerAnswer<T>(AnswerState State, T? Value = null)
    where T : class
{
    /// <summary>Why it is <see cref="AnswerState.Refused"/>, as the person reads it.</summary>
    public string? Reason { get; init; }
}
