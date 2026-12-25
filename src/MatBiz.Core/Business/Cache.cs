namespace MatBiz.Core.Business;

/// <summary>A record a search found.</summary>
public sealed record CacheHit(string Module, string Type, Guid Id, string Title);

/// <summary>What became different in the cache.</summary>
/// <param name="types">The kinds (<c>contacts.contact</c>).</param>
/// <param name="isEverything">Another company, or everything was filled again: every list is another one.</param>
public sealed class CacheChangedEventArgs(IReadOnlySet<string> types, bool isEverything) : EventArgs
{
    public IReadOnlySet<string> Types { get; } = types;

    public bool IsEverything { get; } = isEverything;

    /// <summary>A list of <typeparamref name="T"/> has to be read again.</summary>
    public bool Affects<T>(string? type = null) => IsEverything || CacheKinds.Of<T>(type).Any(kind => Types.Contains(kind.Type));
}

/// <summary>
/// The records of the open company, for reading: the pages ask here and never wait, with a server or without. It is a copy, the server decides (<see cref="Records"/> changes something). What a
/// module holds that is off, or that the person may not use, is not there. The lists are the ones of one moment: read again when <see cref="Changed"/> says so.
/// </summary>
public static class Cache
{
    /// <summary>Records came, changed or went, or another company is open. It comes from any thread: a page changes to its own.</summary>
    public static event EventHandler<CacheChangedEventArgs>? Changed;

    /// <summary>Every record of a kind. <paramref name="type"/> names the kind where several have the same DTO; without it they come together.</summary>
    public static IReadOnlyList<T> All<T>(string? type = null)
        where T : class => Tables<T>(type).Select(table => table.All).ToList() switch
    {
        [] => [],
        [var only] => only,
        var several => [.. several.SelectMany(records => records)],
    };

    public static T? Find<T>(Guid id, string? type = null)
        where T : class => Tables<T>(type).Select(table => table.Find(id)).FirstOrDefault(record => record is not null);

    public static int Count<T>(string? type = null)
        where T : class => Tables<T>(type).Sum(table => table.Count);

    /// <summary>
    /// Whether a search here says something: a kind that can be searched is there, and everything the server had was here once. If not, "nothing found" would be wrong.
    /// </summary>
    public static bool CanSearch => SyncService.Open is { } run && SyncService.Status.LastSync is not null && run.Tables.Keys.Any(IsSearched);

    /// <summary>
    /// The records that have all words of <paramref name="text"/> in their title or their search text, at most <paramref name="limit"/> of each kind; those whose title starts with it first.
    /// </summary>
    public static IReadOnlyList<CacheHit> Search(string text, int limit = 50)
    {
        var words = CacheKinds.Fold(text)?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (words.Length == 0 || SyncService.Open is not { } run)
        {
            return [];
        }

        var start = string.Join(' ', words);
        IOrderedEnumerable<CacheHit> InOrder(IEnumerable<CacheHit> found) =>
            found.OrderBy(hit => CacheKinds.Fold(hit.Title).StartsWith(start, StringComparison.Ordinal) ? 0 : 1).ThenBy(hit => hit.Title, StringComparer.CurrentCultureIgnoreCase);

        var hits = new List<CacheHit>();
        foreach (var (kind, table) in run.Tables)
        {
            if (IsSearched(kind))
            {
                var found = new List<CacheHit>();
                table.Search(words, found);
                hits.AddRange(InOrder(found).Take(limit)); // of each kind: a long one pushes no other out
            }
        }

        return [.. InOrder(hits)];
    }

    /// <summary>Tells the pages. One that fails does not end the sync.</summary>
    /// <summary>Both records hold the same, field by field; the revision alone does not say it, what a person may see changes without one.</summary>
    internal static bool IsSame<T>(T one, T other)
        where T : class => CacheKinds.Of<T>(null).OfType<CacheKind<T>>().First().IsSame(one, other);

    internal static void Raise(IReadOnlySet<string> types, bool isEverything)
    {
        var change = new CacheChangedEventArgs(types, isEverything);
        foreach (var page in Changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((EventHandler<CacheChangedEventArgs>)page)(null, change);
            }
            catch (Exception exception)
            {
                Infrastructure.Log.Error("A page did not take a change of the cache", exception);
            }
        }
    }

    /// <summary>The kinds in memory; none while another company is being opened (<see cref="SyncService.Open"/>).</summary>
    private static IEnumerable<CacheTable<T>> Tables<T>(string? type)
        where T : class => SyncService.Open is { } run
        ? CacheKinds.Of<T>(type).Where(IsShown).Select(kind => run.Tables.GetValueOrDefault(kind)).OfType<CacheTable<T>>()
        : [];

    private static bool IsSearched(CacheKind kind) => kind.IsSearchable && IsShown(kind);

    /// <summary>The kernel is always on; a module when the server names it for this person and company.</summary>
    private static bool IsShown(CacheKind kind) => kind.Module == "kernel" || Session.HasModule(kind.Module);
}
