using System.Collections.Concurrent;
using MatBiz.Contracts.Documents;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// The drafts that were written without the server and go there later. Only drafts wait here (<see cref="DocumentTypeInfo.AllowsOfflineDraft"/>), never a number, goods or money. An entry belongs to
/// the connection, the company and the account it was made in and goes nowhere else. A key stands for one content: an entry that was sent keeps both until the server said what became of it, one with
/// other words gets another key. So there is one document whatever gets lost on the way, also after a new start of the program. The sync sends the entries, one after the other; nobody else does.
/// </summary>
public static partial class Outbox
{
    /// <summary>The entries whose call is on its way in this moment.</summary>
    private static readonly ConcurrentDictionary<Guid, byte> OnTheWay = new();

    /// <summary>The revision the server gave the documents whose entries arrived since the start: a form that still shows the entry goes on from there.</summary>
    private static readonly ConcurrentDictionary<Guid, long> Arrived = new();

    /// <summary>"Erneut senden" gave these entries another key, and the words are the same: a page that shows the old one shows the new one too.</summary>
    private static readonly ConcurrentDictionary<Guid, Guid> Renewed = new();

    /// <summary>Entries came, changed or went (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>"Entwürfe ohne Netz erlauben".</summary>
    public static bool IsAllowed => SettingsService.Get().AllowOfflineDrafts;

    /// <summary>The entries of the open company, the oldest first; none while no company is open.</summary>
    public static IReadOnlyList<OutboxEntry> Entries(OutboxState? state = null) =>
        Place is { } place && OutboxStore.Read(place).Entries is { Count: > 0 } all ? state is null ? all : [.. all.Where(entry => entry.State == state)] : [];

    /// <summary>What waits of a document; null: nothing.</summary>
    public static OutboxEntry? EntryOf(Guid record) => Entries().FirstOrDefault(entry => entry.RecordId == record);

    public static OutboxEntry? Find(Guid id) => Entries().FirstOrDefault(entry => entry.Id == id);

    /// <summary>How many entries the open company has.</summary>
    public static int Count => Entries().Count;

    /// <summary>How many drafts wait in all companies of a connection. <c>IsUnclear</c>: there is a damaged file or one of a newer version, with drafts nobody can count here.</summary>
    public static (int Count, bool IsUnclear) CountOf(Guid connection) => OutboxStore.CountOf(connection);

    /// <summary>How many drafts wait on this computer, whatever connection and company they are for. Those nobody can send any more (<see cref="CountLeft"/>) do not wait.</summary>
    public static int CountAll() => ConnectionService.List().Sum(connection => OutboxStore.CountOf(connection.Id).Count - CountLeft(connection.Id));

    /// <summary>
    /// How many drafts are for companies of the connection the person does not work in any more, as the server said since the start; 0 when it said nothing. No page shows them, for the company cannot
    /// be opened. Nobody deletes them unasked: the person may come back to it.
    /// </summary>
    public static int CountLeft(Guid connection) => IsLeft(connection) is { } isLeft ? OutboxStore.CountOf(connection, isLeft).Count : 0;

    /// <summary>"Verwerfen" for those of <see cref="CountLeft"/>.</summary>
    /// <exception cref="BusinessException">A file is held by something else.</exception>
    public static Task DiscardLeftAsync(Guid connection) => Task.Run(() =>
    {
        if (IsLeft(connection) is not { } isLeft)
        {
            return;
        }

        var isDone = OutboxStore.Delete(connection, isLeft);
        TellAll();
        if (!isDone)
        {
            throw new BusinessException(T("Die Entwürfe ließen sich gerade nicht löschen, versuch es noch einmal.", "The drafts could not be deleted right now, try again."));
        }
    });

    /// <summary>What is wrong with the files of the open connection, in a sentence; null: nothing.</summary>
    public static string? Trouble => Place is not { } place ? null : OutboxStore.Read(place).Trouble switch
    {
        OutboxTrouble.Newer => T("Hier warten Entwürfe einer neueren MatBiz-Version, aktualisiere MatBiz.", "Drafts of a newer MatBiz version are waiting here, update MatBiz."),
        OutboxTrouble.Unreadable => T("Die wartenden Entwürfe lassen sich gerade nicht lesen.", "The waiting drafts can’t be read right now."),
        _ when OutboxStore.SetAside(place.ConnectionId).Count > 0 => T("Eine beschädigte Datei mit wartenden Entwürfen liegt jetzt beiseite.", "A damaged file with waiting drafts was set aside."),
        _ => null,
    };

    /// <summary>The folder with the files of the open connection.</summary>
    public static string? Folder => Place is { } place ? OutboxStore.FolderOf(place.ConnectionId) : null;

    /// <summary>The call of an entry is on its way in this moment: nothing can be done with it until it comes back.</summary>
    public static bool IsOnTheWay(OutboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return OnTheWay.ContainsKey(entry.Id);
    }

    /// <summary>The words of an entry as a document; null: they cannot be read.</summary>
    public static DocumentDto? DocumentOf(OutboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return OfflineDrafts.DocumentOf(entry, BeforeOf(SyncService.Open, entry));
    }

    /// <summary>The open company is this one, and its entries are known.</summary>
    internal static bool IsOf(Guid? connection, Guid? company) => Place is { } place && place.ConnectionId == connection && place.CompanyId == company;

    /// <summary>The words of the entry are those of a document of the server, but for what they leave to it.</summary>
    internal static bool SaysTheSame(OutboxEntry entry, DocumentDto there) => OfflineDrafts.SaysTheSame(entry, there);

    /// <summary>The document the server has at a conflict; null: it has none.</summary>
    public static DocumentDto? ServerDocumentOf(OutboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return OfflineDrafts.ServerOf(entry);
    }

    // ---------------------------------------------------------------------------------------------------------------- saving

    /// <summary>
    /// Saves a draft as a whole: at the server, as every record, while it is there; else here, where it waits. A draft that waits already is replaced, so several edits are one entry.
    /// </summary>
    /// <param name="type">Its type.</param>
    /// <param name="id">The document; null: a new one.</param>
    /// <param name="input">Everything of it (<see cref="DocumentService.InputOf"/>).</param>
    /// <param name="revision">The state the form was filled with; of no meaning for a new one.</param>
    /// <param name="attempt">The form's.</param>
    /// <param name="shown">The document the form shows: when the draft that waits is another one by now, it is a conflict as with the server. Null: whatever waits is replaced.</param>
    /// <param name="ct">Ends the waiting.</param>
    public static Task<DocumentDto> SaveDraftAsync(string type, Guid? id, DocumentInput input, long revision, WriteAttempt attempt, DocumentDto? shown = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(attempt);
        return Task.Run(() => SaveAsync(type, id, input, revision, attempt, shown, ct), CancellationToken.None);
    }

    private static async Task<DocumentDto> SaveAsync(string type, Guid? id, DocumentInput input, long revision, WriteAttempt attempt, DocumentDto? shown, CancellationToken ct)
    {
        var known = DocumentKinds.Of(type);
        if (!known.AllowsOfflineDraft || SyncService.Open is not { } run)
        {
            WriteAccess.Demand(known.WriteRight, attempt);
            return await SendAsync(known, id, input, revision, attempt, ct).ConfigureAwait(false);
        }

        if (!attempt.BelongsTo(run))
        {
            throw Records.OfAnotherCompany;
        }

        if (!Session.Can(known.WriteRight))
        {
            throw new BusinessException(WriteAccess.NoRight);
        }

        var place = run.Owner;
        var origin = shown is null ? null : OriginOf(shown);
        if (id is { } record && Replace(place, run, record, input, shown is not null, origin) is { } waiting)
        {
            Tell(place, known.Type);
            if (SyncService.CanWrite)
            {
                await SyncService.SyncNowAsync(ct).ConfigureAwait(false);
                if (Place == place && Find(waiting.Id) is { State: OutboxState.Conflict } conflict)
                {
                    // nothing was saved: the form keeps the revision it was filled with, so the next try cannot go over what somebody else wrote
                    throw conflict.IsGone ? new BusinessException(DecideFirst) : new ConflictException(Records.ChangedMeanwhile, OfflineDrafts.ServerOf(conflict));
                }
            }

            return (Place == place ? DocumentService.Find(record, type) : null) ?? OfflineDrafts.DocumentOf(waiting, BeforeOf(run, waiting)) ?? throw Unreadable;
        }

        // the draft the form shows arrived meanwhile: what the person typed goes onto it
        revision = origin is { } entry && Arrived.TryGetValue(entry, out var now) ? now : revision;
        var isLocked = id is { } there && OutboxStore.Read(place).Entries.Any(other => other.RecordId == there); // in conflict: Replace took it otherwise
        if (SyncService.CanWrite)
        {
            try
            {
                return await SendAsync(known, id, input, revision, attempt, ct).ConfigureAwait(false);
            }
            catch (BusinessException exception) when (!isLocked && exception is not ConflictException && (attempt.Open is not null || exception.IsNotReached) && CanKeep(known, run))
            {
                if (Keep(place, run, known, id, input, revision, attempt) is { } kept)
                {
                    return kept;
                }

                throw;
            }
        }

        if (isLocked)
        {
            throw new BusinessException(DecideFirst);
        }

        if (!CanKeep(known, run))
        {
            WriteAccess.Demand(known.WriteRight, attempt); // says why
        }

        return Keep(place, run, known, id, input, revision, attempt) ?? throw new BusinessException(ApiErrors.MaybeSaved);
    }

    /// <summary>A draft of this type can wait here: the switch is on, a company is open and its file can be written.</summary>
    internal static bool CanKeep(DocumentTypeInfo type) => SyncService.Open is { } run && CanKeep(type, run);

    private static bool CanKeep(DocumentTypeInfo type, SyncRun run) => type.AllowsOfflineDraft && IsAllowed && Session.HasModule(type.Module)
        && SyncService.Status.State is not (SyncState.None or SyncState.Lost) && OutboxStore.Read(run.Owner).Trouble == OutboxTrouble.None;

    private static Task<DocumentDto> SendAsync(DocumentTypeInfo type, Guid? id, DocumentInput input, long revision, WriteAttempt attempt, CancellationToken ct)
    {
        Demand(type, id, input);
        var words = RecordInput.Of(input, DocumentJson.Default.DocumentInput);
        return id is { } record ? Records.SaveAsync<DocumentDto>(record, words, revision, attempt, type.FullType, ct) : Records.CreateAsync<DocumentDto>(words, attempt, type.FullType, ct);
    }

    private static void Demand(DocumentTypeInfo type, Guid? id, DocumentInput input)
    {
        if (id is { } there)
        {
            DocumentService.DemandDraft(there, type.Type);
        }

        FieldProblem.Demand(DocumentService.ProblemsOf(input));
    }

    /// <summary>Gives the draft that waits other words and another key. Null: none waits, or it is in conflict and the person decides first.</summary>
    private static OutboxEntry? Replace(CacheOwner place, SyncRun run, Guid record, DocumentInput input, bool isShown, Guid? origin)
    {
        if (OutboxStore.Read(place).Entries.All(entry => entry.RecordId != record || entry.State == OutboxState.Conflict))
        {
            return null;
        }

        FieldProblem.Demand(DocumentService.ProblemsOf(input));
        return Change<OutboxEntry?>(place, entries =>
        {
            if (entries.FirstOrDefault(entry => entry.RecordId == record) is not { State: not OutboxState.Conflict } before)
            {
                return (entries, null); // it arrived in this moment
            }

            if (before.State == OutboxState.Sent)
            {
                throw new BusinessException(IsSent);
            }

            if (isShown && origin != before.Id)
            {
                throw new ConflictException(Records.ChangedMeanwhile, OfflineDrafts.DocumentOf(before, BeforeOf(run, before)));
            }

            var json = BodyOf(WithLineIds(input), record, before.Operation == OutboxOperation.Update ? before.BaseRevision : null);
            if (json == before.Json && before.State == OutboxState.Pending)
            {
                return (entries, before); // nothing is different, so it stays the same entry
            }

            var now = Anew(before) with { Json = json, ChangedAt = AppClock.UtcNow };
            return (Swap(entries, before, now), now);
        });
    }

    /// <summary>
    /// Makes an entry of a draft that did not reach the server. When it was sent and only the answer is missing, the entry has the key and the words of that call, and waits for its end. Null: an
    /// earlier call with other words is open, so nobody can tell what these would do.
    /// </summary>
    private static DocumentDto? Keep(CacheOwner place, SyncRun run, DocumentTypeInfo type, Guid? id, DocumentInput input, long revision, WriteAttempt attempt)
    {
        Demand(type, id, input);
        var record = id ?? attempt.NewId;
        var open = attempt.Open;
        var json = BodyOf(open is null ? WithLineIds(input) : input, record, id is null ? null : revision);
        if (open is not null && open.Body != json)
        {
            return null;
        }

        var entry = Change<OutboxEntry>(place, entries =>
        {
            if (entries.Any(other => other.RecordId == record))
            {
                throw new BusinessException(IsSent);
            }

            var now = AppClock.UtcNow;
            var made = new OutboxEntry
            {
                Id = open is null ? Guid.NewGuid() : Guid.Parse(open.Key), Module = type.Module, Kind = type.Type, RecordId = record, Operation = id is null ? OutboxOperation.Create : OutboxOperation.Update,
                BaseRevision = id is null ? 0 : revision, Json = json, State = open is null ? OutboxState.Pending : OutboxState.Sent, Attempts = attempt.WasSent ? 1 : 0, ChangedAt = now,
                CreatedAt = entries is [.., var last] && last.CreatedAt >= now ? last.CreatedAt.AddTicks(1) : now, // the order in which they go
            };
            return ([.. entries, made], made);
        });
        attempt.StartAnew(); // from here on the entry is what is open
        Tell(place, type.Type);
        return OfflineDrafts.DocumentOf(entry, BeforeOf(run, entry)) ?? throw Unreadable;
    }

    /// <summary>The pages tell the lines apart by their ids, and the server keeps them.</summary>
    private static DocumentInput WithLineIds(DocumentInput input) =>
        input.Lines?.Any(line => line.Id is null) == true ? input with { Lines = [.. input.Lines.Select(line => line.Id is null ? line with { Id = Guid.CreateVersion7() } : line)] } : input;

    private static string BodyOf(DocumentInput input, Guid record, long? revision) => RecordInput.Body(RecordInput.Of(input, DocumentJson.Default.DocumentInput), record, revision);

    // ---------------------------------------------------------------------------------------------------------------- what the person does with an entry

    /// <summary>
    /// "Erneut senden": the server is asked at once. A draft it refused goes with another key, for under the old one the server would only say its no again; one whose end nobody knows keeps its key.
    /// </summary>
    /// <exception cref="BusinessException">The server is not there, or the entry is in conflict.</exception>
    public static Task RetryAsync(Guid id, CancellationToken ct = default) => Task.Run(() => SendAgainAsync(id, ct), CancellationToken.None);

    private static async Task SendAgainAsync(Guid id, CancellationToken ct)
    {
        var place = Place ?? throw ApiErrors.NotReached();
        var again = Change<OutboxEntry?>(place, entries =>
        {
            switch (entries.FirstOrDefault(entry => entry.Id == id))
            {
                case { State: OutboxState.Conflict }:
                    throw new BusinessException(DecideFirst);
                case { State: OutboxState.Refused } before:
                    var now = Anew(before);
                    return (Swap(entries, before, now), now);
                default:
                    return (entries, null);
            }
        });
        if (again is not null)
        {
            Renewed[id] = again.Id;
            Tell(place, again.Kind);
        }

        if (!await SyncService.SyncNowAsync(ct).ConfigureAwait(false) && SyncService.Status.State == SyncState.Offline)
        {
            throw new BusinessException(T("Der Server ist nicht erreichbar, MatBiz versucht es von selbst weiter.", "The server can’t be reached, MatBiz keeps trying by itself."));
        }
    }

    /// <summary>
    /// "Als neuen Entwurf anlegen": the words of an entry the server did not take become a draft of their own, beside the one the server has. Returns its id; null: it was done already, there is no
    /// second one.
    /// </summary>
    public static Task<Guid?> CreateAsNewAsync(Guid id, CancellationToken ct = default) => Task.Run(() => MakeNewAsync(id, ct), CancellationToken.None);

    private static async Task<Guid?> MakeNewAsync(Guid id, CancellationToken ct)
    {
        var place = Place ?? throw ApiErrors.NotReached();
        var made = Change<OutboxEntry?>(place, entries =>
        {
            if (entries.FirstOrDefault(entry => entry.Id == id) is not { State: OutboxState.Conflict or OutboxState.Refused } before)
            {
                return (entries, null);
            }

            // the server knows the old ids: the one of the document, and those of its lines
            var input = OfflineDrafts.InputOf(before) ?? throw Unreadable;
            input = input with { Lines = [.. (input.Lines ?? []).Select(line => line with { Id = Guid.CreateVersion7(), SourceLineId = null })], Revision = null };
            var record = Guid.CreateVersion7();
            var now = Anew(before) with { RecordId = record, Operation = OutboxOperation.Create, BaseRevision = 0, Json = BodyOf(input, record, null), Attempts = 0, ChangedAt = AppClock.UtcNow };
            return (Swap(entries, before, now), now);
        });
        if (made is null)
        {
            return null;
        }

        Tell(place, made.Kind);
        if (SyncService.CanWrite)
        {
            await SyncService.SyncNowAsync(ct).ConfigureAwait(false);
        }

        return made.RecordId;
    }

    /// <summary>
    /// "Verwerfen": the words are gone. <paramref name="asked"/> is the entry as the person saw it in the question: when something else is true of it by now, they read that and nothing is deleted. One
    /// whose call is on its way stays, for it may just arrive.
    /// </summary>
    /// <exception cref="BusinessException">Its call is on its way, or it is not the one of the question any more.</exception>
    public static Task DiscardAsync(OutboxEntry asked)
    {
        ArgumentNullException.ThrowIfNull(asked);
        return Task.Run(() =>
        {
            var place = Place ?? throw new BusinessException(WaitsNoMore);
            Change<bool>(place, entries =>
            {
                if (OnTheWay.ContainsKey(asked.Id))
                {
                    throw new BusinessException(IsUnderway);
                }

                return entries.FirstOrDefault(entry => entry.RecordId == asked.RecordId) is not { } now ? throw new BusinessException(Arrived.ContainsKey(asked.Id) ? HasArrived : WaitsNoMore)
                    : now.Id != asked.Id || now.State != asked.State ? throw new BusinessException(IsAnother)
                    : ([.. entries.Where(entry => entry != now)], true);
            });
            Tell(place, asked.Kind);
        });
    }

    // ---------------------------------------------------------------------------------------------------------------- for the business layer

    /// <summary>
    /// The entries that are laid over the records of the cache: those that wait and those the server refused. At a conflict the lists show what the server has, and the page of the entries shows both.
    /// </summary>
    internal static IReadOnlyList<OutboxEntry> Shown(string type) => Entries() is { Count: > 0 } all ? [.. all.Where(entry => entry.Kind == type && entry.State != OutboxState.Conflict)] : [];

    internal static OutboxEntry? ShownOf(Guid record) => EntryOf(record) is { State: not OutboxState.Conflict } entry ? entry : null;

    /// <summary>A form shows the entry, and <paramref name="now"/> is that very draft at the server: what is typed goes onto it. False also when somebody changed it there since.</summary>
    internal static bool HasBecome(DocumentDto shown, DocumentDto now) => OriginOf(shown) is { } entry && Arrived.TryGetValue(entry, out var revision) && now.Revision == revision && now.Id == shown.Id;

    /// <summary>The entry the document on a page stands for, with the key it has now; null: it is one of the server.</summary>
    private static Guid? OriginOf(DocumentDto shown)
    {
        var entry = OfflineDrafts.EntryOf(shown);
        while (entry is { } old && Renewed.TryGetValue(old, out var now))
        {
            entry = now;
        }

        return entry;
    }

    /// <summary>The companies of the open connection the person is not in any more; null: the server did not say which there are.</summary>
    private static Func<Guid, bool>? IsLeft(Guid connection) =>
        Session.Answer is { } answer && answer.Connection == connection ? company => answer.Me.Companies.All(known => known.Id != company) : null;

    /// <summary>What happens at the server alone needs the draft to be there.</summary>
    internal static void DemandArrived(Guid record)
    {
        if (ShownOf(record) is not null)
        {
            throw new BusinessException(NotThereYet);
        }
    }

    /// <summary>Deletes what waits in a connection that is disconnected or belongs to another account now: the person said yes to it.</summary>
    internal static async Task ForgetAsync(Guid connection)
    {
        await Task.Run(() => OutboxStore.DeleteAll(connection)).ConfigureAwait(false);
        TellAll();
    }

    /// <summary>The same account goes on in another connection.</summary>
    internal static async Task MoveAsync(Guid from, Guid to)
    {
        await Task.Run(() => OutboxStore.Move(from, to)).ConfigureAwait(false);
        TellAll();
    }

    /// <summary>The pictures: these entries wait in the sample company.</summary>
    internal static void ShowSample(IReadOnlyList<OutboxEntry> entries)
    {
        if (Place is { Server.Length: 0 } place)
        {
            OutboxStore.Change(place, _ => (entries, true));
            Cache.Raise(new HashSet<string>(), isEverything: true);
            TellAll();
        }
    }

    /// <summary>The program starts anew (tests): only what is on the disk is known.</summary>
    internal static void Reset()
    {
        OnTheWay.Clear();
        Arrived.Clear();
        Renewed.Clear();
        OutboxStore.Reset();
    }

    private static CacheOwner? Place => SyncService.Open?.Owner;

    /// <summary>The document the server had when the person changed it, as the cache has it now.</summary>
    private static DocumentDto? BeforeOf(SyncRun? run, OutboxEntry entry) => entry.Operation == OutboxOperation.Update && DocumentKinds.Find(entry.Kind) is { } type
        && run?.Tables.GetValueOrDefault(CacheKinds.One<DocumentDto>(type.FullType)) is CacheTable<DocumentDto> table ? table.Find(entry.RecordId) : null;

    /// <summary>The same words as another call: the server has never seen its key.</summary>
    private static OutboxEntry Anew(OutboxEntry before) => before with { Id = Guid.NewGuid(), State = OutboxState.Pending, Error = null, Field = null, ServerJson = null };

    private static List<OutboxEntry> Swap(IReadOnlyList<OutboxEntry> entries, OutboxEntry before, OutboxEntry now) => [.. entries.Select(entry => entry.Id == before.Id ? now : entry)];

    /// <summary>A change a person makes: when the file does not take it, they read it.</summary>
    private static TResult Change<TResult>(CacheOwner place, Func<IReadOnlyList<OutboxEntry>, (IReadOnlyList<OutboxEntry> Now, TResult Result)> change)
    {
        try
        {
            return OutboxStore.Change(place, change);
        }
        catch (OutboxStoreException)
        {
            throw new BusinessException(T("Der Entwurf ließ sich auf diesem Computer nicht speichern, prüf den freien Speicher.", "The draft could not be saved on this computer, check the free space."));
        }
    }

    /// <summary>The lists draw the document anew, and so does whoever looks at the entries.</summary>
    private static void Tell(CacheOwner place, string type)
    {
        if (Place == place)
        {
            Cache.Raise(new HashSet<string> { type, type + DocumentKinds.Full }, isEverything: false);
        }

        TellAll();
    }

    /// <summary>Tells the pages. One that fails does not end the sync.</summary>
    private static void TellAll()
    {
        foreach (var page in Changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((EventHandler)page)(null, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                Log.Error("A page did not take a change of the waiting drafts", exception);
            }
        }
    }

    internal static string IsSent => T("Dieser Entwurf ist schon gesendet. Ändern geht wieder, sobald der Server geantwortet hat.", "This draft was sent already. It can be changed again once the server has answered.");

    private static string IsUnderway => T("Dieser Entwurf ist gerade unterwegs, versuch es gleich noch einmal.", "This draft is on its way right now, try again in a moment.");

    private static string HasArrived => T("Der Entwurf ist inzwischen am Server.", "The draft is at the server by now.");

    private static string WaitsNoMore => T("Dieser Entwurf wartet hier nicht mehr.", "This draft is not waiting here any more.");

    private static string IsAnother => T("Der Entwurf hat sich inzwischen geändert, versuch es noch einmal.", "The draft has changed meanwhile, try again.");

    internal static string DecideFirst => T("Entscheide zuerst unter „Nicht übertragen“, was mit deiner Änderung geschieht.", "First decide under “Not transferred” what happens to your change.");

    internal static string NotThereYet => T("Dieser Entwurf ist noch nicht am Server.", "This draft is not at the server yet.");

    private static BusinessException Unreadable => new(T("Diese Version von MatBiz kann den Entwurf nicht lesen.", "This version of MatBiz can’t read the draft."));
}
