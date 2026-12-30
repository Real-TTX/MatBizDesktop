using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Documents;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatBiz.Domain.Tax;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// "Vergleichen": the draft of this computer and the document of the server beside each other, only to read, with what differs marked. Nothing is merged and nothing is overwritten: the person makes a
/// draft of its own of their version, or lets it go.
/// </summary>
internal sealed class DocumentComparePage : UserControl
{
    private readonly Guid _entry;
    private readonly (Guid? Connection, Guid? Company) _home = Here;
    private readonly string _company = Session.Company?.Name ?? "";
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly HoldWatch _holds;
    private OutboxEntry? _shown;
    private bool _isBusy;

    /// <param name="entry">The entry in conflict.</param>
    public DocumentComparePage(Guid entry)
    {
        _entry = entry;
        _holds = new HoldWatch(this, UpdateActions);
        Page = new MatPage(T("Vergleichen", "Compare")) { Body = new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        BackButton.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        NewButton.Themed("MatButton.Primary");
        NewButton.Click += async (_, _) => await RunAsync(NewButton, async entry =>
        {
            OutboxViews.DemandNotTypedIn(entry, _holds);
            if (await Outbox.CreateAsNewAsync(entry.Id) is { } made)
            {
                Leave()?.OpenRecord(entry.Kind, made);
            }
        });
        DiscardButton.Click += async (_, _) => await RunAsync(DiscardButton, async entry =>
        {
            OutboxViews.DemandNotTypedIn(entry, _holds);
            if (await OutboxViews.DiscardAsync(Ui.WindowOf(this), entry, _holds))
            {
                Leave();
            }
        });
        MatActionBar.SetSeparated(DiscardButton, true);
        Page.SetFooter(new MatActionBar { Children = { NewButton, BackButton, DiscardButton } });
        Content = Page;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
        Refresh();
    }

    internal MatPage Page { get; }

    internal Button NewButton { get; } = OutboxViews.NewButton();

    internal Button BackButton { get; } = Ui.Button("back", T("Zurück", "Back"));

    internal Button DiscardButton { get; } = Ui.Button("trash", T("Verwerfen", "Discard"), "MatButton.Danger");

    /// <summary>What stands there: each row with both sides (tests).</summary>
    internal IReadOnlyList<CompareRow> Rows { get; private set; } = [];

    internal bool IsLoading => _isBusy;

    private static (Guid? Connection, Guid? Company) Here => (Session.ConnectionId, Session.Company?.Id);

    private void Subscribe()
    {
        Outbox.Changed += OnChanged;
        Session.Changed += OnChanged;
        SyncService.StatusChanged += OnChanged;
    }

    private void Unsubscribe()
    {
        Outbox.Changed -= OnChanged;
        Session.Changed -= OnChanged;
        SyncService.StatusChanged -= OnChanged;
    }

    /// <summary>The page is no place to come back to once its entry is decided.</summary>
    private PageWindow? Leave()
    {
        var window = Ui.MainOf(this);
        if (window?.CurrentPage == this)
        {
            window.GoBack();
        }

        return window;
    }

    private async Task RunAsync(Button button, Func<OutboxEntry, Task> action)
    {
        if (_isBusy || Outbox.Find(_entry) is not { } entry)
        {
            return;
        }

        _isBusy = true;
        UpdateActions();
        try
        {
            await PageActions.RunAsync(Page, () => action(entry), button: button);
        }
        finally
        {
            _isBusy = false;
            UpdateActions();
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void UpdateActions() => NewButton.IsEnabled = DiscardButton.IsEnabled = !_isBusy && _shown is not null;

    private void Refresh()
    {
        if (!Outbox.IsOf(_home.Connection, _home.Company))
        {
            // the words of one company never stand under the name of another; opened again, the page fills itself
            _shown = null;
            Page.Subtitle = null;
            Rows = [];
            _body.Content = Here == _home ? null
                : Session.Company is null ? new MatEmptyState("columns", T("Nicht angemeldet", "Not signed in"), T("Melde dich unter „Verbindungen“ neu an.", "Sign in again under “Connections”."))
                : new MatEmptyState("columns", F("Das gehört zu {0}", "This belongs to {0}", _company), T("Wechsle zum Vergleichen dorthin.", "Switch there to compare."));
            UpdateActions();
            return;
        }

        var entry = Outbox.Find(_entry) is { State: OutboxState.Conflict } known ? known : null;
        if (entry is not null && entry == _shown)
        {
            return;
        }

        _shown = entry;
        if (entry is null || Outbox.DocumentOf(entry) is not { } mine)
        {
            Page.Subtitle = null;
            Rows = [];
            _body.Content = new MatEmptyState("check-circle", T("Hier gibt es nichts mehr zu vergleichen", "There is nothing left to compare here"), T("Der Entwurf ist verworfen oder schon übertragen.", "The draft is discarded or transferred already."));
        }
        else
        {
            var type = DocumentKinds.Of(entry.Kind);
            Page.Subtitle = $"{type.Name()} · {OutboxViews.NameOf(entry)} · {OutboxViews.ReasonOf(entry)}";
            var theirs = Outbox.ServerDocumentOf(entry);
            if (theirs is not null && DocumentService.Find(entry.RecordId, entry.Kind) is { } newer && newer.Revision > theirs.Revision)
            {
                theirs = newer; // it went on being changed
            }

            Rows = RowsOf(entry, type, mine, theirs);
            _body.Content = Draw(entry, Rows, theirs is not null);
        }

        UpdateActions();
    }

    /// <summary>
    /// Head, lines and sums. A line is the same one when it has the same id; one that only one side has faces an empty place. What the words of the person leave to the server is no difference. Whatever
    /// differs is named: a field without a row of its own in the last row of the head.
    /// </summary>
    private static List<CompareRow> RowsOf(OutboxEntry entry, DocumentTypeInfo type, DocumentDto mine, DocumentDto? theirs)
    {
        var rows = new List<CompareRow>();
        var input = DocumentService.InputOf(mine);
        var section = T("Kopf", "Head");
        void Add(string label, Func<DocumentDto, string?> words, bool isNumber = false)
        {
            var (here, there) = (words(mine) ?? "", theirs is null ? "" : words(theirs) ?? "");
            if (here.Length > 0 || there.Length > 0)
            {
                rows.Add(new CompareRow(section, label, here, there, theirs is not null && here != there, isNumber));
            }
        }

        void AddOpen(string label, bool isOpen, Func<DocumentDto, string?> words)
        {
            if (isOpen)
            {
                rows.Add(new CompareRow(section, label, T("Entscheidet der Server", "The server decides"), theirs is null ? "" : words(theirs) ?? "", IsDifferent: false, IsNumber: false));
            }
            else
            {
                Add(label, words);
            }
        }

        Add(type.PartnerName, document => document.Contact?.Name);
        Add(T("Betreff", "Subject"), document => document.Subject);
        Add(T("Belegdatum", "Document date"), document => Formats.Date(document.DocumentDate));
        Add(T("Fällig am", "Due on"), document => type.HasDueDate ? Formats.Date(document.DueDate) : null);
        Add(T("Gültig bis", "Valid until"), document => type.HasValidUntil ? Formats.Date(document.ValidUntil) : null);
        Add(T("Lieferung bis", "Delivery by"), document => DocumentService.DeliveryDateOf(type.Type, document.Fields) is { } day ? Formats.Date(day) : null);
        Add(T("Leistung", "Supplied"), document => type.HasSupplyDate ? string.Join(" – ", new[] { document.SupplyDate, document.SupplyDateTo }.Where(day => day is not null).Select(day => Formats.Date(day))) : null);
        Add(T("Bestellnummer", "Order number"), document => document.Reference);
        Add(T("Rechnungsanschrift", "Billing address"), document => AddressOf(document.BillingAddress));
        Add(T("Lieferanschrift", "Delivery address"), document => AddressOf(document.ShippingAddress));
        AddOpen(T("Steuerfall", "Tax case"), input.TaxCase is null, document => CaseName(document.TaxCase, type.IsPurchase));
        Add(T("Grund der Befreiung", "Reason for the exemption"), document => document.ExemptionReason);
        if (type.HasEInvoice)
        {
            AddOpen(T("E-Rechnung", "E-invoice"), input.EInvoiceFormat is null, document => document.EInvoiceFormat == EInvoiceFormat.None ? T("Keine", "None") : DocumentParts.NameOf(document.EInvoiceFormat));
            AddOpen(T("Leitweg-ID", "Buyer reference"), string.IsNullOrWhiteSpace(mine.BuyerReference) && theirs?.BuyerReference is { Length: > 0 } its && its == mine.Contact?.BuyerReference, document => document.BuyerReference);
        }

        Add(T("Zahlungsziel", "Payment term"), document => document.PaymentTermDays == 1 ? T("1 Tag", "1 day") : F("{0} Tage", "{0} days", document.PaymentTermDays));
        Add(T("Skonto", "Cash discount"), document => document.CashDiscountPercent == 0 ? null : F("{0} % in {1} Tagen", "{0}% within {1} days", Formats.Quantity(document.CashDiscountPercent), document.CashDiscountDays));
        Add(T("Rabatt", "Discount"), document => document.DiscountPercent is { } percent and not 0 ? $"{Formats.Quantity(percent)} %" : document.DiscountAmount is { } amount and not 0 ? Formats.Money(amount, document.Currency) : null);
        Add(T("Bezeichnung des Rabatts", "Name of the discount"), document => document.DiscountLabel);
        Add(T("Preise", "Prices"), document => document.PriceMode == PriceMode.Gross ? T("brutto", "gross") : T("netto", "net"));
        Add(T("Einleitung", "Introduction"), document => document.IntroText);
        Add(T("Bemerkung", "Note"), document => document.ClosingText);

        var headRows = rows.Count;
        section = T("Positionen", "Lines");
        var others = theirs?.Lines ?? [];
        foreach (var id in mine.Lines.Concat(others).Select(line => line.Id).Distinct())
        {
            var place = mine.Lines.Concat(others).First(line => line.Id == id).Position;
            Add(F("Position {0}", "Line {0}", place), document => document.Lines.FirstOrDefault(line => line.Id == id) is { } line ? WordsOf(line, document.Currency, type.IsPurchase) : null);
        }

        // the order of the lines both have: one that is new or gone moves the others, and that is no change of theirs
        var both = mine.Lines.Select(line => line.Id).Intersect(others.Select(line => line.Id)).ToHashSet();
        if (!mine.Lines.Where(line => both.Contains(line.Id)).Select(line => line.Id).SequenceEqual(others.Where(line => both.Contains(line.Id)).Select(line => line.Id)))
        {
            Add(T("Reihenfolge", "Order"), document => string.Join('\n', document.Lines.Where(line => both.Contains(line.Id)).Select((line, index) => $"{index + 1}. {line.Name}")));
        }

        section = T("Summen", "Sums");
        Add(T("Netto", "Net"), document => Formats.Money(document.Totals.Net, document.Currency), isNumber: true);
        Add(T("Umsatzsteuer", "VAT"), document => Formats.Money(document.Totals.Tax, document.Currency), isNumber: true);
        Add(T("Brutto", "Gross"), document => Formats.Money(document.Totals.Gross, document.Currency), isNumber: true);
        if (theirs is not null && rows.All(row => !row.IsDifferent) && !Outbox.SaysTheSame(entry, theirs))
        {
            rows.Insert(headRows, new CompareRow(T("Kopf", "Head"), T("Weitere Angaben", "Other details"), T("Weichen ab", "Differ"), "", IsDifferent: true, IsNumber: false));
        }

        return rows;
    }

    private static string? CaseName(string? key, bool isPurchase, bool isLine = false) => string.IsNullOrWhiteSpace(key) ? null
        : DocumentService.TaxCases(key, isLine, isPurchase).Where(known => known.Key == key).Select(known => known.Name).FirstOrDefault() ?? key;

    private static string? AddressOf(DocumentAddressDto? address) => address is null ? null
        : string.Join(", ", new[] { address.Name, address.NameLine2, address.Street, $"{address.PostalCode} {address.City}".Trim(), address.Country }.Where(word => !string.IsNullOrWhiteSpace(word)));

    private static string WordsOf(DocumentLineDto line, string currency, bool isPurchase)
    {
        var words = new[] { line.Name, line.Description }.Where(word => !string.IsNullOrWhiteSpace(word));
        if (line.Kind == DocumentLineKind.Text)
        {
            return string.Join('\n', words);
        }

        var price = $"{Formats.Quantity(line.Quantity)} {line.Unit}".TrimEnd() + $" × {Formats.Money(line.UnitPrice, currency)}" + (line.DiscountPercent == 0 ? "" : $" − {Formats.Quantity(line.DiscountPercent)} %") + $" = {Formats.Money(line.Amount, currency)}";
        var rate = line.RateClass is { Length: > 0 } key && key != TaxRateClasses.Standard ? ItemService.RateClasses(key).First(known => known.Key == key).Name : null;
        return string.Join('\n', [.. words, price, .. new[] { CaseName(line.OwnTaxCase, isPurchase, isLine: true), rate }.OfType<string>()]);
    }

    private static Border Draw(OutboxEntry entry, IReadOnlyList<CompareRow> rows, bool isThere)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,*") };
        void Place(Control control, int column, int span = 1)
        {
            Grid.SetRow(control, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(control, column);
            Grid.SetColumnSpan(control, span);
            grid.Children.Add(control);
        }

        void Next() => grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        Next();
        Place(Heading(T("Auf diesem Computer", "On this computer"), Formats.When(entry.ChangedAt)), 1);
        Place(Heading(T("Am Server", "At the server"), isThere ? T("bleibt unverändert", "stays unchanged") : T("gelöscht", "deleted")), 2);
        string? section = null;
        foreach (var row in rows)
        {
            if (row.Section != section)
            {
                section = row.Section;
                Next();
                var title = Ui.Text(section, weight: FontWeight.SemiBold);
                title.Margin = new Thickness(0, 16, 0, 6);
                Place(title, 0, 3);
            }

            Next();
            if (row.IsDifferent)
            {
                Place(new Border { CornerRadius = new CornerRadius(4) }.Use(Border.BackgroundProperty, "Mat.WarningBg"), 0, 3);
            }

            var label = Ui.Text(row.Label, "MatText.Muted");
            (label.Margin, label.VerticalAlignment, label.MaxWidth) = (new Thickness(8, 6, 16, 6), VerticalAlignment.Top, 140);
            label.TextWrapping = TextWrapping.Wrap;
            Place(label, 0);
            Place(Side(row.Mine, row), 1);
            Place(Side(row.Theirs, row), 2);
        }

        return Ui.Card(grid, new Thickness(20, 16));
    }

    private static StackPanel Heading(string title, string below) => new() { Margin = new Thickness(8, 0, 16, 0), Children = { Ui.Text(title, weight: FontWeight.SemiBold), Ui.Text(below, "MatText.Muted") } };

    private static SelectableTextBlock Side(string words, CompareRow row) => new()
    {
        Text = words.Length > 0 ? words : "–", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 16, 6), FontWeight = row.IsDifferent ? FontWeight.SemiBold : FontWeight.Normal,
        HorizontalAlignment = row.IsNumber ? HorizontalAlignment.Right : HorizontalAlignment.Left,
    };
}

/// <summary>A row of the comparison.</summary>
/// <param name="Section">Head, lines or sums.</param>
/// <param name="Label">What it is about.</param>
/// <param name="Mine">The words of this computer.</param>
/// <param name="Theirs">The words of the server.</param>
/// <param name="IsDifferent">They differ.</param>
/// <param name="IsNumber">An amount, which stands at the right.</param>
internal sealed record CompareRow(string Section, string Label, string Mine, string Theirs, bool IsDifferent, bool IsNumber);
