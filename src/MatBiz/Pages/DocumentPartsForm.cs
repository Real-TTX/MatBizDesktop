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
/// that is still open, so "Speichern" alone takes the whole. What comes of it is a draft and opens.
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

    protected override bool IsThere => false;

    protected override string? ReasonNotToSave => _parts.Count == 0 && !_answer.IsAsking && _isKnown ? T("Hier ist nichts mehr offen.", "Nothing is left open here.") : null;

    private bool _isKnown;

    protected override async Task SaveAsync()
    {
        if (_made is null)
        {
            var parts = new List<(Guid Line, decimal Quantity)>();
            var isWhole = true;
            foreach (var (line, open, box) in _parts)
            {
                var quantity = NumberIn(box, FieldOf(line)) ?? 0;
                if (quantity < 0 || quantity > open)
                {
                    throw new BusinessException(F("Offen sind noch {0}.", "Only {0} are left open.", Formats.Quantity(open)), FieldOf(line));
                }

                isWhole &= quantity == open;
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
            _made = _target is not null
                ? await DocumentService.ConvertAsync(_document.TypeId, _document.Id, _target, isWhole ? null : [.. parts.Select(part => new SuccessorLineInput(part.Line, part.Quantity))], Attempt)
                : await DocumentService.CreditAsync(_document.TypeId, _document.Id, isWhole ? null : [.. parts.Select(part => new CounterLineInput(part.Line, part.Quantity))], Attempt);
        }

        if (_target is null && TextIn(_reason) is { } reason)
        {
            // the server takes no reason for a credit note: it stands on the paper, where the customer reads it
            var input = DocumentService.InputOf(_made);
            _made = await DocumentService.SaveDraftAsync(_made.TypeId, _made.Id, input with { IntroText = string.IsNullOrWhiteSpace(input.IntroText) ? reason : $"{input.IntroText}\n{reason}" }, _made.Revision, new WriteAttempt());
        }
    }

    protected override void OnSaved(bool isUntouched)
    {
        if (_made is { } made)
        {
            DocumentPages.Replace(this, made);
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
        foreach (var part in open.Where(part => part.Open > 0))
        {
            var line = _document.Lines.FirstOrDefault(known => known.Id == part.LineId);
            var box = Input(new TextBox { Text = Formats.Number(part.Open), Width = 160, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left });
            _parts.Add((part.LineId, part.Open, box));
            var hint = part.Open == part.Quantity ? F("offen: {0} {1}", "open: {0} {1}", Formats.Quantity(part.Open), line?.Unit ?? "") : F("offen: {0} von {1} {2}", "open: {0} of {1} {2}", Formats.Quantity(part.Open), Formats.Quantity(part.Quantity), line?.Unit ?? "");
            _rows.Children.Add(Fields.Add(FieldOf(part.LineId), part.Name, box, hint.Trim()));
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
