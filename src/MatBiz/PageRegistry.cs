using Avalonia.Controls;
using MatBiz.Contracts.Shell;

namespace MatBiz;

/// <summary>
/// The pages of the modules this client has, by the key of their entry in the menu (<c>MenuItemDto.Key</c>, for instance <c>contacts.Menu.Customers</c>). An entry without a page here opens in the
/// browser. App registers them once at the start, before the main window is made; the window builds a page when it is opened and keeps it as long as the company is the same.
/// </summary>
public static class PageRegistry
{
    private static readonly Dictionary<string, Entry> Pages = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, RecordEntry> RecordPages = new(StringComparer.Ordinal);

    /// <summary>The page of a menu entry.</summary>
    /// <param name="key">The key of the entry.</param>
    /// <param name="page">Makes the page, when it is opened for the first time.</param>
    /// <param name="badge">The count at the entry, from the cache; it takes the place of the server's and is asked again whenever records changed. Null: the server's count.</param>
    /// <param name="tone">What the count means.</param>
    /// <param name="badgeName">The count in words ("3 überfällig").</param>
    public static void Register(string key, Func<Control> page, Func<int?>? badge = null, MenuBadgeTone tone = MenuBadgeTone.Plain, Func<int, string>? badgeName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(page);
        Pages[key] = new Entry(page, badge, tone, badgeName);
    }

    /// <summary>The page of one record, for the search and "Heute".</summary>
    /// <param name="type">The kind (<c>contacts.contact</c>).</param>
    /// <param name="key">The entry of the menu it belongs to.</param>
    /// <param name="page">Makes the page of a record, each time anew.</param>
    public static void RegisterRecord(string type, string key, Func<Guid, Control> page)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(page);
        RecordPages[type] = new RecordEntry(key, page);
    }

    public static bool Has(string key) => Pages.ContainsKey(key);

    internal static Entry? Find(string key) => Pages.GetValueOrDefault(key);

    internal static RecordEntry? FindRecord(string type) => RecordPages.GetValueOrDefault(type);

    /// <summary>Between two tests.</summary>
    internal static void Reset()
    {
        Pages.Clear();
        RecordPages.Clear();
    }

    internal sealed record Entry(Func<Control> Page, Func<int?>? Badge, MenuBadgeTone Tone, Func<int, string>? BadgeName);

    internal sealed record RecordEntry(string Key, Func<Guid, Control> Page);
}
