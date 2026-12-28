using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Client;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// The one way to change a record: online, at the server, which decides. Its answer goes into the <see cref="Cache"/> at once and comes back as the record. Without a connection nothing is sent and
/// nothing is kept for later. Every change names the revision the person saw; when somebody was faster it is a <see cref="ConflictException"/> with the record of now, and nothing is overwritten.
/// Every other no is a <see cref="BusinessException"/> with the field it belongs to.
/// <para>Every change needs a <see cref="WriteAttempt"/>: it says for which company the change was meant, and it knows a change that was sent before without an answer.</para>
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
    /// <param name="attempt">The form's, made when it opened.</param>
    /// <param name="type">The kind, where several have the same DTO.</param>
    /// <param name="ct">Ends the waiting; the server may have done it all the same.</param>
    public static Task<T> CreateAsync<T>(RecordInput input, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(attempt);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => CreateAsync(kind, kind.Paths.List, input, attempt, ct), CancellationToken.None);
    }

    /// <summary>
    /// Creates a record that comes from another one, at the path the server has for it (<c>sales/quotes/{id}/order</c>). As every new record it gets its id here: pressing the button again after an
    /// answer that never came leads to the same record, not to a second one.
    /// </summary>
    public static Task<T> CreateAtAsync<T>(string path, RecordInput input, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(attempt);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => CreateAsync(kind, path, input, attempt, ct), CancellationToken.None);
    }

    /// <summary>The record as the server has it at this moment, in the cache from now on; null: it is gone. Without an answer it is a <see cref="BusinessException"/>, as for a change.</summary>
    public static Task<T?> FreshAsync<T>(Guid id, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(attempt);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(RunAsync, CancellationToken.None);

        async Task<T?> RunAsync()
        {
            var run = Writable(attempt);
            try
            {
                return await ReadAsync(run, kind, id, seen: 0, ct).ConfigureAwait(false) is { } record ? run.Take(kind, id, record) : null;
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception))
            {
                throw await ToldAsync(run, kind, id, attempt, exception, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Saves a record the person changed. <paramref name="expectedRevision"/> is the one of the record the form was filled with; null where the server lets several people write at once (each counts
    /// other items of the same stocktake).
    /// </summary>
    public static Task<T> SaveAsync<T>(Guid id, RecordInput input, long? expectedRevision, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(attempt);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => ChangeAsync(kind, id, HttpMethod.Put, kind.Paths.Record(id), RecordInput.Body(input, id, expectedRevision), attempt, ct), CancellationToken.None);
    }

    /// <summary>Runs an action of a record (<c>issue</c>); which ones there are now says the record. <paramref name="body"/> is what the action asks for, the revision included.</summary>
    public static Task<T> ActionAsync<T>(Guid id, string action, WriteAttempt attempt, RecordInput? body = null, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(attempt);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => ChangeAsync(kind, id, HttpMethod.Post, kind.Paths.Action(id, action), RecordInput.Body(body, null, null), attempt, ct), CancellationToken.None);
    }

    /// <summary>
    /// Deletes a record as the person saw it. Null: it is gone. A record: the server keeps it (a contact a retained document names is locked instead), and this is how it is now.
    /// </summary>
    public static Task<T?> DeleteAsync<T>(Guid id, long revision, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(attempt);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => DeleteAsync(kind, id, revision, attempt, ct), CancellationToken.None);
    }

    /// <summary>
    /// Saves a part of a record that has a path of its own: the one of <paramref name="partId"/>, or one that something else than an id tells from the others (a person of a company). The server saves
    /// it at once, the record itself stays as it is. The next question for the list of the parts brings it.
    /// </summary>
    /// <param name="id">The record.</param>
    /// <param name="parts">The word of the path (<c>addresses</c>).</param>
    /// <param name="partId">The part; null: the input names it.</param>
    /// <param name="input">What the person typed.</param>
    /// <param name="revision">The revision the form was filled with, where the part has one.</param>
    /// <param name="attempt">The form's, made when it opened.</param>
    /// <param name="type">The kind of the record, where several have the same DTO.</param>
    /// <param name="ct">Ends the waiting; the server may have done it all the same.</param>
    public static Task SavePartAsync<T>(Guid id, string parts, Guid? partId, RecordInput input, long? revision, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(input);
        return PartAsync(CacheKinds.One<T>(type), id, partId is null ? HttpMethod.Post : HttpMethod.Put, parts, partId, RecordInput.Body(input, null, revision), attempt, ct);
    }

    /// <summary>
    /// Makes a new part of a record (an address of a contact, a price of an item). As a new record it gets its id here, so sending it again never makes a second one. A <see cref="ConflictException"/>
    /// without a record says that an earlier try did arrive, with other words than these: the page goes back to the list of the parts.
    /// </summary>
    /// <param name="id">The record.</param>
    /// <param name="parts">The word of the path (<c>addresses</c>).</param>
    /// <param name="input">What the person typed.</param>
    /// <param name="attempt">The form's, made when it opened.</param>
    /// <param name="type">The kind of the record, where several have the same DTO.</param>
    /// <param name="ct">Ends the waiting; the server may have done it all the same.</param>
    public static Task CreatePartAsync<T>(Guid id, string parts, RecordInput input, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parts);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(attempt);
        var kind = CacheKinds.One<T>(type);
        return Task.Run(() => CreatePartAsync(kind, id, $"{kind.Paths.Record(id)}/{parts}", input, attempt, ct), CancellationToken.None);
    }

    /// <summary>Deletes a part of a record; one that is gone already is no error. <paramref name="revision"/> is the one the person saw, where the part has one.</summary>
    public static Task DeletePartAsync<T>(Guid id, string parts, Guid partId, long? revision, WriteAttempt attempt, string? type = null, CancellationToken ct = default)
        where T : class => PartAsync(CacheKinds.One<T>(type), id, HttpMethod.Delete, parts, partId, RecordInput.Body(null, null, revision), attempt, ct);

    /// <summary>
    /// Does something at the server that leaves no record of the cache behind: a booking, a receipt, the orders of a proposal. The stream brings what follows from it, the answer says what was done.
    /// Sent again with the same words after an answer that never came it is done once.
    /// </summary>
    /// <param name="path">Where it is posted.</param>
    /// <param name="input">What the person typed.</param>
    /// <param name="json">The answer.</param>
    /// <param name="attempt">The form's, made when it opened.</param>
    /// <param name="madeAt">
    /// The list where the thing it makes stands with an id chosen here (<c>purchasing/receipts</c>): the server is then asked whether an earlier try arrived. Null: the server takes no id, so other
    /// words after an open try are refused once and the person looks first.
    /// </param>
    /// <param name="ct">Ends the waiting; the server may have done it all the same.</param>
    public static Task<TAnswer> PostAsync<TAnswer>(string path, RecordInput input, JsonTypeInfo<TAnswer> json, WriteAttempt attempt, string? madeAt = null, CancellationToken ct = default)
        where TAnswer : class => TellAsync(HttpMethod.Post, path, input, json, attempt, madeAt, ct);

    /// <summary>Saves a value that belongs to a record but is none (the reorder level of an item); the input names the revision the person saw. A <see cref="ConflictException"/> has the value of now.</summary>
    public static Task<TAnswer> PutAsync<TAnswer>(string path, RecordInput input, JsonTypeInfo<TAnswer> json, WriteAttempt attempt, CancellationToken ct = default)
        where TAnswer : class => TellAsync(HttpMethod.Put, path, input, json, attempt, null, ct);

    private static Task<TAnswer> TellAsync<TAnswer>(HttpMethod method, string path, RecordInput input, JsonTypeInfo<TAnswer> json, WriteAttempt attempt, string? madeAt, CancellationToken ct)
        where TAnswer : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(attempt);
        return Task.Run(() => RunAsync(isAgain: false), CancellationToken.None);

        async Task<TAnswer> RunAsync(bool isAgain)
        {
            var run = Writable(attempt);
            if (method == HttpMethod.Post && madeAt is null && attempt.Open is { } before && before.DeviceKeyId != run.DeviceKeyId)
            {
                throw AskToLook(run, attempt); // the server would take the same call for a new one, for it knows its key only together with the device key
            }

            var id = attempt.NewId;
            var call = attempt.CallFor(method, path, RecordInput.Body(input, madeAt is null ? null : id, null), run.DeviceKeyId);
            JsonElement answer;
            try
            {
                if (method == HttpMethod.Post && attempt.Open is { } open && open != call && !await WasRefusedAsync(run, attempt, open, ct).ConfigureAwait(false))
                {
                    if (madeAt is null)
                    {
                        throw AskToLook(run, attempt);
                    }

                    if (await IsThereAsync(run, $"{madeAt}/{id:D}", ct).ConfigureAwait(false))
                    {
                        attempt.StartAnew();
                        run.Wake();
                        throw new ConflictException(SavedAlready, null);
                    }
                }

                answer = await SendAsync(run, attempt, call, ct).ConfigureAwait(false);
            }
            catch (MatBizApiException exception) when (exception.Code == "id_taken" && madeAt is not null && !isAgain)
            {
                attempt.StartAnew(); // an earlier try used it up
                return await RunAsync(isAgain: true).ConfigureAwait(false);
            }
            catch (MatBizApiException exception) when (exception.Code == ApiCodes.Conflict)
            {
                run.Wake();
                throw new ConflictException(ChangedMeanwhile, exception.Current is { ValueKind: JsonValueKind.Object } current ? Read(current) : null);
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception))
            {
                ct.ThrowIfCancellationRequested();
                Log.Info($"{path.Split('/')[0]}: something was not done: {ApiErrors.Kind(exception)}");
                Follow(run, path.Split('/')[0], exception);
                throw ApiErrors.ToBusiness(exception, isOpen: attempt.State != AttemptState.Settled);
            }

            attempt.StartAnew();
            run.Wake();
            return Read(answer) ?? throw Unreadable;
        }

        TAnswer? Read(JsonElement answer)
        {
            try
            {
                return answer.ValueKind == JsonValueKind.Object ? answer.Deserialize(json) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>Nobody can tell whether the first try was done: the person looks. What they send afterwards is another call, for they have read it then.</summary>
    private static BusinessException AskToLook(SyncRun run, WriteAttempt attempt)
    {
        attempt.StartAnew();
        run.Wake();
        return new BusinessException(T("Der erste Versuch blieb ohne Antwort. Sieh nach, ob er angekommen ist, bevor du es noch einmal machst.", "The first try got no answer. Check whether it arrived before you do it again."));
    }

    /// <summary>The server has something at this path.</summary>
    private static async Task<bool> IsThereAsync(SyncRun run, string path, CancellationToken ct)
    {
        try
        {
            await run.Client.GetAsync(path, MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
            return true;
        }
        catch (MatBizApiException exception) when (ApiErrors.IsNotFound(exception))
        {
            return false;
        }
    }

    private static Task PartAsync<T>(CacheKind<T> kind, Guid id, HttpMethod method, string parts, Guid? partId, string body, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parts);
        ArgumentNullException.ThrowIfNull(attempt);
        var path = $"{kind.Paths.Record(id)}/{parts}" + (partId is { } part ? $"/{part:D}" : "");
        return Task.Run(RunAsync, CancellationToken.None);

        async Task RunAsync()
        {
            var run = Writable(attempt);
            try
            {
                await SendAsync(run, attempt, attempt.CallFor(method, path, body), ct).ConfigureAwait(false);
            }
            catch (MatBizApiException exception) when (method == HttpMethod.Delete && ApiErrors.IsNotFound(exception))
            {
                // gone is what the person wanted, whoever did it
            }
            catch (MatBizApiException exception) when (exception.Code == ApiCodes.Conflict)
            {
                throw new ConflictException(ChangedMeanwhile, null); // the state of now is the one of the part, not of the record
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception))
            {
                throw await ToldAsync(run, kind, id, attempt, exception, ct).ConfigureAwait(false);
            }

            attempt.StartAnew();
            run.Wake(); // the record may tell of its parts
        }
    }

    private static async Task CreatePartAsync<T>(CacheKind<T> kind, Guid id, string path, RecordInput input, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        var run = Writable(attempt);
        for (var isAgain = false; ; isAgain = true)
        {
            var call = attempt.CallFor(HttpMethod.Post, path, RecordInput.Body(input, attempt.NewId, null));
            try
            {
                if (attempt.Open is { } open && open != call && !await WasRefusedAsync(run, attempt, open, ct).ConfigureAwait(false) && await HasPartAsync(run, path, attempt.NewId, ct).ConfigureAwait(false))
                {
                    throw new ConflictException(SavedAlready, null);
                }

                await SendAsync(run, attempt, call, ct).ConfigureAwait(false);
                break;
            }
            catch (MatBizApiException exception) when (exception.Code == "id_taken" && !isAgain)
            {
                attempt.StartAnew();
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception))
            {
                throw await ToldAsync(run, kind, id, attempt, exception, ct).ConfigureAwait(false);
            }
        }

        attempt.StartAnew();
        run.Wake(); // the record may tell of its parts
    }

    /// <summary>The list of the parts has one with this id.</summary>
    private static async Task<bool> HasPartAsync(SyncRun run, string path, Guid part, CancellationToken ct)
    {
        var list = await run.Client.GetAsync(path, MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
        return list.ValueKind == JsonValueKind.Array && list.EnumerateArray().Any(entry => SyncRun.IdOf(entry) == part);
    }

    private static async Task<T> CreateAsync<T>(CacheKind<T> kind, string path, RecordInput input, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        var run = Writable(attempt);
        for (var isAgain = false; ; isAgain = true)
        {
            var id = attempt.NewId;
            var call = attempt.CallFor(HttpMethod.Post, path, RecordInput.Body(input, id, null));
            try
            {
                if (attempt.Open is { } open && open != call)
                {
                    // the server answers a second create with the record of the first one: with other words now, it would look saved and be lost
                    await RefuseWhenThereAsync(run, kind, id, attempt, open, ct).ConfigureAwait(false);
                }

                var answer = await SendAsync(run, attempt, call, ct).ConfigureAwait(false);
                return await DoneAsync(run, kind, SyncRun.IdOf(answer) ?? id, answer, attempt, ct).ConfigureAwait(false);
            }
            catch (MatBizApiException exception) when (exception.Code == "id_taken" && !isAgain)
            {
                attempt.StartAnew();
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception))
            {
                throw await ToldAsync(run, kind, id, attempt, exception, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<T> ChangeAsync<T>(CacheKind<T> kind, Guid id, HttpMethod method, string path, string body, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        var run = Writable(attempt);
        try
        {
            var answer = await SendAsync(run, attempt, attempt.CallFor(method, path, body), ct).ConfigureAwait(false);
            return await DoneAsync(run, kind, id, answer, attempt, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            throw await ToldAsync(run, kind, id, attempt, exception, ct).ConfigureAwait(false);
        }
    }

    private static async Task<T?> DeleteAsync<T>(CacheKind<T> kind, Guid id, long revision, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        var run = Writable(attempt);
        try
        {
            await SendAsync(run, attempt, attempt.CallFor(HttpMethod.Delete, kind.Paths.Record(id), RecordInput.Body(null, null, revision)), ct).ConfigureAwait(false);
        }
        catch (MatBizApiException exception) when (ApiErrors.IsNotFound(exception))
        {
            // gone is what the person wanted, whoever did it
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            throw await ToldAsync(run, kind, id, attempt, exception, ct).ConfigureAwait(false);
        }

        attempt.StartAnew();
        var kept = await LookAsync(run, kind, id, revision, ct).ConfigureAwait(false); // the client of the contracts does not say whether the server deleted or kept it
        run.Wake();
        return kept;
    }

    /// <summary>The sync of the company the attempt was made for, while it is open and its server answers; otherwise nothing is sent at all.</summary>
    private static SyncRun Writable(WriteAttempt attempt)
    {
        var run = SyncService.Open;
        if (run is not null && !attempt.BelongsTo(run))
        {
            throw OfAnotherCompany;
        }

        return run is not null && SyncService.CanWrite ? run : throw (attempt.Open is null ? ApiErrors.NotReached() : new BusinessException(ApiErrors.MaybeSaved));
    }

    internal static BusinessException OfAnotherCompany => new(CoreLanguage.T("Das gehört zu einer anderen Firma, wechsle zuerst dorthin.", "This belongs to another company, switch to it first."));

    /// <summary>
    /// Sends one change. When nobody knows what became of it (no answer in time, the connection broke) it goes once more with the same key: the server then answers what it did the first time.
    /// <paramref name="isAskedAnew"/>: a no to a call that was open may be as old as its first try, whose reason can be gone. It did nothing, so the words go again as a new call.
    /// </summary>
    private static async Task<JsonElement> SendAsync(SyncRun run, WriteAttempt attempt, WriteCall call, CancellationToken ct, bool isAskedAnew = true)
    {
        var (isRepeated, waits) = (false, 0);
        while (true)
        {
            var wasOpen = attempt.Open == call;
            TimeSpan pause;
            try
            {
                return await SendOnceAsync(run.Client, call, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception))
            {
                var outcome = ApiErrors.OutcomeOf(exception);
                attempt.Failed(call, outcome);
                switch (outcome)
                {
                    case ChangeOutcome.Unknown when !isRepeated && !ct.IsCancellationRequested:
                        (isRepeated, pause) = (true, RepeatPause);
                        break;
                    case ChangeOutcome.Running when waits < InProgressPauses.Length:
                        pause = InProgressPauses[waits++];
                        break;
                    case ChangeOutcome.Refused when wasOpen && isAskedAnew:
                        call = attempt.CallFor(call.Method, call.Path, call.Body, call.DeviceKeyId);
                        continue;
                    default:
                        throw;
                }
            }

            await Pause.WaitAsync(pause, ct).ConfigureAwait(false);
        }
    }

    /// <summary>One call, once.</summary>
    internal static async Task<JsonElement> SendOnceAsync(MatBizClient client, WriteCall call, CancellationToken ct)
    {
        using var content = RecordInput.Content(call.Body);
        if (call.Method == HttpMethod.Delete)
        {
            await client.DeleteAsync(call.Path, content, call.Key, ct).ConfigureAwait(false);
            return default;
        }

        return call.Method == HttpMethod.Put
            ? await client.PutAsync(call.Path, content, MatBizJson.Default.JsonElement, call.Key, ct).ConfigureAwait(false)
            : await client.PostAsync(call.Path, content, MatBizJson.Default.JsonElement, call.Key, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Before other words are created under the id of an open call: is the record of the first words there? While the server works on them a look would not find it yet, so it is asked for the end
    /// of that call first. A call nobody answered is not sent again: it may never have arrived, and would create the words the person has just corrected.
    /// </summary>
    private static async Task RefuseWhenThereAsync<T>(SyncRun run, CacheKind<T> kind, Guid id, WriteAttempt attempt, WriteCall open, CancellationToken ct)
        where T : class
    {
        if (!await WasRefusedAsync(run, attempt, open, ct).ConfigureAwait(false) && await ReadAsync(run, kind, id, seen: 0, ct).ConfigureAwait(false) is { } there)
        {
            throw Conflict(run, kind, id, there);
        }
    }

    /// <summary>The server was still working on an open call and says now that it did nothing: other words may go. False: a look has to tell.</summary>
    private static async Task<bool> WasRefusedAsync(SyncRun run, WriteAttempt attempt, WriteCall open, CancellationToken ct)
    {
        if (attempt.State != AttemptState.Running)
        {
            return false;
        }

        try
        {
            await SendAsync(run, attempt, open, ct, isAskedAnew: false).ConfigureAwait(false);
            return false;
        }
        catch (MatBizApiException) when (attempt.State == AttemptState.Settled)
        {
            return true;
        }
    }

    /// <summary>The record as the server has it now. Null: the server does not have it, and the cache neither from now on.</summary>
    private static async Task<JsonElement?> ReadAsync(SyncRun run, CacheKind kind, Guid id, long seen, CancellationToken ct)
    {
        try
        {
            return await run.Client.GetAsync(kind.Paths.Record(id), MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
        }
        catch (MatBizApiException exception) when (ApiErrors.IsNotFound(exception))
        {
            run.Remove(kind, id, seen);
            return null;
        }
    }

    /// <summary>
    /// Brings the cache to how the server has the record now, and returns it; null when it is gone. When the server does not say it, the cache stays as it is (also null): the stream will tell.
    /// </summary>
    private static async Task<T?> LookAsync<T>(SyncRun run, CacheKind<T> kind, Guid id, long seen, CancellationToken ct)
        where T : class
    {
        try
        {
            return await ReadAsync(run, kind, id, seen, ct).ConfigureAwait(false) is { } record ? run.Take(kind, id, record) : null;
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            return null;
        }
    }

    private static async Task<T> DoneAsync<T>(SyncRun run, CacheKind<T> kind, Guid id, JsonElement answer, WriteAttempt attempt, CancellationToken ct)
        where T : class
    {
        // the answer to a call that was open may be an old one, and others changed or deleted the record since: the sync is past that and would never correct it
        var isOld = attempt.State != AttemptState.Settled;
        attempt.StartAnew();
        var record = isOld ? await LookAsync(run, kind, id, seen: 0, ct).ConfigureAwait(false) ?? kind.Read(answer.GetRawText()) as T : run.Take(kind, id, answer);
        run.Wake();
        return record ?? throw Unreadable;
    }

    private static BusinessException Unreadable => new(T("Gespeichert, aber diese Version von MatBiz kann die Antwort nicht lesen.", "Saved, but this version of MatBiz can’t read the answer."));

    internal static string ChangedMeanwhile => T("Dieser Datensatz wurde inzwischen geändert.", "This record has been changed meanwhile.");

    private static string SavedAlready => T("Dein erster Versuch ist schon gespeichert.", "Your first try is saved already.");

    private static ConflictException Conflict<T>(SyncRun run, CacheKind<T> kind, Guid id, JsonElement current)
        where T : class =>
        new(ChangedMeanwhile, run.Take(kind, id, current));

    /// <summary>What a no of the server means for the rest of the program, and what the person reads about it.</summary>
    private static async Task<BusinessException> ToldAsync<T>(SyncRun run, CacheKind<T> kind, Guid id, WriteAttempt attempt, Exception exception, CancellationToken ct)
        where T : class
    {
        ct.ThrowIfCancellationRequested();
        Log.Info($"A change of {kind.Type} was not saved: {ApiErrors.Kind(exception)}");
        switch (exception)
        {
            case MatBizApiException { Code: ApiCodes.Conflict, Current: { ValueKind: JsonValueKind.Object } current }:
                return Conflict(run, kind, id, current);
            case MatBizApiException api when ApiErrors.IsNotFound(api):
                await LookAsync(run, kind, id, seen: 0, ct).ConfigureAwait(false); // the record, or only the action
                break;
            default:
                Follow(run, kind.Type, exception);
                break;
        }

        return ApiErrors.ToBusiness(exception, isOpen: attempt.State != AttemptState.Settled);
    }

    /// <summary>What a no of the server means for the rest of the program.</summary>
    internal static void Follow(SyncRun run, string what, Exception exception)
    {
        switch (exception)
        {
            case MatBizApiException { Status: 401 } or MatBizApiException { Code: ApiCodes.Forbidden or ApiCodes.CompanyForbidden or ApiCodes.ModuleOff }:
                run.AskWhoIsSignedIn();
                break;
            case MatBizApiException { Code: ApiCodes.IdempotencyMismatch }:
                ProblemReports.WriteFault($"{what}: the server got the same Idempotency-Key with other words.");
                break;
            case MatBizApiException { Status: 429 }:
                break; // it asked for fewer questions, not for one more
            default:
                run.Wake(); // the server is away: the sync finds out
                break;
        }
    }
}
