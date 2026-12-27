using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>Which printer a document goes to on this computer. It belongs to the computer and not to a company: the printers stand beside it.</summary>
public static class PrintSettings
{
    public const int MostCopies = 99;

    /// <summary>The kinds a person sets, in the order of the settings.</summary>
    public static IReadOnlyList<string> Types { get; } = [DocumentKinds.Quote, DocumentKinds.Order, DocumentKinds.Invoice, DocumentKinds.Delivery, DocumentKinds.PurchaseOrder];

    /// <summary>What holds for a type of document. A credit note goes where the invoices go.</summary>
    public static DocumentPrinting Of(string type) => SettingsService.Get().Printing.FirstOrDefault(known => known.Type == KeyOf(type)) ?? new DocumentPrinting { Type = KeyOf(type) };

    /// <summary>Changes one kind and leaves the others.</summary>
    /// <exception cref="BusinessException">The number of copies is none.</exception>
    public static void Set(string type, Func<DocumentPrinting, DocumentPrinting> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var next = change(Of(type)) with { Type = KeyOf(type) };
        if (next.Copies is < 1 or > MostCopies)
        {
            throw new BusinessException(F("Gib 1 bis {0} Exemplare an.", "Enter 1 to {0} copies.", MostCopies), nameof(DocumentPrinting.Copies));
        }

        if (string.IsNullOrWhiteSpace(next.Printer))
        {
            next = next with { Printer = null, Source = null, WhenIssued = false }; // nothing is printed unasked without saying where
        }

        SettingsService.Update(settings => settings with { Printing = [.. settings.Printing.Where(known => known.Type != next.Type), next] });
    }

    private static string KeyOf(string type) => type == DocumentKinds.CreditNote ? DocumentKinds.Invoice : type;
}
