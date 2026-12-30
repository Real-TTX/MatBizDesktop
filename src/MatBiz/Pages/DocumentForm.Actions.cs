using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Platform;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// What a person can do with a document. The server says it with every document (<see cref="DocumentDto.Actions"/>), so a state or an action this client does not know has its button too, with the word
/// of the server. Each is done there at once and never waits for a connection.
/// </summary>
internal sealed partial class DocumentForm
{
    /// <summary>One for each thing the person does, kept until it is done: pressed again after a lost answer it is the same thing and not a second invoice.</summary>
    private readonly Dictionary<string, WriteAttempt> _attempts = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Button> _actionButtons = new(StringComparer.Ordinal);
    private string _shownActions = "";

    internal Button PdfButton { get; } = Ui.Button("folder-open", T("PDF öffnen", "Open PDF"));

    internal Button PrintButton { get; } = Ui.Button("print", T("Drucken", "Print"));

    internal Button SendButton { get; } = Ui.Button("mail", T("Senden", "Send"));

    /// <summary>The button of an action of the server (<c>issue</c>), of a type this one becomes (<c>invoicing.invoice</c>), or of <c>credit</c> and <c>copy</c>; null: it is not offered.</summary>
    internal Button? ActionButton(string key) => _actionButtons.GetValueOrDefault(key);

    /// <summary>The word on the button; the page already says what kind of document it is.</summary>
    private string WordOf(DocumentActionDto action) => action.Action switch
    {
        PurchaseOrderActions.Place when _type.IsPurchase => T("Bestellen", "Place order"),
        PurchaseOrderActions.Cancel when _type.IsPurchase => Record?.State == PurchaseOrderStates.PartiallyReceived ? T("Rest stornieren", "Cancel the rest") : T("Bestellung stornieren", "Cancel order"),
        _ when _type.IsPurchase => action.Label,
        InvoiceActions.Issue => T("Ausstellen", "Issue"),
        OrderActions.Confirm => T("Bestätigen", "Confirm"),
        OrderActions.Complete => T("Abschließen", "Complete"),
        QuoteActions.Accept => T("Annehmen", "Accept"),
        QuoteActions.Reject => T("Ablehnen", "Reject"),
        InvoiceActions.Cancel => T("Stornieren", "Cancel document"),
        _ => action.Label,
    };

    private static bool TakesBack(DocumentActionDto action) => action.Effect is DocumentEffect.Cancel or DocumentEffect.Counter;

    private DockPanel PreviewTab()
    {
        PdfButton.Click += async (_, _) => await RunAsync(PdfButton, () => DocumentPages.OpenPdfAsync(Record!.Id));
        PrintButton.Click += async (_, _) => await PrintAsync();
        SendButton.Click += (_, _) => DocumentPages.Send(DocumentService.RowOf(Record!.Id));
        ToolTip.SetTip(PrintButton, Shortcuts.Name("P"));
        ToolTip.SetShowOnDisabled(SendButton, true);
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16, Margin = new Thickness(0, 0, 0, 12) };
        bar.Children.Add(Ui.Cell(new MatActionBar { Children = { PdfButton, PrintButton, SendButton } }, 0, 0));
        bar.Children.Add(Ui.Cell(_previewNote, 0, 1));
        return new DockPanel { Children = { Ui.Docked(bar, Dock.Top), Paper } };
    }

    /// <summary>The buttons for the state the document has now.</summary>
    private void ShowActions()
    {
        var known = Record is null ? "" : string.Join('|', [Record.State, Record.Kind.ToString(), (Waiting is null).ToString(), .. Record.Actions.Select(action => action.Action), .. DocumentService.SuccessorsOf(Record).Select(next => next.Type), CanCredit(Record).ToString(), CanCopy.ToString(), CanReceive(Record).ToString()]);
        if (known == _shownActions)
        {
            return;
        }

        _shownActions = known;
        _actionButtons.Clear();
        if (Record is not { } document || Waiting is not null) // nothing can be done with a draft the server does not have
        {
            SetFurtherButtons([], [], []);
            return;
        }

        var (actions, late, dangerous) = (new List<Button>(), new List<Button>(), new List<Button>());
        Button Add(List<Button> place, string key, string icon, string word, string? theme, Func<Button, Task> work)
        {
            var button = Ui.Button(icon, word, theme);
            button.Click += async (_, _) => await work(button);
            _actionButtons[key] = button;
            place.Add(button);
            return button;
        }

        foreach (var action in document.Actions.Where(action => !TakesBack(action)))
        {
            Add(actions, action.Action, action.Effect == DocumentEffect.Issue ? _type.IsPurchase ? _type.Icon : "lock" : action.Action == QuoteActions.Reject ? "x-circle" : "check", WordOf(action), action.Effect == DocumentEffect.Issue ? "MatButton.Primary" : null,
                button => ActAsync(button, action));
        }

        if (CanReceive(document))
        {
            Add(actions, "receive", "download", T("Wareneingang buchen", "Book goods receipt"), "MatButton.Primary", async _ =>
            {
                if (await IsSavedAsync())
                {
                    Ui.MainOf(this)?.Show(_type.MenuKey, new ReceiptForm(document.Id));
                }
            });
        }

        foreach (var next in DocumentService.SuccessorsOf(document))
        {
            var target = DocumentKinds.Of(next.Type);
            Add(actions, next.Type, target.Icon, next.AsksQuantities ? target.Name() : F("{0} anlegen", "Create {0}", CoreName(target)), document.Actions.Any(action => action.Effect == DocumentEffect.Issue) || !target.HasPrices ? null : "MatButton.Primary",
                button => next.AsksQuantities ? OpenPartsAsync(next.Type) : ConvertAsync(button, next.Type));
        }

        if (CanCredit(document))
        {
            Add(late, "credit", "undo", DocumentKinds.Of(_type.CounterType!).Name(), null, _ => OpenPartsAsync(null));
        }

        if (CanCopy)
        {
            Add(late, "copy", "copy", T("Duplizieren", "Duplicate"), null, _ => CopyAsync());
        }

        foreach (var action in document.Actions.Where(TakesBack))
        {
            Add(dangerous, action.Action, "x-circle", WordOf(action), "MatButton.Danger", button => ActAsync(button, action));
        }

        SetFurtherButtons(actions, late, dangerous);
        static string CoreName(DocumentTypeInfo target) => Core.Infrastructure.CoreLanguage.IsGerman ? target.Name() : target.Name().ToLowerInvariant();
    }

    private void RefreshActions()
    {
        var isPossible = !IsBusy && IsAtHome && Record is not null && Waiting is null;
        foreach (var button in _actionButtons.Values)
        {
            button.IsEnabled = isPossible && !IsHeldElsewhere && SyncService.CanWrite;
        }

        PdfButton.IsEnabled = PrintButton.IsEnabled = isPossible;
        SendButton.IsVisible = _type.CanBeSent;
        SendButton.IsEnabled = isPossible && DocumentService.SendUrlOf(DocumentService.RowOf(Record!.Id)) is not null;
        ToolTip.SetTip(SendButton, Record is { Phase: DocumentPhase.Draft } ? T("Ein Entwurf lässt sich erst senden, wenn er ausgestellt ist.", "A draft can be sent once it is issued.") : null);
    }

    private bool CanCredit(DocumentDto document) => document is { Phase: DocumentPhase.Issued, Kind: DocumentKind.Regular } && DocumentService.CanCredit(document.TypeId);

    /// <summary>Goods of it are still to come, and the person may book them.</summary>
    private static bool CanReceive(DocumentDto document) => document.TypeId == DocumentKinds.PurchaseOrder && PurchasingService.IsExpected(document.State) && PurchasingService.CanReceive;

    private bool CanCopy => _type.NewText is not null && Session.Can(_type.WriteRight);

    private WriteAttempt AttemptFor(string key) => _attempts.TryGetValue(key, out var attempt) ? attempt : _attempts[key] = new WriteAttempt();

    /// <summary>What is typed is saved before something happens to the document: the server acts on what it has.</summary>
    private async Task<bool> IsSavedAsync() => !IsBusy && (!HasUnsavedInput || await SaveNowAsync()) && Record is not null;

    private async Task ActAsync(Button button, DocumentActionDto action)
    {
        if (!await IsSavedAsync() || Record is not { } document)
        {
            return;
        }

        if (action.Effect == DocumentEffect.Issue && document.Problems.FirstOrDefault(problem => problem.Blocking) is { } missing)
        {
            ShowProblem(document, missing);
            return;
        }

        var (word, reason, asksReason) = (WordOf(action), (string?)null, action.RequiresReason || action.OffersReason);
        var title = $"{DocumentService.NameOf(document.TypeId, document.Kind)} {document.Number}".Trim();
        if (!asksReason && action.Effect != DocumentEffect.None && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"{title}: {word}?",
            T("Danach lässt sich der Beleg nicht mehr ändern.", "The document can’t be changed after that."), word, isDestructive: TakesBack(action), icon: TakesBack(action) ? "x-circle" : "lock"))
        {
            return;
        }

        string? wrong = null;
        WriteAttempt attempt;
        do
        {
            if (asksReason)
            {
                var message = action.Effect == DocumentEffect.Counter ? T("Der Server stellt dazu gleich eine Stornorechnung aus.", "The server issues a cancellation invoice for it at once.")
                    : _type.IsPurchase && document.State == Contracts.Purchasing.PurchaseOrderStates.PartiallyReceived ? T("Was angekommen ist, bleibt im Lager.", "What arrived stays in the stock.")
                    : action.RequiresReason ? T("Der Beleg bleibt erhalten und gilt nicht mehr.", "The document stays and no longer counts.")
                    : T("Ein Grund hilft beim nächsten Angebot.", "A reason helps with the next quote.");
                reason = await AskTextDialog.AskAsync(Ui.WindowOf(this), $"{title}: {word}?", message, action.RequiresReason ? T("Grund *", "Reason *") : T("Grund", "Reason"), word, action.RequiresReason, TakesBack(action), reason, wrong);
                if (reason is null)
                {
                    return;
                }
            }

            wrong = null;
            attempt = AttemptFor(action.Action);
            var isDone = await RunAsync(button, async () =>
            {
                try
                {
                    await (action.Effect == DocumentEffect.Counter
                        ? DocumentService.CancelAsync(document.TypeId, document.Id, reason ?? "", document.Revision, attempt)
                        : DocumentService.RunAsync(document.TypeId, document.Id, action.Action, document.Revision, reason, attempt));
                }
                catch (BusinessException exception) when (asksReason && exception is not ConflictException && string.Equals(exception.Field, "reason", StringComparison.OrdinalIgnoreCase))
                {
                    wrong = exception.Message; // it belongs to the question, so that is asked once more, with what was typed
                }
            });
            if (!isDone)
            {
                if (action.Effect == DocumentEffect.Issue)
                {
                    var why = reason;
                    IssueWatch.Follow(document.TypeId, document.Id, attempt, () => DocumentService.RunAsync(document.TypeId, document.Id, action.Action, document.Revision, why, attempt));
                }

                return;
            }
        }
        while (wrong is not null);

        _attempts.Remove(action.Action);
        if (action.Effect == DocumentEffect.Issue)
        {
            IssueWatch.Drop(document.Id);
            Printing.AfterIssue(document.TypeId, document.Id, attempt); // in the background: nobody waits, and nothing that goes wrong there is about the document
        }

        var now = Record ?? document;
        Page.Message.Show(action.Effect switch
        {
            DocumentEffect.Issue when now.Number is { } number && number != document.Number && _type.IsPurchase => F("Bestellt als {0}.", "Ordered as {0}.", number),
            DocumentEffect.Issue when now.Number is { } number && number != document.Number => F("Ausgestellt als {0}.", "Issued as {0}.", number),
            DocumentEffect.Counter => T("Storniert, die Stornorechnung ist ausgestellt.", "Cancelled, the cancellation invoice is issued."),
            _ => F("Jetzt: {0}.", "Now: {0}.", DocumentService.LookOf(now.TypeId, now.State, now.StateLabel, isSent: false).Name),
        }, MatInfoSeverity.Success);
        _answer.Ask(isOther: true); // what came of it stands in the chain
    }

    /// <summary>What the server would refuse the issue for, at its field; of a line with the line chosen.</summary>
    private void ShowProblem(DocumentDto document, DocumentProblemDto problem)
    {
        if (problem.LineId is { } id && document.Lines.FirstOrDefault(line => line.Id == id) is { } line)
        {
            Tabs.SelectedItem = _lineTab;
            ShowLines(chosen: id);
            Page.Message.Show(F("Position {0}: {1}", "Line {0}: {1}", document.Lines.ToList().IndexOf(line) + 1, problem.Text), MatInfoSeverity.Error);
            return;
        }

        var field = problem.Field is null ? null : problem.Field.StartsWith("Contact.", StringComparison.OrdinalIgnoreCase) || problem.Field.Equals("Contact", StringComparison.OrdinalIgnoreCase) ? "contactId" : problem.Field;
        if (!Fields.ShowError(field, problem.Text))
        {
            Page.Message.Show(problem.Text, MatInfoSeverity.Error);
        }
    }

    /// <summary>A quote becomes an order: all of it, in one step.</summary>
    private async Task ConvertAsync(Button button, string target)
    {
        if (!await IsSavedAsync() || Record is not { } document)
        {
            return;
        }

        DocumentDto? made = null;
        if (await RunAsync(button, async () => made = await DocumentService.ConvertAsync(document.TypeId, document.Id, target, null, AttemptFor(target))) && made is not null)
        {
            _attempts.Remove(target);
            DocumentPages.OpenForm(this, target, new DocumentForm(target, made.Id));
        }
    }

    /// <summary>The page that asks how much of each line goes into the next document; null: into a credit note.</summary>
    private async Task OpenPartsAsync(string? target)
    {
        if (await IsSavedAsync() && Record is { } document)
        {
            Ui.MainOf(this)?.Show(_type.MenuKey, new DocumentPartsForm(document, target));
        }
    }

    private async Task CopyAsync()
    {
        if (await IsSavedAsync() && Record is { } document)
        {
            DocumentPages.OpenCopy(this, document);
        }
    }

    private async Task PrintAsync()
    {
        if (await IsSavedAsync() && Record is { } document)
        {
            await DocumentPages.PrintAsync(Page, PrintButton, document.Id);
        }
    }
}
