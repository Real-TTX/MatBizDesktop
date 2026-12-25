using Avalonia.Controls;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>A record that can be picked: its name, and what tells it from another one of the same name.</summary>
internal sealed record PickEntry(Guid Id, string Name, string Below)
{
    public override string ToString() => Name;
}

/// <summary>
/// A field in which a person types a few letters and picks a record of the cache (a customer, an item): ↓ and Enter or a click take one, a name typed as a whole too. It says which one it is
/// (<see cref="ChosenId"/>) once the list is closed, so nobody is asked for the price of an item the arrows only pass by.
/// </summary>
internal sealed class RecordPicker : AutoCompleteBox
{
    private const int Most = 30;

    private bool _isSetting;

    /// <param name="find">The records for what was typed, the best first.</param>
    /// <param name="watermark">What the empty field says.</param>
    public RecordPicker(Func<string, IEnumerable<PickEntry>> find, string watermark)
    {
        (HorizontalAlignment, FilterMode, MinimumPrefixLength, MinimumPopulateDelay) = (Avalonia.Layout.HorizontalAlignment.Stretch, AutoCompleteFilterMode.None, 1, TimeSpan.Zero);
        (IsTextCompletionEnabled, MaxDropDownHeight, Watermark) = (false, 320, watermark);
        AsyncPopulator = (text, _) => Task.FromResult<IEnumerable<object>>(Distinct([.. find(text ?? "").Take(Most)]));
        ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PickEntry>((entry, _) => entry is null ? new Panel() : MatTable.TwoLineCell(entry.Name, entry.Below));
        SelectionChanged += (_, _) =>
        {
            if (!IsDropDownOpen && IsKeyboardFocusWithin) // the box also looks for what a page wrote into it
            {
                Follow();
            }
        };
        DropDownClosed += (_, _) => Follow();
    }

    /// <summary>Another record was picked, or the text names none any more.</summary>
    public event EventHandler? ChosenChanged;

    /// <summary>The record that is picked; null: none.</summary>
    public Guid? ChosenId { get; private set; }

    protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

    /// <summary>Shows a record without telling anybody; null: none.</summary>
    public void Set(Guid? id, string? name)
    {
        _isSetting = true;
        try
        {
            // the box counts its own changes of the text and drops one of ours that comes too soon after them: so the text goes first here and never twice
            if (id is { } known)
            {
                Text = "";
                SelectedItem = new PickEntry(known, name ?? "", "");
            }
            else
            {
                Text = name ?? "";
                SelectedItem = null;
            }

            ChosenId = id;
            IsDropDownOpen = false;
        }
        finally
        {
            _isSetting = false;
        }
    }

    /// <summary>Whoever saves while the list is still open picked nobody: from now on the field names the record its text names, or none.</summary>
    public void Settle()
    {
        if (IsDropDownOpen)
        {
            IsDropDownOpen = false;
            Follow();
        }
    }

    /// <summary>Picks a record as a person would (tests).</summary>
    internal void Pick(PickEntry entry)
    {
        SelectedItem = entry;
        Follow();
    }

    /// <summary>The box finds the picked one again by its words, so two of the same name get what tells them apart: else it would always take the first.</summary>
    private static List<PickEntry> Distinct(List<PickEntry> found)
    {
        var twice = found.GroupBy(entry => entry.Name, StringComparer.Ordinal).Where(same => same.Skip(1).Any()).Select(same => same.Key).ToHashSet(StringComparer.Ordinal);
        return [.. found.Select(entry => twice.Contains(entry.Name) ? entry with { Name = $"{entry.Name} · {entry.Below}" } : entry)];
    }

    private void Follow()
    {
        var chosen = (SelectedItem as PickEntry)?.Id;
        if (!_isSetting && chosen != ChosenId)
        {
            ChosenId = chosen;
            ChosenChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
