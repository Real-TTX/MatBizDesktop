using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Sales;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Platform;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// A delivery note: goods, an address and how they travel. It comes from an order (<see cref="DocumentPartsForm"/>) and never from nothing, so its customer and its lines are those of the order. Issued,
/// the goods leave the stock, and it is only read; cancelled, they come back.
/// </summary>
internal sealed class DeliveryForm : RecordForm<DeliveryDto>
{
    private readonly CalendarDatePicker _documentDate;
    private readonly CalendarDatePicker _deliveryDate;
    private readonly TextBox _method;
    private readonly TextBox _tracking;
    private readonly TextBox _packages;
    private readonly TextBox _weight;
    private readonly TextBox _reference;
    private readonly TextBox _subject;
    private readonly TextBox _intro;
    private readonly TextBox _closing;
    private readonly AddressBox _address;
    private readonly ContentControl _pill = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly TextBlock _reason = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 10) };
    private readonly TabItem _lineTab = new() { Header = T("Positionen", "Lines") };
    private readonly TabItem _shippingTab = new() { Header = T("Versand", "Shipping") };
    private readonly TabItem _headTab = new() { Header = T("Kopf", "Head") };
    private readonly Dictionary<string, WriteAttempt> _attempts = new(StringComparer.Ordinal);
    private readonly FreshAnswer _answer;
    private bool _isAnswered;

    public DeliveryForm(Guid id)
        : base(DeliveryService.WriteRight, DocumentKinds.Of(DocumentKinds.Delivery).DeleteRight)
    {
        (_documentDate, _deliveryDate) = (Input(DateInput.New()), Input(DateInput.New()));
        (_method, _tracking, _packages, _weight) = (Input(new TextBox()), Input(new TextBox()), Input(new TextBox()), Input(new TextBox()));
        (_reference, _subject, _intro, _closing) = (Input(new TextBox()), Input(new TextBox()), Input(LongText()), Input(LongText()));
        _address = new AddressBox(Fields, "shippingAddress", _shippingTab);
        foreach (var input in _address.Inputs)
        {
            Input(input);
        }

        Lines = new MatTable<DeliveryLineDto>(T("Positionen", "Lines")) { MinHeight = 120, EmptyText = T("Keine Position", "No line") };
        Lines.AddColumn("#", "44", line => MatTable.TextCell(Formats.Number(line.Position), "Mat.TextMuted"))
            .AddColumn(T("Bezeichnung", "Name"), "*", line => MatTable.TwoLineCell(line.Name, line.ItemNumber ?? line.Description))
            .AddColumn(T("Menge", "Quantity"), "100", line => MatTable.NumberCell(line.Kind == DocumentLineKind.Text ? "" : Formats.Quantity(line.Quantity), isStrong: true), alignRight: true)
            .AddColumn(T("Einheit", "Unit"), "110", line => MatTable.TextCell(line.Unit ?? "", "Mat.TextMuted"));
        _lineTab.Content = new DockPanel { Children = { Ui.Docked(_reason, Dock.Top), Lines } };
        _shippingTab.Content = Rows(
            MatFormFields.Pair(Fields.Add("deliveryDate", T("Lieferdatum", "Delivery date"), _deliveryDate, tab: _shippingTab), Fields.Add("shippingMethod", T("Versandart", "Shipping method"), _method, tab: _shippingTab)),
            Fields.Add("trackingNumber", T("Sendungsnummer", "Tracking number"), _tracking, tab: _shippingTab),
            MatFormFields.Pair(Fields.Add("packages", T("Pakete", "Parcels"), _packages, tab: _shippingTab), Fields.Add("weight", T("Gewicht in kg", "Weight in kg"), _weight, tab: _shippingTab)),
            MatFormFields.Section(T("Lieferanschrift", "Delivery address")), _address);
        _headTab.Content = Rows(
            MatFormFields.Pair(Fields.Add("documentDate", T("Belegdatum", "Document date"), _documentDate, tab: _headTab), Fields.Add("reference", T("Bestellnummer des Kunden", "The customer’s order number"), _reference, tab: _headTab)),
            Fields.Add("subject", T("Betreff", "Subject"), _subject, tab: _headTab),
            Fields.Add("introText", T("Einleitung", "Introduction"), _intro, tab: _headTab), Fields.Add("closingText", T("Bemerkung auf dem Beleg", "Note on the document"), _closing, tab: _headTab));
        Tabs = new TabControl { Items = { _lineTab, _shippingTab, _headTab } };
        IssueButton.Click += async (_, _) => await ActAsync(IssueButton, DeliveryActions.Issue);
        CancelButton.Click += async (_, _) => await ActAsync(CancelButton, DeliveryActions.Cancel);
        PdfButton.Click += async (_, _) => await RunAsync(PdfButton, () => DocumentPages.OpenPdfAsync(id));
        OrderButton.Click += (_, _) =>
        {
            if (Record?.OrderId is { } order)
            {
                Ui.MainOf(this)?.OpenRecord(DocumentKinds.Order, order);
            }
        };
        PrintButton.IsVisible = Printing.CanPrint(DocumentKinds.Delivery);
        PrintButton.Click += async (_, _) => await DocumentPages.PrintAsync(Page, PrintButton, id);
        SetFurtherButtons([IssueButton, PdfButton, PrintButton, OrderButton], [], [CancelButton]);
        Page.AddHeaderButton(_pill);
        Load(id, Tabs);
        _answer = new FreshAnswer(this, LoadAsync);
    }

    internal override bool IsLoading => base.IsLoading || _answer.IsAsking;

    internal TabControl Tabs { get; }

    internal MatTable<DeliveryLineDto> Lines { get; }

    internal Button PrintButton { get; } = Ui.Button("print", T("Drucken", "Print"));

    internal Button IssueButton { get; } = Ui.Button("lock", T("Ausstellen", "Issue"), "MatButton.Primary");

    internal Button CancelButton { get; } = Ui.Button("x-circle", T("Stornieren", "Cancel document"), "MatButton.Danger");

    internal Button PdfButton { get; } = Ui.Button("folder-open", T("PDF öffnen", "Open PDF"));

    internal Button OrderButton { get; } = Ui.Button("clipboard", T("Auftrag öffnen", "Open order"));

    internal TextBox MethodBox => _method;

    internal TextBox PackagesBox => _packages;

    internal DeliveryDto? Delivery => Record;

    protected override string RecordType => DocumentKinds.Delivery;

    protected override string MissingText => _isAnswered ? T("Dieser Beleg ist nicht hier", "This document is not here") : T("Wird geladen …", "Loading …");

    protected override string MissingReason => !_isAnswered ? "" : SyncService.Status.CanWrite ? T("Er ist gelöscht.", "It is deleted.")
        : T("Zum ersten Öffnen braucht dieser Computer den Server.", "This computer needs the server to open it for the first time.");

    protected override string? WebUrl => RecordId is { } id ? DocumentService.WebUrlOf(DocumentKinds.Delivery, id) : null;

    protected override string? ReasonNotToSave => IsDraft ? null : T("Der Beleg ist festgeschrieben.", "The document is final.");

    private bool IsDraft => Record is null or { Phase: DocumentPhase.Draft };

    protected override (Guid Id, long Revision) StateOf(DeliveryDto record) => (record.Id, record.Revision);

    protected override DeliveryDto? Find(Guid id) => DeliveryService.Find(id);

    protected override void Fill(DeliveryDto? record)
    {
        Page.Title = $"{T("Lieferschein", "Delivery note")} {record?.Number ?? (record is null ? "" : T("(Entwurf)", "(draft)"))}".TrimEnd();
        Page.Subtitle = record is null ? null : string.Join(" · ", new[]
        {
            record.ContactName is { Length: > 0 } name ? F("an {0}", "to {0}", name) : null, F("vom {0}", "of {0}", Formats.Date(record.DocumentDate)),
            record.OrderNumber is { } order ? F("aus Auftrag {0}", "from order {0}", order) : null,
        }.OfType<string>());
        _pill.Content = record is null ? null : DocumentParts.Pill(DocumentService.LookOf(DocumentKinds.Delivery, record.State, record.StateLabel, isSent: false), isLarge: true);
        foreach (var (picker, day) in new[] { (_documentDate, record?.DocumentDate), (_deliveryDate, record?.DeliveryDate) })
        {
            picker.SelectedDate = day?.ToDateTime(TimeOnly.MinValue);
        }

        (_method.Text, _tracking.Text, _packages.Text, _weight.Text) = (record?.ShippingMethod, record?.TrackingNumber, Formats.Number(record?.Packages), Formats.Number(record?.Weight));
        (_reference.Text, _subject.Text, _intro.Text, _closing.Text) = (record?.Reference, record?.Subject, record?.IntroText, record?.ClosingText);
        _address.Show(record?.ShippingAddress);
        (_reason.Text, _reason.IsVisible) = (F("Grund: {0}", "Reason: {0}", record?.StateReason ?? ""), !string.IsNullOrWhiteSpace(record?.StateReason));
        Lines.SetItems(record?.Lines ?? [], line => line.Id);
        SetReadOnly(!IsDraft);
    }

    protected override Task<DeliveryDto> SendAsync(Guid? id, long revision) => DeliveryService.SaveAsync(id!.Value, DeliveryService.InputOf(Record!) with
    {
        DocumentDate = DateInput.Read(_documentDate, "documentDate") ?? Record!.DocumentDate, DeliveryDate = DateInput.Read(_deliveryDate, "deliveryDate"), ShippingAddress = _address.Read(), ShippingMethod = TextIn(_method),
        TrackingNumber = TextIn(_tracking), Packages = NumberIn(_packages, "packages"), Weight = NumberIn(_weight, "weight"), Reference = TextIn(_reference), Subject = TextIn(_subject), IntroText = TextIn(_intro),
        ClosingText = TextIn(_closing),
    }, revision, Attempt);

    protected override (string Title, string Message) QuestionBeforeDeleting(DeliveryDto record) => (T("Entwurf löschen?", "Delete the draft?"), T("Die Mengen sind im Auftrag danach wieder offen.", "The quantities are open in the order again after that."));

    protected override Task<DeliveryDto?> DeleteAsync(DeliveryDto record, WriteAttempt attempt, Action<string> said) => DeliveryService.DeleteAsync(record.Id, record.Revision, attempt);

    protected override void Refresh()
    {
        base.Refresh();
        if (Lines is null) // the frame asks once before the page is made
        {
            return;
        }

        SaveButton.IsVisible = SaveButton.IsVisible && IsDraft;
        DeleteButton.IsVisible = DeleteButton.IsVisible && IsDraft;
        bool Offers(string action) => Record?.Actions.Any(known => known.Action == action) == true;
        (IssueButton.IsVisible, CancelButton.IsVisible) = (Offers(DeliveryActions.Issue), Offers(DeliveryActions.Cancel));
        IssueButton.IsEnabled = CancelButton.IsEnabled = !IsBusy && IsAtHome && !IsHeldElsewhere && SyncService.CanWrite;
        PrintButton.IsEnabled = PdfButton.IsEnabled = !IsBusy && IsAtHome && Record is not null;
        OrderButton.IsVisible = Record?.OrderId is not null && DocumentKinds.Of(DocumentKinds.Order).IsReadable;
    }

    private static TextBox LongText() => new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 200 };

    private async Task ActAsync(Button button, string action)
    {
        // what is typed is saved before something happens to it: the server acts on what it has
        if (IsBusy || (HasUnsavedInput && !await SaveNowAsync()) || Record is not { } delivery)
        {
            return;
        }

        var isIssue = action == DeliveryActions.Issue;
        if (isIssue && delivery.Problems.FirstOrDefault(problem => problem.Blocking) is { } missing)
        {
            if (!Fields.ShowError(missing.Field, missing.Text))
            {
                Page.Message.Show(missing.Text, MatInfoSeverity.Error);
            }

            return;
        }

        string? reason = null; // whether the goods leave the stock is a setting of the company, so the question does not promise it
        if (isIssue)
        {
            if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Lieferschein ausstellen?", "Issue the delivery note?"), T("Danach lässt sich der Beleg nicht mehr ändern.", "The document can’t be changed after that."),
                T("Ausstellen", "Issue"), icon: "lock"))
            {
                return;
            }
        }
        else
        {
            reason = await AskTextDialog.AskAsync(Ui.WindowOf(this), F("Lieferschein {0} stornieren?", "Cancel delivery note {0}?", delivery.Number ?? ""), T("Der Beleg bleibt erhalten und gilt nicht mehr.", "The document stays and no longer counts."),
                T("Grund *", "Reason *"), T("Stornieren", "Cancel document"), true, true, null, null);
            if (reason is null)
            {
                return;
            }
        }

        var attempt = _attempts.TryGetValue(action, out var known) ? known : _attempts[action] = new WriteAttempt();
        if (await RunAsync(button, () => DeliveryService.RunAsync(delivery.Id, action, reason, delivery.Revision, attempt)))
        {
            _attempts.Remove(action);
            if (isIssue)
            {
                IssueWatch.Drop(delivery.Id);
                Printing.AfterIssue(DocumentKinds.Delivery, delivery.Id, attempt);
            }

            ShowAgain();
            Page.Message.Show(isIssue ? F("Ausgestellt als {0}.", "Issued as {0}.", Record?.Number ?? "") : T("Storniert.", "Cancelled."), MatInfoSeverity.Success);
        }
        else if (isIssue)
        {
            IssueWatch.Follow(DocumentKinds.Delivery, delivery.Id, attempt, () => DeliveryService.RunAsync(delivery.Id, action, reason, delivery.Revision, attempt));
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (!IsAtHome || RecordId is not { } id)
        {
            return;
        }

        var fresh = await DeliveryService.FreshAsync(id, ct);
        ct.ThrowIfCancellationRequested();
        if (fresh.State != AnswerState.Outdated && !_isAnswered)
        {
            _isAnswered = true;
            if (Record is null)
            {
                ShowAgain();
            }
        }
    }
}
