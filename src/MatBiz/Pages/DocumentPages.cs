using Avalonia.Controls;
using MatBiz.Contracts.Invoicing;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>
/// The pages of the documents: one list and one form for every type (<see cref="DocumentKinds"/>). What the list, the form and the page of a contact do alike with a document stands here.
/// </summary>
internal static class DocumentPages
{
    public static void Register()
    {
        foreach (var list in DocumentKinds.All.GroupBy(type => type.MenuKey))
        {
            PageRegistry.Register(list.Key, () => new DocumentListPage(list.Key));
        }
    }

    /// <summary>Opens a document; <paramref name="isPreview"/>: at its preview.</summary>
    public static void Open(Control from, InvoiceListItem row, bool isPreview = false) => Ui.MainOf(from)?.OpenRecord(row.TypeId, row.Id);

    /// <summary>Begins a document.</summary>
    public static void OpenNew(Control from, string type, Guid? contact = null)
    {
    }

    /// <summary>Hands the PDF of a document to the program of the system that shows such files.</summary>
    public static async Task OpenPdfAsync(Guid id) =>
        Ui.OpenExternal(await DocumentService.PdfFileAsync(id) ?? throw new BusinessException(T("Die PDF-Datei braucht den Server.", "The PDF file needs the server.")));

    /// <summary>The page that sends a document stands in the browser.</summary>
    public static void Send(InvoiceListItem? row)
    {
        if (DocumentService.SendUrlOf(row) is { } address)
        {
            Ui.OpenExternal(address);
        }
    }
}
