using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Records;
using MatBiz.Contracts.Shell;
using MatBiz.Contracts.Todos;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// What the window asks the server for beside the records: the menu, "Heute", the points of "Zu erledigen" and the search, and the addresses of the server's own pages. Every question goes with the
/// client of the moment; an answer that comes after another company was opened is <see cref="AnswerState.Outdated"/> and no page shows it.
/// </summary>
public static class ShellService
{
    /// <summary>The kind of the points of "Zu erledigen" in the cache.</summary>
    public const string TodoType = "kernel.todo";

    /// <summary>The server searches from this many letters on.</summary>
    public const int ShortestSearch = 2;

    /// <summary>The most records of one kind a search brings, the server's own limit. A group with as many may have more: nobody knows how many.</summary>
    public const int MostOfAKind = 50;

    private const int LongestSearch = 100;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<(Guid Key, Guid Company), MenuDto> Menus = []; // by the key of the sign-in: another account never sees the menu of the one before
    private static MatBizClient? _doubted; // the client whose key or company the server refused last

    /// <summary>
    /// The kinds of the kernel, before <see cref="SyncService.Start"/>. No search lists the points, as on the server: the cache holds those that are done as well.
    /// </summary>
    public static void RegisterKinds() =>
        CacheKinds.Register("kernel", TodoType, new RecordPaths("todos", Actions: ""), ShellJson.Default.TodoDto, todo => todo.Title, _ => "", isSearchable: false);

    /// <summary>The menu of the open company with its counts.</summary>
    public static async Task<ServerAnswer<MenuDto>> MenuAsync(CancellationToken ct = default)
    {
        var access = Session.Access;
        var answer = await AskAsync("menu", ShellJson.Default.MenuDto, ct).ConfigureAwait(false);
        if (answer.Value is { } menu && access is { Company: { } company } && Session.IsCurrent(access.Client))
        {
            Remember(access.KeyId, company, menu);
            SyncService.Open?.RememberMenu(menu);
        }

        else if (answer.State == AnswerState.Missing && access is { Company: { } without })
        {
            lock (Gate)
            {
                Menus.Remove((access.KeyId, without)); // the menu of a day when it had one
            }
        }

        return answer;
    }

    /// <summary>The menu the server gave last for the open company, also before this start of the program: it stands there until the new one comes. Null: none is known.</summary>
    public static MenuDto? LastMenu()
    {
        lock (Gate)
        {
            return Session.Access is { Company: { } company } access ? Menus.GetValueOrDefault((access.KeyId, company)) : null;
        }
    }

    /// <summary>"Heute" with the figures of a period; without one the server takes the one the person chose last.</summary>
    public static Task<ServerAnswer<HomeDto>> HomeAsync(HomePeriod? period = null, CancellationToken ct = default) =>
        AskAsync(period is { } chosen ? $"home?period={HomePeriods.NameOf(chosen)}" : "home", ShellJson.Default.HomeDto, ct);

    /// <summary>The server said the same once more: what is shown can stay.</summary>
    public static bool IsSame(HomeDto? one, HomeDto? other) =>
        ReferenceEquals(one, other) || (one is not null && other is not null && JsonSerializer.Serialize(one, ShellJson.Default.HomeDto) == JsonSerializer.Serialize(other, ShellJson.Default.HomeDto));

    /// <summary>"Erledigt": a point leaves the list. It is a change like any other (<see cref="Records"/>): only with the server, a <see cref="BusinessException"/> when it did not work.</summary>
    /// <param name="id">The point.</param>
    /// <param name="attempt">One for each press.</param>
    /// <param name="ct">Ends the waiting.</param>
    public static Task<TodoDto> CloseTodoAsync(Guid id, WriteAttempt attempt, CancellationToken ct = default) => Records.ActionAsync<TodoDto>(id, "close", attempt, type: TodoType, ct: ct);

    /// <summary>
    /// The records with these words, by kind, at most <see cref="MostOfAKind"/> of each. Without an answer of the server the state says so (<see cref="AnswerState.NotReached"/>, or
    /// <see cref="AnswerState.Missing"/> when it has no search) and the records are the ones of the cache. Fewer than <see cref="ShortestSearch"/> letters find nothing.
    /// </summary>
    /// <param name="text">The words.</param>
    /// <param name="isAsked">The person asked for the server's answer (Enter): it is asked although it was away a moment ago, unless this computer has records to show.</param>
    /// <param name="ct">Ends the waiting.</param>
    public static async Task<ServerAnswer<SearchResultDto>> SearchAsync(string text, bool isAsked = false, CancellationToken ct = default)
    {
        var words = (text ?? "").Trim();
        if (words.Length < ShortestSearch)
        {
            return new ServerAnswer<SearchResultDto>(AnswerState.Here, SearchResultDto.Empty);
        }

        words = words.Length > LongestSearch ? words[..LongestSearch] : words;
        var state = AnswerState.NotReached;
        var isAway = SyncService.Status.State == SyncState.Offline;
        var known = isAway ? FromCache(words) : null;
        if (!isAway || (isAsked && known!.Count == 0)) // known to be away: nobody waits for that once more, unless they ask for it
        {
            var answer = await AskAsync($"search?q={Uri.EscapeDataString(words)}&perType={MostOfAKind}", ShellJson.Default.SearchResultDto, ct).ConfigureAwait(false);
            if (answer.State is AnswerState.Here or AnswerState.Outdated)
            {
                if (isAway)
                {
                    SyncService.Open?.Wake(); // it is back: the sync need not find that out by itself
                }

                return answer;
            }

            state = answer.State;
        }

        return new ServerAnswer<SearchResultDto>(state, new SearchResultDto(words, known ?? FromCache(words)));
    }

    /// <summary>
    /// The address of a page of the open server (<c>/stock</c>); null without a server and for anything that is no path on it: an address the server sends never leads somewhere else. The browser
    /// works in a company of its own: a person with several gets the address that opens the page in the company that is open here.
    /// </summary>
    public static string? WebUrlOf(string? href)
    {
        if (ConnectionService.Current?.ServerUrl is not { Length: > 0 } server || href is not ['/', ..] || href is ['/', '/' or '\\', ..] || href.Any(char.IsControl))
        {
            return null;
        }

        if (!Uri.TryCreate(server + href, UriKind.Absolute, out var page) || !Uri.TryCreate(server, UriKind.Absolute, out var home) || page.Authority != home.Authority || page.UserInfo.Length > 0)
        {
            return null;
        }

        return Session.Me is { Companies.Count: > 1, Company: { } company } ? $"{server}/Company/Open/{company.Id:D}?returnUrl={Uri.EscapeDataString(href)}" : server + href;
    }

    /// <summary>The address that leads to a record, whatever its page is.</summary>
    public static string? WebUrlOf(string type, Guid id) => WebUrlOf($"/Open/{Uri.EscapeDataString(type)}/{id:D}");

    /// <summary>The page of a menu entry: its own address, or the start page of its module.</summary>
    public static string? WebUrlOf(NavEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return WebUrlOf(string.IsNullOrWhiteSpace(entry.WebHref) ? "/" + entry.ModuleId : entry.WebHref);
    }

    // ---------------------------------------------------------------------------------------------------------------- for the business layer

    /// <summary>What the cache remembers of an earlier day.</summary>
    internal static void Remember(Guid key, Guid company, MenuDto menu)
    {
        lock (Gate)
        {
            Menus[(key, company)] = menu;
        }
    }

    /// <summary>Between two tests.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            Menus.Clear();
            _doubted = null;
        }
    }

    /// <param name="path">What is asked for.</param>
    /// <param name="json">How the answer is read.</param>
    /// <param name="ct">Cancels.</param>
    /// <param name="tellsRefusal">The page tells a no of the server apart from a server that is away.</param>
    internal static async Task<ServerAnswer<T>> AskAsync<T>(string path, JsonTypeInfo<T> json, CancellationToken ct, bool tellsRefusal = false)
        where T : class
    {
        if (Session.Client is not { } client)
        {
            return new ServerAnswer<T>(AnswerState.NotReached);
        }

        try
        {
            var value = await client.GetAsync(path, json, ct).ConfigureAwait(false);
            return Session.IsCurrent(client) ? new ServerAnswer<T>(AnswerState.Here, value) : new ServerAnswer<T>(AnswerState.Outdated);
        }
        catch (Exception exception) when (ApiErrors.IsServerFault(exception))
        {
            ct.ThrowIfCancellationRequested();
            if (!Session.IsCurrent(client))
            {
                return new ServerAnswer<T>(AnswerState.Outdated);
            }

            if (exception is MatBizApiException api && ApiErrors.IsNotFound(api)) // a proxy's 404, while the server restarts, says nothing about the server
            {
                return new ServerAnswer<T>(AnswerState.Missing);
            }

            Log.Info($"{path.Split('?')[0]} was not answered: {ApiErrors.Kind(exception)}"); // never what somebody searched for
            if (exception is MatBizApiException { Status: 401 } or MatBizApiException { Code: ApiCodes.CompanyForbidden })
            {
                Doubt(client);
            }

            return tellsRefusal && ApiErrors.IsRefusal(exception)
                ? new ServerAnswer<T>(AnswerState.Refused) { Reason = ApiErrors.ToBusiness(exception, isOpen: false).Message }
                : new ServerAnswer<T>(AnswerState.NotReached);
        }
    }

    /// <summary>The server refused the key or the company: who is signed in is asked again. Once for each client: the answer makes the pages ask anew, and a server of two minds would never end.</summary>
    private static void Doubt(MatBizClient client)
    {
        lock (Gate)
        {
            if (ReferenceEquals(_doubted, client))
            {
                return;
            }

            _doubted = client;
        }

        if (SyncService.Open is { } run)
        {
            run.AskWhoIsSignedIn();
        }
        else
        {
            _ = ConnectionService.QuietlyAsync(() => Session.RefreshAsync());
        }
    }

    private static List<SearchGroupDto> FromCache(string words) =>
    [
        .. Cache.Search(words, MostOfAKind).GroupBy(hit => hit.Type).Select(group =>
        {
            var (title, icon) = KindOf(group.Key, group.First().Module);
            return new SearchGroupDto(group.Key, title, icon,
                [.. group.Select(hit => new RecordSummaryDto(new RecordRef(hit.Type, hit.Id), string.IsNullOrWhiteSpace(hit.Title) ? T("Ohne Titel", "Untitled") : hit.Title, Icon: icon))]);
        }),
    ];

    /// <summary>The name of a kind of record without the server, as the server writes it; the name of its module for one this client does not know.</summary>
    private static (string Title, string Icon) KindOf(string type, string module) => type switch
    {
        TodoType => (T("Aufgaben", "Tasks"), "list-checks"),
        "contacts.contact" => (T("Kontakte", "Contacts"), "users"),
        "items.item" => (T("Artikel", "Items"), "tag"),
        "sales.quote" => (T("Angebote", "Quotes"), "file-text"),
        "sales.order" => (T("Aufträge", "Orders"), "clipboard"),
        "sales.delivery" => (T("Lieferscheine", "Delivery notes"), "route"),
        "invoicing.invoice" => (T("Rechnungen", "Invoices"), "currency"),
        "invoicing.creditNote" => (T("Gutschriften", "Credit notes"), "undo"),
        "stock.location" => (T("Lagerorte", "Storage locations"), "box"),
        "stock.stocktake" => (T("Inventuren", "Stocktakes"), "box"),
        "purchasing.order" => (T("Bestellungen", "Purchase orders"), "export"),
        "purchasing.receipt" => (T("Wareneingänge", "Goods receipts"), "download"),
        "payments.payment" => (T("Zahlungen", "Payments"), "dollar"),
        "payments.dunningNotice" => (T("Mahnungen", "Dunning notices"), "mail"),
        "documents.document" => (T("Dokumente", "Documents"), "folder"),
        _ => Session.Me?.Modules.FirstOrDefault(known => known.Id == module) is { } named ? (named.Name, named.Icon) : (T("Weitere", "Others"), "file"),
    };
}
