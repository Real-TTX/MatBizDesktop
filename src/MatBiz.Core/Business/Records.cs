using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// The one way to change a record: online, at the server, which decides. Its answer goes into the <see cref="Cache"/> at once and comes back as the record. Without a connection nothing is sent and
/// nothing is kept for later. Every change names the revision the person saw; when somebody was faster it is a <see cref="ConflictException"/> with the record of now, and nothing is overwritten.
/// Every other no is a <see cref="BusinessException"/> with the field it belongs to.
/// </summary>
public static class Records
{
    /// <summary>How long to wait before the server is asked once more what became of a change it did not answer.</summary>
    private static readonly TimeSpan RepeatPause = TimeSpan.FromSeconds(1);

    /// <summary>The waits while the server still works on the first call with the same key.</summary>
    private static readonly TimeSpan[] InProgressPauses = [TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)];

    /// <summary>
    /// Creates a record; its id is chosen here, so sending it again never makes a second one. A <see cref="ConflictException"/> says that an earlier try did arrive, with other words than these:
    /// the page goes on with that record.
    /// </summary>
    /// <param name="input">What the person typed.</param>
    /// <param name="attempt">The form's; null for a single try.</param>
    /// <param name="type">The kind, where several have the same DTO.</param>
    /// <param name="ct">Ends the waiting; the server may have done it all the same.</param>
    public static Task<T> CreateAsync<T>(RecordInput input, WriteAttempt? attempt = null, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(input);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => CreateAsync(kind, input, attempt ?? new WriteAttempt(), ct), CancellationToken.None);
    }

    /// <summary>Saves a record the person changed. <paramref name="expectedRevision"/> is the one of the record the form was filled with.</summary>
    public static Task<T> SaveAsync<T>(Guid id, RecordInput input, long expectedRevision, WriteAttempt? attempt = null, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(input);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => ChangeAsync(kind, id, HttpMethod.Put, kind.Paths.Record(id), RecordInput.Body(input, id, expectedRevision), attempt ?? new WriteAttempt(), ct), CancellationToken.None);
    }

    /// <summary>Runs an action of a record (<c>issue</c>); which ones there are now says the record. <paramref name="body"/> is what the action asks for, the revision included.</summary>
    public static Task<T> ActionAsync<T>(Guid id, string action, RecordInput? body = null, WriteAttempt? attempt = null, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => ChangeAsync(kind, id, HttpMethod.Post, kind.Paths.Action(id, action), RecordInput.Body(body, null, null), attempt ?? new WriteAttempt(), ct), CancellationToken.None);
    }

    /// <summary>Deletes a record as the person saw it.</summary>
    public static Task DeleteAsync<T>(Guid id, long revision, WriteAttempt? attempt = null, string? type = null, CancellationToken ct = default)
        where T : class
    {
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => DeleteAsync(kind, id, revision, attempt ?? new WriteAttempt(), ct), CancellationToken.None);
    }

    private static async Task<T> CreateAsync<T>(CacheKind<T> kind, RecordInput input, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        var run = Writable();
        for (var isAgain = false; ; isAgain = true)
        {
            var id = attempt.NewId;
            var body = RecordInput.Body(input, id, null);
            try
            {
                if (attempt.IsUncertain && !attempt.IsSame(Request(HttpMethod.Post, kind.Paths.List, body)))
                {
                    // the server answers a second post with the record of the first one: with other words now, it would look saved and be lost
                    await RefuseWhenThereAsync(run, kind, id, ct).ConfigureAwait(false);
                }

                var answer = await SendAsync(run, HttpMethod.Post, kind.Paths.List, body, attempt, ct).ConfigureAwait(false);
                return Done(run, kind, SyncRun.IdOf(answer) ?? id, answer, attempt);
            }
            catch (MatBizApiException exception) when (exception.Code == "id_taken" && !isAgain)
            {
                attempt.TakeNewId();
                attempt.IsUncertain = false;
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception))
            {
                ct.ThrowIfCancellationRequested();
                throw Told(run, kind, id, exception);
            }
        }
    }

    private static async Task<T> ChangeAsync<T>(CacheKind<T> kind, Guid id, HttpMethod method, string path, string body, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        var run = Writable();
        try
        {
            return Done(run, kind, id, await SendAsync(run, method, path, body, attempt, ct).ConfigureAwait(false), attempt);
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            ct.ThrowIfCancellationRequested();
            throw Told(run, kind, id, exception);
        }
    }

    private static async Task DeleteAsync<T>(CacheKind<T> kind, Guid id, long revision, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        var run = Writable();
        try
        {
            await SendAsync(run, HttpMethod.Delete, kind.Paths.Record(id), RecordInput.Body(null, null, revision), attempt, ct).ConfigureAwait(false);
        }
        catch (MatBizApiException exception) when (attempt.IsUncertain && exception is { Status: 404, Code: ApiCodes.NotFound })
        {
            // the try nobody answered did it
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            ct.ThrowIfCancellationRequested();
            throw Told(run, kind, id, exception);
        }

        attempt.Finish();
        run.Remove(kind, id, revision);
        run.Wake();
    }

    /// <summary>The sync of the open company while its server answers; otherwise nothing is sent at all.</summary>
    private static SyncRun Writable() => SyncService.CanWrite && SyncService.Open is { } run ? run : throw new BusinessException(ApiErrors.Offline);

    private static string Request(HttpMethod method, string path, string body) => $"{method} {path} {body}";

    /// <summary>
    /// Sends one change. When nobody knows what became of it (no answer in time, the connection broke) it goes once more with the same key: the server then answers what it did the first time.
    /// </summary>
    private static async Task<JsonElement> SendAsync(SyncRun run, HttpMethod method, string path, string body, WriteAttempt attempt, CancellationToken ct)
    {
        var key = attempt.KeyFor(Request(method, path, body));
        var (isAgain, waits) = (false, 0);
        while (true)
        {
            try
            {
                using var content = RecordInput.Content(body);
                if (method == HttpMethod.Delete)
                {
                    await run.Client.DeleteAsync(path, content, key, ct).ConfigureAwait(false);
                    return default;
                }

                return method == HttpMethod.Put
                    ? await run.Client.PutAsync(path, content, MatBizJson.Default.JsonElement, key, ct).ConfigureAwait(false)
                    : await run.Client.PostAsync(path, content, MatBizJson.Default.JsonElement, key, ct).ConfigureAwait(false);
            }
            catch (MatBizApiException exception) when (exception.Code == ApiCodes.IdempotencyInProgress && waits < InProgressPauses.Length)
            {
                attempt.IsUncertain = true;
                await Pause.WaitAsync(InProgressPauses[waits++], ct).ConfigureAwait(false);
            }
            catch (MatBizApiException exception) when (exception.Code == ApiCodes.IdempotencyMismatch)
            {
                attempt.DropKey(); // pressing the button again is to work
                throw;
            }
            catch (Exception exception) when (ApiErrors.IsUncertain(exception))
            {
                attempt.IsUncertain = true;
                if (isAgain || ct.IsCancellationRequested)
                {
                    throw;
                }

                isAgain = true;
                await Pause.WaitAsync(RepeatPause, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task RefuseWhenThereAsync<T>(SyncRun run, CacheKind<T> kind, Guid id, CancellationToken ct)
        where T : class
    {
        try
        {
            var there = await run.Client.GetAsync(kind.Paths.Record(id), MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
            throw Conflict(run, kind, id, there);
        }
        catch (MatBizApiException exception) when (exception is { Status: 404, Code: ApiCodes.NotFound })
        {
            // it never arrived
        }
    }

    private static T Done<T>(SyncRun run, CacheKind<T> kind, Guid id, JsonElement answer, WriteAttempt attempt)
        where T : class
    {
        attempt.Finish();
        var record = run.Take(kind, id, answer);
        run.Wake();
        return record ?? throw new BusinessException(CoreLanguage.T("Gespeichert, aber diese Version von MatBiz kann die Antwort nicht lesen.", "Saved, but this version of MatBiz can’t read the answer."));
    }

    private static ConflictException Conflict<T>(SyncRun run, CacheKind<T> kind, Guid id, JsonElement current)
        where T : class =>
        new(CoreLanguage.T("Dieser Datensatz wurde inzwischen geändert.", "This record has been changed meanwhile."), run.Take(kind, id, current));

    /// <summary>What a no of the server means for the rest of the program, and what the person reads about it.</summary>
    private static BusinessException Told<T>(SyncRun run, CacheKind<T> kind, Guid id, Exception exception)
        where T : class
    {
        Log.Info($"A change of {kind.Type} was not saved: {ApiErrors.Kind(exception)}");
        switch (exception)
        {
            case MatBizApiException { Code: ApiCodes.Conflict, Current: { ValueKind: JsonValueKind.Object } current }:
                return Conflict(run, kind, id, current);
            case MatBizApiException { Status: 401 } or MatBizApiException { Code: ApiCodes.Forbidden or ApiCodes.CompanyForbidden or ApiCodes.ModuleOff }:
                run.AskWhoIsSignedIn();
                break;
            case MatBizApiException { Code: ApiCodes.IdempotencyMismatch }:
                ProblemReports.WriteFault($"{kind.Type}: the server got the same Idempotency-Key with other words.");
                break;
            case MatBizApiException { Status: 429 }:
                break; // it asked for fewer questions, not for one more
            default:
                run.Wake(); // the server is away, or the record is: the sync finds out
                break;
        }

        return ApiErrors.ToBusiness(exception);
    }
}
