namespace MatBiz.Core.Business;

/// <summary>The records of a kind in memory, for the lists of the pages. The sync writes, any thread reads; nobody waits for the disk or the network here.</summary>
internal abstract class CacheTable
{
    /// <summary>Puts records in and takes others (null) out, all at once.</summary>
    public abstract void Change(IReadOnlyList<(Guid Id, object? Record)> changes, bool isFull);

    public abstract void Search(IReadOnlyList<string> words, List<CacheHit> hits);

    public abstract int Count { get; }
}

/// <inheritdoc />
internal sealed class CacheTable<T>(CacheKind<T> kind) : CacheTable
    where T : class
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private IReadOnlyList<T>? _all;

    public override int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Every record as of now; the list never changes afterwards.</summary>
    public IReadOnlyList<T> All
    {
        get
        {
            lock (_gate)
            {
                return _all ??= [.. _entries.Values.Select(entry => entry.Record)];
            }
        }
    }

    public T? Find(Guid id)
    {
        lock (_gate)
        {
            return _entries.GetValueOrDefault(id)?.Record;
        }
    }

    public override void Change(IReadOnlyList<(Guid Id, object? Record)> changes, bool isFull)
    {
        var made = changes.Select(change => (change.Id, Entry: change.Record is T record ? NewEntry(record) : null)).ToList(); // outside of the lock: it takes longest
        lock (_gate)
        {
            if (isFull)
            {
                _entries.Clear();
            }

            foreach (var (id, entry) in made)
            {
                if (entry is null)
                {
                    _entries.Remove(id);
                }
                else
                {
                    _entries[id] = entry;
                }
            }

            _all = null;
        }
    }

    public override void Search(IReadOnlyList<string> words, List<CacheHit> hits)
    {
        List<KeyValuePair<Guid, Entry>> entries;
        lock (_gate)
        {
            entries = [.. _entries];
        }

        hits.AddRange(entries.Where(entry => words.All(word => entry.Value.SearchText.Contains(word, StringComparison.Ordinal)))
            .Select(entry => new CacheHit(kind.Module, kind.Type, entry.Key, entry.Value.Title)));
    }

    private Entry NewEntry(T record)
    {
        var title = kind.WordsOf(kind.TitleOf, record);
        return new Entry(record, title, CacheKinds.Fold(title + "\n" + kind.WordsOf(kind.SearchTextOf, record)));
    }

    private sealed record Entry(T Record, string Title, string SearchText);
}
