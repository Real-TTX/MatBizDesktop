using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Core.Models;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// What a call to a server may end with, and what the person reads about it. The sentence of a rule is the one of the server (it comes in the language of the person), at the field the server
/// names; the code only decides what MatBiz does. Trouble that is none of the person's gets a sentence of MatBiz. The log never holds the words of a server.
/// </summary>
internal static class ApiErrors
{
    /// <summary>Why nothing is saved while the server cannot be reached.</summary>
    public static string Offline => T("Ohne Verbindung zum Server lässt sich nichts speichern.", "Nothing can be saved without a connection to the server.");

    public static string SignedOff => T("Dieser Computer ist am Server nicht mehr angemeldet.", "This computer is no longer signed in at the server.");

    /// <summary>The server's no, no network, no answer in time, an answer that is none of MatBiz.</summary>
    public static bool IsServerFault(Exception exception) =>
        exception is MatBizApiException or HttpRequestException or OperationCanceledException or JsonException or NotSupportedException or IOException;

    /// <summary>The change was sent and nobody knows what became of it: it may be stored. A call that never reached a server is not one of these.</summary>
    public static bool IsUncertain(Exception exception) => exception switch
    {
        MatBizApiException api => api.Status is 502 or 503 or 504,
        HttpRequestException http => http.HttpRequestError is not (HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError
            or HttpRequestError.ProxyTunnelError),
        _ => IsServerFault(exception),
    };

    /// <summary>What happened, for the log.</summary>
    public static string Kind(Exception exception) => exception switch
    {
        MatBizApiException api => $"status {api.Status}",
        HttpRequestException http => http.HttpRequestError.ToString(),
        _ => exception.GetType().Name,
    };

    /// <summary>The error of a change as a page shows it.</summary>
    public static BusinessException ToBusiness(Exception exception) => exception switch
    {
        MatBizApiException { Status: 401 } => new BusinessException(SignedOff),
        MatBizApiException { Code: ApiCodes.Forbidden } => new BusinessException(T("Dafür fehlt dir das Recht.", "You don’t have the right to do that.")),
        MatBizApiException { Code: ApiCodes.IdempotencyInProgress } => new BusinessException(T("Der Server arbeitet noch daran, versuch es gleich noch einmal.", "The server is still working on it, try again in a moment.")),
        MatBizApiException { Code: ApiCodes.IdempotencyMismatch } => new BusinessException(T("Das hat nicht geklappt, versuch es noch einmal.", "That did not work, try again.")),
        MatBizApiException { Status: 429 } => new BusinessException(T("Das waren zu viele Anfragen, versuch es gleich noch einmal.", "Those were too many requests, try again in a moment.")),
        MatBizApiException { Status: >= 500 } => new BusinessException(T("Der Server hat gerade ein Problem, versuch es später noch einmal.", "The server has a problem right now, try again later.")),
        MatBizApiException { Status: >= 400 } api when !api.Code.StartsWith("http_", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(api.Message) => new BusinessException(api.Message, api.Field),
        MatBizApiException or JsonException or NotSupportedException => new BusinessException(T("Der Server hat unerwartet geantwortet, versuch es noch einmal.", "The server gave an unexpected answer, try again.")),
        _ when IsUncertain(exception) => new BusinessException(T("Der Server hat nicht geantwortet, versuch es noch einmal.", "The server did not answer, try again.")),
        _ => new BusinessException(Offline),
    };
}
