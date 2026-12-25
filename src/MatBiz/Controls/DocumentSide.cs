using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Business;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// What stands beside a document in a wide window: its customer with what is still open, what is missing before it can be issued, the stock of the goods of an order, the documents before and after it,
/// and that it is final.
/// </summary>
internal sealed class DocumentSide : UserControl
{
    private readonly StackPanel _cards = new() { Spacing = 14, Width = 256, Margin = new Thickness(20, 0, 0, 0) };
    private readonly Action<Guid> _openContact;
    private readonly Action<ChainStep> _open;

    /// <param name="openContact">Opens the page of a customer.</param>
    /// <param name="open">Opens a document of the chain.</param>
    public DocumentSide(Action<Guid> openContact, Action<ChainStep> open)
    {
        (_openContact, _open) = (openContact, open);
        Content = new ScrollViewer { Content = _cards, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    /// <summary>The words of the card of the customer, for the tests.</summary>
    internal IReadOnlyList<string> CustomerLines { get; private set; } = [];

    /// <summary>What is missing before it can be issued.</summary>
    internal IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>What the card of the stock says of each item; null: there is no such card.</summary>
    internal IReadOnlyList<(string Name, decimal Available, decimal Reserved, bool IsShort)>? StockCard { get; private set; }

    /// <summary>The documents before and after it, itself among them.</summary>
    internal IReadOnlyList<ChainStep> Steps { get; private set; } = [];

    /// <param name="type">The type of the document.</param>
    /// <param name="document">The document as the server has it; null: a new one.</param>
    /// <param name="input">What stands in the form.</param>
    /// <param name="chain">Its chain; null: not known.</param>
    public void Show(DocumentTypeInfo type, DocumentDto? document, DocumentInput input, DocumentChainDto? chain)
    {
        _cards.Children.Clear();
        _cards.Children.Add(Card(type.PartnerName, Customer(type, input)));
        Problems = document is { Phase: DocumentPhase.Draft } ? [.. document.Problems.Where(problem => problem.Blocking).Select(problem => problem.Text).Distinct(StringComparer.Ordinal)] : [];
        if (Problems.Count > 0)
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var problem in Problems)
            {
                list.Children.Add(new TextBlock { Text = problem, TextWrapping = TextWrapping.Wrap });
            }

            _cards.Children.Add(Card(T("Das fehlt noch", "Still missing"), list));
        }

        StockCard = type.Type == DocumentKinds.Order && document?.Phase != DocumentPhase.Cancelled && document?.State is not (OrderStates.Delivered or OrderStates.Completed) && StockService.IsReadable
            ? StockOf(input, document?.State) : null; // nothing is wanted any more of one that is delivered
        if (StockCard is { Count: > 0 } goods)
        {
            _cards.Children.Add(Card(T("Lager", "Stock"), Goods(goods, document?.Phase == DocumentPhase.Issued)));
        }

        Steps = document is not null && chain is not null && DocumentService.RowOf(document.Id) is { } row ? DocumentParts.StepsOf(row, chain) : [];
        if (Steps.Count > 1)
        {
            _cards.Children.Add(Card(T("Belegkette", "Chain"), DocumentParts.Chain(Steps, _open, isNarrow: true)));
        }

        if (document is { Phase: not DocumentPhase.Draft })
        {
            _cards.Children.Add(DocumentParts.FinalNote(document));
        }
    }

    private static Border Card(string title, Control content)
    {
        var heading = Ui.Text(title, weight: FontWeight.SemiBold);
        AutomationProperties.SetHeadingLevel(heading, 2);
        return Ui.Card(new StackPanel { Spacing = 10, Children = { heading, content } }, new Thickness(16));
    }

    /// <summary>
    /// What the cache knows of the goods in the lines: an item in two lines is one entry. A confirmed order holds its goods, and what it holds is not available any more: it is enough when that and
    /// the rest cover the lines. How much of an order in part delivered is still to go only the server knows; then it is short when more is held than there is.
    /// </summary>
    private static List<(string Name, decimal Available, decimal Reserved, bool IsShort)> StockOf(DocumentInput input, string? state) =>
    [
        .. (input.Lines ?? []).Where(line => line.ItemId is not null).GroupBy(line => line.ItemId!.Value).Select(lines => (Item: ItemService.Find(lines.Key), Wanted: lines.Sum(line => line.Quantity)))
            .Where(line => StockService.IsTracked(line.Item)).Select(line =>
            {
                var level = StockService.LevelOf(line.Item!.Id);
                var (available, held) = (level?.Available ?? 0, Math.Min(line.Wanted, level?.Reserved ?? 0));
                return (line.Item.Name, available, held, state switch
                {
                    OrderStates.Confirmed => available + held < line.Wanted,
                    OrderStates.PartlyDelivered => available < 0,
                    _ => available < line.Wanted,
                });
            }),
    ];

    /// <param name="goods">The items.</param>
    /// <param name="isConfirmed">The order holds what it needs: a draft and an offer hold nothing.</param>
    private static StackPanel Goods(IReadOnlyList<(string Name, decimal Available, decimal Reserved, bool IsShort)> goods, bool isConfirmed)
    {
        var rows = new StackPanel { Spacing = 10 };
        foreach (var (name, available, reserved, isShort) in goods)
        {
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            head.Children.Add(Ui.Cell(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis }, 0, 0));
            if (isShort)
            {
                head.Children.Add(Ui.Cell(new MatStatePill(T("knapp", "short"), "alert", MatTone.Warning) { VerticalAlignment = VerticalAlignment.Top }, 0, 1));
            }

            var text = F("verfügbar {0}", "{0} available", Formats.Quantity(available)) + (isConfirmed && reserved > 0 ? " · " + F("reserviert {0}", "{0} reserved", Formats.Quantity(reserved)) : "");
            rows.Children.Add(new StackPanel { Spacing = 2, Children = { head, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted") } });
        }

        return rows;
    }

    private StackPanel Customer(DocumentTypeInfo type, DocumentInput input)
    {
        var rows = new StackPanel { Spacing = 6 };
        var lines = new List<string>();
        CustomerLines = lines;
        if (input.Contact is not { Name.Length: > 0 } contact)
        {
            rows.Children.Add(Ui.Text(T("Noch keiner gewählt", "None chosen yet"), "MatText.Muted"));
            return rows;
        }

        var avatar = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
            Child = new TextBlock { Text = InitialsOf(contact.Name), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.AccentText"),
        }.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        var name = new TextBlock { Text = contact.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var kind = Ui.Text(string.Join(" · ", new[] { contact.Number, type.IsPurchase ? null : contact.IsBusiness ? T("Geschäftskunde", "Business customer") : T("Privatkunde", "Private customer") }.Where(word => !string.IsNullOrWhiteSpace(word))), "MatText.Muted");
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 4) };
        head.Children.Add(Ui.Cell(avatar, 0, 0));
        head.Children.Add(Ui.Cell(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, kind } }, 0, 1));
        rows.Children.Add(head);
        lines.Add(contact.Name);
        Add(input.BillingAddress?.Street);
        Add(string.Join(' ', new[] { input.BillingAddress?.PostalCode, input.BillingAddress?.City }.Where(word => !string.IsNullOrWhiteSpace(word))));
        Add(contact.Email);
        if (input.ContactId is { } id)
        {
            if (!type.IsPurchase && DocumentService.OpenOf(id) is { } open)
            {
                var text = open.Count == 1 ? F("Offen: {0} aus 1 Rechnung", "Outstanding: {0} from 1 invoice", Formats.Money(open.Amount, open.Currency))
                    : F("Offen: {0} aus {1} Rechnungen", "Outstanding: {0} from {1} invoices", Formats.Money(open.Amount, open.Currency), open.Count);
                rows.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                lines.Add(text);
            }

            var button = Ui.Button("user", F("{0} öffnen", "Open {0}", Core.Infrastructure.CoreLanguage.IsGerman ? type.PartnerName : type.PartnerName.ToLowerInvariant()));
            (button.HorizontalAlignment, button.Margin) = (HorizontalAlignment.Left, new Thickness(0, 6, 0, 0));
            button.Click += (_, _) => _openContact(id);
            rows.Children.Add(button);
        }

        return rows;

        void Add(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                rows.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
                lines.Add(text);
            }
        }
    }

    private static string InitialsOf(string name) =>
        string.Concat(name.Split([' ', '-', '&'], StringSplitOptions.RemoveEmptyEntries).Where(word => char.IsLetter(word[0])).Take(2).Select(word => char.ToUpperInvariant(word[0])));
}
