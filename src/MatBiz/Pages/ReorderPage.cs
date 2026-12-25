using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using MatBiz.Contracts.Purchasing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// What lies below its reorder level and is not on its way: each item with the supplier it would come from. What is ticked becomes orders, one draft for each supplier. The server works it out for this
/// moment; without it the page says so.
/// </summary>
internal sealed class ReorderPage : UserControl, ITakesFocus
{
    private readonly HashSet<Guid> _chosen = [];
    private readonly HashSet<Guid> _seen = [];
    private readonly InfoBar _note = new();
    private readonly TextBlock _sum = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap }.Themed("MatText.Muted");
    private readonly FreshAnswer _answer;
    private ReorderProposalDto? _proposal;
    private WriteAttempt _attempt = new();
    private bool _isBusy;

    public ReorderPage()
    {
        Table = new MatTable<ReorderLineDto>(T("Bestellvorschlag", "Reorder proposal")) { EmptyText = T("Wird geladen …", "Loading …") };
        Table.AddColumn("", "44", TickOf)
            .AddColumn(T("Artikel", "Item"), "2*", line => MatTable.TwoLineCell(line.ItemName, line.ItemNumber))
            .AddColumn(T("Verfügbar", "Available"), "90", line => StockPages.Available(line.Available), alignRight: true)
            .AddColumn(T("Meldebestand", "Reorder level"), "110", line => MatTable.NumberCell(line.ReorderLevel is { } level ? Formats.Quantity(level) : "–"), alignRight: true)
            .AddColumn(T("Unterwegs", "On its way"), "90", line => MatTable.NumberCell(line.Ordered + line.Drafted == 0 ? "–" : Formats.Quantity(line.Ordered + line.Drafted)), alignRight: true)
            .AddColumn(T("Bestellen", "To order"), "110", line => MatTable.NumberCell($"{Formats.Quantity(line.Quantity)} {line.Unit}".TrimEnd(), isStrong: true), alignRight: true)
            .AddColumn(T("Lieferant", "Supplier"), "*", line => MatTable.TwoLineCell(line.SupplierName ?? T("Ohne Lieferant", "No supplier"), line.LeadTimeDays is { } days ? days == 1 ? T("1 Tag", "1 day") : F("{0} Tage", "{0} days", days) : null))
            .AddColumn(T("Betrag", "Amount"), "100", line => MatTable.NumberCell(line.Amount is { } amount ? Formats.Money(amount, line.Currency) : "–"), alignRight: true);
        Table.ItemActivated += (_, line) => Toggle(line);
        Table.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && e.Source is not CheckBox && Table.SelectedItem is { } line)
            {
                e.Handled = true;
                Toggle(line);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        CreateButton.Click += async (_, _) => await CreateAsync();
        AllButton.Click += (_, _) => ToggleAll();
        BackButton.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        Page = new MatPage(T("Bestellvorschlag", "Reorder proposal"), T("Wähle, was du bestellen willst.", "Choose what you want to order.")) { Body = new DockPanel { Children = { Ui.Docked(_note, Dock.Top), Table } } };
        Page.SetFooter(new MatActionBar { Children = { CreateButton, AllButton, BackButton } }, _sum);
        Content = Page;
        _answer = new FreshAnswer(this, LoadAsync);
        Ui.WhileShown(this, () => SyncService.StatusChanged += OnStateChanged, () => SyncService.StatusChanged -= OnStateChanged, UpdateActions);
        UpdateActions();
    }

    internal MatPage Page { get; }

    internal MatTable<ReorderLineDto> Table { get; }

    internal Button CreateButton { get; } = Ui.Button("plus", T("Bestellungen anlegen", "Create orders"), "MatButton.Primary");

    /// <summary>Ticks every line, or none when all are ticked.</summary>
    internal Button AllButton { get; } = Ui.Button("list-checks", T("Alle oder keine", "All or none"));

    internal Button BackButton { get; } = Ui.Button("back", T("Zurück", "Back"));

    internal IReadOnlyCollection<Guid> Chosen => _chosen;

    internal string SumText => _sum.Text ?? "";

    /// <summary>What it says above the table (tests).</summary>
    internal string? Note => _note.IsVisible ? _note.Text : null;

    internal bool IsLoading => _answer.IsAsking || _isBusy;

    private IReadOnlyList<ReorderLineDto> Lines => _proposal?.Lines ?? [];

    public void TakeFocus(NavigationMethod method) => Table.FocusChosen(method);

    internal void Toggle(ReorderLineDto line)
    {
        if (line.SupplierId is null || _isBusy)
        {
            return; // nobody to order it from
        }

        if (!_chosen.Remove(line.ItemId))
        {
            _chosen.Add(line.ItemId);
        }

        ShowLines();
    }

    private void ToggleAll()
    {
        var all = Lines.Where(line => line.SupplierId is not null).Select(line => line.ItemId).ToList();
        var isNone = all.TrueForAll(_chosen.Contains);
        _chosen.Clear();
        _chosen.UnionWith(isNone ? [] : all);
        ShowLines();
    }

    private CheckBox TickOf(ReorderLineDto line)
    {
        var tick = new CheckBox { IsChecked = _chosen.Contains(line.ItemId), IsEnabled = line.SupplierId is not null, Focusable = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        AutomationProperties.SetName(tick, F("{0} bestellen", "Order {0}", line.ItemName));
        tick.IsCheckedChanged += (_, _) =>
        {
            if (tick.IsChecked != _chosen.Contains(line.ItemId))
            {
                Ui.Post(() => Toggle(line));
            }
        };
        return tick;
    }

    private void ShowLines()
    {
        Table.SetItems(Lines, line => line.ItemId);
        UpdateActions();
    }

    private void UpdateActions()
    {
        var chosen = Lines.Where(line => _chosen.Contains(line.ItemId)).ToList();
        CreateButton.IsEnabled = !_isBusy && chosen.Count > 0 && WriteAccess.Has(PurchasingService.WriteRight);
        AllButton.IsEnabled = !_isBusy && Lines.Any(line => line.SupplierId is not null);
        var suppliers = chosen.Select(line => line.SupplierId).Distinct().Count();
        var sums = chosen.Where(line => line.Amount is not null).GroupBy(line => line.Currency).Select(lines => Formats.Money(lines.Sum(line => line.Amount!.Value), lines.Key)).ToList();
        _sum.Text = chosen.Count == 0 ? "" : (chosen.Count == 1 ? T("1 Artikel", "1 item") : F("{0} Artikel", "{0} items", chosen.Count)) + ", " + (suppliers == 1 ? T("1 Lieferant", "1 supplier") : F("{0} Lieferanten", "{0} suppliers", suppliers))
            + (sums.Count == 0 ? "" : " · " + F("zusammen {0} netto", "{0} net in total", string.Join(" + ", sums)));
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var answer = await PurchasingService.ProposalAsync(ct);
        ct.ThrowIfCancellationRequested();
        switch (answer.State)
        {
            case AnswerState.Here:
                _proposal = answer.Value;
                _note.Hide();
                foreach (var line in Lines.Where(line => line.SupplierId is not null && _seen.Add(line.ItemId)))
                {
                    _chosen.Add(line.ItemId); // what is new begins with a tick, what somebody unticked stays so
                }

                _chosen.IntersectWith(Lines.Select(line => line.ItemId));
                Table.EmptyText = T("Kein Artikel braucht gerade Nachschub.", "No item needs restocking at the moment.");
                ShowLines();
                if (_proposal is { Covered: > 0 and var covered })
                {
                    _note.Show(covered == 1 ? T("1 Artikel ist schon bestellt oder steht in einem Entwurf.", "1 item is already ordered or in a draft.")
                        : F("{0} Artikel sind schon bestellt oder stehen in einem Entwurf.", "{0} items are already ordered or in a draft.", covered), InfoSeverity.Info);
                }

                break;
            case AnswerState.Outdated:
                break;
            default:
                Table.EmptyText = T("Nichts zu zeigen", "Nothing to show");
                _note.Show(answer.State == AnswerState.Missing ? T("Dieser Server kennt das noch nicht.", "This server does not know this yet.") : T("Den Vorschlag macht nur der Server.", "Only the server makes the proposal."), InfoSeverity.Info);
                Table.SetItems(Lines, line => line.ItemId);
                break;
        }

        UpdateActions();
    }

    private async Task CreateAsync()
    {
        if (_isBusy || _chosen.Count == 0)
        {
            return;
        }

        _isBusy = true;
        UpdateActions();
        ReorderResultDto? made = null;
        try
        {
            if (!await PageActions.RunAsync(Page, async () => made = await PurchasingService.CreateOrdersAsync([.. Lines.Where(line => _chosen.Contains(line.ItemId)).Select(line => line.ItemId)], _attempt), button: CreateButton))
            {
                return;
            }
        }
        finally
        {
            _isBusy = false;
            UpdateActions();
        }

        _attempt = new WriteAttempt();
        if (made is null)
        {
            return;
        }

        var words = made.Orders.Count switch
        {
            0 => T("Keine Bestellung angelegt.", "No order was made."),
            1 => T("Eine Bestellung ist als Entwurf angelegt.", "One order is there as a draft."),
            _ => F("{0} Bestellungen sind als Entwurf angelegt.", "{0} orders are there as drafts.", made.Orders.Count),
        };
        if (made.Covered.Count > 0)
        {
            words += " " + (made.Covered.Count == 1 ? T("1 Artikel war schon bestellt oder in einem Entwurf.", "1 item was already ordered or in a draft.") : F("{0} Artikel waren schon bestellt oder in einem Entwurf.", "{0} items were already ordered or in a draft.", made.Covered.Count));
        }

        var window = Ui.MainOf(this);
        if (made.Orders.Count == 0)
        {
            Page.Message.Show(words, MatInfoSeverity.Info);
            _answer.Ask();
            return;
        }

        window?.Show(DocumentKinds.PurchasesKey); // the drafts stand in the list, somebody looks at them and places them
        (window?.CurrentPage as DocumentListPage)?.Choose(made.Orders[0].OrderId);
        ReceiptParts.SayAt(window, words);
    }

    private void OnStateChanged(object? sender, EventArgs e) => Ui.Post(UpdateActions);
}
