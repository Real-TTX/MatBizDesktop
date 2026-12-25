using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Core.Business;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>The sums below the lines of a document: net, each rate, gross, what is taken off for paying early, and the sentences its tax case demands.</summary>
internal sealed class TotalsBox : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private string? _shown; // what stands there, in one text: the same again draws nothing

    public TotalsBox() => Content = _rows;

    /// <summary>What stands there, for the tests: each label with its value.</summary>
    internal IReadOnlyList<(string Label, string Value)> Lines { get; private set; } = [];

    /// <summary>The sentences below the sums.</summary>
    internal IReadOnlyList<string> Notes { get; private set; } = [];

    public void Show(DocumentSums sums, string? currency)
    {
        ArgumentNullException.ThrowIfNull(sums);
        var totals = sums.Totals;
        var lines = new List<(string Label, string Value)>();
        string Money(decimal amount) => Formats.Money(amount, currency);
        if (totals.Discount != 0)
        {
            lines.Add((T("Positionen", "Lines"), Money(totals.LinesTotal)));
            lines.Add((T("Rabatt", "Discount"), Money(-totals.Discount)));
        }

        if (sums.ShowsTax)
        {
            lines.Add((T("Summe netto", "Net total"), Money(totals.Net)));
            lines.AddRange(totals.TaxLines.Select(line => (F("{0} % USt", "{0}% VAT", Formats.Quantity(line.Percent)), Money(line.Tax))));
        }

        lines.Add((sums.ShowsTax ? T("Gesamt brutto", "Gross total") : T("Gesamt", "Total"), Money(totals.Gross)));
        (Lines, Notes) = (lines, sums.Notes);
        var early = sums.CashDiscount is { } sooner ? F("Mit Skonto bis {0}: {1}", "With cash discount until {0}: {1}", Formats.Date(sooner.Until), Money(sooner.Payable)) : null;
        var shown = string.Join('\n', [.. lines.Select(line => $"{line.Label}\t{line.Value}"), early ?? "", .. sums.Notes]);
        if (shown == _shown)
        {
            return;
        }

        _shown = shown;
        _rows.Children.Clear();
        for (var index = 0; index < lines.Count; index++)
        {
            var isLast = index == lines.Count - 1;
            if (isLast && lines.Count > 1)
            {
                _rows.Children.Add(Ui.Line(new Thickness(0, 2)));
            }

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
            row.Children.Add(Ui.Cell(isLast ? Ui.Text(lines[index].Label, weight: FontWeight.SemiBold) : Ui.Text(lines[index].Label, "MatText.Muted"), 0, 0));
            var value = isLast ? Ui.Text(lines[index].Value, size: MatTokens.Type.FsLg, weight: FontWeight.Bold) : Ui.Text(lines[index].Value);
            (value.HorizontalAlignment, value.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Center);
            row.Children.Add(Ui.Cell(value, 0, 1));
            _rows.Children.Add(row);
        }

        if (early is not null)
        {
            _rows.Children.Add(Small(early));
        }

        foreach (var note in sums.Notes)
        {
            _rows.Children.Add(Small(note));
        }
    }

    private static TextBlock Small(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
}
