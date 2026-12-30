using MatBiz.Contracts.Client;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Fields;
using MatBiz.Contracts.Items;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// What the forms of the open company offer beside its records: the value lists (units, groups, salutations), the categories of the items, the fields the company made itself and what a new record
/// starts with. The stream of the changes does not have them: they are asked for when a company opens and with every new answer about who is signed in, and the cache keeps them, so a form can be read without the server.
/// Reading never waits.
/// </summary>
public static class Lookups
{
    /// <summary>The list of the units.</summary>
    public const string UnitList = "items.unit";

    private static readonly Lock Gate = new();
    private static readonly Dictionary<(Guid Key, Guid Company), LookupData> Known = [];
    private static object? _asked; // the answer about who is signed in that was followed last
    private static bool _isStarted;

    /// <summary>Other lists are here (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>From now on the lists follow the open company.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_isStarted)
            {
                return;
            }

            _isStarted = true;
        }

        Session.Changed += OnSessionChanged;
        OnSessionChanged(null, EventArgs.Empty);
    }

    /// <summary>The program ends.</summary>
    public static void Stop()
    {
        Session.Changed -= OnSessionChanged;
        lock (Gate)
        {
            _isStarted = false;
        }
    }

    /// <summary>The units a person can choose.</summary>
    public static IReadOnlyList<LookupValueDto> Units() => List(UnitList);

    /// <summary>The categories of the items, each one below its parent.</summary>
    public static IReadOnlyList<CategoryDto> Categories() => Now.Categories;

    /// <summary>The values of a list a person can choose; none for a list the server does not have.</summary>
    public static IReadOnlyList<LookupValueDto> List(string name) => [.. All(name).Where(value => value.Active)];

    /// <summary>The word for a value, also of one nobody can choose any more; the key itself when nobody knows it.</summary>
    public static string? LabelOf(string name, string? key) => string.IsNullOrEmpty(key) ? null : All(name).FirstOrDefault(value => value.Key == key)?.Label ?? key;

    /// <summary>The fields the company made for a kind of record (<c>contacts.contact</c>), in their order; those switched off are not among them.</summary>
    public static IReadOnlyList<CustomFieldDto> FieldsOf(string recordType) =>
        [.. (Now.Fields.GetValueOrDefault(recordType) ?? []).Where(field => field.Active).OrderBy(field => field.SortOrder).ThenBy(field => field.Label, StringComparer.CurrentCulture)];

    /// <summary>What a new item of the company starts with, and whether it keeps purchase prices; null: the server does not say.</summary>
    public static ItemDefaultsDto? NewItem => Now.NewItem;

    /// <summary>What a new contact of the company starts with; null: the server does not say.</summary>
    public static ContactDefaultsDto? NewContact => Now.NewContact;

    /// <summary>What a new document of this type started with when the server was asked last, for a draft that begins without it (<see cref="OfflineDrafts"/>); null: it never said.</summary>
    internal static DocumentInput? NewDocument(string type) => Now.NewDocuments?.GetValueOrDefault(type);

    /// <summary>The terms of payment the company offers, as they were known last; null: they never were.</summary>
    internal static IReadOnlyList<PaymentTermDto>? PaymentTerms => Now.PaymentTerms;

    /// <summary>Asks the server for everything again. What it does not answer stays as it was. False: another company is open by now, or the server was not reached.</summary>
    public static async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        if (Session.Access is not { Company: { } company } access)
        {
            return false;
        }

        var types = CacheKinds.All.Where(kind => kind.Module != "kernel" && DocumentKinds.All.All(document => document.Type != kind.Type && document.FullType != kind.Type) && Session.HasModule(kind.Module)).Select(kind => kind.Type).ToList();
        var lists = ShellService.AskAsync("lookups", LookupJson.Default.ListLookupListDto, ct);
        var categories = Session.HasModule("items") ? ShellService.AskAsync("items/categories", LookupJson.Default.ListCategoryDto, ct) : Task.FromResult(new ServerAnswer<List<CategoryDto>>(AnswerState.Missing));
        var fields = types.ToDictionary(type => type, type => ShellService.AskAsync("fields/" + Uri.EscapeDataString(type), LookupJson.Default.ListCustomFieldDto, ct));
        var newItem = Session.HasModule("items") ? ShellService.AskAsync("items/defaults", LookupJson.Default.ItemDefaultsDto, ct) : Task.FromResult(new ServerAnswer<ItemDefaultsDto>(AnswerState.Missing));
        var newContact = Session.HasModule("contacts") ? ShellService.AskAsync("contacts/defaults", LookupJson.Default.ContactDefaultsDto, ct) : Task.FromResult(new ServerAnswer<ContactDefaultsDto>(AnswerState.Missing));
        var drafts = Outbox.IsAllowed ? DocumentKinds.All.Where(type => type.AllowsOfflineDraft && type.IsReadable && Session.Can(type.WriteRight)).ToList() : [];
        var newDocuments = drafts.ToDictionary(type => type.Type, type => DocumentService.BlankAsync(type, ct));
        var terms = drafts.Count > 0 ? ShellService.AskAsync("payment-terms", DocumentJson.Default.ListPaymentTermDto, ct) : Task.FromResult(new ServerAnswer<List<PaymentTermDto>>(AnswerState.NotReached));
        await Task.WhenAll([lists, categories, newItem, newContact, terms, .. fields.Values, .. newDocuments.Values]).ConfigureAwait(false);
        if (!Session.IsCurrent(access.Client))
        {
            return false;
        }

        var before = Now; // only now: another question may have brought more while this one lost its way
        var data = new LookupData(
            Or(await lists.ConfigureAwait(false), before.Lists),
            Or(await categories.ConfigureAwait(false), before.Categories),
            fields.ToDictionary(field => field.Key, field => Or(field.Value.Result, before.Fields.GetValueOrDefault(field.Key) ?? [])))
        {
            NewItem = OrOne(await newItem.ConfigureAwait(false), before.NewItem),
            NewContact = OrOne(await newContact.ConfigureAwait(false), before.NewContact),
            NewDocuments = newDocuments.Select(document => (document.Key, Blank: document.Value.Result ?? before.NewDocuments?.GetValueOrDefault(document.Key))).Where(document => document.Blank is not null)
                .ToDictionary(document => document.Key, document => document.Blank!),
            PaymentTerms = (await terms.ConfigureAwait(false)).Value ?? before.PaymentTerms,
        };
        Remember(access.KeyId, company, data);
        Changed?.Invoke(null, EventArgs.Empty);
        return lists.Result.State == AnswerState.Here;

        static IReadOnlyList<T> Or<T>(ServerAnswer<List<T>> answer, IReadOnlyList<T> known) => answer.State switch
        {
            AnswerState.Here => answer.Value!,
            AnswerState.Missing => [],
            _ => known,
        };

        static T? OrOne<T>(ServerAnswer<T> answer, T? known)
            where T : class => answer.State switch
        {
            AnswerState.Here => answer.Value,
            AnswerState.Missing => null,
            _ => known,
        };
    }

    // ---------------------------------------------------------------------------------------------------------------- for the business layer

    /// <summary>What the cache remembers of an earlier day.</summary>
    internal static void Remember(Guid key, Guid company, LookupData lookups)
    {
        lock (Gate)
        {
            Known[(key, company)] = lookups;
        }
    }

    /// <summary>What is known of the company this client belongs to, for the cache that keeps it; null: nothing yet, or the client is no longer the one of the open connection.</summary>
    internal static LookupData? Of(MatBizClient client) => Session.Access is { } access && ReferenceEquals(access.Client, client) ? Of(access) : null;

    /// <summary>Between two tests.</summary>
    internal static void Reset()
    {
        Stop();
        lock (Gate)
        {
            Known.Clear();
            _asked = null;
        }
    }

    private static LookupData Now => Of(Session.Access) ?? LookupData.Empty;

    private static LookupData? Of(ServerAccess? access)
    {
        lock (Gate)
        {
            return access is { Company: { } company } ? Known.GetValueOrDefault((access.KeyId, company)) : null;
        }
    }

    private static IEnumerable<LookupValueDto> All(string name) => Now.Lists.FirstOrDefault(list => list.Key == name)?.Values.OrderBy(value => value.SortOrder) ?? Enumerable.Empty<LookupValueDto>();

    private static void OnSessionChanged(object? sender, EventArgs e)
    {
        lock (Gate)
        {
            if (!_isStarted || Session.Answer is not { } answer || ReferenceEquals(answer.Me, _asked))
            {
                return; // nothing new, or only what an earlier day remembers
            }

            _asked = answer.Me;
        }

        _ = ConnectionService.QuietlyAsync(() => RefreshAsync());
    }
}
