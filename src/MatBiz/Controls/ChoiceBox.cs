using Avalonia.Controls;

namespace MatBiz.Controls;

/// <summary>An entry of a choice: the key the server knows and the words a person reads.</summary>
internal sealed record ChoiceEntry(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// A choice (<see cref="ComboBox"/>) of a form whose entries have keys. What is chosen is asked and set by key; a key that is no entry any more (a value somebody switched off) becomes one, so
/// opening and saving a form never changes it.
/// </summary>
internal static class ChoiceBox
{
    /// <summary>The key of the entry that means none.</summary>
    public const string None = "";

    public static ComboBox New() => new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };

    /// <summary>The entries, and the one that is chosen. <paramref name="none"/> is the word for no choice; null: one has to be chosen.</summary>
    public static void Set(ComboBox box, IEnumerable<ChoiceEntry> entries, string? key, string? none = null, string? labelOfUnknown = null)
    {
        ArgumentNullException.ThrowIfNull(box);
        List<ChoiceEntry> all = [.. none is null ? [] : new[] { new ChoiceEntry(None, none) }, .. entries];
        var wanted = key ?? None;
        if (wanted != None && all.All(entry => entry.Key != wanted))
        {
            all.Add(new ChoiceEntry(wanted, labelOfUnknown ?? wanted));
        }

        box.ItemsSource = all;
        box.SelectedItem = all.Find(entry => entry.Key == wanted) ?? (none is null && wanted == None ? null : all.FirstOrDefault());
    }

    /// <summary>The key that is chosen; null for none.</summary>
    public static string? KeyOf(ComboBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        return box.SelectedItem is ChoiceEntry { Key.Length: > 0 } entry ? entry.Key : null;
    }

    /// <summary>Chooses the entry of a key; null: none.</summary>
    public static void Choose(ComboBox box, string? key)
    {
        ArgumentNullException.ThrowIfNull(box);
        box.SelectedItem = box.ItemsSource?.OfType<ChoiceEntry>().FirstOrDefault(entry => entry.Key == key);
    }

    /// <summary>The values of an enum with their words.</summary>
    public static IEnumerable<ChoiceEntry> Of<TEnum>(Func<TEnum, string> nameOf, params TEnum[] values)
        where TEnum : struct, Enum => values.Select(value => new ChoiceEntry(value.ToString(), nameOf(value)));

    /// <summary>The value of an enum that is chosen.</summary>
    public static TEnum ValueOf<TEnum>(ComboBox box, TEnum otherwise = default)
        where TEnum : struct, Enum => Enum.TryParse<TEnum>(KeyOf(box), out var value) ? value : otherwise;
}
