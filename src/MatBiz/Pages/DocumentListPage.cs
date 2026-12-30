using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using MatBiz.Contracts.Invoicing;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;
using MatBiz.Platform;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// The list of a type of documents, the same for quotes, orders and invoices (<see cref="DocumentTypeInfo"/> says what differs), with the chosen one beside it in a wide window. A narrow window has the
/// list alone, and the document opens on its own page.
/// </summary>
internal sealed class DocumentListPage : UserControl, ITakesFocus, IListsRecords
{
    /// <summary>From this width of the window on the details stand beside the list.</summary>
    internal const double WindowForDetail = 1180;

    private readonly string _key;
    private readonly IReadOnlyList<DocumentTypeInfo> _types;
    private readonly IReadOnlyList<DocumentChoice> _choices;
    private readonly ComboBox _choice;
    private readonly ComboBox _period;
    private readonly ComboBox _order;
    private readonly MatMasterDetail _split;
    private readonly DocumentDetail _detail;
    private bool _isQueued;
    private bool _isBusy;

    /// <param name="key">The entry of the menu.</param>
    public DocumentListPage(string key)
    {
        (_key, _types, _choices) = (key, DocumentKinds.ListedAt(key), DocumentService.ChoicesOf(key));
        List = new MatEntryList<InvoiceListItem>(Type.SearchPrompt(), Type.Plural(), () => DocumentService.List(_key), DocumentService.Matches, row => row.Id);
        _choice = List.Toolbar.AddChoice(T("Zustand", "State"), [T("Alle Zustände", "All states"), .. _choices.Select(choice => choice.Name)], 140);
        _period = List.Toolbar.AddChoice(T("Zeitraum", "Period"),
            [T("Alle Zeiträume", "All periods"), T("Letzte 30 Tage", "Last 30 days"), T("Dieser Monat", "This month"), T("Letzter Monat", "Last month"), T("Dieses Jahr", "This year"), T("Letztes Jahr", "Last year")], 140);
        _order = List.Toolbar.AddChoice(T("Sortierung", "Sort"), !Type.HasPrices ? [T("Neueste zuerst", "Newest first"), T("Nummer", "Number")]
            : [T("Neueste zuerst", "Newest first"), T("Nummer", "Number"), Type.HasValidUntil ? T("Gültigkeit", "Validity") : T("Fälligkeit", "Due date"), T("Betrag", "Amount")], 140);
        List.Toolbar.SearchBox.Width = 216; // with the details beside it the row has just enough room for all four
        List.Arrange = rows => DocumentService.Arrange(rows, _key, Filter);
        List.Table
            .AddColumn(T("Nummer", "Number"), "21*", NumberCell)
            .AddColumn(Type.PartnerName, "22*", row => MatTable.TextCell(row.ContactName ?? "–", isStrong: true))
            .AddColumn(T("Datum", "Date"), "84", row => BizCells.Date(row.DocumentDate));
        if (Type.HasPrices)
        {
            List.Table.AddColumn(T("Brutto", "Gross"), "100", row => MatTable.NumberCell(Formats.Money(row.GrossTotal, row.Currency), isStrong: true), alignRight: true);
        }

        List.Table.AddColumn(T("Status", "Status"), "166", row => BizCells.InCell(DocumentParts.Pill(DocumentService.LookOf(row))));
        List.Table.ItemActivated += (_, _) => OpenChosen();
        List.Table.SelectionChanged += (_, _) => OnChosen();
        NewWindow.OfferFor(this, List.Table, SubjectOf);

        Page = new MatPage(Type.Plural());
        NewButton = Ui.Button("plus", Type.NewText?.Invoke() ?? "", "MatButton.Primary");
        NewButton.IsVisible = Type.NewText is not null;
        NewButton.Click += (_, _) => DocumentPages.OpenNew(this, Type.Type);
        PdfButton.Click += async (_, _) => await WithChosenAsync(PdfButton, row => DocumentPages.OpenPdfAsync(row.Id));
        PrintButton.Click += async (_, _) => await PrintChosenAsync();
        KeyDown += (_, e) =>
        {
            if (!e.Handled && e.Key == Key.P && e.KeyModifiers == Ui.CommandKey.Modifier && PrintButton.IsEffectivelyEnabled)
            {
                e.Handled = true;
                _ = PrintChosenAsync();
            }
        };
        ToolTip.SetTip(PrintButton, Shortcuts.Name("P"));
        PrintButton.IsVisible = Printing.CanPrint(Type.Type);
        ReceiveButton.IsVisible = Type.IsPurchase;
        ReceiveButton.Click += (_, _) =>
        {
            if (List.Table.SelectedItem is { } row)
            {
                Ui.MainOf(this)?.Show(_key, new ReceiptForm(row.Id));
            }
        };
        ProposalButton.Click += (_, _) => Ui.MainOf(this)?.Show(_key, new ReorderPage());
        SendButton.Click += (_, _) => DocumentPages.Send(List.Table.SelectedItem);
        DetailButton.Click += (_, _) => _split!.IsDetailOpen = true;
        Page.AddHeaderButton(DetailButton);
        Page.AddHeaderButton(ProposalButton);
        Note = new OfflineNote(Type.WriteRight, offline: () => SyncService.CanSaveDraft(Type.Type) ? OfflineNote.DraftsWait : null);
        Page.SetToolbar(List.Toolbar);
        Page.Body = new DockPanel { Children = { Ui.Docked(Note, Dock.Top), List.Table } };
        Page.SetFooter(new MatActionBar { Children = { NewButton, ReceiveButton, PdfButton, PrintButton, SendButton } }, List.Pager);

        _detail = new DocumentDetail((type, id) => Ui.MainOf(this)?.OpenRecord(type, id), row => DocumentPages.Open(this, row, isPreview: true));
        _split = new MatMasterDetail { Master = Page, Detail = _detail, DetailWidth = 340, MinWidthForDetail = WindowForDetail - MatNav.OpenWidth };
        _detail.Pane.CloseRequested += (_, _) => _split.IsDetailOpen = false; // the pane lies in the control that asks: the split does not see it itself
        _split.DetailOpenChanged += (_, _) => ShowDetail();
        _split.PropertyChanged += (_, change) =>
        {
            if (change.Property == MatMasterDetail.IsDetailAvailableProperty)
            {
                Ui.Post(ShowDetail); // the window is just being laid out
            }
        };
        Content = _split;
        if (Type.IsPurchase)
        {
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = CanTakeFiles && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
            AddHandler(DragDrop.DropEvent, async (_, e) => await TakeFilesAsync([.. (e.DataTransfer.TryGetFiles() ?? []).Select(file => file.TryGetLocalPath()).OfType<string>()]));
        }

        if (_types.Any(type => type.HasDueDate))
        {
            _period.SelectedIndex = (int)DocumentPeriod.Last30Days;
        }

        // whoever asks for what is open or overdue wants all of it, not what is from this month
        _choice.SelectionChanged += (_, _) => _period.SelectedIndex = _choice.SelectedIndex > 0 ? (int)DocumentPeriod.All : _period.SelectedIndex;
        List.Toolbar.Changed += (_, _) => ShowSummary();
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    internal MatPage Page { get; }

    internal MatEntryList<InvoiceListItem> List { get; }

    internal OfflineNote Note { get; }

    internal Button NewButton { get; }

    /// <summary>The goods of the chosen order are here.</summary>
    internal Button ReceiveButton { get; } = Ui.Button("download", T("Wareneingang", "Goods receipt"));

    internal Button ProposalButton { get; } = Ui.Button("list-checks", T("Bestellvorschlag", "Reorder proposal"));

    internal Button PdfButton { get; } = Ui.Button("folder-open", T("PDF öffnen", "Open PDF"));

    internal Button PrintButton { get; } = Ui.Button("print", T("Drucken", "Print"));

    internal Button SendButton { get; } = Ui.Button("mail", T("Senden", "Send"));

    /// <summary>Brings the details back after they were closed.</summary>
    internal Button DetailButton { get; } = Ui.Button("eye", T("Details zeigen", "Show details"));

    internal MatMasterDetail Split => _split;

    internal DocumentDetail Detail => _detail;

    internal ComboBox StateChoice => _choice;

    internal ComboBox PeriodChoice => _period;

    internal ComboBox OrderChoice => _order;

    internal bool IsLoading => _isBusy || _detail.IsLoading;

    internal DocumentFilter Filter => new(List.Toolbar.SearchText, _choice.SelectedIndex > 0 ? _choices[_choice.SelectedIndex - 1].Key : null, (DocumentPeriod)Math.Max(0, _period.SelectedIndex), null,
        (DocumentOrder)Math.Max(0, _order.SelectedIndex));

    private DocumentTypeInfo Type => _types[0];

    public PageSubject? ChosenWithKeyboard => NewWindow.ChosenWithKeyboard(List.Table, SubjectOf);

    private static PageSubject SubjectOf(InvoiceListItem row) => new(row.TypeId, row.Id);

    /// <summary>The keyboard goes on at the chosen row.</summary>
    public void TakeFocus(NavigationMethod method) => List.Table.FocusChosen(method);

    /// <summary>The row that is chosen when the list is seen again: the document a form saved.</summary>
    internal void Choose(Guid id) => List.ChosenKey = id;

    /// <summary>The name of a draft that waits is a moment: its time stands before the subject, for the column is narrow.</summary>
    private Control NumberCell(InvoiceListItem row) => DocumentService.NumberOf(row).Split(", ", 2) is [var day, var time] && row.Number is null
        ? MatTable.TwoLineCell(day, Below(row) is { Length: > 0 } below ? $"{time} · {below}" : time) : MatTable.TwoLineCell(DocumentService.NumberOf(row), Below(row));

    /// <summary>The subject; a document that is none of the list's own type says what it is.</summary>
    private string Below(InvoiceListItem row) =>
        string.Join(" · ", new[] { row.TypeId == Type.Type ? null : DocumentService.NameOf(row.TypeId, row.Kind), row.Subject }.Where(word => !string.IsNullOrWhiteSpace(word)));

    private void OpenChosen()
    {
        if (List.Table.SelectedItem is { } row)
        {
            DocumentPages.Open(this, row);
        }
    }

    private static bool CanTakeFiles => InboxFolderService.IsOffered && InboxFolderService.IsAllowed && SyncService.CanWrite;

    /// <summary>Invoices of suppliers dropped onto the page become drafts, as those of the incoming folder do; the files stay where they are.</summary>
    internal async Task TakeFilesAsync(IReadOnlyList<string> paths)
    {
        if (_isBusy || paths.Count == 0 || !Type.IsPurchase)
        {
            return;
        }

        _isBusy = true;
        UpdateActions();
        try
        {
            Page.Message.Show(T("Wird hochgeladen …", "Uploading …"), MatInfoSeverity.Info);
            var (client, company) = (Session.Client, Session.Company?.Name);
            var report = await InboxFolderService.SendAsync(paths);
            if (client is not null && !Session.IsCurrent(client) && report.Refused.Count + report.Left.Count > 0) // this page is gone with its company, so nobody would read it here
            {
                Notices.Show(new Notice(F("Nicht alle Dateien gingen an {0}", "Not all files went to {0}", company ?? ""), report.Told(), IsWarning: true));
            }

            Page.Message.Show(report.Told(), report.Refused.Count + report.Left.Count > 0 ? MatInfoSeverity.Warning : MatInfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            Page.Message.Show(exception.Message, MatInfoSeverity.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateActions();
        }
    }

    private async Task PrintChosenAsync()
    {
        if (_isBusy || List.Table.SelectedItem is not { } row)
        {
            return;
        }

        _isBusy = true;
        try
        {
            await DocumentPages.PrintAsync(Page, PrintButton, row.Id);
        }
        finally
        {
            _isBusy = false;
            UpdateActions();
        }
    }

    private async Task WithChosenAsync(Button button, Func<InvoiceListItem, Task> action)
    {
        if (_isBusy || List.Table.SelectedItem is not { } row)
        {
            return;
        }

        _isBusy = true;
        try
        {
            await PageActions.RunAsync(Page, () => action(row), button: button);
        }
        finally
        {
            _isBusy = false;
            UpdateActions();
        }
    }

    private void Refresh()
    {
        List.Refresh();
        ShowSummary();
        OnChosen();
    }

    private void OnChosen()
    {
        UpdateActions();
        ShowDetail();
    }

    /// <summary>Only what is seen is asked for.</summary>
    private void ShowDetail()
    {
        DetailButton.IsVisible = _split is { IsDetailAvailable: true, IsDetailOpen: false };
        if (_split is { IsDetailAvailable: true, IsDetailOpen: true })
        {
            _detail.Show(List.Table.SelectedItem);
        }
    }

    /// <summary>„41 Rechnungen in den letzten 30 Tagen. Offen sind 13 über 17.384,50 €, 3 davon überfällig.“</summary>
    private void ShowSummary()
    {
        var count = List.Matching.Count;
        var words = $"{count} {(count == 1 ? Type.Name() : Type.Plural())}";
        words = (DocumentPeriod)Math.Max(0, _period.SelectedIndex) switch
        {
            DocumentPeriod.Last30Days => F("{0} in den letzten 30 Tagen.", "{0} in the last 30 days.", words),
            DocumentPeriod.ThisMonth => F("{0} in diesem Monat.", "{0} this month.", words),
            DocumentPeriod.LastMonth => F("{0} im letzten Monat.", "{0} last month.", words),
            DocumentPeriod.ThisYear => F("{0} in diesem Jahr.", "{0} this year.", words),
            DocumentPeriod.LastYear => F("{0} im letzten Jahr.", "{0} last year.", words),
            _ => words + ".",
        };
        if (_types.Any(type => type.HasDueDate))
        {
            var open = DocumentService.List(_key).Where(DocumentService.IsOpen).ToList();
            if (open.Count > 0 && open.Select(row => row.Currency).Distinct().Count() == 1)
            {
                words += " " + F("Offen: {0} über {1}", "Outstanding: {0}, {1} in total", open.Count, Formats.Money(open.Sum(row => row.Open), open[0].Currency));
                words += open.Count(DocumentService.IsOverdue) is > 0 and var overdue ? F(", {0} davon überfällig.", ", {0} of them overdue.", overdue) : ".";
            }
        }

        Page.Subtitle = words;
    }

    private void UpdateActions()
    {
        List.Table.EmptyText = DocumentService.List(_key).Count > 0 ? T("Nichts gefunden", "Nothing found")
            : SyncService.Status is { IsFilling: true } or { State: SyncState.Syncing, LastSync: null } ? T("Wird geladen …", "Loading …")
            : F("Noch keine {0}", "No {0} yet", CoreLanguage.IsGerman ? Type.Plural() : Type.Plural().ToLowerInvariant());
        var chosen = List.Table.SelectedItem;
        NewButton.IsEnabled = SyncService.CanSaveDraft(Type.Type);
        var isAtServer = chosen is not null && Outbox.ShownOf(chosen.Id) is null;
        PdfButton.IsEnabled = PrintButton.IsEnabled = isAtServer && !_isBusy;
        ReceiveButton.IsEnabled = chosen is not null && isAtServer && PurchasingService.IsExpected(chosen) && WriteAccess.Has(PurchasingService.ReceiveRight);
        ProposalButton.IsVisible = Type.IsPurchase && Session.HasModule(StockService.Module); // it looks at the reorder levels
        SendButton.IsVisible = Type.CanBeSent;
        SendButton.IsEnabled = DocumentService.SendUrlOf(chosen) is not null;
        ToolTip.SetShowOnDisabled(SendButton, true);
        ToolTip.SetTip(SendButton, chosen is { Phase: DocumentPhase.Draft } ? T("Ein Entwurf lässt sich erst senden, wenn er ausgestellt ist.", "A draft can be sent once it is issued.") : null);
    }

    private void Subscribe()
    {
        Cache.Changed += OnCacheChanged;
        Session.Changed += OnStateChanged;
        SyncService.StatusChanged += OnStateChanged;
    }

    private void Unsubscribe()
    {
        Cache.Changed -= OnCacheChanged;
        Session.Changed -= OnStateChanged;
        SyncService.StatusChanged -= OnStateChanged;
    }

    /// <summary>Hundreds of changes while the cache is being filled become one new drawing.</summary>
    private void OnCacheChanged(object? sender, CacheChangedEventArgs e)
    {
        if (e.Affects<InvoiceListItem>() && !_isQueued)
        {
            _isQueued = true;
            Ui.Post(() =>
            {
                _isQueued = false;
                Refresh();
            });
        }
    }

    private void OnStateChanged(object? sender, EventArgs e) => Ui.Post(UpdateActions);
}
