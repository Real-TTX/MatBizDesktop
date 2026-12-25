using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MatBiz.Contracts.Documents;
using MatBiz.Core.Business;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>A line of a document as its table shows it. <paramref name="Percent"/>: its rate, null for a text or when none is known.</summary>
internal sealed record LineRow(DocumentLineInput Line, int Position, decimal? Percent, decimal Amount)
{
    public Guid Id => Line.Id ?? Guid.Empty;

    public bool IsText => Line.Kind == DocumentLineKind.Text;
}

/// <summary>
/// The lines of a document, to read: nothing is typed in the table. Enter or a double click opens the page of a line, Alt with ↑ or ↓ moves it. The column of the rates goes when the document shows
/// none, and in a narrow window unit and discount stand below the quantity and the price.
/// </summary>
internal sealed class DocumentLines : UserControl
{

    private readonly ContentControl _place = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly MatActionBar _actions;
    private IReadOnlyList<LineRow> _rows = [];
    private bool _showsTax = true;
    private bool _isWide = true;
    private bool _canChange;
    private bool _canAdd;
    private bool _isShown;
    private string? _currency; // the one in the table
    private bool _isInLetters; // a currency without a sign ("12.345,67 CHF") takes more room

    public DocumentLines()
    {
        Table = Build();
        _actions = new MatActionBar { Margin = new Thickness(0, MatTokens.Size.Space3, 0, 0), Children = { NewButton, TextButton, OpenButton, UpButton, DownButton, RemoveButton } };
        MatActionBar.SetSeparated(RemoveButton, true);
        NewButton.Click += (_, _) => New?.Invoke(DocumentLineKind.Item);
        TextButton.Click += (_, _) => New?.Invoke(DocumentLineKind.Text);
        OpenButton.Click += (_, _) => OpenChosen();
        UpButton.Click += (_, _) => MoveChosen(-1);
        DownButton.Click += (_, _) => MoveChosen(1);
        RemoveButton.Click += (_, _) => RemoveChosen();
        foreach (var (button, text, key) in new[] { (UpButton, T("Nach oben", "Move up"), "↑"), (DownButton, T("Nach unten", "Move down"), "↓") })
        {
            AutomationProperties.SetName(button, text);
            ToolTip.SetTip(button, $"{text} (Alt+{key})");
        }

        ToolTip.SetTip(NewButton, $"{Ui.CommandKey.Name}+{T("Eingabe", "Enter")}");
        ToolTip.SetTip(RemoveButton, $"{Ui.CommandKey.Name}+{T("Entf", "Delete")}");
        Content = new StackPanel { Children = { _place, _actions } };
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 0 && IsWide(e.NewSize.Width) != _isWide)
            {
                _isWide = !_isWide;
                Ui.Post(Rebuild); // the page is just being laid out
            }
        };
        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>A new line is wanted.</summary>
    public Action<DocumentLineKind>? New { get; init; }

    /// <summary>The page of a line is wanted.</summary>
    public Action<LineRow>? Open { get; init; }

    /// <summary>A line goes to another place (−1: up, 1: down).</summary>
    public Action<LineRow, int>? Move { get; init; }

    public Action<LineRow>? Remove { get; init; }

    /// <summary>The currency of the document; null: the one of the company.</summary>
    public string? Currency { get; set; }

    /// <summary>The table; it is another one when the columns are others.</summary>
    internal MatTable<LineRow> Table { get; private set; }

    internal Button NewButton { get; } = Ui.Button("plus", T("Neue Position", "New line"));

    internal Button TextButton { get; } = Ui.Button("pilcrow", T("Neuer Text", "New text"));

    internal Button OpenButton { get; } = Ui.Button("edit", T("Bearbeiten", "Edit"));

    internal Button UpButton { get; } = IconButton("arrow-up");

    internal Button DownButton { get; } = IconButton("arrow-down");

    internal Button RemoveButton { get; } = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    internal bool ShowsTax => _showsTax;

    /// <summary>
    /// What the document has. The same as before draws nothing: a sync calls this every few seconds, and somebody may be reading further down. Other rows leave the page where it is scrolled to, but
    /// for a line that is chosen anew.
    /// </summary>
    /// <param name="rows">The lines.</param>
    /// <param name="showsTax">A rate stands on the document.</param>
    /// <param name="canChange">Lines can be moved, deleted and changed.</param>
    /// <param name="canAdd">Lines can be added.</param>
    /// <param name="chosen">The line to choose; null: the one from before.</param>
    public void Show(IReadOnlyList<LineRow> rows, bool showsTax, bool canChange, bool canAdd, Guid? chosen = null)
    {
        var (currency, before) = (Currency ?? Session.Company?.Currency, Table.SelectedItem?.Id);
        var isSameTable = showsTax == _showsTax && currency == _currency;
        if (_isShown && isSameTable && (canChange, canAdd) == (_canChange, _canAdd) && (chosen is null || chosen == before) && rows.SequenceEqual(_rows))
        {
            return;
        }

        var scroll = this.FindAncestorOfType<ScrollViewer>();
        var place = scroll?.Offset;
        (_rows, _canChange, _canAdd, _showsTax, _currency, _isShown) = (rows, canChange, canAdd, showsTax, currency, true);
        if (isSameTable)
        {
            Fill(Table, chosen);
        }
        else
        {
            _isInLetters = Formats.Money(0, currency).Any(char.IsLetter);
            _isWide = Bounds.Width > 0 ? IsWide(Bounds.Width) : _isWide;
            Table = Build(chosen ?? before);
        }

        if (scroll is not null && chosen is null)
        {
            UpdateLayout(); // the table has its new height, and the chosen row was brought into view
            scroll.Offset = place!.Value;
        }

        foreach (var button in new[] { UpButton, DownButton, RemoveButton })
        {
            button.IsVisible = canChange;
        }

        NewButton.IsVisible = TextButton.IsVisible = canAdd;
        OpenButton.Content = new MatIconLabel { Icon = canChange ? "edit" : "eye", Text = canChange ? T("Bearbeiten", "Edit") : T("Ansehen", "View") };
        Refresh();
    }

    /// <summary>The keyboard goes on at the chosen line, or at the button for the first one.</summary>
    public void TakeFocus(NavigationMethod method)
    {
        if (_rows.Count == 0 && _canAdd)
        {
            NewButton.Focus(method);
        }
        else
        {
            Table.FocusChosen(method);
        }
    }

    private static Button IconButton(string icon)
    {
        var button = Ui.Button(icon, "", "MatButton.Icon");
        button.Content = new MatIcon { Icon = icon, Size = 16 };
        return button;
    }

    /// <summary>From this width on every value has a column of its own.</summary>
    private bool IsWide(double width) => width >= (_isInLetters ? 700 : 660);

    private void Rebuild() => Table = Build(Table.SelectedItem?.Id);

    private MatTable<LineRow> Build(Guid? chosen = null)
    {
        var table = new MatTable<LineRow>(T("Positionen", "Lines")) { MinHeight = 120, EmptyText = T("Noch keine Positionen", "No lines yet") };
        table.AddColumn(T("Pos.", "No."), "30", row => MatTable.TextCell(row.Position.ToString(System.Globalization.CultureInfo.CurrentCulture), "Mat.TextMuted"));
        table.AddColumn(T("Artikel", "Item"), "*", row => MatTable.TwoLineCell(row.Line.Name ?? "", string.Join(" · ", new[] { row.Line.ItemNumber, FirstLine(row.Line.Description) }.Where(word => !string.IsNullOrWhiteSpace(word)))));
        var (priceWidth, amountWidth) = _isInLetters ? ("116", "120") : ("96", "104");
        if (_isWide)
        {
            table.AddColumn(T("Menge", "Quantity"), "62", row => Number(row, Formats.Quantity(row.Line.Quantity)), alignRight: true);
            table.AddColumn(T("Einheit", "Unit"), "80", row => MatTable.TextCell(row.IsText ? "" : row.Line.Unit ?? "", "Mat.TextMuted"));
            table.AddColumn(T("Einzelpreis", "Unit price"), priceWidth, row => Number(row, Price(row)), alignRight: true);
            table.AddColumn(T("Rabatt", "Discount"), "58", row => Number(row, row.Line.DiscountPercent == 0 ? "–" : Formats.Quantity(row.Line.DiscountPercent) + " %"), alignRight: true);
            if (_showsTax)
            {
                table.AddColumn(T("USt", "VAT"), "52", row => Number(row, row.Percent is { } percent ? Formats.Quantity(percent) + " %" : "–"), alignRight: true);
            }
        }
        else
        {
            table.AddColumn(T("Menge", "Quantity"), "74", row => Two(row, Formats.Quantity(row.Line.Quantity), row.Line.Unit), alignRight: true);
            table.AddColumn(T("Einzelpreis", "Unit price"), priceWidth, row => Two(row, Price(row), row.Line.DiscountPercent == 0 ? null : F("− {0} %", "− {0}%", Formats.Quantity(row.Line.DiscountPercent))), alignRight: true);
        }

        table.AddColumn(T("Gesamt", "Total"), amountWidth, row => row.IsText ? new Panel() : MatTable.NumberCell(Formats.Money(row.Amount, _currency), isStrong: true), alignRight: true);
        table.List.ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new StackPanel()); // the tab scrolls, not the table: a list that saves its rows would never come to rest there
        table.ItemActivated += (_, _) => OpenChosen();
        table.SelectionChanged += (_, _) => Refresh();
        _place.Content = table;
        Fill(table, chosen);
        return table;

        static Control Number(LineRow row, string text) => row.IsText ? new Panel() : MatTable.NumberCell(text);

        static Control Two(LineRow row, string text, string? below)
        {
            if (row.IsText)
            {
                return new Panel();
            }

            var cell = MatTable.TwoLineCell(text, below);
            foreach (var line in cell.Children)
            {
                line.HorizontalAlignment = HorizontalAlignment.Right;
            }

            return cell;
        }
    }

    private void Fill(MatTable<LineRow> table, Guid? chosen) => table.SetItems(_rows, row => row.Id, selectFirst: true, preferredKey: chosen);

    private string Price(LineRow row) => Formats.Money(row.Line.UnitPrice, _currency);

    private static string? FirstLine(string? text) => text?.Split('\n')[0].Trim();

    private void OpenChosen()
    {
        if (Table.SelectedItem is { } row)
        {
            Open?.Invoke(row);
        }
    }

    private void MoveChosen(int by)
    {
        if (_canChange && Table.SelectedItem is { } row && row.Position - 1 + by >= 0 && row.Position - 1 + by < _rows.Count)
        {
            Move?.Invoke(row, by);
        }
    }

    private void RemoveChosen()
    {
        if (_canChange && Table.SelectedItem is { } row)
        {
            Remove?.Invoke(row);
        }
    }

    private void Refresh()
    {
        var chosen = Table?.SelectedItem;
        OpenButton.IsEnabled = RemoveButton.IsEnabled = chosen is not null;
        UpButton.IsEnabled = chosen?.Position > 1;
        DownButton.IsEnabled = chosen?.Position < _rows.Count;
    }

    /// <summary>Before the list sees the arrows. A field has its own meaning for these keys, so they count in the table only.</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!Table.IsKeyboardFocusWithin)
        {
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
        {
            MoveChosen(e.Key == Key.Up ? -1 : 1);
        }
        else if (e.KeyModifiers == Ui.CommandKey.Modifier && (e.Key == Key.Delete || (OperatingSystem.IsMacOS() && e.Key == Key.Back)))
        {
            RemoveChosen();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }
}
