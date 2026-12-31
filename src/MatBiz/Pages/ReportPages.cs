using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatBiz.Contracts.Reports;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Reports;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>What the two pages of the reports share.</summary>
internal static class ReportPages
{
    /// <summary>The page in the menu, before the main window is made.</summary>
    public static void Register() => PageRegistry.Register(ReportService.MenuKey, () => new ReportsPage());

    public static string NameOf(PeriodKind kind) => kind switch
    {
        PeriodKind.Week => T("Woche", "Week"),
        PeriodKind.Quarter => T("Quartal", "Quarter"),
        PeriodKind.Year => T("Jahr", "Year"),
        _ => T("Monat", "Month"),
    };

    public static string ThanBefore(PeriodKind kind) => kind switch
    {
        PeriodKind.Week => T("zur Vorwoche", "on last week"),
        PeriodKind.Month => T("zum Vormonat", "on last month"),
        PeriodKind.Quarter => T("zum Vorquartal", "on last quarter"),
        PeriodKind.Year => T("zum Vorjahr", "on last year"),
        _ => T("zum Zeitraum davor", "on the period before"),
    };

    /// <summary>What the figures do not contain; null when they are complete.</summary>
    public static string? Missing(int leftOut, bool isReading) => isReading
        ? T("Ältere Belege werden noch eingelesen.", "Older documents are still being read.")
        : leftOut switch
        {
            <= 0 => null,
            1 => T("1 Beleg in anderer Währung ist nicht enthalten.", "1 document in another currency is not included."),
            _ => F("{0} Belege in anderer Währung sind nicht enthalten.", "{0} documents in another currency are not included.", leftOut),
        };

    /// <summary>Without an answer: why, and nothing that looks like a figure.</summary>
    /// <param name="state">What came instead.</param>
    /// <param name="reason">Why the server refused it.</param>
    /// <param name="href">The page of the server that may help then.</param>
    public static Control Nothing(AnswerState state, string? reason, string href)
    {
        if (state == AnswerState.Refused)
        {
            var open = Ui.Button("external", T("Im Browser öffnen", "Open in the browser"));
            open.Click += (_, _) => PageWindow.Browse(ShellService.WebUrlOf(href));
            return new MatEmptyState("bar-chart", T("Keine Zahlen", "No figures"), reason ?? T("Das lässt sich nicht mehr berechnen.", "This cannot be worked out any more."), open);
        }

        return state == AnswerState.Missing
            ? new MatEmptyState("bar-chart", T("Keine Auswertungen", "No reports"), T("Dieser Server hat sie nicht oder nicht mehr.", "This server does not have them, or not any more."))
            : new MatEmptyState("bar-chart", T("Keine Verbindung", "No connection"), T("Auswertungen brauchen den Server.", "Reports need the server."));
    }

    /// <summary>
    /// What an address of the server stands for here. The reports open in the period it names (<c>?period=year&amp;day=…</c>); false when only the browser can show it: days from one to another.
    /// </summary>
    /// <param name="key">The entry of the menu the address belongs to.</param>
    /// <param name="href">The address.</param>
    /// <param name="page">The page of that period; null: the one of the entry.</param>
    public static bool TryOpen(string key, string href, out Control? page)
    {
        page = null;
        if (key != ReportService.MenuKey || href.Split('?', 2) is not [_, var query])
        {
            return true;
        }

        var values = query.Split('#')[0].Split('&').Select(part => part.Split('=', 2)).Where(part => part.Length == 2).ToLookup(part => part[0], part => Uri.UnescapeDataString(part[1]), StringComparer.OrdinalIgnoreCase);
        if (values["period"].FirstOrDefault() is not { Length: > 0 } period)
        {
            return true;
        }

        DateOnly? day = null;
        if (values["day"].FirstOrDefault() is { Length: > 0 } named)
        {
            if (!DateOnly.TryParseExact(named, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var known))
            {
                return false;
            }

            day = known;
        }

        if (ReportPeriods.ParseKind(period) is not { } kind || !ReportService.Kinds.Contains(kind))
        {
            return false;
        }

        page = new ReportsPage(kind, day);
        return true;
    }

    /// <summary>What lies below the head: it scrolls, with room at the edges for the ring of a focused card. Its content never changes, only the one of the control in it: other content begins at the top.</summary>
    public static ScrollViewer Sheet() => new() { Content = new ContentControl(), Margin = new Thickness(-4, -4, -16, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    /// <summary>Other cards in the same place: how far the person had scrolled stays, and the keyboard goes to the same button, chart or row of the new ones.</summary>
    public static void ShowOn(ScrollViewer sheet, Control content)
    {
        (content.Margin, content.VerticalAlignment) = (new Thickness(4, 4, 16, 8), VerticalAlignment.Top);
        var focused = sheet.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.IsFocused);
        var (method, kind, name) = (focused?.FocusWithin(), focused?.GetType(), focused is null ? null : AutomationProperties.GetName(focused));
        ((ContentControl)sheet.Content!).Content = content;
        if (method is { } how)
        {
            Dispatcher.UIThread.Post(() => sheet.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.GetType() == kind && control.Focusable && AutomationProperties.GetName(control) == name)?.Focus(how), DispatcherPriority.Loaded);
        }
    }
}

/// <summary>
/// "Auswertungen": the figures of a period, the revenue beside the year before as a chart and as a table, the best customers and items and the stored views. The server works everything out; views are
/// put together in the browser.
/// </summary>
internal sealed class ReportsPage : UserControl
{
    private readonly ListBox _kinds;
    private readonly FreshAnswer _answer;
    private readonly ScrollViewer _sheet = ReportPages.Sheet();
    private object? _company; // whose figures these are: another company never shows them
    private ReportOverview? _shown;
    private AnswerState? _state;
    private string? _reason; // why the server refused them
    private PeriodKind _kind = PeriodKind.Month;
    private DateOnly? _day; // null: the period of today
    private bool _isShowingKind;
    private bool _isTable;
    private bool _isGoing; // to another period: the arrows count from the one that is shown, so they wait for it
    private (Button Button, NavigationMethod How)? _unfocused; // the arrow that lost the keyboard while it was off

    /// <summary>The page in the period of a link.</summary>
    /// <param name="kind">The period.</param>
    /// <param name="day">A day in it; null: today.</param>
    public ReportsPage(PeriodKind kind, DateOnly? day)
        : this()
    {
        (_company, _kind, _day) = (Session.Client, kind, day);
        ShowKind();
    }

    public ReportsPage()
    {
        Page = new MatPage(T("Auswertungen", "Reports"));
        _kinds = ChoiceRow.Of(T("Zeitraum", "Period"), ReportService.Kinds, ReportPages.NameOf);
        ShowKind();
        _kinds.SelectionChanged += (_, _) =>
        {
            if (!_isShowingKind && (_kinds.SelectedItem as ListBoxItem)?.Tag is PeriodKind kind)
            {
                Go(kind, null);
            }
        };
        PreviousButton = Step("chevron-left", T("Zeitraum davor", "Period before"), period => period.From.AddDays(-1));
        NextButton = Step("chevron-right", T("Zeitraum danach", "Period after"), period => period.To.AddDays(1));
        Page.AddHeaderButton(PreviousButton);
        Page.AddHeaderButton(_kinds);
        Page.AddHeaderButton(NextButton);
        Content = Page;
        Ui.WhileShown(this, () => Session.Changed += OnChanged, () => Session.Changed -= OnChanged, Show); // before the question: its answer is there at once when nobody can be asked
        _answer = new FreshAnswer(this, LoadAsync);
    }

    internal MatPage Page { get; }

    internal ListBox PeriodSwitch => _kinds;

    internal Button PreviousButton { get; }

    internal Button NextButton { get; }

    /// <summary>The revenue over time; null before the first answer and for whoever may not see it.</summary>
    internal MatChart? Chart { get; private set; }

    /// <summary>The stored views, in their order.</summary>
    internal IReadOnlyList<Button> ViewButtons { get; private set; } = [];

    internal bool IsLoading => _answer.IsAsking;

    private Button Step(string icon, string name, Func<ReportPeriodDto, DateOnly> dayOf)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 18 }, IsEnabled = false }.Themed("MatButton.Icon");
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            if (_shown is { } shown && !_isGoing)
            {
                _unfocused = button.FocusWithin() is { } how ? (button, how) : null;
                Go(_kind, dayOf(shown.Summary.Period));
            }
        };
        return button;
    }

    private void Go(PeriodKind kind, DateOnly? day)
    {
        (_kind, _day, _isGoing) = (kind, day, true);
        ShowArrows();
        _answer.Ask(isOther: true);
    }

    private void ShowArrows()
    {
        PreviousButton.IsEnabled = NextButton.IsEnabled = _shown is not null && !_isGoing;
        if (PreviousButton.IsEnabled && _unfocused is { } last)
        {
            _unfocused = null;
            Ui.GiveFocusBack(last.Button, last.How);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (!ReferenceEquals(_company, Session.Client))
        {
            Show();
        }
    });

    private async Task LoadAsync(CancellationToken ct)
    {
        if (Session.Company is null)
        {
            return;
        }

        BeginCompany();
        var (kind, day) = (_kind, _day);
        try
        {
            Take(await ReportService.OverviewAsync(kind, day, ct), ct);
        }
        finally
        {
            if (!ct.IsCancellationRequested) // else the next question is on its way
            {
                _isGoing = false;
                ShowArrows();
            }
        }
    }

    private void Take(ServerAnswer<ReportOverview> answer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (answer.State == AnswerState.Outdated)
        {
            return;
        }

        var isSame = answer.State == _state && _shown is not null && ReportService.IsSame(_shown, answer.Value);
        (_state, _reason) = (answer.State, answer.Reason);
        if (answer.State == AnswerState.NotReached && _shown is { } last)
        {
            // the switch goes back to the period of the figures that stand here
            (_kind, _day) = (last.Summary.Period.Kind, last.Summary.Period.From);
            ShowKind();
            Page.Message.Show(T("Der Server antwortet nicht, das sind die letzten Zahlen.", "The server does not answer, these are the last figures."), MatInfoSeverity.Warning);
            return;
        }

        _shown = answer.Value;
        if (isSame)
        {
            if (!answer.Value!.IsIncomplete && ReportPages.Missing(answer.Value.Summary.LeftOut, answer.Value.Summary.Reading) is null)
            {
                Page.Message.Hide();
            }

            return; // the page stays as it is, with its focus
        }

        Show();
    }

    private void ShowKind()
    {
        _isShowingKind = true;
        _kinds.SelectedIndex = ReportService.Kinds.ToList().IndexOf(_kind);
        _isShowingKind = false;
    }

    /// <summary>Another company begins without the figures of the last one.</summary>
    private void BeginCompany()
    {
        if (!ReferenceEquals(_company, Session.Client))
        {
            (_company, _shown, _state, _kind, _day) = (Session.Client, null, null, PeriodKind.Month, null);
            ShowKind();
        }
    }

    private void Show()
    {
        BeginCompany();
        Page.Message.Hide();
        (Chart, ViewButtons) = (null, []);
        ShowArrows();
        Page.ShowTools(_shown is not null);
        if (_shown is not { } shown)
        {
            Page.Subtitle = null;
            Page.Body = _state is { } state ? ReportPages.Nothing(state, _reason, "/reports") : null;
            return;
        }

        var period = shown.Summary.Period;
        Page.Subtitle = period.Runs ? F("{0} · Vergleich bis zum selben Tag", "{0} · compared up to the same day", period.Name) : period.Name;
        if (shown.IsIncomplete)
        {
            Page.Message.Show(T("Ein Teil der Zahlen konnte nicht geladen werden.", "Some of the figures could not be loaded."), MatInfoSeverity.Warning);
        }
        else if (ReportPages.Missing(shown.Summary.LeftOut, shown.Summary.Reading) is { } missing)
        {
            Page.Message.Show(missing);
        }

        var content = new StackPanel { Spacing = MatTokens.Size.Space4 };
        var figures = new TileGrid(220, 4);
        var average = (shown.Summary.Figures ?? []).FirstOrDefault(figure => figure.Measure == ReportMeasures.Average);
        figures.Children.AddRange((shown.Summary.Figures ?? []).Where(figure => figure != average).Select(figure => Figure(figure, average, shown.Summary)));
        if (figures.Children.Count == 0)
        {
            content.Children.Add(new MatEmptyState("bar-chart", T("Keine Kennzahlen", "No figures"), T("Bitte einen Administrator um das Recht dafür.", "Ask an administrator for the right to see them.")));
        }
        else
        {
            content.Children.Add(figures);
        }

        if (shown.Revenue is { } revenue)
        {
            Chart = new MatChart(revenue.Title) { Data = ChartViews.DataOf(revenue), IsTable = _isTable, Margin = new Thickness(18, 0, 18, 12) };
            Chart.TableButton.Click += (_, _) => _isTable = Chart?.IsTable == true;
            content.Children.Add(HomeTiles.Card(revenue.Title, null, null, null, Chart));
        }

        var cards = new TileGrid(420, 2);
        if (shown.Contacts is { } contacts)
        {
            cards.Children.Add(Ranking(T("Beste Kunden", "Best customers"), contacts, ContactService.Type, shown.Summary.Currency));
        }

        if (shown.Items is { } items)
        {
            cards.Children.Add(Ranking(T("Beste Artikel", "Best items"), items, ItemService.Type, shown.Summary.Currency));
        }

        if (shown.Views is { } views)
        {
            cards.Children.Add(Views(views));
        }

        if (cards.Children.Count > 0)
        {
            content.Children.Add(cards);
        }

        ReportPages.ShowOn(_sheet, content);
        Page.Body = _sheet;
    }

    private static MatStatTile Figure(FigureDto figure, FigureDto? average, SummaryDto summary)
    {
        var tile = new MatStatTile(figure.Measure switch
        {
            ReportMeasures.Orders => "clipboard",
            ReportMeasures.Payments => "dollar",
            ReportMeasures.Expense => "export",
            ReportMeasures.Invoices => "file-text",
            _ => "chart-column",
        }, figure.Title);
        tile.Show(ChartViews.Text(figure.Value, summary.Currency, figure.IsCount));
        var below = new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        if (figure.IsCount)
        {
            string?[] words = [average?.Value is { } each ? $"Ø {ChartViews.Text(each, summary.Currency)}" : null, summary.CancelledInvoices > 0 ? F("{0} storniert", "{0} cancelled", summary.CancelledInvoices) : null];
            below.Children.AddRange(words.OfType<string>().Select(text => Ui.Text(text, "MatText.Muted")));
        }
        else
        {
            if (figure.LastYearChange is { } lastYear)
            {
                below.Children.Add(Change(lastYear, T("zum Vorjahr", "on last year"), figure.Measure));
            }

            if (summary.Period.Kind != PeriodKind.Year && figure.PreviousChange is { } previous)
            {
                below.Children.Add(Change(previous, ReportPages.ThanBefore(summary.Period.Kind), figure.Measure));
            }
        }

        if (below.Children.Count > 0)
        {
            ((Panel)tile.Child!).Children.Add(below);
        }

        return tile;
    }

    /// <summary>More is good and less is not, except for what is spent: that is neither.</summary>
    private static WrapPanel Change(decimal change, string than, string measure)
    {
        var tone = measure == ReportMeasures.Expense || change == 0 ? MatTone.Muted : change > 0 ? MatTone.Success : MatTone.Danger;
        return new WrapPanel
        {
            ItemSpacing = 8,
            Children = { new MatStatePill(ChartViews.Change(change), change == 0 ? "circle" : change > 0 ? "arrow-up" : "arrow-down", tone), Ui.Text(than, "MatText.Muted", weight: FontWeight.Normal) },
        };
    }

    private Border Ranking(string title, IReadOnlyList<RankingRowDto> rows, string type, string currency)
    {
        var list = new StackPanel();
        Grid.SetIsSharedSizeScope(list, true);
        foreach (var row in rows)
        {
            var line = Line(HomeTiles.TwoLines(row.Name, row.Number), Ui.Colored(ChartViews.Text(row.Amount, currency), "Mat.Text", weight: FontWeight.SemiBold), Ui.Text(ChartViews.Share(row.Share), "MatText.Muted", weight: FontWeight.Normal));
            list.Children.Add(HomeTiles.ButtonRow(line, $"{row.Name}, {ChartViews.Text(row.Amount, currency)}", () => Ui.MainOf(this)?.OpenRecord(type, row.Id), out _));
        }

        if (rows.Count == 0)
        {
            list.Children.Add(HomeTiles.Row(Ui.Text(T("In diesem Zeitraum gibt es keinen Umsatz.", "There is no revenue in this period."), "MatText.Muted")));
        }

        return HomeTiles.Card(title, null, null, null, list);
    }

    private static Grid Line(Control words, params TextBlock[] numbers)
    {
        var line = new Grid { ColumnDefinitions = { new ColumnDefinition(1, GridUnitType.Star) }, Children = { words } };
        for (var at = 0; at < numbers.Length; at++)
        {
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = $"Number{at}" });
            (numbers[at].HorizontalAlignment, numbers[at].VerticalAlignment, numbers[at].Margin) = (HorizontalAlignment.Right, VerticalAlignment.Center, new Thickness(16, 0, 0, 0));
            line.Children.Add(Ui.Cell(numbers[at], 0, at + 1));
        }

        return line;
    }

    private Border Views(IReadOnlyList<ViewDto> views)
    {
        var list = new StackPanel();
        var buttons = new List<Button>();
        foreach (var view in views)
        {
            list.Children.Add(HomeTiles.ButtonRow(HomeTiles.TwoLines(view.Name, view.Summary), view.Name, () => Ui.MainOf(this)?.Show(ReportService.MenuKey, new ReportViewPage(view)), out var button));
            buttons.Add(button);
        }

        if (views.Count == 0)
        {
            list.Children.Add(HomeTiles.Row(Ui.Text(T("Stelle dir im Browser eine eigene Ansicht zusammen.", "Put together a view of your own in the browser."), "MatText.Muted")));
        }

        ViewButtons = buttons;
        return HomeTiles.Card(T("Eigene Ansichten", "Your views"), null, T("Im Browser öffnen", "Open in the browser"), () => PageWindow.Browse(ShellService.WebUrlOf("/reports")), list);
    }
}

/// <summary>A row of the table of a view.</summary>
/// <param name="Data">What the server says.</param>
/// <param name="IsTotal">The sums.</param>
internal sealed record ReportRow(ReportRowDto Data, bool IsTotal);

/// <summary>What a stored view shows now: its chart and its table with the sums, as the server worked them out.</summary>
internal sealed class ReportViewPage : UserControl
{
    private readonly ViewDto _view;
    private const double LeastTable = 300; // six rows below the heading: in a low window the page scrolls instead

    private readonly FreshAnswer _answer;
    private readonly ScrollViewer _sheet = ReportPages.Sheet();
    private ReportResultDto? _shown;
    private Border? _card; // with the chart

    public ReportViewPage(ViewDto view)
    {
        _view = view;
        Page = new MatPage(view.Name, view.Summary);
        BackButton.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        Page.SetFooter(new MatActionBar { Children = { BackButton } });
        _sheet.SizeChanged += (_, _) => GiveTableRoom();
        Content = Page;
        _answer = new FreshAnswer(this, LoadAsync);
    }

    internal MatPage Page { get; }

    internal Button BackButton { get; } = Ui.Button("back", T("Zurück", "Back"));

    internal MatChart? Chart { get; private set; }

    /// <summary>Every column of the server; the sums are its last row.</summary>
    internal MatTable<ReportRow>? Table { get; private set; }

    internal bool IsLoading => _answer.IsAsking;

    private async Task LoadAsync(CancellationToken ct)
    {
        var answer = await ReportService.ResultAsync(_view.Id, ct);
        ct.ThrowIfCancellationRequested();
        if (answer.State == AnswerState.Outdated)
        {
            return;
        }

        if (answer.Value is { } result)
        {
            if (!ReportService.IsSame(_shown, result))
            {
                Show(result); // else the page stays as it is, with its focus
            }

            if (ReportPages.Missing(result.LeftOut, result.Reading) is { } missing)
            {
                Page.Message.Show(missing);
            }
            else
            {
                Page.Message.Hide();
            }
        }
        else if (Table is null || answer.State != AnswerState.NotReached)
        {
            Page.Message.Hide(); // it was about the figures that go
            Page.Subtitle = _view.Summary;
            (_shown, Chart, Table, Page.Body) = (null, null, null, ReportPages.Nothing(answer.State, answer.Reason, $"/reports/Views/Run?id={_view.Id:D}"));
        }
        else
        {
            Page.Message.Show(T("Der Server antwortet nicht, das sind die letzten Zahlen.", "The server does not answer, these are the last figures."), MatInfoSeverity.Warning);
        }
    }

    /// <summary>The figures of a view. Others in the same columns come into the same table and chart: the place, the chosen row and the keyboard stay.</summary>
    private void Show(ReportResultDto result)
    {
        var before = _shown;
        _shown = result;
        Page.Subtitle = $"{_view.Summary} · {result.Period.Name}";
        var columns = result.Columns ?? [];
        var total = result.Total;
        // a ring leaves out what is not above zero: then the sum is not the one of its parts
        var sum = total is null || (result.Rows ?? []).Any(row => row.Value < 0) ? null : ChartViews.Text(total.Value, result.Currency, result.IsCount);
        var data = result.Chart is { } chart ? ChartViews.DataOf(chart, columns.FirstOrDefault(column => column.Key == "name")?.Title, sum) : null;
        if (Table is null || before is null || !(before.Columns ?? []).SequenceEqual(columns) || CanDraw(data) != (Chart is not null))
        {
            Build(columns, data);
        }
        else if (Chart is not null)
        {
            Chart.Data = data;
        }

        Table!.SetItems([.. (result.Rows ?? []).Select(row => new ReportRow(row, false)), .. total is null ? Array.Empty<ReportRow>() : [new ReportRow(total, true)]], row => (row.Data.Name, row.IsTotal), selectFirst: false);
    }

    private bool CanDraw(MatChartData? data) => data is not null && new MatChart(_view.Name) { Data = data }.CanDraw;

    private void Build(IReadOnlyList<ReportColumnDto> columns, MatChartData? data)
    {
        Table = new MatTable<ReportRow>(_view.Name) { EmptyText = T("In diesem Zeitraum gibt es keine Werte.", "There are no values in this period.") };
        foreach (var column in columns)
        {
            var key = column.Key;
            Table.AddColumn(column.Title, key == "name" ? "2*" : "*", row => CellOf(row.Data, key, _shown!, row.IsTotal), alignRight: column.Numeric);
        }

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = MatTokens.Size.Space4 };
        (Chart, _card) = (null, null);
        if (CanDraw(data))
        {
            Chart = new MatChart(_view.Name) { Data = data, PlotHeight = 180, OffersTable = false }; // the whole table stands below
            _card = Ui.Card(Chart, new Thickness(18, 16, 18, 12));
            _card.SizeChanged += (_, _) => GiveTableRoom();
            body.Children.Add(_card);
        }

        body.Children.Add(Ui.Cell(Table, 1, 0));
        ReportPages.ShowOn(_sheet, body);
        Page.Body = _sheet;
        GiveTableRoom();
    }

    /// <summary>The table takes what the chart leaves, and never less than a few rows: then the page scrolls.</summary>
    private void GiveTableRoom()
    {
        if (_sheet.Content is ContentControl { Content: Grid body } && _sheet.Bounds.Height > 0)
        {
            var least = _card is null ? LeastTable : _card.Bounds.Height + body.RowSpacing + LeastTable;
            body.Height = Math.Max(_sheet.Bounds.Height - body.Margin.Top - body.Margin.Bottom, least);
        }
    }

    private static Control CellOf(ReportRowDto row, string key, ReportResultDto result, bool isTotal) => key switch
    {
        "name" => MatTable.TextCell(isTotal ? T("Summe", "Total") : row.Name, isStrong: isTotal),
        "value" => MatTable.NumberCell(ChartViews.Text(row.Value, result.Currency, result.IsCount), isTotal),
        "compared" => MatTable.NumberCell(ChartViews.Text(row.Compared, result.Currency, result.IsCount), isTotal),
        "change" => MatTable.NumberCell(ChartViews.Change(row.Change), isTotal),
        "share" => MatTable.NumberCell(ChartViews.Share(row.Share), isTotal),
        _ => MatTable.TextCell(""), // a column of a newer server
    };
}
