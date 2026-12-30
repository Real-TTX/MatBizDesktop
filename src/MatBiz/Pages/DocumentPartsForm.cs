using Avalonia.Controls;
using MatBiz.Contracts.Documents;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// How much of each line goes into the next document: an order becomes its invoice in one or in several parts, and a credit note takes back all of an invoice or a part of it. The fields begin with all
/// that is still open, so "Speichern" alone takes the whole. What comes of it is a draft and opens. A deduction (a line whose quantity is below zero) is asked for by its size and says that it is one.
/// </summary>
internal sealed class DocumentPartsForm : FormPage
{
    private readonly DocumentDto _document;
    private readonly string? _target;
    private readonly DocumentTypeInfo _wanted;
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly TextBox _reason = new();
    private readonly FreshAnswer _answer;
    private readonly List<(Guid Line, decimal Open, TextBox Box)> _parts = [];
    private DocumentDto? _made;
    private Guid? _delivery; // goods alone: a record of another shape
    private string? _unsaid; // the credit note is there, but its reason could not be written on it

    /// <param name="document">The document it comes from.</param>
    /// <param name="target">The type of the new one; null: a credit note.</param>
    public DocumentPartsForm(DocumentDto document, string? target)
        : base(RightOf(document, target))
    {
        (_document, _target) = (document, target);
        _wanted = DocumentKinds.Of(target ?? DocumentKinds.Of(document.TypeId).CounterType ?? document.TypeId);
        Page.Title = F("{0} anlegen", "Create {0}", Core.Infrastructure.CoreLanguage.IsGerman ? _wanted.Name() : _wanted.Name().ToLowerInvariant());
        Page.Subtitle = F("aus {0} {1} · {2}", "from {0} {1} · {2}", DocumentService.NameOf(document.TypeId, document.Kind), document.Number ?? "", document.Contact?.Name ?? "");
        SaveButton.Content = new MatIconLabel { Icon = _wanted.Icon, Text = T("Entwurf anlegen", "Create draft") };
        if (target is null)
        {
            Input(_reason);
        }

        Show(Rows(_rows));
        _answer = new FreshAnswer(this, LoadAsync);
    }

    internal override bool IsLoading => base.IsLoading || _answer.IsAsking;

    /// <summary>The quantity fields, in the order of the lines.</summary>
    internal IReadOnlyList<TextBox> Quantities => [.. _parts.Select(part => part.Box)];

    internal TextBox ReasonBox => _reason;

    public override PageSubject? Subject => new(_document.TypeId, _document.Id);

    protected override bool IsThere => false;

    protected override string? ReasonNotToSave => _target is null && !DocumentService.CanCredit(_document.TypeId) ? WriteAccess.NoRight
        : _parts.Count == 0 && !_answer.IsAsking && _isKnown ? T("Hier ist nichts mehr offen.", "Nothing is left open here.") : null;

    private bool _isKnown;

    /// <summary>Whether more may be delivered than was ordered is a setting of the company, so the server decides it. Of an invoice or a credit note there is never more.</summary>
    private bool MayBeMore => _target == DocumentKinds.Delivery;

    protected override async Task SaveAsync()
    {
        if (_made is null && _delivery is null)
        {
            var parts = new List<(Guid Line, decimal Quantity)>();
            var isWhole = true;
            foreach (var (line, open, box) in _parts)
            {
                var typed = NumberIn(box, FieldOf(line)) ?? 0;
                var quantity = open < 0 ? Math.Abs(typed) : typed; // the server knows which way a deduction goes, with or without the minus
                if (quantity < 0 || (quantity > Math.Abs(open) && !MayBeMore))
                {
                    throw new BusinessException(F("Offen sind noch {0}.", "Only {0} are left open.", Formats.Quantity(Math.Abs(open))), FieldOf(line));
                }

                isWhole &= quantity == Math.Abs(open);
                if (quantity > 0)
                {
                    parts.Add((line, quantity));
                }
            }

            if (parts.Count == 0)
            {
                throw new BusinessException(T("Gib bei einer Position eine Menge ein.", "Enter a quantity for one line."), _parts.Count == 0 ? null : FieldOf(_parts[0].Line));
            }

            // all of it without naming the lines: the server also takes the texts between them then
            if (_target == DocumentKinds.Delivery)
            {
                try
                {
                    _delivery = (await DeliveryService.CreateAsync(_document.Id, isWhole ? null : [.. parts.Select(part => new SuccessorLineInput(part.Line, part.Quantity))], Attempt)).Id;
                }
                catch (BusinessException exception) when (exception is not ConflictException && string.Equals(exception.Field, "lines", StringComparison.OrdinalIgnoreCase)
                    && parts.FirstOrDefault(part => part.Quantity > Math.Abs(_parts.First(known => known.Line == part.Line).Open)) is { Quantity: > 0 } tooMuch)
                {
                    throw new BusinessException(exception.Message, FieldOf(tooMuch.Line)); // the server names no line: it is the first one with more than is open
                }

                return;
            }

            _made = _target is not null
                ? await DocumentService.ConvertAsync(_document.TypeId, _document.Id, _target, isWhole ? null : [.. parts.Select(part => new SuccessorLineInput(part.Line, part.Quantity))], Attempt)
                : await DocumentService.CreditAsync(_document.TypeId, _document.Id, isWhole ? null : [.. parts.Select(part => new CounterLineInput(part.Line, part.Quantity))], Attempt);
        }

        if (_target is null && TextIn(_reason) is { } reason)
        {
            // the server takes no reason for a credit note: it stands on the paper, where the customer reads it
            var input = DocumentService.InputOf(_made!);
            try
            {
                _made = await DocumentService.SaveDraftAsync(_made!.TypeId, _made.Id, input with { IntroText = string.IsNullOrWhiteSpace(input.IntroText) ? reason : $"{input.IntroText}\n{reason}" }, _made.Revision, new WriteAttempt());
            }
            catch (BusinessException)
            {
                // the credit note is made, and pressed again it would not get another try: the person writes the reason where it belongs
                _unsaid = F("Der Grund fehlt noch in der Einleitung: {0}", "The reason is still missing in the introduction: {0}", reason);
            }
        }
    }

    protected override void OnSaved(bool isUntouched)
    {
        if (_made is { } made)
        {
            DocumentPages.Replace(this, made.TypeId, made.Id, _unsaid);
        }
        else if (_delivery is { } delivery)
        {
            DocumentPages.Replace(this, DocumentKinds.Delivery, delivery);
        }
    }

    private static string RightOf(DocumentDto document, string? target) => target is not null ? DocumentKinds.Of(target).WriteRight : DocumentKinds.Of(document.TypeId).IssueRight;

    private static string FieldOf(Guid line) => line.ToString("N");

    private async Task LoadAsync(CancellationToken ct)
    {
        if (_isKnown || !IsAtHome)
        {
            return; // what somebody typed stays; the server checks the quantities once more
        }

        var answer = await DocumentService.OpenQuantitiesAsync(_document.Id, _document.TypeId, _wanted.Type, ct);
        ct.ThrowIfCancellationRequested();
        if (answer.Value is not { } open)
        {
            Page.Message.Show(T("Was noch offen ist, weiß nur der Server.", "Only the server knows what is still open."), MatInfoSeverity.Error);
            return;
        }

        Page.Message.Hide();
        _isKnown = true;
        foreach (var part in open.Where(part => part.Open != 0))
        {
            var line = _document.Lines.FirstOrDefault(known => known.Id == part.LineId);
            var (left, all) = (Formats.Quantity(Math.Abs(part.Open)), Formats.Quantity(Math.Abs(part.Quantity)));
            var box = Input(new TextBox { Text = Formats.Number(Math.Abs(part.Open)), Width = 160, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left });
            _parts.Add((part.LineId, part.Open, box));
            var hint = (part.Open == part.Quantity ? F("offen: {0} {1}", "open: {0} {1}", left, line?.Unit ?? "") : F("offen: {0} von {1} {2}", "open: {0} of {1} {2}", left, all, line?.Unit ?? "")).Trim();
            var field = Fields.Add(FieldOf(part.LineId), part.Name, box, part.Open < 0 ? F("Abzug, {0}", "Deduction, {0}", hint) : hint);
            if (MayBeMore)
            {
                box.TextChanged += (_, _) => field.Hint = hint + ReceiptParts.MoreThan(Math.Abs(part.Open), box);
            }

            _rows.Children.Add(field);
        }

        if (_target is null && _parts.Count > 0)
        {
            _rows.Children.Add(Fields.Add("reason", T("Grund (steht auf der Gutschrift)", "Reason (printed on the credit note)"), _reason));
        }

        MarkClean();
        Refresh();
        Ui.Post(() => TakeFocus(Avalonia.Input.NavigationMethod.Unspecified));
    }
}
