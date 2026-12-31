using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Core.Models;

namespace MatBiz.Core.Infrastructure;

/// <summary>What became of a change that was sent and did not succeed.</summary>
internal enum ChangeOutcome
{
    /// <summary>MatBiz looked at it and said no: the server did nothing.</summary>
    Refused = 0,

    /// <summary>MatBiz did not look at it (no way to the server, the key, a right, too many calls) or undid it (a fault). It says nothing about an earlier try.</summary>
    NotDone = 1,

    /// <summary>The first call with the same key still runs.</summary>
    Running = 2,

    /// <summary>Nobody knows: no answer in time, a broken connection, an answer that is none of MatBiz (a proxy).</summary>
    Unknown = 3,
}

/// <summary>
/// What a call to a server may end with, and what the person reads about it. The sentence of a rule is the one of the server (it comes in the language of the person), at the field the server
/// names; the code only decides what MatBiz does. Trouble that is none of the person's gets a sentence of MatBiz. The log never holds the words of a server.
/// </summary>
internal static class ApiErrors
{
    /// <summary>Why nothing is saved while the server cannot be reached.</summary>
    public static string Offline => T("Ohne Verbindung zum Server lässt sich nichts speichern.", "Nothing can be saved without a connection to the server.");

    /// <summary>The same while an earlier try is open.</summary>
    public static string MaybeSaved => T("Vielleicht ist es schon gespeichert, versuch es noch einmal.", "It may be saved already, try again.");

    public static string SignedOff => T("Dieser Computer ist am Server nicht mehr angemeldet.", "This computer is no longer signed in at the server.");

    /// <summary>The server's no, no network, no answer in time, an answer that is none of MatBiz.</summary>
    public static bool IsServerFault(Exception exception) =>
        exception is MatBizApiException or HttpRequestException or OperationCanceledException or JsonException or NotSupportedException or IOException;

    /// <summary>What the end of a call says about the change it carried.</summary>
    public static ChangeOutcome OutcomeOf(Exception exception) => exception switch
    {
        MatBizApiException { Code: ApiCodes.IdempotencyInProgress } => ChangeOutcome.Running,
        MatBizApiException { Status: 401 or 403 or 429 } or MatBizApiException { Code: ApiCodes.ModuleOff } => ChangeOutcome.NotDone, // asked before the change is looked at
        MatBizApiException { Status: 502 or 503 or 504 } => ChangeOutcome.Unknown,
        MatBizApiException api when !IsOfMatBiz(api) => ChangeOutcome.Unknown,
        MatBizApiException { Status: >= 500 } => ChangeOutcome.NotDone,
        MatBizApiException { Status: >= 400 } => ChangeOutcome.Refused,
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError
            or HttpRequestError.ProxyTunnelError } => ChangeOutcome.NotDone,
        _ => ChangeOutcome.Unknown,
    };

    /// <summary>The server does not have what the path names: the record, or only an action of it. A proxy's 404 says nothing.</summary>
    public static bool IsNotFound(MatBizApiException exception) => exception is { Status: 404, Code: ApiCodes.NotFound };

    /// <summary>MatBiz itself said no to a question: a right, a module, a rule. The key, the company and too many calls are another matter: they say nothing about what was asked for.</summary>
    public static bool IsRefusal(Exception exception) =>
        exception is MatBizApiException { Status: >= 400 and < 500 and not 401 and not 429, Code: not ApiCodes.CompanyForbidden } api && IsOfMatBiz(api);

    /// <summary>What happened, for the log.</summary>
    public static string Kind(Exception exception) => exception switch
    {
        MatBizApiException api => $"status {api.Status}",
        HttpRequestException http => http.HttpRequestError.ToString(),
        _ => exception.GetType().Name,
    };

    /// <summary>The error of a change as a page shows it.</summary>
    /// <param name="exception">What the last call ended with.</param>
    /// <param name="isOpen">A try before it had no answer: nobody may read then that nothing was saved.</param>
    public static BusinessException ToBusiness(Exception exception, bool isOpen) => exception switch
    {
        MatBizApiException { Status: 429 or >= 500 } or HttpRequestException when isOpen && !IsUnanswered(exception) => new BusinessException(MaybeSaved),
        MatBizApiException { Status: 401 } => new BusinessException(SignedOff),
        MatBizApiException { Code: ApiCodes.Forbidden } => new BusinessException(Business.WriteAccess.NoRight),
        MatBizApiException { Code: ApiCodes.IdempotencyInProgress } => new BusinessException(T("Der Server arbeitet noch daran, versuch es gleich noch einmal.", "The server is still working on it, try again in a moment.")),
        MatBizApiException { Code: ApiCodes.IdempotencyMismatch } => new BusinessException(T("Das hat nicht geklappt, versuch es noch einmal.", "That did not work, try again.")),
        MatBizApiException { Status: 429 } => new BusinessException(T("Das waren zu viele Anfragen, versuch es gleich noch einmal.", "Those were too many requests, try again in a moment.")),
        MatBizApiException { Status: >= 500 } => new BusinessException(T("Der Server hat gerade ein Problem, versuch es später noch einmal.", "The server has a problem right now, try again later.")),
        MatBizApiException { Status: >= 400 } api when IsOfMatBiz(api) && !string.IsNullOrWhiteSpace(api.Message) => new BusinessException(api.Message, api.Field),
        MatBizApiException or JsonException or NotSupportedException => new BusinessException(T("Der Server hat unerwartet geantwortet, versuch es noch einmal.", "The server gave an unexpected answer, try again.")),
        _ when IsUnanswered(exception) => new BusinessException(T("Der Server hat nicht geantwortet, versuch es noch einmal.", "The server did not answer, try again.")),
        _ => NotReached(),
    };

    /// <summary><see cref="Offline"/> as an error.</summary>
    public static BusinessException NotReached() => new(Offline) { IsNotReached = true };

    private static bool IsUnanswered(Exception exception) => exception is not MatBizApiException && OutcomeOf(exception) == ChangeOutcome.Unknown;

    /// <summary>The client gives an answer without a code of MatBiz one of its own (<c>http_405</c>).</summary>
    private static bool IsOfMatBiz(MatBizApiException exception) => !exception.Code.StartsWith("http_", StringComparison.Ordinal);
}
