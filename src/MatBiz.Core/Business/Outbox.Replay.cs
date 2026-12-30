using System.Text.Json;
using System.Text.RegularExpressions;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Documents;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// The way of the waiting drafts to the server. It is part of the sync (<see cref="SyncRun"/>): there is one for a company at a time, with the client of that company, so no entry is ever on its way
/// twice and none goes into another company, whatever is opened meanwhile.
/// </summary>
public static partial class Outbox
{
    /// <summary>
    /// Sends what waits, in the order it was made; the sync calls it once the server answered. A draft the server does not take holds up no other one. Without a way to the server the error comes
    /// out, as with every question of the sync, and the rest waits for the next one.
    /// </summary>
    internal static async Task ReplayAsync(SyncRun run, CancellationToken ct)
    {
        foreach (var id in OutboxStore.Read(run.Owner).Entries.Where(entry => entry.IsWaiting).Select(entry => entry.Id).ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (!Session.IsCurrent(run.Client) || !await SendAsync(run, id, ct).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    /// <summary>One entry. False: the others wait too.</summary>
    private static async Task<bool> SendAsync(SyncRun run, Guid id, CancellationToken ct)
    {
        if (await LookAsync(run, id, ct).ConfigureAwait(false) is { } goesOn)
        {
            return goesOn;
        }

        var (entry, wasOpen) = Begin(run.Owner, id);
        if (entry is null)
        {
            return true; // changed, or gone meanwhile
        }

        try
        {
            if (DocumentKinds.Find(entry.Kind) is not { } type || OfflineDrafts.InputOf(entry) is null)
            {
                End(run, entry, before => before with { State = OutboxState.Refused, Error = Unreadable.Message });
                return true;
            }

            Tell(run.Owner, entry.Kind); // the form of it must not be saved now
            var isNew = entry.Operation == OutboxOperation.Create;
            var call = new WriteCall(isNew ? HttpMethod.Post : HttpMethod.Put, isNew ? type.Path : $"{type.Path}/{entry.RecordId:D}", entry.Json) { Key = entry.Id.ToString("D"), DeviceKeyId = run.DeviceKeyId };
            try
            {
                var answer = await Records.SendOnceAsync(run.Client, call, ct).ConfigureAwait(false);
                if (SyncRun.IdOf(answer) != entry.RecordId || SyncRun.RevisionOf(answer) is null)
                {
                    throw new JsonException("The answer is not the document."); // something between here and the server said it: nobody knows
                }

                await FinishAsync(run, type, entry, answer, isOld: wasOpen, ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception exception) when (ApiErrors.IsServerFault(exception) && !ct.IsCancellationRequested)
            {
                return await FailAsync(run, type, entry, wasOpen, exception, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            OnTheWay.TryRemove(entry.Id, out _);
            Tell(run.Owner, entry.Kind);
        }
    }

    /// <summary>
    /// A new draft that was tried before goes with other words or another key now. The server may have stored the first words all the same (it failed after that), and it answers a second create with
    /// what it has, whatever the words: they would look saved and be lost. So somebody looks first. Null: nothing is there, the entry goes; else whether the others go on.
    /// </summary>
    private static async Task<bool?> LookAsync(SyncRun run, Guid id, CancellationToken ct)
    {
        if (OutboxStore.Read(run.Owner).Entries.FirstOrDefault(entry => entry.Id == id) is not { Operation: OutboxOperation.Create, State: OutboxState.Pending, Attempts: > 0 } entry
            || DocumentKinds.Find(entry.Kind) is not { } type)
        {
            return null;
        }

        JsonElement there;
        try
        {
            there = await run.Client.GetAsync($"{type.Path}/{entry.RecordId:D}", MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
            if (SyncRun.IdOf(there) != entry.RecordId || SyncRun.RevisionOf(there) is null)
            {
                throw new JsonException("The answer is not the document.");
            }
        }
        catch (MatBizApiException exception) when (ApiErrors.IsNotFound(exception))
        {
            return null;
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception) && !ct.IsCancellationRequested)
        {
            try
            {
                return await FailAsync(run, type, entry, wasOpen: false, exception, ct).ConfigureAwait(false); // it was not sent, so it stays as it is and can be changed
            }
            finally
            {
                Tell(run.Owner, entry.Kind);
            }
        }

        if (OfflineDrafts.SaysTheSame(entry, there))
        {
            await FinishAsync(run, type, entry, there, isOld: false, ct).ConfigureAwait(false);
        }
        else
        {
            Clash(run, type, entry, there);
        }

        Tell(run.Owner, entry.Kind);
        return true;
    }

    /// <summary>The server has other words: both stay, and the person decides.</summary>
    private static void Clash(SyncRun run, DocumentTypeInfo type, OutboxEntry entry, JsonElement there)
    {
        run.Take(CacheKinds.One<DocumentDto>(type.FullType), entry.RecordId, there);
        End(run, entry, before => before with { State = OutboxState.Conflict, Error = null, Field = null, ServerJson = there.GetRawText() });
    }

    /// <summary>From here on the entry counts as sent, on the disk too: when the program ends in the next moment, the next start sends the same words with the same key.</summary>
    private static (OutboxEntry? Entry, bool WasOpen) Begin(CacheOwner place, Guid id)
    {
        try
        {
            return OutboxStore.Change<(OutboxEntry?, bool)>(place, entries =>
            {
                if (entries.FirstOrDefault(entry => entry.Id == id) is not { IsWaiting: true } before)
                {
                    return (entries, (null, false));
                }

                var sent = before with { State = OutboxState.Sent, Attempts = before.Attempts + 1 };
                OnTheWay[id] = 0;
                return (Swap(entries, before, sent), (sent, before.State == OutboxState.Sent));
            });
        }
        catch (OutboxStoreException)
        {
            OnTheWay.TryRemove(id, out _);
            return default; // it could not be written down, so it is not sent either
        }
    }

    /// <summary>
    /// The server has the draft: it goes into the cache first, so the lists never miss it, and then the entry goes. <paramref name="isOld"/>: the answer may be the one of a first try that got lost,
    /// and others changed or deleted the document since; the sync is past that and would never correct it.
    /// </summary>
    private static async Task FinishAsync(SyncRun run, DocumentTypeInfo type, OutboxEntry entry, JsonElement answer, bool isOld, CancellationToken ct)
    {
        Arrived[entry.Id] = SyncRun.RevisionOf(answer)!.Value; // what the person goes on typing belongs onto their own words, not onto those of somebody else
        var kind = CacheKinds.One<DocumentDto>(type.FullType);
        try
        {
            run.Take(kind, entry.RecordId, isOld ? await run.Client.GetAsync($"{type.Path}/{entry.RecordId:D}", MatBizJson.Default.JsonElement, ct).ConfigureAwait(false) : answer);
        }
        catch (MatBizApiException exception) when (ApiErrors.IsNotFound(exception))
        {
            run.Remove(kind, entry.RecordId, Arrived[entry.Id]);
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception) && !ct.IsCancellationRequested)
        {
            run.Take(kind, entry.RecordId, answer);
        }

        End(run, entry, _ => null);
    }

    private static async Task<bool> FailAsync(SyncRun run, DocumentTypeInfo type, OutboxEntry entry, bool wasOpen, Exception exception, CancellationToken ct)
    {
        Log.Info($"A waiting draft did not arrive: {ApiErrors.Kind(exception)}");

        // what says nothing about an earlier try leaves that one open
        OutboxEntry NotDone(OutboxEntry before) => before with { State = wasOpen ? OutboxState.Sent : OutboxState.Pending };
        switch (exception)
        {
            case MatBizApiException { Code: ApiCodes.Conflict, Current: { ValueKind: JsonValueKind.Object } current }:
                if (SyncRun.RevisionOf(current) is not null && OfflineDrafts.SaysTheSame(entry, current))
                {
                    await FinishAsync(run, type, entry, current, isOld: false, ct).ConfigureAwait(false); // an earlier try arrived, and the server forgot its key since
                    return true;
                }

                Clash(run, type, entry, current);
                return true;
            case MatBizApiException api when IsGone(api, entry):
                End(run, entry, before => before with { State = OutboxState.Conflict, Error = null, Field = null, ServerJson = null });
                return true;
            case MatBizApiException { Status: 429 }:
                End(run, entry, NotDone);
                return false;
            case MatBizApiException { Status: 401 } or MatBizApiException { Code: ApiCodes.CompanyForbidden }:
                End(run, entry, NotDone);
                throw exception; // the sync asks who is signed in
        }

        var isNo = exception is MatBizApiException { Status: < 500 };
        switch (ApiErrors.OutcomeOf(exception))
        {
            case ChangeOutcome.Refused:
            case ChangeOutcome.NotDone when isNo && !wasOpen:
                var told = ApiErrors.ToBusiness(exception, isOpen: false);
                Records.Follow(run, entry.Kind, exception);
                End(run, entry, before => before with { State = OutboxState.Refused, Error = WithoutKey(told.Message), Field = told.Field });
                return true;
            case ChangeOutcome.NotDone when exception is MatBizApiException:
                if (isNo)
                {
                    Records.Follow(run, entry.Kind, exception); // the right or the module is gone; the first try may have arrived all the same, so its end stays open
                }

                End(run, entry, before => NotDone(before) with { Error = ApiErrors.ToBusiness(exception, isOpen: false).Message });
                return true;
            case ChangeOutcome.Running:
                return true; // the next sync asks again
            case ChangeOutcome.NotDone:
                End(run, entry, NotDone);
                throw exception;
            case ChangeOutcome.Unknown when exception is MatBizApiException: // something in front of the server answered (too large, restarting): it is about this call and says nothing about the others
                End(run, entry, before => before with { Error = ApiErrors.ToBusiness(exception, isOpen: false).Message });
                return true;
            default:
                throw exception; // sent, and no word of what became of it
        }
    }

    /// <summary>The sentence is the server's, and the file never holds a key, whatever a server says.</summary>
    private static string WithoutKey(string sentence) => DeviceKey().Replace(sentence, "…");

    [GeneratedRegex(@"\bmbz_\w+")]
    private static partial Regex DeviceKey();

    /// <summary>The server does not have the document any more: a change finds none, and the id of a new one was used by one that was deleted.</summary>
    private static bool IsGone(MatBizApiException exception, OutboxEntry entry) => entry.Operation == OutboxOperation.Update ? ApiErrors.IsNotFound(exception)
        : exception.Code == "id_taken" || (exception.Code == "invalid" && string.Equals(exception.Field, "id", StringComparison.OrdinalIgnoreCase));

    /// <summary>What became of an entry; null: it is done and goes.</summary>
    private static void End(SyncRun run, OutboxEntry entry, Func<OutboxEntry, OutboxEntry?> change)
    {
        try
        {
            OutboxStore.Change(run.Owner, entries =>
            {
                if (entries.FirstOrDefault(known => known.Id == entry.Id) is not { } before)
                {
                    return (entries, false);
                }

                return (change(before) is { } now ? Swap(entries, before, now) : [.. entries.Where(known => known != before)], true);
            });
        }
        catch (OutboxStoreException)
        {
            // it stays as sent, and the server gives the same answer to the same key
        }
    }
}
