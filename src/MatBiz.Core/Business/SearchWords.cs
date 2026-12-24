namespace MatBiz.Core.Business;

/// <summary>What the search above a list finds: every word of it stands somewhere in the record, as in <see cref="Cache.Search"/>.</summary>
internal static class SearchWords
{
    public static bool Match(string? search, params ReadOnlySpan<string?> fields)
    {
        var words = CacheKinds.Fold(search)?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (words.Length == 0)
        {
            return true;
        }

        var text = CacheKinds.Fold(string.Join('\n', fields)) ?? "";
        return words.All(word => text.Contains(word, StringComparison.Ordinal));
    }
}
