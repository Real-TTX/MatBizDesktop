using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// Cards beside each other, as many as fit, all of a row equally high. They fill every row: five in a place for four stand as three and two, never as four and a single one with nothing beside it.
/// With <see cref="IsFilled"/> off they keep the width of a column.
/// </summary>
/// <param name="minimum">The narrowest a card gets before the next one goes to another row.</param>
/// <param name="most">The most cards in a row.</param>
internal sealed class TileGrid(double minimum, int most) : Panel
{
    private const double Gap = MatTokens.Size.Space4;

    public bool IsFilled { get; init; } = true;

    /// <summary>How many cards stand in each row at this width.</summary>
    internal static IReadOnlyList<int> RowsOf(int count, double width, double minimum, int most, bool isFilled = true)
    {
        if (count == 0)
        {
            return [];
        }

        var columns = double.IsFinite(width) ? Math.Clamp((int)((width + Gap) / (minimum + Gap)), 1, most) : most;
        var rows = (count + columns - 1) / columns;
        return [.. Enumerable.Range(0, rows).Select(row => isFilled ? (count / rows) + (row < count % rows ? 1 : 0) : Math.Min(columns, count - (row * columns)))];
    }

    protected override Size MeasureOverride(Size availableSize) => Layout(availableSize.Width, isArranging: false);

    protected override Size ArrangeOverride(Size finalSize) => Layout(finalSize.Width, isArranging: true);

    private Size Layout(double width, bool isArranging)
    {
        var cards = Children.Where(card => card.IsVisible).ToList();
        var rows = RowsOf(cards.Count, width, minimum, most, IsFilled);
        var room = double.IsFinite(width) ? width : (rows.DefaultIfEmpty(0).Max() * (minimum + Gap)) - Gap;
        var columns = IsFilled ? 0 : Math.Clamp((int)((room + Gap) / (minimum + Gap)), 1, most);
        var (top, at) = (0d, 0);
        foreach (var row in rows)
        {
            var beside = IsFilled ? row : columns;
            var each = Math.Max(0, (room - ((beside - 1) * Gap)) / beside);
            var inRow = cards.GetRange(at, row);
            at += row;

            // whole pixels, so that the last card ends where the row above and the one below end
            (double Left, double Width) PlaceOf(int column)
            {
                var left = Math.Round(column * (each + Gap));
                return (left, Math.Max(0, Math.Round((column * (each + Gap)) + each) - left));
            }

            if (!isArranging)
            {
                for (var column = 0; column < row; column++)
                {
                    inRow[column].Measure(new Size(PlaceOf(column).Width, double.PositiveInfinity));
                }
            }

            var height = inRow.Max(card => card.DesiredSize.Height);
            if (isArranging)
            {
                for (var column = 0; column < row; column++)
                {
                    var (left, wide) = PlaceOf(column);
                    inRow[column].Arrange(new Rect(left, top, wide, height));
                }
            }

            top += height + Gap;
        }

        return new Size(Math.Max(0, room), Math.Max(0, top - Gap));
    }
}
