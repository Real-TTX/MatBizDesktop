using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Home;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// The tiles of "Heute" as the server describes them: every value comes formatted, nothing is computed here. A kind a newer server has and this client does not know has none of the parts below and
/// is left out.
/// </summary>
/// <param name="open">What a click does with the address of a tile or a row.</param>
internal sealed class HomeTiles(Action<string> open)
{
    /// <summary>More rows than this belong to a list, not to the first page.</summary>
    private const int MostRows = 8;

    private const double RowHeight = 44;

    private static readonly Thickness RowPadding = new(18, 9);

    private readonly HashSet<string> _tables = []; // the charts shown as a table, by the id of their tile

    /// <summary>A figure: it stands in the first rows, several beside each other.</summary>
    public static bool IsFigure(TileDto tile) => tile.Kpi is not null || tile.Failed;

    /// <summary>The tile; null for one there is nothing to show of.</summary>
    public Control? Of(TileDto tile) => tile switch
    {
        { Failed: true } => Failed(tile),
        { Kpi: { } figure } => Figure(tile, figure.Value, Below(figure)),
        { Chart: { } chart } => Card(tile.Title, null, tile.MoreText, AllOf(tile), Chart(tile, chart)),
        { List: { } list } => Card(tile.Title, null, tile.MoreText, AllOf(tile), Table(list)),
        { Meter: { } meter } => Card(tile.Title, null, tile.MoreText, AllOf(tile), Meters(meter)),
        _ => null,
    };

    /// <summary>
    /// A card of the first page: its heading with a count (null: nobody knows it; <paramref name="isMore"/>: there may be more, "50+"), the link to all of it, and the content, whose rows reach from
    /// edge to edge.
    /// </summary>
    public static Border Card(string title, int? count, string? moreText, Action? openAll, Control content, bool isMore = false)
    {
        var heading = Ui.Text(title, "MatText.SectionTitle");
        heading.TextWrapping = TextWrapping.NoWrap;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetHeadingLevel(heading, 2);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(18, 14, 18, 10), Children = { Ui.Cell(heading, 0, 0) } };
        if (count > 0)
        {
            var badge = new Border { Child = new TextBlock { Text = MatText.Number(count.Value) + (isMore ? "+" : ""), HorizontalAlignment = HorizontalAlignment.Center }, Margin = new Thickness(8, 0, 0, 0) }.Themed("MatBadge.Count");
            head.Children.Add(Ui.Cell(badge, 0, 1));
        }

        if (openAll is not null)
        {
            var more = new Button { Content = moreText ?? T("Alle ansehen", "Show all") }.Themed("MatButton.Link");
            AutomationProperties.SetName(more, $"{title}: {moreText ?? T("Alle ansehen", "Show all")}");
            more.Click += (_, _) => openAll();
            head.Children.Add(Ui.Cell(more, 0, 3));
        }

        return Ui.Card(new DockPanel { Children = { Ui.Docked(head, Dock.Top), content } }, new Thickness(0, 0, 0, 6));
    }

    /// <summary>A row of a card, with a line above it.</summary>
    public static Control Row(Control content) => WithLine(new Border { Child = content, Padding = RowPadding, MinHeight = RowHeight });

    /// <summary>A row of a card that is a button as a whole, with a line above it.</summary>
    public static Control ButtonRow(Control content, string name, Action open, out Button button)
    {
        button = new Button
        {
            Content = content, Padding = RowPadding, MinHeight = RowHeight, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = default, BorderThickness = default,
        }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => open();
        return WithLine(button);
    }

    private static StackPanel WithLine(Control row) => new() { Children = { Ui.Line(default), row } };

    private Action? AllOf(TileDto tile) => tile.Href is { } href ? () => open(href) : null;

    /// <summary>The chart of a tile. Whoever wanted its numbers as a table finds the table again when the page is drawn anew.</summary>
    private MatChart Chart(TileDto tile, ChartTile chart)
    {
        var drawn = new MatChart(tile.Title) { Data = ChartViews.DataOf(chart), IsTable = _tables.Contains(tile.Id), Margin = new Thickness(18, 0, 18, 6), VerticalAlignment = VerticalAlignment.Top, PlotHeight = 260 };
        drawn.TableButton.Click += (_, _) =>
        {
            _tables.Remove(tile.Id);
            if (drawn.IsTable)
            {
                _tables.Add(tile.Id);
            }
        };
        return drawn;
    }

    private Control Figure(TileDto tile, string value, Control? below)
    {
        var figure = new MatStatTile(NavViews.IconOf(tile.Icon, "activity"), tile.Title);
        figure.Show(value);
        if (below is not null)
        {
            below.Margin = new Thickness(0, 6, 0, 0);
            ((Panel)figure.Child!).Children.Add(below);
        }

        if (tile.Href is not { } href)
        {
            return figure;
        }

        // the frame of the card is the one of the button: it answers the pointer and the keyboard as a whole
        (figure.BorderThickness, figure.Background) = (default, null);
        var button = new Button
        {
            Content = figure, Padding = default, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
        };
        button.Use(Button.CornerRadiusProperty, "Mat.RadiusLg").Use(Button.BorderBrushProperty, "Mat.Border").Use(Button.BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(button, $"{tile.Title}: {value}");
        button.Click += (_, _) => open(href);
        return button;
    }

    /// <summary>The change, the pill and the note, in one line while there is room.</summary>
    private static WrapPanel? Below(KpiTile figure)
    {
        var line = new WrapPanel { ItemSpacing = 8, LineSpacing = 4 };
        if (figure.Delta is { Length: > 0 } delta)
        {
            line.Children.Add(new MatStatePill(delta, delta[0] is '-' or '−' ? "arrow-down" : "arrow-up", NavViews.ToneOf(figure.DeltaTone)));
        }

        if (figure.Pill is { Length: > 0 } pill)
        {
            line.Children.Add(Pill(pill, figure.PillTone));
        }

        if (figure.Note is { Length: > 0 } note)
        {
            line.Children.Add(Ui.Text(note, "MatText.Muted", weight: FontWeight.Normal));
        }

        return line.Children.Count > 0 ? line : null;
    }

    private static Border Failed(TileDto tile)
    {
        var icon = new MatIcon { Icon = "alert", Size = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 8, 0) }.Use(MatIcon.ForegroundProperty, "Mat.WarningText");
        return Ui.Card(new StackPanel
        {
            Spacing = 8,
            Children = { Ui.Text(tile.Title, "MatText.Muted"), new DockPanel { Children = { Ui.Docked(icon, Dock.Left), Ui.Text(T("Konnte nicht geladen werden.", "Could not be loaded."), "MatText.Muted") } } },
        }, new Thickness(18, 16));
    }

    /// <summary>
    /// A short table: the first column as wide as its words when others follow (a number of a document), the others share the room, numbers stand at the right, the state is a pill at the end.
    /// </summary>
    private Control Table(ListTile list)
    {
        if (list.Rows is not { Count: > 0 } || list.Columns is not { Count: > 0 } columns)
        {
            return Nothing();
        }

        var hasSeveral = columns.Count(column => !column.IsNumber) > 1;
        Grid Line(Func<int, Control?> cell, Control? pill)
        {
            var line = new Grid();
            for (var at = 0; at <= columns.Count; at++)
            {
                var isAuto = at == columns.Count || columns[at].IsNumber || (at == 0 && hasSeveral);
                line.ColumnDefinitions.Add(isAuto ? new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = $"Column{at}" } : new ColumnDefinition(1, GridUnitType.Star));
                if ((at == columns.Count ? pill : cell(at)) is { } control)
                {
                    control.Margin = new Thickness(at == 0 ? 0 : 16, 0, 0, 0);
                    line.Children.Add(Ui.Cell(control, 0, at));
                }
            }

            return line;
        }

        TextBlock Cell(string text, int at, bool isHead)
        {
            var block = Ui.Text(text, isHead ? "MatText.Muted" : null, weight: at == 0 && !isHead ? FontWeight.SemiBold : FontWeight.Normal);
            (block.TextWrapping, block.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            if (!isHead)
            {
                block.Use(TextBlock.ForegroundProperty, "Mat.Text");
            }

            if (columns[at].IsNumber)
            {
                block.HorizontalAlignment = HorizontalAlignment.Right;
            }
            else if (at == 0 && hasSeveral)
            {
                block.MaxWidth = 170;
            }

            return block;
        }

        var rows = new StackPanel();
        Grid.SetIsSharedSizeScope(rows, true);
        rows.Children.Add(new Border { Padding = new Thickness(18, 0, 18, 8), Child = Line(at => Cell(columns[at].Title, at, isHead: true), null) });
        foreach (var row in list.Rows.Take(MostRows))
        {
            var line = Line(at => Cell(row.Cells.ElementAtOrDefault(at) ?? "", at, isHead: false), row.Pill is { Length: > 0 } pill ? Pill(pill, row.PillTone) : null);
            rows.Children.Add(row.Href is { } href ? ButtonRow(line, string.Join(", ", row.Cells.Append(row.Pill).Where(text => !string.IsNullOrEmpty(text))), () => open(href), out _) : Row(line));
        }

        return rows;
    }

    private static Control Meters(MeterTile meter)
    {
        if (meter.Rows is not { Count: > 0 })
        {
            return Nothing();
        }

        var rows = new StackPanel();
        Grid.SetIsSharedSizeScope(rows, true);
        foreach (var row in meter.Rows.Take(MostRows))
        {
            var tone = NavViews.ToneOf(row.Tone);
            var bar = new ProgressBar { Maximum = row.Max > 0 ? (double)row.Max : 1, Value = row.Max > 0 ? (double)Math.Clamp(row.Value, 0, row.Max) : 0, Width = 110, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0) };
            bar.Themed("MatProgress").Use(ProgressBar.ForegroundProperty, tone == MatTone.Muted ? "Mat.Accent" : MatTones.Strong(tone));
            AutomationProperties.SetName(bar, $"{row.Title}: {row.Text}");
            var line = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(1, GridUnitType.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Value" } },
                Children = { Ui.Cell(TwoLines(row.Title, row.Sub), 0, 0), Ui.Cell(bar, 0, 1) },
            };
            var value = Ui.Colored(row.Text, tone == MatTone.Danger ? "Mat.DangerText" : "Mat.Text", weight: FontWeight.Medium);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            line.Children.Add(Ui.Cell(value, 0, 2));
            rows.Children.Add(Row(line));
        }

        return rows;
    }

    /// <summary>A title with a quieter line below it; both end in dots where the room ends (after <paramref name="mostLines"/> lines each), the tooltip has all of it.</summary>
    public static StackPanel TwoLines(string title, string? line, int mostLines = 1)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        foreach (var (text, block) in new[] { (title, Ui.Colored(title, "Mat.Text", weight: FontWeight.SemiBold)), (line, line is { Length: > 0 } ? Ui.Text(line, "MatText.Muted", weight: FontWeight.Normal) : null) })
        {
            if (block is not null)
            {
                (block.TextWrapping, block.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
                ToolTip.SetTip(block, text);
                words.Children.Add(block);
            }
        }

        if (mostLines > 1)
        {
            foreach (var block in words.Children.OfType<TextBlock>())
            {
                (block.TextWrapping, block.MaxLines) = (TextWrapping.Wrap, mostLines);
            }
        }

        return words;
    }

    private static Control Nothing() => Row(Ui.Text(T("Noch keine Einträge.", "No entries yet."), "MatText.Muted"));

    private static MatStatePill Pill(string text, TileTone tone) => new(text, tone switch
    {
        TileTone.Ok => "check-circle",
        TileTone.Warn or TileTone.Error => "alert",
        TileTone.Info or TileTone.Accent => "info",
        _ => "circle",
    }, NavViews.ToneOf(tone));
}
