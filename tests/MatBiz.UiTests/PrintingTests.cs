using Avalonia.Headless.XUnit;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Pages;
using MatBiz.Platform;

namespace MatBiz.UiTests;

/// <summary>What goes to the printer. The printer is a stand-in: no test ever sends a job to one of this computer.</summary>
public sealed class PrintingTests : RecordWorld
{
    private readonly Guid _invoice = SampleCompany.IdOf(SampleCompany.LatestInvoice);

    public PrintingTests()
    {
        SamplePaper.Use();
        Biz.Records().Documents.AddSample();
    }

    public override void Dispose()
    {
        SampleAnswers.Paper = null;
        base.Dispose();
    }

    [AvaloniaFact]
    public async Task The_print_job_names_the_default_printer_and_has_one_page_per_preview()
    {
        var window = await OpenAsync();
        Assert.Equal("Brother HL-L2350DW", await Printing.PrintDocumentAsync(_invoice));
        var job = Assert.Single(Data.Printer.Jobs);
        Assert.Equal("Brother HL-L2350DW", job.Printer);
        Assert.Contains("RE-2026-0431", job.Title, StringComparison.Ordinal);
        Assert.Equal((await DocumentService.PagesAsync(_invoice)).Value?.Images.Count, job.Pages.Count);
        Assert.Null(job.Pdf);
        using var page = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(job.Pages[0]));
        Assert.InRange(page.PixelSize.Width, 2400, 2500); // A4 at 300 dots per inch
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_system_that_takes_a_PDF_gets_the_stored_one()
    {
        var window = await OpenAsync();
        var printer = new MemoryPrinter("Büro") { TakesPdf = true };
        Printing.UseForTests(printer);
        Assert.Equal("Büro", await Printing.PrintDocumentAsync(_invoice));
        var job = Assert.Single(printer.Jobs);
        Assert.Empty(job.Pages);
        Assert.Equal("%PDF"u8.ToArray(), job.Pdf![..4]);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Without_a_printer_it_says_so()
    {
        var window = await OpenAsync();
        Printing.UseForTests(new MemoryPrinter(null));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => Printing.PrintDocumentAsync(_invoice));
        Assert.Equal("Auf diesem Computer ist kein Standarddrucker eingerichtet.", refused.Message);
        WindowTests.Close(window);
    }

    /// <summary>A PDF printer asks where the file goes; whoever closes that window made no mistake, and nothing is said to have been sent.</summary>
    [AvaloniaFact]
    public async Task Who_closes_the_window_of_the_printer_reads_no_error()
    {
        var window = await OpenAsync();
        window.OpenRecord(DocumentKinds.Invoice, _invoice);
        await SettledAsync(window);
        var form = Assert.IsType<DocumentForm>(window.CurrentPage);
        await PrintAsync(PrintPages.FaultOf("StartDoc", PrintPages.Cancelled));
        Assert.False(form.Page.Message.HasMessage, form.Page.Message.Text);
        Assert.True(form.PrintButton.IsEnabled);
        await PrintAsync(PrintPages.FaultOf("StartDoc", 5));
        Assert.Equal("„Büro“ hat den Auftrag nicht angenommen.", form.Page.Message.Text);
        WindowTests.Close(window);

        async Task PrintAsync(Exception fault)
        {
            Printing.UseForTests(new MemoryPrinter("Büro") { Fault = fault });
            WindowTests.Click(form.PrintButton);
            await AnswerAsync(true);
            await SettledAsync(window);
            await TestData.UntilAsync(() => form.PrintButton.IsEnabled);
        }
    }

    [Fact]
    public void Only_a_cancelled_step_is_the_end_and_no_mistake()
    {
        Assert.IsType<OperationCanceledException>(PrintPages.FaultOf("StartDoc", 1223));
        Assert.Contains("StartPage failed (error 5)", Assert.IsType<InvalidOperationException>(PrintPages.FaultOf("StartPage", 5)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_that_lies_across_is_turned_when_the_sheet_stands()
    {
        Assert.True(PrintPages.NeedsTurn(8.27, 11.69, 3508, 2480));
        Assert.True(PrintPages.NeedsTurn(11.69, 8.27, 2480, 3508));
        Assert.False(PrintPages.NeedsTurn(8.27, 11.69, 2480, 3508));
        Assert.False(PrintPages.NeedsTurn(11.69, 8.27, 3508, 2480));
        Assert.False(PrintPages.NeedsTurn(8.27, 11.69, 1000, 1000));
        Assert.False(PrintPages.NeedsTurn(0, 0, 3508, 2480)); // memory has no sheet

        // 1 2 3        4 1
        // 4 5 6   ->   5 2
        //              6 3
        var (turned, size) = PrintPages.Turn(Points(1, 2, 3, 4, 5, 6), new Avalonia.PixelSize(3, 2));
        Assert.Equal((2, 3), (size.Width, size.Height));
        Assert.Equal(Points(4, 1, 5, 2, 6, 3), turned);

        static byte[] Points(params int[] colours) => [.. colours.SelectMany(BitConverter.GetBytes)];
    }

    /// <summary>The way a page takes inside this computer, up to the printer and not further.</summary>
    [AvaloniaFact]
    public void The_way_to_the_printer_is_there() => Assert.NotEmpty(Printing.Probe(SamplePaper.Draw(SampleCompany.Documents()[0].Document, 72)));
}
