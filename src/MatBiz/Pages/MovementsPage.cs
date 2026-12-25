using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MatBiz.Contracts.Stock;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>Every movement of the stock, to read: the journal is never changed, a mistake is booked the other way. The server has it, page by page; without the server the page says so.</summary>
internal sealed class MovementsPage : UserControl, ITakesFocus
{
    internal const int PageSize = 50;

    private readonly Guid? _item;
    private readonly ComboBox _kind;
    private readonly ComboBox _location = new() { MinWidth = 150 };
    private readonly ComboBox _period;
    private readonly InfoBar _note = new();
    private readonly FreshAnswer _answer;
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private int _pageNumber = 1;

    /// <param name="item">Only the movements of this item; null: of all of them.</param>
    public MovementsPage(Guid? item = null)
    {
        _item = item;
        Toolbar = new MatListToolbar(item is null ? T("Artikel oder Beleg suchen", "Search item or document") : T("Beleg suchen", "Search document"));
        _kind = Toolbar.AddChoice(T("Art", "Type"), [T("Alle Arten", "All types"), .. Kinds.Select(StockPages.NameOf)], 130);
        ChoiceBox.Set(_location, StockService.Locations().Select(location => new ChoiceEntry(location.Id.ToString("D"), location.Name)), null, T("Alle Lagerorte", "All locations"));
        Avalonia.Automation.AutomationProperties.SetName(_location, T("Lagerort", "Location"));
        ToolTip.SetTip(_location, T("Lagerort", "Location"));
        Toolbar.AddItem(_location);
        _period = Toolbar.AddChoice(T("Zeitraum", "Period"),
            [T("Alle Zeiträume", "All periods"), T("Letzte 30 Tage", "Last 30 days"), T("Dieser Monat", "This month"), T("Letzter Monat", "Last month"), T("Dieses Jahr", "This year"), T("Letztes Jahr", "Last year")], 150);
        Table = new MatTable<MovementDto>(T("Lagerjournal", "Stock journal")) { EmptyText = T("Wird geladen …", "Loading …") };
        Table.AddColumn(T("Datum", "Date"), "90", movement => BizCells.Date(movement.MovementDate))
            .AddColumn(T("Art", "Type"), "100", movement => MatTable.TextCell(StockPages.NameOf(movement.Kind)))
            .AddColumn(T("Artikel", "Item"), "2*", movement => MatTable.TwoLineCell(movement.ItemName, movement.ItemNumber))
            .AddColumn(T("Lagerort", "Location"), "*", movement => MatTable.TextCell(movement.LocationName, "Mat.TextMuted"))
            .AddColumn(T("Menge", "Quantity"), "84", movement => MatTable.NumberCell(StockPages.Signed(movement.Quantity), isStrong: true), alignRight: true)
            .AddColumn(T("Danach", "Afterwards"), "84", movement => BizCells.Quantity(movement.Balance), alignRight: true)
            .AddColumn(T("Bezug", "Reference"), "2*", movement => MatTable.TextCell(StockPages.ReferenceOf(movement) is { Length: > 0 } words ? words : "–", HasDocument(movement) ? null : "Mat.TextMuted"));
        Table.SelectionChanged += (_, _) => UpdateActions();
        Table.ItemActivated += (_, _) => OpenChosen();
        OpenButton.Click += (_, _) => OpenChosen();
        BackButton.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        Page = new MatPage(T("Lagerjournal", "Stock journal"), item is { } id && ItemService.Find(id) is { } known ? known.Name : T("Jede Buchung, unveränderlich.", "Every booking, unchangeable."));
        Page.SetToolbar(Toolbar);
        Page.Body = new DockPanel { Children = { Ui.Docked(_note, Dock.Top), Table } };
        Page.SetFooter(new MatActionBar { Children = { OpenButton, BackButton } }, Pager);
        Content = Page;
        _typing.Tick += (_, _) =>
        {
            _typing.Stop();
            Ask();
        };
        Toolbar.Changed += (_, _) => // nobody asks for every letter
        {
            _typing.Stop();
            _typing.Start();
        };
        _location.SelectionChanged += (_, _) => Ask();
        Pager.PageChanged += (_, index) =>
        {
            _pageNumber = index + 1;
            _answer!.Ask(isOther: true);
        };
        _answer = new FreshAnswer(this, LoadAsync);
        UpdateActions();
    }

    internal MatPage Page { get; }

    internal MatListToolbar Toolbar { get; }

    internal MatTable<MovementDto> Table { get; }

    internal MatPager Pager { get; } = new(hideWhenSingle: true);

    internal Button OpenButton { get; } = Ui.Button("external", T("Beleg öffnen", "Open document"));

    internal Button BackButton { get; } = Ui.Button("back", T("Zurück", "Back"));

    internal ComboBox KindChoice => _kind;

    internal ComboBox LocationChoice => _location;

    internal ComboBox PeriodChoice => _period;

    internal bool IsLoading => _answer.IsAsking || _typing.IsEnabled;

    /// <summary>What it says above the table (tests).</summary>
    internal string? Note => _note.IsVisible ? _note.Text : null;

    private static StockMovementKind[] Kinds => [StockMovementKind.Receipt, StockMovementKind.Issue, StockMovementKind.Transfer, StockMovementKind.Adjustment];

    public void TakeFocus(NavigationMethod method) => Table.FocusChosen(method);

    private void Ask()
    {
        _pageNumber = 1;
        _answer.Ask(isOther: true);
    }

    private void OpenChosen()
    {
        if (Table.SelectedItem is { } movement && HasDocument(movement))
        {
            Ui.MainOf(this)?.OpenRecord(movement.ReferenceType!, movement.ReferenceId!.Value);
        }
    }

    /// <summary>A transfer refers to the other location, which is no document.</summary>
    private static bool HasDocument(MovementDto movement) => movement is { ReferenceId: not null, ReferenceType: not null and not StockService.LocationType };

    private void UpdateActions() => OpenButton.IsEnabled = Table.SelectedItem is { } movement && HasDocument(movement);

    private async Task LoadAsync(CancellationToken ct)
    {
        var filter = new MovementFilter(Toolbar.SearchText, _kind.SelectedIndex > 0 ? Kinds[_kind.SelectedIndex - 1] : null, StockPages.LocationIn(_location), _item, (DocumentPeriod)Math.Max(0, _period.SelectedIndex), _pageNumber, PageSize);
        var answer = await StockService.MovementsAsync(filter, ct);
        ct.ThrowIfCancellationRequested();
        if (answer.State == AnswerState.Outdated)
        {
            return;
        }

        if (answer.Value is not { } page)
        {
            Table.SetItems([]);
            Table.EmptyText = T("Nichts zu zeigen", "Nothing to show");
            Pager.Show(0, 1, 0, PageSize);
            _note.Show(answer.State == AnswerState.Missing ? T("Dieser Server kennt das noch nicht.", "This server does not know this yet.") : T("Das Lagerjournal zeigt nur der Server.", "Only the server shows the stock journal."), InfoSeverity.Info);
            return;
        }

        if (page.IsCut)
        {
            _note.Show(T("Der Zeitraum hat sehr viele Buchungen. Wähle einen Artikel oder Lagerort dazu, um alle zu sehen.", "The period has very many bookings. Add an item or a location to see all of them."), InfoSeverity.Info);
        }
        else
        {
            _note.Hide();
        }

        Table.EmptyText = T("Keine Bewegungen", "No movements");
        Table.SetItems(page.Rows.Items, movement => movement.Id, selectFirst: false);
        Pager.Show(_pageNumber - 1, Math.Max(1, (page.Rows.Matching + PageSize - 1) / PageSize), page.Rows.Matching, PageSize);
        UpdateActions();
    }
}
