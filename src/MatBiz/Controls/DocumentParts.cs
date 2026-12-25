using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Core.Business;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>A step in the chain of a document: what it became and what it came from. <paramref name="IsCurrent"/>: the document one looks at.</summary>
internal sealed record ChainStep(string Type, Guid Id, string Name, string Title, DateOnly? Date, bool IsCurrent, string Icon);

/// <summary>What the list, the details beside it and the form of a document draw alike.</summary>
internal static class DocumentParts
{
    public static MatStatePill Pill(DocumentStateLook look, bool isLarge = false) => new(look.Name, look.Icon, ToneOf(look.Tone), isLarge);

    public static MatTone ToneOf(DocumentTone tone) => tone switch
    {
        DocumentTone.Info => MatTone.Info,
        DocumentTone.Success => MatTone.Success,
        DocumentTone.Warning => MatTone.Warning,
        DocumentTone.Danger => MatTone.Danger,
        _ => MatTone.Muted,
    };

    /// <summary>The chain with the document itself in its place: what was before it, itself, what came of it, and what took it back.</summary>
    public static IReadOnlyList<ChainStep> StepsOf(InvoiceListItem row, DocumentChainDto chain)
    {
        ChainStep Step(DocumentChainItem item) => new(item.TypeId, item.Id, DocumentService.NameOf(item.TypeId, item.Kind), item.Number ?? T("Entwurf", "Draft"), item.DocumentDate, IsCurrent: false,
            DocumentKinds.Find(item.TypeId)?.Icon ?? "file-text");
        return
        [
            .. chain.Predecessors.Select(Step),
            new ChainStep(row.TypeId, row.Id, DocumentService.NameOf(row.TypeId, row.Kind), row.Number ?? T("Entwurf", "Draft"), row.DocumentDate, IsCurrent: true, DocumentKinds.Find(row.TypeId)?.Icon ?? "file-text"),
            .. chain.Successors.Select(Step),
            .. chain.Counters.Select(Step),
        ];
    }

    /// <summary>The steps as rows; each but the current one is a button that leads there.</summary>
    /// <param name="steps">The steps.</param>
    /// <param name="open">Opens a document of the chain.</param>
    /// <param name="last">What stands below them in words (what is still to be paid); null: nothing.</param>
    public static StackPanel Chain(IReadOnlyList<ChainStep> steps, Action<ChainStep> open, string? last = null)
    {
        var rows = new StackPanel { Spacing = 2 };
        foreach (var step in steps)
        {
            var words = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            words.Children.Add(Ui.Cell(new MatIcon { Icon = step.Icon, Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, step.IsCurrent ? "Mat.AccentText" : "Mat.TextMuted"), 0, 0));
            var title = new TextBlock { Text = $"{step.Name} {step.Title}", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            title.FontWeight = step.IsCurrent ? FontWeight.SemiBold : FontWeight.Normal;
            words.Children.Add(Ui.Cell(title, 0, 1));
            var day = Ui.Colored(Formats.Date(step.Date), "Mat.TextMuted");
            day.FontWeight = FontWeight.Normal; // a button would make it bold
            words.Children.Add(Ui.Cell(day, 0, 2));
            if (step.IsCurrent)
            {
                rows.Children.Add(new Border { Child = words, Padding = new Thickness(8, 6) }.Use(Border.BackgroundProperty, "Mat.AccentSoft").Use(Border.CornerRadiusProperty, "Mat.RadiusSm"));
                continue;
            }

            var button = new Button { Content = words, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6), Theme = Ui.Theme("MatButton.Ghost") };
            AutomationProperties.SetName(button, F("{0} {1} öffnen", "Open {0} {1}", step.Name, step.Title));
            button.Click += (_, _) => open(step);
            rows.Children.Add(button);
        }

        if (last is not null)
        {
            rows.Children.Add(new TextBlock { Text = last, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(34, 6, 8, 0) }.Themed("MatText.Muted"));
        }

        return rows;
    }

    /// <summary>What an invoice still waits for ("Offen: 3.867,50 € bis 28.12.2026"); null: nothing.</summary>
    public static string? OpenText(InvoiceListItem row) => !DocumentService.IsOpen(row) ? null
        : row.DueDate is { } due ? F("Offen: {0} bis {1}", "Outstanding: {0} by {1}", Formats.Money(row.Open, row.Currency), Formats.Date(due))
        : F("Offen: {0}", "Outstanding: {0}", Formats.Money(row.Open, row.Currency));

    /// <summary>"in 14 Tagen", "heute", "seit 9 Tagen".</summary>
    public static string DaysTo(DateOnly day)
    {
        var days = day.DayNumber - Core.Infrastructure.AppClock.Today.DayNumber;
        return days switch
        {
            0 => T("heute", "today"),
            1 => T("morgen", "tomorrow"),
            -1 => T("seit gestern", "since yesterday"),
            > 0 => F("in {0} Tagen", "in {0} days", days),
            _ => F("seit {0} Tagen", "{0} days ago", -days),
        };
    }

    public static string NameOf(EInvoiceFormat format) => format == EInvoiceFormat.XRechnung ? "XRechnung" : "ZUGFeRD";

    /// <summary>A lock and the sentence that the document is final.</summary>
    public static Control FinalNote(DocumentDto document)
    {
        var issued = document.IssuedAt is { } at ? Formats.Date(DateOnly.FromDateTime(DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime())) : Formats.Date(document.DocumentDate);
        var text = document.TypeId == DocumentKinds.Invoice && document.Phase == DocumentPhase.Issued
            ? F("Festgeschrieben am {0}. Korrigiert wird mit einer Gutschrift.", "Final since {0}. Corrections are made with a credit note.", issued)
            : F("Festgeschrieben am {0}.", "Final since {0}.", issued);
        var note = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        note.Children.Add(Ui.Cell(new MatIcon { Icon = "lock", Size = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"), 0, 0));
        note.Children.Add(Ui.Cell(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"), 0, 1));
        return note;
    }
}
