using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Lists;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>
/// The documents. The stream of the server names every one of them, whatever its type, as <c>kernel.document</c> with an id and a revision and nothing else. So after the stream the lists of the
/// types this client knows (<see cref="DocumentKinds"/>) are asked for the rows: the newest page of each when a few changed, all pages when many did (the first time, or after a long absence). What
/// no list has is asked for one by one, or it is of a type this client has no page for: that is written down, so nobody asks again.
/// </summary>
internal sealed partial class SyncRun
{
    private const string AnyDocument = "kernel.document";
    private const string Foreign = "-";

    /// <summary>So many documents are asked for one by one; when more are open, the lists are read from the first page to the last.</summary>
    internal const int MostSingles = 20;

    private const int PageSize = 200;
    private const int NewestSize = 50;

    private DateTimeOffset? _listsFailedAt;
    private bool _areFilesOld;

    private enum Outcome
    {
        Here = 0,

        /// <summary>The server does not have it.</summary>
        Missing = 1,

        /// <summary>It said no, or had a fault, with this one question.</summary>
        Refused = 2,

        /// <summary>It is busy or on its way out, or the company was left: the next sync goes on.</summary>
        Later = 3,
    }

    /// <summary>
    /// A document that was deleted is gone from its lists too, whatever its type is. A record the stream should send with one some day is left out: this client reads documents from their lists.
    /// </summary>
    private static List<ChangeEntryDto> WithDocuments(IReadOnlyList<ChangeEntryDto> entries)
    {
        var all = new List<ChangeEntryDto>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Type != AnyDocument || DocumentKinds.All.Count == 0)
            {
                all.Add(entry);
                continue;
            }

            all.Add(entry with { Record = null });
            if (entry.Deleted)
            {
                all.AddRange(DocumentKinds.All.SelectMany(known => new[] { known.Type, known.FullType }.Select(type => entry with { Module = known.Module, Type = type, Record = null })));
            }
        }

        return all;
    }

    private async Task FetchDocumentsAsync(CacheStore store, CancellationToken ct)
    {
        var types = DocumentKinds.All.Where(known => known.IsReadable && Tables.Keys.Any(kind => kind.Type == known.Type)).ToList();
        if (types.Count == 0 || store.Named(AnyDocument) is not { Count: > 0 } named)
        {
            return;
        }

        var open = named.ToDictionary(document => document.Id);
        var known = new List<StoredRecord>();
        foreach (var document in named)
        {
            // what this computer saved itself is here already, and what is no business of this client stays so
            if (document.Note == NoteOf(Foreign) || types.Any(type => RowsOf(type).Find(document.Id) is not null && store.RevisionOf(type.Type, document.Id) >= document.Revision))
            {
                open.Remove(document.Id);
                known.Add(Looked(document, document.Note ?? NoteOf(TypeOf(types, document.Id) ?? Foreign)));
            }
        }

        store.TakeAll(known);
        if (open.Count == 0)
        {
            return;
        }

        var stale = new Dictionary<Guid, DocumentTypeInfo>();
        var hasFailedLately = _listsFailedAt is { } failedAt && (AppClock.UtcNow - failedAt).Duration() < FaultPasses;
        var isEverything = open.Count > MostSingles && !hasFailedLately;
        var isComplete = isEverything;
        if (isEverything || open.Values.Any(document => TypeIn(document.Note) is null))
        {
            foreach (var list in types.GroupBy(type => type.ListPath ?? type.Path))
            {
                var outcome = await ReadListAsync(store, list.Key, types, open, stale, isEverything, ct).ConfigureAwait(false);
                if (outcome == Outcome.Later)
                {
                    return;
                }

                isComplete &= outcome == Outcome.Here;
            }
        }

        if (isEverything)
        {
            _listsFailedAt = isComplete ? null : AppClock.UtcNow;
        }

        if (isComplete && !_isMeWanted) // else the rights are the ones from before
        {
            // every list was read to its end: what is still open is of another type, but for those that were in a list before
            var foreign = open.Values.Where(document => TypeIn(document.Note) is null).ToList();
            store.TakeAll(foreign.Select(document => Looked(document, NoteOf(Foreign))));
            foreign.ForEach(document => open.Remove(document.Id));
        }

        // while the rights are the ones from before, one of an unknown type stays open: it may be of a type the person can only read now
        var singles = open.Values.Where(document => (!_isMeWanted || TypeIn(document.Note) is not null) && !IsGivenUp(new MissingRecord("kernel", AnyDocument, document.Id, document.Revision)));
        foreach (var document in singles.Take(MostSingles).ToList())
        {
            if (await FetchDocumentAsync(store, document, TypeIn(document.Note) is { } type ? [.. types.Where(known => known.Type == type)] : types, ct).ConfigureAwait(false) == Outcome.Later)
            {
                return;
            }
        }

        // the documents somebody opened here, of which the list has a newer state now
        foreach (var (id, type) in stale.Take(MostSingles))
        {
            var (outcome, answer) = await AskOneAsync($"{type.Path}/{id:D}", MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
            if (outcome == Outcome.Later)
            {
                return;
            }

            if (outcome == Outcome.Here && RevisionOf(answer) is { } revision)
            {
                var json = answer.GetRawText();
                Edit(() => store.Take(type.Module, type.FullType, id, revision, json, isOwnChange: false) ? [new CacheEdit(type.FullType, id, json)] : []);
            }
        }
    }

    /// <summary>
    /// The server began anew and does not say what it left out: the documents of a right the person lost, or of a module that is off. Their PDF files and pictures go too, once every document it named
    /// is looked up. Before that nothing may go: until then the rows of the ones that stay are not here either.
    /// </summary>
    private void ForgetOldFiles(CacheStore store, bool isAfterFull)
    {
        _areFilesOld |= isAfterFull;
        if (!_areFilesOld)
        {
            return;
        }

        var types = DocumentKinds.All.Where(type => Tables.Keys.Any(kind => kind.Type == type.Type)).ToList();
        if (store.Named(AnyDocument).Count == 0 || !types.Exists(type => type.IsReadable))
        {
            DocumentFiles.DeleteOthers(store.Files, types.Where(type => type.IsReadable).SelectMany(type => RowsOf(type).All).Select(row => row.Id).ToHashSet());
            _areFilesOld = false;
        }
    }

    /// <summary>Reads a list, or only its newest page. Something that changed the list while it was read makes it read once more: a row between two pages would be missed.</summary>
    private async Task<Outcome> ReadListAsync(CacheStore store, string path, List<DocumentTypeInfo> types, Dictionary<Guid, NamedRecord> open, Dictionary<Guid, DocumentTypeInfo> stale, bool isEverything, CancellationToken ct)
    {
        for (var isAgain = false; ; isAgain = true)
        {
            var seen = new HashSet<Guid>();
            var isSteady = true;
            int? matching = null;
            for (var page = 1; ; page++)
            {
                var (outcome, answer) = await AskOneAsync($"{path}?page={page}&pageSize={(isEverything ? PageSize : NewestSize)}", DocumentJson.Default.PageResultInvoiceListItem, ct).ConfigureAwait(false);
                if (outcome != Outcome.Here || answer?.Items is null)
                {
                    return outcome == Outcome.Here ? Outcome.Refused : outcome;
                }

                TakeRows(store, answer.Items, types, open, stale);
                if (!isEverything)
                {
                    return Outcome.Here;
                }

                seen.UnionWith(answer.Items.Select(row => row.Id));
                isSteady &= matching is null || matching == answer.Matching;
                matching = answer.Matching;
                if (answer.Items.Count == 0 || (long)page * Math.Max(1, answer.PageSize) >= answer.Matching)
                {
                    break;
                }
            }

            if (isSteady && seen.Count == matching)
            {
                return Outcome.Here;
            }

            if (isAgain)
            {
                return Outcome.Refused; // it does not stand still: what is missing comes one by one, or later
            }
        }
    }

    private void TakeRows(CacheStore store, IReadOnlyList<InvoiceListItem> rows, List<DocumentTypeInfo> types, Dictionary<Guid, NamedRecord> open, Dictionary<Guid, DocumentTypeInfo> stale)
    {
        var records = new List<StoredRecord>();
        foreach (var row in rows)
        {
            if (types.Find(known => known.Type == row.TypeId) is not { } type)
            {
                continue;
            }

            if (open.Remove(row.Id, out var document))
            {
                records.Add(Looked(document, NoteOf(type.Type)));
            }
            else if (RowsOf(type).Find(row.Id) is { } here && here == row)
            {
                continue;
            }

            records.Add(new StoredRecord(type.Module, type.Type, row.Id, row.Revision, JsonSerializer.Serialize(row, DocumentJson.Default.InvoiceListItem)));
            if (store.RevisionOf(type.FullType, row.Id) is { } whole && whole < row.Revision)
            {
                stale[row.Id] = type;
            }
        }

        Edit(() => [.. store.TakeAll(records).Where(edit => edit.Type != AnyDocument)]);
    }

    /// <summary>One document whose type may not be known: the first of the types that has it.</summary>
    private async Task<Outcome> FetchDocumentAsync(CacheStore store, NamedRecord document, IReadOnlyList<DocumentTypeInfo> types, CancellationToken ct)
    {
        var isRefused = false;
        foreach (var type in types)
        {
            var (outcome, answer) = await AskOneAsync($"{type.Path}/{document.Id:D}", MatBizJson.Default.JsonElement, ct).ConfigureAwait(false);
            switch (outcome)
            {
                case Outcome.Later:
                    return outcome;
                case Outcome.Refused:
                    isRefused = true;
                    continue;
                case Outcome.Missing:
                    continue;
            }

            var json = answer.GetRawText();
            var kind = Tables.Keys.First(kind => kind.Type == type.FullType);
            if (kind.Read(json) is not { } record)
            {
                isRefused = true;
                continue;
            }

            if (record is not DocumentDto whole)
            {
                TakeOther(store, type, kind, document, record, json);
                return Outcome.Here;
            }

            InvoiceBalanceDto? balance = null;
            if (type.Type == DocumentKinds.Invoice && whole.Phase == Domain.Documents.DocumentPhase.Issued)
            {
                (outcome, balance) = await AskOneAsync($"{type.Path}/{document.Id:D}/balance", DocumentJson.Default.InvoiceBalanceDto, ct).ConfigureAwait(false);
                if (outcome == Outcome.Later)
                {
                    return outcome;
                }
            }

            var row = DocumentService.RowOf(whole, RowsOf(type).Find(document.Id), balance);
            var records = new List<StoredRecord>
            {
                new(type.Module, type.Type, document.Id, whole.Revision, JsonSerializer.Serialize(row, DocumentJson.Default.InvoiceListItem)),
                Looked(document, NoteOf(type.Type)),
            };
            if (store.RevisionOf(type.FullType, document.Id) is not null)
            {
                records.Add(new StoredRecord(type.Module, type.FullType, document.Id, whole.Revision, json));
            }

            Edit(() => [.. store.TakeAll(records).Where(edit => edit.Type != AnyDocument)]);
            return Outcome.Here;
        }

        if (isRefused)
        {
            _givenUp[document.Id] = new GivenUp(document.Revision, AppClock.UtcNow);
            return Outcome.Refused;
        }

        Edit(() =>
        {
            // of a type that was known: it is gone, and the stream has not said so yet
            var gone = types.SelectMany(type => Drop(store, Tables.Keys.First(kind => kind.Type == type.FullType), document.Id, document.Revision)).ToList();
            store.TakeAll([Looked(document, NoteOf(Foreign))]);
            return gone;
        });
        return Outcome.Missing;
    }

    /// <summary>A document whose type has records of its own (<see cref="DocumentTypeInfo.HasPrices"/>); its kind makes the row.</summary>
    private void TakeOther(CacheStore store, DocumentTypeInfo type, CacheKind kind, NamedRecord document, object record, string json)
    {
        var records = new List<StoredRecord> { Looked(document, NoteOf(type.Type)) };
        if (kind.Row!.Of(record, Tables[kind.Row.Kind], document.Id) is { } row)
        {
            records.Add(new StoredRecord(type.Module, type.Type, document.Id, row.Revision, row.Json));
        }

        if (store.RevisionOf(type.FullType, document.Id) is not null)
        {
            records.Add(new StoredRecord(type.Module, type.FullType, document.Id, document.Revision, json));
        }

        Edit(() => [.. store.TakeAll(records).Where(edit => edit.Type != AnyDocument)]);
    }

    private async Task<(Outcome Outcome, T? Value)> AskOneAsync<T>(string path, JsonTypeInfo<T> json, CancellationToken ct)
    {
        try
        {
            var value = await Client.GetAsync(path, json, ct).ConfigureAwait(false);
            return Session.IsCurrent(Client) ? (Outcome.Here, value) : (Outcome.Later, default);
        }
        catch (MatBizApiException exception) when (ApiErrors.IsNotFound(exception))
        {
            return (Outcome.Missing, default);
        }
        catch (MatBizApiException exception) when (exception.Status is 429 or 502 or 503 or 504)
        {
            return (Outcome.Later, default);
        }
        catch (MatBizApiException exception) when (exception.Status != 401)
        {
            Log.Info($"{path.Split('?')[0].Split('/')[0]}: documents could not be fetched: {ApiErrors.Kind(exception)}");
            return (Outcome.Refused, default);
        }
        catch (JsonException)
        {
            Log.Info($"{path.Split('?')[0].Split('/')[0]}: an answer about documents cannot be read");
            return (Outcome.Refused, default);
        }
    }

    private CacheTable<InvoiceListItem> RowsOf(DocumentTypeInfo type) => (CacheTable<InvoiceListItem>)Tables[Tables.Keys.First(kind => kind.Type == type.Type)];

    private string? TypeOf(IEnumerable<DocumentTypeInfo> types, Guid id) => types.FirstOrDefault(type => RowsOf(type).Find(id) is not null)?.Type;

    private static StoredRecord Looked(NamedRecord document, string note) => new("kernel", AnyDocument, document.Id, document.Revision, note);

    /// <summary>What is written down about a document in place of its record: its type.</summary>
    private static string NoteOf(string type) => $$"""{"type":"{{type}}"}""";

    /// <summary>The type written down; null for none, and for one of another client.</summary>
    private static string? TypeIn(string? note) => DocumentKinds.All.FirstOrDefault(known => note == NoteOf(known.Type))?.Type;
}
