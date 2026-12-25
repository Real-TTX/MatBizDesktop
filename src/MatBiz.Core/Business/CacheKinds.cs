using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace MatBiz.Core.Business;

/// <summary>Where a kind of record lives in the client API, relative to it: the list (<c>contacts</c>, also where a new one is posted), a record of it, an action of a record.</summary>
/// <param name="List">The list.</param>
/// <param name="Actions">What stands between a record and the name of an action: documents have <c>actions/</c>, a point or a stocktake nothing (<c>todos/{id}/close</c>).</param>
public sealed record RecordPaths(string List, string Actions = "actions/")
{
    public string Record(Guid id) => $"{List}/{id:D}";

    public string Action(Guid id, string action) => $"{List}/{id:D}/{Actions}{Uri.EscapeDataString(action)}";
}

/// <summary>A kind of record this client knows: how its stream calls it, where it lives, how it is read and what a search finds it by.</summary>
public abstract class CacheKind
{
    private protected CacheKind(string module, string type, RecordPaths paths, bool isSearchable) => (Module, Type, Paths, IsSearchable) = (module, type, paths, isSearchable);

    /// <summary>The module, as in the stream (<c>contacts</c>).</summary>
    public string Module { get; }

    /// <summary>The kind, as in the stream (<c>contacts.contact</c>).</summary>
    public string Type { get; }

    public RecordPaths Paths { get; }

    /// <summary>A search lists its records.</summary>
    public bool IsSearchable { get; }

    /// <summary>The DTO of its records.</summary>
    public abstract Type RecordType { get; }

    /// <summary>The record in JSON of the server; null when this client cannot read it (a newer server): then it stays in the file and out of the lists.</summary>
    internal abstract object? Read(string json);

    internal abstract CacheTable NewTable();

    /// <summary>The kind of short rows every record of this kind also is in; null: none.</summary>
    internal CacheRow? Row { get; set; }
}

/// <summary>A record that is in a second kind as well, shorter: a document and its row in the list. Whatever puts the record into the cache puts the row there too.</summary>
internal abstract class CacheRow(CacheKind kind)
{
    public CacheKind Kind { get; } = kind;

    /// <summary>The row of a record as JSON with the revision it goes into the file with; null: the row that is there already says the same or more.</summary>
    public abstract (string Json, long Revision)? Of(object record, CacheTable rows, Guid id);
}

/// <inheritdoc />
/// <param name="kind">The kind of the rows.</param>
/// <param name="make">The row of a record; the second is the one that is there. The number is the revision of the file: a smaller one than the record's lets the sync ask the server for the row.</param>
internal sealed class CacheRow<T, TRow>(CacheKind<TRow> kind, Func<T, TRow?, (TRow Row, long Revision)?> make) : CacheRow(kind)
    where T : class
    where TRow : class
{
    public override (string Json, long Revision)? Of(object record, CacheTable rows, Guid id) =>
        make((T)record, ((CacheTable<TRow>)rows).Find(id)) is { } made ? (kind.Write(made.Row), made.Revision) : null;
}

/// <summary>A kind whose records are a <typeparamref name="T"/>.</summary>
public sealed class CacheKind<T> : CacheKind
    where T : class
{
    private readonly JsonTypeInfo<T> _json;
    private int _unreadable;
    private int _wordless;

    internal CacheKind(string module, string type, RecordPaths paths, JsonTypeInfo<T> json, Func<T, string> titleOf, Func<T, string> searchTextOf, bool isSearchable)
        : base(module, type, paths, isSearchable) => (_json, TitleOf, SearchTextOf) = (json, titleOf, searchTextOf);

    /// <summary>What names a record in a list of any kinds.</summary>
    public Func<T, string> TitleOf { get; }

    /// <summary>The words a search finds it by, besides the title.</summary>
    public Func<T, string> SearchTextOf { get; }

    public override Type RecordType => typeof(T);

    internal override object? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, _json);
        }
        catch (Exception)
        {
            if (Interlocked.Increment(ref _unreadable) == 1)
            {
                Infrastructure.Log.Warning($"A record of {Type} cannot be read by this version"); // once, and never what stands in it
            }

            return null;
        }
    }

    internal string Write(T record) => JsonSerializer.Serialize(record, _json);

    /// <summary>Both hold the same, field by field.</summary>
    internal bool IsSame(T one, T other) => ReferenceEquals(one, other) || JsonSerializer.Serialize(one, _json) == JsonSerializer.Serialize(other, _json);

    /// <summary>The title or the search text of a record. One that cannot be made is empty: the record keeps its place in the list.</summary>
    internal string WordsOf(Func<T, string> make, T record)
    {
        try
        {
            return make(record) ?? "";
        }
        catch (Exception exception)
        {
            if (Interlocked.Increment(ref _wordless) == 1)
            {
                Infrastructure.Log.Warning($"A record of {Type} has no words to show or to find it by: {exception.GetType().Name}"); // once, and never what stands in it
            }

            return "";
        }
    }

    internal override CacheTable NewTable() => new CacheTable<T>(this);
}

/// <summary>
/// The kinds of records this client knows. A module of the client registers its kinds when the program starts, before a connection opens. Every other kind of the server is stored as it came and
/// shown nowhere, so a newer server breaks nothing.
/// </summary>
public static class CacheKinds
{
    private static readonly Lock Gate = new();
    private static volatile IReadOnlyList<CacheKind> _all = [];

    /// <summary>
    /// Registers a kind. <paramref name="json"/> comes from the source generator of the module (the published program is trimmed). Several kinds may share a DTO (the documents): then the calls
    /// of <see cref="Cache"/> and <see cref="Records"/> name the kind. <paramref name="isSearchable"/> is false for a kind no search lists.
    /// </summary>
    public static CacheKind<T> Register<T>(string module, string type, RecordPaths paths, JsonTypeInfo<T> json, Func<T, string> titleOf, Func<T, string> searchTextOf, bool isSearchable = true)
        where T : class
    {
        var kind = new CacheKind<T>(module, type, paths, json, titleOf, searchTextOf, isSearchable);
        lock (Gate)
        {
            if (_all.Any(known => known.Type == type))
            {
                throw new InvalidOperationException($"The kind {type} is registered already.");
            }

            if (SyncService.IsOpen)
            {
                throw new InvalidOperationException($"The kind {type} comes too late: a cache is open. Register it when the program starts.");
            }

            _all = [.. _all, kind];
        }

        return kind;
    }

    internal static IReadOnlyList<CacheKind> All => _all;

    /// <summary>The kinds whose records are a <typeparamref name="T"/>, or the one named.</summary>
    internal static IEnumerable<CacheKind> Of<T>(string? type) => _all.Where(kind => kind.RecordType == typeof(T) && (type is null || kind.Type == type));

    /// <summary>The one kind a call is about.</summary>
    internal static CacheKind<T> One<T>(string? type)
        where T : class => Of<T>(type).ToList() switch
    {
        [CacheKind<T> kind] => kind,
        [] => throw new InvalidOperationException($"No kind {type} of {typeof(T).Name} is registered."),
        _ => throw new InvalidOperationException($"Several kinds are a {typeof(T).Name}: name the one."),
    };

    /// <summary>Between two tests.</summary>
    internal static void Reset()
    {
        _all = [];
        DocumentKinds.Reset(); // each type of documents has its kinds here
    }

    /// <summary>A text as a search compares it: small letters without accents, so "müller" and "MULLER" are the same. It takes any text.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    internal static string? Fold(string? text)
    {
        if (string.IsNullOrEmpty(text) || (Ascii.IsValid(text) && !text.Any(char.IsAsciiLetterUpper)))
        {
            return text;
        }

        // what Normalize throws on: half of a character, and U+FFFE, which a browser puts in place of the hyphen when text is copied from a PDF
        if (text.Contains('\uFFFE') || text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
        {
            text = string.Concat(text.EnumerateRunes().Where(letter => letter.Value != 0xFFFE && letter != Rune.ReplacementChar));
        }

        var folded = new StringBuilder(text.Length);
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
            {
                folded.Append(char.ToLowerInvariant(letter));
            }
        }

        return folded.ToString();
    }
}
