using Avalonia.Headless.XUnit;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Contracts.Client;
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

    [AvaloniaFact]
    public async Task Printed_again_goes_to_the_printer_that_is_chosen_now()
    {
        var printer = new MemoryPrinter("Büro") { Others = ["Keller"], TakesPdf = true, Fault = new InvalidOperationException("out of paper") };
        Printing.UseForTests(printer);
        var window = await OpenAsync();
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Büro", Copies = 2, WhenIssued = true });
        await IssueAsync(window);
        await TestData.UntilAsync(() => window.PrintFailureBar.IsVisible);
        printer.Fault = null;
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Keller", Source = "3", Copies = 1 });
        WindowTests.Click(window.PrintFailureBar.RetryButton);
        await TestData.UntilAsync(() => printer.Jobs.Count == 1);
        Assert.Equal(("Keller", "3", 1), (printer.Jobs[0].Printer, printer.Jobs[0].Source, printer.Jobs[0].Copies));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Ending_with_something_at_the_printer_waits_or_ends_at_once()
    {
        var window = await OpenAsync();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        var hold = new TaskCompletionSource();
        PrintQueue.Enqueue(new PrintTask("Eins", null, _ => hold.Task));
        PrintQueue.Enqueue(new PrintTask("Zwei", null, _ => Task.CompletedTask));
        window.Quit();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Equal("Noch 2 Belege werden gedruckt", ConfirmDialog.Current!.Title);
        TestData.Keep(ConfirmDialog.Current, "still-printing");
        window.Quit(); // asked once
        await AnswerAsync(false);
        Assert.Equal((0, true), (exits, ConfirmDialog.Current is null));

        // the printer is through: it ends by itself
        window.Quit();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        hold.SetResult();
        await TestData.UntilAsync(() => exits == 1);
        Assert.Null(ConfirmDialog.Current);

        // something is not printed: it stays and says so
        hold = new TaskCompletionSource();
        PrintQueue.Enqueue(new PrintTask("Drei", null, _ => hold.Task));
        window.Quit();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        hold.SetException(new BusinessException("kein Papier"));
        await TestData.UntilAsync(() => ConfirmDialog.Current is null && window.PrintFailureBar.IsVisible);
        Assert.Equal(1, exits);

        // or the person ends it at once
        hold = new TaskCompletionSource();
        PrintQueue.Enqueue(new PrintTask("Vier", null, _ => hold.Task));
        window.Quit();
        await AnswerAsync(true);
        Assert.Equal(2, exits);
        hold.SetResult();
        await PrintQueue.SettledAsync();
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_was_not_printed_stands_there_after_the_next_start()
    {
        Data.Printer.Fault = new InvalidOperationException("out of paper");
        var window = await OpenAsync();
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Büro", WhenIssued = true });
        var invoice = await IssueAsync(window);
        await TestData.UntilAsync(() => window.PrintFailureBar.IsVisible);
        var hold = new TaskCompletionSource();
        PrintQueue.Enqueue(Printing.TaskOf(SampleCompany.IdOf(SampleCompany.LatestInvoice)) with { Work = _ => hold.Task }); // the program ends in the middle of this one
        Assert.Equal([invoice.Id, SampleCompany.IdOf(SampleCompany.LatestInvoice)], PrintStore.All().Select(note => note.Document));

        PrintQueue.Reset(); // the next start
        Assert.Empty(PrintQueue.Failures);
        Printing.Restore();
        Printing.Restore(); // each one once
        await TestData.UntilAsync(() => window.PrintFailureBar.Text?.StartsWith("2 Belege", StringComparison.Ordinal) == true);
        TestData.Keep(window, "print-restored");
        PrintQueue.Drop(PrintQueue.Failures[1]);
        await TestData.UntilAsync(() => window.PrintFailureBar.Text?.Contains(invoice.Number!, StringComparison.Ordinal) == true);
        Data.Printer.Fault = null;
        WindowTests.Click(window.PrintFailureBar.RetryButton);
        await TestData.UntilAsync(() => Data.Printer.Jobs.Count == 1 && !window.PrintFailureBar.IsVisible);
        Assert.Equal("Büro", Data.Printer.Jobs[0].Printer);
        Assert.Empty(PrintStore.All());

        // the connection is gone, and its documents with it
        PrintStore.Save(new PrintNote(Guid.NewGuid(), SampleCompany.Id, DocumentKinds.Invoice, invoice.Id));
        Printing.Restore();
        Assert.Empty(PrintStore.All());
        Assert.Empty(PrintQueue.Failures);
        WindowTests.Close(window);
    }

    /// <summary>The server issued the invoice and its answer got lost, twice: nobody knows, until the stream brings it.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_issue_without_an_answer_is_printed_once_when_it_was_this_one(bool isMine)
    {
        var window = await OpenAsync();
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Büro", WhenIssued = true });
        var draft = await DraftAsync();
        window.OpenRecord(DocumentKinds.Invoice, draft.Id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        await TestData.UntilAsync(() => form.ActionButton(InvoiceActions.Issue) is not null);
        var name = $"POST invoicing/invoices/{draft.Id:D}/actions/issue";
        if (isMine)
        {
            Biz.LostAnswers = 2;
        }
        else
        {
            (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (System.Net.HttpStatusCode.BadGateway, name, null); // a proxy, and MatBiz never heard of it
        }

        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => Biz.CallsOf(name).Count >= 1 && form.Page.Message.HasMessage);
        var asked = Biz.CallsOf(name).Count;
        if (!isMine)
        {
            Assert.Equal(DocumentPhase.Draft, Biz.Records().Documents.Find(draft.Id).Phase);
            Biz.Trouble = null;
            Biz.Records().Documents.Change(draft.Id, known => known with { Phase = DocumentPhase.Issued, State = InvoiceStates.Issued, Number = "RE-9999" }); // somebody else
        }

        window.ShowToday(); // the form need not be there any more
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => DocumentService.RowOf(draft.Id) is { Phase: DocumentPhase.Issued });
        if (isMine)
        {
            await TestData.UntilAsync(() => Data.Printer.Jobs.Count == 1);
        }
        else
        {
            await TestData.UntilAsync(() => Biz.CallsOf(name).Count > asked); // it was asked
        }

        await SyncService.SyncNowAsync();
        await SettledAsync(window);
        await PrintQueue.SettledAsync();
        Assert.Equal(isMine ? 1 : 0, Data.Printer.Jobs.Count);
        var calls = Biz.CallsOf(name).Count;
        Biz.Records().Documents.Change(draft.Id, known => known with { Subject = "news" });
        await SyncService.SyncNowAsync();
        await SettledAsync(window);
        Assert.Equal(calls, Biz.CallsOf(name).Count); // and never again
        WindowTests.Close(window);
    }

    /// <summary>The server takes long and the person presses again as the page says: the page and the watch hear of the same yes then, in whatever order, and one paper comes out.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_page_and_the_watch_print_one_paper_together(bool isWatchFirst)
    {
        var window = await OpenAsync();
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Büro", WhenIssued = true });
        var draft = await DraftAsync();
        window.OpenRecord(DocumentKinds.Invoice, draft.Id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        await TestData.UntilAsync(() => form.ActionButton(InvoiceActions.Issue) is not null);
        var name = $"POST invoicing/invoices/{draft.Id:D}/actions/issue";
        (Biz.Trouble, Biz.TroubleOnly, Biz.TroubleCode) = (System.Net.HttpStatusCode.Conflict, name, ApiCodes.IdempotencyInProgress);
        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => form.Page.Message.HasMessage && form.ActionButton(InvoiceActions.Issue) is { IsEffectivelyEnabled: true });
        var asked = Biz.CallsOf(name).Count;
        Biz.Trouble = null;

        var page = Biz.HoldCall(name); // the server does it now, and its answer takes its time
        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => Biz.CallsOf(name).Count == asked + 1);
        var watch = Biz.HoldCall(name);
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => Biz.CallsOf(name).Count == asked + 2);
        Assert.Single(Biz.CallsOf(name).Skip(asked).Select(call => call.IdempotencyKey).Distinct());
        Assert.Empty(Data.Printer.Jobs);
        (isWatchFirst ? watch : page).SetResult();
        await TestData.UntilAsync(() => Data.Printer.Jobs.Count == 1);
        (isWatchFirst ? page : watch).SetResult();
        await SettledAsync(window);
        await PrintQueue.SettledAsync();
        Assert.Single(Data.Printer.Jobs);
        WindowTests.Close(window);
    }

    /// <summary>The server takes its time and the person goes to another company: the paper belongs to the one the invoice was issued in.</summary>
    [AvaloniaFact]
    public async Task An_invoice_issued_while_the_company_changes_is_printed_from_its_own()
    {
        var window = await OpenAsync();
        PrintSettings.Set(DocumentKinds.Invoice, known => known with { Printer = "Büro", WhenIssued = true });
        var draft = await DraftAsync();
        window.OpenRecord(DocumentKinds.Invoice, draft.Id);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        await TestData.UntilAsync(() => form.ActionButton(InvoiceActions.Issue) is not null);
        var name = $"POST invoicing/invoices/{draft.Id:D}/actions/issue";
        var held = Biz.HoldCall(name);
        WindowTests.Click(form.ActionButton(InvoiceActions.Issue)!);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => Biz.CallsOf(name).Count == 1);
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        held.SetResult();
        await TestData.UntilAsync(() => PrintQueue.Failures.Count == 1);
        Assert.Equal(("Rechnung", "Der Beleg gehört zu einer anderen Firma."), (PrintQueue.Failures[0].Task.Title, PrintQueue.Failures[0].Reason));
        Assert.Equal((SampleCompany.Id, DocumentKinds.Invoice, draft.Id), (Assert.Single(PrintStore.All()).Company, PrintStore.All()[0].Type, PrintStore.All()[0].Document)); // also after the next start
        TestData.Keep(window, "print-other-company");

        await ConnectionService.ChooseCompanyAsync(SampleCompany.Id);
        await SyncService.SyncNowAsync();
        await TestData.UntilAsync(() => DocumentService.RowOf(draft.Id) is { Phase: DocumentPhase.Issued } && window.PrintFailureBar.IsVisible);
        WindowTests.Click(window.PrintFailureBar.RetryButton);
        await TestData.UntilAsync(() => Data.Printer.Jobs.Count == 1 && !window.PrintFailureBar.IsVisible);
        Assert.Empty(PrintStore.All());
        WindowTests.Close(window);
    }

    /// <summary>A print service that takes the call and never answers: the job fails in time, else everything behind it would wait without a word.</summary>
    [Fact]
    public void A_program_that_hangs_is_ended()
    {
        var (program, arguments) = OperatingSystem.IsWindows() ? ("ping", new[] { "-n", "60", "127.0.0.1" }) : ("sleep", ["60"]);
        var began = System.Diagnostics.Stopwatch.StartNew();
        var wrong = Assert.Throws<InvalidOperationException>(() => CupsPrinting.Run(program, arguments, TimeSpan.FromMilliseconds(500)));
        Assert.Contains("did not end", wrong.Message, StringComparison.Ordinal);
        Assert.InRange(began.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(20));
        Assert.NotEmpty(CupsPrinting.Run("hostname", [], TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void The_dots_of_a_printer_are_read_from_what_CUPS_says()
    {
        Assert.Equal(203, CupsPrinting.DpiIn("PageSize/Media Size: *w288h432\nResolution/Output Resolution: 150dpi *203dpi 300dpi\n"));
        Assert.Equal(300, CupsPrinting.DpiIn("Resolution/Resolution: *300x600dpi 600dpi\n"));
        Assert.Equal(0, CupsPrinting.DpiIn("Resolution/Resolution: 203dpi 300dpi\n"));
        Assert.Equal(0, CupsPrinting.DpiIn("PageSize/Media Size: *A4\nResolution/Quality: *Best\n"));
        Assert.Equal(0, CupsPrinting.DpiIn(""));
        Printing.UseForTests(new MemoryPrinter("Zebra") { Dpi = 0 });
        Assert.Equal(203, Printing.DpiOf("Zebra")); // it does not tell, so nothing finer is drawn than the coarsest one prints
    }

    /// <summary>On a Mac the labels go as a PDF with a page of the size of the label.</summary>
    [AvaloniaFact]
    public async Task Pictures_become_a_PDF_of_their_size()
    {
        Session.OpenSample();
        var label = await LabelService.RenderAsync(SampleCompany.Items()[0], LabelFormats.All[0], 300);
        var other = await LabelService.RenderAsync(SampleCompany.Items()[0] with { Name = "Etwas anderes" }, LabelFormats.All[0], 300);
        var (one, many) = (PdfOf([label, label]), PdfOf([.. Enumerable.Repeat(label, 500), other]));
        Assert.True(many.Length < (one.Length * 2) + (501 * 200), $"{one.Length} and {many.Length} bytes"); // 501 pages, two pictures
        var all = System.Text.Encoding.Latin1.GetString(many);
        Assert.Equal((501, 2), (all.Split("/Type /Page /").Length - 1, all.Split("/Subtype /Image").Length - 1));
        var words = System.Text.Encoding.Latin1.GetString(one);

        // each object stands where the table says
        var table = words[(words.LastIndexOf("\nxref\n", StringComparison.Ordinal) + 1)..].Split('\n');
        for (var entry = 1; table[entry + 2].EndsWith(" n ", StringComparison.Ordinal); entry++)
        {
            Assert.StartsWith($"{entry} 0 obj", words[int.Parse(table[entry + 2][..10], System.Globalization.CultureInfo.InvariantCulture)..], StringComparison.Ordinal);
        }

        Assert.StartsWith("%PDF-", words, StringComparison.Ordinal);
        Assert.EndsWith("%%EOF", words.TrimEnd(), StringComparison.Ordinal);
        Assert.Equal(2, words.Split("/Type /Page ").Length - 1 + (words.Split("/Type /Page/").Length - 1));
        Assert.Contains("/MediaBox [0 0 161", words, StringComparison.Ordinal); // 57 mm are 161.6 points

        static byte[] PdfOf(IReadOnlyList<byte[]> pictures)
        {
            using var file = new MemoryStream();
            PicturePdf.Write(pictures, 300, file);
            return file.ToArray();
        }
    }

    private async Task<Contracts.Documents.DocumentDto> DraftAsync()
    {
        var draft = Biz.Records().Documents.Add(DocumentKinds.Invoice, DocumentService.InputOf(Biz.Records().Documents.Find(SampleCompany.IdOf(SampleCompany.LatestInvoice))) with { DocumentDate = null });
        Assert.True(await SyncService.SyncNowAsync());
        return draft;
    }

    private async Task<Contracts.Documents.DocumentDto> IssueAsync(MainWindow window)
    {
        var draft = await DraftAsync();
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
