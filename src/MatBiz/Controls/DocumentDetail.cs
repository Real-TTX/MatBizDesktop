using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// The document chosen in a list, beside it: its first page small, its facts and its chain. It only shows. What the list knows stands there at once; the picture, the e-invoice and the chain come
/// from the server a moment later, or stay away without it.
/// </summary>
internal sealed class DocumentDetail : UserControl
{
    /// <summary>Somebody who goes through a list with the arrow keys asks for nothing on the way.</summary>
    private static readonly TimeSpan Glance = TimeSpan.FromMilliseconds(200);

    private readonly FreshAnswer _fresh;
    private readonly Action<string, Guid> _open;
    private readonly Action<InvoiceListItem> _preview;
    private InvoiceListItem? _row;
    private DocumentDto? _document;
    private DocumentChainDto? _chain;
    private DocumentSheet? _page;

    /// <param name="open">Opens a document.</param>
    /// <param name="preview">Opens a document at its preview.</param>
    public DocumentDetail(Action<string, Guid> open, Action<InvoiceListItem> preview)
    {
        (_open, _preview) = (open, preview);
        Content = Pane;
        Pane.OpenRequested += (_, _) =>
        {
            if (_row is { } row)
            {
                _open(row.TypeId, row.Id);
            }
        };
        _fresh = new FreshAnswer(this, AskAsync);
        Draw();
    }

    internal MatDetailPane Pane { get; } = new();

    internal bool IsLoading => _fresh.IsAsking && IsEffectivelyVisible;

    /// <summary>The document it shows.</summary>
    internal InvoiceListItem? Row => _row;

    internal DocumentSheet? Page => _page;

    internal IReadOnlyList<ChainStep> Steps => _row is { } row && _chain is { } chain ? DocumentParts.StepsOf(row, chain) : [];

    public void Show(InvoiceListItem? row)
    {
        if (Equals(row, _row))
        {
            return;
        }

        var isOther = row?.Id != _row?.Id;
        _row = row;
        if (isOther)
        {
            (_document, _chain, _page) = (row is null || DocumentKinds.Find(row.TypeId) is not { HasPrices: true } ? null : DocumentService.Find(row.Id, row.TypeId), null, null);
        }

        Draw();
        if (row is not null)
        {
            _fresh.Ask(isOther);
        }
    }

    private async Task AskAsync(CancellationToken ct)
    {
        if (_row is not { } row)
        {
            return;
        }

        if (DocumentKinds.Find(row.TypeId) is not { HasPrices: true })
        {
            return; // the server has no picture and no chain of it
        }

        await Task.Delay(Glance, ct);
        var page = DocumentService.PreviewAsync(row.Id, 1, ct);
        var document = DocumentService.FreshAsync(row.Id, row.TypeId, ct);
        var chain = DocumentService.ChainAsync(row.Id, row.TypeId, ct);
        await Task.WhenAll(page, document, chain);
        ct.ThrowIfCancellationRequested();
        if (_row?.Id != row.Id)
        {
            return;
        }

        var before = (_page, _document, _chain);
        _page = (await page).Value ?? _page;
        _document = (await document).Value ?? DocumentService.Find(row.Id, row.TypeId) ?? _document;
        _chain = (await chain).Value ?? _chain;
        if (before != (_page, _document, _chain))
        {
            Draw();
        }
    }

    private void Draw()
    {
        Pane.ClearSections();
        Pane.OpenButton.IsVisible = _row is not null;
        if (_row is not { } row)
        {
            (Pane.Kind, Pane.Title) = (null, T("Nichts ausgewählt", "Nothing chosen"));
            return;
        }

        (Pane.Kind, Pane.Title) = (DocumentService.NameOf(row.TypeId, row.Kind), DocumentService.NumberOf(row));
        Pane.AddSection(null, PaperCard(row)).AddSection(null, Facts(row));
        if (_chain is { } chain && DocumentParts.StepsOf(row, chain) is { } steps && (steps.Count > 1 || DocumentService.IsOpen(row)))
        {
            Pane.AddSection(T("Belegkette", "Chain"), DocumentParts.Chain(steps, step => _open(step.Type, step.Id), DocumentParts.OpenText(row)));
        }

        if (_document is { Phase: not DocumentPhase.Draft } document)
        {
            Pane.AddSection(null, DocumentParts.FinalNote(document));
        }
    }

    private Border PaperCard(InvoiceListItem row)
    {
        var sheet = new Border { Width = 92, Height = 130, VerticalAlignment = VerticalAlignment.Top };
        if (_page is { } page && PaperView.Picture(page.Image) is { } picture)
        {
            sheet.Child = PaperView.Sheet(picture, 92);
            (sheet.Height, sheet.MaxHeight) = (double.NaN, 132);
        }
        else
        {
            sheet.Use(Border.BackgroundProperty, "Mat.Surface3").Use(Border.CornerRadiusProperty, "Mat.RadiusSm");
            sheet.Child = new MatIcon { Icon = "file-text", Size = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        }

        var words = new StackPanel { Spacing = 4 };
        words.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(row.Subject) ? DocumentService.NameOf(row.TypeId, row.Kind) : row.Subject, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        if (_page is { } known)
        {
            words.Children.Add(Small(known.Pages == 1 ? T("1 Seite", "1 page") : F("{0} Seiten", "{0} pages", known.Pages)));
        }

        if (_document is { EInvoiceFormat: not EInvoiceFormat.None and var format, Phase: not DocumentPhase.Draft })
        {
            words.Children.Add(Small(DocumentParts.PlaceOf(format)));
        }

        if (DocumentKinds.Find(row.TypeId) is { HasPrices: true } && Outbox.ShownOf(row.Id) is null)
        {
            var button = Ui.Button("eye", T("Vorschau", "Preview"));
            (button.Margin, button.HorizontalAlignment) = (new Thickness(0, 6, 0, 0), HorizontalAlignment.Left);
            button.Click += (_, _) => _preview(row);
            words.Children.Add(button);
        }

        var card = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
        card.Children.Add(Ui.Cell(sheet, 0, 0));
        card.Children.Add(Ui.Cell(words, 0, 1));
        return Ui.Card(card, new Thickness(14));

        static TextBlock Small(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
    }

    private static StackPanel Facts(InvoiceListItem row)
    {
        var rows = new StackPanel { Spacing = 8 };
        void Add(string label, string? note, Control value)
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
            line.Children.Add(Ui.Cell(Ui.Text(label, "MatText.Muted"), 0, 0));
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            if (note is not null)
            {
                right.Children.Add(Ui.Text(note, "MatText.Muted"));
            }

            right.Children.Add(value);
            line.Children.Add(Ui.Cell(right, 0, 1));
            rows.Children.Add(line);
        }

        var name = Ui.Text(row.ContactName ?? "–", weight: FontWeight.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        (name.MaxWidth, name.MaxLines) = (210, 1);
        ToolTip.SetTip(name, row.ContactName);
        var type = DocumentKinds.Find(row.TypeId);
        Add(type?.PartnerName ?? T("Kunde", "Customer"), null, name);
        Add(T("Datum", "Date"), null, Ui.Text(row.DocumentDate is { } date ? Formats.Date(date) : "–"));
        if (row.DueDate is { } due && DocumentKinds.Find(row.TypeId)?.HasDueDate == true)
        {
            Add(T("Fällig", "Due"), DocumentService.IsOpen(row) ? DocumentParts.DaysTo(due) : null, Ui.Text(Formats.Date(due)));
        }

        if (row.ValidUntil is { } until)
        {
            Add(T("Gültig bis", "Valid until"), row.State == Contracts.Sales.QuoteStates.Sent ? DocumentParts.DaysTo(until) : null, Ui.Text(Formats.Date(until)));
        }

        if (type?.HasPrices != false)
        {
            Add(T("Netto", "Net"), null, Ui.Text(Formats.Money(row.NetTotal, row.Currency)));
            Add(T("Brutto", "Gross"), null, Ui.Text(Formats.Money(row.GrossTotal, row.Currency), weight: FontWeight.SemiBold));
        }

        Add(T("Status", "Status"), row.LastSentDate is { } sent ? Formats.Date(sent) : null, DocumentParts.Pill(DocumentService.LookOf(row)));
        return rows;
    }
}
