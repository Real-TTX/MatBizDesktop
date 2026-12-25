using Avalonia.Headless.XUnit;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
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
        Assert.Equal((await DocumentService.PagesAsync(_invoice)).Value?.Count, job.Pages.Count);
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

    /// <summary>The way a page takes inside this computer, up to the printer and not further.</summary>
    [AvaloniaFact]
    public void The_way_to_the_printer_is_there() => Assert.NotEmpty(Printing.Probe(SamplePaper.Draw(SampleCompany.Documents()[0].Document, 72)));
}
