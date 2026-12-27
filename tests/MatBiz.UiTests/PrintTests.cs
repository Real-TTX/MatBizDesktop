using Avalonia.Headless.XUnit;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Contracts.Invoicing;
using MatBiz.Dialogs;
using MatBiz.Domain.Documents;
using MatBiz.Pages;
using MatBiz.Platform;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>Printing without a question, and when a document is issued. Nothing here reaches a printer of this computer.</summary>
public sealed class PrintTests : RecordWorld
{
    private static readonly PaperSource[] Trays = [new("1", "Oben"), new("3", "Unten")];

    public PrintTests()
    {
        SamplePaper.Use();
        Biz.Records().Documents.AddSample();
        Biz.Records().AddStock();
    }

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    [AvaloniaFact]
    public async Task Each_document_kind_goes_to_its_printer_with_its_copies()
    {
        var printer = new MemoryPrinter("Büro") { Others = ["Kasse", "Lager", "Keller", "Archiv", "Einkauf"], Sources = Trays, TakesPdf = true };
        Printing.UseForTests(printer);
        var window = await OpenAsync();
        var kinds = new (string Type, Guid Id, string Printer, string? Source, int Copies)[]
        {
            (DocumentKinds.Quote, SampleCompany.IdOf(SampleCompany.SentQuote), "Kasse", null, 1),
            (DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder), "Lager", "3", 2),
            (DocumentKinds.Invoice, SampleCompany.IdOf(SampleCompany.LatestInvoice), "Archiv", "1", 3),
            (DocumentKinds.Delivery, SampleStock.DraftDelivery, "Keller", null, 4),
            (DocumentKinds.PurchaseOrder, SampleStock.PartlyReceivedOrder, "Einkauf", null, 5),
        };
        foreach (var kind in kinds)
        {
            PrintSettings.Set(kind.Type, known => known with { Printer = kind.Printer, Source = kind.Source, Copies = kind.Copies });
        }

        foreach (var kind in kinds)
        {
            window.OpenRecord(kind.Type, kind.Id);
            await SettledAsync(window);
            var button = window.CurrentPage is DeliveryForm delivery ? delivery.PrintButton : ((DocumentForm)window.CurrentPage!).PrintButton;
            var before = printer.Jobs.Count;
            WindowTests.Click(button);
            await TestData.UntilAsync(() => printer.Jobs.Count == before + 1);
            Assert.Null(ConfirmDialog.Current); // nobody is asked
            var job = printer.Jobs[^1];
            Assert.Equal((kind.Printer, kind.Source, kind.Copies), (job.Printer, job.Source, job.Copies));
            await SettledAsync(window);
        }

        // a kind without a printer still asks
        PrintSettings.Set(DocumentKinds.Order, known => known with { Printer = null });
        window.OpenRecord(DocumentKinds.Order, SampleCompany.IdOf(SampleCompany.OpenOrder));
        await SettledAsync(window);
        WindowTests.Click(((DocumentForm)window.CurrentPage!).PrintButton);
        await AnswerAsync(false);
        Assert.Equal(kinds.Length, printer.Jobs.Count);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Issuing_prints_when_the_option_is_on_and_a_failed_print_changes_nothing_on_the_document()
    {
        NoticeWindows.Start(navigate => { });
        NoticeSources.Start();
        var window = await OpenAsync();
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Büro", Copies = 2, WhenIssued = true });
        var first = await IssueAsync(window);
        await PrintQueue.SettledAsync();
        var job = Assert.Single(Data.Printer.Jobs);
        Assert.Equal(("Büro", 2), (job.Printer, job.Copies));
        Assert.Contains(first.Number!, job.Title, StringComparison.Ordinal);

        // the printer is out of order: the invoice is as issued as the other one
        Data.Printer.Fault = new InvalidOperationException("out of paper");
        var second = await IssueAsync(window);
        await TestData.UntilAsync(() => window.PrintFailureBar.IsVisible);
        Assert.Equal((DocumentPhase.Issued, second.Revision), (Biz.Records().Documents.Find(second.Id).Phase, Biz.Records().Documents.Find(second.Id).Revision));
        Assert.Contains(second.Number!, window.PrintFailureBar.Text, StringComparison.Ordinal);
        Assert.Contains("„Büro“ hat den Auftrag nicht angenommen.", window.PrintFailureBar.Text, StringComparison.Ordinal);
        await TestData.UntilAsync(() => Data.Shown.Count == 1);
        Assert.Contains(second.Number!, Data.Shown[0].Notice.Title, StringComparison.Ordinal);
        TestData.Keep(window, "print-failed");
        var calls = Biz.Calls.Count(call => call.IdempotencyKey is not null);

        // "Erneut drucken" prints it, and only that
        Data.Printer.Fault = null;
        WindowTests.Click(window.PrintFailureBar.RetryButton);
        await TestData.UntilAsync(() => Data.Printer.Jobs.Count == 2);
        await TestData.UntilAsync(() => !window.PrintFailureBar.IsVisible);
        Assert.Contains(second.Number!, Data.Printer.Jobs[1].Title, StringComparison.Ordinal);
        Assert.Equal(calls, Biz.Calls.Count(call => call.IdempotencyKey is not null));

        // the switch off: issued and not printed
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { WhenIssued = false });
        await IssueAsync(window);
        await PrintQueue.SettledAsync();
        Assert.Equal(2, Data.Printer.Jobs.Count);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_job_of_another_company_is_not_printed()
    {
        var window = await OpenAsync();
        var hold = new TaskCompletionSource();
        PrintQueue.Enqueue(new PrintTask("Zuerst", null, _ => hold.Task));
        PrintQueue.Enqueue(Printing.TaskOf(SampleCompany.IdOf(SampleCompany.LatestInvoice)));
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        hold.SetResult();
        await PrintQueue.SettledAsync();
        await TestData.UntilAsync(() => PrintQueue.Failures.Count == 1);
        Assert.Equal("Der Beleg gehört zu einer anderen Firma.", PrintQueue.Failures[0].Reason);
        Assert.Empty(Data.Printer.Jobs);
        WindowTests.Close(window);
    }

    [Fact]
    public void The_wishes_stand_where_Windows_reads_them()
    {
        var mode = new byte[220];
        PrintPages.Wish(mode, "3", 2, new PaperSize(57, 32));
        Assert.Equal((3, 2, 1, 256, 320, 570), (Short(88), Short(86), Short(100), Short(78), Short(80), Short(82)));
        Assert.Equal(0x200u | 0x100 | 0x8000 | 0x2 | 0x4 | 0x8, BitConverter.ToUInt32(mode, 72));
        var untouched = new byte[220];
        PrintPages.Wish(untouched, null, 1, null);
        Assert.All(untouched, part => Assert.Equal(0, part)); // what nobody wishes the printer decides

        int Short(int place) => BitConverter.ToInt16(mode, place);
    }

    [Fact]
    public void The_trays_and_printers_are_read_from_what_the_systems_say()
    {
        var names = new ushort[48];
        "Oben".Select(letter => (ushort)letter).ToArray().CopyTo(names, 0);
        Assert.Equal([new PaperSource("1", "Oben"), new PaperSource("259", "259")], PrintPages.SourcesIn([1, 259], names));

        Assert.Equal(["Brother_HL", "Zebra"], CupsPrinting.NamesIn("Brother_HL accepting requests since Mon\nZebra accepting requests since Tue\n"));
        Assert.Equal([new PaperSource("Auto", "Auto"), new PaperSource("Tray1", "Tray1")], CupsPrinting.SourcesIn("PageSize/Media Size: *A4 A5\nInputSlot/Media Source: *Auto Tray1\n"));
        Assert.Equal(["-P", "Zebra", "-T", "Etiketten", "-#", "2", "-o", "collate=true", "-o", "InputSlot=Tray1", "-o", "media=Custom.57x32mm", "-o", "print-scaling=none"],
            CupsPrinting.ArgumentsOf(new PrintJob("Zebra", "Etiketten", [], null) { Copies = 2, Source = "Tray1", Paper = new PaperSize(57, 32) }));
        Assert.Equal(["-P", "Büro", "-T", "Rechnung"], CupsPrinting.ArgumentsOf(new PrintJob("Büro", "Rechnung", [], null)));
    }

    /// <summary>On a Mac the labels go as a PDF with a page of the size of the label.</summary>
    [AvaloniaFact]
    public async Task Pictures_become_a_PDF_of_their_size()
    {
        Session.OpenSample();
        var label = PrintPages.Decode(await LabelService.RenderAsync(SampleCompany.Items()[0], LabelFormats.All[0], 300));
        var pdf = PicturePdf.Of([label, label], 300);
        var words = System.Text.Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-", words, StringComparison.Ordinal);
        Assert.EndsWith("%%EOF", words.TrimEnd(), StringComparison.Ordinal);
        Assert.Equal(2, words.Split("/Type /Page ").Length - 1 + (words.Split("/Type /Page/").Length - 1));
        Assert.Contains("/MediaBox [0 0 161", words, StringComparison.Ordinal); // 57 mm are 161.6 points
    }

    private async Task<Contracts.Documents.DocumentDto> IssueAsync(MainWindow window)
    {
        var draft = Biz.Records().Documents.Add(DocumentKinds.Invoice, DocumentService.InputOf(Biz.Records().Documents.Find(SampleCompany.IdOf(SampleCompany.LatestInvoice))) with { DocumentDate = null });
        Assert.True(await SyncService.SyncNowAsync());
        window.OpenRecord(DocumentKinds.Invoice, draft.Id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        await TestData.UntilAsync(() => form.ActionButton(InvoiceActions.Issue) is not null);
        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => Biz.Records().Documents.Find(draft.Id).Phase == DocumentPhase.Issued);
        await SettledAsync(window);
        return Biz.Records().Documents.Find(draft.Id);
    }
}
