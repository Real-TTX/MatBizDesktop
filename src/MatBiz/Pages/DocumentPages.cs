using Avalonia.Controls;
using MatBiz.Controls;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Shell;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Platform;
using MatDesktop;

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
            var (badge, tone, name) = BadgeOf(list.Key);
            PageRegistry.Register(list.Key, () => new DocumentListPage(list.Key), badge, tone, name);
            foreach (var type in list)
            {
                PageRegistry.RegisterRecord(type.Type, list.Key, id => FormOf(type.Type, id));
            }
        }
    }

    /// <summary>The form of a document: a paper about goods alone has one of its own.</summary>
    private static Control FormOf(string type, Guid id, bool isPreview = false) => DocumentKinds.Of(type).HasPrices ? new DocumentForm(type, id, isPreview: isPreview) : new DeliveryForm(id);

    /// <summary>Opens a document; <paramref name="isPreview"/>: at its preview.</summary>
    public static void Open(Control from, InvoiceListItem row, bool isPreview = false) => OpenForm(from, row.TypeId, FormOf(row.TypeId, row.Id, isPreview));

    /// <summary>Begins a document.</summary>
    public static void OpenNew(Control from, string type, Guid? contact = null) => OpenForm(from, type, new DocumentForm(type, null, contact));

    /// <summary>Begins one with the words and the lines of another.</summary>
    public static void OpenCopy(Control from, DocumentDto document) => OpenForm(from, document.TypeId, new DocumentForm(document.TypeId, null, copyOf: document.Id));

    /// <summary>Shows a form at the entry of the menu its document belongs to. The list it came from chooses the document when the person comes back.</summary>
    public static void OpenForm(Control from, string type, Control form)
    {
        Action<Guid>? choose = from is DocumentListPage list ? list.Choose : null;
        switch (form)
        {
            case DocumentForm document:
                document.Saved = choose;
                break;
            case DeliveryForm delivery:
                delivery.Saved = choose;
                break;
        }

        Ui.MainOf(from)?.Show(DocumentKinds.Of(type).MenuKey, form);
    }

    /// <summary>Goes from a page that made a document to that document: the page itself is no place to come back to.</summary>
    /// <param name="from">The page.</param>
    /// <param name="type">The type of the document.</param>
    /// <param name="made">The document.</param>
    /// <param name="warning">What is still to be done there; null: nothing.</param>
    public static void Replace(Control from, string type, Guid made, string? warning = null)
    {
        if (Ui.MainOf(from) is { } window)
        {
            window.GoBack();
            var form = FormOf(type, made);
            window.Show(DocumentKinds.Of(type).MenuKey, form);
            if (warning is not null)
            {
                ((FormPage)form).Page.Message.Show(warning, MatInfoSeverity.Warning);
            }
        }
    }

    /// <summary>
    /// Prints: at once where the settings name a printer for this kind of document, else after a question that names the usual one. What went wrong or that it is done says the page.
    /// </summary>
    public static async Task PrintAsync(MatPage page, Button button, Guid id)
    {
        if (DocumentService.RowOf(id) is { } known && PrintOptions.Of(known.TypeId) is { Printer: { } chosen } options)
        {
            await SendAsync(page, button, id, options, chosen);
            return;
        }

        if (Printing.DefaultPrinter is not { } printer)
        {
            page.Message.Show(Printing.NoPrinter, MatInfoSeverity.Error);
            return;
        }

        var title = DocumentService.RowOf(id) is { } row ? DocumentService.TitleOf(row) : T("Beleg", "Document");
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(page), F("„{0}“ drucken?", "Print “{0}”?", title), F("Der Beleg geht an „{0}“.", "The document goes to “{0}”.", printer), T("Drucken", "Print"), icon: "print"))
        {
            await SendAsync(page, button, id, new PrintOptions(printer), printer);
        }
    }

    private static async Task SendAsync(MatPage page, Button button, Guid id, PrintOptions options, string printer)
    {
        try
        {
            await PageActions.RunAsync(page, () => PrintQueue.RunAsync(Printing.TaskOf(id, options)), F("An „{0}“ gesendet.", "Sent to “{0}”.", printer), button: button);
        }
        catch (OperationCanceledException)
        {
            // the printer asked where to put the file, and the person thought better of it: nothing went wrong and nothing was sent
        }
    }

    /// <summary>The count at an entry of the menu, from the cache: quotes nobody answered and invoices that are overdue. The other lists keep the one of the server.</summary>
    private static (Func<int?>? Count, MenuBadgeTone Tone, Func<int, string>? Name) BadgeOf(string key) => key switch
    {
        DocumentKinds.QuotesKey => (() => DocumentService.CountAt(key), MenuBadgeTone.Plain, count => F("{0} offen", "{0} open", count)),
        DocumentKinds.InvoicesKey => (() => DocumentService.CountAt(key), MenuBadgeTone.Error, count => F("{0} überfällig", "{0} overdue", count)),
        DocumentKinds.PurchasesKey => (() => DocumentService.CountAt(key), MenuBadgeTone.Plain, count => F("{0} erwartet", "{0} expected", count)),
        _ => (null, MenuBadgeTone.Plain, null),
    };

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
